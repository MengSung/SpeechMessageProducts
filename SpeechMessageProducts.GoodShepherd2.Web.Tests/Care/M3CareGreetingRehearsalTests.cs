/*
 * 檔案整體說明
 * 目的與定位：M3 第 4–6 步同輪離線驗收。固定單一教會、會友與真實服務，由完整歷史到原關懷任務、
 * 小組長收件、下週原簽到結案，其後從同一權威名單跑生日祝福。
 * 主要功能與流程：透過產品簽到產生十二週內六筆出席正證，另由完整發布回報確認最近三週缺席。
 * 重播偵測、派送、簽到、結案及原祝福工作，逐筆比對原主鍵、版本、原發送事件與唯一接受回執。
 * 使用邊界與維護：會期與回報、當下授權、關懷交易、F4、F5 與祝福額度為單案合成替身。
 * 相同 Channel 的乙教會和甲另一會友均有先前任務，結案後須等值。沒有 D365、SQL、LINE 或手機工作。
 * 每個獨佔替身只在本案存活，測試等候全流程、撤回下一期合成排程、驗活動數回基線。無背景工作。
 */
using System.Text.Json;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.CareTasks;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd.Core.Greeting;
using SpeechMessageProducts.GoodShepherd2.Web.Care;
using SpeechMessageProducts.GoodShepherd2.Web.Greeting;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Care;

/// <summary>用同一組權威識別重播 M3 關懷和祝福，不借用另一測試的已完成列。</summary>
public sealed class M3CareGreetingRehearsalTests
{
    private static readonly DateTime TriggerWeek = new(2026, 12, 6);
    private static readonly DateTimeOffset DetectionAt = new(2026, 12, 6, 22, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset ReturnAt = new(2026, 12, 13, 1, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset GreetingPlanAt = new(2026, 12, 13, 19, 0, 0, TimeSpan.Zero);
    private readonly ITestOutputHelper output;

    /// <summary>合成正式識別只隨該案例寫進 TRX。</summary>
    public M3CareGreetingRehearsalTests(ITestOutputHelper output) => this.output = output;

    /// <summary>同一教會十二週歷史、下週原簽到及三人的祝福，重播保持原關懷、F4 和 F5 結果。</summary>
    [Fact]
    public async Task M3_OneRound_ThreeAbsencesThenOriginalSundayClosesAndOnlyOptedInBirthdaySends()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        var fixture = new M3CareGreetingFixture();
        var clock = new ChurchClock(fixture);
        var checkIn = new CheckInService(clock, fixture.Attendance);
        var care = new CareTaskService(clock, fixture);
        var detect = new CareDetectionHandler(fixture.Scope.OrganizationId, clock, fixture, care, new CareDetectionPolicy(6, 6, 100, 4));
        var close = new CareAutoCloseHandler(clock, fixture);
        var dispatch = new CareDispatchJob(fixture.Scope.OrganizationId, fixture, fixture);
        var greetingSchedule = new GreetingPlanSchedule(fixture.Scope.OrganizationId, clock, fixture);
        var greetingPlan = new GreetingPlanHandler(greetingSchedule, clock, fixture, new GreetingPlanner(clock), fixture);
        var greetingDispatch = new GreetingDispatchHandler(greetingSchedule,
            new GreetingJob(clock, fixture, new GreetingCap(fixture), fixture));

        var activityBaseline = fixture.ActiveCount;
        var historicalWeeks = Enumerable.Range(3, 6).Select(index => TriggerWeek.AddDays(-7 * index)).ToArray();
        foreach (var week in historicalWeeks)
        {
            fixture.UtcNow = new DateTimeOffset(week.AddHours(1), TimeSpan.Zero);
            Assert.True(await checkIn.CheckInAsync(fixture.Scope, fixture.ReturningMember, null, AttendanceMeeting.Sunday, ct));
        }

        // 相同真實服務先建立別人／別教會的原任務，確認稍後只命中指定主鍵。
        fixture.UtcNow = DetectionAt.AddDays(-7);
        Assert.Equal(CareMutationResult.Applied, await care.CreateDetectedAsync(fixture.OtherMemberSubject,
            CareDetectionReason.ConsecutiveAbsences, fixture.UtcNow, fixture.Leader, ct));
        Assert.Equal(CareMutationResult.Applied, await care.CreateDetectedAsync(fixture.ForeignSubject,
            CareDetectionReason.ConsecutiveAbsences, fixture.UtcNow, fixture.ForeignLeader, ct));
        var preexisting = fixture.Tasks.OrderBy(task => task.Id).ToArray();
        var foreignDeliveries = fixture.Deliveries.Where(intent => intent.Recipient.Scope == fixture.ForeignScope).ToArray();

        fixture.UtcNow = DetectionAt;
        var detectionPayload = JsonSerializer.Serialize(new { scheduledForUtc = DetectionAt });
        var detectionKey = new JobKey(fixture.Job.Product, detect.Name, FormattableString.Invariant($"m3.{fixture.Round:N}.{TriggerWeek:yyyyMMdd}"));
        await fixture.ScheduleAsync(detectionKey, DetectionAt, fixture.Job, detectionPayload, ct);
        var detectionWork = Assert.Single(fixture.Jobs);

        // 最近三週中，未發布的第三週保持未知。待明確發布後才用同一原排程重跑。
        fixture.PublishAbsence(TriggerWeek);
        fixture.PublishAbsence(TriggerWeek.AddDays(-7));
        await detect.ExecuteAsync(detectionWork.Scope, detectionWork.Payload, ct);
        Assert.Equal(preexisting, fixture.Tasks.OrderBy(task => task.Id));
        fixture.PublishAbsence(TriggerWeek.AddDays(-14));
        await detect.ExecuteAsync(detectionWork.Scope, detectionWork.Payload, ct);
        await detect.ExecuteAsync(detectionWork.Scope, detectionWork.Payload, ct);
        await fixture.CancelAsync(detectionWork.Key, ct);
        var original = Assert.Single(fixture.Tasks.Where(task => !preexisting.Contains(task)));
        Assert.Equal(new CareTaskKey(fixture.Scope, fixture.ReturningMember, CareTaskReason.ConsecutiveAbsences, TriggerWeek), original.Key);
        Assert.Equal(CareTaskStatus.Pending, original.Status);
        Assert.Equal(1, original.Version);
        var intent = Assert.Single(fixture.Deliveries, item => item.TaskId == original.Id);
        Assert.Equal(fixture.Leader, intent.Recipient);

        var dispatchPayload = JsonSerializer.Serialize(new { eventId = intent.Id });
        var dispatchKey = new JobKey(fixture.Job.Product, dispatch.Name, intent.Id.ToString("N"));
        await fixture.ScheduleAsync(dispatchKey, DetectionAt, fixture.Job, dispatchPayload, ct);
        var dispatchWork = Assert.Single(fixture.Jobs);
        await dispatch.ExecuteAsync(fixture.ForeignJob, dispatchWork.Payload, ct);
        Assert.Empty(fixture.Pushes);
        await dispatch.ExecuteAsync(dispatchWork.Scope, dispatchWork.Payload, ct);
        await dispatch.ExecuteAsync(dispatchWork.Scope, dispatchWork.Payload, ct);
        await fixture.CancelAsync(dispatchWork.Key, ct);
        var firstPush = Assert.Single(fixture.Pushes);
        Assert.Equal($"care-dispatch:{intent.Id:N}", firstPush.Key);
        Assert.Equal(fixture.Leader.ContactId, firstPush.ContactId);

        fixture.UtcNow = ReturnAt;
        Assert.True(await checkIn.CheckInAsync(fixture.ForeignScope, fixture.ReturningMember, null, AttendanceMeeting.Sunday, ct));
        var weekAfter = TriggerWeek.AddDays(7);
        var foreignBefore = Assert.Single(await fixture.Attendance.ReadWeekAsync(fixture.ForeignScope, weekAfter,
            fixture.ReturningMember, null, ct));
        await Assert.ThrowsAsync<ArgumentException>(() => close.TryCloseAsync(original,
            new CareConfirmedAttendance(foreignBefore, ReturnAt), ct));

        Assert.True(await checkIn.CheckInAsync(fixture.Scope, fixture.ReturningMember, null, AttendanceMeeting.Sunday, ct));
        Assert.False(await checkIn.CheckInAsync(fixture.Scope, fixture.ReturningMember, null, AttendanceMeeting.Sunday, ct));
        var returningAttendance = Assert.Single(await fixture.Attendance.ReadWeekAsync(fixture.Scope, weekAfter,
            fixture.ReturningMember, null, ct));
        Assert.Equal(AttendanceMeeting.Sunday, returningAttendance.Meeting);
        Assert.Equal(weekAfter, returningAttendance.LocalSunday);
        Assert.Equal(ReturnAt, returningAttendance.RecordedAtUtc);
        Assert.NotEqual(foreignBefore.Id, returningAttendance.Id);
        var evidence = fixture.ConfirmAttendance(returningAttendance, ReturnAt);
        Assert.Equal(CareMutationResult.Applied, await close.TryCloseAsync(original, evidence, ct));
        Assert.Equal(CareMutationResult.NoChange, await close.TryCloseAsync(original, evidence, ct));
        var closed = Assert.Single(fixture.Tasks, task => task.Id == original.Id);
        Assert.Equal(original with { Status = CareTaskStatus.AutoClosed, Version = original.Version + 1 }, closed);
        Assert.Equal(1, fixture.CloseWrites);
        await dispatch.ExecuteAsync(fixture.Job, dispatchPayload, ct);
        Assert.Single(fixture.Pushes);
        Assert.Equal(2, fixture.CareGatewayCalls);
        Assert.Equal(preexisting, fixture.Tasks.Where(task => task.Id != original.Id).OrderBy(task => task.Id));
        Assert.Equal(foreignDeliveries, fixture.Deliveries.Where(item => item.Recipient.Scope == fixture.ForeignScope));
        Assert.Equal(foreignBefore, Assert.Single(await fixture.Attendance.ReadWeekAsync(fixture.ForeignScope, weekAfter,
            fixture.ReturningMember, null, ct)));

        fixture.UtcNow = GreetingPlanAt;
        var birthdayPlanPayload = GreetingWorkPayload.Write(new GreetingPlanRequest(GreetingPlanAt));
        await greetingPlan.ExecuteAsync(fixture.Job, birthdayPlanPayload, ct);
        await greetingPlan.ExecuteAsync(fixture.Job, birthdayPlanPayload, ct);
        var birthdayJobs = fixture.Jobs.Where(job => job.Key.Name == GreetingDispatchHandler.HandlerName).ToArray();
        Assert.Equal(3, birthdayJobs.Length);
        Assert.Equal(3, birthdayJobs.Select(job => GreetingWorkPayload.Read<GreetingDispatchRequest>(job.Payload).ContactId).Distinct().Count());
        Assert.Equal(4, fixture.Jobs.Count);
        fixture.UtcNow = Assert.Single(birthdayJobs.Select(job => job.At).Distinct());
        foreach (var job in birthdayJobs)
        {
            Assert.Equal(fixture.Job, job.Scope);
            await greetingDispatch.ExecuteAsync(job.Scope, job.Payload, ct);
            await greetingDispatch.ExecuteAsync(job.Scope, job.Payload, ct);
            await fixture.CancelAsync(job.Key, ct);
        }

        var greeting = Assert.Single(fixture.GreetingReceipts);
        Assert.Equal(GreetingReservationState.Accepted, greeting.State);
        Assert.Equal(fixture.ReturningMember, greeting.Claim.Intent.ContactId);
        Assert.Equal(GreetingEventKind.Birthday, greeting.Claim.Intent.Kind);
        Assert.Equal(new GreetingScope(fixture.Scope.OrganizationId, fixture.Scope.ChurchId), greeting.Claim.Intent.Scope);
        var birthdayPush = Assert.Single(fixture.Pushes, item => item.ContactId == fixture.ReturningMember);
        Assert.Equal($"greeting:{greeting.Claim.Intent.GetRetryKey():N}", birthdayPush.Key);
        Assert.Equal(2, fixture.Pushes.Count);
        Assert.All(fixture.Pushes, item => Assert.Equal(fixture.Scope, item.Scope));
        Assert.Equal(1, fixture.GreetingSendCalls);
        Assert.Equal(0, fixture.GreetingReconciliations);
        Assert.Equal(3, fixture.Tasks.Count);
        Assert.Equal(3, fixture.Deliveries.Count);

        // 產品依契約留下明天的規劃工作。彩排清冊只撤回本案合成工作，不改歷史回執。
        var nextPlan = Assert.Single(fixture.Jobs);
        Assert.Equal(GreetingPlanHandler.HandlerName, nextPlan.Key.Name);
        Assert.Equal(GreetingPlanAt.AddDays(1), nextPlan.At);
        await fixture.CancelAsync(nextPlan.Key, ct);
        Assert.Equal(activityBaseline, fixture.ActiveCount);
        output.WriteLine(JsonSerializer.Serialize(new
        {
            fixture.Round, fixture.Scope.OrganizationId, fixture.Scope.ChurchId, fixture.ReturningMember,
            attendanceBaseline = historicalWeeks.Length, publishedAbsences = 3, DetectionAt, TriggerWeek, ReturnAt,
            originalTask = original.Id, finalTask = closed.Id, closed.Version, OriginalDispatchEvent = intent.Id,
            detectionJob = detectionWork.Key.ToString(), careDispatchJob = dispatchWork.Key.ToString(),
            careReceipt = firstPush.Receipt, returnAttendance = returningAttendance.Id, foreignAttendance = foreignBefore.Id,
            birthdayJobKeys = birthdayJobs.Select(job => job.Key.BusinessKey), greetingClaim = greeting.Claim.ReservationId,
            greetingOriginalIntent = greeting.Claim.Intent.GetRetryKey(), birthdayReceipt = birthdayPush.Receipt,
            activityBaseline, finalActivity = fixture.ActiveCount
        }));
    }
}
