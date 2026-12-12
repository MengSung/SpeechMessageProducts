/*
檔案整體說明
目的與定位：驗證 G2-3 升級及出席結案只沿原事件使用 F4 工作鍵與正式交易。
主要功能與流程：使用固定時鐘與合成來源，驗證不同教會、不同工作種類及原事件的排程隔離；
注入異教會或異事件回應及 RowVersion 競爭，確認不送錯交易，重新執行讀回同一事件。
使用邊界與維護：替身、純值及工作狀態由個別測試持有，全部非同步作業均等待結束。
測試不開啟 SQL、D365 或 LINE，不登記正式工作；LiveGS2 應另驗來源、原子交易與清理。
*/
using Moq;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.CareTasks;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd2.Web.Care;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Care;

/// <summary>保護同教會原事件工作、角色範圍及版本競爭後重新讀回的合成 F4 契約。</summary>
public sealed class CareFollowUpF4Tests
{
    private static readonly Guid Organization = Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916");
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 3, 0, 0, TimeSpan.Zero);
    private readonly JobScope scope = new("GoodShepherd2", Organization, Guid.NewGuid());
    private readonly Guid eventId = Guid.NewGuid();

    /// <summary>同一原事件兩次登記同鍵；同事件換教會或工作種類使用不同鍵，本文只含原 GUID。</summary>
    [Fact]
    public async Task Schedule_UsesOriginalEventQualifiedByChurchAndHandler()
    {
        var scheduler = new Mock<IJobScheduler>(MockBehavior.Strict);
        var writes = new List<(JobKey Key, DateTimeOffset Time, JobScope Scope, string Payload)>();
        scheduler.Setup(s => s.ScheduleAsync(It.IsAny<JobKey>(), Now, It.IsAny<JobScope>(), It.IsAny<string>(), default))
            .Callback<JobKey, DateTimeOffset, JobScope, string, CancellationToken>(
                (key, time, target, payload, _) => writes.Add((key, time, target, payload)))
            .Returns(Task.CompletedTask);
        var schedule = new CareFollowUpSchedule(Organization, scheduler.Object);

        await schedule.ScheduleEscalationAsync(scope, eventId, Now, default);
        await schedule.ScheduleEscalationAsync(scope, eventId, Now, default);
        await schedule.ScheduleEscalationAsync(scope with { TenantId = Guid.NewGuid() }, eventId, Now, default);
        await schedule.ScheduleAutoCloseAsync(scope, eventId, Now, default);

        Assert.Equal(writes[0], writes[1]);
        Assert.Equal(3, writes.Select(write => write.Key).Distinct().Count());
        Assert.All(writes, write => Assert.Equal($"\"{eventId:D}\"", write.Payload));
        Assert.Equal("care-escalation", writes[0].Key.Name);
        Assert.Equal("care-auto-close", writes[3].Key.Name);
    }

    /// <summary>原任務升級交易遇 CAS 衝突，F4 重跑須使用相同範圍和事件重讀，後續才接受已完成。</summary>
    [Fact]
    public async Task Escalation_OptimisticConflictReplaysTheOriginalWork()
    {
        var task = Snapshot();
        var worker = new CareWorker(task.Key.Scope, task.GroupId, Guid.NewGuid(), CareWorkerRole.AreaLeader);
        var reads = new List<(AttendanceScope Scope, Guid Event)>();
        var source = new SyntheticCareFollowUpSource(escalation: (target, id) =>
        {
            reads.Add((target, id));
            return new CareEscalationWork(eventId, CareEscalationLevel.Group, task, worker, TimeSpan.FromDays(3));
        });
        var transactions = new Mock<ICareTaskTransactions>(MockBehavior.Strict);
        transactions.SetupSequence(x => x.EscalateAsync(It.Is<CareEscalationWrite>(value =>
                value.Expected == task && value.Delivery.Recipient == worker && value.NowUtc == Now), default))
            .ReturnsAsync(CareMutationResult.RetryRequired)
            .ReturnsAsync(CareMutationResult.AlreadyApplied);
        var clock = new Mock<IClock>(MockBehavior.Strict);
        clock.SetupGet(x => x.UtcNow).Returns(Now);
        var handler = new CareEscalationF4Handler(Organization, source,
            new CareEscalationJob(clock.Object, transactions.Object));

        await Assert.ThrowsAsync<InvalidOperationException>(() => handler.ExecuteAsync(scope, $"\"{eventId:D}\"", default));
        await handler.ExecuteAsync(scope, $"\"{eventId:D}\"", default);

        Assert.Equal([(task.Key.Scope, eventId), (task.Key.Scope, eventId)], reads);
    }

    /// <summary>重播小組階段已處理的原事件，即使當前已到區長且逾期，仍不得觸發第二次升級。</summary>
    [Fact]
    public async Task Escalation_ReplayedOriginalCannotAdvanceTheNextLevel()
    {
        var task = Snapshot() with { Level = CareEscalationLevel.Area, Status = CareTaskStatus.Escalated };
        var worker = new CareWorker(task.Key.Scope, task.GroupId, Guid.NewGuid(), CareWorkerRole.Pastor);
        var source = new SyntheticCareFollowUpSource(escalation: (_, id) =>
            new CareEscalationWork(id, CareEscalationLevel.Group, task, worker, TimeSpan.FromDays(3)));
        var transactions = new Mock<ICareTaskTransactions>(MockBehavior.Strict);
        var handler = new CareEscalationF4Handler(Organization, source,
            new CareEscalationJob(Mock.Of<IClock>(), transactions.Object));

        await Assert.ThrowsAsync<InvalidOperationException>(() => handler.ExecuteAsync(scope, $"\"{eventId:D}\"", default));

        transactions.VerifyNoOtherCalls();
    }

    /// <summary>原任務後同人、同教會的正式出席，以實際聚會時間通過既有 Core 規則並交原子寫入。</summary>
    [Fact]
    public async Task AutoClose_UsesTheOriginalConfirmedAttendance()
    {
        var task = Snapshot();
        var stamp = new DateTimeOffset(2026, 12, 13, 2, 0, 0, TimeSpan.Zero);
        var record = new AttendanceRecord(Guid.NewGuid(), task.Key.Scope, task.Key.ContactId, null,
            AttendanceMeeting.Sunday, new DateTime(2026, 12, 13), stamp.AddMinutes(5));
        var evidence = new CareConfirmedAttendance(record, stamp);
        var source = new SyntheticCareFollowUpSource(autoClose: (_, id) =>
            new CareAutoCloseWork(id, task, evidence));
        var transactions = new Mock<ICareTaskTransactions>(MockBehavior.Strict);
        transactions.Setup(x => x.AutoCloseAsync(new CareAutoCloseWrite(task, evidence), default))
            .ReturnsAsync(CareMutationResult.Applied);
        var clock = new Mock<IClock>(MockBehavior.Strict);
        clock.SetupGet(x => x.UtcNow).Returns(Now);
        var handler = new CareAutoCloseF4Handler(Organization, source,
            new CareAutoCloseHandler(new ChurchClock(clock.Object), transactions.Object));

        await handler.ExecuteAsync(scope, $"\"{eventId:D}\"", default);

        transactions.Verify(x => x.AutoCloseAsync(new CareAutoCloseWrite(task, evidence), default), Times.Once);
    }

    /// <summary>工作來源若回另一教會或另一事件，應在嘗試讀出席或寫資料前安全拒絕。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AutoClose_RefusesForeignOriginalBeforeTransaction(bool foreignChurch)
    {
        var task = Snapshot();
        var supplied = foreignChurch
            ? task with { Key = task.Key with { Scope = task.Key.Scope with { ChurchId = Guid.NewGuid() } } }
            : task;
        var source = new SyntheticCareFollowUpSource(autoClose: (_, _) =>
            new CareAutoCloseWork(foreignChurch ? eventId : Guid.NewGuid(), supplied, default));
        var transactions = new Mock<ICareTaskTransactions>(MockBehavior.Strict);
        var handler = new CareAutoCloseF4Handler(Organization, source,
            new CareAutoCloseHandler(Mock.Of<IChurchClock>(), transactions.Object));

        await Assert.ThrowsAsync<InvalidOperationException>(() => handler.ExecuteAsync(scope, $"\"{eventId:D}\"", default));

        transactions.VerifyNoOtherCalls();
    }

    /// <summary>產生測試專用已過期任務，擁有獨立教會、會友及正式主鍵。</summary>
    private CareTaskSnapshot Snapshot()
    {
        var key = new CareTaskKey(new AttendanceScope(Organization, scope.TenantId!.Value), Guid.NewGuid(),
            CareTaskReason.ConsecutiveAbsences, new DateTime(2026, 12, 6));
        return new CareTaskSnapshot(key.GetTaskId(), key, Guid.NewGuid(), Guid.NewGuid(), CareTaskStatus.Pending,
            CareEscalationLevel.Group, Now.AddDays(-8), Now.AddDays(-1), 1);
    }
}

/// <summary>每案獨有的合成工作來源；只由測試提供有界快照，不擁有 I/O 或背景作業。</summary>
/// <param name="escalation">收到的教會及原事件可交測試斷言；沒有委派代表沒有合成工作。</param>
/// <param name="autoClose">可傳入本輪出席證據或錯配的合成故障資料。</param>
internal sealed class SyntheticCareFollowUpSource(
    Func<AttendanceScope, Guid, CareEscalationWork?>? escalation = null,
    Func<AttendanceScope, Guid, CareAutoCloseWork?>? autoClose = null) : ICareFollowUpWorkSource
{
    /// <summary>同步產出本輪合成升級證據，照原 token 檢查取消。</summary>
    public Task<CareEscalationWork?> ReadEscalationAsync(AttendanceScope scope, Guid eventId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(escalation?.Invoke(scope, eventId));
    }

    /// <summary>同步產出本輪合成出席證據，不保留讀取狀態到其他工作。</summary>
    public Task<CareAutoCloseWork?> ReadAutoCloseAsync(AttendanceScope scope, Guid eventId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(autoClose?.Invoke(scope, eventId));
    }
}
