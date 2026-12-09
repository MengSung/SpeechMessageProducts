/*
檔案整體說明
目的與定位：驗證好牧人 G3-3 管理發布與儀表板沿 F6、F8 權威處理原班表，並在首次看板讀取時執行同教會公版職分初始化。
主要功能與流程：合成發布前後版本、婉拒／接受狀態及暨同名異 ID，並注入未知提交、跨教會、
撤權、過大／重複 JSON、重複名額與來源故障，確認整批拒絕，沒有替換原作業及部分輸出。
使用邊界與維護：每案獨立持有 HTTP Context、body stream、權威快照與一次性種子 store，取消／測試結束清理。
本機於發布後五秒內同步重讀，不開 D365、LINE 或網路，不代表正式環境五秒驗收。
*/
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd.Core.Service;
using SpeechMessageProducts.GoodShepherd2.Web.Service;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Service;

/// <summary>驗證 F6 管理員的完整發布決定與正式班表的逐次隔離讀取。</summary>
public sealed class ServiceAdminTests
{
    /// <summary>原班表與原版本發布後五秒內讀到新值，合法同名正式名額完整保留。</summary>
    [Fact]
    public async Task Service_DashboardReadsPublishedStateWithinFiveSeconds()
    {
        var rig = new Rig();
        var prior = View(await rig.ReadAsync(rig.Context()));
        Assert.False(prior.Published);
        Assert.Equal("10", prior.RowVersion);
        using var input = rig.OpenRequest(rig.WireVersion(10));
        var start = Stopwatch.GetTimestamp();
        Assert.Equal(204, Status(await rig.PublishAsync(input.Context)));
        var readContext = rig.Context();
        var after = View(await rig.ReadAsync(readContext));

        Assert.True(Stopwatch.GetElapsedTime(start) <= TimeSpan.FromSeconds(5));
        Assert.Equal("no-store", readContext.Response.Headers.CacheControl.ToString());
        Assert.True(after.Published);
        Assert.Equal("11", after.RowVersion);
        Assert.Equal(ServiceRosterState.Pending, after.Slots[0].State);
        Assert.Equal("26", after.Slots[0].RowVersion);
        Assert.Collection(after.Slots,
            one => Assert.Equal(rig.Rows[0].SlotId, one.Id),
            two => Assert.Equal(rig.Rows[1].SlotId, two.Id));
        Assert.All(after.Slots, row => Assert.Equal("同名服事", row.RoleName));
        var sourceId = after.Slots[0].Id;
        rig.Rows[0] = rig.Rows[0] with { SlotId = Guid.NewGuid() };
        Assert.Equal(sourceId, after.Slots[0].Id);
        Assert.True(rig.Reads >= 2);
    }

    /// <summary>首次經授權讀看板時，以已驗組織及教會先提交固定公版種子，再查班表快照。</summary>
    [Fact]
    public async Task Service_FirstDashboardReadEnsuresDefaultsAfterAuthorizationBeforeScheduleRead()
    {
        var rig = new Rig();
        var store = new DefaultsStore(() => Assert.Equal(0, rig.Reads));

        var result = await rig.ReadAsync(rig.Context(), defaults: store);

        Assert.IsType<ServiceDashboardView>(Assert.IsAssignableFrom<IValueHttpResult>(result).Value);
        Assert.Equal(1, store.Calls);
        Assert.Equal(rig.OrganizationId, store.OrganizationId);
        Assert.Equal(rig.ChurchId, store.ChurchId);
        Assert.Equal(61, Assert.IsType<ServiceDefaultsSnapshot>(store.Seeds).Roles.Count);
        Assert.Equal(5, store.Seeds!.Groups.Count);
        Assert.Equal(1, rig.Reads);
    }

    /// <summary>Host 缺少職分初始化 owner 時看板不可讀取，避免空白公版被誤認為完整設定。</summary>
    [Fact]
    public async Task Service_DashboardRequiresDefaultsStore()
    {
        var rig = new Rig();

        Assert.Equal(503, Status(await rig.ReadWithoutDefaultsAsync(rig.Context())));
        Assert.Equal(0, rig.Reads);
    }

    /// <summary>未知與重送沿同一權威教會及資料版次，已確認的成功只提交一次。</summary>
    [Fact]
    public async Task Service_UnknownAndReplayUseTheOriginalVersionAndOperation()
    {
        var rig = new Rig { Unknown = true };
        using var first = rig.OpenRequest(rig.WireVersion(10));
        using var replay = rig.OpenRequest(rig.WireVersion(10));

        Assert.Equal(202, Status(await rig.PublishAsync(first.Context)));
        rig.Unknown = false;
        Assert.Equal(204, Status(await rig.PublishAsync(replay.Context)));
        Assert.Equal(2, rig.Commands.Count);
        Assert.Equal(rig.Commands[0], rig.Commands[1]);
        Assert.Equal(1, rig.Mutations);
        using var stale = rig.OpenRequest(rig.WireVersion(9));
        Assert.Equal(409, Status(await rig.PublishAsync(stale.Context)));
        Assert.Equal(1, rig.Mutations);
    }

    /// <summary>真實 owner 缺用、F6 未核身、F8 撤權、異組織／教會／Channel 時無業務讀寫。</summary>
    [Theory]
    [InlineData("owner", 503)]
    [InlineData("actor", 403)]
    [InlineData("revoked", 403)]
    [InlineData("organization", 403)]
    [InlineData("church", 403)]
    [InlineData("contact", 403)]
    [InlineData("channel", 403)]
    public async Task Service_AuthorityFailureNeverReadsOrPublishes(string fault, int status)
    {
        var rig = new Rig { AuthorityFault = fault };
        var defaults = new DefaultsStore();
        using var input = rig.OpenRequest(rig.WireVersion(10));
        var read = rig.Context();
        if (fault == "actor")
        {
            input.Context.Items.Clear();
            read.Items.Clear();
        }

        Assert.Equal(status, Status(await rig.PublishAsync(input.Context, fault != "owner")));
        Assert.Equal(status, Status(await rig.ReadAsync(read, fault != "owner", defaults)));
        Assert.Equal("no-store", input.Context.Response.Headers.CacheControl.ToString());
        Assert.Equal("no-store", read.Response.Headers.CacheControl.ToString());
        Assert.Empty(rig.Commands);
        Assert.Equal(0, rig.Reads);
        Assert.Equal(0, defaults.Calls);
    }

    /// <summary>拒絕前端附加教會、重複屬性、未完整版本及超限 JSON，資料端沒有收到任何發布。</summary>
    [Theory]
    [InlineData("foreign", 400)]
    [InlineData("duplicate", 400)]
    [InlineData("numeric", 400)]
    [InlineData("zero", 400)]
    [InlineData("oversize", 413)]
    [InlineData("empty-id", 400)]
    public async Task Service_PublishInputIsBoundedAndContainsOnlyTheOriginalLocator(string fault, int status)
    {
        var rig = new Rig();
        var json = fault switch
        {
            "foreign" => rig.WireVersion(10)[..^1] + ",\"churchId\":\"other\"}",
            "duplicate" => rig.WireVersion(10)[..^1] + ",\"expectedRowVersion\":\"11\"}",
            "numeric" => rig.WireVersion(10).Replace("\"10\"", "10", StringComparison.Ordinal),
            "zero" => rig.WireVersion(0),
            "oversize" => new string(' ', 1025),
            _ => rig.WireVersion(10).Replace(rig.ScheduleId.ToString("D"), Guid.Empty.ToString("D"), StringComparison.Ordinal)
        };
        using var input = rig.OpenRequest(json);
        if (fault == "oversize") input.Context.Request.ContentLength = null;

        Assert.Equal(status, Status(await rig.PublishAsync(input.Context)));
        Assert.Empty(rig.Commands);
    }

    /// <summary>權威輸出混入異教會、錯班表、重複正式 ID 或截斷時整批失敗，無部分結果。</summary>
    [Theory]
    [InlineData("duplicate")]
    [InlineData("foreign")]
    [InlineData("schedule")]
    [InlineData("truncated")]
    public async Task Service_FaultyDashboardSnapshotDoesNotPublishPartialRows(string fault)
    {
        var rig = new Rig { SnapshotFault = fault };
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.ReadAsync(rig.Context()));
    }

    /// <summary>網路故障保留原 Exception，操作者取消則在重新讀權威前停止。</summary>
    [Fact]
    public async Task Service_QueryFaultAndCancellationRemainDistinct()
    {
        var rig = new Rig { SnapshotFault = "throw" };
        var context = rig.Context();
        var failure = await Assert.ThrowsAsync<TimeoutException>(() => rig.ReadAsync(context));
        Assert.Same(rig.SourceException, failure);
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        context.RequestAborted = stop.Token;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rig.ReadAsync(context));
    }

    /// <summary>確認成功純值為正式儀表板快照。</summary>
    private static ServiceDashboardView View(IResult result) =>
        Assert.IsType<ServiceDashboardView>(Assert.IsAssignableFrom<IValueHttpResult>(result).Value);

    /// <summary>讀 HTTP 結果類別的固定狀態。</summary>
    private static int Status(IResult result) =>
        Assert.IsType<int>(Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);

    /// <summary>測試 body 的唯一擁有者，歸還 MemoryStream 和其資料。</summary>
    private sealed class PublishRequest : IDisposable
    {
        private readonly MemoryStream body;
        /// <summary>當次 F6 已驗模擬及 body。</summary>
        internal DefaultHttpContext Context { get; }
        /// <summary>以真實端點共用 JSON 讀者接受的 stream 形狀包測試文字。</summary>
        internal PublishRequest(DefaultHttpContext context, string json)
        {
            Context = context;
            body = new MemoryStream(Encoding.UTF8.GetBytes(json));
            context.Request.ContentType = "application/json";
            context.Request.ContentLength = body.Length;
            context.Request.Body = body;
        }
        /// <summary>端點只借用，測試在結束時釋放。</summary>
        public void Dispose() => body.Dispose();
    }

    /// <summary>每案持有獨立 F6、F8、部署範圍及短期正式快照，無外連或背景工作。</summary>
    private sealed class Rig : IServiceAdministrationAuthority
    {
        private readonly LiffOptions options = new("222", "111", "synthetic-liff");
        private readonly ServiceAdminScope scope;
        private readonly DefaultsStore defaults = new();
        private long version = 10;
        private bool published;
        private Guid? operation;

        /// <summary>同一測試教會的正式班表 ID。</summary>
        internal Guid ScheduleId { get; } = Guid.NewGuid();
        /// <summary>由本案正式權威模擬提供的組織識別。</summary>
        internal Guid OrganizationId => scope.OrganizationId;
        /// <summary>由本案正式權威模擬提供的教會識別。</summary>
        internal Guid ChurchId => scope.ChurchId;
        /// <summary>對應的兩個合法同名服事名額。</summary>
        internal ServiceDashboardSourceRow[] Rows { get; }
        /// <summary>權威 API 的測試失敗模式。</summary>
        internal string? AuthorityFault { get; init; }
        /// <summary>Dashboard 完整快照的測試故障。</summary>
        internal string? SnapshotFault { get; init; }
        /// <summary>合成讀取失敗只向外傳遞原例外。</summary>
        internal TimeoutException SourceException { get; } = new("合成來源逾時。");
        /// <summary>持久提交結果未知時由同一鍵後續恢復。</summary>
        internal bool Unknown { get; set; }
        /// <summary>本次讀取次數只隨真實查詢變更。</summary>
        internal int Reads { get; private set; }
        /// <summary>原操作實際提交次數。</summary>
        internal int Mutations { get; private set; }
        /// <summary>每次取得的正式命令用於斷言重送保留原資料。</summary>
        internal List<ServicePublishCommand> Commands { get; } = [];

        /// <summary>建立與正式權威範圍相符的兩個獨立班次。</summary>
        internal Rig()
        {
            scope = new ServiceAdminScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "111");
            Rows = [
                new(scope, ScheduleId, Guid.NewGuid(), Guid.NewGuid(), "同名服事", ServiceRosterState.Draft, 25),
                new(scope, ScheduleId, Guid.NewGuid(), Guid.NewGuid(), "同名服事", ServiceRosterState.Draft, 26)
            ];
        }

        /// <summary>模擬 F6 已放入本次 actor，未使用真實 credentials。</summary>
        internal DefaultHttpContext Context()
        {
            var context = new DefaultHttpContext();
            context.Items[LiffAuthenticationFilter.ActorItemKey] = new LiffActor(scope.ContactId, scope.ChurchId, []);
            return context;
        }

        /// <summary>由目前管理頁的正式班表、精確字串列版本建立 JSON。</summary>
        internal string WireVersion(long expected) =>
            JsonSerializer.Serialize(new { scheduleId = ScheduleId, expectedRowVersion = expected.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        /// <summary>建立含自有 body 的此次 HTTP 發布資料。</summary>
        internal PublishRequest OpenRequest(string json) => new(Context(), json);
        /// <summary>呼叫附正式 owner 的真實發布 handler。</summary>
        internal Task<IResult> PublishAsync(HttpContext context, bool owner = true) =>
            ServiceAdminEndpoints.PublishAsync(context, owner ? this : null, scope.OrganizationId, options);
        /// <summary>呼叫正式儀表板 handler，可注入本案唯一初始化 owner 驗證首次開啟接點。</summary>
        internal Task<IResult> ReadAsync(HttpContext context, bool owner = true, IServiceDefaultsStore? defaults = null) =>
            ServiceDashboardEndpoints.ReadAsync(ScheduleId.ToString("D"), context, owner ? this : null,
                scope.OrganizationId, options, defaults ?? this.defaults);

        /// <summary>刻意不提供初始化 owner，驗證正式路由的缺件拒絕路徑。</summary>
        internal Task<IResult> ReadWithoutDefaultsAsync(HttpContext context) =>
            ServiceDashboardEndpoints.ReadAsync(ScheduleId.ToString("D"), context, this,
                scope.OrganizationId, options, null);

        /// <summary>模擬正式角色讀回及不同隔離邊界。重新授權每次皆依目前 actor 執行。</summary>
        public Task<ServiceAdminScope?> AuthorizeAsync(LiffActor actor, ServiceAdminOperation operationKind, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal(scope.ContactId, actor.ContactId);
            ServiceAdminScope? verified = AuthorityFault switch
            {
                "revoked" => null,
                "organization" => scope with { OrganizationId = Guid.NewGuid() },
                "church" => scope with { ChurchId = Guid.NewGuid() },
                "contact" => scope with { ContactId = Guid.NewGuid() },
                "channel" => scope with { ProviderChannelId = "999" },
                _ => scope
            };
            return Task.FromResult(verified);
        }

        /// <summary>只模擬單一同交易持久 CAS，允許同鍵查回一次成功。</summary>
        public Task<ServicePublishOutcome> PublishAsync(ServiceAdminScope verified, ServicePublishCommand command, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal(scope, verified);
            Commands.Add(command);
            if (operation == command.OperationId) return Task.FromResult(ServicePublishOutcome.Confirmed);
            if (command.ExpectedRowVersion != version) return Task.FromResult(ServicePublishOutcome.VersionConflict);
            operation = command.OperationId;
            published = true;
            version++;
            Rows[0] = Rows[0] with { State = ServiceRosterState.Pending, RowVersion = Rows[0].RowVersion + 1 };
            Mutations++;
            return Task.FromResult(Unknown ? ServicePublishOutcome.Unknown : ServicePublishOutcome.Confirmed);
        }

        /// <summary>每次讀目前版本，依故障型別注入不完整或範圍不符資料列。</summary>
        public Task<ServiceDashboardSnapshot?> ReadDashboardAsync(ServiceAdminScope verified, Guid scheduleId, int maximumRows, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal(scope, verified);
            Assert.Equal(ScheduleId, scheduleId);
            Assert.Equal(200, maximumRows);
            if (SnapshotFault == "throw") throw SourceException;
            Reads++;
            ServiceDashboardSourceRow[] rows = SnapshotFault switch
            {
                "duplicate" => [Rows[0], Rows[0]],
                "foreign" => [Rows[0], Rows[1] with { Scope = scope with { ChurchId = Guid.NewGuid() } }],
                "schedule" => [Rows[0], Rows[1] with { ScheduleId = Guid.NewGuid() }],
                _ => Rows
            };
            return Task.FromResult<ServiceDashboardSnapshot?>(new(scope, ScheduleId, version,
                published, SnapshotFault != "truncated", rows));
        }
    }

    /// <summary>只接收本案的固定公版種子；不接觸 SDK、F4、資料列或其他教會狀態。</summary>
    private sealed class DefaultsStore(Action? onEnsure = null) : IServiceDefaultsStore
    {
        /// <summary>記錄是否已通過權威讀取後呼叫唯一初始化 owner。</summary>
        internal int Calls { get; private set; }
        /// <summary>本次受權的固定組織。</summary>
        internal Guid OrganizationId { get; private set; }
        /// <summary>本次受權的固定教會。</summary>
        internal Guid ChurchId { get; private set; }
        /// <summary>已由 ServiceRoleDefaults 驗證完成的不可變種子。</summary>
        internal ServiceDefaultsSnapshot? Seeds { get; private set; }

        /// <summary>拒絕取消後續工作，保存純值供決定性斷言。</summary>
        public Task EnsureAsync(Guid organizationId, Guid churchId, ServiceDefaultsSnapshot seeds, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            onEnsure?.Invoke();
            Calls++;
            OrganizationId = organizationId;
            ChurchId = churchId;
            Seeds = seeds;
            return Task.CompletedTask;
        }
    }
}
