/*
檔案整體說明
目的與定位：G4-4 完整 Program、F6 靜態分支及 Kestrel 離線測試，以實際 URL 核對兩數、營運授權與請求零 D365。
主要功能與流程：借用既有 Product Host fixture 及官方 LINE 驗證回覆替身，F8、快照與排程使用當案具名替身。
注入非營運、Self、錯平台、快照讀取中撤權或改綁、資料端失效、錯 audience、未啟用及路徑繞射。
並以真 G4-3 純值服務及合成帳本驗同一批次的兩教會可用餘額，缺據不發布。HTTP 不觸發聚合來源。並行驗甲乙教會與單一營運範圍，再同程序換營運範圍驗隔離及連線基線。
使用邊界與維護：每案先排空 loopback Host 再釋放 SDK／HTTP 及本機暫存。工作只手動觸發合成排程，
資料均合成，無測試站、正式執行身分或遠端 D365、SQL、LINE。
*/
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SpeechMessage.Access;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Dashboard;
using SpeechMessageProducts.GoodShepherd.Core.Quota;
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
    private static readonly Guid BindingId = Guid.Parse("08f20cd5-2554-49cc-9977-a961c58847c4");
    private static readonly Guid OperatorContact = Guid.Parse("333bd880-7162-4ea2-a2ca-edfd6b4925aa");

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

    /// <summary>
    /// 完整 Host 讓真 G4-3 服務驗教會帳本回條，排程才交 G4-4 聚合。HTTP 只讀已發布結果並每次核 F8。
    /// 第二間教會缺據時整輪停止，兩種結果均禁止改查 Channel 累計或從 HTTP 從頭讀帳本。
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ScheduledDashboardUsesOnlySameLedgerChurchBalances(bool missingChurch)
    {
        using var host = Host(true, out var dependencies);
        var queryA = new QuotaChurchBalanceQuery(Scope.OrganizationId, Scope.Product, GoodShepherd2TestHost.ChurchA,
            202612, BindingId, SampleTime);
        var queryB = queryA with { ChurchId = GoodShepherd2TestHost.ChurchB };
        var quota = new Mock<IQuotaLedger>(MockBehavior.Strict);
        var rowA = new QuotaChurchBalanceReading(queryA, Guid.NewGuid(), 100, 40, 11);
        var rowB = new QuotaChurchBalanceReading(queryB, Guid.NewGuid(), 300, 75, 30);
        quota.Setup(port => port.ReadChurchBalanceFactsAsync(queryA, It.IsAny<CancellationToken>()))
            .ReturnsAsync(rowA);
        quota.Setup(port => port.ReadChurchBalanceFactsAsync(queryB, It.IsAny<CancellationToken>()))
            .ReturnsAsync(missingChurch ? null : rowB);
        var balances = new QuotaLedgerService(quota.Object);
        dependencies.SourceProjection = async (scope, ct) =>
        {
            var balanceA = await balances.ReadChurchBalanceAsync(queryA, ct);
            var balanceB = await balances.ReadChurchBalanceAsync(queryB, ct);
            DashboardSourceRow[] quotas = balanceA is not null && balanceB is not null
                ?
                [
                    new(balanceA.Query.ChurchId, scope, balanceA.AvailableUnits),
                    new(balanceB.Query.ChurchId, scope, balanceB.AvailableUnits)
                ]
                : [];
            return new DashboardSourceBatch(scope, BindingId, 31, SampleTime, quotas.Length == 2,
                [new(Guid.NewGuid(), scope, 7)], quotas);
        };
        await host.InitializeAsync();

        using var unauthorized = await RequestAsync(host, "synthetic-apply-token-b");
        Assert.Equal(HttpStatusCode.Forbidden, unauthorized.StatusCode);
        Assert.Equal(0, dependencies.SnapshotReads);
        Assert.Empty(quota.Invocations);

        using var jobScope = host.Services.CreateScope();
        var job = Assert.Single(jobScope.ServiceProvider.GetServices<IScheduledJobHandler>(),
            handler => handler.Name == "operations-dashboard");
        var work = Assert.Single(dependencies.Schedule);
        if (missingChurch)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => job.ExecuteAsync(work.Scope, "{}", CancellationToken.None));
            Assert.Null(dependencies.Latest);
            using var unavailable = await RequestAsync(host, OperatorToken);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
            Assert.Empty(await unavailable.Content.ReadAsStringAsync());
        }
        else
        {
            await job.ExecuteAsync(work.Scope, "{}", CancellationToken.None);
            using var response = await RequestAsync(host, OperatorToken);
            await AssertCountsAsync(response, 7, 244);
        }

        quota.Verify(port => port.ReadChurchBalanceFactsAsync(queryA, It.IsAny<CancellationToken>()), Times.Once);
        quota.Verify(port => port.ReadChurchBalanceFactsAsync(queryB, It.IsAny<CancellationToken>()), Times.Once);
        quota.VerifyNoOtherCalls();
        Assert.Equal(1, dependencies.SourceReads);
        Assert.Equal(1, dependencies.SnapshotReads);
        Assert.Equal(0, host.LeaseAcquires);
        Assert.Equal(0, host.ActiveLeases);
    }


    /// <summary>先擺一筆完整的合成快照，同時要求來源任何被叫都丟錯。重複 HTTP 仍不查 SDK。</summary>
    [Fact]
    public async Task Dashboard_NoLiveD365Scan()
    {
        await using var host = Host(true, out var dependencies);
        dependencies.FailSource = true;
        dependencies.Latest = new(Scope, BindingId, 21, SampleTime, 13, 840);
        await host.InitializeAsync();
        int acquired = host.LeaseAcquires;
        for (int index = 0; index < 8; index++)
        {
            using var response = await RequestAsync(host, OperatorToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        Assert.Equal(16, dependencies.AccessChecks);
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
        dependencies.Latest = new(Scope, BindingId, 21, SampleTime, 13, 840);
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

        dependencies.Latest = new(Scope, BindingId, 9, SampleTime.AddHours(-27), 13, 840);
        using var stale = await RequestAsync(host, OperatorToken);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, stale.StatusCode);

        dependencies.Latest = new(Scope with { PlatformAccountId = Guid.NewGuid() }, BindingId, 9, SampleTime, 13, 840);
        using var foreign = await RequestAsync(host, OperatorToken);
        Assert.Equal(HttpStatusCode.InternalServerError, foreign.StatusCode);
        Assert.DoesNotContain("840", await foreign.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        dependencies.Latest = new(Scope, BindingId, 9, SampleTime, long.MaxValue, 840);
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

    /// <summary>啟用時缺少任何一個正式權威即拒絕啟動，原端點及排程不能由預設值冒充就緒。</summary>
    [Theory]
    [InlineData("access")]
    [InlineData("data")]
    public async Task EnabledHostRequiresBothAuthorities(string missing)
    {
        using var host = Host(true, out var dependencies, missing: missing);
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(host.InitializeAsync);
        Assert.Equal("營運儀表板的正式授權、快照或排程設定不完整。", failure.Message);
        Assert.False(host.HostApplicationStarted);
        Assert.Empty(dependencies.Schedule);
        Assert.Equal(0, host.LeaseAcquires);
    }

    /// <summary>已有舊快照時資料端失效或改版，回應保持沒有數值，待同一現行版本完整發布才恢復。</summary>
    [Fact]
    public async Task SnapshotOnlyReturnsWhenItsDataBindingRemainsCurrent()
    {
        using var host = Host(true, out var dependencies);
        var candidate = new DashboardSnapshot(Scope, BindingId, 9, SampleTime, 13, 840);
        dependencies.Latest = candidate;
        dependencies.CurrentDataBindingId = Guid.Empty;
        await host.InitializeAsync();

        using var unavailable = await RequestAsync(host, OperatorToken);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
        Assert.Empty(await unavailable.Content.ReadAsStringAsync());

        dependencies.CurrentDataBindingId = Guid.NewGuid();
        using var staleBinding = await RequestAsync(host, OperatorToken);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, staleBinding.StatusCode);
        Assert.Empty(await staleBinding.Content.ReadAsStringAsync());

        dependencies.Latest = candidate with { DataBindingId = dependencies.CurrentDataBindingId };
        using var fresh = await RequestAsync(host, OperatorToken);
        await AssertCountsAsync(fresh, 13, 840);
        Assert.Equal(0, dependencies.SourceReads);
        Assert.Equal(0, host.LeaseAcquires);
    }

    /// <summary>快照查詢中若撤銷 F8 或主體改綁，已讀兩數不能在回應中發布。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RevocationOrRebindingDuringSnapshotReadNeverPublishes(bool rebind)
    {
        using var host = Host(true, out var dependencies);
        dependencies.Latest = new(Scope, BindingId, 9, SampleTime, 13, 840);
        dependencies.BeforeSnapshotReturn = () =>
        {
            if (rebind) dependencies.ContactId = Guid.NewGuid();
            else dependencies.Revoked = true;
        };
        await host.InitializeAsync();

        using var response = await RequestAsync(host, OperatorToken);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync());
        Assert.Equal(2, dependencies.AccessChecks);
        Assert.Equal(1, dependencies.SnapshotReads);
        Assert.Equal(0, host.LeaseAcquires);
    }

    /// <summary>同程序依序啟動兩個完整 Host，以同一資料端查兩個營運範圍，並驗證甲乙教會及租約基線。</summary>
    [Fact]
    public async Task TwoChurchesAndTwoOperatingScopesKeepSnapshotsAndConnectionsIsolated()
    {
        var other = Scope with { PlatformAccountId = Guid.NewGuid() };
        var data = new SharedDataAuthority(new Dictionary<DashboardScope, DashboardSnapshot>
        {
            [Scope] = new(Scope, BindingId, 9, SampleTime, 13, 840),
            [other] = new(other, Guid.NewGuid(), 9, SampleTime, 27, 920)
        });

        using var left = Host(true, out _, sharedData: data);
        await left.InitializeAsync();
        await Task.WhenAll(AssertChurchIdentityAsync(left, "synthetic-token-a", GoodShepherd2TestHost.ChurchA),
            AssertChurchIdentityAsync(left, "synthetic-token-b", GoodShepherd2TestHost.ChurchB));
        int leaseLeft = left.LeaseAcquires;
        var baselineLeft = left.Meters.GetSnapshot();
        using var wrongChurchA = await RequestAsync(left, "synthetic-token-a");
        using var wrongChurchB = await RequestAsync(left, "synthetic-token-b");
        using var foreignLeft = await RequestAsync(left, "synthetic-apply-token-b");
        Assert.Equal(HttpStatusCode.Unauthorized, wrongChurchA.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongChurchB.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, foreignLeft.StatusCode);
        Assert.Equal(0, data.TotalReads);

        await Task.WhenAll(RequestCountsAsync(left, OperatorToken, 13, 840),
            RequestCountsAsync(left, OperatorToken, 13, 840));
        Assert.Equal(2, data.TotalReads);
        Assert.True(data.ObservedOverlap);
        Assert.Equal(0, data.ActiveReads);
        Assert.Equal(leaseLeft, left.LeaseAcquires);
        Assert.Equal(baselineLeft, left.Meters.GetSnapshot());
        await left.DisposeAsync();
        Assert.True(left.HostStopped && left.PortReleased);
        Assert.Equal(0, left.ActiveLeases);

        // 共用診斷在單一程序只允許一個 Host 持有。確認原 Host 停止後，再用同一資料端核對另一個營運範圍。
        using var right = Host(true, out _, platform: other, subject: "synthetic-b", sharedData: data);
        await right.InitializeAsync();
        int leaseRight = right.LeaseAcquires;
        var baselineRight = right.Meters.GetSnapshot();
        using var foreignRight = await RequestAsync(right, OperatorToken);
        Assert.Equal(HttpStatusCode.Forbidden, foreignRight.StatusCode);
        Assert.Equal(2, data.TotalReads);

        await RequestCountsAsync(right, "synthetic-apply-token-b", 27, 920);
        Assert.Equal(3, data.TotalReads);
        Assert.Equal(0, data.ActiveReads);
        Assert.Equal(leaseRight, right.LeaseAcquires);
        Assert.Equal(baselineRight, right.Meters.GetSnapshot());
        await right.DisposeAsync();
        Assert.True(right.HostStopped && right.PortReleased);
        Assert.Equal(0, right.ActiveLeases);
    }

    /// <summary>透過真 F6 路由核對教會帳號可在自己的 audience 辨識為不同正式教會。</summary>
    private static async Task AssertChurchIdentityAsync(GoodShepherd2TestHost host, string token, Guid churchId)
    {
        using var response = await host.GetAsync("/api/liff/whoami", true, token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(churchId, body.RootElement.GetProperty("tenantId").GetGuid());
    }


    /// <summary>各並行請求在驗證後獨立釋放回應，另一個範圍的請求失敗不會遺留。</summary>
    private static async Task RequestCountsAsync(GoodShepherd2TestHost host, string token, long slots, long quota)
    {
        using var response = await RequestAsync(host, token);
        await AssertCountsAsync(response, slots, quota);
    }

    /// <summary>成功時只公布該營運範圍的兩數，不帶權威、教會或使用者識別。</summary>
    private static async Task AssertCountsAsync(HttpResponseMessage response, long slots, long quota)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(2, json.RootElement.EnumerateObject().Count());
        Assert.Equal(slots, json.RootElement.GetProperty("availableSlots").GetInt64());
        Assert.Equal(quota, json.RootElement.GetProperty("remainingMessageQuota").GetInt64());
    }

    /// <summary>兩個 Host 共用的資料端替身，讓兩筆非 D365 讀取重疊，並在返回純值前確定歸還本案讀取計數。</summary>
    private sealed class SharedDataAuthority(IReadOnlyDictionary<DashboardScope, DashboardSnapshot> snapshots)
        : IDashboardDataAuthority
    {
        private readonly TaskCompletionSource concurrent = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int activeReads;
        private int totalReads;

        /// <summary>本案讀取數，不含未經授權或資料範圍錯誤的請求。</summary>
        internal int TotalReads => Volatile.Read(ref totalReads);

        /// <summary>仍借用的合成連線數，HTTP 完成後應回零。</summary>
        internal int ActiveReads => Volatile.Read(ref activeReads);

        /// <summary>同一營運範圍的兩筆請求確實於共用資料端重疊。</summary>
        internal bool ObservedOverlap => concurrent.Task.IsCompletedSuccessfully;

        /// <summary>用完整營運範圍讀已發布純值，等待兩個請求重疊。等待由呼叫端取消，讀取計數必定歸還。</summary>
        public async Task<DashboardSnapshotReadback?> ReadLatestAsync(DashboardScope scope, CancellationToken ct)
        {
            Interlocked.Increment(ref totalReads);
            int active = Interlocked.Increment(ref activeReads);
            try
            {
                if (active == 2) concurrent.TrySetResult();
                await concurrent.Task.WaitAsync(ct);
                var snapshot = snapshots[scope];
                return new DashboardSnapshotReadback(scope, snapshot.DataBindingId, snapshot);
            }
            finally
            {
                Interlocked.Decrement(ref activeReads);
            }
        }

        /// <summary>HTTP 只能查已發布快照，碰觸真聚合入口即使測試失敗。</summary>
        public Task<DashboardSourceBatch> ReadSourcesAsync(DashboardScope scope, CancellationToken ct) =>
            throw new InvalidOperationException("營運 HTTP 不應讀原始來源。");

        /// <summary>此隔離案例只讀已發布數值，禁止任何寫入。</summary>
        public Task PublishAsync(DashboardSnapshot snapshot, CancellationToken ct) =>
            throw new InvalidOperationException("營運 HTTP 不應發布快照。");
    }


    /// <summary>使用正式 Program、F6 filter 與 WebRoot，將本案的權威資料、權限及排程替身安裝於可信部署範圍。</summary>
    private static GoodShepherd2TestHost Host(bool enabled, out Dependencies dependencies, DashboardScope? platform = null,
        string subject = "synthetic-a", IDashboardDataAuthority? sharedData = null, string? missing = null)
    {
        var scope = platform ?? Scope;
        var owner = new Dependencies(scope, subject);
        dependencies = owner;
        return new GoodShepherd2TestHost(services =>
        {
            services.AddSingleton<TimeProvider>(new Clock());
            services.AddSingleton<IJobScheduler>(owner);
            // 正式 Program 所需的其他功能在此輪不開真 SQL。若意外解析宮格容量立即確定性中止。
            services.AddSingleton<IMenuBuildCapacity>(_ => throw new InvalidOperationException("Unexpected synthetic menu capacity."));
            services.AddSingleton(new SchedulingOptions(scope.Product, scope.OrganizationId,
                "Server=unopened.example;Database=synthetic;Integrated Security=true;Encrypt=true"));
            if (missing != "data") services.AddSingleton<IDashboardDataAuthority>(sharedData ?? owner);
            if (missing != "access") services.AddScoped<IDashboardAccessAuthority>(_ => owner);
        }, new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Dashboard:Enabled"] = enabled ? "true" : "false",
            ["GoodShepherd2:Onboarding:PlatformAccountId"] = scope.PlatformAccountId.ToString("D")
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
    private sealed class Dependencies(DashboardScope scope, string subject) : IDashboardDataAuthority, IDashboardAccessAuthority, IJobScheduler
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
        /// <summary>由跨工作包案例擁有的合成來源接點，交真額度核心驗證後的純值。</summary>
        public Func<DashboardScope, CancellationToken, Task<DashboardSourceBatch>>? SourceProjection { get; set; }
        /// <summary>一次權威 F8 重新檢查回傳的範圍。</summary>
        public ScopeLevel GrantedScope { get; set; } = ScopeLevel.Tenant;
        /// <summary>注入異平台的授權證據。</summary>
        public bool BadPlatform { get; set; }
        /// <summary>模擬本次請求前撤銷原有權限。</summary>
        public bool Revoked { get; set; }
        /// <summary>注入原主體於快照讀取時改綁至另一個有效 Contact。</summary>
        public Guid ContactId { get; set; } = OperatorContact;
        /// <summary>當前資料端識別，空值代表未就緒。</summary>
        public Guid CurrentDataBindingId { get; set; } = BindingId;
        /// <summary>在快照讀取完成時注入資料端變更、權限撤回或改綁。</summary>
        public Action? BeforeSnapshotReturn { get; set; }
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
            ct.ThrowIfCancellationRequested();
            Assert.Equal(scope, request.Scope);
            Assert.Equal("2012805181", request.LoginChannelId);
            Assert.Equal("operations.dashboard", request.Feature);
            Assert.Equal(AccessOperation.Read, request.Operation);
            if (request.Subject != subject || Revoked) return Task.FromResult<DashboardOperatorReadback?>(null);
            var returned = BadPlatform ? request with { Scope = scope with { PlatformAccountId = Guid.NewGuid() } } : request;
            return Task.FromResult<DashboardOperatorReadback?>(new(returned,
                ContactId, new AccessDecision(true, GrantedScope, "synthetic")));
        }

        /// <summary>只從合成排程提供同一輪兩份完整來源。</summary>
        public Task<DashboardSourceBatch> ReadSourcesAsync(DashboardScope input, CancellationToken ct)
        {
            Interlocked.Increment(ref sourceReads);
            if (FailSource) throw new InvalidOperationException("HTTP attempted to read authoritative bulk source.");
            Assert.Equal(scope, input);
            if (SourceProjection is { } projection) return projection(input, ct);
            return Task.FromResult(new DashboardSourceBatch(scope, CurrentDataBindingId, 23, SampleTime, true,
                [new(Guid.NewGuid(), scope, 4), new(Guid.NewGuid(), scope, 3)],
                [new(GoodShepherd2TestHost.ChurchA, scope, 125), new(GoodShepherd2TestHost.ChurchB, scope, 200)]));
        }

        /// <summary>真 API 只呼叫這個已發布快照介面。</summary>
        public Task<DashboardSnapshotReadback?> ReadLatestAsync(DashboardScope input, CancellationToken ct)
        {
            Interlocked.Increment(ref snapshotReads);
            Assert.Equal(scope, input);
            ct.ThrowIfCancellationRequested();
            BeforeSnapshotReturn?.Invoke();
            return Task.FromResult<DashboardSnapshotReadback?>(new(input, CurrentDataBindingId, Latest));
        }

        /// <summary>保存該案唯一的完整純值結果。</summary>
        public Task PublishAsync(DashboardSnapshot snapshot, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal(scope, snapshot.Scope);
            Assert.Equal(CurrentDataBindingId, snapshot.DataBindingId);
            Latest = snapshot;
            return Task.CompletedTask;
        }

        /// <summary>實際產品啟動註冊的固定每日工作。替身保留確認值，不執行外部排程。</summary>
        public Task ScheduleRecurringAsync(JobKey key, string cron, string timeZoneId, JobScope jobScope,
            string payloadJson, CancellationToken ct)
        {
            if (key.Name == "member-draft-expiry") return Task.CompletedTask;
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
