/*
檔案整體說明
目的與定位：線 B 擁有的組合入口，由線 A G1-0a 建立，負責將 G1-4 專屬預算設定、條件式 F4 速率服務、
已雜湊驗證的模板目錄、Windows 繁中系統字型、宮格工作 enqueue adapter 與已驗證 Church QR endpoint 接入唯一 GoodShepherd2 Host。
主要功能與流程：AddLaneB 綁定 `appsettings.GS2LaneB.json` 的宮格容量、bulk link
上限及 Channel 加好友 URL，啟動時驗證數量公式與 URL host。具備共用 F4 SQL 預算時註冊轉接，
容量帳沿用 F4 的組織及固定 GoodShepherd2Platform SQL 部署設定，註冊與解析皆不建表或開線。
同時具備 F3、平台容量帳及 C-038 角色代碼時，Host 註冊單人切換與固定、無 Cookie 的 LINE 傳輸。
已配置容量帳與教會 LIFF 時預設採線 C 核對的 gs2.groupleader，明確空值可停用。角色仍須逐筆讀回。
Host 同時有短期 LINE 租約與權威單人切換時，組裝圖面、D365 宮格帳和會友名單。申請 LIFF 僅供 S-A，教會作業只需要教會 LIFF。
具備權威宮格操作轉接器與持久容量帳時才一起啟用 enqueue、分批閘門與 handler，避免排入無法執行的工作。
使用邊界與維護：此檔不從 request 選產品、組織、教會、Channel、角色或加好友 URL，不保存 Session、
使用者、token、快取或背景工作。Options 是單一 Host 的公開部署快照；F4、LIFF actor、D365 lease、
LINE client 與 QR stream 的生命週期各由既有共用 owner 負責，字型集合與 immutable Font 由 Host DI 唯一持有至停止；模板清冊唯讀，合成像素只在單次操作中建立並由呼叫端確定釋放。本組合入口不建立外部連線。
C-012 只保留部署級連線組態到 Host 停止。每次容量命令獨占短期 SQL 連線，完成後關閉實體連線。
維護與驗證：變更須遵守 01B 檔案歸屬及 `lane-B.md` 狀態，不修改 Program、線 A／C composition 或
D365 schema；由 Web.Tests LaneB 測試、CompositionTests、Options 啟動驗證、全方案建置與文件／位元組
守門驗證。空缺的加好友 URL 對應會使 endpoint fail closed，不代表實機 QR 已驗收。
*/
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using LineMessagingProcessor.Core.ChannelPool;
using LineMessagingProcessor.RichMenus;
using SixLabors.Fonts;
using SpeechMessage.Assets;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd2.Web.Composition;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;

namespace SpeechMessageProducts.GoodShepherd2.Web.LaneB;

/// <summary>線 B 的固定組合入口；具體服務只由線 B 工作包註冊。</summary>
internal static class LaneBComposition
{
    /// <summary>註冊線 B 部署設定、宮格與教會設定服務，啟動時驗證預算及各項組合前置條件。</summary>
    /// <param name="builder">Program 唯一建立的 Host builder。</param>
    public static void AddLaneB(WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        T01SiteProbe.AddIfEnabled(builder);
        builder.Services.AddOptions<MenuSetBudgetOptions>()
            .BindConfiguration(MenuSetBudgetOptions.SectionName)
            .Validate(options => options.IsValid(), "GoodShepherd2 Lane B menu budget settings are invalid.")
            .ValidateOnStart();
        builder.Services.AddOptions<ChurchQrProfileOptions>()
            .BindConfiguration(ChurchQrProfileOptions.SectionName)
            .Validate(options => options.IsValid(), "GoodShepherd2 Lane B church QR settings are invalid.")
            .ValidateOnStart();
        builder.Services.AddSingleton<IChurchQrProfileProvider, ConfiguredChurchQrProfileProvider>();
        builder.Services.AddScoped<IChurchQrRenderer, ChurchQrRenderer>();
        builder.Services.AddSingleton(_ => MenuTemplateCatalog.Load(Path.Combine(
            AppContext.BaseDirectory, "Menus", "Templates")));
        builder.Services.AddSingleton(_ => SystemFonts.CreateFont("Microsoft JhengHei", 80));
        builder.Services.AddSingleton<RichMenuBrandRenderer>();
        if (builder.Services.Any(descriptor => descriptor.ServiceType == typeof(IChannelRateBudget)))
        {
            builder.Services.TryAddSingleton(TimeProvider.System);
            builder.Services.AddScoped<MenuBuildRateBudget>();
        }
        AddMenuCapacity(builder);
        AddMenuOperations(builder);
        if (builder.Services.Any(descriptor => descriptor.ServiceType == typeof(IMenuBuildJobOperations)) &&
            builder.Services.Any(descriptor => descriptor.ServiceType == typeof(IMenuBuildCapacity)))
        {
            if (!builder.Services.Any(descriptor => descriptor.ServiceType == typeof(SchedulingOptions)) ||
                !builder.Services.Any(descriptor => descriptor.ServiceType == typeof(IJobScheduler)) ||
                !builder.Services.Any(descriptor => descriptor.ServiceType == typeof(MenuBuildRateBudget)))
                throw new InvalidOperationException("Menu build requires the shared F4 scheduler and rate budget.");

            builder.Services.AddChannelJobGate();
            builder.Services.AddScoped<MenuBuildBatch>();
            builder.Services.AddScoped<IScheduledJobHandler, MenuBuildJobs>();
            builder.Services.AddScoped<IMenuSetService, MenuSetService>();
        }
        else
        {
            // 權威操作與持久容量帳均就緒後，才能允許排入宮格工作。
            builder.Services.AddScoped<IMenuSetService, UnconfiguredMenuSetService>();
        }
    }

    /// <summary>組合既有宮格工作依賴。正式 LINE 及角色服務尚未具備時保持拒絕排程。</summary>
    private static void AddMenuOperations(WebApplicationBuilder builder)
    {
        var services = builder.Services;
        if (services.Any(descriptor => descriptor.ServiceType == typeof(IMenuBuildJobOperations)))
            return;

        if (!services.Any(descriptor => descriptor.ServiceType == typeof(IMenuMemberSwitchOperation)))
        {
            var code = builder.Configuration["MenuSets:GroupLeaderRoleCode"];
            // C-038 與線 C 核定的預設僅用於已配置容量帳的測試部署。明確空值仍可停用。
            if (code is null && services.Any(descriptor => descriptor.ServiceType == typeof(SqlMenuCapacityStore)) &&
                services.Any(descriptor => descriptor.ServiceType == typeof(LiffOptions)) &&
                !string.IsNullOrWhiteSpace(builder.Configuration["Liff:LiffId"]))
                code = "gs2.groupleader";
            if (string.IsNullOrEmpty(code))
                return;
            if (code.Length > 64 || code.Any(character => !(char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-')))
                throw new InvalidOperationException("The configured menu group-leader role code is invalid.");
            if (!services.Any(descriptor => descriptor.ServiceType == typeof(SqlMenuCapacityStore)) ||
                !services.Any(descriptor => descriptor.ServiceType == typeof(LiffOptions)))
                throw new InvalidOperationException("Menu member switching requires the test scheduling and LIFF deployment.");

            services.AddScoped<IMenuMemberSwitchOperation>(provider => new MenuMemberSwitchOperation(
                provider.GetRequiredService<MenuJobChannelAuthority>(), provider.GetRequiredService<MenuJobMemberRoster>(), code));
        }

        if (!services.Any(descriptor => descriptor.ServiceType == typeof(IMenuJobLineLeaseFactory)))
        {
            if (!services.Any(descriptor => descriptor.ServiceType == typeof(SqlMenuCapacityStore)) ||
                !services.Any(descriptor => descriptor.ServiceType == typeof(IChannelCredentialSource)))
                return;

            // DI 持有無使用者狀態的共用傳輸。F4 停止排空租約後才由 Host 釋放傳輸。
            services.AddKeyedSingleton(MenuJobLineLeaseFactory.TransportKey, (_, _) => new SocketsHttpHandler
            {
                UseCookies = false,
                AllowAutoRedirect = false,
                ConnectTimeout = TimeSpan.FromSeconds(5),
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                MaxConnectionsPerServer = 16
            });
            services.AddScoped<IMenuJobLineLeaseFactory, MenuJobLineLeaseFactory>();
        }

        var churchLiffId = builder.Configuration["Liff:LiffId"];
        var applyLiffId = builder.Configuration["MenuSets:ApplyLiffId"];
        if (string.IsNullOrWhiteSpace(churchLiffId) ||
            !services.Any(descriptor => descriptor.ServiceType == typeof(AssetOptions)) ||
            !services.Any(descriptor => descriptor.ServiceType == typeof(ICurrentTenantSelectionStore)))
            throw new InvalidOperationException("Menu work requires the fixed church LIFF ID, F7 assets and F6 selection store.");

        services.AddSingleton(provider => new MenuComposer(provider.GetRequiredService<MenuTemplateCatalog>(),
            provider.GetRequiredService<RichMenuBrandRenderer>(), churchLiffId, applyLiffId));
        services.TryAddScoped<MenuJobChannelAuthority>();
        services.AddScoped<MenuJobMemberRoster>();
        services.AddScoped<MenuLogoJobPreparation>();
        services.AddScoped<IMenuBuildJobOperations, MenuBuildJobOperations>();
    }

    /// <summary>
    /// 借用 F4 的固定組織與 GoodShepherd2Platform SQL 目標，讓容量帳可供受鎖盤點及排程工作共享。
    /// 容量命令每批執行，無須持有或清理獨立的 SQL 連線池。
    /// </summary>
    private static void AddMenuCapacity(WebApplicationBuilder builder)
    {
        var connection = builder.Configuration.GetConnectionString("Platform");
        if (string.IsNullOrWhiteSpace(connection) ||
            !builder.Services.Any(descriptor => descriptor.ServiceType == typeof(SchedulingOptions)) ||
            builder.Services.Any(descriptor => descriptor.ServiceType == typeof(IMenuBuildCapacity)))
            return;

        var sql = new SqlConnectionStringBuilder(connection)
        {
            ApplicationName = "SpeechMessage.GoodShepherd2.MenuCapacity",
            ConnectTimeout = 5,
            ConnectRetryCount = 0,
            Enlist = false,
            Pooling = false
        };
        if (sql.InitialCatalog != "GoodShepherd2Platform")
            throw new InvalidOperationException("Menu capacity requires the dedicated GoodShepherd2 platform database.");
        var connectionString = sql.ConnectionString;
        builder.Services.AddSingleton(provider =>
        {
            var scheduling = provider.GetRequiredService<SchedulingOptions>();
            if (scheduling.Product != GoodShepherd2Product.Name)
                throw new InvalidOperationException("Menu capacity requires the GoodShepherd2 scheduling deployment.");

            var budget = provider.GetRequiredService<IOptions<MenuSetBudgetOptions>>().Value;
            return new SqlMenuCapacityStore(scheduling.OrganizationId, () => new SqlConnection(connectionString), budget);
        });
        builder.Services.AddSingleton<IMenuBuildCapacity>(provider => provider.GetRequiredService<SqlMenuCapacityStore>());
    }

    /// <summary>線 B 映射 G1-4 的 LIFF 教會 QR 路由。</summary>
    /// <param name="endpoints">Program.BuildApplication 建立的 endpoint builder。</param>
    public static void MapLaneB(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ChurchQrEndpoints.MapEndpoints(endpoints);
    }
}
