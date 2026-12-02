/*
檔案整體說明
目的與定位：離線模擬發票通道，測試送件前後逾時、已知拒絕、未知格式與權威查詢。
主要功能與流程：所有呼叫按賣方、原訂單及操作比對合成劇本，成功證據由同一序號產生。劇本可讓通道保存已受理結果後回覆逾時，供測試先查詢再決策。
使用邊界與維護：此類不連網、不用任何字軌、金鑰、買方資料或背景資源。每個測試容器持有獨立實例，快照只含合成識別與結果，筆數有界；本類不保留工作、取消權杖或外部資源。正式部署不註冊此類。
*/
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Models;

namespace SpeechMessage.Invoicing.Channels.Fake;

/// <summary>合成操作能模擬的可重現事件，與正式財政部代碼和診斷無關。</summary>
public enum FakeInvoiceScenario
{
    /// <summary>一次開立後立即回覆可驗證結果。</summary>
    Accepted,
    /// <summary>使用離線測試自己的已知拒絕代碼。</summary>
    KnownRejection,
    /// <summary>在任何受理以前中止等待。</summary>
    TimeoutBeforeAccept,
    /// <summary>保留受理結果後中止等待，必須先權威查詢。</summary>
    LostReplyAfterAccept,
    /// <summary>回傳格式不明的證據，不能判成拒絕。</summary>
    Malformed
}

/// <summary>每個測試容器直接持有的有限合成通道，無實際網路及憑證依賴。</summary>
/// <param name="timeProvider">測試或主機持有的 UTC 時鐘，不建立計時器。</param>
public sealed partial class FakeInvoiceChannel(TimeProvider timeProvider) : IInvoiceChannel
{
    /// <summary>每個測試通道的合成工作總上限，不因查詢或重試另建記錄。</summary>
    private const int MaximumEntries = 4096;

    /// <summary>測試內已知明確拒絕的唯一代碼。</summary>
    public const string RejectionCode = "FAKE_REJECTION";

    /// <summary>短時間保護本實例的合成劇本與結果，鎖內不執行 I/O 或等待。</summary>
    private readonly object gate = new();

    /// <summary>每筆合成狀態以完整賣方及原通道訂單定位，最多保留明定數量。</summary>
    private readonly Dictionary<(Guid Seller, string Order), Entry> entries = [];

    /// <summary>此測試實例最後配給的合成序號，由 gate 保護。</summary>
    private int serial;

    /// <summary>離線查詢能驗證同一合成操作結果；退款及資料修正以顯式離線階段入口驗證。</summary>
    public ChannelCapabilities Capabilities { get; } = new(true, false, false);

    /// <summary>送出之前設定一個賣方的原訂單劇本。已送的記錄不得被改寫或重編號。</summary>
    /// <param name="sellerId">該次離線測試持有的賣方主鍵。</param>
    /// <param name="channelOrderNumber">正式服務生成的合成意圖識別。</param>
    /// <param name="scenario">希望在第一次送件觸發的情況。</param>
    public void SetScenario(Guid sellerId, string channelOrderNumber, FakeInvoiceScenario scenario)
    {
        lock (gate)
        {
            var key = (sellerId, channelOrderNumber);
            if (entries.TryGetValue(key, out var existing))
            {
                if (existing.OperationKey is not null)
                {
                    throw new InvalidOperationException("The fake operation is already in use.");
                }

                existing.Scenario = scenario;
                return;
            }

            AddEntry(key, scenario);
        }
    }

    /// <summary>已知拒絕代碼明確限定測試開立操作。</summary>
    /// <param name="kind">目前處理的原操作類型。</param>
    /// <param name="code">由通道回覆的測試字串。</param>
    /// <returns>採用測試開立白名單時回傳 true。</returns>
    public bool IsKnownRejectionCode(OperationKind kind, string code) =>
        (kind is OperationKind.Issue or OperationKind.Void or OperationKind.CancelReissue or
            OperationKind.Allowance or OperationKind.VoidAllowance) &&
        StringComparer.Ordinal.Equals(code, RejectionCode);

    /// <summary>觸發原訂單的合成劇本；同一鍵回傳相同已受理證據，與任何正式端點無關。</summary>
    /// <param name="profile">主機核對的本次合成賣方與測試環境。</param>
    /// <param name="operation">核心提交的合成操作快照。</param>
    /// <param name="cancellationToken">取消本次同步狀態轉換以前的工作。</param>
    /// <returns>已受理、明確拒絕或無法辨識的合成候選。</returns>
    public Task<ChannelResult> SendAsync(SellerProfile profile, ChannelOperation operation,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Validate(profile, operation);
        lock (gate)
        {
            var key = (profile.Scope.SellerId, operation.Invoice.ChannelOrderNo);
            var entry = entries.TryGetValue(key, out var existing)
                ? existing : AddEntry(key, FakeInvoiceScenario.Accepted);
            if (entry.OperationKey is not null && entry.OperationKey != operation.OperationKey)
            {
                return Task.FromResult(new ChannelResult(OutcomeKind.Unknown));
            }

            entry.OperationKey = operation.OperationKey;
            if (entry.Result is not null)
            {
                return Task.FromResult(entry.Result);
            }

            switch (entry.Scenario)
            {
                case FakeInvoiceScenario.TimeoutBeforeAccept:
                    entry.Scenario = FakeInvoiceScenario.Accepted;
                    throw new TimeoutException("Synthetic timeout before acceptance.");
                case FakeInvoiceScenario.Malformed:
                    return Task.FromResult(new ChannelResult(OutcomeKind.Unknown));
                case FakeInvoiceScenario.KnownRejection:
                    entry.Result = Evidence(operation, OutcomeKind.Rejected) with
                    {
                        Status = "Rejected", Code = RejectionCode, SafeMessage = "Synthetic known rejection."
                    };
                    return Task.FromResult(entry.Result);
                default:
                    entry.Result = Evidence(operation, OutcomeKind.Accepted) with
                    {
                        InvoiceNumber = FormattableString.Invariant($"FAKE{++serial:D6}"),
                        RandomCode = "0456",
                        IssuedAtUtc = timeProvider.GetUtcNow()
                    };
                    if (entry.Scenario == FakeInvoiceScenario.LostReplyAfterAccept)
                    {
                        throw new TimeoutException("Synthetic timeout after acceptance.");
                    }

                    return Task.FromResult(entry.Result);
            }
        }
    }

    /// <summary>查讀限定本賣方與原操作的權威合成狀態，操作鍵不同時不發布已存在證據。</summary>
    /// <param name="profile">主機核對的本次合成賣方與測試環境。</param>
    /// <param name="operation">必須帶原穩定操作鍵。</param>
    /// <param name="cancellationToken">取消當次查詢。</param>
    /// <returns>本地合成通道的已知結果、查無或未知。</returns>
    public Task<ChannelLookup> QueryAsync(SellerProfile profile, ChannelOperation operation,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Validate(profile, operation);
        lock (gate)
        {
            var key = (profile.Scope.SellerId, operation.Invoice.ChannelOrderNo);
            if (!entries.TryGetValue(key, out var entry) || entry.OperationKey is null)
            {
                return Task.FromResult(new ChannelLookup(LookupKind.NotFound, Evidence(operation, OutcomeKind.Unknown)));
            }

            if (entry.OperationKey != operation.OperationKey || entry.Scenario == FakeInvoiceScenario.Malformed)
            {
                return Task.FromResult(new ChannelLookup(LookupKind.Unknown, new ChannelResult(OutcomeKind.Unknown)));
            }

            return Task.FromResult(entry.Result is null
                ? new ChannelLookup(LookupKind.NotFound, Evidence(operation, OutcomeKind.Unknown))
                : new ChannelLookup(LookupKind.Found, entry.Result));
        }
    }

    /// <summary>新增尚未送出的有限合成狀態，呼叫端須持有 gate。</summary>
    private Entry AddEntry((Guid Seller, string Order) key, FakeInvoiceScenario scenario)
    {
        if (entries.Count >= MaximumEntries)
        {
            throw new InvalidOperationException("The fake invoice test capacity has been reached.");
        }

        var entry = new Entry { Scenario = scenario };
        entries.Add(key, entry);
        return entry;
    }

    /// <summary>核對賣方和原發票相同，且只允許試驗環境及首發操作。</summary>
    private static void Validate(SellerProfile profile, ChannelOperation operation)
    {
        if (profile.Environment != InvoicingEnvironment.Test || profile.Scope != operation.Invoice.Scope ||
            operation.Kind != OperationKind.Issue)
        {
            throw new InvalidOperationException("The fake channel only accepts authorized test operations.");
        }
    }

    /// <summary>產生同操作的合成關聯，回覆不含買方或憑證值。</summary>
    private static ChannelResult Evidence(ChannelOperation operation, OutcomeKind outcome) =>
        new(outcome, operation.Invoice.ChannelOrderNo, operation.OperationKey, Verified: true);

    /// <summary>由 gate 保護的合成工作；只保存劇本與最小結果。</summary>
    private sealed class Entry
    {
        /// <summary>只在合成劇本首次觸發前可更換。</summary>
        public FakeInvoiceScenario Scenario { get; set; }

        /// <summary>首送記錄的原操作關聯，未送時為空。</summary>
        public string? OperationKey { get; set; }

        /// <summary>同一原操作的合成結果，未受理時為空。</summary>
        public ChannelResult? Result { get; set; }
    }
}
