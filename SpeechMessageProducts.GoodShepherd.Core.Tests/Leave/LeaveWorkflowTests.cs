/*
 * 檔案整體說明
 *
 * 目的與定位：驗證 G3-4 正式核心的核准、代理、冪等、逐筆額度與颱風交易契約。
 * 主要功能與流程：每案使用獨立的合成權威及合成教會日曆，送出、模擬 F9、觀察已提交的明細及通知意圖。
 * 失敗與驗證：注入通知意圖失敗、跨教會、撤權、舊版本、相同重送鍵及併行重送，確認無部分發布或跨案存取。
 * 使用邊界與維護：權威是測試替身，沒有 D365、LINE、登入權杖、真實個資或外部資源。測試完成後放棄所有權威參照。
 */
using SpeechMessageProducts.GoodShepherd.Core.Calendar;
using SpeechMessageProducts.GoodShepherd.Core.Leave;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Leave;

/// <summary>驗證正式核心透過交易契約形成完整且互相隔離的請假結果。</summary>
public sealed class LeaveWorkflowTests
{
    /// <summary>同一個重送意圖的並行請求只可產生一張申請及一筆第一關 F9 意圖。</summary>
    [Fact]
    public async Task Leave_SameRequestKey_OneRequest()
    {
        var authority = new LeaveTestAuthority();
        var service = new LeaveRequestService(authority, new LeaveCalculator());
        var tasks = Enumerable.Range(0, 24)
            .Select(_ => Task.Run(() => service.SubmitAsync(authority.Employee, Application(authority))));
        var requests = await Task.WhenAll(tasks);

        var first = requests[0];
        Assert.All(requests, item => Assert.Equal(first.Id, item.Id));
        Assert.Single(authority.Requests);
        Assert.Single(authority.ApprovalIntents);
        var error = await Assert.ThrowsAsync<LeaveRuleException>(() =>
            service.SubmitAsync(authority.Employee, Application(authority) with { EndsAtLocal = LeaveCalculatorTests.Day(9) }));
        Assert.Equal(LeaveRuleFailure.RequestKeyConflict, error.Failure);
    }

    /// <summary>同一交易中兩筆互為代理且時間重疊的申請只可保存一張，較晚申請得出確定衝突。</summary>
    [Fact]
    public async Task Leave_MutualDeputies_Blocked()
    {
        var authority = new LeaveTestAuthority();
        var service = new LeaveRequestService(authority, new LeaveCalculator());
        await service.SubmitAsync(authority.Employee, Application(authority));

        var error = await Assert.ThrowsAsync<LeaveRuleException>(() => service.SubmitAsync(
            authority.Deputy, Application(authority, "second") with { DeputyContactId = authority.Employee.ContactId }));

        Assert.Equal(LeaveRuleFailure.Conflict, error.Failure);
        Assert.Single(authority.Requests);
    }

    /// <summary>F9 代理同意尚不發行事曆；終關才寫精確日期與正式申請身分，舊版本與重送不重複扣款。</summary>
    [Fact]
    public async Task Leave_OnLeave_NotScheduledForService()
    {
        var authority = new LeaveTestAuthority();
        var service = new LeaveRequestService(authority, new LeaveCalculator());
        var pending = await service.SubmitAsync(authority.Employee, Application(authority));
        var supervisor = await AdvanceAsync(authority, service, authority.Deputy, pending);
        Assert.Empty(authority.BlockedDates);
        Assert.Equal(LeaveApprovalStage.Supervisor, supervisor.Stage);

        var approval = authority.MakeF9Decision(authority.Admin, supervisor);
        var stale = await Assert.ThrowsAsync<LeaveRuleException>(() =>
            service.DecideAsync(authority.Admin, approval with { ExpectedVersion = pending.Version }));
        Assert.Equal(LeaveRuleFailure.StaleDecision, stale.Failure);
        Assert.Equal(LeaveDecisionReadiness.Ready, await service.ValidateDecisionAsync(authority.Admin, approval));
        var approved = await service.DecideAsync(authority.Admin, approval);
        Assert.Equal(LeaveDecisionReadiness.AlreadyApplied, await service.ValidateDecisionAsync(authority.Admin, approval));
        Assert.Equal(approved.Version, (await service.DecideAsync(authority.Admin, approval)).Version);
        Assert.Equal(LeaveRequestStatus.Approved, approved.Status);

        var date = Assert.Single(authority.BlockedDates);
        Assert.Equal(approved.Id, date.RequestId);
        Assert.Equal(authority.OrganizationId, date.Change.Scope.OrganizationId);
        Assert.Equal(authority.Employee.TenantId, date.Change.Scope.ChurchId);
        Assert.Equal(authority.Employee.ContactId, date.Change.Scope.ContactId);
        Assert.Equal(LeaveCalculatorTests.Day(8), date.Change.StartsOn.ToDateTime());
        Assert.True(date.Change.Active);
        Assert.Equal(new CalendarSource(CalendarSourceKind.ApprovedLeave, Assert.Single(approved.Days).Id), date.Change.Source);
        var calendar = Assert.Single(authority.CalendarEvents).Change;
        Assert.Equal(date.Change.Source, calendar.Source);
        Assert.Equal(CalendarAudience.Self, calendar.Audience);
        Assert.Equal("請假", calendar.Name);
        Assert.Equal(approved.Version, calendar.SourceVersion);
        Assert.Equal(-480, Assert.Single(authority.Ledger).MinutesDelta);
    }

    /// <summary>金額門檻啟用第二層，第一層不能在第二層替代審核，撤權也不能沿用先前結果。</summary>
    [Fact]
    public async Task Leave_SecondApprovalAndCurrentAuthorization()
    {
        var authority = new LeaveTestAuthority(secondThreshold: 480);
        var service = new LeaveRequestService(authority, new LeaveCalculator());
        var pending = await service.SubmitAsync(authority.Employee, Application(authority));
        var supervisor = await AdvanceAsync(authority, service, authority.Deputy, pending);
        var second = await AdvanceAsync(authority, service, authority.Admin, supervisor);
        Assert.Equal(LeaveApprovalStage.SecondApprover, second.Stage);
        Assert.Empty(authority.BlockedDates);

        var decision = authority.MakeF9Decision(authority.SecondApprover, second);
        authority.RevokeF9 = true;
        await Assert.ThrowsAsync<LeaveRuleException>(() => service.DecideAsync(authority.SecondApprover, decision));
        Assert.Empty(authority.Ledger);
        authority.RevokeF9 = false;
        Assert.Equal(LeaveRequestStatus.Approved, (await service.DecideAsync(authority.SecondApprover, decision)).Status);
    }

    /// <summary>颱風登記歸零退還並保留案單原時區；通知故障時完整回復。反序投入線 B 替身以證明遲到核准不能覆蓋撤除。</summary>
    [Fact]
    public async Task Leave_TyphoonDay_HoursReturnedAndNotified()
    {
        var authority = new LeaveTestAuthority();
        var service = new LeaveRequestService(authority, new LeaveCalculator());
        var pending = await service.SubmitAsync(authority.Employee, Application(authority));
        var supervisor = await AdvanceAsync(authority, service, authority.Deputy, pending);
        await AdvanceAsync(authority, service, authority.Admin, supervisor);
        var typhoon = new TyphoonDayService(authority);
        var date = LeaveCalculatorTests.Day(8);

        authority.FailTyphoonNotification = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => typhoon.RegisterAsync(authority.Admin, date));
        Assert.Equal(480, Assert.Single((await service.GetAsync(authority.Employee, pending.Id))!.Days).Minutes);
        Assert.Single(authority.Ledger);
        Assert.False(authority.HasTyphoon(date));

        authority.IanaTimeZoneId = "Asia/Tokyo";
        authority.FailTyphoonNotification = false;
        var receipt = await typhoon.RegisterAsync(authority.Admin, date);
        Assert.Equal(480, receipt.ReturnedMinutes);
        Assert.Equal(1, receipt.AffectedRequests);
        Assert.Equal(0, Assert.Single((await service.GetAsync(authority.Employee, pending.Id))!.Days).Minutes);
        Assert.Equal(new[] { -480, 480 }, authority.Ledger.Select(entry => entry.MinutesDelta));
        var notice = Assert.Single(authority.Notifications, intent => intent.Kind == LeaveNotificationKind.Typhoon);
        Assert.Equal(pending.Id, notice.RequestId);
        Assert.Equal(authority.Employee.ContactId, notice.ContactId);
        Assert.Equal(480, notice.ReturnedMinutes);
        Assert.True((await typhoon.RegisterAsync(authority.Admin, date)).AlreadyRegistered);
        Assert.Equal(2, authority.Ledger.Count);
        Assert.Single(authority.Notifications, intent => intent.Kind == LeaveNotificationKind.Typhoon);
        var added = Assert.Single(authority.BlockedDates, item => item.Change.Active).Change;
        var removed = Assert.Single(authority.BlockedDates, item => !item.Change.Active).Change;
        Assert.Equal(date, removed.StartsOn.ToDateTime());
        Assert.Equal(added.GetBlockedDateId(), removed.GetBlockedDateId());
        Assert.True(removed.SourceVersion > added.SourceVersion);
        var scheduled = Assert.Single(authority.CalendarEvents, item => item.Change.Status == CalendarEventStatus.Scheduled).Change;
        var cancelled = Assert.Single(authority.CalendarEvents, item => item.Change.Status == CalendarEventStatus.Cancelled).Change;
        Assert.Equal(removed.SourceVersion, cancelled.SourceVersion);
        Assert.Equal(scheduled.GetEventKey(), cancelled.GetEventKey());
        Assert.Equal("Asia/Taipei", cancelled.Scope.IanaTimeZoneId);
        Assert.Equal(scheduled.StartsAt.Value, cancelled.StartsAt.Value);
        Assert.Equal(scheduled.EndsAt.Value, cancelled.EndsAt.Value);

        using var calendar = new InMemoryCalendarStore(2);
        Assert.Equal(CalendarWriteOutcome.Applied, (await calendar.ApplyAsync(cancelled, default)).Outcome);
        Assert.Equal(CalendarWriteOutcome.StaleSource, (await calendar.ApplyAsync(scheduled, default)).Outcome);
        Assert.Equal(CalendarWriteOutcome.Applied, (await calendar.ApplyAsync(removed, default)).Outcome);
        Assert.Equal(CalendarWriteOutcome.StaleSource, (await calendar.ApplyAsync(added, default)).Outcome);
    }

    /// <summary>以合成正式 ID 測試相同內容的逐筆加總，重複 ID 或混入另一教會資料會拒絕整集合。</summary>
    [Fact]
    public void Leave_LedgerIsSumOfEntries()
    {
        var authority = new LeaveTestAuthority();
        var account = authority.Employee;
        var entries = new[]
        {
            new LeaveLedgerEntry(Guid.NewGuid(), account.TenantId, account.ContactId, "annual", LeaveLedgerKind.Grant, 1200),
            new LeaveLedgerEntry(Guid.NewGuid(), account.TenantId, account.ContactId, "annual", LeaveLedgerKind.Use, -360),
            new LeaveLedgerEntry(Guid.NewGuid(), account.TenantId, account.ContactId, "annual", LeaveLedgerKind.Return, 60),
            new LeaveLedgerEntry(Guid.NewGuid(), account.TenantId, account.ContactId, "annual", LeaveLedgerKind.Settlement, -300)
        };

        Assert.Equal(600, LeaveLedgerService.CalculateBalanceMinutes(account, "annual", entries));
        Assert.Throws<InvalidOperationException>(() =>
            LeaveLedgerService.CalculateBalanceMinutes(account, "annual", [entries[0], entries[0]]));
        Assert.Throws<InvalidOperationException>(() =>
            LeaveLedgerService.CalculateBalanceMinutes(account, "annual", [entries[0] with { TenantId = Guid.NewGuid() }]));
    }

    /// <summary>非員工提交及非管理員颱風登記應被拒絕，其他教會不可讀取或利用相同請求鍵發現本案。</summary>
    [Fact]
    public async Task Leave_EmployeeAndTenantIsolation()
    {
        var authority = new LeaveTestAuthority();
        var service = new LeaveRequestService(authority, new LeaveCalculator());
        var pending = await service.SubmitAsync(authority.Employee, Application(authority));
        var outsider = new LeaveActorScope(Guid.NewGuid(), authority.Employee.ContactId);
        Assert.Null(await service.GetAsync(outsider, pending.Id));
        await Assert.ThrowsAsync<LeaveRuleException>(() => service.SubmitAsync(
            new LeaveActorScope(authority.Employee.TenantId, Guid.NewGuid()), Application(authority)));
        await Assert.ThrowsAsync<LeaveRuleException>(() =>
            new TyphoonDayService(authority).RegisterAsync(authority.Employee, LeaveCalculatorTests.Day(8)));
        Assert.Single(authority.Requests);
    }

    /// <summary>兩間教會同時由相同合成 Contact 與重試鍵提交，持續交錯讀寫保持案單和副作用隔離。</summary>
    [Fact]
    public async Task Leave_ConcurrentTenantsWithSameContactAndKeyRemainIsolated()
    {
        var first = new LeaveTestAuthority();
        var second = new LeaveTestAuthority(employeeContactId: first.Employee.ContactId, deputyContactId: first.Deputy.ContactId);
        var service = new LeaveRequestService(new TwoTenantAuthority(first, second), new LeaveCalculator());

        var pairs = await Task.WhenAll(Enumerable.Range(0, 24).Select(_ => Task.Run(async () =>
        {
            var a = await service.SubmitAsync(first.Employee, Application(first));
            var b = await service.SubmitAsync(second.Employee, Application(second));
            Assert.Null(await service.GetAsync(first.Employee, b.Id));
            Assert.Null(await service.GetAsync(second.Employee, a.Id));
            return (a, b);
        })));

        var firstRow = Assert.Single(first.Requests);
        var secondRow = Assert.Single(second.Requests);
        Assert.NotEqual(firstRow.Id, secondRow.Id);
        Assert.All(pairs, pair =>
        {
            Assert.Equal(firstRow.Id, pair.a.Id);
            Assert.Equal(first.Employee.TenantId, pair.a.TenantId);
            Assert.Equal(secondRow.Id, pair.b.Id);
            Assert.Equal(second.Employee.TenantId, pair.b.TenantId);
        });
        Assert.Single(first.ApprovalIntents);
        Assert.Single(second.ApprovalIntents);
    }

    /// <summary>同一 F9 終關決定在競爭下仍只有一份分錄、日期投影及最終通知。</summary>
    [Fact]
    public async Task Leave_ConcurrentFinalDecisionCommitsOnlyOneEffectSet()
    {
        var authority = new LeaveTestAuthority();
        var service = new LeaveRequestService(authority, new LeaveCalculator());
        var pending = await service.SubmitAsync(authority.Employee, Application(authority));
        var supervisor = await AdvanceAsync(authority, service, authority.Deputy, pending);
        var decision = authority.MakeF9Decision(authority.Admin, supervisor);

        var responses = await Task.WhenAll(Enumerable.Range(0, 24)
            .Select(_ => Task.Run(() => service.DecideAsync(authority.Admin, decision))));

        Assert.All(responses, item => Assert.Equal(LeaveRequestStatus.Approved, item.Status));
        Assert.Single(authority.Ledger);
        Assert.Single(authority.BlockedDates);
        Assert.Single(authority.CalendarEvents);
        Assert.Single(authority.Notifications);
    }

    /// <summary>已核准案的原扣款若缺失，停班處理不得用案單分鐘憑空建立回補或部分登記。</summary>
    [Fact]
    public async Task Leave_TyphoonMissingDebitCannotCreateCredit()
    {
        var authority = new LeaveTestAuthority();
        var service = new LeaveRequestService(authority, new LeaveCalculator());
        var pending = await service.SubmitAsync(authority.Employee, Application(authority));
        var supervisor = await AdvanceAsync(authority, service, authority.Deputy, pending);
        await AdvanceAsync(authority, service, authority.Admin, supervisor);
        authority.RemoveLedgerEntry(Assert.Single(authority.Ledger).Id);
        var date = LeaveCalculatorTests.Day(8);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new TyphoonDayService(authority).RegisterAsync(authority.Admin, date));

        Assert.Empty(authority.Ledger);
        Assert.False(authority.HasTyphoon(date));
        Assert.Equal(480, Assert.Single((await service.GetAsync(authority.Employee, pending.Id))!.Days).Minutes);
        Assert.DoesNotContain(authority.Notifications, item => item.Kind == LeaveNotificationKind.Typhoon);
    }

    /// <summary>權威行事曆回執若錯置教會或本人，送件須完整回復，沒有 F9、日曆或額度副作用。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Leave_MismatchedCalendarScopeDoesNotPublishRequest(bool anotherChurch)
    {
        var authority = new LeaveTestAuthority();
        var service = new LeaveRequestService(authority, new LeaveCalculator());
        var contact = authority.Employee;
        authority.CalendarScopeOverride = new CalendarScope(authority.OrganizationId,
            anotherChurch ? Guid.NewGuid() : contact.TenantId,
            anotherChurch ? contact.ContactId : Guid.NewGuid(), "Asia/Taipei");

        await Assert.ThrowsAsync<ArgumentException>(() => service.SubmitAsync(contact, Application(authority)));
        Assert.Empty(authority.Requests);
        Assert.Empty(authority.ApprovalIntents);
        Assert.Empty(authority.BlockedDates);
        Assert.Empty(authority.CalendarEvents);
        Assert.Empty(authority.Ledger);
    }

    /// <summary>讓測試透過同一服務實例操作兩個獨立合成教會，僅依已驗的租戶範圍轉交。</summary>
    private sealed class TwoTenantAuthority(LeaveTestAuthority first, LeaveTestAuthority second) : ILeaveAuthority
    {
        /// <summary>固定路由兩個已建立的合成教會，不保留交易回呼或資源。</summary>
        public Task<T> ExecuteAsync<T>(Guid tenantId, Func<ILeaveTransaction, T> operation, CancellationToken cancellationToken) =>
            tenantId == second.Employee.TenantId
                ? second.ExecuteAsync(tenantId, operation, cancellationToken)
                : first.ExecuteAsync(tenantId, operation, cancellationToken);
    }

    /// <summary>以當次假權威註冊 F9 的確切決定，正式服務消費該決定並執行產品 CAS。</summary>
    private static Task<LeaveRequestSnapshot> AdvanceAsync(LeaveTestAuthority authority, LeaveRequestService service,
        LeaveActorScope actor, LeaveRequestSnapshot request) =>
        service.DecideAsync(actor, authority.MakeF9Decision(actor, request));

    /// <summary>建構一個八小時合成班日，刻意讓不同重試共用同一份純值輸入。</summary>
    private static LeaveApplication Application(LeaveTestAuthority authority, string key = "first") =>
        new(key, "annual", authority.Deputy.ContactId, LeaveCalculatorTests.Day(8).AddHours(9), LeaveCalculatorTests.Day(8).AddHours(18));
}
