/*
 * 檔案整體說明
 *
 * 目的與定位：以合成教會、場地、申請人及假時鐘保護 G3-2 的場地與資源借用契約。
 *
 * 主要功能與流程：檢查同時段並行、重送、預約交易回滾、退回或取消、舊 F9 卡片、24 與 48 小時、
 * 保留逾期及有界替代時段。兩教會共用合成輸入 GUID，但各有自己的正式業務識別及占用範圍。
 *
 * 使用邊界與維護：測試擁有每筆合成資料及並行閘門，最後等待所有工作完成。使用測試專用權威替身，
 * 以正式快照、唯一鎖及具名意圖為斷言，結果只驗證 Core 契約，行事曆使用有界程序內 writer，沒有 Dataverse、LINE 或服務連線。
 */
using System.Globalization;
using SpeechMessageProducts.GoodShepherd.Core.Calendar;
using SpeechMessageProducts.GoodShepherd.Core.Venue;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Venue;

/// <summary>驗證場地服務、權威 CAS 邊界與排程決定，所有替身只在各測試方法內存活。</summary>
public sealed class VenueBookingTests
{
    /// <summary>同教會兩人搶重疊時段只有一筆提交；另一教會同場地識別並行獨立，且不同鍵補位不會遇到殘留鎖。</summary>
    [Fact]
    public async Task Venue_ConcurrentSameSlot_OneBooking()
    {
        var fixture = new Fixture();
        var firstRequest = fixture.Request();
        var secondRequest = fixture.Request();
        var actorB = new VenueActor(Guid.NewGuid(), fixture.Applicant.ContactId);
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ct = CancellationToken.None;
        async Task<VenueBookingResult> RunAsync(VenueActor actor, VenueBookingRequest request)
        {
            await gate.Task;
            return await fixture.Service.CreateAsync(actor, request, ct);
        }

        var calls = new[]
        {
            RunAsync(fixture.Applicant, firstRequest),
            RunAsync(fixture.Applicant with { ContactId = Guid.NewGuid() }, secondRequest),
            RunAsync(actorB, firstRequest),
        };
        gate.SetResult(true);
        var results = await Task.WhenAll(calls);
        Assert.Single(results.Take(2), result => result.Outcome == VenueBookingOutcome.Created);
        Assert.Single(results.Take(2), result => result.Outcome == VenueBookingOutcome.Conflict);
        Assert.Equal(VenueBookingOutcome.Created, results[2].Outcome);
        Assert.Equal(4, fixture.Store.LockCount);
        var other = Assert.IsType<VenueBookingSnapshot>(results[2].Booking);
        Assert.Null(await fixture.Service.GetMineAsync(fixture.Applicant, other.BookingId, ct));
        Assert.Equal(actorB.TenantId, other.TenantId);
        var retry = await fixture.Service.CreateAsync(actorB, firstRequest, ct);
        Assert.Equal(VenueBookingOutcome.Existing, retry.Outcome);
        Assert.Equal(other.BookingId, retry.Booking?.BookingId);
    }

    /// <summary>注入建立交易在第二格失敗，斷言沒有占用也沒有資料列，沿原請求鍵重試成功。</summary>
    [Fact]
    public async Task Venue_AtomicFault_NoPartialBookingOrLock()
    {
        var fixture = new Fixture();
        var request = fixture.Request();
        fixture.Store.FailCreateAfterFirstSlot = true;
        await Assert.ThrowsAsync<IOException>(() => fixture.Service.CreateAsync(fixture.Applicant, request, CancellationToken.None));
        Assert.Equal(0, fixture.Store.LockCount);
        Assert.Equal(0, fixture.Store.BookingCount);

        fixture.Store.FailCreateAfterFirstSlot = false;
        var original = await fixture.Service.CreateAsync(fixture.Applicant, request, CancellationToken.None);
        Assert.Equal(VenueBookingOutcome.Created, original.Outcome);
        Assert.Equal(2, fixture.Store.LockCount);
    }

    /// <summary>退回及本人取消均比對原案與版本一次釋放全部占用。異教會與其他同工不能取消，核准的行事曆以同案移除。</summary>
    [Fact]
    public async Task Venue_RejectOrCancel_ReleasesHold()
    {
        var fixture = new Fixture();
        var ct = CancellationToken.None;
        var first = await fixture.CreateAsync();
        Assert.Equal(2, fixture.Store.LockCount);
        var reject = await fixture.BindAsync(first, approve: false);
        Assert.Equal(VenueMutationOutcome.Applied, await fixture.Service.ApplyApprovalAsync(reject, ct));
        Assert.Equal(0, fixture.Store.LockCount);
        Assert.Equal(VenueMutationOutcome.AlreadyProcessed, await fixture.Service.ApplyApprovalAsync(reject, ct));
        var second = await fixture.CreateAsync();
        var approve = await fixture.BindAsync(second, approve: true);
        Assert.Equal(VenueMutationOutcome.Applied, await fixture.Service.ApplyApprovalAsync(approve, ct));
        var approved = Assert.IsType<VenueBookingSnapshot>(await fixture.Service.GetMineAsync(fixture.Applicant, second.BookingId, ct));
        var other = fixture.Applicant with { ContactId = Guid.NewGuid() };
        Assert.Equal(VenueMutationOutcome.NotFound, await fixture.Service.CancelAsync(other, approved.BookingId, approved.Version, ct));
        Assert.Equal(2, fixture.Store.LockCount);
        Assert.Equal(VenueMutationOutcome.Applied,
            await fixture.Service.CancelAsync(fixture.Applicant, approved.BookingId, approved.Version, ct));
        Assert.Equal(0, fixture.Store.LockCount);
        var calendarUpsert = Assert.Single(fixture.Store.Intents, intent => intent.Kind == VenueIntentKind.UpsertCalendar);
        var calendarRemove = Assert.Single(fixture.Store.Intents, intent => intent.Kind == VenueIntentKind.RemoveCalendar);
        Assert.Equal(second.BookingId, calendarUpsert.BookingId);
        Assert.Equal(calendarUpsert.BookingId, calendarRemove.BookingId);
        Assert.Equal(approved.TenantId, calendarRemove.TenantId);
    }

    /// <summary>取消回應遺失後，用原版本重送只確認本人同次取消，其他版本不能改寫新案或再次釋放時段。</summary>
    [Fact]
    public async Task Venue_CancelReplayAcknowledgesOnlyOriginalVersion()
    {
        var fixture = new Fixture();
        var booking = await fixture.CreateAsync();
        var ct = CancellationToken.None;
        Assert.Equal(VenueMutationOutcome.Applied,
            await fixture.Service.CancelAsync(fixture.Applicant, booking.BookingId, booking.Version, ct));

        Assert.Equal(VenueMutationOutcome.AlreadyProcessed,
            await fixture.Service.CancelAsync(fixture.Applicant, booking.BookingId, booking.Version, ct));
        Assert.Equal(VenueMutationOutcome.Stale,
            await fixture.Service.CancelAsync(fixture.Applicant, booking.BookingId, booking.Version + 1, ct));
        Assert.Equal(0, fixture.Store.LockCount);
    }

    /// <summary>注入錯簽核事件、錯版本、異租戶及送出後撤銷權限，確定任何舊或已撤權決定均無法提交。</summary>
    [Fact]
    public async Task Venue_StaleFlexButton_Safe()
    {
        var fixture = new Fixture();
        var booking = await fixture.CreateAsync();
        var approve = await fixture.BindAsync(booking, approve: true);
        var ct = CancellationToken.None;
        Assert.Equal(VenueMutationOutcome.Stale, await fixture.Service.ApplyApprovalAsync(
            approve with { ApprovalId = Guid.NewGuid() }, ct));
        Assert.Equal(VenueMutationOutcome.Stale, await fixture.Service.ApplyApprovalAsync(
            approve with { ExpectedVersion = approve.ExpectedVersion - 1 }, ct));
        Assert.Equal(VenueMutationOutcome.NotFound, await fixture.Service.ApplyApprovalAsync(
            approve with { TenantId = Guid.NewGuid() }, ct));
        Assert.Equal(VenueMutationOutcome.Ready, await fixture.Service.ValidateApprovalAsync(approve, ct));

        fixture.Store.RevokeApproverAtCommit = true;
        Assert.Equal(VenueMutationOutcome.Forbidden, await fixture.Service.ApplyApprovalAsync(approve, ct));
        Assert.Equal(2, fixture.Store.LockCount);
        var pending = await fixture.Service.GetMineAsync(fixture.Applicant, booking.BookingId, ct);
        Assert.Equal(VenueBookingState.Pending, pending?.State);
        Assert.DoesNotContain(fixture.Store.Intents, intent => intent.Kind == VenueIntentKind.UpsertCalendar);
    }

    /// <summary>原已完成 F9 回呼只對仍具同案授權的承辦人顯示原結果，未知同工不得得知已處理。</summary>
    [Fact]
    public async Task Venue_FinalReplayRequiresCurrentApprover()
    {
        var fixture = new Fixture();
        var booking = await fixture.CreateAsync();
        var approve = await fixture.BindAsync(booking, approve: true);
        var ct = CancellationToken.None;
        Assert.Equal(VenueMutationOutcome.Applied, await fixture.Service.ApplyApprovalAsync(approve, ct));
        var outsider = approve with { ApproverContactId = Guid.NewGuid() };

        Assert.Equal(VenueMutationOutcome.Forbidden, await fixture.Service.ValidateApprovalAsync(outsider, ct));
        Assert.Equal(VenueMutationOutcome.Forbidden, await fixture.Service.ApplyApprovalAsync(outsider, ct));
        Assert.Equal(VenueMutationOutcome.AlreadyProcessed, await fixture.Service.ApplyApprovalAsync(approve, ct));
        Assert.Single(fixture.Store.Intents, intent => intent.Kind == VenueIntentKind.UpsertCalendar);
    }

    /// <summary>假時鐘精確推進 24 及 48 小時，比對提醒一次、上移一次，原簽核卡在上移後失效且維持待簽核。</summary>
    [Fact]
    public async Task Venue_Escalation24h48h()
    {
        var fixture = new Fixture();
        var booking = await fixture.CreateAsync();
        var previous = await fixture.BindAsync(booking, approve: true);
        var job = new BookingEscalationJob(fixture.Store, () => fixture.Now);
        var ct = CancellationToken.None;
        fixture.Now = booking.CreatedAtUtc.AddHours(24).AddTicks(-1);
        Assert.Equal(VenueMutationOutcome.NotDue, await job.RunAsync(booking.TenantId, booking.BookingId, ct));
        fixture.Now = booking.CreatedAtUtc.AddHours(24);
        Assert.Equal(VenueMutationOutcome.Applied, await job.RunAsync(booking.TenantId, booking.BookingId, ct));
        Assert.Equal(VenueMutationOutcome.Ready, await fixture.Service.ValidateApprovalAsync(previous, ct));
        Assert.Equal(VenueMutationOutcome.NotDue, await job.RunAsync(booking.TenantId, booking.BookingId, ct));
        fixture.Now = booking.CreatedAtUtc.AddHours(48);
        Assert.Equal(VenueMutationOutcome.Applied, await job.RunAsync(booking.TenantId, booking.BookingId, ct));
        Assert.Equal(VenueMutationOutcome.Stale, await fixture.Service.ApplyApprovalAsync(previous, ct));
        Assert.Equal(VenueMutationOutcome.NotDue, await job.RunAsync(booking.TenantId, booking.BookingId, ct));
        Assert.Single(fixture.Store.Intents, intent => intent.Kind == VenueIntentKind.RemindApprovers);
        Assert.Single(fixture.Store.Intents, intent => intent.Kind == VenueIntentKind.EscalateApproval);
        Assert.DoesNotContain(fixture.Store.Intents, intent => intent.Kind == VenueIntentKind.UpsertCalendar);
        var pending = await fixture.Service.GetMineAsync(fixture.Applicant, booking.BookingId, ct);
        Assert.Equal(VenueBookingState.Pending, pending?.State);
        Assert.Equal(2, pending?.EscalationStage);
        Assert.NotNull(pending);
        Assert.Equal(VenueMutationOutcome.Stale, await fixture.Service.BindApprovalAsync(
            pending.TenantId, pending.BookingId, previous.ApprovalId, pending.Version, ct));
        var replacement = await fixture.BindAsync(pending, approve: true);
        Assert.Equal(VenueMutationOutcome.Ready, await fixture.Service.ValidateApprovalAsync(replacement, ct));
        Assert.Equal(VenueMutationOutcome.Stale, await fixture.Service.ApplyApprovalAsync(previous, ct));
    }

    /// <summary>逾期工作精確核對租戶及案件，從期限開始刪除原案全部時段；過期 F9 決定及重跑不能再改狀態。</summary>
    [Fact]
    public async Task Venue_HoldExpired_LocksReleased()
    {
        var fixture = new Fixture();
        var booking = await fixture.CreateAsync();
        var approval = await fixture.BindAsync(booking, approve: true);
        var job = new HoldExpiryJob(fixture.Store, () => fixture.Now);
        var ct = CancellationToken.None;
        fixture.Now = booking.HoldExpiresAtUtc.AddTicks(-1);
        Assert.Equal(VenueMutationOutcome.NotDue, await job.RunAsync(booking.TenantId, booking.BookingId, ct));
        Assert.Equal(2, fixture.Store.LockCount);
        fixture.Now = booking.HoldExpiresAtUtc;
        Assert.Equal(VenueMutationOutcome.NotFound, await job.RunAsync(Guid.NewGuid(), booking.BookingId, ct));
        Assert.Equal(VenueMutationOutcome.Expired, await fixture.Service.ApplyApprovalAsync(approval, ct));
        Assert.Equal(VenueMutationOutcome.Applied, await job.RunAsync(booking.TenantId, booking.BookingId, ct));
        Assert.Equal(0, fixture.Store.LockCount);
        Assert.Equal(VenueMutationOutcome.NotDue, await job.RunAsync(booking.TenantId, booking.BookingId, ct));
        var expired = await fixture.Service.GetMineAsync(fixture.Applicant, booking.BookingId, ct);
        Assert.Equal(VenueBookingState.Expired, expired?.State);
    }

    /// <summary>衝突只提供原場地的有限空檔，跳過既有行事曆，並保持相同長度、半小時對齊及台北文化無關格式。</summary>
    [Fact]
    public async Task Venue_Conflict_SuggestsAlternatives()
    {
        var fixture = new Fixture();
        var first = await fixture.CreateAsync();
        fixture.Store.AddCalendarSlot(first.TenantId, first.ResourceId, SlotKey.FromInstant(first.EndsAt));
        var result = await fixture.Service.CreateAsync(fixture.Applicant, fixture.Request(), CancellationToken.None);
        Assert.Equal(VenueBookingOutcome.Conflict, result.Outcome);
        Assert.Null(result.Booking);
        Assert.Equal(3, result.Alternatives.Count);
        var alternative = result.Alternatives[0];
        Assert.Equal(first.EndsAt.AddMinutes(30), alternative.StartsAt);
        Assert.All(result.Alternatives, item => Assert.Equal(first.EndsAt - first.StartsAt, item.EndsAt - item.StartsAt));
        Assert.Equal(1, fixture.Store.BookingCount);

        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("th-TH");
            Assert.Equal("202612101000", SlotKey.FromInstant(first.StartsAt.ToUniversalTime()).Value);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    /// <summary>配置前後緩衝並驗證容量，連續原時段即使不相交仍不能重疊緩衝鎖。</summary>
    [Fact]
    public async Task Venue_PolicyCapacityAndBuffer_ApplyToAllSlots()
    {
        var fixture = new Fixture();
        fixture.Store.BufferSlots = 1;
        var request = fixture.Request();
        var ct = CancellationToken.None;
        var over = await fixture.Service.CreateAsync(fixture.Applicant, request with { Attendance = 21 }, ct);
        Assert.Equal(VenueBookingOutcome.Invalid, over.Outcome);
        Assert.Equal(0, fixture.Store.LockCount);

        var accepted = await fixture.Service.CreateAsync(fixture.Applicant, request with { Attendance = 20, Purpose = "測試" }, ct);
        Assert.Equal(VenueBookingOutcome.Created, accepted.Outcome);
        Assert.Equal(4, fixture.Store.LockCount);
        var other = fixture.Request() with { StartsAt = request.EndsAt, EndsAt = request.EndsAt.AddHours(1) };
        var conflict = await fixture.Service.CreateAsync(fixture.Applicant, other, ct);
        Assert.Equal(VenueBookingOutcome.Conflict, conflict.Outcome);
        Assert.Equal(request.EndsAt.AddHours(1), conflict.Alternatives[0].StartsAt);
        Assert.Equal(4, fixture.Store.LockCount);
    }

    /// <summary>占用鍵重複需明確失敗；撤權後不得將無法查閱的時段判為空檔。</summary>
    [Fact]
    public async Task Venue_ConflictOccupancyUntrustedOrRevoked_DoesNotPublishAlternatives()
    {
        var fixture = new Fixture();
        await fixture.CreateAsync();
        var candidate = fixture.Request();
        var ct = CancellationToken.None;
        fixture.Store.DuplicateOccupancy = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.CreateAsync(fixture.Applicant, candidate, ct));

        fixture.Store.WithholdOccupancy = true;
        var denied = await fixture.Service.CreateAsync(fixture.Applicant, candidate, ct);
        Assert.Equal(VenueBookingOutcome.Conflict, denied.Outcome);
        Assert.Empty(denied.Alternatives);
        Assert.Equal(1, fixture.Store.BookingCount);
    }

    /// <summary>權威免簽時，當次交易同時建立正式案件及行事曆意圖，不踢出提醒或逾期。</summary>
    [Fact]
    public async Task Venue_ApprovalExempt_StillClaimsEverySlotAndSchedulesOnlyCalendar()
    {
        var fixture = new Fixture();
        fixture.Store.NeedsApproval = false;
        var booking = await fixture.CreateAsync();
        Assert.Equal(VenueBookingState.Approved, booking.State);
        Assert.Equal(2, fixture.Store.LockCount);
        var calendar = Assert.Single(fixture.Store.Intents);
        Assert.Equal(VenueIntentKind.UpsertCalendar, calendar.Kind);
        Assert.Equal(booking.BookingId, calendar.BookingId);

        var ct = CancellationToken.None;
        fixture.Now = booking.HoldExpiresAtUtc;
        var expiry = new HoldExpiryJob(fixture.Store, () => fixture.Now);
        Assert.Equal(VenueMutationOutcome.NotDue, await expiry.RunAsync(booking.TenantId, booking.BookingId, ct));
        Assert.Equal(2, fixture.Store.LockCount);
    }

    /// <summary>排程晚到時按順序補兩項意圖，維持待簽核並且以原版本排除後續重送。</summary>
    [Fact]
    public async Task Venue_LateEscalation_RecordsReminderBeforeEscalation()
    {
        var fixture = new Fixture();
        var booking = await fixture.CreateAsync();
        fixture.Now = booking.CreatedAtUtc.AddHours(49);
        var escalation = new BookingEscalationJob(fixture.Store, () => fixture.Now);
        var ct = CancellationToken.None;

        Assert.Equal(VenueMutationOutcome.Applied, await escalation.RunAsync(booking.TenantId, booking.BookingId, ct));
        var effects = fixture.Store.Intents.Where(intent =>
            intent.Kind is VenueIntentKind.RemindApprovers or VenueIntentKind.EscalateApproval).ToArray();
        Assert.Collection(effects,
            reminder => Assert.Equal(VenueIntentKind.RemindApprovers, reminder.Kind),
            newer => Assert.Equal(VenueIntentKind.EscalateApproval, newer.Kind));
        var pending = await fixture.Service.GetMineAsync(fixture.Applicant, booking.BookingId, ct);
        Assert.Equal(VenueBookingState.Pending, pending?.State);
    }

    /// <summary>後續週存在權威日曆衝突時，第一次和第三次的時格都不留下；建議須同時適用整組。</summary>
    [Fact]
    public async Task Venue_WeeklySeriesConflictRollsBackAllOccurrences()
    {
        var fixture = new Fixture();
        var request = fixture.Request() with { WeeklyOccurrences = 3 };
        fixture.Store.AddCalendarSlot(fixture.Applicant.TenantId, request.ResourceId, SlotKey.FromInstant(request.StartsAt.AddDays(7)));
        var outcome = await fixture.Service.CreateAsync(fixture.Applicant, request, CancellationToken.None);

        Assert.Equal(VenueBookingOutcome.Conflict, outcome.Outcome);
        Assert.Equal(0, fixture.Store.BookingCount);
        Assert.Equal(0, fixture.Store.LockCount);
        Assert.Empty(fixture.Store.Intents);
        Assert.Equal(request.StartsAt.AddMinutes(30), outcome.Alternatives[0].StartsAt);
    }

    /// <summary>最大允許系列的預約及緩衝共 768 格；超過限制時不進入權威交易。</summary>
    [Fact]
    public async Task Venue_WeeklySeriesLockBudgetIsBounded()
    {
        var fixture = new Fixture();
        fixture.Store.BufferSlots = 8;
        var regular = fixture.Request();
        var fullDay = regular with { EndsAt = regular.StartsAt.AddDays(1) };
        var ct = CancellationToken.None;

        Assert.Equal(VenueBookingOutcome.Invalid,
            (await fixture.Service.CreateAsync(fixture.Applicant, fullDay with { WeeklyOccurrences = 13 }, ct)).Outcome);
        Assert.Equal(0, fixture.Store.LockCount);
        Assert.Equal(VenueBookingOutcome.Created,
            (await fixture.Service.CreateAsync(fixture.Applicant, fullDay with { WeeklyOccurrences = 12 }, ct)).Outcome);
        Assert.Equal(768, fixture.Store.LockCount);
    }

    /// <summary>單純重送沿用系列與原請求；改週數的相同鍵被拒絕，取消後用新意圖可重訂同時地。</summary>
    [Fact]
    public async Task Venue_WeeklySeriesKeepsOriginalIdentityAndAllowsNewIntentAfterCancel()
    {
        var fixture = new Fixture();
        fixture.Store.BufferSlots = 1;
        var request = fixture.Request() with { WeeklyOccurrences = 3 };
        var ct = CancellationToken.None;
        var first = Assert.IsType<VenueBookingSnapshot>((await fixture.Service.CreateAsync(fixture.Applicant, request, ct)).Booking);
        Assert.Equal(12, fixture.Store.LockCount);
        Assert.Equal(request.StartsAt.AddDays(14), first.ReadOccurrences()[2].StartsAt);
        Assert.Equal(first.BookingId, (await fixture.Service.CreateAsync(fixture.Applicant, request, ct)).Booking?.BookingId);
        Assert.Equal(VenueBookingOutcome.Invalid,
            (await fixture.Service.CreateAsync(fixture.Applicant, request with { WeeklyOccurrences = 2 }, ct)).Outcome);
        Assert.Equal(VenueMutationOutcome.Applied, await fixture.Service.CancelAsync(fixture.Applicant, first.BookingId, first.Version, ct));
        Assert.Equal(0, fixture.Store.LockCount);
        Assert.Equal(VenueBookingState.Cancelled, (await fixture.Service.CreateAsync(fixture.Applicant, request, ct)).Booking?.State);

        var repeated = await fixture.Service.CreateAsync(fixture.Applicant, request with { RequestKey = Guid.NewGuid() }, ct);
        Assert.Equal(VenueBookingOutcome.Created, repeated.Outcome);
        Assert.NotEqual(first.BookingId, repeated.Booking?.BookingId);
        Assert.Equal(12, fixture.Store.LockCount);
    }

    /// <summary>權威擁有的撤銷須當前授權及正式版本，只移除原系列鎖與日曆，撤權或外教會不改寫。</summary>
    [Fact]
    public async Task Venue_AuthorizedRevocationReleasesAllSeriesSlots()
    {
        var fixture = new Fixture();
        fixture.Store.NeedsApproval = false;
        var request = fixture.Request() with { WeeklyOccurrences = 3 };
        var ct = CancellationToken.None;
        var booking = Assert.IsType<VenueBookingSnapshot>((await fixture.Service.CreateAsync(fixture.Applicant, request, ct)).Booking);
        var manager = new VenueActor(fixture.Applicant.TenantId, fixture.Store.RevokerContactId);
        Assert.Equal(VenueMutationOutcome.Forbidden, await fixture.Service.RevokeAsync(fixture.Applicant, booking.BookingId, booking.Version, ct));
        Assert.Equal(VenueMutationOutcome.NotFound,
            await fixture.Service.RevokeAsync(manager with { TenantId = Guid.NewGuid() }, booking.BookingId, booking.Version, ct));

        fixture.Store.RevokeManagerAtCommit = true;
        Assert.Equal(VenueMutationOutcome.Forbidden, await fixture.Service.RevokeAsync(manager, booking.BookingId, booking.Version, ct));
        Assert.Equal(6, fixture.Store.LockCount);
        fixture.Store.RevokeManagerAtCommit = false;
        Assert.Equal(VenueMutationOutcome.Applied, await fixture.Service.RevokeAsync(manager, booking.BookingId, booking.Version, ct));
        Assert.Equal(VenueMutationOutcome.AlreadyProcessed, await fixture.Service.RevokeAsync(manager, booking.BookingId, booking.Version, ct));
        Assert.Equal(0, fixture.Store.LockCount);
        Assert.Equal(VenueBookingState.Revoked, (await fixture.Service.GetMineAsync(fixture.Applicant, booking.BookingId, ct))?.State);
        var removed = Assert.Single(fixture.Store.Intents, intent => intent.Kind == VenueIntentKind.RemoveCalendar);
        var added = Assert.Single(fixture.Store.Intents, intent => intent.Kind == VenueIntentKind.UpsertCalendar);
        Assert.Equal(3, added.CalendarChanges.Count);
        Assert.Equal(3, removed.CalendarChanges.Count);
        Assert.Equal(3, removed.CalendarChanges.Select(change => change.GetEventKey()).Distinct().Count());

        using var calendar = new InMemoryCalendarStore(3);
        for (int index = 0; index < removed.CalendarChanges.Count; index++)
        {
            var earlier = added.CalendarChanges[index];
            var cancellation = removed.CalendarChanges[index];
            Assert.Equal(earlier.GetEventKey(), cancellation.GetEventKey());
            Assert.Equal(fixture.Store.OrganizationId, cancellation.Scope.OrganizationId);
            Assert.Equal(fixture.Applicant.TenantId, cancellation.Scope.ChurchId);
            Assert.Equal(fixture.Applicant.ContactId, cancellation.Scope.ContactId);
            Assert.Equal("Asia/Taipei", cancellation.Scope.IanaTimeZoneId);
            Assert.Equal(request.StartsAt.AddDays(7 * index).DateTime, cancellation.StartsAt.Value);
            Assert.Equal(CalendarAudience.Self, cancellation.Audience);
            Assert.Equal("場地借用", cancellation.Name);
            Assert.True(cancellation.SourceVersion > earlier.SourceVersion);
            Assert.Equal(CalendarEventStatus.Cancelled, cancellation.Status);
            Assert.Equal(CalendarWriteOutcome.Applied, (await calendar.ApplyAsync(cancellation, ct)).Outcome);
            Assert.Equal(CalendarWriteOutcome.StaleSource, (await calendar.ApplyAsync(earlier, ct)).Outcome);
        }
    }

    /// <summary>注入外教會的投影範圍；讀到相同場地政策也不得提交本案鎖、預約或日曆內容。</summary>
    [Fact]
    public async Task Venue_CalendarScopeCannotTargetAnotherChurch()
    {
        var fixture = new Fixture();
        fixture.Store.CalendarScopeOverride = new CalendarScope(fixture.Store.OrganizationId, Guid.NewGuid(),
            fixture.Applicant.ContactId, "Asia/Taipei");

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.CreateAsync(fixture.Applicant, fixture.Request(), default));
        Assert.Equal(0, fixture.Store.BookingCount);
        Assert.Equal(0, fixture.Store.LockCount);
        Assert.Empty(fixture.Store.Intents);
    }

    /// <summary>每個測試唯一的可控時計與合成權威；沒有使用者登入、連線、計時器或長效背景作業。</summary>
    private sealed class Fixture
    {
        /// <summary>前進時間由單一測試控制，初始離場次足以觸發兩階段排程。</summary>
        internal DateTimeOffset Now { get; set; } = new(2026, 12, 6, 0, 0, 0, TimeSpan.Zero);

        /// <summary>可信申請人以本次合成的教會及同工正式識別組成。</summary>
        internal VenueActor Applicant { get; } = new(Guid.NewGuid(), Guid.NewGuid());

        /// <summary>單筆共用測試權威，保存有限鎖、預約與紀錄供驗證交易結果。</summary>
        internal VenueStoreFake Store { get; } = new();

        /// <summary>以假時鐘執行真實核心服務，方法呼叫間不保留登入或其他教會狀態。</summary>
        internal VenueBookingService Service => new(Store, () => Now);

        private readonly Guid _resource = Guid.NewGuid();

        /// <summary>傳回同一場地時間、不同同案鍵的合成請求。</summary>
        internal VenueBookingRequest Request() =>
            new(Guid.NewGuid(), _resource, new DateTimeOffset(2026, 12, 10, 10, 0, 0, TimeSpan.FromHours(8)),
                new DateTimeOffset(2026, 12, 10, 11, 0, 0, TimeSpan.FromHours(8)));

        /// <summary>建立測試預約且取出已確認的正式快照。</summary>
        internal async Task<VenueBookingSnapshot> CreateAsync()
        {
            var result = await Service.CreateAsync(Applicant, Request(), CancellationToken.None);
            Assert.Equal(VenueBookingOutcome.Created, result.Outcome);
            return Assert.IsType<VenueBookingSnapshot>(result.Booking);
        }

        /// <summary>模擬 Web 在 F9 權威建立後綁定真正審核識別與版本，事件只屬於本教會同案。</summary>
        internal async Task<VenueApprovalEvent> BindAsync(VenueBookingSnapshot booking, bool approve)
        {
            var approvalId = Guid.NewGuid();
            var result = await Service.BindApprovalAsync(booking.TenantId, booking.BookingId, approvalId, booking.Version, CancellationToken.None);
            Assert.Equal(VenueMutationOutcome.Applied, result);
            var bound = Assert.IsType<VenueBookingSnapshot>(await Service.GetMineAsync(Applicant, booking.BookingId, CancellationToken.None));
            Assert.NotNull(bound.ApprovalVersion);
            return new VenueApprovalEvent(booking.TenantId, booking.BookingId, approvalId, Store.ApproverContactId,
                bound.ApprovalVersion.Value, approve);
        }
    }
}
