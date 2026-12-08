/*
檔案整體說明
目的與定位：將 M3 彩排第 1、3 節的報到與週報編成一輪可重播的好牧人 2.0 離線測試。
主要功能與流程：以已驗事件形狀呼叫真實報到入口及出席服務；把原始小組出席列經歷史
List 對照交週報服務，截止後彙總，再執行區長通知與區長／牧師 HTTP 回應。兩筆不同事件
重送同週報到，第三組留下出席而不交週報，並以另一教會重送與越區查詢探測隔離。驗證原始
列主鍵、各角色的精確列與計數、另一教會的原快照，以及彙總範圍歸零。
使用邊界與維護：只使用合成受信身分和有限測試資料，依完整教會及週鍵分區。本例量測從
入口到本機 Reply 接點的延遲。每次測試各自持有清冊、快照及 DI，重送的等候以取消期限
限制，由 finally 釋放並等待完成；個別 HTTP 串流與 JSON 文件在讀取後即釋放，彙總釋放
作用中範圍後才清除測試收據。此境界無手機、LINE API、D365、SQL 或外部背景工作。
*/
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using LineMessagingProcessor.AspNetCore.Webhooks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd.Core.Pastoral;
using SpeechMessageProducts.GoodShepherd.Core.WeeklyRollup;
using SpeechMessageProducts.GoodShepherd2.Web.Daily;
using SpeechMessageProducts.GoodShepherd2.Web.Weekly;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Weekly;

/// <summary>保護同一次報到、歷史小組出席、週報發布及角色查詢的聯動契約。</summary>
public sealed class M3AttendanceWeeklyRehearsalTests
{
    /// <summary>
    /// 以不同事件重送兩名會友的主日報到，擋住 B 教會的重送直到 A 完成報到；隨後故意不回報第三組，
    /// 核對 A 的正式列、區長和牧師可見範圍以及 B 的既有出席和快照。所有作業於返回前排空。
    /// </summary>
    [Fact]
    public async Task Weekly_M3Replay_CheckInHistoricalRollupScopesAndDrain()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = deadline.Token;
        var fixture = new Fixture();
        var attendance = new InMemoryAttendanceStore(32);
        var handler = new CheckInHandler(fixture, new CheckInService(fixture.Clock, attendance), fixture);
        var adapter = new WeeklyAttendanceQueryAdapter(attendance, fixture);
        var reports = new WeeklyReportService(fixture, fixture, fixture.Clock, adapter);
        var gate = new WeeklyRollupGate();
        var rollup = new WeeklyRollupJob(fixture, adapter, fixture, gate, fixture.Clock);
        var query = new PastorDashboardQuery(fixture);

        await handler.HandleAsync(CheckIn(11, "b-first", "small-group"), ct);
        var initialB = Assert.Single(await attendance.ReadWeekAsync(fixture.ScopeB, fixture.PeriodB.LocalSunday, null, null, ct));
        Assert.Equal(fixture.MemberB.ContactId, initialB.ContactId);
        Assert.Equal(fixture.MemberB.GroupId, initialB.GroupId);

        var replayB = handler.HandleAsync(CheckIn(11, "b-repeat", "small-group"), ct).AsTask();
        try
        {
            Assert.False(replayB.IsCompleted);
            foreach (var number in Enumerable.Range(1, 10))
                await CallAAsync(number, $"a-first-{number}", "sunday", CheckInReply.Recorded);
            foreach (var number in new[] { 1, 7 })
                await CallAAsync(number, $"a-repeat-{number}", "sunday", CheckInReply.AlreadyRecorded);
            foreach (var number in new[] { 1, 2, 3, 5 })
                await CallAAsync(number, $"a-group-{number}", "small-group", CheckInReply.Recorded);
            Assert.False(replayB.IsCompleted);
        }
        finally
        {
            fixture.ReleaseChurchBReplay();
            await replayB;
        }

        Assert.Equal((fixture.MemberB, CheckInReply.AlreadyRecorded), fixture.Replies["b-repeat"]);
        Assert.Equal(18, fixture.Replies.Count);
        var rowsA = await attendance.ReadWeekAsync(fixture.ScopeA, fixture.PeriodA.LocalSunday, null, null, ct);
        Assert.Equal(14, rowsA.Count);
        var sundays = rowsA.Where(row => row.Meeting == AttendanceMeeting.Sunday).ToArray();
        Assert.Equal(10, sundays.Length);
        Assert.Equal(10, sundays.Select(row => row.Id).Distinct().Count());
        Assert.Equal(fixture.MembersA.Select(member => member.ContactId).Order(), sundays.Select(row => row.ContactId).Order());
        var original = rowsA.Where(row => row.Meeting == AttendanceMeeting.SmallGroup).ToLookup(row => row.GroupId!.Value);
        Assert.Equal(3, original.Count);
        Assert.Single(original[fixture.ListsA[2]]);

        // 變更今日歸屬，但不改當週 List 對照與已保存的原列。
        fixture.MembersA[0] = fixture.MembersA[0] with { GroupId = fixture.ListsA[1] };
        var first = await reports.SubmitAsync(fixture.GroupsA[0], new WeeklySubmission(8, 2, null, null), ct);
        var second = await reports.SubmitAsync(fixture.GroupsA[1], new WeeklySubmission(50, 3, null, null), ct);
        Assert.Equal(fixture.PeriodA, first.Period);
        Assert.Equal(fixture.PeriodA, second.Period);
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(Assert.Single(original[fixture.ListsA[0]]).Id, Assert.Single(first.AttendanceIds));
        Assert.Equal(original[fixture.ListsA[1]].Select(row => row.Id).Order(), second.AttendanceIds.Order());
        Assert.Equal(2, second.AttendanceIds.Count);
        Assert.Equal(2, fixture.Reports.Count);

        // 台北週六零時切換週鍵。截止前拒絕彙總，截止後只發布 A。
        var cutoffUtc = new DateTimeOffset(2026, 12, 11, 16, 0, 0, TimeSpan.Zero);
        fixture.UtcNow = cutoffUtc.AddTicks(-1);
        await Assert.ThrowsAsync<ArgumentException>(() => rollup.RunAsync(fixture.PeriodA, ct));
        Assert.Null(await query.ReadChurchAsync(fixture.PeriodA, ct));
        fixture.UtcNow = cutoffUtc;
        Assert.True(await rollup.RunAsync(fixture.PeriodA, ct));
        await new AreaLeaderReportJob(query, fixture, fixture).RunAsync(fixture.PeriodA, ct);
        var notice = Assert.Single(fixture.Notices);
        Assert.NotEqual(Guid.Empty, notice.EventId);
        Assert.Equal(fixture.PeriodA, notice.Period);
        Assert.Equal(fixture.Leader, notice.Recipient);
        var areaTotals = new WeeklyTotals(1, 0, 8, 2, 1);
        Assert.Equal(areaTotals, notice.Totals);

        await using var services = new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();
        var firstGroup = fixture.GroupsA[0];
        var secondGroup = fixture.GroupsA[1];
        var unknownGroup = fixture.GroupsA[2];
        var area = await ReadDashboardAsync(fixture, query, services, fixture.LeaderAccess, firstGroup.AreaId, ct);
        Assert.Equal(StatusCodes.Status200OK, area.Code);
        Assert.Equal(areaTotals, ReadTotals(area.Body));
        var ownRow = Assert.Single(area.Body.GetProperty("rows").EnumerateArray());
        Assert.Equal(firstGroup.GroupId, ownRow.GetProperty("groupId").GetGuid());
        var deniedA = await ReadDashboardAsync(fixture, query, services, fixture.LeaderAccess, secondGroup.AreaId, ct);
        Assert.Equal(StatusCodes.Status403Forbidden, deniedA.Code);
        Assert.Equal(JsonValueKind.Undefined, deniedA.Body.ValueKind);
        var deniedB = await ReadDashboardAsync(fixture, query, services, fixture.OtherAccess, firstGroup.AreaId, ct);
        Assert.Equal(StatusCodes.Status403Forbidden, deniedB.Code);
        Assert.Equal(JsonValueKind.Undefined, deniedB.Body.ValueKind);

        var pastor = await ReadDashboardAsync(fixture, query, services, fixture.PastorAccess, null, ct);
        Assert.Equal(StatusCodes.Status200OK, pastor.Code);
        Assert.Equal(fixture.PeriodA.WeekKey, pastor.Body.GetProperty("weekKey").GetString());
        Assert.Equal(new WeeklyTotals(2, 1, 58, 5, 3), ReadTotals(pastor.Body));
        var churchRows = pastor.Body.GetProperty("rows").EnumerateArray().ToDictionary(row => row.GetProperty("groupId").GetGuid());
        Assert.Equal(fixture.GroupsA.Select(group => group.GroupId).Order(), churchRows.Keys.Order());
        Assert.Equal(8, churchRows[firstGroup.GroupId].GetProperty("present").GetInt32());
        Assert.Equal(50, churchRows[secondGroup.GroupId].GetProperty("present").GetInt32());
        Assert.Equal(1, churchRows[firstGroup.GroupId].GetProperty("linkedAttendance").GetInt32());
        Assert.Equal(2, churchRows[secondGroup.GroupId].GetProperty("linkedAttendance").GetInt32());
        Assert.Equal("乙區", churchRows[unknownGroup.GroupId].GetProperty("path")[0].GetString());
        foreach (var field in new[] { "present", "newcomers", "linkedAttendance" })
            Assert.Equal(JsonValueKind.Null, churchRows[unknownGroup.GroupId].GetProperty(field).ValueKind);

        Assert.Equal(initialB, Assert.Single(await attendance.ReadWeekAsync(fixture.ScopeB, fixture.PeriodB.LocalSunday, null, null, ct)));
        Assert.Same(fixture.InitialB, await query.ReadChurchAsync(fixture.PeriodB, ct));
        Assert.Equal(0, gate.ActiveCount);
        fixture.Clear();

        // 量測每筆已驗 A 事件到本機 Reply 接點；B 注入故意等候以證明兩教會作業重疊。
        async Task CallAAsync(int number, string eventId, string meeting, CheckInReply expected)
        {
            var envelope = CheckIn(number, eventId, meeting);
            var started = Stopwatch.GetTimestamp();
            await handler.HandleAsync(envelope, ct);
            var elapsed = Stopwatch.GetElapsedTime(started);
            Assert.True(elapsed < TimeSpan.FromSeconds(2), $"合成事件 {eventId} 的本機 Reply 耗時 {elapsed.TotalMilliseconds:F1} ms。");
            Assert.Equal((fixture.MembersA[number - 1], expected), fixture.Replies[eventId]);
        }
    }

    /// <summary>建構固定格式的合成事件，解析文件在 envelope 取得獨立快照後即釋放。</summary>
    private static WebhookEnvelope CheckIn(int number, string eventId, string meeting)
    {
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            type = "postback",
            webhookEventId = eventId,
            replyToken = "synthetic",
            source = new { type = "user", userId = $"U{number:x32}" },
            postback = new { data = $"action=attend-{meeting}" }
        }));
        return new WebhookEnvelope(Fixture.Channel, document.RootElement);
    }

    /// <summary>以每次請求獨立的已驗 actor 執行真實 HTTP 結果，只傳回脫離串流的 JSON。</summary>
    private static async Task<(int Code, JsonElement Body)> ReadDashboardAsync(Fixture fixture,
        PastorDashboardQuery query, IServiceProvider services, WeeklyAccess access, Guid? area, CancellationToken ct)
    {
        using var stream = new MemoryStream();
        var context = new DefaultHttpContext { RequestServices = services, RequestAborted = ct };
        context.Items[LiffAuthenticationFilter.ActorItemKey] = new LiffActor(access.ContactId, access.Scope.ChurchId, []);
        var queryString = $"?week={fixture.PeriodA.WeekKey}";
        if (area is Guid areaId) queryString += $"&areaId={areaId:D}";
        context.Request.QueryString = new QueryString(queryString);
        context.Response.Body = stream;
        var result = await PastorDashboardEndpoints.ReadAsync(context, new WeeklyDeployment(access.Scope.OrganizationId),
            fixture, fixture.Clock, query, area.HasValue);
        await result.ExecuteAsync(context);
        Assert.Equal("no-store", context.Response.Headers.CacheControl);
        if (stream.Length == 0) return (context.Response.StatusCode, default);
        stream.Position = 0;
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        return (context.Response.StatusCode, json.RootElement.Clone());
    }

    /// <summary>依實際 HTTP 欄位組合五個決定性計數，不從 Core 快照代讀。</summary>
    private static WeeklyTotals ReadTotals(JsonElement payload)
    {
        var totals = payload.GetProperty("totals");
        return new WeeklyTotals(totals.GetProperty("uploaded").GetInt32(), totals.GetProperty("unknown").GetInt32(),
            totals.GetProperty("present").GetInt32(), totals.GetProperty("newcomers").GetInt32(),
            totals.GetProperty("linkedAttendance").GetInt32());
    }

    /// <summary>
    /// 單輪測試擁有的權威純值與有限資料端。只有 B 的重送等待，不在等待期間保留任何交易或連線。
    /// 其餘資料端同步完成且由測試依序驅動，故意讓兩教會共用組織、Channel 和記憶體清冊。
    /// </summary>
    private sealed class Fixture : IClock, ICheckInEventAuthority, ICheckInReplySender, IPastoralTreeReader,
        IWeeklyAttendanceListMappingSource, IWeeklyReportStore, IWeeklySnapshotStore,
        IWeeklyAreaDirectory, IWeeklyAreaReportSender, IWeeklyAccessAuthority
    {
        private readonly TaskCompletionSource bReplay = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly PastoralTreeSnapshot treeA;
        private readonly Dictionary<WeeklyPeriod, WeeklySnapshot> snapshots = new();
        private readonly WeeklyAccess[] access;

        /// <summary>建立同組織內互斥的教會、List、牧養節點、角色及 B 教會既有版本。</summary>
        internal Fixture()
        {
            var org = Guid.NewGuid();
            var scopeA = new WeeklyScope(org, Guid.NewGuid());
            var scopeB = new WeeklyScope(org, Guid.NewGuid());
            PeriodA = WeeklyPeriod.At(scopeA, Clock, UtcNow);
            PeriodB = WeeklyPeriod.At(scopeB, Clock, UtcNow);
            ScopeA = new AttendanceScope(org, scopeA.ChurchId);
            ScopeB = new AttendanceScope(org, scopeB.ChurchId);
            var areaA = Guid.NewGuid();
            var areaA2 = Guid.NewGuid();
            var areaB = Guid.NewGuid();
            var nodeB = Guid.NewGuid();
            GroupsA = [new(scopeA, Guid.NewGuid(), areaA), new(scopeA, Guid.NewGuid(), areaA2), new(scopeA, Guid.NewGuid(), areaA2)];
            ListsA = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];
            MembersA = Enumerable.Range(0, 10).Select(index => new CheckInMember(ScopeA, Guid.NewGuid(), ListsA[index % 3])).ToArray();
            MemberB = new CheckInMember(ScopeB, Guid.NewGuid(), Guid.NewGuid());
            treeA = new PastoralTreeSnapshot(org, scopeA.ChurchId,
                [new(areaA, null, "甲區"), new(areaA2, null, "乙區"),
                 new(GroupsA[0].GroupId, areaA, "同名小組"), new(GroupsA[1].GroupId, areaA2, "同名小組"),
                 new(GroupsA[2].GroupId, areaA2, "未回報小組")]);
            var treeB = new PastoralTreeSnapshot(org, scopeB.ChurchId, [new(areaB, null, "丙區"), new(nodeB, areaB, "乙教會小組")]);
            InitialB = new WeeklySnapshot(PeriodB, 7, [new(nodeB, areaB, treeB.FindPath(nodeB)!, 99, 9, 1)]);
            snapshots.Add(PeriodB, InitialB);
            Leader = new WeeklyAreaLeader(scopeA, areaA, Guid.NewGuid());
            LeaderAccess = new WeeklyAccess(scopeA, Leader.ContactId, false, [], [new(areaA, "甲區")]);
            PastorAccess = new WeeklyAccess(scopeA, Guid.NewGuid(), true, [], []);
            OtherAccess = new WeeklyAccess(scopeB, Guid.NewGuid(), false, [], [new(areaB, "丙區")]);
            access = [LeaderAccess, PastorAccess, OtherAccess];
        }

        internal const string Channel = "1234";
        public DateTimeOffset UtcNow { get; set; } = new(2026, 12, 6, 3, 0, 0, TimeSpan.Zero);
        internal IChurchClock Clock => new ChurchClock(this);
        internal WeeklyPeriod PeriodA { get; }
        internal WeeklyPeriod PeriodB { get; }
        internal AttendanceScope ScopeA { get; }
        internal AttendanceScope ScopeB { get; }
        internal WeeklyGroup[] GroupsA { get; }
        internal Guid[] ListsA { get; }
        internal CheckInMember[] MembersA { get; }
        internal CheckInMember MemberB { get; }
        internal WeeklySnapshot InitialB { get; }
        internal WeeklyAreaLeader Leader { get; }
        internal WeeklyAccess LeaderAccess { get; }
        internal WeeklyAccess PastorAccess { get; }
        internal WeeklyAccess OtherAccess { get; }
        internal Dictionary<string, (CheckInMember Member, CheckInReply Reply)> Replies { get; } = new();
        internal Dictionary<(WeeklyPeriod Period, Guid GroupId), WeeklyReport> Reports { get; } = new();
        internal List<WeeklyAreaNotice> Notices { get; } = [];

        /// <summary>由測試在 finally 發出解除訊號，即使斷言先失敗也放行 B 教會重送。</summary>
        internal void ReleaseChurchBReplay() => bReplay.TrySetResult();

        /// <summary>確認所有呼叫已返回後清除有限收據，出席清冊則僅由外層測試方法持有。</summary>
        internal void Clear()
        {
            Replies.Clear();
            Reports.Clear();
            snapshots.Clear();
            Notices.Clear();
        }

        /// <summary>同一測試 Channel 依受信 LINE 主體回應原教會，B 重送等候有界且不改變身分。</summary>
        public async ValueTask<CheckInMember?> ResolveAsync(WebhookEnvelope envelope, string subject, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal(Channel, envelope.ChannelId);
            var number = int.Parse(subject.AsSpan(1).TrimStart('0'), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            Assert.InRange(number, 1, 11);
            if (envelope.WebhookEventId == "b-repeat") await bReplay.Task.WaitAsync(ct);
            return number == 11 ? MemberB : MembersA[number - 1];
        }

        /// <summary>僅保存回覆類型及合成正式範圍，避免把原事件或 Reply token 留在測試收據。</summary>
        public ValueTask SendAsync(WebhookEnvelope envelope, CheckInMember member, CheckInReply reply,
            CheckInVerseReply? verse, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Null(verse);
            Replies.Add(envelope.WebhookEventId, (member, reply));
            return ValueTask.CompletedTask;
        }

        /// <summary>只給 A 當次已驗牧養樹，B 的舊快照透過獨立週鍵讀取。</summary>
        public Task<PastoralTreeSnapshot?> ReadAsync(Guid organizationId, Guid churchId, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<PastoralTreeSnapshot?>(ScopeA == new AttendanceScope(organizationId, churchId) ? treeA : null);
        }

        /// <summary>舊週 List 與節點逐一對應，來源查詢從不使用目前會友小組指派。</summary>
        public Task<WeeklyAttendanceListMappingSnapshot> ReadAsync(WeeklyPeriod period, Guid? node, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal(PeriodA, period);
            var rows = GroupsA.Select((group, i) => new WeeklyAttendanceListMapping(PeriodA, ListsA[i], group.GroupId))
                .Where(mapping => node is null || mapping.NodeId == node).ToArray();
            return Task.FromResult(new WeeklyAttendanceListMappingSnapshot(PeriodA, node, rows));
        }

        /// <summary>按完整週及小組鍵只回原報表；這份合成儲存不代表跨程序的資料庫保證。</summary>
        public Task<WeeklyReport?> FindAsync(WeeklyPeriod period, Guid groupId, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(Reports.GetValueOrDefault((period, groupId)));
        }

        /// <summary>模擬已保存週報的單次建立與同鍵回讀，重送不得蓋寫原純值。</summary>
        public Task<WeeklyReport> CreateOnceAsync(WeeklyReport candidate, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var key = (candidate.Period, candidate.GroupId);
            Reports.TryAdd(key, candidate);
            return Task.FromResult(Reports[key]);
        }

        /// <summary>從 A 已提交報表與三個歷史牧養節點建立分離讀取值，未提交小組仍在名冊內。</summary>
        public Task<WeeklyRollupSource> ReadSourceAsync(WeeklyPeriod period, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal(PeriodA, period);
            var groups = GroupsA.Select(group => new WeeklyKnownGroup(group, treeA.FindPath(group.GroupId)!)).ToArray();
            var submitted = Reports.Values.Where(report => report.Period == period).Select(report => new WeeklySubmittedGroup(
                report.Id, report.Period, report.GroupId, report.AreaId, report.Path, report.Content.Present, report.Content.Newcomers)).ToArray();
            return Task.FromResult(new WeeklyRollupSource(period, groups, submitted));
        }

        /// <summary>按組織、教會及週鍵讀取完整版本，空值只能代表該分區未發布。</summary>
        public Task<WeeklySnapshot?> ReadAsync(WeeklyPeriod period, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(snapshots.GetValueOrDefault(period));
        }

        /// <summary>只核對候選自己的上一版，在同步測試資料端整份替換，保留 B 原本版本。</summary>
        public Task<bool> TryPublishAsync(WeeklySnapshot candidate, long expectedVersion, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var version = snapshots.GetValueOrDefault(candidate.Period)?.Version ?? 0;
            if (version != expectedVersion) return Task.FromResult(false);
            snapshots[candidate.Period] = candidate;
            return Task.FromResult(true);
        }

        /// <summary>返回同一教會明確授權的收件人，不給跨教會預設值。</summary>
        public Task<IReadOnlyList<WeeklyAreaLeader>> ReadLeadersAsync(WeeklyScope scope, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<WeeklyAreaLeader>>(scope == Leader.Scope ? [Leader] : []);
        }

        /// <summary>將通知留在本輪的收據，工作返回前完成，沒有背景傳送。</summary>
        public Task SendOnceAsync(WeeklyAreaNotice notice, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Notices.Add(notice);
            return Task.CompletedTask;
        }

        /// <summary>依已驗 actor 的聯絡人與核定範圍逐次授權，禁止 B 採用 A 的權限。</summary>
        public Task<WeeklyAccess?> ResolveAsync(WeeklyScope scope, LiffActor actor, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(access.SingleOrDefault(candidate => candidate.Scope == scope && candidate.ContactId == actor.ContactId));
        }
    }
}
