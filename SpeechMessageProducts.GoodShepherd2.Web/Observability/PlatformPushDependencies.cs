/*
 * 檔案整體說明
 * 目的與定位：供既有 F5 編排器查證好牧人平台案件、選用固定 T00 憑證並保存原子發送紀錄。
 * 主要流程：Host 固定組織、平台帳戶及 T00。先查啟用測試帳戶，再依業務事件規則查案件與整批收件人。
 * 各資料操作自行借還短期 SDK 租約，並共用 Host 的清理故障診斷。F8 授權與 HTTP 期間不持有前一階段的 SDK 租約。
 * 信任與隔離：平台品牌及憑證由 Host 提供，案件提示、品牌提示與呼叫端收件名單不能作為授權。
 * 資源與驗證：本物件限單次操作，借用 Host 的組態、manager 與診斷，不保存憑證、名單或背景工作。
 * F5 以原事件識別及資料庫版本確認結果，傳輸未明時依既有對帳規則。合成測試涵蓋拒絕、原子紀錄與資源釋放。
 */
using System.Net;
using LineMessagingProcessor.Core;
using LineMessagingProcessor.Core.Gateway;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Webhooks.SpeechMessageOa;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Diagnostics;
using ToolUtilityNameSpace.LineRecipients;

namespace SpeechMessageProducts.GoodShepherd2.Web.Observability;

/// <summary>單次平台推播借用的三個 F5 依賴。只有固定平台帳戶與 T00 可以送出。</summary>
internal sealed class PlatformPushDependencies(Guid organizationId, IDataverseConnectionManager manager,
    Guid platformAccountId, SpeechMessageOaWebhookConfiguration? t00, IReviewOperatorRoster? roster,
    ExceptionDiagnostics diagnostics, PlatformRecipientRule recipientRule) : IRecipientMembership, ILineCredentialExecutor, ISendRecordStore
{
    private readonly PlatformReviewRecipients recipients = new(platformAccountId, t00?.ChannelId ?? "", manager, diagnostics,
        organizationId);

    /// <summary>只對有效平台案件範圍回傳固定 SpeechMessage 品牌，並即時查證測試旗標。</summary>
    public Task<TenantPushFacts?> ReadTenantAsync(PushScope scope, CancellationToken cancellationToken) =>
        Task.FromResult<TenantPushFacts?>(Matches(scope) && recipients.IsActiveTestPlatform(scope.TenantId, cancellationToken)
            ? new TenantPushFacts("SpeechMessage", null, true) : null);

    /// <summary>再查啟用測試旗標。平台端以同一固定組織及平台帳戶完成核對。</summary>
    public Task<bool> IsTestTenantAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(recipients.IsActiveTestPlatform(tenantId, cancellationToken));

    /// <summary>完全驗證正式案件與名單，且讓 F8 在 SDK 讀取租約歸還後執行。</summary>
    public Task<bool> AreAllMembersAsync(PushScope scope, IReadOnlyList<string> recipientUserIds,
        CancellationToken cancellationToken) =>
        Matches(scope) ? recipients.AreAuthorizedAsync(roster!, scope.TenantId, scope.ChannelKey,
            scope.PlatformApplicationId!.Value, recipientUserIds, cancellationToken, recipientRule) : Task.FromResult(false);

    /// <summary>僅接受 Host 的固定 T00 憑證，沒有教會目錄的查詢或後備。</summary>
    public bool TryGetCredential(string channelKey, out LineChannelCredential? credential)
    {
        credential = t00?.ChannelId == channelKey && t00?.ChannelAccessToken is { } token
            ? new LineChannelCredential(token) : null;
        return credential is not null;
    }

    /// <summary>單次等候 F5 HTTP。固定憑證被拒時交共用告警，沒有可重新整理的 F3 世代。</summary>
    public async Task<LinePushResult> ExecuteAsync(string channelKey,
        Func<LineChannelCredential, CancellationToken, Task<LinePushResult>> send, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryGetCredential(channelKey, out var credential))
            throw new InvalidOperationException("The platform push credential is unavailable.");
        var result = await send(credential!, cancellationToken).ConfigureAwait(false);
        if (result.StatusCode == HttpStatusCode.Unauthorized)
            diagnostics.Report(new HttpRequestException("The fixed T00 push credential was rejected."),
                "GoodShepherd2.PlatformPush.Credential", cancellationToken);
        return result;
    }

    /// <summary>由真實發送紀錄儲存遵守 Active 唯一鍵的原子 claim，HTTP 前歸還租約。</summary>
    public Task<SendBatchClaim> ClaimBatchAsync(SendBatchIdentity identity, CancellationToken cancellationToken) =>
        UseRecordsAsync(store => store.ClaimBatchAsync(identity, cancellationToken), cancellationToken);

    /// <summary>以原 claim 版本寫回，租約遵守 F5 傳入的有界完成期限。</summary>
    public Task CompleteBatchAsync(SendBatchClaim claim, SendBatchCompletion completion, CancellationToken cancellationToken) =>
        UseRecordsAsync(async store =>
        {
            await store.CompleteBatchAsync(claim, completion, cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    /// <summary>借用並歸還當次紀錄連線。取消仍等待 SDK 結束。雙重故障時保留原失敗並記錄歸還故障。</summary>
    private async Task<T> UseRecordsAsync<T>(Func<DataverseSendRecordStore, Task<T>> run, CancellationToken ct)
    {
        var lease = manager.Acquire(ct);
        Exception? primary = null;
        try
        {
            ct.ThrowIfCancellationRequested();
            using var store = new DataverseSendRecordStore(lease.Service, organizationId, GoodShepherd2Product.Name);
            return await run(store).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            primary = exception;
            if (exception is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                try { lease.MarkFaulted(); }
                catch (Exception cleanup) { diagnostics.Report(cleanup, "GoodShepherd2.PlatformPush.Fault"); }
            }
            throw;
        }
        finally
        {
            try { lease.Dispose(); }
            catch (Exception cleanup) when (primary is not null)
            {
                diagnostics.Report(cleanup, "GoodShepherd2.PlatformPush.Release");
            }
        }
    }

    /// <summary>平台分流所需的 Host 組態、固定產品、頻道與正式案件須同時相符。</summary>
    private bool Matches(PushScope scope) =>
        t00 is { IsConfigured: true } && roster is not null && scope.Product == GoodShepherd2Product.Name &&
        scope.PlatformApplicationId is Guid applicationId &&
        recipients.IsPlatformScope(scope.TenantId, scope.ChannelKey, applicationId);
}
