/*
檔案整體說明
目的與定位：G4-4 完整 Program、F6 靜態分支及 Kestrel 離線測試，以實際 URL 核對兩數、營運授權與請求零 D365。
主要功能與流程：借用既有 Product Host fixture 及官方 LINE 驗證回覆替身，F8、快照與排程使用當案具名替身。
注入非營運、Self、錯平台、撤權、錯 audience、未啟用及大小寫、路徑繞射。斷言只對授權者送兩數，
已發布讀取不觸發來源。背景 handler 另拒絕錯組織與有效租戶，取消及 Host 關閉後租約回到基線。
使用邊界與維護：每案先排空 loopback Host 再釋放 SDK／HTTP 及本機暫存。工作只手動觸發合成排程，
資料均合成，無測試站、正式執行身分或遠端 D365、SQL、LINE。
*/
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using SpeechMessage.Access;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Dashboard;
using SpeechMessageProducts.GoodShepherd2.Web.Dashboard;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Dashboard;

/// <summary>走正式 HTTP 與靜態管線驗證營運頁、UI 路由隔離和資料授權。</summary>
[Collection("F2Host")]
public sealed class DashboardEndpointTests
{
    private const string Api = "/api/gs2/operations/dashboard";
    private const string Page = "/liff/speechmessage/operations";
    private const string OperatorToken = "synthetic-speechmessage-token";
    private static readonly DateTimeOffset SampleTime = new(2026, 12, 6, 6, 30, 0, TimeSpan.Zero);
    private static readonly Guid Organization = Guid.Parse("66250bc4-c062-47f8-9149-6d65eaa90945");
    private static readonly Guid PlatformAccount = Guid.Parse("c3fcb33f-3046-48b4-ae27-ec3851346dff");
    private static readonly DashboardScope Scope = new("GoodShepherd2", Organization, PlatformAccount);

    /// <summary>從排程埠得到數字後，完整 API 只發布兩項且禁止快取。</summary>
    [Fact]
    public async Task Dashboard_NumbersMatchSource()
    {
        await using var host = Host(true, out var dependencies);
        await host.InitializeAsync();
        using var jobScope = host.Services.CreateScope();
        var job = Assert.Single(jobScope.ServiceProvider.GetServices<IScheduledJobHandler>(),
            handler => handler.Name == "operations-dashboard");
        var work = Assert.Single(dependencies.Schedule);
        Assert.Equal(("0 4 * * *", "Asia/Taipei"), (work.Cron, work.Zone));
        Assert.Null(work.Scope.TenantId);
        await job.ExecuteAsync(work.Scope, "{}", CancellationToken.None);
        using var response = await RequestAsync(host, OperatorToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(2, json.RootElement.EnumerateObject().Count());
        Assert.Equal(7, json.RootElement.GetProperty("availableSlots").GetInt64());
        Assert.Equal(325, json.RootElement.GetProperty("remainingMessageQuota").GetInt64());
        Assert.Equal(1, dependencies.SourceReads);
    }

    /// <summary>先擺一筆完整的合成快照，同時要求來源任何被叫都丟錯。重複 HTTP 仍不查 SDK。</summary>
    [Fact]
    public async Task Dashboard_NoLiveD365Scan()
    {
        await using var host = Host(true, out var dependencies);
        dependencies.FailSource = true;
        dependencies.Latest = new(Scope, 21, SampleTime, 13, 840);
        await host.InitializeAsync();
        int acquired = host.LeaseAcquires;
        for (int index = 0; index < 8; index++)
        {
            using var response = await RequestAsync(host, OperatorToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        Assert.Equal(8, dependencies.AccessChecks);
        Assert.Equal(8, dependencies.SnapshotReads);
        Assert.Equal(0, dependencies.SourceReads);
        Assert.Equal(acquired, host.LeaseAcquires);
        Assert.Equal(host.LeaseAcquires, host.LeaseReleases);
    }

    /// <summary>非營運、其他平台、已撤權和低資料範圍均回固定 403，不碰快照。</summary>
    [Fact]
    public async Task Dashboard_OperatorOnly()
    {
        await using var host = Host(true, out var dependencies);
        dependencies.Latest = new(Scope, 21, SampleTime, 13, 840);
        await host.InitializeAsync();

        using var wrongAudience = await RequestAsync(host, "synthetic-church-token");
        using var anonymous = await host.GetAsync(Api);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongAudience.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(0, dependencies.AccessChecks);

        using var nonOperator = await RequestAsync(host, "synthetic-apply-token-b");
        Assert.Equal(HttpStatusCode.Forbidden, nonOperator.StatusCode);
        dependencies.GrantedScope = ScopeLevel.Self;
        using var self = await RequestAsync(host, OperatorToken);
        Assert.Equal(HttpStatusCode.Forbidden, self.StatusCode);
        dependencies.GrantedScope = ScopeLevel.Tenant;
        dependencies.BadPlatform = true;
        using var other = await RequestAsync(host, OperatorToken);
        Assert.Equal(HttpStatusCode.Forbidden, other.StatusCode);
        Assert.Equal(0, dependencies.SnapshotReads);

        dependencies.BadPlatform = false;
        using var allowed = await RequestAsync(host, OperatorToken);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        dependencies.Revoked = true;
        using var revoked = await RequestAsync(host, OperatorToken);
        Assert.Equal(HttpStatusCode.Forbidden, revoked.StatusCode);
        Assert.Equal(1, dependencies.SnapshotReads);
        Assert.Equal(0, host.LeaseAcquires);
    }

    /// <summary>從真 static filter 及 Kestrel 嘗試一般路徑、大小寫、百分比編碼及分隔變體。啟用只放行官方別名的空殼。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OperationsShellRequiresExplicitAlias(bool enabled)
    {
        await using var host = Host(enabled, out var dependencies);
        await host.InitializeAsync();
        foreach (string path in new[]
        {
            "/liff/dashboard/operations/index.html", "/liff/dashboard/operations/",
            "/LIFF/DASHBOARD/OPERATIONS/INDEX.HTML", "/liff/%64ashboard/%6fperations/index.html",
            "/liff//dashboard/operations/index.html", "/liff/dashboard%2Foperations/index.html",
            "/liff/dashboard/operations/../operations/index.html", "/liff/dashboard/operations/read.js",
            "/liff/speechmessage/OPERATIONS", "/liff/speechmessage/operations//index.html",
            "/liff/speechmessage/operations/other.html", "/liff/speechmessage/operations%2Fread.js"
        })
        {
            using var denied = await host.GetAsync(path);
            Assert.True(denied.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest, path);
        }

        foreach (string path in new[] { Page, Page + "/", Page + "/index.html", Page + "/read.js" })
        {
            using var shell = await host.GetAsync(path);
            Assert.Equal(enabled ? HttpStatusCode.OK : HttpStatusCode.NotFound, shell.StatusCode);
            if (enabled)
            {
                Assert.True(shell.Headers.CacheControl?.NoStore);
                var html = await shell.Content.ReadAsStringAsync();
                Assert.DoesNotContain("325", html, StringComparison.Ordinal);
            }
        }
        using var api = await host.GetAsync(Api);
        Assert.Equal(enabled ? HttpStatusCode.Unauthorized : HttpStatusCode.NotFound, api.StatusCode);
        Assert.Equal(0, dependencies.AccessChecks);
        Assert.Equal(0, dependencies.SnapshotReads);
        using var headRequest = new HttpRequestMessage(HttpMethod.Head, Page);
        using var head = await host.SendAsync(headRequest);
        Assert.Equal(enabled ? HttpStatusCode.OK : HttpStatusCode.NotFound, head.StatusCode);
        Assert.Empty(await head.Content.ReadAsByteArrayAsync());
        using var postRequest = new HttpRequestMessage(HttpMethod.Post, Page);
        using var post = await host.SendAsync(postRequest);
        Assert.Equal(HttpStatusCode.NotFound, post.StatusCode);
    }

    /// <summary>過期及缺席回 503；其他平台或不可在瀏覽器精確呈現的快照禁止發布。</summary>
    [Fact]
    public async Task StaleUnavailableAndForeignSnapshotsNeverExposeNumbers()
    {
        await using var host = Host(true, out var dependencies);
        await host.InitializeAsync();
        using var absent = await RequestAsync(host, OperatorToken);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, absent.StatusCode);

        dependencies.Latest = new(Scope, 9, SampleTime.AddHours(-27), 13, 840);
        using var stale = await RequestAsync(host, OperatorToken);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, stale.StatusCode);

        dependencies.Latest = new(Scope with { PlatformAccountId = Guid.NewGuid() }, 9, SampleTime, 13, 840);
        using var foreign = await RequestAsync(host, OperatorToken);
        Assert.Equal(HttpStatusCode.InternalServerError, foreign.StatusCode);
        Assert.DoesNotContain("840", await foreign.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        dependencies.Latest = new(Scope, 9, SampleTime, long.MaxValue, 840);
        using var overflow = await RequestAsync(host, OperatorToken);
        Assert.Equal(HttpStatusCode.InternalServerError, overflow.StatusCode);
        Assert.DoesNotContain("840", await overflow.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(0, host.LeaseAcquires);
    }

    /// <summary>背景處理器拒絕其他組織、租戶級及任意 payload，拒絕時不讀聚合來源。</summary>
    [Fact]
    public async Task ScheduledWorkUsesFixedPlatformScope()
    {
        await using var host = Host(true, out var dependencies);
        await host.InitializeAsync();
        using var jobScope = host.Services.CreateScope();
        var handler = Assert.Single(jobScope.ServiceProvider.GetServices<IScheduledJobHandler>(), item => item.Name == "operations-dashboard");
        var work = Assert.Single(dependencies.Schedule);
        await Assert.ThrowsAsync<InvalidOperationException>(() => handler.ExecuteAsync(work.Scope with { OrganizationId = Guid.NewGuid() }, "{}", default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => handler.ExecuteAsync(work.Scope with { TenantId = Guid.NewGuid() }, "{}", default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => handler.ExecuteAsync(work.Scope, "{\"scope\":1}", default));
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => handler.ExecuteAsync(work.Scope, "{}", stop.Token));
        Assert.Equal(0, dependencies.SourceReads);
        Assert.Equal(0, host.LeaseAcquires);
    }

    /// <summary>使用與正式 Program 相同的 F6 filter 與 WebRoot。只有合成排程、時鐘與三個資料埠覆寫。</summary>
    private static GoodShepherd2TestHost Host(bool enabled, out Dependencies dependencies)
    {
        var owner = new Dependencies();
        dependencies = owner;
        return new GoodShepherd2TestHost(services =>
        {
            services.AddSingleton<TimeProvider>(new Clock());
            services.AddSingleton<IJobScheduler>(owner);
            // 正式 Program 所需的其他功能在此輪不開真 SQL。若意外解析宮格容量立即確定性中止。
            services.AddSingleton<IMenuBuildCapacity>(_ => throw new InvalidOperationException("Unexpected synthetic menu capacity."));
            services.AddSingleton(new SchedulingOptions("GoodShepherd2", Organization,
                "Server=unopened.example;Database=synthetic;Integrated Security=true;Encrypt=true"));
            services.AddSingleton<IDashboardSnapshotStore>(owner);
            services.AddScoped<IDashboardSnapshotSource>(_ => owner);
            services.AddScoped<IDashboardAccessAuthority>(_ => owner);
        }, new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Dashboard:Enabled"] = enabled ? "true" : "false",
            ["GoodShepherd2:Onboarding:PlatformAccountId"] = PlatformAccount.ToString("D")
        });
    }

    /// <summary>使用固定 audience 的合成 token，要求回應經真路由。</summary>
    private static async Task<HttpResponseMessage> RequestAsync(GoodShepherd2TestHost host, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Api);
        request.Headers.Authorization = new("Bearer", token);
        return await host.SendAsync(request);
    }

    /// <summary>獨立固定時鐘於作業及讀取中保證決定性。</summary>
    private sealed class Clock : TimeProvider
    {
        /// <summary>該案例的固定 UTC 日期。</summary>
        public override DateTimeOffset GetUtcNow() => SampleTime;
    }

    /// <summary>本案唯一本機來源及隔離錄製。無租約、外部服務或常駐 worker。</summary>
    private sealed class Dependencies : IDashboardSnapshotSource, IDashboardSnapshotStore, IDashboardAccessAuthority, IJobScheduler
    {
        private DashboardSnapshot? latest;
        private int sourceReads;
        private int snapshotReads;
        private int accessChecks;

        /// <summary>唯一排程的本機記錄，測試可手動觸發同一 handler。</summary>
        public List<(string Cron, string Zone, JobScope Scope)> Schedule { get; } = [];
        /// <summary>合成持久儲存的目前完整值，以單一參照原子讀回。</summary>
        public DashboardSnapshot? Latest { get => Volatile.Read(ref latest); set => Volatile.Write(ref latest, value); }
        /// <summary>來源在 API 熱路徑不能被呼叫。</summary>
        public bool FailSource { get; set; }
        /// <summary>一次權威 F8 重新檢查回傳的範圍。</summary>
        public ScopeLevel GrantedScope { get; set; } = ScopeLevel.Tenant;
        /// <summary>注入異平台的授權證據。</summary>
        public bool BadPlatform { get; set; }
        /// <summary>模擬本次請求前撤銷原有權限。</summary>
        public bool Revoked { get; set; }
        /// <summary>聚合來源實際被呼叫次數。</summary>
        public int SourceReads => Volatile.Read(ref sourceReads);
        /// <summary>快照已授權讀取次數。</summary>
        public int SnapshotReads => Volatile.Read(ref snapshotReads);
        /// <summary>權威重驗實際呼叫次數。</summary>
        public int AccessChecks => Volatile.Read(ref accessChecks);

        /// <summary>只確認同 audience、已驗 sub、固定權限碼及 Read。測試能注入別案或撤權。</summary>
        public Task<DashboardOperatorReadback?> AuthorizeAsync(DashboardOperatorRequest request, CancellationToken ct)
        {
            Interlocked.Increment(ref accessChecks);
            Assert.Equal(Scope, request.Scope);
            Assert.Equal("2012805181", request.LoginChannelId);
            Assert.Equal("operations.dashboard", request.Feature);
            Assert.Equal(AccessOperation.Read, request.Operation);
            if (request.Subject != "synthetic-a" || Revoked) return Task.FromResult<DashboardOperatorReadback?>(null);
            var returned = BadPlatform ? request with { Scope = Scope with { PlatformAccountId = Guid.NewGuid() } } : request;
            return Task.FromResult<DashboardOperatorReadback?>(new(returned,
                Guid.Parse("333bd880-7162-4ea2-a2ca-edfd6b4925aa"), new AccessDecision(true, GrantedScope, "synthetic")));
        }

        /// <summary>只從合成排程提供同一輪兩份完整來源。</summary>
        public Task<DashboardSourceBatch> ReadAsync(DashboardScope input, CancellationToken ct)
        {
            Interlocked.Increment(ref sourceReads);
            if (FailSource) throw new InvalidOperationException("HTTP attempted to read authoritative bulk source.");
            Assert.Equal(Scope, input);
            return Task.FromResult(new DashboardSourceBatch(Scope, 23, SampleTime, true,
                [new(Guid.NewGuid(), Scope, 4), new(Guid.NewGuid(), Scope, 3)],
                [new(Guid.NewGuid(), Scope, 125), new(Guid.NewGuid(), Scope, 200)]));
        }

        /// <summary>真 API 只呼叫這個已發布快照介面。</summary>
        public Task<DashboardSnapshot?> ReadLatestAsync(DashboardScope input, CancellationToken ct)
        {
            Interlocked.Increment(ref snapshotReads);
            Assert.Equal(Scope, input);
            return Task.FromResult(Latest);
        }

        /// <summary>保存該案唯一的完整純值結果。</summary>
        public Task PublishAsync(DashboardSnapshot snapshot, CancellationToken ct)
        {
            Latest = snapshot;
            return Task.CompletedTask;
        }

        /// <summary>實際產品啟動註冊的固定每日工作。替身保留確認值，不執行外部排程。</summary>
        public Task ScheduleRecurringAsync(JobKey key, string cron, string timeZoneId, JobScope jobScope,
            string payloadJson, CancellationToken ct)
        {
            Assert.Equal("operations-dashboard", key.Name);
            Assert.Equal("{}", payloadJson);
            Schedule.Add((cron, timeZoneId, jobScope));
            return Task.CompletedTask;
        }

        /// <summary>此產品沒有一次性營運快照工作。</summary>
        public Task ScheduleAsync(JobKey key, DateTimeOffset runAtUtc, JobScope jobScope, string payloadJson, CancellationToken ct) =>
            throw new InvalidOperationException("Unexpected synthetic one-shot job.");

        /// <summary>主機關閉保持原週期定義，只由排程器 owner 排空。</summary>
        public Task CancelAsync(JobKey key, CancellationToken ct) => throw new InvalidOperationException("Unexpected synthetic job cancellation.");
    }
}
