/*
檔案整體說明
目的與定位：驗證 G2-2 回報、彙總、區長和牧師查詢的離線產品行為。只使用測試持有的
合成教會、牧養樹、出席列和原子資料端，不建立真實 D365、SQL 或 LINE 傳輸。
主要功能與流程：注入牧養搬移、未回報、相同小組同週競爭、跨區、跨教會列和中途失敗，
斷言歷史路徑、完整上一版、穩定識別和區長訊息；併行場景以可等待閘門阻隔讀取。
使用邊界與維護：測試各自持有 fixture，隔離案例使用一個共用快照資料端與閘門。阻隔閘門在 finally 開放，
取消權杖由該測試釋放。測試資料於方法結束後不再保留，不把合成證據視為跨程序資料庫驗收。
*/
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Pastoral;
using SpeechMessageProducts.GoodShepherd.Core.WeeklyRollup;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.WeeklyRollup;

/// <summary>以真實的核心服務檢查一週一報、完整彙總及各讀取邊界。</summary>
public sealed class WeeklyRollupTests
{
    /// <summary>首次回報後搬移組別，彙總仍顯示原區域和原路徑並拒絕重送改寫。</summary>
    [Fact]
    public async Task Weekly_NodeMoved_HistoryUnchanged()
    {
        var f = new Fixture();
        var first = await f.SubmitAsync(f.GroupA, 8);
        f.MoveGroupA();
        var retry = await f.SubmitAsync(f.GroupA, 99);
        var snapshot = await f.CloseAndRunAsync();
        var row = Assert.Single(snapshot.Rows, row => row.GroupId == f.GroupA);
        Assert.Equal(first.Id, retry.Id);
        Assert.Equal(f.AreaA, row.AreaId);
        Assert.Collection(row.Path.Nodes, node => Assert.Equal("甲區", node.Name), node => Assert.Equal("同名小組", node.Name));
        Assert.Equal(8, row.Present);
    }

    /// <summary>未回報即使存在出席簽到亦是未知，與已回報零人分開計算。</summary>
    [Fact]
    public async Task Weekly_NotUploaded_Unknown()
    {
        var f = new Fixture();
        await f.SubmitAsync(f.GroupA, 0);
        f.Attendance = [f.Mark(f.GroupB)];
        var snapshot = await f.CloseAndRunAsync();
        Assert.Equal(0, Assert.Single(snapshot.Rows, row => row.GroupId == f.GroupA).Present);
        var missing = Assert.Single(snapshot.Rows, row => row.GroupId == f.GroupB);
        Assert.Null(missing.Present);
        Assert.Null(missing.LinkedAttendance);
        Assert.Equal(1, snapshot.Totals.Uploaded);
        Assert.Equal(1, snapshot.Totals.Unknown);
        Assert.Equal(0, snapshot.Totals.Present);
    }

    /// <summary>同名正式小組保留兩列，區長只能取得本區的一列與該列的合計。</summary>
    [Fact]
    public async Task Weekly_AreaLeader_OnlyOwnArea()
    {
        var f = new Fixture();
        await f.SubmitAsync(f.GroupA, 3);
        await f.SubmitAsync(f.GroupB, 50);
        await f.CloseAndRunAsync();
        var contact = Guid.NewGuid();
        f.Recipients = [new WeeklyAreaLeader(f.Scope, f.AreaA, contact)];
        await f.AreaJob.RunAsync(f.Period, CancellationToken.None);
        var message = Assert.Single(f.Notices);
        Assert.Equal(contact, message.Recipient.ContactId);
        Assert.Equal(3, message.Totals.Present);
        Assert.Equal(f.GroupA, Assert.Single((await f.Query.ReadAreaAsync(f.Period, f.AreaA, CancellationToken.None))!.Rows).GroupId);
        Assert.Equal(2, (await f.Query.ReadChurchAsync(f.Period, CancellationToken.None))!.Rows.Count);
    }

    /// <summary>使用兩個獨立服務物件同時交同一週的候選，資料端只建立一個可重讀的正式身分。</summary>
    [Fact]
    public async Task Weekly_SameGroupSameWeek_OneReport()
    {
        var f = new Fixture();
        using var drain = new CancellationTokenSource();
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var count = 0;
        f.BeforeCreate = async () =>
        {
            if (Interlocked.Increment(ref count) == 2) entered.TrySetResult(true);
            await release.Task;
        };
        var first = f.SubmitAsync(f.GroupA, 8);
        var second = f.SubmitAsync(f.GroupA, 99);
        try
        {
            Assert.Same(entered.Task, await Task.WhenAny(entered.Task, Task.Delay(TimeSpan.FromSeconds(5), drain.Token)));
        }
        finally
        {
            drain.Cancel();
            release.TrySetResult(true);
            await Task.WhenAll(first, second);
        }
        var firstReport = await first;
        var secondReport = await second;
        Assert.Equal(firstReport.Id, secondReport.Id);
        Assert.Single(f.Reports);
        Assert.Equal("20261206", firstReport.Period.WeekKey);
        Assert.Equal($"{f.Scope.ChurchId:N}_{f.GroupA:N}_20261206", firstReport.DedupeKey);
    }

    /// <summary>第二次彙總在載入出席列時故障，讀取仍用第一版，之後可重跑並完整更新。</summary>
    [Fact]
    public async Task Weekly_RollupFailure_PreviousSnapshotKept()
    {
        var f = new Fixture();
        await f.SubmitAsync(f.GroupA, 4);
        var previous = await f.CloseAndRunAsync();
        var failure = new TimeoutException("合成出席讀取逾時");
        f.BeforeAttendance = () => throw failure;
        Assert.Same(failure, await Assert.ThrowsAsync<TimeoutException>(() => f.Job.RunAsync(f.Period, CancellationToken.None)));
        Assert.Same(previous, await f.Query.ReadChurchAsync(f.Period, CancellationToken.None));
        Assert.Equal(0, f.Gate.ActiveCount);
        f.BeforeAttendance = null;
        f.Attendance = [f.Mark(f.GroupA)];
        var current = await f.CloseAndRunAsync();
        Assert.Equal(2, current.Version);
        Assert.Equal(1, Assert.Single(current.Rows, row => row.GroupId == f.GroupA).LinkedAttendance);
        Assert.Equal(0, Assert.Single(previous.Rows, row => row.GroupId == f.GroupA).LinkedAttendance);
    }

    /// <summary>同一教會有同名小組時仍保留各組，重複正式出席識別與跨教會列都拒絕發布。</summary>
    [Fact]
    public async Task Weekly_RejectsMalformedAttendanceAndPreservesPrevious()
    {
        var f = new Fixture();
        await f.SubmitAsync(f.GroupA, 1);
        await f.SubmitAsync(f.GroupB, 2);
        var previous = await f.CloseAndRunAsync();
        var mark = f.Mark(f.GroupA);
        f.Attendance = [mark, mark];
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Job.RunAsync(f.Period, CancellationToken.None));
        f.Attendance = [mark with { Period = new WeeklyPeriod(new WeeklyScope(f.Scope.OrganizationId, Guid.NewGuid()), f.Period.LocalSunday) }];
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Job.RunAsync(f.Period, CancellationToken.None));
        Assert.Same(previous, await f.Query.ReadChurchAsync(f.Period, CancellationToken.None));
        Assert.Equal(0, f.Gate.ActiveCount);
    }

    /// <summary>對同一快照資料端並行提交四個重疊識別範圍，讀取按完整分區驗證並拒絕資料端錯投。</summary>
    [Fact]
    public async Task Weekly_ParallelChurchesAndWeeks_AreIsolated()
    {
        var snapshots = new SnapshotStore();
        var gate = new WeeklyRollupGate();
        var scope = new WeeklyScope(Guid.NewGuid(), Guid.NewGuid());
        var earlier = new DateTimeOffset(2026, 11, 29, 3, 0, 0, TimeSpan.Zero);
        var primary = new Fixture(snapshots, gate, scope);
        var otherChurch = new Fixture(snapshots, gate, scope with { ChurchId = Guid.NewGuid() });
        var otherOrganization = new Fixture(snapshots, gate, scope with { OrganizationId = Guid.NewGuid() });
        var priorWeek = new Fixture(snapshots, gate, scope, earlier);
        var fixtures = new[] { primary, otherChurch, otherOrganization, priorWeek };
        var expected = new[] { 6, 14, 23, 37 };
        await Task.WhenAll(fixtures.Select((item, index) => item.SubmitAsync(item.GroupA, expected[index])));

        using var timeout = new CancellationTokenSource();
        var allEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = 0;
        foreach (var item in fixtures)
            item.BeforeAttendance = () =>
            {
                if (Interlocked.Increment(ref entered) == fixtures.Length) allEntered.TrySetResult(true);
                return release.Task;
            };

        var builds = fixtures.Select(item => item.CloseAndRunAsync()).ToArray();
        var query = new PastorDashboardQuery(snapshots);
        try
        {
            Assert.Same(allEntered.Task, await Task.WhenAny(allEntered.Task, Task.Delay(TimeSpan.FromSeconds(5), timeout.Token)));
            Assert.Equal(fixtures.Length, gate.ActiveCount);
            var pending = await Task.WhenAll(fixtures.Select(item => query.ReadChurchAsync(item.Period, CancellationToken.None)));
            Assert.All(pending, snapshot => Assert.Null(snapshot));
        }
        finally
        {
            timeout.Cancel();
            release.TrySetResult(true);
            await Task.WhenAll(builds);
            foreach (var item in fixtures) item.BeforeAttendance = null;
        }

        var published = await Task.WhenAll(fixtures.Select(item => query.ReadChurchAsync(item.Period, CancellationToken.None)));
        for (var index = 0; index < fixtures.Length; index++)
        {
            var snapshot = Assert.IsType<WeeklySnapshot>(published[index]);
            Assert.Equal(fixtures[index].Period, snapshot.Period);
            Assert.Equal(1, snapshot.Version);
            Assert.Equal(expected[index], snapshot.Totals.Present);
            Assert.Equal(fixtures[index].GroupA, Assert.Single(snapshot.Rows, row => row.Present.HasValue).GroupId);
        }
        Assert.Equal(0, gate.ActiveCount);

        foreach (var foreign in fixtures.Skip(1))
        {
            snapshots.ReadKey = _ => foreign.Period;
            try
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() => query.ReadChurchAsync(primary.Period, CancellationToken.None));
                await Assert.ThrowsAsync<InvalidOperationException>(() => primary.Job.RunAsync(primary.Period, CancellationToken.None));
            }
            finally { snapshots.ReadKey = null; }

            Assert.Same(published[0], await query.ReadChurchAsync(primary.Period, CancellationToken.None));
            Assert.Equal(0, gate.ActiveCount);
        }
    }

    /// <summary>讀取保留舊版期間，三十二個競爭作業不啟動第二份候選，取消後閘門歸零可重試。</summary>
    [Fact]
    public async Task Weekly_SingleBuilderDrainsAfterCancellation()
    {
        var f = new Fixture();
        await f.SubmitAsync(f.GroupA, 4);
        var previous = await f.CloseAndRunAsync();
        using var cancellation = new CancellationTokenSource();
        using var drain = new CancellationTokenSource();
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        f.BeforeAttendance = () =>
        {
            entered.TrySetResult(true);
            return Task.Delay(Timeout.Infinite, cancellation.Token);
        };
        var build = f.Job.RunAsync(f.Period, cancellation.Token);
        try
        {
            Assert.Same(entered.Task, await Task.WhenAny(entered.Task, Task.Delay(TimeSpan.FromSeconds(5), drain.Token)));
            var race = await Task.WhenAll(Enumerable.Range(0, 32).Select(_ => f.Job.RunAsync(f.Period, CancellationToken.None)));
            Assert.All(race, result => Assert.False(result));
            Assert.Same(previous, await f.Query.ReadChurchAsync(f.Period, CancellationToken.None));
            Assert.Equal(1, f.Gate.ActiveCount);
        }
        finally
        {
            drain.Cancel();
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => build);
        }
        Assert.Equal(0, f.Gate.ActiveCount);
        f.BeforeAttendance = null;
        Assert.Equal(2, (await f.CloseAndRunAsync()).Version);
    }

    /// <summary>已發布快照不借用來源陣列，接續六十四次重建後在途數仍回到零。</summary>
    [Fact]
    public async Task Weekly_PublicationIsDetachedAndRepeatedGenerationsDrain()
    {
        var f = new Fixture();
        await f.SubmitAsync(f.GroupA, 8);
        var previous = await f.CloseAndRunAsync();
        var detachedSource = previous.Rows.ToArray();
        var detached = new WeeklySnapshot(f.Period, 1, detachedSource);
        detachedSource[0] = detachedSource[0] with { AreaId = Guid.NewGuid() };
        Assert.NotEqual(detachedSource[0].AreaId, detached.Rows[0].AreaId);
        for (var attempt = 2; attempt <= 65; attempt++)
        {
            Assert.Equal(attempt, (await f.CloseAndRunAsync()).Version);
            Assert.Equal(0, f.Gate.ActiveCount);
        }
        Assert.Equal(1, previous.Version);
        Assert.Equal(8, previous.Totals.Present);
    }

    /// <summary>區長名冊第二列跨教會時，合法第一筆也不可成為部分發布。</summary>
    [Fact]
    public async Task Weekly_AreaLeaderForeignDirectoryIsRejectedBeforeFirstSend()
    {
        var f = new Fixture();
        await f.SubmitAsync(f.GroupA, 8);
        await f.CloseAndRunAsync();
        f.Recipients =
        [
            new WeeklyAreaLeader(f.Scope, f.AreaA, Guid.NewGuid()),
            new WeeklyAreaLeader(f.Scope with { ChurchId = Guid.NewGuid() }, f.AreaB, Guid.NewGuid())
        ];
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.AreaJob.RunAsync(f.Period, CancellationToken.None));
        Assert.Empty(f.Notices);
    }

    /// <summary>確立兩側週六邊界的正式週鍵，不讀取作業系統本機時區。</summary>
    [Theory]
    [InlineData(15, 59, "20261129")]
    [InlineData(16, 0, "20261206")]
    public void Weekly_ServerWeekChangesAtTaipeiSaturday(int hour, int minute, string expected)
    {
        var f = new Fixture();
        var instant = new DateTimeOffset(2026, 12, 4, hour, minute, 0, TimeSpan.Zero);
        Assert.Equal(expected, WeeklyPeriod.At(f.Scope, f.Clock, instant).WeekKey);
    }

    /// <summary>測試擁有的正式純值和原子替身；同步閘門只保護短期字典操作，不包住非同步阻隔。</summary>
    private sealed class Fixture : IClock, IPastoralTreeReader, IWeeklyReportStore, IWeeklyAttendanceQuery,
        IWeeklyAreaDirectory, IWeeklyAreaReportSender
    {
        private readonly object sync = new();
        private readonly Dictionary<(WeeklyPeriod, Guid), WeeklyReport> reports = new();
        private readonly SnapshotStore snapshots;
        private bool moved;

        /// <summary>建立指定範圍的離線作業，允許一組競爭測試共享快照資料端與閘門。</summary>
        internal Fixture(SnapshotStore? snapshots = null, WeeklyRollupGate? gate = null, WeeklyScope? scope = null,
            DateTimeOffset? initialTime = null)
        {
            this.snapshots = snapshots ?? new SnapshotStore();
            Gate = gate ?? new WeeklyRollupGate();
            Scope = scope ?? new WeeklyScope(Guid.NewGuid(), Guid.NewGuid());
            UtcNow = initialTime ?? new DateTimeOffset(2026, 12, 6, 3, 0, 0, TimeSpan.Zero);
            Period = WeeklyPeriod.At(Scope, Clock, UtcNow);
        }

        public DateTimeOffset UtcNow { get; set; }
        internal WeeklyScope Scope { get; }
        internal Guid AreaA { get; } = Guid.NewGuid();
        internal Guid AreaB { get; } = Guid.NewGuid();
        internal Guid GroupA { get; } = Guid.NewGuid();
        internal Guid GroupB { get; } = Guid.NewGuid();
        internal WeeklyPeriod Period { get; }
        internal IChurchClock Clock => new ChurchClock(this);
        internal WeeklyRollupGate Gate { get; }
        internal WeeklyRollupJob Job => new(this, this, snapshots, Gate, Clock);
        internal PastorDashboardQuery Query => new(snapshots);
        internal AreaLeaderReportJob AreaJob => new(Query, this, this);
        internal IReadOnlyList<WeeklyReport> Reports => reports.Values.ToArray();
        internal IReadOnlyList<WeeklyAttendance> Attendance { get; set; } = [];
        internal IReadOnlyList<WeeklyAreaLeader> Recipients { get; set; } = [];
        internal List<WeeklyAreaNotice> Notices { get; } = [];
        internal Func<Task>? BeforeAttendance { get; set; }
        internal Func<Task>? BeforeCreate { get; set; }

        internal void MoveGroupA() => moved = true;

        internal Task<WeeklyReport> SubmitAsync(Guid group, int present) =>
            new WeeklyReportService(this, this, Clock, this).SubmitAsync(
                new WeeklyGroup(Scope, group, group == GroupA && !moved ? AreaA : AreaB),
                new WeeklySubmission(present, 0, null, null), CancellationToken.None);

        internal WeeklyAttendance Mark(Guid group) => new(Guid.NewGuid(), Period, group, Guid.NewGuid());

        internal async Task<WeeklySnapshot> CloseAndRunAsync()
        {
            UtcNow = new DateTimeOffset(2026, 12, 12, 2, 0, 0, TimeSpan.Zero);
            Assert.True(await Job.RunAsync(Period, CancellationToken.None));
            return Assert.IsType<WeeklySnapshot>(await Query.ReadChurchAsync(Period, CancellationToken.None));
        }

        public Task<PastoralTreeSnapshot?> ReadAsync(Guid organizationId, Guid churchId, CancellationToken cancellationToken) =>
            Task.FromResult<PastoralTreeSnapshot?>(organizationId == Scope.OrganizationId && churchId == Scope.ChurchId ? Tree() : null);

        private PastoralTreeSnapshot Tree() => new(Scope.OrganizationId, Scope.ChurchId,
            [new(AreaA, null, "甲區"), new(AreaB, null, "乙區"),
             new(GroupA, moved ? AreaB : AreaA, "同名小組"), new(GroupB, AreaB, "同名小組")]);

        public Task<WeeklyReport?> FindAsync(WeeklyPeriod period, Guid groupId, CancellationToken cancellationToken)
        {
            lock (sync) return Task.FromResult(reports.TryGetValue((period, groupId), out var prior) ? prior : null);
        }

        public async Task<WeeklyReport> CreateOnceAsync(WeeklyReport candidate, CancellationToken cancellationToken)
        {
            if (BeforeCreate is not null) await BeforeCreate();
            lock (sync)
            {
                var key = (candidate.Period, candidate.GroupId);
                if (reports.TryGetValue(key, out var previous)) return previous;
                reports.Add(key, candidate);
                return candidate;
            }
        }

        public Task<WeeklyRollupSource> ReadSourceAsync(WeeklyPeriod period, CancellationToken cancellationToken)
        {
            var tree = Tree();
            lock (sync)
                return Task.FromResult(new WeeklyRollupSource(period,
                    [new WeeklyKnownGroup(new WeeklyGroup(Scope, GroupA, moved ? AreaB : AreaA), tree.FindPath(GroupA)!),
                     new WeeklyKnownGroup(new WeeklyGroup(Scope, GroupB, AreaB), tree.FindPath(GroupB)!)],
                    reports.Values.Where(report => report.Period == period).Select(report =>
                        new WeeklySubmittedGroup(report.Id, report.Period, report.GroupId, report.AreaId, report.Path,
                            report.Content.Present, report.Content.Newcomers)).ToArray()));
        }

        public async Task<IReadOnlyList<WeeklyAttendance>> ReadWeekAsync(WeeklyPeriod period, Guid? groupId, CancellationToken cancellationToken)
        {
            if (BeforeAttendance is not null) await BeforeAttendance();
            return groupId is null ? Attendance : Attendance.Where(row => row.GroupId == groupId).ToArray();
        }

        public Task<IReadOnlyList<WeeklyAreaLeader>> ReadLeadersAsync(WeeklyScope scope, CancellationToken cancellationToken) =>
            Task.FromResult(Recipients);

        public Task SendOnceAsync(WeeklyAreaNotice notice, CancellationToken cancellationToken)
        {
            Notices.Add(notice);
            return Task.CompletedTask;
        }
    }

    /// <summary>模擬完整組織、教會與週鍵下的快照原子替換，字典與錯誤注入只活到本次測試結束。</summary>
    private sealed class SnapshotStore : IWeeklySnapshotStore
    {
        private readonly object sync = new();
        private readonly Dictionary<WeeklyPeriod, WeeklySnapshot> snapshots = new();

        /// <summary>待並行工作完成後才由測試設定，模擬持久化來源錯投其他範圍的已發布快照。</summary>
        internal Func<WeeklyPeriod, WeeklyPeriod>? ReadKey { get; set; }
        /// <summary>只回指定分區的完整已發布版，特定故障案例可以模擬資料來源錯投。</summary>
        public Task<WeeklySnapshot?> ReadAsync(WeeklyPeriod period, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var key = ReadKey?.Invoke(period) ?? period;
            lock (sync) return Task.FromResult(snapshots.TryGetValue(key, out var prior) ? prior : null);
        }

        /// <summary>確認取消狀態與上一版後原子交換完整候選，競爭時維持原本的版本。</summary>
        public Task<bool> TryPublishAsync(WeeklySnapshot candidate, long expectedVersion, CancellationToken cancellationToken)
        {
            lock (sync)
            {
                cancellationToken.ThrowIfCancellationRequested();
                snapshots.TryGetValue(candidate.Period, out var prior);
                if ((prior?.Version ?? 0) != expectedVersion) return Task.FromResult(false);
                snapshots[candidate.Period] = candidate;
                return Task.FromResult(true);
            }
        }
    }
}
