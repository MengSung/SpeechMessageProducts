/*
 * 檔案整體說明
 *
 * 目的與定位：提供 G3-4 核心測試專用的權威交易替身，以合成員工、授權與 F9 決定執行實際核心服務。
 * 主要功能與流程：每次呼叫在測試 owner 內複製候選，整批提交後才交換；模擬唯一鍵、CAS 及故障後回復。
 * 使用邊界與維護：不在產品註冊；不佔用外部連線、檔案、排程或背景工作。鎖僅保護當次測試物件，無全域狀態。
 * 失敗與驗證：可撤銷 F9 權限或令特定意圖寫入失敗，供測試斷言無部分提交、同案只入帳一次及跨租戶無資料。
 */
using SpeechMessageProducts.GoodShepherd.Core.Calendar;
using SpeechMessageProducts.GoodShepherd.Core.Leave;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Leave;

/// <summary>以測試物件為唯一 owner 的可決定權威，可檢查完整提交狀態及注入指定交易故障。</summary>
internal sealed class LeaveTestAuthority : ILeaveAuthority
{
    private readonly object gate = new();
    private readonly int? secondThreshold;
    private State state = new();
    private readonly Dictionary<Guid, F9Decision> decisions = new();

    /// <summary>每個測試擁有隔離的權威、四個角色及各自唯一的識別。</summary>
    internal LeaveTestAuthority(int? secondThreshold = null, Guid? employeeContactId = null, Guid? deputyContactId = null)
    {
        this.secondThreshold = secondThreshold;
        var tenant = Guid.NewGuid();
        Employee = new LeaveActorScope(tenant, employeeContactId ?? Guid.NewGuid());
        Deputy = new LeaveActorScope(tenant, deputyContactId ?? Guid.NewGuid());
        Admin = new LeaveActorScope(tenant, Guid.NewGuid());
        SecondApprover = new LeaveActorScope(tenant, Guid.NewGuid());
    }

    /// <summary>每個測試 owner 的正式組織替身，不共用跨測試資料。</summary>
    internal Guid OrganizationId { get; } = Guid.NewGuid();

    /// <summary>合成教會當下時區，測試在交易完成後改值以驗證重播保留案單原時區。</summary>
    internal string IanaTimeZoneId { get; set; } = "Asia/Taipei";

    /// <summary>注入錯置的教會或同工範圍，驗證當次受權申請沒有產生部分列或意圖。</summary>
    internal CalendarScope? CalendarScopeOverride { get; set; }

    /// <summary>同教會測試申請者。</summary>
    internal LeaveActorScope Employee { get; }

    /// <summary>同教會合成同工及代理者。</summary>
    internal LeaveActorScope Deputy { get; }

    /// <summary>已核定由直屬主管與停班管理員兼任的合成角色。</summary>
    internal LeaveActorScope Admin { get; }

    /// <summary>只負責第二層已核定審核的合成角色。</summary>
    internal LeaveActorScope SecondApprover { get; }

    /// <summary>模擬權威已撤銷 F9 主體職能，下一次交易即時拒絕。</summary>
    internal bool RevokeF9 { get; set; }

    /// <summary>模擬通知資料層失敗，交易候選不得提交。</summary>
    internal bool FailTyphoonNotification { get; set; }

    /// <summary>觀察本測試已提交完整案單。</summary>
    internal IReadOnlyCollection<LeaveRequestSnapshot> Requests => state.Requests.Values;

    /// <summary>觀察本測試已提交建卡意圖。</summary>
    internal IReadOnlyCollection<LeaveF9ApprovalIntent> ApprovalIntents => state.Approvals.Values;

    /// <summary>觀察本測試已提交的排班封鎖意圖。</summary>
    internal IReadOnlyCollection<LeaveScheduleIntent<BlockedDateChange>> BlockedDates => state.BlockedDates.Values;

    /// <summary>觀察本測試已提交的行事曆意圖。</summary>
    internal IReadOnlyCollection<LeaveScheduleIntent<CalendarEventChange>> CalendarEvents => state.CalendarEvents.Values;

    /// <summary>觀察本測試已提交的精確分錄。</summary>
    internal IReadOnlyCollection<LeaveLedgerEntry> Ledger => state.Ledger.Values;

    /// <summary>觀察本測試已提交的固定通知意圖。</summary>
    internal IReadOnlyCollection<LeaveNotificationIntent> Notifications => state.Notifications.Values;

    /// <summary>以特定日查本測試已提交停班記錄，於回復測試讀回實驗結果。</summary>
    internal bool HasTyphoon(DateTime date) => state.Typhoons.ContainsKey(date);

    /// <summary>模擬原始分錄缺失，只有測試可故意破壞合成權威資料。</summary>
    internal void RemoveLedgerEntry(Guid id) => state.Ledger.Remove(id);

    /// <summary>建立合成 F9 的已驗決定，只認同一角色、案單、關卡及決定值；版本留給產品 CAS 驗證。</summary>
    internal LeaveApprovalDecision MakeF9Decision(LeaveActorScope actor, LeaveRequestSnapshot request, bool approved = true)
    {
        var id = Guid.NewGuid();
        decisions.Add(id, new F9Decision(actor, request.Id, request.Stage, approved));
        return new LeaveApprovalDecision(request.Id, id, request.Version, approved);
    }

    /// <summary>在合成 owner 的鎖內執行獨立候選；提交前取消及例外均沒有永久測試副作用。</summary>
    public Task<T> ExecuteAsync<T>(Guid tenantId, Func<ILeaveTransaction, T> operation, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (gate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var candidate = tenantId == Employee.TenantId ? state.Clone() : new State();
                var result = operation(new Transaction(this, candidate, tenantId));
                cancellationToken.ThrowIfCancellationRequested();
                if (tenantId == Employee.TenantId) state = candidate;
                return Task.FromResult(result);
            }
        }
        catch (OperationCanceledException)
        {
            return Task.FromCanceled<T>(cancellationToken);
        }
        catch (Exception error)
        {
            return Task.FromException<T>(error);
        }
    }

    /// <summary>合成 F9 紀錄，限測試 owner 生命週期，沒有 bearer 或其他憑證。</summary>
    private readonly record struct F9Decision(LeaveActorScope Actor, Guid RequestId, LeaveApprovalStage Stage, bool Approved);

    /// <summary>候選完整集合，所有成員均為不可變純值，提交前不暴露到其他測試操作。</summary>
    private sealed class State
    {
        /// <summary>依正式案單主鍵保存當次候選。</summary>
        internal Dictionary<Guid, LeaveRequestSnapshot> Requests { get; private set; } = new();

        /// <summary>依正式 F9 決定主鍵保存當次候選收據。</summary>
        internal Dictionary<Guid, LeaveF9DecisionReceipt> Receipts { get; private set; } = new();

        /// <summary>依正式建卡意圖主鍵保存當次候選。</summary>
        internal Dictionary<Guid, LeaveF9ApprovalIntent> Approvals { get; private set; } = new();

        /// <summary>依排班封鎖事件主鍵保存當次候選。</summary>
        internal Dictionary<Guid, LeaveScheduleIntent<BlockedDateChange>> BlockedDates { get; private set; } = new();

        /// <summary>依行事曆事件主鍵保存當次候選。</summary>
        internal Dictionary<Guid, LeaveScheduleIntent<CalendarEventChange>> CalendarEvents { get; private set; } = new();

        /// <summary>依分錄主鍵保存當次候選。</summary>
        internal Dictionary<Guid, LeaveLedgerEntry> Ledger { get; private set; } = new();

        /// <summary>依本測試教會日期保存當次停班候選。</summary>
        internal Dictionary<DateTime, TyphoonDayResult> Typhoons { get; private set; } = new();

        /// <summary>依本次稽核事件主鍵保存當次候選。</summary>
        internal Dictionary<Guid, LeaveAuditEntry> Audit { get; private set; } = new();

        /// <summary>依本次通知意圖主鍵保存當次候選。</summary>
        internal Dictionary<Guid, LeaveNotificationIntent> Notifications { get; private set; } = new();

        /// <summary>只在 owner 的交易鎖內複製完整純值集合，沒有共享可變陣列。</summary>
        internal State Clone() => new()
        {
            Requests = new(Requests), Receipts = new(Receipts), Approvals = new(Approvals), BlockedDates = new(BlockedDates),
            CalendarEvents = new(CalendarEvents), Ledger = new(Ledger), Typhoons = new(Typhoons),
            Audit = new(Audit), Notifications = new(Notifications)
        };
    }

    /// <summary>借用當次候選，離開同步回呼即失去參照，不擁有連線、排程或其他資源。</summary>
    private sealed class Transaction(LeaveTestAuthority owner, State candidate, Guid tenantId) : ILeaveTransaction
    {
        /// <summary>固定當次 transaction 的合成教會。</summary>
        public Guid TenantId { get; } = tenantId;

        /// <summary>只有測試建立的教會啟用差勤。</summary>
        public bool IsAttendanceEnabled() => TenantId == owner.Employee.TenantId;

        /// <summary>只有該教會測試配置的兩位成員為員工。</summary>
        public bool IsEmployee(Guid contactId) =>
            IsAttendanceEnabled() && (contactId == owner.Employee.ContactId || contactId == owner.Deputy.ContactId);

        /// <summary>只有已配置的管理員能執行停班登記。</summary>
        public bool CanRegisterTyphoon(Guid contactId) => IsAttendanceEnabled() && contactId == owner.Admin.ContactId;

        /// <summary>同教會申請人可讀本案，測試管理角色可讀已配置教會的測試案件。</summary>
        public bool CanReadRequest(Guid contactId, LeaveRequestSnapshot request) =>
            request.TenantId == TenantId && IsAttendanceEnabled() &&
            (contactId == request.ApplicantContactId || contactId == owner.Admin.ContactId);

        /// <summary>同階段角色、完全相符的合成 F9 事件及目前核定狀態才允許決定，不用測試輸入跳過驗證。</summary>
        public bool CanApplyF9Decision(Guid contactId, LeaveRequestSnapshot request, LeaveApprovalStage stage, LeaveApprovalDecision decision)
        {
            var expectedContact = stage switch
            {
                LeaveApprovalStage.Deputy => request.DeputyContactId,
                LeaveApprovalStage.Supervisor => owner.Admin.ContactId,
                LeaveApprovalStage.SecondApprover => owner.SecondApprover.ContactId,
                _ => Guid.Empty
            };
            return !owner.RevokeF9 && IsAttendanceEnabled() && contactId == expectedContact &&
                owner.decisions.TryGetValue(decision.ApprovalId, out var recorded) &&
                recorded == new F9Decision(new LeaveActorScope(TenantId, contactId), request.Id, stage, decision.Approved);
        }

        /// <summary>僅在同教會員工提供合成年度班表，已登記停班日期保留在教會調移。</summary>
        public LeaveCalendarSnapshot? ReadCalendar(Guid contactId, DateTime startsAtLocal, DateTime endsAtLocal) =>
            IsEmployee(contactId) ? LeaveCalculatorTests.CreateCalendar(church: candidate.Typhoons.Keys.ToDictionary(
                date => date, _ => new LeaveDayOverride(Array.Empty<LeaveWorkPeriod>(), IsTyphoonClosed: true))) : null;

        /// <summary>以這次模擬組織、教會和原員工組成送件時的可驗時區快照。</summary>
        public CalendarScope ReadCalendarScope(Guid contactId) =>
            owner.CalendarScopeOverride ?? new CalendarScope(owner.OrganizationId, TenantId, contactId, owner.IanaTimeZoneId);

        /// <summary>只提供當次假教會核定的假別政策，不把常數當產品法定值。</summary>
        public LeaveTypePolicy? FindActiveLeaveType(string leaveTypeCode) =>
            IsAttendanceEnabled() && string.Equals(leaveTypeCode, "annual", StringComparison.Ordinal)
                ? new LeaveTypePolicy("annual", 1, 1, TracksBalance: true, owner.secondThreshold) : null;

        /// <summary>按正式案單主鍵查本候選，只在本交易範圍。</summary>
        public LeaveRequestSnapshot? FindRequest(Guid requestId) =>
            candidate.Requests.TryGetValue(requestId, out var value) ? value : null;

        /// <summary>只回傳時間重疊且與至少一位相關成員有關的合成案單。</summary>
        public IReadOnlyList<LeaveRequestSnapshot> ReadOverlappingRequests(Guid applicantContactId, Guid deputyContactId,
            DateTime startsAtLocal, DateTime endsAtLocal) =>
            candidate.Requests.Values.Where(row => row.Status != LeaveRequestStatus.Rejected &&
                row.StartsAtLocal < endsAtLocal && row.EndsAtLocal > startsAtLocal &&
                (row.ApplicantContactId == applicantContactId || row.ApplicantContactId == deputyContactId ||
                 row.DeputyContactId == applicantContactId || row.DeputyContactId == deputyContactId)).ToArray();

        /// <summary>只回傳同教會尚有指定日正時數的有效案單。</summary>
        public IReadOnlyList<LeaveRequestSnapshot> ReadTyphoonCandidates(DateTime localDate) =>
            candidate.Requests.Values.Where(request => request.Status != LeaveRequestStatus.Rejected &&
                request.Days.Any(day => day.LocalDate == localDate && day.Minutes > 0)).ToArray();

        /// <summary>於合成給予時數之上依同人同假別已保存分錄聚合。</summary>
        public long ReadBalanceMinutes(Guid contactId, string leaveTypeCode) =>
            4800 + candidate.Ledger.Values.Where(entry => entry.ContactId == contactId &&
                string.Equals(entry.LeaveTypeCode, leaveTypeCode, StringComparison.Ordinal)).Sum(entry => entry.MinutesDelta);

        /// <summary>依識別讀取精確原扣款，查不到保留空值供核心停止回補。</summary>
        public LeaveLedgerEntry? FindLedgerEntry(Guid entryId) =>
            candidate.Ledger.TryGetValue(entryId, out var ledger) ? ledger : null;

        /// <summary>以字典 Add 證明同主鍵重複寫會使測試交易失敗。</summary>
        public void CreateRequest(LeaveRequestSnapshot request) => candidate.Requests.Add(request.Id, request);

        /// <summary>以原始版本為條件更換候選快照，不承認晚到的舊決定。</summary>
        public bool TryUpdateRequest(LeaveRequestSnapshot request, long expectedVersion)
        {
            if (!candidate.Requests.TryGetValue(request.Id, out var current) || current.Version != expectedVersion) return false;
            candidate.Requests[request.Id] = request;
            return true;
        }

        /// <summary>查指定 F9 稽核收據以觀察精確重送。</summary>
        public LeaveF9DecisionReceipt? FindF9Decision(Guid approvalId) =>
            candidate.Receipts.TryGetValue(approvalId, out var receipt) ? receipt : null;

        /// <summary>同一 F9 唯一鍵最多可寫入一次，測試重送應由核心驗原收據避免重寫。</summary>
        public void RecordF9Decision(LeaveF9DecisionReceipt receipt) => candidate.Receipts.Add(receipt.Decision.ApprovalId, receipt);

        /// <summary>暫存 F9 合成建卡意圖，沒有實際對外發送。</summary>
        public void StageApproval(LeaveF9ApprovalIntent intent) => candidate.Approvals.Add(intent.Id, intent);

        /// <summary>暫存線 B 合成封鎖意圖，供測試核對正負操作及案單。</summary>
        public void StageBlockedDate(LeaveScheduleIntent<BlockedDateChange> intent) => candidate.BlockedDates.Add(intent.Id, intent);

        /// <summary>暫存線 B 合成行事曆意圖，無實際外部寫入。</summary>
        public void StageCalendarEvent(LeaveScheduleIntent<CalendarEventChange> intent) => candidate.CalendarEvents.Add(intent.Id, intent);

        /// <summary>依正式唯一 ID 保存當次候選分錄。</summary>
        public void AppendLedgerEntry(LeaveLedgerEntry entry) => candidate.Ledger.Add(entry.Id, entry);

        /// <summary>讀回同教會同日期已提交的原停班回執。</summary>
        public TyphoonDayResult? FindTyphoonDay(DateTime localDate) =>
            candidate.Typhoons.TryGetValue(localDate, out var day) ? day : null;

        /// <summary>保存日期唯一的停班完整候選。</summary>
        public void RegisterTyphoonDay(TyphoonDayResult result) => candidate.Typhoons.Add(result.LocalDate, result);

        /// <summary>保存同事件唯一的稽核值，沒有任何外部輸出。</summary>
        public void AppendAudit(LeaveAuditEntry entry) => candidate.Audit.Add(entry.Id, entry);

        /// <summary>依測試需求注入通知寫入失敗，在交易提交前丟出並使全部候選被丟棄。</summary>
        public void StageNotification(LeaveNotificationIntent intent)
        {
            if (owner.FailTyphoonNotification && intent.Kind == LeaveNotificationKind.Typhoon)
                throw new InvalidOperationException("Synthetic notification intent failure.");
            candidate.Notifications.Add(intent.Id, intent);
        }
    }
}
