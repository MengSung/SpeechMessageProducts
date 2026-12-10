/*
 * 檔案整體說明
 *
 * 目的與定位：G4-2 Web 與 F4 邊界的離線回歸，核對真實產品路由、既有到期委派及每種後續工作的原案範圍。
 *
 * 主要功能與流程：使用 loopback Kestrel 驗證匿名、權限不足與缺少權威轉接時的拒絕，注入假的部署
 * 識別以檢查不會誤接另一組織。F4 使用合成 DI 與嚴格權威替身，只允許同產品、固定組織、非空教會及精確試用主鍵。
 *
 * 使用邊界與維護：每案擁有 DI scope 或單獨 Host，完成後排空並釋放。測試明確核對 G4-1 recovery 的
 * 固定每分鐘登記只在核准測試組織發生，並由嚴格 scheduler fake 接受，不啟動背景輪詢。只用合成 GUID，
 * 不建立排程 SQL、Dataverse、永豐或 LINE 網路連線；逐案核對實際委派、F6/F8 拒絕及替身無額外呼叫。
 */
using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SpeechMessage.Access;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Activation;
using SpeechMessageProducts.GoodShepherd.Core.Lifecycle;
using SpeechMessageProducts.GoodShepherd2.Web.Billing;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Billing;

/// <summary>以離線 Host 驗 HTTP，並用具嚴格驗證的本地 DI 試用排程委派。</summary>
[Collection("F2Host")]
public sealed class LifecycleBoundaryTests
{
    private const string Product = "GoodShepherd2";
    private static readonly Guid TestOrganization = D365TenantApplicationAccountLookup.TestOrganizationId;

    /// <summary>匿名沒有 F6 憑證，真實 Program 的兩條寫入路由皆拒絕且不回快取或業務資料。</summary>
    [Theory]
    [InlineData("/api/lifecycle/stop-trial")]
    [InlineData("/api/lifecycle/restore")]
    public async Task Lifecycle_AnonymousRejectedByKestrel(string path)
    {
        await using var fixture = new GoodShepherd2TestHost();
        await fixture.InitializeAsync();
        using var response = await PostAsync(fixture, path);
        Assert.True(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal(0, fixture.ActiveLeases);
        Assert.Equal(0, fixture.PushCalls);
    }

    /// <summary>有 F6 身分也須具 F8 當前教會級權限。缺轉接服務回 503，權限不足先回 403。</summary>
    [Theory]
    [InlineData("/api/lifecycle/stop-trial", false)]
    [InlineData("/api/lifecycle/stop-trial", true)]
    [InlineData("/api/lifecycle/restore", false)]
    [InlineData("/api/lifecycle/restore", true)]
    public async Task Lifecycle_AuthenticatedRequiresTenantAccessAndConfiguredAuthority(string path, bool allow)
    {
        var access = CreateAccess(allow);
        await using var fixture = new GoodShepherd2TestHost(services => services.AddSingleton(access.Object));
        await fixture.InitializeAsync();
        using var response = await PostAsync(fixture, path, authenticate: true);
        Assert.Equal(allow ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.Forbidden, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal(0, fixture.ActiveLeases);
        Assert.Equal(0, fixture.PushCalls);
    }

    /// <summary>缺核定排程部署即使已有恢復服務也不能進入，避免寫入後無法依原案排定後續操作。</summary>
    [Fact]
    public async Task Lifecycle_MissingApprovedDeploymentRejectsEvenInjectedAuthority()
    {
        var access = CreateAccess(allowed: true);
        var retention = new Mock<IRetentionStore>(MockBehavior.Strict);
        await using var fixture = new GoodShepherd2TestHost(services =>
        {
            services.AddSingleton(access.Object);
            services.AddScoped(_ => new RetentionService(retention.Object, static () => DateTimeOffset.UnixEpoch));
        });
        await fixture.InitializeAsync();
        using var response = await PostAsync(fixture, "/api/lifecycle/restore", authenticate: true);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        retention.VerifyNoOtherCalls();
    }

    /// <summary>
    /// 如實模擬核定排程純值。權威不存在回 503，明確配置後只交付 F6 真正辨識的教會及同工，
    /// 即使查詢提供另一教會也不改變範圍。
    /// </summary>
    [Theory]
    [InlineData("adapter-missing")]
    [InlineData("adapter-configured")]
    [InlineData("foreign-deployment")]
    public async Task Lifecycle_ApprovedDeploymentStillRequiresAdapterAndUsesServerActor(string scenario)
    {
        var access = CreateAccess(allowed: true);
        var retention = new Mock<IRetentionStore>(MockBehavior.Strict);
        var deployment = scenario == "foreign-deployment" ? Guid.NewGuid() : TestOrganization;
        var scope = new LifecycleScope(TestOrganization, GoodShepherd2TestHost.ChurchA);
        if (scenario == "adapter-configured")
            retention.Setup(owner => owner.ReadAsync(scope, It.Is<Guid>(actor => actor != Guid.Empty), It.IsAny<CancellationToken>()))
                .ReturnsAsync((TrialLifecycleSnapshot?)null);

        var scheduler = new Mock<IJobScheduler>(MockBehavior.Strict);
        scheduler.Setup(owner => owner.ScheduleRecurringAsync(
            new JobKey(Product, "member-draft-expiry", "retention"), "*/15 * * * *", "Asia/Taipei",
            new JobScope(Product, deployment, null), "{}", It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        if (scenario != "foreign-deployment")
            scheduler.Setup(owner => owner.ScheduleRecurringAsync(
                new JobKey(Product, BillingTimelineJobHosting.RecoveryHandlerName, "pending"), "* * * * *", "Asia/Taipei",
                new JobScope(Product, TestOrganization, null), "{}", It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);

        await using var fixture = new GoodShepherd2TestHost(services =>
        {
            services.AddSingleton(access.Object);
            services.AddSingleton(CreateOptions(deployment));
            services.AddSingleton(scheduler.Object);
            services.AddSingleton<IMenuBuildCapacity>(_ => throw new InvalidOperationException("Unrelated menu capacity must not be resolved."));
            if (scenario != "adapter-missing")
                services.AddScoped(_ => new RetentionService(retention.Object, static () => DateTimeOffset.UnixEpoch));
        });
        await fixture.InitializeAsync();

        using var response = await PostAsync(fixture, $"/api/lifecycle/restore?tenantId={GoodShepherd2TestHost.ChurchB:D}",
            authenticate: true);
        Assert.Equal(scenario == "adapter-configured" ? HttpStatusCode.NotFound : HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal(0, fixture.ActiveLeases);
        retention.VerifyAll();
        retention.VerifyNoOtherCalls();
    }

    /// <summary>直接解析本次 DI 工作：空 adapter、錯工作部署組織或產品時無 G4-2 處理器，不借舊 F4 名稱啟動。</summary>
    [Theory]
    [InlineData("missing-adapters")]
    [InlineData("missing-scheduling")]
    [InlineData("foreign-channels")]
    [InlineData("foreign-scheduling")]
    [InlineData("foreign-product")]
    public void Lifecycle_F4RegistrationFailsClosed(string scenario)
    {
        var services = new ServiceCollection();
        services.AddSingleton(TimeProvider.System);
        if (scenario != "missing-scheduling")
            services.AddSingleton(CreateOptions(scenario == "foreign-scheduling" ? Guid.NewGuid() : TestOrganization,
                scenario == "foreign-product" ? "GoodButler" : Product));
        if (scenario != "missing-adapters")
            services.AddSingleton(new Mock<ITenantCleanupAuthority>(MockBehavior.Strict).Object);

        LifecycleJobHosting.Add(services, (scenario == "foreign-channels" ? Guid.NewGuid() : TestOrganization).ToString("D"));
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        Assert.Empty(scope.ServiceProvider.GetServices<IScheduledJobHandler>());
        Assert.Null(scope.ServiceProvider.GetService<ITrialExpiryProcessor>());
        Assert.Null(scope.ServiceProvider.GetService<TenantCleanupService>());
    }

    /// <summary>三個 G4-2 後續工作都使用同一個本文規則。錯產品、錯組織、無教會、空／多欄或非標準主鍵都不能委派。</summary>
    [Theory]
    [InlineData("trial-payment-reconcile")]
    [InlineData("trial-retention-cleanup")]
    [InlineData("trial-menu-swap")]
    public async Task Lifecycle_F4DispatchesOnlyExactScopeAndTrialKey(string handler)
    {
        var tenantId = Guid.NewGuid();
        var trialId = Guid.NewGuid();
        var valid = new JobScope(Product, TestOrganization, tenantId);
        var expected = new LifecycleScope(TestOrganization, tenantId);
        var payload = $@"""{trialId:D}""";
        using var owner = new CancellationTokenSource();
        var ct = owner.Token;
        var store = new Mock<ITrialMaintenanceStore>(MockBehavior.Strict);
        var gateway = new Mock<ITrialMaintenanceGateway>(MockBehavior.Strict);
        var cleanup = new Mock<ITenantCleanupAuthority>(MockBehavior.Strict);
        var menus = new Mock<ITrialMenuSwapAuthority>(MockBehavior.Strict);
        var services = new ServiceCollection();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(CreateOptions(TestOrganization));
        services.AddSingleton(store.Object);
        services.AddSingleton(gateway.Object);
        services.AddSingleton(cleanup.Object);
        services.AddSingleton(menus.Object);
        LifecycleJobHosting.Add(services, TestOrganization.ToString("D"));

        using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        var job = Assert.Single(scope.ServiceProvider.GetServices<IScheduledJobHandler>(), candidate => candidate.Name == handler);
        foreach (var invalidScope in new[]
        {
            valid with { Product = "GoodGuild" },
            valid with { OrganizationId = Guid.NewGuid() },
            valid with { TenantId = Guid.Empty },
            valid with { TenantId = null },
        })
            await Assert.ThrowsAsync<InvalidOperationException>(() => job.ExecuteAsync(invalidScope, payload, ct));

        foreach (var invalidPayload in new[]
        {
            null, "null", "{}", payload.AsSpan(1, 36).ToString(), " " + payload, $@"""{trialId:N}""",
            $@"""{Guid.Empty:D}""", JsonObjectWithTrial(trialId),
        })
            await Assert.ThrowsAsync<InvalidOperationException>(() => job.ExecuteAsync(valid, invalidPayload!, ct));

        store.VerifyNoOtherCalls();
        gateway.VerifyNoOtherCalls();
        cleanup.VerifyNoOtherCalls();
        menus.VerifyNoOtherCalls();

        switch (handler)
        {
            case "trial-payment-reconcile":
                store.Setup(api => api.ReadPendingClaimAsync(expected, trialId, ct)).ReturnsAsync((TrialMaintenanceClaim?)null);
                break;
            case "trial-retention-cleanup":
                cleanup.Setup(api => api.ClaimCleanupAsync(expected, trialId, It.IsAny<DateTimeOffset>(), ct))
                    .ReturnsAsync(new TenantCleanupClaimResult(TrialLifecycleOutcome.NotDue));
                break;
            case "trial-menu-swap":
                menus.Setup(api => api.PrepareDestinationAsync(expected, trialId, ct))
                    .ReturnsAsync(new TrialMenuSwapClaim(TrialLifecycleOutcome.NotFound));
                break;
        }

        await job.ExecuteAsync(valid, payload, ct);
        store.VerifyAll();
        cleanup.VerifyAll();
        menus.VerifyAll();
        owner.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => job.ExecuteAsync(valid, payload, ct));
        store.VerifyNoOtherCalls();
        gateway.VerifyNoOtherCalls();
        cleanup.VerifyNoOtherCalls();
        menus.VerifyNoOtherCalls();
    }

    /// <summary>舊 G1 試用到期只允許空本文，配置的後續服務只在核定組織被呼叫。</summary>
    [Fact]
    public async Task Lifecycle_OriginalExpiryPreservesLoggingFallbackAndValidatesBeforeDelegation()
    {
        var scheduler = new Mock<IJobScheduler>(MockBehavior.Strict);
        var processor = new Mock<ITrialExpiryProcessor>(MockBehavior.Strict);
        var valid = new JobScope(Product, TestOrganization, Guid.NewGuid());
        var ct = CancellationToken.None;
        var foreign = Guid.NewGuid();
        var foreignHandler = new TrialExpiryJob(foreign, scheduler.Object, NullLogger<TrialExpiryJob>.Instance, processor.Object);
        await foreignHandler.ExecuteAsync(valid with { OrganizationId = foreign }, "{}", ct);

        var original = new TrialExpiryJob(TestOrganization, scheduler.Object, NullLogger<TrialExpiryJob>.Instance);
        await original.ExecuteAsync(valid, "{}", ct);
        var wired = new TrialExpiryJob(TestOrganization, scheduler.Object, NullLogger<TrialExpiryJob>.Instance, processor.Object);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await wired.ExecuteAsync(valid, JsonObjectWithTrial(Guid.NewGuid()), ct));
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await wired.ExecuteAsync(valid with { OrganizationId = foreign }, "{}", ct));
        processor.VerifyNoOtherCalls();

        processor.Setup(owner => owner.ProcessAsync(TestOrganization, valid.TenantId!.Value, ct)).Returns(Task.CompletedTask);
        await wired.ExecuteAsync(valid, "{}", ct);
        processor.Verify(owner => owner.ProcessAsync(TestOrganization, valid.TenantId!.Value, ct), Times.Once);
        processor.VerifyNoOtherCalls();
        scheduler.VerifyNoOtherCalls();
    }

    /// <summary>只傳出 loopback HTTP；請求本文及回應分別由此方法與呼叫端擁有。</summary>
    private static async Task<HttpResponseMessage> PostAsync(GoodShepherd2TestHost fixture, string path, bool authenticate = false)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(path, UriKind.Relative));
        if (authenticate)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "synthetic-token-a");
        return await fixture.SendAsync(request);
    }

    /// <summary>同案 F8 mock 必須以已登入教會、正確能力及教會範圍做決定，沒有跨租戶替身。</summary>
    private static Mock<IAccessPolicy> CreateAccess(bool allowed)
    {
        var policy = new Mock<IAccessPolicy>(MockBehavior.Strict);
        policy.Setup(item => item.AuthorizeAsync(
                It.Is<Actor>(actor => actor.ContactId != Guid.Empty && actor.TenantId == GoodShepherd2TestHost.ChurchA && actor.Product == Product),
                "billing_lifecycle_manage", AccessOperation.Update, new DataScope(GoodShepherd2TestHost.ChurchA, null, null),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AccessDecision(allowed, allowed ? ScopeLevel.Tenant : ScopeLevel.Self, "Synthetic"));
        return policy;
    }

    /// <summary>僅建立本機純值供 DI 邊界測試，未註冊任何會使用連線字串的工作 runtime。</summary>
    private static SchedulingOptions CreateOptions(Guid organization, string product = Product) =>
        new(product, organization, "Server=unopened.example;Database=synthetic;Integrated Security=true;Encrypt=true");

    /// <summary>製造看似含正確試用鍵卻屬錯誤 shape 的測試本文。</summary>
    private static string JsonObjectWithTrial(Guid trialId) => $@"{{""trialId"":""{trialId:D}""}}";
}
