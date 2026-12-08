/*
檔案整體說明
目的與定位：本檔是好牧人 2.0 線 A 的三線組合根，收攏線 A、B、C 的服務及 HTTP endpoint 入口，並擁有匿名 API 方法清單；不承載教會業務資料。
主要功能與流程：Program 先註冊共用服務及 F9，呼叫 AddLaneA 將既有審核 handler 保留為 scoped fallback，再以 ChurchMessageDispatcher 接管唯一 queue handler；AddSpeechMessageOaWebhook 在 F3 resolver 前加入固定 T00 secret 分派及 `/webhook/speechmessage` filter，數字 F3 Channel 仍委派原 Dataverse resolver。AddLaneB／C 委派各線模組。Host 建置後 Program 呼叫 MapLaneA／B／C。線 A 註冊受保護的啟用、管理員發碼、課程、奉獻、差勤、場地借用、本人帳務與試用取消／恢復端點。場地借用由當次原子保留交易核對各半小時格。差勤表單與附件缺權威服務時拒絕處理。奉獻只有唯讀類別來源可由固定 goodshepherd20 Dataverse manager 註冊；卡付原單、現金代登與核銷缺權威交易資料端時仍在 HTTP 邊界拒絕。課程透過 F6、F3 與 F8 保護；只有固定 goodshepherd20 組態且已註冊 Dataverse manager 時才註冊依教會 authority 讀取目錄的 D365 adapter，並由 F3 Channel authority 解析會員範圍。課程寫入與原單權威資料端仍未齊備時在 HTTP 邊界拒絕。F4 排程沿用固定組織與同一原報名業務鍵。課程 callback 獨立固定 POST `/api/QPayCard/CourseReturnUrl`，只接受 F10 解析及同原商戶單查詢結果，並受來源速率、跨程序查詢容量及每次查詢期限保護。全部工作線完成註冊後，在唯一容器建立前檢核權威 QR 及邀請／綁定資料層，齊備才接上首次邀請，具備綁定資料層才接管理員用途，並依部署組態以既有 F4 所有者註冊試用到期工作。匿名 API 白名單集中包含唯讀 GET `/api/liff/config`、C-045／CX-005 信用卡查證 POST 及課程信用卡 callback POST；測試列舉所有 EndpointDataSource `/api/` 路由並掃描明確的 API middleware path literal，核對固定方法與保護邊界。此清單範圍只含 `/api/`；簽章驗證的 `/webhook` 與公開唯讀 `/assets` 不屬 API 白名單。
輸入與輸出：輸入是 Program 建立並擁有的 WebApplicationBuilder、既有 F9 服務描述子及同一 Host 的 endpoint builder；輸出是固定 DI 註冊、Webhook handler 與 lane 路由接線。核驗 handler 依 Host 固定 T00 與簽章設定接入 dispatcher。固定 T00 須有 F9、簽章核驗、帳戶配發、宮格與 F5 才可組裝產品最終決定，提供明確注入的處理器時仍須驗證平台組態。首張卡須先有最終簽核入口，並使用固定組織的營運名單讀取及同一 F5 出口。端點白名單以不可變唯讀字典暴露給同組件測試，沒有執行期設定或呼叫端輸入。
使用邊界與維護：不得由 request 推導產品、Channel、Contact 或 Tenant。F9 fallback 與業務 handler 由每事件 queue scope 建立及釋放；啟動 validator 只建立暫存 scope 並立即 Dispose。本檔沒有共享使用者 state、背景 task、快取或長命連線。
失敗處理與驗證：重複／重疊 handler 前綴、名稱衝突及多個 fallback 在 Host 啟動時 fail closed；匿名清單之外的 API 不得匿名成功。CompositionTests 驗證 Program 固定入口、endpoint 清冊、F12 middleware 路由、404、公開設定資料及 Host 資源排空；這些離線合成測試不代表 LiveGS2。
*/
using System.Collections.ObjectModel;
using LineMessagingProcessor.AspNetCore.Webhooks.Queue;
using LineMessagingProcessor.Core;
using LineMessagingProcessor.Core.Gateway;
using LineMessagingProcessor.RichMenus;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using SpeechMessage.Approvals;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using SpeechMessageProducts.GoodShepherd.Core.Enrollment;
using SpeechMessageProducts.GoodShepherd2.Web.Approvals;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Members;
using SpeechMessageProducts.GoodShepherd2.Web.Startup;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessageProducts.GoodShepherd2.Web.Composition;

/// <summary>固定 GoodShepherd2 線 A 擴充入口；所有 lane 組裝均由 Program 呼叫一次。</summary>
internal static class GoodShepherd2LaneComposition
{
    /// <summary>F9 審核 postback 的固定保留前綴，線別 handler 不得申明重疊路由。</summary>
    internal const string F9ApprovalPostbackPrefix = "ap=";

    /// <summary>
    /// 集中列出匿名 API。公開 GET 只回非秘密 LIFF 設定；信用卡 POST 依 C-045／CX-005 查證，兩者不回傳私有資料。
    /// 新增匿名 API 前需有使用者決定；測試必須枚舉全部 `/api/` endpoints 並比對此清單。
    /// </summary>
    internal static IReadOnlyDictionary<string, IReadOnlyCollection<string>> AnonymousApiRoutes { get; } =
        new ReadOnlyDictionary<string, IReadOnlyCollection<string>>(
            new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.Ordinal)
            {
                ["/api/liff/config"] = Array.AsReadOnly(["GET"]),
                [ActivationCardReturn.Route] = Array.AsReadOnly(["POST"]),
                [Courses.CoursePaymentCallbackHosting.ReturnEndpoint] = Array.AsReadOnly(["POST"])
            });

    /// <summary>先保留 F9 原 handler，再註冊 queue 唯一 dispatcher 與無使用者資料的啟動 validator。</summary>
    /// <param name="builder">由 Program 唯一擁有、已完成共通與 F9 註冊的同一 Host builder。</param>
    public static void AddLaneA(WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (builder.Services.Any(descriptor => descriptor.ServiceType == typeof(ChurchMessageDispatchStartupValidator)))
            throw new InvalidOperationException("Lane A composition is already registered.");

        var originalHandlers = builder.Services
            .Where(descriptor => descriptor.ServiceType == typeof(IWebhookEnvelopeHandler)).ToArray();
        if (originalHandlers.Length > 1)
            throw new InvalidOperationException("Only one native webhook fallback handler is allowed.");
        builder.Services.RemoveAll<IWebhookEnvelopeHandler>();
        foreach (var descriptor in originalHandlers)
        {
            builder.Services.Add(new ServiceDescriptor(typeof(ILaneWebhookEnvelopeFallbackHandler),
                provider => new LaneWebhookEnvelopeFallbackHandler(CreateOriginalHandler(provider, descriptor),
                    ownsHandler: descriptor.ImplementationInstance is null),
                descriptor.Lifetime));
        }

        builder.Services.AddScoped<ChurchMessageDispatcher>();
        builder.Services.AddScoped<IWebhookEnvelopeHandler>(provider =>
            provider.GetRequiredService<ChurchMessageDispatcher>());
        builder.Services.AddSingleton<ChurchMessageDispatchStartupValidator>();
        builder.Services.AddSingleton<IHostedService>(provider =>
            provider.GetRequiredService<ChurchMessageDispatchStartupValidator>());
        ApplyEndpoints.Add(builder);
        ActivationEntry.Add(builder.Services);
        ActivationEndpoints.Add(builder);
        ActivationCardReturn.Add(builder);
        Webhooks.SpeechMessageOa.SpeechMessageOaWebhookEndpoint.AddSpeechMessageOaWebhook(builder);
        VerificationHosting.Add(builder);
        AddPlatformApprovalPostback(builder);
        TrialExpiryJob.Add(builder);
        var configuration = builder.Configuration;
        var contentRoot = builder.Environment.ContentRootPath;
        var webRoot = builder.Environment.WebRootPath;
        if (Guid.TryParseExact(configuration["Channels:OrganizationId"], "D", out var courseOrganization) &&
            courseOrganization == D365TenantApplicationAccountLookup.TestOrganizationId &&
            builder.Services.Any(descriptor => descriptor.ServiceType == typeof(IDataverseConnectionManager)))
        {
            builder.Services.TryAddScoped<Courses.D365CourseCatalogReader>();
            builder.Services.TryAddScoped<Courses.ICourseCatalogReader>(provider =>
                provider.GetRequiredService<Courses.D365CourseCatalogReader>());
            builder.Services.TryAddScoped<Courses.D365CourseAdminStore>();
            builder.Services.TryAddScoped<Courses.ICourseAdminStore>(provider =>
                provider.GetRequiredService<Courses.D365CourseAdminStore>());
        }
        // 等所有工作線登錄權威持久服務後再決定發碼與兌換。仍在唯一 Host 建立容器前，不開取樣或連線。
        builder.Host.ConfigureContainer<IServiceCollection>((_, services) =>
        {
            bool hasTestOrganization = Guid.TryParseExact(configuration["Channels:OrganizationId"], "D", out var configuredOrganization) &&
                configuredOrganization == D365TenantApplicationAccountLookup.TestOrganizationId;
            bool hasDataverseManager = services.Any(descriptor => descriptor.ServiceType == typeof(IDataverseConnectionManager));
            bool hasChannelAuthority = services.Any(descriptor =>
                descriptor.ServiceType == typeof(Menus.MenuJobChannelAuthority));
            if (hasTestOrganization && hasDataverseManager)
            {
                services.TryAddScoped<Offering.D365OfferingCategories>();
                services.TryAddScoped<Offering.IOfferingCategories>(provider =>
                    provider.GetRequiredService<Offering.D365OfferingCategories>());
            }
            if (hasTestOrganization && hasDataverseManager && hasChannelAuthority)
            {
                services.TryAddScoped<Courses.D365CourseEnrollmentStore>();
                services.TryAddScoped<ICourseEnrollmentStore>(provider =>
                    provider.GetRequiredService<Courses.D365CourseEnrollmentStore>());
                services.TryAddScoped<ICoursePaymentStore>(provider =>
                    provider.GetRequiredService<Courses.D365CourseEnrollmentStore>());
                services.TryAddScoped<Courses.ICourseExpiryScopeReader>(provider =>
                    provider.GetRequiredService<Courses.D365CourseEnrollmentStore>());
            }
            Courses.CourseExpiryScheduling.Add(services);
            if (hasChannelAuthority)
            {
                services.TryAddScoped<Courses.CourseScopeResolver>();
                services.TryAddScoped<Courses.ICourseScopeResolver>(provider =>
                    provider.GetRequiredService<Courses.CourseScopeResolver>());
            }
            Courses.CoursePaymentCallbackHosting.Add(builder);
            Leave.LeaveHosting.Add(services, configuration["GoodShepherd2:PrivateFiles:Root"], contentRoot, webRoot);
            Billing.LifecycleJobHosting.Add(services, configuration["Channels:OrganizationId"]);
            if (hasTestOrganization && hasDataverseManager && hasChannelAuthority &&
                services.Any(descriptor => descriptor.ServiceType == typeof(SchedulingOptions)))
            {
                services.TryAddScoped<Members.D365AdminBindingStore>();
                services.TryAddScoped<IAdminBindingStore>(provider =>
                    provider.GetRequiredService<Members.D365AdminBindingStore>());
            }
            AdminActivationInviteNotification.Add(services, configuration);
            if (!services.Any(descriptor => descriptor.ServiceType == typeof(IAdminBindingStore)) ||
                !services.Any(descriptor => descriptor.ServiceType == typeof(SpeechMessageProducts.GoodShepherd.Core.MenuSets.IMenuSetService)))
                return;

            services.TryAddScoped<AdminBindingService>();
            services.TryAddEnumerable(ServiceDescriptor.Scoped<IInvitePurposeHandler, AdminInvitePurposeHandler>());
            if (services.Count(descriptor => descriptor.ServiceType == typeof(IInvitePurposeHandler)) == 3 &&
                services.Any(descriptor => descriptor.ServiceType == typeof(IInviteWebhookScopeResolver)) &&
                services.Any(descriptor => descriptor.ServiceType == typeof(IInviteCodeService)))
                services.TryAddEnumerable(ServiceDescriptor.Scoped<IChurchMessageHandler, InviteRedeemTextHandler>());
        });
    }

    /// <summary>以固定平台和 T00 組裝 F9 與產品決定。缺少任一依賴時不發布平台入口。</summary>
    private static void AddPlatformApprovalPostback(WebApplicationBuilder builder)
    {
        var services = builder.Services;
        bool Has<T>() => services.Any(descriptor => descriptor.ServiceType == typeof(T));
        var channel = builder.Configuration["ThreeProducts:Line:T00:ChannelId"];
        bool configured = Guid.TryParseExact(builder.Configuration[VerificationHosting.PlatformAccountKey], "D", out Guid platformId) &&
            platformId != Guid.Empty && LineMessagingProcessor.AspNetCore.Webhooks.WebhookOptions.IsValidChannelId(channel);
        if (configured && Has<ILinePushGateway>() && Has<IReviewOperatorRoster>())
            services.TryAddScoped<IPlatformApplicationPush, PlatformApplicationPush>();

        if (!Has<IApprovalTypedEventDispatcher>() || !Has<IPlatformApplicationPush>()) return;

        if (configured && Has<VerificationPostbackSigner>() && Has<IReviewStore>() && Has<IReviewOperatorRoster>() &&
            Has<IOnboardingClock>() && Has<ITenantProvisioning>() && Has<ILineRichMenuAssignmentWorkflow>())
        {
            services.TryAddScoped<IApprovalTypedEventProcessor>(provider =>
            {
                var store = provider.GetRequiredService<IReviewStore>();
                var review = new ReviewService(store, provider.GetRequiredService<IReviewOperatorRoster>(),
                    provider.GetRequiredService<ITenantProvisioning>(), provider.GetRequiredService<IOnboardingClock>(),
                    GoodShepherd2Product.Name);
                var push = provider.GetRequiredService<IPlatformApplicationPush>();
                var menus = provider.GetRequiredService<ILineRichMenuAssignmentWorkflow>();
                var rejection = new ReviewRejectionFollowUp(store, push, menus, platformId, channel!);
                var approval = new ReviewApprovalFollowUp(store, push, menus, platformId, channel!,
                    provider.GetRequiredService<IConfiguration>()[
                        Webhooks.SpeechMessageOa.SpeechMessageOaA0RichMenuCatalog.LiffIdKey]);
                return new ReviewPostbackHandler(review, platformId, rejection, approval);
            });
        }

        if (!Has<IApprovalTypedEventProcessor>()) return;
        if (!configured)
            throw new InvalidOperationException("Platform approval configuration is incomplete.");
        services.TryAddSingleton<IApprovalScopePolicy>(_ => new PlatformApprovalScopePolicy(platformId, channel!));
        services.TryAddScoped<IPlatformApprovalPostback>(provider => new PlatformApprovalPostback(platformId, channel!,
            provider.GetRequiredService<IApprovalTypedEventDispatcher>(), provider.GetRequiredService<IApprovalTypedEventProcessor>(),
            provider.GetRequiredService<IPlatformApplicationPush>()));

        if (!Has<VerificationPostbackSigner>() || !Has<IReviewStore>() || !Has<IReviewOperatorRoster>() ||
            !Has<IPlatformApprovalCardService>() || !Has<ILinePushGateway>() || !Has<IDataverseConnectionManager>() ||
            string.IsNullOrEmpty(builder.Configuration[PlatformApprovalCardProtector.SigningKey]) ||
            !Has<ExceptionDiagnostics>() ||
            !Guid.TryParseExact(builder.Configuration["Channels:OrganizationId"], "D", out Guid organizationId) ||
            organizationId == Guid.Empty)
            return;

        // 首張卡的兩種簽章用途各有 Host 金鑰。實際查詢及發送由已核身的送件流程等候。
        services.TryAddSingleton<IPlatformApprovalCardProtector>(provider =>
            new PlatformApprovalCardProtector(provider.GetRequiredService<IConfiguration>(), channel!));
        services.TryAddScoped(provider =>
        {
            var roster = provider.GetRequiredService<IReviewOperatorRoster>();
            var recipients = new PlatformReviewRecipients(platformId, channel!,
                provider.GetRequiredService<IDataverseConnectionManager>(),
                provider.GetRequiredService<ExceptionDiagnostics>(), organizationId);
            return new InitialReviewNotification(provider.GetRequiredService<IReviewStore>(),
                provider.GetRequiredService<IPlatformApprovalCardService>(), provider.GetRequiredService<VerificationPostbackSigner>(),
                new PlatformApplicationPush(provider.GetRequiredService<ILinePushGateway>()),
                ct => recipients.ListOperatorsAsync(roster, ct), platformId, channel!);
        });
    }

    /// <summary>發布 G1-1 申請查詢與送件 routes 至 Program.BuildApplication 的 endpoint builder。</summary>
    /// <param name="endpoints">Program.BuildApplication 建立的同一 WebApplication endpoint builder。</param>
    public static void MapLaneA(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ApplyEndpoints.Map(endpoints);
        ActivationEntry.Map(endpoints);
        ActivationEndpoints.Map(endpoints);
        ActivationCardReturn.Map(endpoints);
        Courses.CoursePaymentCallbackHandler.Map(endpoints);
        SecondAdminEndpoints.Map(endpoints);
        Courses.CourseEnrollEndpoints.Map(endpoints);
        Courses.CourseAdminEndpoints.Map(endpoints);
        Offering.OfferingEndpoints.Map(endpoints);
        Leave.LeaveEndpoints.Map(endpoints);
        Venue.VenueEndpoints.Map(endpoints);
        Billing.BillingEndpoints.Map(endpoints);
        Billing.LifecycleEndpoints.Map(endpoints);
    }

    /// <summary>以原描述子的工廠、實例或型別建立當次 fallback，保留原 lifecycle 並避免遞迴解析 queue handler。</summary>
    /// <param name="provider">當次 queue event scope 的服務提供者。</param>
    /// <param name="descriptor">AddLaneA 擷取的原生 IWebhookEnvelopeHandler 描述子。</param>
    /// <returns>唯一由原描述子建立、只在同一 fallback scope 存活的 handler。</returns>
    private static IWebhookEnvelopeHandler CreateOriginalHandler(IServiceProvider provider, ServiceDescriptor descriptor)
    {
        if (descriptor.ImplementationInstance is IWebhookEnvelopeHandler instance) return instance;
        if (descriptor.ImplementationFactory is { } factory && factory(provider) is IWebhookEnvelopeHandler created) return created;
        if (descriptor.ImplementationType is { } type &&
            ActivatorUtilities.CreateInstance(provider, type) is IWebhookEnvelopeHandler activated) return activated;
        throw new InvalidOperationException("Existing webhook handler descriptor is invalid.");
    }
}
