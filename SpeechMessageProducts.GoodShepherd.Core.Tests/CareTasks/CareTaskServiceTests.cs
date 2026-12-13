/*
檔案整體說明
目的與定位：以有界、每案獨占的權威交易替身，驗證 G2-3 任務建立、指派、結果、升級與自動結案。
主要功能與流程：用固定時鐘及組織／教會／小組／Contact 合成識別，注入重送、過期列版本、角色移轉及
較晚補登的過去會期。斷言任務、稽核與投遞保留筆數、明確原因和階段、七日期限以及權限拒絕。
使用邊界與維護：替身以本測試持有的有限集合模擬交易，只有同步鎖，所有測試工作皆等待。
不連 D365、F4、F5 或 LINE，沒有連線、queue、timer 或共用可變資料需排空。正式交易及發送安全另須實機測試。
*/
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.CareTasks;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.CareTasks;

/// <summary>保護關懷任務只有同範圍的權威交易能提交，且衝突、重送及失效權限不產生多餘訊息。</summary>
public sealed class CareTaskServiceTests
{
    // 台北 2027-01-04 週一 06:00；所屬星期日仍在前一個 ISO 週。
    private static readonly DateTimeOffset Scheduled = new(2027, 1, 3, 22, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Opened = Scheduled.AddHours(2);

    /// <summary>同人同理由與原定週即使併行重跑仍只有一筆任務及投遞，期限由首次建立時計七天。</summary>
    [Fact]
    public async Task Care_SameTriggerWeek_OneTask()
    {
        var fixture = new Fixture();
        var writes = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ =>
            Task.Run(() => fixture.CreateAsync())));
        Assert.Single(writes, result => result == CareMutationResult.Applied);
        Assert.Equal(11, writes.Count(result => result == CareMutationResult.AlreadyApplied));
        var task = Assert.Single(fixture.Store.Tasks.Values);
        Assert.Equal("2027-W01", task.Key.GetStorageWeek());
        Assert.Equal(new DateTime(2027, 1, 3), task.Key.TriggerWeek);
        Assert.Equal(Opened.AddDays(7), task.DueAtUtc);
        var delivery = Assert.Single(fixture.Store.Deliveries).Value;
        Assert.Equal(fixture.Leader.ContactId, delivery.Recipient.ContactId);
        Assert.NotEqual(fixture.Subject.ContactId, delivery.Recipient.ContactId);
    }

    /// <summary>逐一改動組織、教會、會友、原因及週鍵後保持獨立；切換小組及重試時間不能改任務鍵。</summary>
    [Fact]
    public async Task Care_TaskIdentity_SeparatesEveryAuthorityKeyPart()
    {
        var fixture = new Fixture();
        await fixture.CreateAsync();
        var key = Assert.Single(fixture.Store.Tasks.Values).Key;
        var original = key.GetTaskId();
        Assert.NotEqual(original, (key with { Scope = key.Scope with { OrganizationId = Guid.NewGuid() } }).GetTaskId());
        Assert.NotEqual(original, (key with { Scope = key.Scope with { ChurchId = Guid.NewGuid() } }).GetTaskId());
        Assert.NotEqual(original, (key with { ContactId = Guid.NewGuid() }).GetTaskId());
        Assert.NotEqual(original, (key with { Reason = CareTaskReason.FrequencyDecline }).GetTaskId());
        Assert.NotEqual(original, (key with { TriggerWeek = key.TriggerWeek.AddDays(7) }).GetTaskId());
        var group = Guid.NewGuid();
        var newLeader = fixture.Leader with { GroupId = group };
        fixture.Clock.UtcNow = Opened.AddDays(1);
        fixture.Store.SetOwner(newLeader);
        Assert.Equal(CareMutationResult.AlreadyApplied, await fixture.Service.CreateDetectedAsync(
            fixture.Subject with { GroupId = group }, CareDetectionReason.ConsecutiveAbsences, Scheduled, newLeader, default));
        Assert.Equal(Opened.AddDays(7), Assert.Single(fixture.Store.Tasks.Values).DueAtUtc);
        Assert.Single(fixture.Store.Deliveries);
    }

    /// <summary>將會友本人、錯組人員或相同教會的錯誤階段角色交給 Core，任何情形皆拒絕保留投遞。</summary>
    [Theory]
    [InlineData("self")]
    [InlineData("group")]
    [InlineData("role")]
    public async Task Care_NeverPushesAbsenceToMember(string fault)
    {
        var fixture = new Fixture();
        var invalid = fault switch
        {
            "self" => fixture.Leader with { ContactId = fixture.Subject.ContactId },
            "group" => fixture.Leader with { GroupId = Guid.NewGuid() },
            _ => fixture.Leader with { Role = CareWorkerRole.AreaLeader }
        };
        await Assert.ThrowsAsync<ArgumentException>(async () => await fixture.Service.CreateDetectedAsync(
            fixture.Subject, CareDetectionReason.ConsecutiveAbsences, Scheduled, invalid, default));
        Assert.Empty(fixture.Store.Tasks);
        Assert.Empty(fixture.Store.Deliveries);
    }

    /// <summary>替換已失去受權的帶領者後提交原候選，權威交易不建立任務或保留通知。</summary>
    [Fact]
    public async Task Care_OwnerChanged_DoesNotPublishToOldLeader()
    {
        var fixture = new Fixture();
        fixture.Store.SetOwner(fixture.Leader with { ContactId = Guid.NewGuid() });
        Assert.Equal(CareMutationResult.NoChange, await fixture.CreateAsync());
        Assert.Empty(fixture.Store.Tasks);
        Assert.Empty(fixture.Store.Deliveries);
    }

    /// <summary>以不同結果碼重播原操作鍵會發生衝突；重播相同內容只保留一筆封閉的結果稽核。</summary>
    [Fact]
    public async Task Care_ResultCodeOnly_NoFreeTextDiagnosis()
    {
        var fixture = new Fixture();
        var task = await fixture.OpenAsync();
        var operation = Guid.NewGuid();
        Assert.Equal(CareMutationResult.Applied, await fixture.Service.RecordResultAsync(task, fixture.Leader, operation,
            CareResultCode.NeedsFollowUp, false, default));
        Assert.Equal(CareMutationResult.AlreadyApplied, await fixture.Service.RecordResultAsync(task, fixture.Leader, operation,
            CareResultCode.NeedsFollowUp, false, default));
        var original = Assert.Single(fixture.Store.Notes).Value;
        Assert.Equal(operation, original.OperationId);
        Assert.Equal(CareResultCode.NeedsFollowUp, original.Code);
        var next = Guid.NewGuid();
        Assert.Equal(CareMutationResult.Applied, await fixture.Service.RecordResultAsync(
            fixture.Store.Tasks[task.Id], fixture.Leader, next, CareResultCode.Contacted, true, default));
        Assert.NotEqual(original.LogId, fixture.Store.Notes.Values.Single(note => note.OperationId == next).LogId);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await fixture.Service.RecordResultAsync(task,
            fixture.Leader, operation, CareResultCode.Contacted, false, default));
        await Assert.ThrowsAsync<ArgumentException>(async () => await fixture.Service.RecordResultAsync(task,
            fixture.Leader, Guid.NewGuid(), (CareResultCode)99, false, default));
        Assert.DoesNotContain(typeof(CareResultWrite).GetProperties(), p => p.PropertyType == typeof(string));
        Assert.Single(fixture.Store.Deliveries);
    }

    /// <summary>以假時鐘檢查期限邊界、過期候選及明確二階等待；只通知區長與牧者各一次。</summary>
    [Fact]
    public async Task Care_Overdue_Escalates()
    {
        var fixture = new Fixture();
        var task = await fixture.OpenAsync();
        var job = new CareEscalationJob(fixture.Clock, fixture.Store);
        var wait = TimeSpan.FromDays(2);
        fixture.Clock.UtcNow = Opened.AddDays(7).AddTicks(-1);
        Assert.Equal(CareMutationResult.NoChange, await job.TryEscalateAsync(task, fixture.Area, wait, default));
        fixture.Clock.UtcNow = Opened.AddDays(7);
        Assert.Equal(CareMutationResult.Applied, await job.TryEscalateAsync(task, fixture.Area, wait, default));
        var escalated = fixture.Store.Tasks[task.Id];
        Assert.Equal(CareEscalationLevel.Area, escalated.Level);
        Assert.Equal(fixture.Area.ContactId, escalated.AssigneeContactId);
        Assert.Equal(fixture.Clock.UtcNow.Add(wait), escalated.DueAtUtc);
        fixture.Clock.UtcNow = Opened.AddDays(9);
        Assert.Equal(CareMutationResult.NoChange, await job.TryEscalateAsync(task, fixture.Area, wait, default));
        await Assert.ThrowsAsync<ArgumentException>(async () => await job.TryEscalateAsync(escalated, fixture.Area, wait, default));
        Assert.Equal(CareMutationResult.Applied, await job.TryEscalateAsync(escalated, fixture.Pastor, wait, default));
        var last = fixture.Store.Tasks[task.Id];
        Assert.Equal(CareEscalationLevel.Pastor, last.Level);
        Assert.Null(last.DueAtUtc);
        Assert.Equal(CareMutationResult.NoChange, await job.TryEscalateAsync(last, fixture.Pastor, wait, default));
        Assert.Equal(new[] { fixture.Leader.ContactId, fixture.Area.ContactId, fixture.Pastor.ContactId },
            fixture.Store.Deliveries.Values.OrderBy(d => d.Level).Select(d => d.Recipient.ContactId));
    }

    /// <summary>正式再出席首次自動結案，原事件重送不改列版本，也不增加任何投遞。</summary>
    [Fact]
    public async Task Care_Attended_AutoClosed()
    {
        var fixture = new Fixture();
        var task = await fixture.OpenAsync();
        var job = new CareAutoCloseHandler(new ChurchClock(fixture.Clock), fixture.Store);
        var occurred = Opened.AddDays(7);
        fixture.Clock.UtcNow = occurred.AddHours(1);
        var attendance = fixture.Attendance(task.Key.TriggerWeek.AddDays(7), occurred, occurred);
        Assert.Equal(CareMutationResult.Applied, await job.TryCloseAsync(task, attendance, default));
        var closed = fixture.Store.Tasks[task.Id];
        Assert.Equal(CareTaskStatus.AutoClosed, closed.Status);
        Assert.Equal(CareMutationResult.NoChange, await job.TryCloseAsync(task, attendance, default));
        Assert.Equal(closed, fixture.Store.Tasks[task.Id]);
        Assert.Single(fixture.Store.Deliveries);
    }

    /// <summary>先前會期在新任務之後補登，不構成後續真實出席；異教會同人也不會寫入。</summary>
    [Fact]
    public async Task Care_BackfillOrForeignAttendance_DoesNotClose()
    {
        var fixture = new Fixture();
        var task = await fixture.OpenAsync();
        var job = new CareAutoCloseHandler(new ChurchClock(fixture.Clock), fixture.Store);
        fixture.Clock.UtcNow = Opened.AddDays(1);
        var late = fixture.Attendance(task.Key.TriggerWeek, Scheduled.AddHours(-2), fixture.Clock.UtcNow);
        Assert.Equal(CareMutationResult.NoChange, await job.TryCloseAsync(task, late, default));
        var foreign = late with { Record = late.Record with { Scope = new AttendanceScope(Guid.NewGuid(), task.Key.Scope.ChurchId) } };
        await Assert.ThrowsAsync<ArgumentException>(async () => await job.TryCloseAsync(task, foreign, default));
        Assert.Equal(task, fixture.Store.Tasks[task.Id]);
    }

    /// <summary>逾期轉區長與出席同時到達時，舊列版本要求重讀；同一確定出席在新版本仍可自動結案。</summary>
    [Fact]
    public async Task Care_ConcurrentEscalationAndAttendance_ClosesAfterVersionRetry()
    {
        var fixture = new Fixture();
        var pending = await fixture.OpenAsync();
        var clock = new ChurchClock(fixture.Clock);
        var escalation = new CareEscalationJob(fixture.Clock, fixture.Store);
        var autoClose = new CareAutoCloseHandler(clock, fixture.Store);
        fixture.Clock.UtcNow = Opened.AddDays(7);
        var attendance = fixture.Attendance(pending.Key.TriggerWeek.AddDays(7), fixture.Clock.UtcNow, fixture.Clock.UtcNow);

        Assert.Equal(CareMutationResult.Applied, await escalation.TryEscalateAsync(pending, fixture.Area,
            TimeSpan.FromDays(2), default));
        Assert.Equal(CareMutationResult.RetryRequired, await autoClose.TryCloseAsync(pending, attendance, default));
        var escalated = fixture.Store.Tasks[pending.Id];
        Assert.Equal(CareMutationResult.Applied, await autoClose.TryCloseAsync(escalated, attendance, default));
        Assert.Equal(CareTaskStatus.AutoClosed, fixture.Store.Tasks[pending.Id].Status);
        Assert.Equal(2, fixture.Store.Deliveries.Count);
    }

    /// <summary>測試案單一 owner 持有資料與時鐘；每個交易的完成結果由測試等待，無外部生命週期。</summary>
    private sealed class Fixture
    {
        public Fixture()
        {
            Subject = new CareTaskSubject(new AttendanceScope(Guid.NewGuid(), Guid.NewGuid()), Guid.NewGuid(), Guid.NewGuid());
            Leader = Recipient(CareWorkerRole.GroupLeader);
            Area = Recipient(CareWorkerRole.AreaLeader);
            Pastor = Recipient(CareWorkerRole.Pastor);
            Store = new AtomicStore();
            Store.SetOwner(Leader);
            Store.SetOwner(Area);
            Store.SetOwner(Pastor);
            Service = new CareTaskService(new ChurchClock(Clock), Store);
        }

        public CareTaskSubject Subject { get; }
        public CareWorker Leader { get; }
        public CareWorker Area { get; }
        public CareWorker Pastor { get; }
        public ManualClock Clock { get; } = new() { UtcNow = Opened };
        public AtomicStore Store { get; }
        public CareTaskService Service { get; }

        public Task<CareMutationResult> CreateAsync() =>
            Service.CreateDetectedAsync(Subject, CareDetectionReason.ConsecutiveAbsences, Scheduled, Leader, default);

        public async Task<CareTaskSnapshot> OpenAsync()
        {
            Assert.Equal(CareMutationResult.Applied, await CreateAsync());
            return Assert.Single(Store.Tasks.Values);
        }

        public CareConfirmedAttendance Attendance(DateTime week, DateTimeOffset occurred, DateTimeOffset recorded) =>
            new(new AttendanceRecord(Guid.NewGuid(), Subject.Scope, Subject.ContactId, Subject.GroupId,
                AttendanceMeeting.SmallGroup, week, recorded), occurred);

        private CareWorker Recipient(CareWorkerRole role) => new(Subject.Scope, Subject.GroupId, Guid.NewGuid(), role);
    }

    /// <summary>測試配置的一個 UTC 瞬間；只在無並行測試中的操作間變更，沒有計時器或訂閱。</summary>
    private sealed class ManualClock : IClock
    {
        public DateTimeOffset UtcNow { get; set; }
    }

    /// <summary>有限交易替身使用一個 lock 模擬唯一鍵、版本比對及投遞保留同時提交。只屬單一測試，無需 Dispose。</summary>
    private sealed class AtomicStore : ICareTaskTransactions
    {
        private const int Limit = 16;
        private readonly object gate = new();
        private readonly Dictionary<CareWorkerRole, CareWorker> owners = new();

        public Dictionary<Guid, CareTaskSnapshot> Tasks { get; } = new();
        public Dictionary<Guid, CareDeliveryIntent> Deliveries { get; } = new();
        public Dictionary<Guid, CareResultWrite> Notes { get; } = new();

        public void SetOwner(CareWorker owner) => owners[owner.Role] = owner;

        public Task<CareMutationResult> CreateAsync(CareTaskCreate command, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (gate)
            {
                var id = command.Delivery.TaskId;
                if (!IsCurrent(command.Delivery.Recipient)) return Task.FromResult(CareMutationResult.NoChange);
                if (Tasks.ContainsKey(id)) return Task.FromResult(CareMutationResult.AlreadyApplied);
                CheckBudget();
                Tasks.Add(id, new CareTaskSnapshot(id, command.Key, command.Delivery.Recipient.GroupId,
                    command.Delivery.Recipient.ContactId, CareTaskStatus.Pending, CareEscalationLevel.Group,
                    command.OpenedAtUtc, command.DueAtUtc, 1));
                Deliveries.Add(command.Delivery.Id, command.Delivery);
                return Task.FromResult(CareMutationResult.Applied);
            }
        }

        public Task<CareMutationResult> RecordResultAsync(CareResultWrite command, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (gate)
            {
                if (!IsCurrent(command.Actor)) return Task.FromResult(CareMutationResult.NoChange);
                if (Notes.TryGetValue(command.LogId, out var prior))
                {
                    if (prior.Expected.Id != command.Expected.Id || prior.Actor != command.Actor ||
                        prior.Code != command.Code || prior.Close != command.Close)
                        throw new InvalidOperationException("合成稽核操作衝突。");
                    return Task.FromResult(CareMutationResult.AlreadyApplied);
                }
                if (!TryMatch(command.Expected, out var row) || row.Status is CareTaskStatus.Closed or CareTaskStatus.AutoClosed)
                    return Task.FromResult(CareMutationResult.NoChange);
                CheckBudget();
                Notes.Add(command.LogId, command);
                Tasks[row.Id] = row with
                {
                    Version = row.Version + 1,
                    Status = command.Close ? CareTaskStatus.Closed : CareTaskStatus.InProgress
                };
                return Task.FromResult(CareMutationResult.Applied);
            }
        }

        public Task<CareMutationResult> EscalateAsync(CareEscalationWrite command, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (gate)
            {
                if (!IsCurrent(command.Delivery.Recipient) || !TryMatch(command.Expected, out var row))
                    return Task.FromResult(CareMutationResult.NoChange);
                CheckBudget();
                Tasks[row.Id] = row with
                {
                    Version = row.Version + 1,
                    Status = CareTaskStatus.Escalated,
                    Level = command.Delivery.Level,
                    AssigneeContactId = command.Delivery.Recipient.ContactId,
                    DueAtUtc = command.NextDueAtUtc
                };
                Deliveries.Add(command.Delivery.Id, command.Delivery);
                return Task.FromResult(CareMutationResult.Applied);
            }
        }

        public Task<CareMutationResult> AutoCloseAsync(CareAutoCloseWrite command, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (gate)
            {
                if (!Tasks.TryGetValue(command.Expected.Id, out var row) || row.Key != command.Expected.Key ||
                    row.GroupId != command.Expected.GroupId || row.Status is CareTaskStatus.Closed or CareTaskStatus.AutoClosed)
                    return Task.FromResult(CareMutationResult.NoChange);
                if (row != command.Expected) return Task.FromResult(CareMutationResult.RetryRequired);
                Tasks[row.Id] = row with { Version = row.Version + 1, Status = CareTaskStatus.AutoClosed };
                return Task.FromResult(CareMutationResult.Applied);
            }
        }

        private bool TryMatch(CareTaskSnapshot expected, out CareTaskSnapshot row) =>
            Tasks.TryGetValue(expected.Id, out row) && row == expected;

        private bool IsCurrent(CareWorker worker) => owners.TryGetValue(worker.Role, out var owner) && owner == worker;

        private void CheckBudget()
        {
            if (Tasks.Count >= Limit || Deliveries.Count >= Limit || Notes.Count >= Limit)
                throw new InvalidOperationException("已超出合成交易測試容量。");
        }
    }
}
