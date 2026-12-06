/*
檔案整體說明
目的與定位：驗證週報只讀 G2-1 同期小組出席，使用歷史 List 對照換成正式牧養節點。
主要功能與流程：注入混合聚會、共用原週列、跨組織／教會／週錯投、重複身分及來源逾時。
測試查詢是否下推正式 List，並比對返回的原列、Contact 與歷史牧養節點。
使用邊界與維護：全部資料及非同步控制由各案例擁有，同時讀者共享的只有受測轉接器。
等候全部作業與取消後才釋放備料，不建立 SDK、資料庫、LINE、快取或實機身分。
*/
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd.Core.WeeklyRollup;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.WeeklyRollup;

/// <summary>保障 G2-1 出席和 G2-2 小組在同組織、教會與週次下各用自己的正式識別。</summary>
public sealed class WeeklyAttendanceAdapterTests
{
    /// <summary>主日、小組與禱告會可共用一份權威週列，投影只保留小組和歷史節點。</summary>
    [Fact]
    public async Task Weekly_AttendanceAdapter_ProjectsOnlyHistoricalSmallGroups()
    {
        var fixture = new Fixture();
        var group = fixture.Row();
        var other = fixture.Row();
        var rows = new[]
        {
            group with { Meeting = AttendanceMeeting.Sunday, GroupId = null },
            group,
            group with { Meeting = AttendanceMeeting.PrayerMeeting, GroupId = null },
            other
        };
        fixture.Rows = rows;

        var result = await fixture.Adapter.ReadWeekAsync(fixture.Period, null, CancellationToken.None);
        rows[1] = fixture.Row();

        Assert.Collection(result,
            row => Assert.Equal(new WeeklyAttendance(group.Id, fixture.Period, fixture.Node, group.ContactId), row),
            row => Assert.Equal(new WeeklyAttendance(other.Id, fixture.Period, fixture.Node, other.ContactId), row));
        Assert.Equal((fixture.Period, (Guid?)null), Assert.Single(fixture.MapCalls));
        Assert.Equal((fixture.Scope, fixture.Period.LocalSunday, (Guid?)null, (Guid?)null), Assert.Single(fixture.AttendanceCalls));
    }

    /// <summary>指定小組時，讀端用歷史 List GUID 下推查詢，不以牧養節點或會友現在的歸屬替代。</summary>
    [Fact]
    public async Task Weekly_AttendanceAdapter_SelectedNodeUsesOnlyItsList()
    {
        var fixture = new Fixture();
        var row = fixture.Row();
        fixture.Rows = [row];

        var result = await fixture.Adapter.ReadWeekAsync(fixture.Period, fixture.Node, CancellationToken.None);

        Assert.Equal(new WeeklyAttendance(row.Id, fixture.Period, fixture.Node, row.ContactId), Assert.Single(result));
        Assert.Equal((fixture.Period, (Guid?)fixture.Node), Assert.Single(fixture.MapCalls));
        Assert.Equal((fixture.Scope, fixture.Period.LocalSunday, (Guid?)null, (Guid?)fixture.List), Assert.Single(fixture.AttendanceCalls));
        fixture.Rows = [];
        Assert.Empty(await fixture.Adapter.ReadWeekAsync(fixture.Period, fixture.Node, CancellationToken.None));
    }

    /// <summary>對照快照或逐列歸屬出錯時，整批停止，甚至不讀取出席。</summary>
    [Theory]
    [InlineData("empty")]
    [InlineData("empty-list")]
    [InlineData("empty-node")]
    [InlineData("duplicate-list")]
    [InlineData("duplicate-node")]
    [InlineData("duplicate-row")]
    [InlineData("cross-organization")]
    [InlineData("cross-church")]
    [InlineData("wrong-week")]
    [InlineData("utc-week")]
    [InlineData("wrong-envelope")]
    [InlineData("wrong-selection")]
    [InlineData("missing-selection")]
    [InlineData("multiple-selection")]
    public async Task Weekly_AttendanceAdapter_RejectsInvalidMappingBeforeQuery(string condition)
    {
        var fixture = new Fixture();
        var period = fixture.Period;
        var mapping = fixture.Mapping;
        Guid? selected = condition is "wrong-selection" or "missing-selection" or "multiple-selection" ? fixture.Node : null;
        var snapshot = new WeeklyAttendanceListMappingSnapshot(period, selected, [mapping]);
        fixture.GetMapping = (_, _, _) => Task.FromResult(condition switch
        {
            "empty" or "missing-selection" => snapshot with { Rows = [] },
            "empty-list" => snapshot with { Rows = [mapping with { ListId = Guid.Empty }] },
            "empty-node" => snapshot with { Rows = [mapping with { NodeId = Guid.Empty }] },
            "duplicate-list" => snapshot with { Rows = [mapping, mapping with { NodeId = Guid.NewGuid() }] },
            "duplicate-node" => snapshot with { Rows = [mapping, mapping with { ListId = Guid.NewGuid() }] },
            "duplicate-row" => snapshot with { Rows = [mapping, mapping] },
            "cross-organization" => snapshot with { Rows = [mapping with { Period = period with
                { Scope = period.Scope with { OrganizationId = Guid.NewGuid() } } }] },
            "cross-church" => snapshot with { Rows = [mapping with { Period = period with
                { Scope = period.Scope with { ChurchId = Guid.NewGuid() } } }] },
            "wrong-week" => snapshot with { Rows = [mapping with { Period = period with
                { LocalSunday = period.LocalSunday.AddDays(-7) } }] },
            "utc-week" => snapshot with { Period = period with
                { LocalSunday = DateTime.SpecifyKind(period.LocalSunday, DateTimeKind.Utc) } },
            "wrong-envelope" => snapshot with { Period = period with { LocalSunday = period.LocalSunday.AddDays(-7) } },
            "wrong-selection" => snapshot with { Rows = [mapping with { NodeId = Guid.NewGuid() }] },
            "multiple-selection" => snapshot with { Rows = [mapping, mapping with { ListId = Guid.NewGuid(), NodeId = Guid.NewGuid() }] },
            _ => throw new ArgumentOutOfRangeException(nameof(condition))
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Adapter.ReadWeekAsync(period, selected, CancellationToken.None));
        Assert.Empty(fixture.AttendanceCalls);
    }

    /// <summary>資料超範圍或正式身分衝突時，不能先過濾異質聚會再回傳剩餘部分。</summary>
    [Theory]
    [InlineData("orphan")]
    [InlineData("duplicate-contact")]
    [InlineData("duplicate-id")]
    [InlineData("shared-id-foreign-contact")]
    [InlineData("empty-id")]
    [InlineData("empty-contact")]
    [InlineData("wrong-meeting")]
    [InlineData("missing-list")]
    [InlineData("unexpected-list")]
    [InlineData("foreign-meeting-scope")]
    [InlineData("utc-week")]
    [InlineData("wrong-week")]
    [InlineData("wrong-selected-list")]
    public async Task Weekly_AttendanceAdapter_RejectsInvalidSourceAsAWhole(string condition)
    {
        var fixture = new Fixture();
        var row = fixture.Row();
        fixture.Rows = condition switch
        {
            "orphan" or "wrong-selected-list" => [row with { GroupId = Guid.NewGuid() }],
            "duplicate-contact" => [row, row with { Id = Guid.NewGuid() }],
            "duplicate-id" => [row, row],
            "shared-id-foreign-contact" => [row, row with
                { ContactId = Guid.NewGuid(), Meeting = AttendanceMeeting.Sunday, GroupId = null }],
            "empty-id" => [row with { Id = Guid.Empty }],
            "empty-contact" => [row with { ContactId = Guid.Empty }],
            "wrong-meeting" => [row with { Meeting = (AttendanceMeeting)99 }],
            "missing-list" => [row with { GroupId = null }],
            "unexpected-list" => [row with { Meeting = AttendanceMeeting.PrayerMeeting }],
            "foreign-meeting-scope" => [row, row with
                { Scope = row.Scope with { ChurchId = Guid.NewGuid() }, Meeting = AttendanceMeeting.Sunday, GroupId = null }],
            "utc-week" => [row with { LocalSunday = DateTime.SpecifyKind(row.LocalSunday, DateTimeKind.Utc) }],
            "wrong-week" => [row with { LocalSunday = row.LocalSunday.AddDays(-7) }],
            _ => throw new ArgumentOutOfRangeException(nameof(condition))
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Adapter.ReadWeekAsync(
            fixture.Period, condition == "wrong-selected-list" ? fixture.Node : null, CancellationToken.None));
    }

    /// <summary>超過完整映射或出席上限時，拒絕整批而不截斷候選。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Weekly_AttendanceAdapter_RejectsOversizeSnapshots(bool mappings)
    {
        var fixture = new Fixture();
        if (mappings)
            fixture.GetMapping = (period, selected, _) => Task.FromResult(new WeeklyAttendanceListMappingSnapshot(
                period, selected, Enumerable.Range(0, WeeklySnapshot.MaximumGroups + 1)
                    .Select(_ => new WeeklyAttendanceListMapping(period, Guid.NewGuid(), Guid.NewGuid())).ToArray()));
        else
            fixture.Rows = Enumerable.Range(0, 10001).Select(_ => fixture.Row()).ToArray();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Adapter.ReadWeekAsync(fixture.Period, null, CancellationToken.None));
        Assert.Equal(mappings ? 0 : 1, fixture.AttendanceCalls.Count);
    }

    /// <summary>空節點或無效週鍵在讀取兩個權威來源之前就被拒絕。</summary>
    [Fact]
    public async Task Weekly_AttendanceAdapter_InvalidRequestDoesNotReadSources()
    {
        var fixture = new Fixture();
        var invalidPeriod = fixture.Period with { LocalSunday = fixture.Period.LocalSunday.AddDays(1) };
        await Assert.ThrowsAsync<ArgumentException>(() =>
            fixture.Adapter.ReadWeekAsync(fixture.Period, Guid.Empty, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            fixture.Adapter.ReadWeekAsync(invalidPeriod, fixture.Node, CancellationToken.None));
        Assert.Empty(fixture.MapCalls);
        Assert.Empty(fixture.AttendanceCalls);
    }

    /// <summary>兩個資料來源任一逾時保留原例外，取消後不得以資料、空結果或重試取代。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Weekly_AttendanceAdapter_PropagatesFailureAndCancellation(bool duringMapping)
    {
        var fixture = new Fixture();
        using var cancellation = new CancellationTokenSource();
        var failure = new TimeoutException("合成來源逾時");
        if (duringMapping)
            fixture.GetMapping = (_, _, _) => Task.FromException<WeeklyAttendanceListMappingSnapshot>(failure);
        else
            fixture.GetAttendance = (_, _, _, _, _) => Task.FromException<IReadOnlyList<AttendanceRecord>>(failure);

        Assert.Same(failure, await Assert.ThrowsAsync<TimeoutException>(() =>
            fixture.Adapter.ReadWeekAsync(fixture.Period, null, cancellation.Token)));
        Assert.Equal(duringMapping ? 0 : 1, fixture.AttendanceCalls.Count);
        fixture.GetMapping = null;
        fixture.GetAttendance = null;

        if (duringMapping)
            fixture.GetMapping = (_, selected, token) =>
            {
                Assert.Equal(cancellation.Token, token);
                cancellation.Cancel();
                return Task.FromResult(new WeeklyAttendanceListMappingSnapshot(fixture.Period, selected, [fixture.Mapping]));
            };
        else
            fixture.GetAttendance = (_, _, _, _, token) =>
            {
                Assert.Equal(cancellation.Token, token);
                cancellation.Cancel();
                return Task.FromResult(fixture.Rows);
            };

        var canceled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            fixture.Adapter.ReadWeekAsync(fixture.Period, null, cancellation.Token));
        Assert.Equal(cancellation.Token, canceled.CancellationToken);
        Assert.Equal(duringMapping ? 0 : 2, fixture.AttendanceCalls.Count);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            fixture.Adapter.ReadWeekAsync(fixture.Period, null, cancellation.Token));
        Assert.Equal(2, fixture.MapCalls.Count);
    }

    /// <summary>共用轉接器同時處理相同 Contact、List 及週列識別，各教會只取得自己當週節點。</summary>
    [Fact]
    public async Task Weekly_AttendanceAdapter_ConcurrentReadersKeepMemberRowsInScope()
    {
        var fixture = new Fixture();
        var row = fixture.Row();
        var otherChurch = fixture.Period with { Scope = fixture.Period.Scope with { ChurchId = Guid.NewGuid() } };
        var otherOrganization = fixture.Period with { Scope = fixture.Period.Scope with { OrganizationId = Guid.NewGuid() } };
        var periods = new[] { fixture.Period, otherChurch, otherOrganization };
        var nodes = periods.ToDictionary(period => period.Scope, _ => Guid.NewGuid());
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = 0;
        fixture.GetMapping = async (period, _, token) =>
        {
            if (Interlocked.Increment(ref entered) == periods.Length)
                release.TrySetResult(true);
            using (token.Register(() => release.TrySetCanceled()))
                await release.Task;
            return new WeeklyAttendanceListMappingSnapshot(period, null, [new(period, fixture.List, nodes[period.Scope])]);
        };
        fixture.GetAttendance = (scope, _, _, _, _) => Task.FromResult<IReadOnlyList<AttendanceRecord>>([row with { Scope = scope }]);

        var results = await Task.WhenAll(periods.Select(p => fixture.Adapter.ReadWeekAsync(p, null, deadline.Token)));

        for (var index = 0; index < periods.Length; index++)
            Assert.Equal(new WeeklyAttendance(row.Id, periods[index], nodes[periods[index].Scope], row.ContactId),
                Assert.Single(results[index]));
    }

    /// <summary>各測試擁有的兩端純值替身，受測元件沿同一邊界查詢，並行呼叫只保存有界收據。</summary>
    private sealed class Fixture : IAttendanceQuery, IWeeklyAttendanceListMappingSource
    {
        /// <summary>以不同種類的 GUID 建立同一歷史週的虛擬 List 與牧養節點。</summary>
        internal Fixture() => Adapter = new WeeklyAttendanceQueryAdapter(this, this);

        internal WeeklyAttendanceQueryAdapter Adapter { get; }
        internal WeeklyPeriod Period { get; } = new(new WeeklyScope(Guid.NewGuid(), Guid.NewGuid()), new DateTime(2026, 12, 6));
        internal Guid List { get; } = Guid.NewGuid();
        internal Guid Node { get; } = Guid.NewGuid();
        internal AttendanceScope Scope => new(Period.Scope.OrganizationId, Period.Scope.ChurchId);
        internal WeeklyAttendanceListMapping Mapping => new(Period, List, Node);
        internal IReadOnlyList<AttendanceRecord> Rows { get; set; } = [];
        internal Func<WeeklyPeriod, Guid?, CancellationToken, Task<WeeklyAttendanceListMappingSnapshot>>? GetMapping { get; set; }
        internal Func<AttendanceScope, DateTime, Guid?, Guid?, CancellationToken, Task<IReadOnlyList<AttendanceRecord>>>? GetAttendance { get; set; }
        internal System.Collections.Concurrent.ConcurrentQueue<(WeeklyPeriod Period, Guid? Node)> MapCalls { get; } = new();
        internal System.Collections.Concurrent.ConcurrentQueue<(AttendanceScope Scope, DateTime Week, Guid? Contact, Guid? List)> AttendanceCalls { get; } = new();

        /// <summary>每筆測試小組出席均有自己的正式週列和 Contact，歸屬使用歷史 List。</summary>
        internal AttendanceRecord Row() => new(Guid.NewGuid(), Scope, Guid.NewGuid(), List,
            AttendanceMeeting.SmallGroup, Period.LocalSunday, new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));

        /// <summary>記錄轉接器要求的週與節點，按案例回傳權威或故障輸入，不持有連線。</summary>
        public Task<WeeklyAttendanceListMappingSnapshot> ReadAsync(WeeklyPeriod period, Guid? nodeId, CancellationToken ct)
        {
            MapCalls.Enqueue((period, nodeId));
            return GetMapping?.Invoke(period, nodeId, ct) ??
                Task.FromResult(new WeeklyAttendanceListMappingSnapshot(period, nodeId, [Mapping]));
        }

        /// <summary>保存原出席查詢收到的 List 範圍，再傳回個別案例指定的完整合成列。</summary>
        public Task<IReadOnlyList<AttendanceRecord>> ReadWeekAsync(AttendanceScope scope, DateTime week, Guid? contactId,
            Guid? listId, CancellationToken ct)
        {
            AttendanceCalls.Enqueue((scope, week, contactId, listId));
            return GetAttendance?.Invoke(scope, week, contactId, listId, ct) ?? Task.FromResult(Rows);
        }
    }
}
