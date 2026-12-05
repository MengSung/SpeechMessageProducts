/*
檔案整體說明
目的與定位：在 G1-4 的 F4 工作內，核對 D365 現行教會及 Channel，從 F3 借不透明憑證開啟 C-054 短期 SDK。
主要功能與流程：工作取消與 Host 停止共同限制租約。C-053 先由平台 SQL 驗證舊版資格並登記，再只對當次完整
宮格集發出批次。已取得的供應商回執以原作業保存，重跑只查同一回執。唯有 LINE 確認 succeeded 才能返回。
使用邊界與維護：工廠借用 Host 的固定傳輸，未授權教會、異 Channel 或缺少 F3 憑證不開租約。
LINE SDK 為單次工作所有，原始憑證不進入此模組。操作 await 排空後先處置 SDK，再解除取消連結。共用
Sockets 傳輸由 Host 在工作排空後處置。SQL 交易不跨 HTTP 請求。取得 202 回執後獨立限時保存，避免
正常停止丟失原回執。任何未明結果保留容量與舊宮格，沒有補送或背景操作。
以真 LocalDB 及合成 LINE 回應驗證原回執、結果未明、查詢成功前拒絕及目標集變更。
*/
using Line.Messaging;
using LineMessagingProcessor.Core;
using LineMessagingProcessor.Core.ChannelPool;
using SpeechMessage.Scheduling;

namespace SpeechMessageProducts.GoodShepherd2.Web.Menus;

/// <summary>在權威教會範圍借用 F3 與 Host 傳輸，一次只把一個 SDK owner 交給當次宮格工作。</summary>
internal sealed class MenuJobLineLeaseFactory(MenuJobChannelAuthority authority, IChannelCredentialSource credentials,
    SqlMenuCapacityStore capacity, IHostApplicationLifetime lifetime,
    [FromKeyedServices(MenuJobLineLeaseFactory.TransportKey)] SocketsHttpHandler transport) : IMenuJobLineLeaseFactory
{
    /// <summary>標識由 Host 處置的宮格專用傳輸，與其他產品及 SDK 的註冊隔離。</summary>
    internal const string TransportKey = "GoodShepherd2.MenuLineTransport";

    /// <summary>先核對目前配發再借憑證。失敗及取消釋放當次連結訊號，成功由工作接管租約。</summary>
    public Task<IMenuJobLineLease> OpenAsync(JobScope scope, MenuJobChannel channel, CancellationToken ct)
    {
        VerifyChannel(ct);
        if (!credentials.TryGetCredential(channel.MessagingKey, out var credential) || credential is null)
            throw new InvalidOperationException("The church menu Channel credential is unavailable.");

        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime.ApplicationStopping);
        try
        {
            VerifyChannel(cancellation.Token);
            var owner = LineMessagingClientLease.OpenForHost(credential, transport, cancellation.Token);
            return Task.FromResult<IMenuJobLineLease>(new Lease(channel, scope, capacity, owner, cancellation, VerifyChannel));
        }
        catch
        {
            cancellation.Dispose();
            throw;
        }

        void VerifyChannel(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (authority.ResolveCurrent(scope, token) != channel)
                throw new InvalidOperationException("The church menu Channel assignment changed.");
        }
    }

    /// <summary>
    /// 只處理原作業的完整正式目標。SQL 提交後才可送出，收到回執後以有界操作保存再查詢。
    /// 停止、逾時、讀不到句柄或進度異常都讓上游保留原版與容量。
    /// </summary>
    internal static async Task ConfirmUnlinkAsync(SqlMenuCapacityStore capacity, LineMessagingClient sdk, JobScope scope,
        Guid channelId, Guid originalOperation, IReadOnlySet<string> ids, Action<CancellationToken> verifyChannel,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (ids.Count is < 1 or > 12)
            throw InvalidUnlinkProof();
        var targets = ids.Order(StringComparer.Ordinal).ToArray();
        foreach (var id in targets)
        {
            if (id is not { Length: 41 } || !id.StartsWith("richmenu-", StringComparison.Ordinal) ||
                !IsLowercaseHex(id.AsSpan(9)))
                throw InvalidUnlinkProof();
        }

        verifyChannel(ct);
        var (submit, requestId) = await capacity.GetOrClaimUnlinkAsync(scope, channelId, originalOperation, targets, ct)
            .ConfigureAwait(false);
        if (submit)
        {
            verifyChannel(ct);
            requestId = await sdk.SubmitScopedRichMenuUnlinkAsync(targets).ConfigureAwait(false);
            // 已知正式回執可在工作取消後寫回本案。上限固定且 await 到底，之後仍由原工作取消控制查詢。
            using var saveDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await capacity.RecordUnlinkReceiptAsync(scope, channelId, originalOperation, targets, requestId,
                saveDeadline.Token).ConfigureAwait(false);
        }

        if (requestId is null)
            throw InvalidUnlinkProof();
        verifyChannel(ct);
        var phase = await sdk.ReadScopedRichMenuUnlinkAsync(requestId).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (phase != RichMenuUnlinkBatchPhase.Succeeded)
            throw InvalidUnlinkProof();
    }

    /// <summary>領取發起權前拒絕 SDK 不會接受的目標，避免留下從未送出的未明紀錄。</summary>
    private static bool IsLowercaseHex(ReadOnlySpan<char> value)
    {
        foreach (var character in value)
        {
            if (character is not (>= '0' and <= '9' or >= 'a' and <= 'f'))
                return false;
        }
        return true;
    }

    /// <summary>固定診斷由工作共用例外管線記錄，不公開 LINE 本文或教會識別。</summary>
    private static InvalidOperationException InvalidUnlinkProof() =>
        new("The original LINE menu unlink batch is not confirmed.");

    /// <summary>擁有單次 SDK 及相同工作取消連結，停止時等待外層排空再釋放。</summary>
    private sealed class Lease(MenuJobChannel channel, JobScope scope, SqlMenuCapacityStore capacity,
        LineMessagingClientLease owner, CancellationTokenSource cancellation, Action<CancellationToken> verifyChannel)
        : IMenuJobLineLease
    {
        /// <summary>同工作於開啟及每次批次 I/O 重驗的正式 Channel。</summary>
        public MenuJobChannel Channel => channel;

        /// <summary>下游僅借用當次程式庫物件，租約仍為唯一釋放者。</summary>
        public ILineMessagingClient Client => owner.Client;

        /// <summary>沿用原 LINE 回執證明舊版解除。上游負責前後重查現行會員。</summary>
        public async Task ConfirmNoReferencesAsync(Guid originalOperation, IReadOnlySet<string> ids, CancellationToken ct)
        {
            using var proof = CancellationTokenSource.CreateLinkedTokenSource(ct, cancellation.Token);
            await ConfirmUnlinkAsync(capacity, (LineMessagingClient)owner.Client, scope, channel.Id, originalOperation,
                ids, verifyChannel, proof.Token).ConfigureAwait(false);
        }

        /// <summary>外層已排空 SDK，先清單次憑證與 HTTP 包裝，再釋放工作和 Host 的取消連結。</summary>
        public ValueTask DisposeAsync()
        {
            try { owner.Dispose(); }
            finally { cancellation.Dispose(); }
            return ValueTask.CompletedTask;
        }
    }
}
