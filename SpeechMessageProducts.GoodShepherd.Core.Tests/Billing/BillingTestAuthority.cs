/*
 * 檔案整體說明
 *
 * 目的與定位：提供計費測試的合成權威交易、獨立租戶、假 UTC 時鐘及只讀原單查詢。
 * 主要功能與流程：每個測試擁有一份快照；同物件鎖內分離所有候選，只在操作成功後交換。預設 D1 聯絡人另帶合成 Channel 與綁定世代快照。
 * 使用邊界與維護：不開啟網路、檔案或真實金流，也沒有背景工作。注入故障只影響這次測試的候選。
 * 失敗與驗證：提供假權威關聯、傳輸停止狀態及發票 outbox 寫入故障，供決定性斷言回復、查詢先後及併行重送。
 */
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Billing;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Billing;

/// <summary>同測試唯一擁有的交易替身，完整傳回已提交的交互結果。</summary>
internal sealed class BillingTestAuthority : IBillingAuthority, IBillingOrderQuery
{
    private readonly object gate = new();
    private State state = new();

    /// <summary>建立固定合成商店及各自獨立的測試教會。</summary>
    internal BillingTestAuthority()
    {
        Scope = new BillingTenantScope(Guid.NewGuid(), "sinopac", "synthetic");
        Contacts = [new BillingContact(Scope.TenantId, Guid.NewGuid(), IsBillingContact: true, IsActive: true,
            ChannelId: Guid.NewGuid(), BindingVersion: "synthetic-binding-v1")];
    }

    /// <summary>本測試唯一授權的教會商店。</summary>
    internal BillingTenantScope Scope { get; }

    /// <summary>只屬於本測試的假時鐘。</summary>
    internal BillingTestClock Clock { get; } = new();

    /// <summary>由測試設定固定聯絡人候選，以驗證產品的跨教會及重複列拒絕。</summary>
    internal IReadOnlyList<BillingContact> Contacts { get; set; }

    /// <summary>下一次原單查詢結果。測試在 await 所有前一輪工作後才修改。</summary>
    internal BillingProviderEvidence QueryEvidence { get; set; }

    /// <summary>模擬測試 owner 已使最後送出的序號停止傳輸，不會又送出。</summary>
    internal bool AttemptIsClosed { get; set; } = true;

    /// <summary>模擬發票 outbox 持久化失敗，讓測試檢查先前條件更新沒有公開。</summary>
    internal bool FailInvoiceEvent { get; set; }

    /// <summary>已觀察的原單查詢及呼叫前耐久意圖數，只有查詢時追加。</summary>
    internal List<(string OrderNo, int AttemptCount)> Queries { get; } = [];

    /// <summary>已提交診斷數，用來證明缺少證據時沒有任何資料庫寫入。</summary>
    internal int IncidentCount => state.Incidents.Count;

    /// <summary>已提交權威告警清單。</summary>
    internal IEnumerable<BillingIncident> Alerts => state.Alerts.Values;

    /// <summary>已提交無秘密的完整入帳狀態。</summary>
    internal IEnumerable<BillingOrder> Payments => state.Orders.Values.Where(item => item.Status == BillingPaymentStatus.Paid);

    /// <summary>已提交發票通知 outbox。</summary>
    internal IEnumerable<BillingPaidEvent> InvoiceEvents => state.Events.Values;

    /// <summary>已核定的耐久扣款操作意圖，無實際外部扣款。</summary>
    internal IEnumerable<BillingAttemptIntent> Attempts => state.Attempts.Values;

    /// <summary>已提交帳期候選，測試驗證重送只存在一個。</summary>
    internal IEnumerable<BillingCycleSnapshot> Cycles => state.Cycles.Values;

    /// <summary>已提交通知及 F4 工作。</summary>
    internal IEnumerable<BillingJobIntent> Jobs => state.Jobs.Values;

    /// <summary>已提交欠費狀態，只在正式核心庫存交易內更新。</summary>
    internal BillingDelinquencyState Access => state.Access;

    /// <summary>由測試建立無帳期的合成原單，讓入場門檻單獨觀察精確已知應收。</summary>
    internal void AddOrder(string orderNo, Money due) =>
        state.Orders.Add(orderNo, new BillingOrder(Guid.NewGuid(), Scope, orderNo, due, 1));

    /// <summary>模擬固定商店僅查原單，保存當次查詢前的意圖數供順序斷言。</summary>
    public Task<BillingProviderEvidence> QueryOriginalAsync(BillingTenantScope scope, string orderNo, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (scope != Scope) throw new InvalidOperationException("Unexpected synthetic query scope.");
        lock (gate)
        {
            Queries.Add((orderNo, state.Attempts.Count));
        }
        return Task.FromResult(QueryEvidence);
    }

    /// <summary>一次同步回呼在隔離候選內執行，回呼失敗或取消時不交換真的測試狀態。</summary>
    public Task<T> ExecuteAsync<T>(BillingTenantScope scope, Func<IBillingTransaction, T> operation, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (scope != Scope) throw new InvalidOperationException("Unexpected synthetic transaction scope.");
            lock (gate)
            {
                var candidate = state.Clone();
                var result = operation(new Transaction(this, candidate));
                cancellationToken.ThrowIfCancellationRequested();
                state = candidate;
                return Task.FromResult(result);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<T>(cancellationToken);
        }
        catch (Exception error)
        {
            return Task.FromException<T>(error);
        }
    }

    /// <summary>只保留固定合成 UTC 值，不讀主機時鐘、不擁有計時器或外部工作。</summary>
    internal sealed class BillingTestClock : IClock
    {
        /// <summary>當前假 UTC 瞬間，由測試案例驗證調整 D1 到 D12。</summary>
        public DateTimeOffset UtcNow { get; set; } = new(2027, 2, 1, 0, 0, 0, TimeSpan.Zero);
    }

    /// <summary>測試交易候選，只保存已隔離且可複製的純值集合。</summary>
    private sealed class State
    {
        /// <summary>同教會後台原單。</summary>
        internal Dictionary<string, BillingOrder> Orders { get; private set; } = new(StringComparer.Ordinal);
        /// <summary>同教會月結案單。</summary>
        internal Dictionary<Guid, BillingCycleSnapshot> Cycles { get; private set; } = new();
        /// <summary>同教會已發行的 D1 工作簽記。</summary>
        internal HashSet<Guid> Opened { get; private set; } = [];
        /// <summary>已提交發票事件，依事件主鍵唯一。</summary>
        internal Dictionary<Guid, BillingPaidEvent> Events { get; private set; } = new();
        /// <summary>已提交告警，依事件主鍵唯一。</summary>
        internal Dictionary<Guid, BillingIncident> Alerts { get; private set; } = new();
        /// <summary>已提交回呼和查詢診斷。</summary>
        internal Dictionary<Guid, BillingIncident> Incidents { get; private set; } = new();
        /// <summary>已提交同原單耐久意圖。</summary>
        internal Dictionary<Guid, BillingAttemptIntent> Attempts { get; private set; } = new();
        /// <summary>已提交 F4 工作。</summary>
        internal Dictionary<Guid, BillingJobIntent> Jobs { get; private set; } = new();
        /// <summary>需要查清償的到期帳單。</summary>
        internal Dictionary<BillingMonth, Guid> UnpaidPeriods { get; private set; } = new();
        /// <summary>目前已核定的租戶帳務生命週期。</summary>
        internal BillingDelinquencyState Access { get; set; }

        /// <summary>在測試唯一交易鎖內複製全部候選，避免故障回傳部分資料。</summary>
        internal State Clone() => new()
        {
            Orders = new(Orders, StringComparer.Ordinal), Cycles = new(Cycles), Opened = new(Opened), Events = new(Events),
            Alerts = new(Alerts), Incidents = new(Incidents), Attempts = new(Attempts), Jobs = new(Jobs),
            UnpaidPeriods = new(UnpaidPeriods), Access = Access
        };
    }

    /// <summary>只在一次測試回呼中借用的交易，不可被保留或透過網路。</summary>
    private sealed class Transaction(BillingTestAuthority owner, State candidate) : IBillingTransaction
    {
        /// <summary>當次固定同教會商店。</summary>
        public BillingTenantScope Scope => owner.Scope;

        /// <summary>只按本候選內的原單識別碼查找。</summary>
        public BillingOrder? FindOrder(string orderNo) => candidate.Orders.TryGetValue(orderNo, out var order) ? order : null;

        /// <summary>版本相符才暫存新狀態；例外仍會丟棄候選。</summary>
        public bool TryUpdateOrder(BillingOrder updated, long expectedVersion)
        {
            if (!candidate.Orders.TryGetValue(updated.OrderNo, out var current) || current.Version != expectedVersion) return false;
            candidate.Orders[updated.OrderNo] = updated;
            return true;
        }

        /// <summary>模擬發票資料層故障或以相同正式主鍵拒絕重複。</summary>
        public void StagePaidEvent(BillingPaidEvent message)
        {
            if (owner.FailInvoiceEvent) throw new InvalidOperationException("Synthetic outbox failure.");
            candidate.Events.Add(message.EventId, message);
        }

        /// <summary>仿照正式權威同行為的冪等資料表及告警意圖。</summary>
        public void RecordIncident(BillingIncident incident, bool alert)
        {
            candidate.Incidents[incident.Id] = incident;
            if (alert) candidate.Alerts[incident.Id] = incident;
        }

        /// <summary>依正式帳期主鍵讀目前交易候選。</summary>
        public BillingCycleSnapshot? FindCycle(Guid cycleId) => candidate.Cycles.TryGetValue(cycleId, out var data) ? data : null;

        /// <summary>帳款與原商戶訂單一起建立，靠字典 Add 模擬資料庫唯一鍵。</summary>
        public void CreateCycle(BillingCycleSnapshot cycle)
        {
            candidate.Cycles.Add(cycle.Id, cycle);
            candidate.Orders.Add(cycle.OrderNo, new BillingOrder(cycle.Id, Scope, cycle.OrderNo, cycle.Input.Due, 1));
        }

        /// <summary>傳回當次測試注入的收件候選，核心須獨立查驗。</summary>
        public IReadOnlyList<BillingContact> ReadBillingContacts() => owner.Contacts;

        /// <summary>只允許首次發行 D1 工作候選。</summary>
        public bool TryMarkTimelineOpened(Guid cycleId) => candidate.Opened.Add(cycleId);

        /// <summary>F4 工作只進本測試候選，無真實排程。</summary>
        public void StageJob(BillingJobIntent intent) => candidate.Jobs.Add(intent.Id, intent);

        /// <summary>原商戶訂單暫存的唯一付款意圖，無真的銀行操作。</summary>
        public void StageAttempt(BillingAttemptIntent intent) => candidate.Attempts.Add(intent.Id, intent);

        /// <summary>只有存在的合成嘗試且測試指定關閉才准後續以同單查詢落實重試。</summary>
        public bool IsAttemptTransportClosed(Guid billId, int sequence) => owner.AttemptIsClosed &&
            candidate.Attempts.Values.Any(intent => intent.BillId == billId && intent.Sequence == sequence);

        /// <summary>標記當次到期帳單，保留原期次資料。</summary>
        public void MarkUnpaidPeriod(BillingMonth period, Guid billId) => candidate.UnpaidPeriods.Add(period, billId);

        /// <summary>依已到期帳期及原單實際付款狀態查清償，不讀未進 D12 的未付款。</summary>
        public bool HasUnpaidDelinquency(BillingMonth? period = null) =>
            candidate.UnpaidPeriods.Any(pair => (!period.HasValue || pair.Key == period.Value) &&
                candidate.Orders.Values.Any(order => order.BillId == pair.Value && order.Status != BillingPaymentStatus.Paid));

        /// <summary>讀本測試同教會已核定帳務狀態。</summary>
        public BillingDelinquencyState ReadDelinquency() => candidate.Access;

        /// <summary>更換當次待提交的帳務狀態，不向外部換宮格。</summary>
        public void SaveDelinquency(BillingDelinquencyState state) => candidate.Access = state;
    }
}
