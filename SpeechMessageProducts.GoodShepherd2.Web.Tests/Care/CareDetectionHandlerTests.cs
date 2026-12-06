/*
檔案整體說明
目的與定位：離線驗證 G2-3 在 F4 接到單教會期次後，對完整權威資料安全評估及提交。
主要功能與流程：合成單教會、正式小組和有界十二週分類，注入漏傳、跨範圍、截斷、重複、取消與來源故障。
斷言只有原週一瞬間形成候選、同人同因同週沿用同 ID、壞快照不部分派工、來源失敗例外保持原物件。
使用邊界與維護：測試 owner 各自持有固定時鐘、正式鍵合成交易與來源替身，容量有限，所有工作完成才結束；
取消來源由測試 using 釋放。無 F4 SQL、Dataverse、LINE 或需等待排空的外部資源，不宣稱正式環境驗收。
*/
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.CareTasks;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd2.Web.Care;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Care;

/// <summary>保護工作以原定期次運算，且只有同範圍權威證據可觸發持久命令。</summary>
public sealed class CareDetectionHandlerTests
{
    private static readonly DateTimeOffset Scheduled = new(2026, 12, 6, 22, 0, 0, TimeSpan.Zero);
    private static readonly DateTime TriggerWeek = new(2026, 12, 6);
    private const string Payload = """{"scheduledForUtc":"2026-12-06T22:00:00Z"}""";

    /// <summary>延遲到下一週執行仍用原週，兩種聚會同時命中同理由只提交一次且重播仍用固定鍵。</summary>
    [Fact]
    public async Task Care_SameTriggerWeek_OneTask()
    {
        var f = new Fixture();
        f.Candidates = [f.Snapshot(AttendanceMeeting.SmallGroup), f.Snapshot(AttendanceMeeting.Sunday)];
        await f.Handler.ExecuteAsync(f.Scope, Payload, default);
        await f.Handler.ExecuteAsync(f.Scope, Payload.Replace("00Z", "00+00:00", StringComparison.Ordinal), default);

        Assert.Equal(Scheduled, f.ReadAsOf);
        Assert.Equal(TriggerWeek, f.ReadWeek);
        Assert.Equal(2, f.Commands.Count);
        Assert.All(f.Commands, write =>
        {
            Assert.Equal(f.TaskSubject.Scope, write.Key.Scope);
            Assert.Equal(TriggerWeek, write.Key.TriggerWeek);
            Assert.Equal(CareTaskReason.ConsecutiveAbsences, write.Key.Reason);
            Assert.Equal(f.Leader, write.Delivery.Recipient);
        });
        Assert.Single(f.Committed);
        Assert.Equal(f.Commands[0].Key.GetTaskId(), f.Commands[1].Key.GetTaskId());
    }

    /// <summary>在最接近的三個會期中保持未上傳分類，即使常態出席已達標也不寫任務。</summary>
    [Fact]
    public async Task Care_UnknownAttendance_NotCountedAsAbsent()
    {
        var f = new Fixture();
        f.Candidates = [f.Snapshot(AttendanceMeeting.SmallGroup, CareAttendanceState.Unknown)];
        await f.Handler.ExecuteAsync(f.Scope, Payload, default);
        Assert.Empty(f.Commands);
    }

    /// <summary>兩個已確認的不同原因保留不同正式鍵，避免聚合時把原因混成一個資料列。</summary>
    [Fact]
    public async Task Care_DistinctReasons_PreserveDistinctCanonicalKeys()
    {
        var f = new Fixture();
        var source = f.Snapshot(AttendanceMeeting.SmallGroup);
        var rows = source.Attendance.Weeks.ToArray();
        rows[3] = rows[3] with { State = CareAttendanceState.Present };
        f.Candidates = [source with { Attendance = source.Attendance with { Weeks = rows } }];
        await f.Handler.ExecuteAsync(f.Scope, Payload, default);
        Assert.Equal(new[] { CareTaskReason.ConsecutiveAbsences, CareTaskReason.FrequencyDecline },
            f.Commands.Select(command => command.Key.Reason));
        Assert.Equal(2, f.Committed.Count);
    }

    /// <summary>原定瞬間須是台北週一 06:00，JSON 不可帶租戶、雙重瞬間、本地時間或早於排程執行。</summary>
    [Theory]
    [InlineData("""{"scheduledForUtc":"2026-12-06T21:59:59Z"}""")]
    [InlineData("""{"scheduledForUtc":"2026-12-06T22:00:00"}""")]
    [InlineData("""{"scheduledForUtc":"2026-12-07T06:00:00+08:00"}""")]
    [InlineData("""{"scheduledForUtc":"2026-12-06T22:00:00Z","tenantId":"external"}""")]
    [InlineData("""{"scheduledForUtc":"2026-12-06T22:00:00Z","scheduledForUtc":"2026-12-06T22:00:00Z"}""")]
    [InlineData("""{"scheduledForUtc":"2026-12-20T22:00:00Z"}""")]
    [InlineData("""{"scheduledForUtc":""")]
    public async Task Care_InvalidPayload_IsRejectedBeforeAuthority(string payload)
    {
        var f = new Fixture();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Handler.ExecuteAsync(f.Scope, payload, default));
        Assert.Equal(0, f.ReadCount);
        Assert.Empty(f.Commands);
    }

    /// <summary>空或異教會的 JobScope 不可讀其他來源；工作本文也沒有取得或覆蓋正式範圍的機會。</summary>
    [Theory]
    [InlineData("organization")]
    [InlineData("product")]
    [InlineData("no-tenant")]
    [InlineData("empty-tenant")]
    public async Task Care_NeedsTheDeploymentAndChurchScope(string fault)
    {
        var f = new Fixture();
        var scope = fault switch
        {
            "organization" => f.Scope with { OrganizationId = Guid.NewGuid() },
            "product" => f.Scope with { Product = "other-product" },
            "no-tenant" => f.Scope with { TenantId = null },
            _ => f.Scope with { TenantId = Guid.Empty }
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Handler.ExecuteAsync(scope, Payload, default));
        Assert.Equal(0, f.ReadCount);
        Assert.Empty(f.Commands);
    }

    /// <summary>在有效候選後注入來源衝突，整批完成驗證前不得寫第一筆任務。</summary>
    [Theory]
    [InlineData("foreign-church")]
    [InlineData("foreign-person")]
    [InlineData("other-group")]
    [InlineData("bad-leader")]
    [InlineData("double-row")]
    [InlineData("partial")]
    [InlineData("more")]
    [InlineData("wrong-time")]
    [InlineData("no-source")]
    public async Task Care_InvalidOrIncompleteAuthority_DoesNotPartiallyPublish(string fault)
    {
        var f = new Fixture();
        var first = f.Snapshot(AttendanceMeeting.SmallGroup);
        var second = f.Snapshot(AttendanceMeeting.Sunday);
        switch (fault)
        {
            case "foreign-church":
                second = second with { Subject = second.Subject with
                    { Scope = second.Subject.Scope with { ChurchId = Guid.NewGuid() } } };
                break;
            case "foreign-person":
                second = second with { Attendance = second.Attendance with
                    { Subject = second.Attendance.Subject with { ContactId = Guid.NewGuid() } } };
                break;
            case "other-group":
                var otherGroup = Guid.NewGuid();
                second = second with
                {
                    Subject = second.Subject with { GroupId = otherGroup },
                    Leader = second.Leader with { GroupId = otherGroup }
                };
                break;
            case "bad-leader":
                second = second with { Leader = second.Leader with { ContactId = second.Subject.ContactId } };
                break;
            case "double-row":
                second = first;
                break;
            case "partial":
                second = second with { Attendance = second.Attendance with { Weeks = [] } };
                break;
            case "more":
                f.HasMore = true;
                break;
            case "wrong-time":
                f.SnapshotAsOf = Scheduled.AddHours(1);
                break;
            case "no-source":
                f.Missing = true;
                break;
        }

        f.Candidates = [first, second];
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Handler.ExecuteAsync(f.Scope, Payload, default));
        Assert.Empty(f.Commands);
    }

    /// <summary>即使來源未標示還有資料，超出單次預算也拒絕，不截斷重複列或嘗試送出部分候選。</summary>
    [Fact]
    public async Task Care_OversizedSnapshotIsRejected()
    {
        var f = new Fixture();
        f.Candidates = Enumerable.Repeat(f.Snapshot(AttendanceMeeting.SmallGroup), 501).ToArray();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Handler.ExecuteAsync(f.Scope, Payload, default));
        Assert.Empty(f.Commands);
    }

    /// <summary>真正來源故障以同一例外交 F4，取消也不變成成功或缺席推論。</summary>
    [Fact]
    public async Task Care_SourceFailureAndCallerCancellation_ArePreserved()
    {
        var f = new Fixture();
        var failure = new TimeoutException("Synthetic source failure");
        f.Failure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<TimeoutException>(() => f.Handler.ExecuteAsync(f.Scope, Payload, default)));
        using var stop = new CancellationTokenSource();
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Handler.ExecuteAsync(f.Scope, Payload, stop.Token));
        Assert.Equal(1, f.ReadCount);
        Assert.Empty(f.Commands);
    }

    /// <summary>取消到達後先等待借入來源完成清理，即使來源仍回快照也不進入任務建立。</summary>
    [Fact]
    public async Task Care_CancellationDrainsSourceBeforeReturning()
    {
        var f = new Fixture
        {
            SourceEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            SourceDrain = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        f.Candidates = [f.Snapshot(AttendanceMeeting.SmallGroup)];
        using var stop = new CancellationTokenSource();
        var run = f.Handler.ExecuteAsync(f.Scope, Payload, stop.Token);
        try
        {
            await f.SourceEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await stop.CancelAsync();
            Assert.False(run.IsCompleted);
            Assert.Empty(f.Commands);
        }
        finally
        {
            f.SourceDrain.TrySetResult();
        }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.Empty(f.Commands);
    }

    /// <summary>模擬權威交易已提交但回應故障，再執行沿同一正式鍵對帳且保留第一次的實際例外。</summary>
    [Fact]
    public async Task Care_UnknownCommitResumeReusesTheSameBusinessKey()
    {
        var failure = new TimeoutException("Synthetic readback failure");
        var f = new Fixture { FailAfterCommit = failure };
        f.Candidates = [f.Snapshot(AttendanceMeeting.SmallGroup)];
        Assert.Same(failure, await Assert.ThrowsAsync<TimeoutException>(
            () => f.Handler.ExecuteAsync(f.Scope, Payload, default)));
        await f.Handler.ExecuteAsync(f.Scope, Payload, default);
        Assert.Single(f.Committed);
        Assert.Equal(2, f.Commands.Count);
        Assert.Equal(f.Commands[0].Delivery.Id, f.Commands[1].Delivery.Id);
    }

    /// <summary>每案有界的資料來源與交易替身，共用產品的實際 CareTaskService；沒有外部資源或背景工作。</summary>
    private sealed class Fixture : ICareDetectionSource, ICareTaskTransactions, IClock
    {
        public Fixture()
        {
            var scope = new AttendanceScope(Guid.NewGuid(), Guid.NewGuid());
            Scope = new JobScope("GoodShepherd2", scope.OrganizationId, scope.ChurchId);
            TaskSubject = new CareTaskSubject(scope, Guid.NewGuid(), Guid.NewGuid());
            Leader = new CareWorker(scope, TaskSubject.GroupId, Guid.NewGuid(), CareWorkerRole.GroupLeader);
            var clock = new ChurchClock(this);
            Handler = new CareDetectionHandler(scope.OrganizationId, clock, this, new CareTaskService(clock, this),
                new CareDetectionPolicy(3, 3, 75m, 2));
        }

        public JobScope Scope { get; }
        public CareTaskSubject TaskSubject { get; }
        public CareWorker Leader { get; }
        public CareDetectionHandler Handler { get; }
        public DateTimeOffset UtcNow => Scheduled.AddDays(8);
        public int ReadCount { get; private set; }
        public DateTimeOffset? ReadAsOf { get; private set; }
        public DateTime? ReadWeek { get; private set; }
        public DateTimeOffset SnapshotAsOf { get; set; } = Scheduled;
        public bool Missing { get; set; }
        public bool HasMore { get; set; }
        public Exception? Failure { get; set; }
        public Exception? FailAfterCommit { get; set; }
        public TaskCompletionSource? SourceEntered { get; init; }
        public TaskCompletionSource? SourceDrain { get; init; }
        public IReadOnlyList<CareDetectionCandidate> Candidates { get; set; } = [];
        public List<CareTaskCreate> Commands { get; } = [];
        public HashSet<Guid> Committed { get; } = [];

        public CareDetectionCandidate Snapshot(AttendanceMeeting meeting, CareAttendanceState latest = CareAttendanceState.Absent)
        {
            var subject = new CareDetectionSubject(TaskSubject.Scope, TaskSubject.ContactId, meeting,
                meeting == AttendanceMeeting.SmallGroup ? TaskSubject.GroupId : null);
            var weeks = Enumerable.Range(0, 12).Select(i => new CareAttendanceWeek(subject, TriggerWeek.AddDays(-7 * i),
                i == 0 ? latest : i < 4 ? CareAttendanceState.Absent : i < 10
                    ? CareAttendanceState.Present : CareAttendanceState.Unknown)).ToArray();
            return new CareDetectionCandidate(TaskSubject, Leader, new CareDetectionSnapshot(subject, TriggerWeek, weeks, null));
        }

        public async Task<CareDetectionBatch?> ReadAsync(AttendanceScope scope, DateTimeOffset scheduledForUtc,
            DateTime triggerWeek, int maximumSeries, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal(TaskSubject.Scope, scope);
            Assert.Equal(500, maximumSeries);
            ReadCount++;
            ReadAsOf = scheduledForUtc;
            ReadWeek = triggerWeek;
            if (Failure is not null)
                return await Task.FromException<CareDetectionBatch?>(Failure);
            SourceEntered?.TrySetResult();
            if (SourceDrain is { } drain)
                await drain.Task;
            return Missing ? null : new CareDetectionBatch(scope, SnapshotAsOf, triggerWeek, Candidates, HasMore);
        }

        public Task<CareMutationResult> CreateAsync(CareTaskCreate command, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.True(Commands.Count < 8);
            Commands.Add(command);
            var added = Committed.Add(command.Key.GetTaskId());
            if (added && FailAfterCommit is { } failure)
            {
                FailAfterCommit = null;
                return Task.FromException<CareMutationResult>(failure);
            }
            return Task.FromResult(added ? CareMutationResult.Applied : CareMutationResult.AlreadyApplied);
        }

        public Task<CareMutationResult> RecordResultAsync(CareResultWrite command, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("合成建立不處理結果。");

        public Task<CareMutationResult> EscalateAsync(CareEscalationWrite command, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("合成建立不處理升級。");

        public Task<CareMutationResult> AutoCloseAsync(CareAutoCloseWrite command, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("合成建立不處理結案。");
    }
}
