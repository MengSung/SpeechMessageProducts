/*
檔案整體說明
目的與定位：保護 G1-0a 三線 Composition、Webhook dispatcher、公開 API allowlist、lane 組態預設、固定 goodshepherd20 課程、管理員綁定、場地借用 adapter、差勤選項解析、G4-3 adapter 與 F4 註冊、G4-4 F8 授權解析、真實 Kestrel 測試 Host 與 LIFF 隔離契約。
主要流程：以真實 Program.BuildApplication、Kestrel、F6 verifier/filter/router 與 EndpointDataSource 驗證線入口、
匿名路由清單、未授權拒絕、404、LIFF 身分對應 A/B 教會及跨教會拒絕；含 GUID 及整數年度路由，純 Dispatcher 測試使用合成 handler/envelope。
故障注入：重複組合呼叫、衝突與互為前綴 postback prefix、非法／缺少 lane JSON、未知事件、匿名受保護路由、跨教會 ping、合成 endpoint probe。
決定性斷言：固定 goodshepherd20 Program.BuildApplication 組合根能解析課程、管理員綁定、奉獻含 callback lookup、場地、差勤選項、帳務、G4-1 F4 recovery／execution durable store、F5 D1 接點、G4-2 authority、G4-3 D365 帳本／對帳 adapter 與具名 F4 handler、G4-4 F6/F8 及快照資料 authority；啟用營運儀表板的合成組態下，F4 對帳與快照工作都必須已登記。所有 adapter 解析測試使用嚴格替身，不觸發資料列或網路 I/O；JesusTest 組態以嚴格合成銀行 gateway、原單 query gateway 與零容量查詢替身解析 OfferingCheckout，不呼叫外部付款；D1 dispatcher 與 fail-closed recipient authority 可解析，缺少交付權威時不得呼叫 F5；現有真實 Kestrel Host 上線 A 匿名路由回 401／403 而非 503；啟動驗證前 queue 尚未啟動、同優先序衝突被拒、未知事件零 handler/fallback invocation、匿名清單含唯讀 GET `/api/liff/config` 與具名 callback POST，未註冊奉獻 callback 固定回 403；A/B 回應 tenant 各自唯一、A0 資訊頁使用相對連結保留原教會與 SpeechMessageOa 各自 base path、停止後 Kestrel port 可重綁、Host Stopped 與 temp root 清理。
資源與隔離：Host fixture 每案單一 owner，使用 loopback 動態埠、隔離組態／DI、合成 HTTP verifier、假時鐘及推播，
不讀 machine environment/User Secrets、不連 D365、SQL、LINE 或金流；`IAsyncLifetime` 確保 Stop／Dispose 後清理。Program 組合案例另以 unopened Dataverse manager 驗證 G1-7 三用途 owner、邀請入口及 menu-build F4 解析，不執行任何遠端或資料列操作。
離線合成結果不代表 LiveGS2 或手機驗收；修改後以 Release Web.Tests 與 node 路由測試驗證。
*/
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using LineMessagingProcessor.AspNetCore.Webhooks;
using LineMessagingProcessor.AspNetCore.Webhooks.Queue;
using LineMessagingProcessor.Core.ChannelPool;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SpeechMessage.Tenancy;
using SpeechMessage.Approvals;
using SpeechMessage.Scheduling;
using SpeechMessage.Hosting.Observability;
using SpeechMessageProducts.GoodShepherd.Core.Billing;
using SpeechMessageProducts.GoodShepherd.Core.InvoiceBridge;
using SpeechMessageProducts.GoodShepherd.Core.Enrollment;
using SpeechMessageProducts.GoodShepherd.Core.Leave;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Composition;
using SpeechMessageProducts.GoodShepherd2.Web.Dashboard;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Billing;
using SpeechMessageProducts.GoodShepherd2.Web.Courses;
using SpeechMessageProducts.GoodShepherd2.Web.Members;
using SpeechMessageProducts.GoodShepherd2.Web.Offering;
using SpeechMessageProducts.GoodShepherd2.Web.Quota;
using SpeechMessageProducts.GoodShepherd.Core.Venue;
using SpeechMessageProducts.GoodShepherd.Core.Quota;
using SpeechMessageProducts.GoodShepherd2.Web.Venue;
using SpeechMessageProducts.GoodShepherd2.Web.Leave;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Channels;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Composition;

/// <summary>序列化真實 Host 測試，避免程序級 diagnostics owner 被兩個 Host 同時綁定。</summary>
[Collection("F2Host")]
public sealed class CompositionTests : IClassFixture<GoodShepherd2TestHost>
{
    private static readonly string[] LaneEntries = ["AddLaneA", "AddLaneB", "AddLaneC", "MapLaneA", "MapLaneB", "MapLaneC"];
    private static readonly string[] AnonymousMethods = ["GET"];
    private static readonly string[] PublicConfigProperties = ["speechMessageLiffId", "isDevelopment", "liffId"];
    private static readonly (string Path, HttpMethod Method)[] MiddlewareApiRoutes =
    [
        ("/api/liff/dev/enroll", HttpMethod.Post)
    ];
    private readonly GoodShepherd2TestHost host;

    /// <summary>使用 xUnit 唯一建立及 async dispose 的 Program-backed test host。</summary>
    /// <param name="host">由 xUnit 擁有並在本 collection 結束時關閉的合成 Host。</param>
    public CompositionTests(GoodShepherd2TestHost host) => this.host = host;

    /// <summary>讀真正 Program 原始碼，確認三個 Add 與 Map 入口各恰好一次且未新增 lane 專用旁路。</summary>
    [Fact]
    public void Composition_AllLaneExtensionsRegistered()
    {
        var source = File.ReadAllText(FindProgramPath());
        foreach (var method in LaneEntries)
            Assert.Equal(1, Count(source, method));
    }

    /// <summary>固定 goodshepherd20 AddLaneA 組合根解析課程、帳務與 D1 F4／F5 接點，不連 D365 或建立資料列。</summary>
    [Fact]
    public async Task Composition_GoodShepherdTestConfiguration_ResolvesCourseBillingAndDashboardAccessAdapters()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration["Channels:OrganizationId"] = "ec4d281b-bbe7-f111-8cce-00155d007916";
        builder.Configuration["Quota:ReconcileEnabled"] = "true";
        builder.Configuration["Dashboard:Enabled"] = "true";
        builder.Configuration["ThreeProducts:Line:SpeechMessageLogin:ChannelId"] = "2012805181";
        builder.Configuration["ThreeProducts:Line:SpeechMessageLogin:LiffId"] = "test-liff";
        builder.Configuration["GoodShepherd2:Onboarding:PlatformAccountId"] = "11111111-1111-1111-1111-111111111111";
        builder.Configuration["Dashboard:DataBindingId"] = "22222222-2222-2222-2222-222222222222";
        builder.Configuration["GoodShepherd2:Onboarding:CardReturn:Profile"] = "JesusTest";
        builder.Configuration["GoodShepherd2:Onboarding:CardReturn:RequestsPerMinute"] = "120";
        builder.Configuration["GoodShepherd2:Onboarding:CardReturn:ConcurrentQueries"] = "32";
        builder.Configuration["GoodShepherd2:Onboarding:CardReturn:TimeoutMilliseconds"] = "15000";
        builder.Configuration["GoodShepherd2:Onboarding:Activation:TrialDays"] = "30";
        builder.Configuration["Payment:Profiles:JesusTest:Provider"] = "Sinopac";
        builder.Configuration["Payment:Profiles:JesusTest:Environment"] = "Sandbox";
        builder.Configuration["Payment:Profiles:JesusTest:Endpoints:ApiBaseUrl"] =
            "https://sandbox.sinopac.com/QPay.WebAPI/api";
        builder.Configuration["Payment:Profiles:JesusTest:Credentials:ShopNo"] = "synthetic-shop";
        builder.Configuration["GoodShepherd2:TrialMaintenance:PaymentProfileId"] =
            "11111111-1111-1111-1111-111111111111";
        builder.Services.AddSingleton<SpeechMessage.Payments.Abstractions.IPaymentGateway>(
            new Mock<SpeechMessage.Payments.Abstractions.IPaymentGateway>(MockBehavior.Strict).Object);
        builder.Services.AddSingleton<SpeechMessage.Payments.Abstractions.IPaymentMerchantOrderQueryGateway>(
            new Mock<SpeechMessage.Payments.Abstractions.IPaymentMerchantOrderQueryGateway>(MockBehavior.Strict).Object);
        builder.Services.AddSingleton<SpeechMessageProducts.GoodShepherd2.Web.Onboarding.IActivationBankQueryCapacity>(
            new NoBankQueryCapacity());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        builder.Services.AddSingleton<IDataverseConnectionManager>(manager.Object);
        builder.Services.AddSingleton<IChannelCredentialSource>(
            new Mock<IChannelCredentialSource>(MockBehavior.Strict).Object);
        builder.Services.AddSingleton<IChannelDirectorySource>(
            new Mock<IChannelDirectorySource>(MockBehavior.Strict).Object);
        builder.Services.AddSingleton<IJobScheduler>(
            new Mock<IJobScheduler>(MockBehavior.Strict).Object);
        builder.Services.AddSingleton(new SpeechMessage.Scheduling.SchedulingOptions("GoodShepherd2",
            Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916"),
            "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true"));
        builder.Services.AddSingleton(new SpeechMessage.Liff.AspNetCore.LiffOptions("12345", "1234", ""));
        builder.Services.AddSingleton<SpeechMessage.Access.IAccessPolicy>(
            new Mock<SpeechMessage.Access.IAccessPolicy>(MockBehavior.Strict).Object);
        builder.Services.AddSingleton<SpeechMessage.Liff.AspNetCore.ILiffActorResolver>(
            new Mock<SpeechMessage.Liff.AspNetCore.ILiffActorResolver>(MockBehavior.Strict).Object);
        builder.Services.AddSingleton<SpeechMessage.Localization.IChurchClock>(
            new Mock<SpeechMessage.Localization.IChurchClock>(MockBehavior.Strict).Object);
        builder.Services.AddSingleton(new ExceptionDiagnostics(
            Path.Combine(Path.GetTempPath(), "gs2-composition-" + Guid.NewGuid().ToString("N")),
            outputOptions: new ExceptionOutputOptions(writeExceptionLog: false, sendLine: false)));
        builder.Services.AddSingleton<SpeechMessageProducts.GoodShepherd2.Web.Menus.MenuJobChannelAuthority>();
        var resolver = new Mock<IWebhookChannelSecretResolver>(MockBehavior.Strict);
        resolver.SetupGet(value => value.ConfiguredChannelIds).Returns(Array.Empty<string>());
        resolver.Setup(value => value.ValidateConfiguration());
        builder.Services.AddSingleton(resolver.Object);
        GoodShepherd2LaneComposition.AddLaneA(builder);
        await using var app = builder.Build();
        try
        {
            Assert.IsType<D365CourseCatalogReader>(app.Services.GetRequiredService<ICourseCatalogReader>());
            Assert.IsType<D365CourseAdminStore>(app.Services.GetRequiredService<ICourseAdminStore>());
            Assert.IsType<D365OfferingCategories>(app.Services.GetRequiredService<IOfferingCategories>());
            Assert.IsType<OfferingCheckout>(app.Services.GetRequiredService<OfferingCheckout>());
            var enrollment = Assert.IsType<D365CourseEnrollmentStore>(app.Services.GetRequiredService<ICourseEnrollmentStore>());
            Assert.Same(enrollment, app.Services.GetRequiredService<ICoursePaymentStore>());
            Assert.Same(enrollment, app.Services.GetRequiredService<ICourseExpiryScopeReader>());
            Assert.IsType<D365BillingAuthority>(app.Services.GetRequiredService<IBillingAuthority>());
            Assert.IsType<BillingCycleService>(app.Services.GetRequiredService<BillingCycleService>());
            Assert.IsType<ChargeService>(app.Services.GetRequiredService<ChargeService>());
            Assert.IsType<PaymentAttemptService>(app.Services.GetRequiredService<PaymentAttemptService>());
            Assert.IsType<BillingTimelineJobs>(app.Services.GetRequiredService<BillingTimelineJobs>());
            Assert.IsType<BillingCallbackHandler>(app.Services.GetRequiredService<BillingCallbackHandler>());
            Assert.IsType<D365BillingOrderQuery>(app.Services.GetRequiredService<IBillingOrderQuery>());
            Assert.IsType<D365BillingReadStore>(app.Services.GetRequiredService<IBillingReadStore>());
            Assert.IsType<D365VirtualAccountBilling>(app.Services.GetRequiredService<IVirtualAccountBilling>());
            Assert.IsType<D365BillingContactAdministration>(
                app.Services.GetRequiredService<IBillingContactAdministration>());
            Assert.IsType<DashboardAccessAuthority>(
                app.Services.GetRequiredService<IDashboardAccessAuthority>());
            Assert.IsType<D365LeaveTypeDefaultAuthority>(
                app.Services.GetRequiredService<SpeechMessageProducts.GoodShepherd.Core.Leave.ILeaveTypeDefaultAuthority>());
            Assert.IsType<D365DashboardDataAuthority>(
                app.Services.GetRequiredService<SpeechMessageProducts.GoodShepherd.Core.Dashboard.IDashboardDataAuthority>());
            Assert.IsType<D365QuotaLedgerFactory>(app.Services.GetRequiredService<IQuotaLedgerFactory>());
            Assert.IsType<D365QuotaReconcilePort>(app.Services.GetRequiredService<IQuotaReconcilePort>());
            Assert.Same(app.Services.GetRequiredService<LineMessagingProcessor.Core.LineChannelUsageReader>(),
                app.Services.GetRequiredService<LineMessagingProcessor.Core.LineChannelUsageReader>());
            using (var scope = app.Services.CreateScope())
                Assert.Contains(scope.ServiceProvider.GetServices<IScheduledJobHandler>(),
                    handler => handler.Name == "quota-reconcile");
            using (var scope = app.Services.CreateScope())
                Assert.Contains(scope.ServiceProvider.GetServices<IScheduledJobHandler>(),
                    handler => handler.Name == "operations-dashboard");
            Assert.IsType<D365BillingD1RecipientAuthority>(
                app.Services.GetRequiredService<IBillingD1RecipientAuthority>());
            Assert.IsType<D365AdminInviteCurrentScope>(
                app.Services.GetRequiredService<IAdminInviteCurrentScope>());
            Assert.IsType<SinopacTrialMaintenanceGateway>(
                app.Services.GetRequiredService<SpeechMessageProducts.GoodShepherd.Core.Lifecycle.ITrialMaintenanceGateway>());
            Assert.IsType<BillingD1NotificationDispatcher>(
                app.Services.GetRequiredService<BillingD1NotificationDispatcher>());
            var lifecycleAdapter = Assert.IsType<D365TrialLifecycleStore>(
                app.Services.GetRequiredService<SpeechMessageProducts.GoodShepherd.Core.Lifecycle.ITrialMaintenanceStore>());
            Assert.Same(lifecycleAdapter,
                app.Services.GetRequiredService<SpeechMessageProducts.GoodShepherd.Core.Lifecycle.IRetentionStore>());
            Assert.Same(lifecycleAdapter,
                app.Services.GetRequiredService<SpeechMessageProducts.GoodShepherd.Core.Lifecycle.ITenantCleanupAuthority>());
            Assert.Same(lifecycleAdapter,
                app.Services.GetRequiredService<SpeechMessageProducts.GoodShepherd.Core.Lifecycle.ITrialMenuSwapAuthority>());
            CourseEnrollEndpoints.Map(app);
            CourseAdminEndpoints.Map(app);
            BillingEndpoints.Map(app);
            Assert.Contains(((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints)
                .OfType<RouteEndpoint>(), endpoint => endpoint.RoutePattern.RawText == "/api/courses");
            Assert.Contains(((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints)
                .OfType<RouteEndpoint>(), endpoint => endpoint.RoutePattern.RawText == "/api/billing/current");
        }
        finally
        {
            ((IDisposable)builder.Configuration).Dispose();
        }
    }

    /// <summary>完整 Program 組合根解析 goodshepherd20 帳務與 D1 接點，匿名帳務請求須在資料層之前遭認證拒絕。</summary>
    [Fact]
    public async Task Composition_ProgramBuildApplication_LaneAServicesResolveAndAnonymousRoutesReject()
    {
        const string organization = "ec4d281b-bbe7-f111-8cce-00155d007916";
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions
        {
            Args = [],
            EnvironmentName = Environments.Development,
            ApplicationName = typeof(global::SpeechMessageProducts.GoodShepherd2.Web.Program).Assembly.FullName,
            ContentRootPath = Path.GetTempPath(),
            WebRootPath = Path.GetTempPath()
        });
        builder.WebHost.UseKestrel();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["CrmConnection:ServerUrl"] = "https://goodshepherd20.example/XRMServices/2011/Organization.svc",
            ["CrmConnection:Username"] = "synthetic-service",
            ["CrmConnection:Password"] = "synthetic-password",
            ["GoodShepherd2:AllowedDevelopmentOrganizations:0"] = "goodshepherd20",
            ["Channels:OrganizationId"] = organization,
            ["LineChannels:TokenKey"] = Convert.ToBase64String(new byte[64]),
            ["Scheduling:OrganizationId"] = organization,
            ["ConnectionStrings:Platform"] = "Server=unopened.example;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true",
            ["Liff:LiffId"] = "synthetic-liff-id",
            ["PublicAssets:RootPath"] = Path.GetTempPath(),
            ["PublicAssets:PublicBaseUrl"] = "https://assets.example/assets/",
            ["ThreeProducts:Line:SpeechMessageLogin:ChannelId"] = "2012805181",
            ["ThreeProducts:Line:SpeechMessageLogin:LiffId"] = "synthetic-speechmessage-liff-id",
            ["ExceptionNotifications:WriteExceptionLog"] = "false",
            ["ExceptionNotifications:SendLine"] = "false"
        });
        builder.Services.AddLogging();
        builder.Services.AddSingleton<IDataverseConnectionManager>(
            new Mock<IDataverseConnectionManager>(MockBehavior.Strict).Object);
        builder.Services.AddScoped<BillingPaidEventConsumer>(_ =>
            (_, _) => System.Threading.Tasks.Task.FromResult(InvoiceBridgeResult.HandedOff));

        var app = global::SpeechMessageProducts.GoodShepherd2.Web.Program.BuildApplication(builder);
        try
        {
            using var scope = app.Services.CreateScope();
            Assert.IsType<D365CourseCatalogReader>(scope.ServiceProvider.GetRequiredService<ICourseCatalogReader>());
            Assert.IsType<D365CourseAdminStore>(scope.ServiceProvider.GetRequiredService<ICourseAdminStore>());
            var enrollment = Assert.IsType<D365CourseEnrollmentStore>(
                scope.ServiceProvider.GetRequiredService<ICourseEnrollmentStore>());
            Assert.Same(enrollment, scope.ServiceProvider.GetRequiredService<ICoursePaymentStore>());
            Assert.IsType<D365AdminBindingStore>(scope.ServiceProvider.GetRequiredService<IAdminBindingStore>());
            Assert.IsType<D365InviteWebhookScopeResolver>(scope.ServiceProvider.GetRequiredService<IInviteWebhookScopeResolver>());
            Assert.IsType<D365InviteCodeService>(scope.ServiceProvider.GetRequiredService<IInviteCodeService>());
            Assert.IsType<D365RegistrationReviewSelectionStore>(scope.ServiceProvider.GetRequiredService<IRegistrationReviewSelectionStore>());
            Assert.IsType<D365RegistrationReviewDecisionStore>(scope.ServiceProvider.GetRequiredService<IRegistrationReviewDecisionStore>());
            Assert.IsType<MenuSetService>(scope.ServiceProvider.GetRequiredService<IMenuSetService>());
            var invitePurposeHandlers = scope.ServiceProvider
                .GetServices<SpeechMessageProducts.GoodShepherd.Core.Invites.IInvitePurposeHandler>().ToArray();
            Assert.Equal(3, invitePurposeHandlers.Length);
            Assert.Single(invitePurposeHandlers.OfType<AdminInvitePurposeHandler>());
            Assert.Single(invitePurposeHandlers.OfType<MemberInvitePurposeHandler>());
            Assert.Single(invitePurposeHandlers.OfType<ProxyRegistrationPurposeHandler>());
            Assert.Single(scope.ServiceProvider.GetServices<IChurchMessageHandler>()
                .OfType<InviteRedeemTextHandler>());
            Assert.Contains(MenuSetService.HandlerName, scope.ServiceProvider.GetServices<IScheduledJobHandler>()
                .Select(handler => handler.Name));
            Assert.IsType<D365OfferingCategories>(scope.ServiceProvider.GetRequiredService<IOfferingCategories>());
            Assert.IsType<D365OfferingCategories>(scope.ServiceProvider.GetRequiredService<IOfferingCategories>());
            var offeringAuthority = Assert.IsType<D365OfferingAuthorityStore>(
                scope.ServiceProvider.GetRequiredService<SpeechMessageProducts.GoodShepherd.Core.OfferingPayments.IOfferingAuthorityStore>());
            Assert.Same(offeringAuthority, scope.ServiceProvider.GetRequiredService<IOfferingCurrentDraft>());
            Assert.Same(offeringAuthority, scope.ServiceProvider.GetRequiredService<IOfferingCashDrafts>());
            Assert.Same(offeringAuthority, scope.ServiceProvider.GetRequiredService<IOfferingCallbackOrderLookup>());
            var venueStore = Assert.IsType<D365VenueBookingStore>(
                scope.ServiceProvider.GetRequiredService<IVenueBookingStore>());
            Assert.Same(venueStore, scope.ServiceProvider.GetRequiredService<IVenueAvailabilityReader>());
            Assert.IsType<D365BillingAuthority>(scope.ServiceProvider.GetRequiredService<IBillingAuthority>());
            Assert.IsType<BillingCycleService>(scope.ServiceProvider.GetRequiredService<BillingCycleService>());
            Assert.IsType<ChargeService>(scope.ServiceProvider.GetRequiredService<ChargeService>());
            Assert.IsType<PaymentAttemptService>(scope.ServiceProvider.GetRequiredService<PaymentAttemptService>());
            Assert.IsType<BillingTimelineJobs>(scope.ServiceProvider.GetRequiredService<BillingTimelineJobs>());
            Assert.IsType<D365BillingAuthority>(scope.ServiceProvider.GetRequiredService<IBillingTimelineJobStore>());
            var billingHandlers = scope.ServiceProvider.GetServices<IScheduledJobHandler>().Select(handler => handler.Name).ToArray();
            Assert.Contains(BillingTimelineJobHosting.RecoveryHandlerName, billingHandlers);
            Assert.Contains(BillingTimelineJobHosting.ExecutionHandlerName, billingHandlers);
            Assert.IsType<BillingCallbackHandler>(scope.ServiceProvider.GetRequiredService<BillingCallbackHandler>());
            Assert.IsType<BillingPaidEventPublisher>(scope.ServiceProvider.GetRequiredService<IBillingEvents>());
            Assert.IsType<D365BillingAuthority>(scope.ServiceProvider.GetRequiredService<IBillingPaidEventOutbox>());
            Assert.IsType<D365BillingOrderQuery>(scope.ServiceProvider.GetRequiredService<IBillingOrderQuery>());
            Assert.IsType<D365BillingReadStore>(scope.ServiceProvider.GetRequiredService<IBillingReadStore>());
            Assert.IsType<D365VirtualAccountBilling>(scope.ServiceProvider.GetRequiredService<IVirtualAccountBilling>());
            Assert.IsType<D365BillingContactAdministration>(
                scope.ServiceProvider.GetRequiredService<IBillingContactAdministration>());
            var leaveEntryOptions = Assert.IsType<D365LeaveEntryOptions>(
                scope.ServiceProvider.GetRequiredService<D365LeaveEntryOptions>());
            Assert.Same(leaveEntryOptions, scope.ServiceProvider.GetRequiredService<ILeaveEntryOptions>());
            Assert.IsType<LeaveApprovalHandler>(scope.ServiceProvider.GetRequiredService<LeaveApprovalHandler>());
            Assert.IsAssignableFrom<IApprovalTypedEventDispatcher>(
                scope.ServiceProvider.GetRequiredService<IApprovalTypedEventDispatcher>());
            Assert.IsType<D365BillingD1RecipientAuthority>(
                scope.ServiceProvider.GetRequiredService<IBillingD1RecipientAuthority>());
            Assert.IsType<BillingD1NotificationDispatcher>(
                scope.ServiceProvider.GetRequiredService<BillingD1NotificationDispatcher>());
            var leaveAuthority = Assert.IsType<D365LeaveAuthority>(
                scope.ServiceProvider.GetRequiredService<ILeaveAuthority>());
            Assert.Same(leaveAuthority, scope.ServiceProvider.GetRequiredService<ILeaveAttachmentGrantSource>());
            Assert.Same(leaveAuthority, scope.ServiceProvider.GetRequiredService<ILeaveAttachmentUpload>());
            Assert.Same(leaveAuthority, scope.ServiceProvider.GetRequiredService<ILeaveAttachmentRetentionStore>());

            var endpoint = Assert.Single(((IEndpointRouteBuilder)app).DataSources
                .SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
                .Where(candidate => candidate.RoutePattern.RawText == "/api/courses"));
            var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            context.Request.Method = HttpMethods.Get;
            context.Request.Path = "/api/courses";
            context.Response.Body = new MemoryStream();
            await endpoint.RequestDelegate!(context);
            Assert.True(context.Response.StatusCode is StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden,
                $"The anonymous course endpoint returned {context.Response.StatusCode}, expected authorization rejection rather than 503.");

            var adminEndpoint = Assert.Single(((IEndpointRouteBuilder)app).DataSources
                .SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
                .Where(candidate => candidate.RoutePattern.RawText == "/api/onboarding/admin-invite/operation"));
            var adminContext = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            adminContext.Request.Method = HttpMethods.Get;
            adminContext.Request.Path = "/api/onboarding/admin-invite/operation";
            adminContext.Response.Body = new MemoryStream();
            await adminEndpoint.RequestDelegate!(adminContext);
            Assert.True(adminContext.Response.StatusCode is StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden,
                $"The anonymous admin invite endpoint returned {adminContext.Response.StatusCode}, expected authorization rejection rather than 503.");

            var offeringEndpoint = Assert.Single(((IEndpointRouteBuilder)app).DataSources
                .SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
                .Where(candidate => candidate.RoutePattern.RawText == "/api/offerings/categories"));
            var offeringContext = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            offeringContext.Request.Method = HttpMethods.Get;
            offeringContext.Request.Path = "/api/offerings/categories";
            offeringContext.Response.Body = new MemoryStream();
            await offeringEndpoint.RequestDelegate!(offeringContext);
            Assert.True(offeringContext.Response.StatusCode is StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden,
                $"The anonymous offering categories endpoint returned {offeringContext.Response.StatusCode}, expected authorization rejection rather than 503.");

            var callbackEndpoint = Assert.Single(((IEndpointRouteBuilder)app).DataSources
                .SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
                .Where(candidate => candidate.RoutePattern.RawText == OfferingPaymentCallback.Route));
            var callbackContext = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            callbackContext.Request.Method = HttpMethods.Post;
            callbackContext.Request.Path = OfferingPaymentCallback.Route;
            callbackContext.Response.Body = new MemoryStream();
            await callbackEndpoint.RequestDelegate!(callbackContext);
            Assert.Equal(StatusCodes.Status403Forbidden, callbackContext.Response.StatusCode);

            var venueEndpoint = Assert.Single(((IEndpointRouteBuilder)app).DataSources
                .SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
                .Where(candidate => candidate.RoutePattern.RawText == "/api/venues/resources"));
            var venueContext = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            venueContext.Request.Method = HttpMethods.Get;
            venueContext.Request.Path = "/api/venues/resources";
            venueContext.Response.Body = new MemoryStream();
            await venueEndpoint.RequestDelegate!(venueContext);
            Assert.True(venueContext.Response.StatusCode is StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden,
                $"The anonymous venue resources endpoint returned {venueContext.Response.StatusCode}, expected authorization rejection rather than 503.");

            var billingEndpoint = Assert.Single(((IEndpointRouteBuilder)app).DataSources
                .SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
                .Where(candidate => candidate.RoutePattern.RawText == "/api/billing/current"));
            var billingContext = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            billingContext.Request.Method = HttpMethods.Get;
            billingContext.Request.Path = "/api/billing/current";
            billingContext.Response.Body = new MemoryStream();
            await billingEndpoint.RequestDelegate!(billingContext);
            Assert.True(billingContext.Response.StatusCode is StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden,
                $"The anonymous billing endpoint returned {billingContext.Response.StatusCode}, expected authorization rejection rather than 503.");

            var leaveOptionsEndpoint = Assert.Single(((IEndpointRouteBuilder)app).DataSources
                .SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
                .Where(candidate => candidate.RoutePattern.RawText == "/api/leave/options"));
            var leaveOptionsContext = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            leaveOptionsContext.Request.Method = HttpMethods.Get;
            leaveOptionsContext.Request.Path = "/api/leave/options";
            leaveOptionsContext.Response.Body = new MemoryStream();
            await leaveOptionsEndpoint.RequestDelegate!(leaveOptionsContext);
            Assert.True(leaveOptionsContext.Response.StatusCode is StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden,
                $"The anonymous leave options endpoint returned {leaveOptionsContext.Response.StatusCode}, expected authorization rejection rather than 503.");
        }
        finally
        {
            await app.DisposeAsync();
        }
    }

    /// <summary>使用已啟動的產品 Kestrel fixture 驗證線 A 受保護入口在匿名請求時不回 503。</summary>
    [Fact]
    public async Task LaneAProtectedRoutes_AnonymousRequestsAreRejectedBeforeUnavailableServices()
    {
        var requests = new (string Path, HttpMethod Method)[]
        {
            ("/api/courses", HttpMethod.Get),
            ("/api/onboarding/admin-invite/operation", HttpMethod.Get),
            ("/api/offerings/categories", HttpMethod.Get),
            ("/api/venues/resources", HttpMethod.Get),
            ("/api/billing/current", HttpMethod.Get),
            ("/api/lifecycle/stop-trial", HttpMethod.Post)
        };

        foreach (var (path, method) in requests)
        {
            using var request = new HttpRequestMessage(method, path);
            if (method == HttpMethod.Post)
                request.Content = new StringContent(string.Empty);
            using var response = await host.SendAsync(request);

            Assert.True(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden,
                $"The anonymous {method} {path} endpoint returned {(int)response.StatusCode}, expected authorization rejection rather than 503.");
        }

        Assert.Equal(0, host.ActiveLeases);
        Assert.Equal(0, host.PushCalls);
    }

    /// <summary>重複呼叫 AddLaneA 在註冊階段拒絕，避免 dispatcher 被包成自身 fallback。</summary>
    [Fact]
    public void Composition_AddLaneAOnlyOnce()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
        var resolver = new Mock<IWebhookChannelSecretResolver>(MockBehavior.Strict);
        resolver.SetupGet(value => value.ConfiguredChannelIds).Returns(Array.Empty<string>());
        resolver.Setup(value => value.ValidateConfiguration());
        builder.Services.AddSingleton(resolver.Object);
        try
        {
            GoodShepherd2LaneComposition.AddLaneA(builder);

            Assert.Throws<InvalidOperationException>(() => GoodShepherd2LaneComposition.AddLaneA(builder));
            Assert.Single(builder.Services.Where(descriptor => descriptor.ServiceType == typeof(ChurchMessageDispatchStartupValidator)));
        }
        finally { ((IDisposable)builder.Configuration).Dispose(); }
    }

    /// <summary>線別 JSON 只補既有部署值，且以確定字串展開巢狀物件、陣列及 nullable 值。</summary>
    [Fact]
    public void LaneConfigurationDefaults_LoadsNestedAndArrayValues_WithoutOverwriting()
    {
        var root = Path.Combine(Path.GetTempPath(), "gs2-lane-config-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        using var configuration = new ConfigurationManager();
        configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Existing"] = "deployment" });
        try
        {
            File.WriteAllText(Path.Combine(root, "appsettings.GS2LaneA.json"), """{"Existing":"file","Nested":{"Enabled":true},"Nothing":null}""");
            File.WriteAllText(Path.Combine(root, "appsettings.GS2LaneB.json"), """{"Items":["one","two"]}""");
            File.WriteAllText(Path.Combine(root, "appsettings.GS2LaneC.json"), """{"Override":"default"}""");
            configuration["Override"] = "deployment";

            Program.AddLaneConfigurationDefaults(configuration, root);

            Assert.Equal("deployment", configuration["Existing"]);
            Assert.Equal("true", configuration["Nested:Enabled"]);
            Assert.Equal("one", configuration["Items:0"]);
            Assert.Equal("two", configuration["Items:1"]);
            Assert.Null(configuration["Nothing"]);
            Assert.Equal("deployment", configuration["Override"]);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    /// <summary>根節點必須是物件且 key 不可含冒號；故障注入後 parser 明確拒絕，不留下部分失敗假值。</summary>
    [Theory]
    [InlineData("[1]")]
    [InlineData("{\"bad:key\":\"value\"}")]
    public void LaneConfigurationDefaults_InvalidStructure_FailsClosed(string json)
    {
        var root = Path.Combine(Path.GetTempPath(), "gs2-lane-config-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        using var configuration = new ConfigurationManager();
        try
        {
            File.WriteAllText(Path.Combine(root, "appsettings.GS2LaneA.json"), json);
            File.WriteAllText(Path.Combine(root, "appsettings.GS2LaneB.json"), "{}");
            File.WriteAllText(Path.Combine(root, "appsettings.GS2LaneC.json"), "{}");

            Assert.Throws<InvalidDataException>(() => Program.AddLaneConfigurationDefaults(configuration, root));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    /// <summary>指定目錄缺少任一必要線別檔時啟動設定載入失敗，且測試會清除本案暫存目錄。</summary>
    [Fact]
    public void LaneConfigurationDefaults_MissingRequiredFile_FailsClosed()
    {
        var root = Path.Combine(Path.GetTempPath(), "gs2-lane-config-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        using var configuration = new ConfigurationManager();
        try
        {
            Assert.Throws<FileNotFoundException>(() => Program.AddLaneConfigurationDefaults(configuration, root));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    /// <summary>真正 Program 只新增六個 lane 入口與三個必載設定點；不允許功能散落至 Program。</summary>
    [Fact]
    public void Composition_ProgramCsHasOnlyLaneEntryPoints()
    {
        var source = File.ReadAllText(FindProgramPath());
        var addedCalls = Regex.Count(source,
            @"(?:GoodShepherd2LaneComposition|LaneBComposition|LaneCComposition)\.(?:Add|Map)Lane[ABC]\s*\(");
        Assert.Equal(6, addedCalls);
        Assert.Contains("JsonDocument.Parse(stream", source, StringComparison.Ordinal);
        Assert.Contains("configuration[prefix] is null", source, StringComparison.Ordinal);
        foreach (var lane in new[] { "A", "B", "C" })
        {
            Assert.Contains($"appsettings.GS2Lane{lane}.json", source, StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(AppContext.BaseDirectory, $"appsettings.GS2Lane{lane}.json")));
        }
    }

    /// <summary>精確列出所有 API endpoint 並套用唯一匿名白名單；白名單外任何 endpoint 不可匿名成功。</summary>
    [Fact]
    public async Task Routes_Unauthenticated_401Or403()
    {
        var routeEndpoints = host.Endpoints.OfType<RouteEndpoint>().ToArray();
        var apiEndpoints = routeEndpoints
            .Select(endpoint => (Endpoint: endpoint, Paths: ApiPaths(endpoint.RoutePattern.RawText).ToArray()))
            .Where(item => item.Paths.Length > 0)
            .ToArray();
        Assert.All(apiEndpoints, item => Assert.NotNull(item.Endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()));
        var apiCalls = apiEndpoints
            .SelectMany(item => item.Paths.SelectMany(path => item.Endpoint.Metadata
                .GetMetadata<IHttpMethodMetadata>()!.HttpMethods.Select(method => (Path: path, Method: method))))
            .Distinct()
            .OrderBy(call => call.Path, StringComparer.Ordinal)
            .ThenBy(call => call.Method, StringComparer.Ordinal)
            .ToArray();
        var endpoints = apiCalls
            .Select(call => call.Path)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.True(endpoints.Length > 0, string.Join(Environment.NewLine, host.Endpoints.Select(endpoint =>
            (endpoint as RouteEndpoint)?.RoutePattern.RawText ?? endpoint.DisplayName ?? endpoint.GetType().Name)));

        var discoveredPublic = endpoints.Where(path =>
            GoodShepherd2LaneComposition.AnonymousApiRoutes.ContainsKey(path)).ToArray();
        Assert.Equal(4, discoveredPublic.Length);
        Assert.Equal(GoodShepherd2LaneComposition.AnonymousApiRoutes.Keys.Order(StringComparer.Ordinal), discoveredPublic);
        Assert.Equal(discoveredPublic, GoodShepherd2LaneComposition.AnonymousApiRoutes.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(MiddlewareApiRoutes.Select(route => route.Path).Order(StringComparer.Ordinal),
            DiscoverMiddlewareApiRoutes());
        var publicEndpoint = Assert.Single(host.Endpoints.OfType<RouteEndpoint>()
            .Where(endpoint => ApiPaths(endpoint.RoutePattern.RawText).Contains("/api/liff/config", StringComparer.Ordinal)));
        var publicMethods = Assert.IsAssignableFrom<IHttpMethodMetadata>(publicEndpoint.Metadata.GetMetadata<IHttpMethodMetadata>());
        Assert.Equal(AnonymousMethods, publicMethods.HttpMethods);

        foreach (var (path, method) in apiCalls.Where(call =>
            !GoodShepherd2LaneComposition.AnonymousApiRoutes.TryGetValue(call.Path, out var methods) ||
            !methods.Contains(call.Method, StringComparer.Ordinal)))
        {
            using var request = new HttpRequestMessage(new HttpMethod(method), path);
            using var response = await host.SendAsync(request);
            Assert.True(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden,
                $"Protected API route {method} {path} returned {(int)response.StatusCode}.");
        }

        foreach (var (path, methods) in GoodShepherd2LaneComposition.AnonymousApiRoutes)
        {
            Assert.Equal(path == "/api/liff/config" ? "GET" : "POST", Assert.Single(methods));
            Assert.Equal(methods, apiCalls.Where(call => call.Path == path).Select(call => call.Method));
        }

        using var courseReturn = await host.SendAsync(new HttpRequestMessage(HttpMethod.Post,
            global::SpeechMessageProducts.GoodShepherd2.Web.Courses.CoursePaymentCallbackHosting.ReturnEndpoint));
        Assert.Equal(HttpStatusCode.Forbidden, courseReturn.StatusCode);

        using var offeringReturn = await host.SendAsync(new HttpRequestMessage(HttpMethod.Post,
            OfferingPaymentCallback.Route));
        Assert.Equal(HttpStatusCode.Forbidden, offeringReturn.StatusCode);

        foreach (var (path, method) in MiddlewareApiRoutes)
        {
            using var request = new HttpRequestMessage(method, path);
            using var response = await host.SendAsync(request);
            Assert.True(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden,
                $"Protected API route {method} {path} returned {(int)response.StatusCode}.");
        }
    }

    /// <summary>公開設定端點只能 GET；實際寫入動詞必須由路由方法約束拒絕。</summary>
    [Fact]
    public async Task Routes_PublicAnonymousConfiguration_RejectsWriteVerbs()
    {
        foreach (var method in new[] { HttpMethod.Post, HttpMethod.Put, HttpMethod.Delete })
        {
            using var request = new HttpRequestMessage(method, "/api/liff/config");
            using var response = await host.SendAsync(request);
            Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        }
    }

    /// <summary>公開設定僅匿名 GET；不得新增寫入 verb，JSON 只含兩個非秘密部署值。</summary>
    [Fact]
    public async Task Routes_PublicAnonymousConfiguration_IsReadOnlyAndContainsNoPrivateData()
    {
        using var response = await host.GetAsync("/api/liff/config");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(PublicConfigProperties.Order(StringComparer.Ordinal), body.RootElement.EnumerateObject()
            .Select(property => property.Name).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("synthetic-liff-id", body.RootElement.GetProperty("liffId").GetString());
        Assert.Equal("synthetic-speechmessage-liff-id", body.RootElement.GetProperty("speechMessageLiffId").GetString());
        Assert.True(body.RootElement.GetProperty("isDevelopment").GetBoolean());
        Assert.DoesNotContain("synthetic-password", body.RootElement.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("synthetic-t00-access-token", body.RootElement.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain(GoodShepherd2TestHost.ChurchA.ToString("D"), body.RootElement.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain(GoodShepherd2TestHost.ChurchB.ToString("D"), body.RootElement.GetRawText(), StringComparison.Ordinal);
    }

    /// <summary>規劃書 A0 的四個固定資訊目的地必須由完整產品 Host 提供，且各頁返回申請入口。</summary>
    [Theory]
    [InlineData("pricing", "方案與費用")]
    [InlineData("trial-help", "試用說明")]
    [InlineData("faq", "常見問題")]
    [InlineData("contact", "聯絡我們")]
    public async Task Liff_A0InformationDestinations_AreAvailable(string route, string heading)
    {
        using var response = await host.GetAsync($"/liff/{route}/index.html");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains(heading, html, StringComparison.Ordinal);
        Assert.Contains("href=\"../apply/\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("http://", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("https://", html, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>LIFF 身分由假官方 verifier 的 server-owned subject 推導教會；A 不得讀取 B ping，B 可讀自己的。</summary>
    [Fact]
    public async Task TenantIsolation_LiffIdentity_DistinctConcurrentAB()
    {
        var outcomes = await Task.WhenAll(
            CheckTenantAsync("synthetic-token-a", GoodShepherd2TestHost.ChurchA, GoodShepherd2TestHost.ChurchB),
            CheckTenantAsync("synthetic-token-b", GoodShepherd2TestHost.ChurchB, GoodShepherd2TestHost.ChurchA));

        Assert.Equal(GoodShepherd2TestHost.ChurchA, outcomes[0].ActorTenant);
        Assert.Equal(HttpStatusCode.Forbidden, outcomes[0].ForeignTenantStatus);
        Assert.Equal(HttpStatusCode.OK, outcomes[0].OwnTenantStatus);
        Assert.Equal(GoodShepherd2TestHost.ChurchB, outcomes[1].ActorTenant);
        Assert.Equal(HttpStatusCode.Forbidden, outcomes[1].ForeignTenantStatus);
        Assert.Equal(HttpStatusCode.OK, outcomes[1].OwnTenantStatus);
    }

    /// <summary>dispatcher 啟動規則將相同、相交及互為前綴衝突拒絕於任何事件處理之前。</summary>
    [Theory]
    [InlineData("ap=", "ap=")]
    [InlineData("ap=", "ap=approve")]
    [InlineData("ap=approve", "ap=")]
    public void Dispatcher_TwoHandlersSamePrefix_FailsAtStartup(string first, string second)
    {
        var handlers = new IChurchMessageHandler[] { new ProbeHandler("first", [first]), new ProbeHandler("second", [second]) };
        Assert.Throws<InvalidOperationException>(() => ChurchMessageDispatcherRules.ValidateHandlerSet(handlers));
    }

    /// <summary>相同名稱及空白前綴均 fail closed，錯誤輸入不能等到收到外部事件才被發現。</summary>
    [Fact]
    public void Dispatcher_InvalidDeclarations_FailClosed()
    {
        Assert.Throws<InvalidOperationException>(() => ChurchMessageDispatcherRules.ValidateHandlerSet(
            [new ProbeHandler("same", []), new ProbeHandler("same", [])]));
        Assert.Throws<InvalidOperationException>(() => ChurchMessageDispatcherRules.ValidateHandlerSet(
            [new ProbeHandler("empty-prefix", [""])]));
    }

    /// <summary>任何 lane 宣告與 F9 保留前綴重疊時，在 Host 啟動檢查階段拒絕。</summary>
    [Fact]
    public void Dispatcher_F9ReservedPrefix_FailsAtStartup()
    {
        var handler = new ProbeHandler("approval-collision", ["ap="]);

        Assert.Throws<InvalidOperationException>(() => ChurchMessageDispatcherRules.ValidateHandlerSet(
            [handler], [GoodShepherd2LaneComposition.F9ApprovalPostbackPrefix]));
    }

    /// <summary>兩個同優先序 handler 同時匹配時 fail closed，不讓排序名稱任意選擇業務結果。</summary>
    [Fact]
    public async Task Dispatcher_EqualPriorityRuntimeMatch_FailsClosed()
    {
        var first = new ProbeHandler("first", [], priority: 1, canHandle: true);
        var second = new ProbeHandler("second", [], priority: 1, canHandle: true);
        var dispatcher = new ChurchMessageDispatcher([first, second], []);
        using var document = JsonDocument.Parse("""{"webhookEventId":"synthetic-conflict","type":"message"}""");

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await dispatcher.HandleAsync(new WebhookEnvelope("2012804957", document.RootElement), CancellationToken.None));

        Assert.Equal(0, first.Calls);
        Assert.Equal(0, second.Calls);
    }

    /// <summary>無 lane handler 匹配時恰好委派既有 native fallback，維持 F9 postback 處理入口。</summary>
    [Fact]
    public async Task Dispatcher_NoMatch_DelegatesNativeFallback()
    {
        var lane = new ProbeHandler("unmatched", ["admin="]);
        var fallback = new ProbeFallback();
        var dispatcher = new ChurchMessageDispatcher([lane], [fallback]);
        using var document = JsonDocument.Parse("""{"webhookEventId":"synthetic-fallback","type":"postback"}""");

        await dispatcher.HandleAsync(new WebhookEnvelope("2012804957", document.RootElement), CancellationToken.None);

        Assert.Equal(0, lane.Calls);
        Assert.Equal(1, fallback.Calls);
    }

    /// <summary>即使 lane CanHandle 過寬，F9 保留 ap= postback 仍固定委派原審核 fallback。</summary>
    [Fact]
    public async Task Dispatcher_F9ReservedPostback_BypassesBroadLaneHandler()
    {
        var lane = new ProbeHandler("broad", ["other="], canHandle: true);
        var fallback = new ProbeFallback();
        var dispatcher = new ChurchMessageDispatcher([lane], [fallback]);
        using var document = JsonDocument.Parse("""{"webhookEventId":"synthetic-approval","type":"postback","postback":{"data":"ap=00000000000000000000000000000000&t=x&d=approve"}}""");

        await dispatcher.HandleAsync(new WebhookEnvelope("2012804957", document.RootElement), CancellationToken.None);

        Assert.Equal(0, lane.Calls);
        Assert.Equal(1, fallback.Calls);
    }

    /// <summary>native wrapper 只清理由自身建立的 handler，借用的 instance 仍由原 owner 管理。</summary>
    [Fact]
    public async Task Dispatcher_FallbackDispose_RespectsHandlerOwnership()
    {
        var ownedHandler = new DisposableEnvelopeHandler();
        var ownedFallback = new LaneWebhookEnvelopeFallbackHandler(ownedHandler, ownsHandler: true);
        await ownedFallback.DisposeAsync();
        ownedFallback.Dispose();
        Assert.Equal(1, ownedHandler.DisposeCalls);

        var borrowedHandler = new DisposableEnvelopeHandler();
        var borrowedFallback = new LaneWebhookEnvelopeFallbackHandler(borrowedHandler, ownsHandler: false);
        await borrowedFallback.DisposeAsync();
        borrowedFallback.Dispose();
        Assert.Equal(0, borrowedHandler.DisposeCalls);
    }

    /// <summary>沒有 lane match 與 native fallback 時不執行任何 handler，亦沒有 push/reply 接點。</summary>
    [Fact]
    public async Task Dispatcher_NoHandler_NoReply()
    {
        var lane = new ProbeHandler("unmatched", ["admin="]);
        var dispatcher = new ChurchMessageDispatcher([lane], []);
        using var document = JsonDocument.Parse("""{"webhookEventId":"synthetic-unmatched","type":"message"}""");

        await dispatcher.HandleAsync(new WebhookEnvelope("2012804957", document.RootElement), CancellationToken.None);

        Assert.Equal(0, lane.Calls);
    }

    /// <summary>未知事件由真正 bounded queue 的單事件 scope 消費；push 保持零且 queue slot／租約回到基線。</summary>
    [Fact]
    public async Task Dispatcher_UnknownQueuedEvent_NoReply_NoPush_ResourcesReturnToBaseline()
    {
        using var document = JsonDocument.Parse("""{"webhookEventId":"synthetic-unknown","type":"message","replyToken":"synthetic-reply"}""");
        var committed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var registration = new Mock<IWebhookEventRegistration>(MockBehavior.Strict);
        registration.Setup(item => item.CommitAsync(It.IsAny<CancellationToken>()))
            .Returns(() => { committed.TrySetResult(); return ValueTask.CompletedTask; });
        registration.Setup(item => item.DisposeAsync()).Returns(ValueTask.CompletedTask);

        Assert.True(await host.Queue.TryEnqueueAsync(
            new WebhookEnvelope("2012804957", document.RootElement), registration.Object, CancellationToken.None));
        await committed.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await WaitForQueueDrainAsync(host.Meters, TimeSpan.FromSeconds(5));
        await registration.Object.DisposeAsync();

        Assert.Equal(0, host.PushCalls);
        Assert.Equal(0, host.Meters.GetSnapshot().WebhookQueueDepth);
        Assert.Equal(host.LeaseAcquires, host.LeaseReleases);
    }

    /// <summary>最高優先序只呼叫一次；低優先序同樣可匹配但不會平行執行或重複回覆。</summary>
    [Fact]
    public async Task Dispatcher_OverlappingCandidates_InvokesOnlyHighestPriority()
    {
        var low = new ProbeHandler("low", [], priority: 1, canHandle: true);
        var high = new ProbeHandler("high", [], priority: 2, canHandle: true);
        var dispatcher = new ChurchMessageDispatcher([low, high], []);
        using var document = JsonDocument.Parse("""{"webhookEventId":"synthetic-match","type":"message"}""");

        await dispatcher.HandleAsync(new WebhookEnvelope("2012804957", document.RootElement), CancellationToken.None);

        Assert.Equal(0, low.Calls);
        Assert.Equal(1, high.Calls);
    }

    /// <summary>未知 `/api/` 路徑沒有 fallback handler，真實 F6 branch 與 lane map 仍回 404。</summary>
    [Fact]
    public async Task Routes_Unimplemented_404()
    {
        using var response = await host.GetAsync("/api/gs2/unimplemented");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>以有效的合成 GUID 及年度展開受保護端點路由，確保匿名測試命中 handler 再檢查拒絕結果。</summary>
    private static IEnumerable<string> ApiPaths(string? rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText)) yield break;
        rawText = Regex.Replace(rawText, @"\{[A-Za-z][A-Za-z0-9_]*:guid\}",
            GoodShepherd2TestHost.ChurchA.ToString("D"), RegexOptions.CultureInvariant);
        rawText = Regex.Replace(rawText, @"\{[A-Za-z][A-Za-z0-9_]*:int\}", "2026", RegexOptions.CultureInvariant);
        if (rawText.StartsWith("/api/", StringComparison.Ordinal))
        {
            yield return rawText;
            yield break;
        }
        if (rawText.StartsWith("/health/", StringComparison.Ordinal)) yield break;
        yield return "/api/liff" + rawText;
    }

    /// <summary>掃描自行維護 C# 的精確 API middleware route literal，防止新增 MapWhen API 漏列於匿名路由測試。</summary>
    private static string[] DiscoverMiddlewareApiRoutes()
    {
        var webRoot = Path.GetDirectoryName(FindProgramPath())!;
        var pattern = new Regex("Request\\.Path\\.Equals\\(\\s*\\\"(?<path>/api/[^\\\"]+)\\\"", RegexOptions.CultureInvariant);
        return Directory.EnumerateFiles(webRoot, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) &&
                !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .SelectMany(path => pattern.Matches(File.ReadAllText(path)).Select(match => match.Groups["path"].Value))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>以兩個 request-owned bearer 確認 actor scope 並比較 own／foreign ping 回應。</summary>
    private async Task<(Guid ActorTenant, HttpStatusCode OwnTenantStatus, HttpStatusCode ForeignTenantStatus)> CheckTenantAsync(
        string token, Guid ownTenant, Guid foreignTenant)
    {
        using var identityResponse = await host.GetAsync("/api/liff/whoami", bearer: true, token);
        Assert.Equal(HttpStatusCode.OK, identityResponse.StatusCode);
        using var actorBody = JsonDocument.Parse(await identityResponse.Content.ReadAsStringAsync());
        var actorTenant = actorBody.RootElement.GetProperty("tenantId").GetGuid();
        Assert.DoesNotContain("synthetic-token", actorBody.RootElement.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain(foreignTenant.ToString("D"), actorBody.RootElement.GetRawText(), StringComparison.Ordinal);

        using var own = await host.GetAsync($"/api/liff/tenant/{ownTenant:D}/ping", bearer: true, token);
        using var foreign = await host.GetAsync($"/api/liff/tenant/{foreignTenant:D}/ping", bearer: true, token);
        Assert.True(own.StatusCode == HttpStatusCode.OK,
            $"Own-tenant ping returned {(int)own.StatusCode}: {await own.Content.ReadAsStringAsync()}");
        return (actorTenant, own.StatusCode, foreign.StatusCode);
    }

    /// <summary>只在本測試向上尋找方案根，不搜尋其他工作樹或可執行位置。</summary>
    private static string FindProgramPath()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "SpeechMessage.sln")) ||
                File.Exists(Path.Combine(directory.FullName, "SpeechMessageProducts.sln")))
                return Path.Combine(directory.FullName, "SpeechMessageProducts.GoodShepherd2.Web", "Program.cs");
        throw new DirectoryNotFoundException("The GoodShepherd2 solution root was not found.");
    }

    /// <summary>只計算精確 method invocation，避免 substring 把註解或同名其他方法視為 Program 接線。</summary>
    private static int Count(string source, string method) => Regex.Count(source,
        $@"\.{Regex.Escape(method)}\s*\(");

    /// <summary>有界觀察正式 queue meter，避免以固定長睡眠或遺棄事件 task 冒稱已排空。</summary>
    private static async Task WaitForQueueDrainAsync(HostingMeters meters, TimeSpan timeout)
    {
        using var deadline = new CancellationTokenSource(timeout);
        while (meters.GetSnapshot().WebhookQueueDepth != 0)
        {
            deadline.Token.ThrowIfCancellationRequested();
            await Task.Delay(TimeSpan.FromMilliseconds(10), deadline.Token);
        }
    }

    /// <summary>無 Webhook 呼叫時只作次數追蹤，不保存事件或租戶資料。</summary>
    private sealed class ProbeHandler(string name, IReadOnlyCollection<string> prefixes,
        int priority = 0, bool canHandle = false) : IChurchMessageHandler
    {
        /// <summary>當案固定名稱。</summary>
        public string Name => name;
        /// <summary>當案固定排序。</summary>
        public int Priority => priority;
        /// <summary>合成路由描述。</summary>
        public IReadOnlyCollection<string> PostbackPrefixes => prefixes;
        /// <summary>合成匹配值。</summary>
        public int Calls { get; private set; }
        /// <summary>回傳合成匹配值，不解析或保留事件內容。</summary>
        public bool CanHandle(WebhookEnvelope envelope) => canHandle;
        /// <summary>只遞增當案計數並觀察 cancellation。</summary>
        public ValueTask HandleAsync(WebhookEnvelope envelope, CancellationToken cancellationToken)
        { cancellationToken.ThrowIfCancellationRequested(); Calls++; return ValueTask.CompletedTask; }
    }

    /// <summary>合成 native handler 用來驗證 no-match 分支沒有副作用。</summary>
    private sealed class ProbeFallback : ILaneWebhookEnvelopeFallbackHandler
    {
        /// <summary>當案呼叫數。</summary>
        public int Calls { get; private set; }
        /// <summary>只計數，不回覆或發送。</summary>
        public ValueTask HandleAsync(WebhookEnvelope envelope, CancellationToken cancellationToken)
        { cancellationToken.ThrowIfCancellationRequested(); Calls++; return ValueTask.CompletedTask; }
    }

    /// <summary>追蹤由 wrapper 擁有或借用的 synthetic envelope handler 清理次數。</summary>
    private sealed class DisposableEnvelopeHandler : IWebhookEnvelopeHandler, IDisposable
    {
        /// <summary>本案例實際釋放次數。</summary>
        public int DisposeCalls { get; private set; }
        /// <summary>合成 handler 無工作，只觀察 cancellation。</summary>
        public ValueTask HandleAsync(WebhookEnvelope envelope, CancellationToken cancellationToken)
        { cancellationToken.ThrowIfCancellationRequested(); return ValueTask.CompletedTask; }
        /// <summary>計數以證明 wrapper 依 owner 規則至多釋放一次。</summary>
        public void Dispose() => DisposeCalls++;
    }

    /// <summary>只供組合解析測試的 Host-local 名額閘門，不持有檔案或可變跨測試資源。</summary>
    private sealed class NoBankQueryCapacity : SpeechMessageProducts.GoodShepherd2.Web.Onboarding.IActivationBankQueryCapacity
    {
        /// <summary>本測試只解析 F10 相依性，任何若意外發生的銀行查詢都因零容量而拒絕。</summary>
        public IDisposable? TryAcquire() => null;
    }

}

/// <summary>Host lifecycle resource test runs alone in the shared F2Host collection because diagnostics owner is process-scoped.</summary>
[Collection("F2Host")]
public sealed class TestHostLifecycleTests
{
    /// <summary>每個真實 test host 停止後 Stopped token 已完成、SDK 租約回基線且動態 port 可立即重新綁定。</summary>
    [Fact]
    public async Task Resources_TestHostStop_ReleasesListenerAndHostedWork()
    {
        var owned = new GoodShepherd2TestHost();
        await owned.InitializeAsync();
        await owned.DisposeAsync();

        Assert.True(owned.HostStopped);
        Assert.True(owned.PortReleased);
        Assert.Equal(owned.LeaseAcquires, owned.LeaseReleases);
        Assert.Equal(0, owned.ActiveLeases);
        Assert.False(Directory.Exists(owned.ContentRootPath));
        await owned.DisposeAsync();
    }

    /// <summary>Program-backed Host 的 StartingAsync 驗證拒絕重複前綴，後續 hosted worker 不會開始。</summary>
    [Fact]
    public async Task Dispatcher_ConflictingHandlers_FailBeforeHostedWorkStarts()
    {
        var hostedWork = new ProbeHostedService();
        var conflictingHost = new GoodShepherd2TestHost(services =>
        {
            services.AddSingleton<IChurchMessageHandler>(new ProbeHandler("first"));
            services.AddSingleton<IChurchMessageHandler>(new ProbeHandler("second"));
            services.AddSingleton<IHostedService>(hostedWork);
        });

        var error = await Assert.ThrowsAnyAsync<Exception>(() => conflictingHost.InitializeAsync());

        Assert.Contains("Church handler prefixes", ExceptionMessages(error), StringComparison.Ordinal);
        Assert.Equal(0, hostedWork.StartCalls);
        Assert.False(conflictingHost.HostApplicationStarted);
        Assert.True(conflictingHost.HostStopped);
        Assert.False(Directory.Exists(conflictingHost.ContentRootPath));
        await conflictingHost.DisposeAsync();
    }

    /// <summary>串接啟動例外鏈供確定斷言使用，不輸出合成 request 或設定內容。</summary>
    private static string ExceptionMessages(Exception exception) => exception.Message + " " +
        (exception.InnerException is null ? string.Empty : ExceptionMessages(exception.InnerException));

    /// <summary>標記衝突 Host 是否進入一般 hosted service 啟動階段。</summary>
    private sealed class ProbeHostedService : IHostedService
    {
        /// <summary>StartAsync 呼叫次數。</summary>
        public int StartCalls { get; private set; }
        /// <summary>只記錄工作是否被 Host 啟動。</summary>
        public Task StartAsync(CancellationToken cancellationToken) { StartCalls++; return Task.CompletedTask; }
        /// <summary>沒有背景資源需要停止。</summary>
        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>兩個實例刻意使用相同 postback prefix 以故障注入 Host startup validator。</summary>
    private sealed class ProbeHandler(string name) : IChurchMessageHandler
    {
        /// <summary>固定合成識別字。</summary>
        public string Name => name;
        /// <summary>固定優先序。</summary>
        public int Priority => 0;
        /// <summary>衝突路由前綴。</summary>
        public IReadOnlyCollection<string> PostbackPrefixes => ["apply="];
        /// <summary>不處理任何 envelope，測試只驗證啟動。</summary>
        public bool CanHandle(WebhookEnvelope envelope) => false;
        /// <summary>若錯誤進入處理階段便失敗。</summary>
        public ValueTask HandleAsync(WebhookEnvelope envelope, CancellationToken cancellationToken) =>
            ValueTask.FromException(new InvalidOperationException("Unexpected startup conflict dispatch."));
    }
}
