/*
 * 檔案整體說明
 *
 * 目的與定位：保護 M4 步驟 7 的差勤至排班合約。排班端直接消費正式差勤邏輯在原請假終關提交的封鎖日期。
 * 主要功能與流程：用合成 F9 權威核准跨週末請假，將已提交的來源識別及版本經共用日期儲存寫入、讀回，
 * 再交正式排班規劃器驗證同 Contact 在同組織兩個教會的結果。颱風撤除後重播舊核准，驗原列與額度。
 * 使用邊界與維護：只用測試專有交易替身、固定曆日和行事曆 owner，不讀 D365 或 LINE。並行規劃借不可變輸入，
 * 於 Task.WhenAll 完成後才執行停班及撤除。行事曆在測試離開時 Dispose，沒有持久資料、計時器或外送。
 * 失敗與驗證：模擬同一核准重送、另一教會借用同 Contact、停班後遲到的原核准，要求穩定主鍵、零越界及不復活。
 */
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Calendar;
using SpeechMessageProducts.GoodShepherd.Core.Leave;
using SpeechMessageProducts.GoodShepherd.Core.Service;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Leave;

/// <summary>以實際差勤、行事曆與排班模組接續同一筆合成請假案。</summary>
public sealed class M4LeaveServiceProjectionTests
{
    /// <summary>
    /// 在同一原案讀回跨週末逐日分鐘、甲教會硬性拒絕及乙教會可排的並行結果。
    /// 停班以原明細撤除後，遲到的舊版本必須被拒，額度只退原日且甲教會恢復可排。
    /// </summary>
    [Fact]
    public async Task M4_ApprovedLeaveProjectionBlocksOnlyItsChurchUntilOriginalDayIsRemoved()
    {
        var authority = new LeaveTestAuthority();
        var service = new LeaveRequestService(authority, new LeaveCalculator());
        var friday = LeaveCalculatorTests.Day(8);
        var monday = LeaveCalculatorTests.Day(11);
        var application = new LeaveApplication("m4-source", "annual", authority.Deputy.ContactId,
            friday.AddHours(17), monday.AddHours(10));
        var pending = await service.SubmitAsync(authority.Employee, application);
        var supervisor = await service.DecideAsync(authority.Deputy, authority.MakeF9Decision(authority.Deputy, pending));
        Assert.Empty(authority.BlockedDates);
        var decision = authority.MakeF9Decision(authority.Admin, supervisor);
        var approved = await service.DecideAsync(authority.Admin, decision);
        Assert.Equal(LeaveRequestStatus.Approved, approved.Status);
        int[] expectedMinutes = [60, 0, 0, 60];
        Assert.Equal(expectedMinutes, approved.Days.Select(day => day.Minutes));
        Assert.Equal(approved.Version, (await service.DecideAsync(authority.Admin, decision)).Version);

        using var calendar = new InMemoryCalendarStore(4);
        var emitted = authority.BlockedDates.ToArray();
        Assert.Equal(2, emitted.Length);
        foreach (var intent in emitted)
        {
            Assert.Equal(approved.Id, intent.RequestId);
            Assert.Equal(approved.Version, intent.Change.SourceVersion);
            Assert.Equal(CalendarWriteOutcome.Applied, (await calendar.ApplyAsync(intent.Change, default)).Outcome);
            Assert.Equal(CalendarWriteOutcome.AlreadyApplied, (await calendar.ApplyAsync(intent.Change, default)).Outcome);
        }

        var person = approved.CalendarScope;
        var firstDay = Assert.Single(emitted, intent => intent.Change.StartsOn.ToDateTime() == friday).Change;
        Assert.Equal(firstDay.GetBlockedDateId(), Assert.Single(calendar.ReadOwnBlockedDates(person),
            row => row.StartsOn == firstDay.StartsOn).Id);
        Assert.Equal(2, calendar.ReadOwnBlockedDates(person).Count);
        var otherChurch = person with { ChurchId = Guid.NewGuid() };
        var start = new DateTimeOffset(2027, 1, 8, 9, 0, 0, TimeSpan.Zero);
        var slot = new ServicePlanningSlot(person.OrganizationId, person.ChurchId, person.IanaTimeZoneId,
            Guid.NewGuid(), Guid.NewGuid(), new ServiceTimeRange(start, start.AddHours(1)), []);
        var otherSlot = slot with { ChurchId = otherChurch.ChurchId, Id = Guid.NewGuid() };
        var planner = new CandidatePlanner(new ConflictChecker(new ChurchClock()));
        var plans = await Task.WhenAll(
            Task.Run(() => Plan(planner, calendar, slot, person)),
            Task.Run(() => Plan(planner, calendar, otherSlot, otherChurch)));
        Assert.True(plans[0].IsGap);
        Assert.Equal(new RejectedServiceCandidate(person.ContactId, ServiceHardConflict.BlockedDate),
            Assert.Single(plans[0].Rejected));
        Assert.Equal(person.ContactId, Assert.Single(plans[1].Ranked).ContactId);
        Assert.Empty(plans[1].Rejected);

        var stopped = await new TyphoonDayService(authority).RegisterAsync(authority.Admin, friday);
        Assert.Equal(60, stopped.ReturnedMinutes);
        var removal = Assert.Single(authority.BlockedDates, intent => !intent.Change.Active).Change;
        var retired = await calendar.ApplyAsync(removal, default);
        Assert.Equal(CalendarWriteOutcome.Applied, retired.Outcome);
        Assert.Equal(firstDay.GetBlockedDateId(), retired.Id);
        Assert.Equal(CalendarWriteOutcome.StaleSource, (await calendar.ApplyAsync(firstDay, default)).Outcome);
        Assert.Equal(monday, Assert.Single(calendar.ReadOwnBlockedDates(person)).StartsOn.ToDateTime());
        Assert.Equal(person.ContactId, Assert.Single(Plan(planner, calendar, slot, person).Ranked).ContactId);
        Assert.Empty(calendar.ReadOwnBlockedDates(otherChurch));
        Assert.Equal(-60, authority.Ledger.Sum(entry => entry.MinutesDelta));
    }

    /// <summary>將同一教會和本人讀回的完整生效日期交給正式排班規劃器，不搬運其他教會清冊。</summary>
    private static ServiceCandidatePlan Plan(CandidatePlanner planner, InMemoryCalendarStore calendar,
        ServicePlanningSlot slot, CalendarScope person) =>
        planner.Plan(slot, [new ServiceCandidate(person, [], calendar.ReadOwnBlockedDates(person))], default);
}
