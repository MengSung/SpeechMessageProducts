/*
檔案整體說明
目的與定位：線 B 擁有的組合入口，由線 A G1-0a 建立，負責將 G1-4 專屬預算設定、條件式 F4 速率服務、
已雜湊驗證的模板目錄、Windows 繁中系統字型、宮格工作與教會 QR，以及 G1-6 管理中心設定接入唯一 GoodShepherd2 Host。
主要功能與流程：AddLaneB 在固定 goodshepherd20 Host 條件下註冊 scoped G1-6 牧養樹 D365 reader；
呼叫端仍須先授權教會範圍。另綁定 `appsettings.GS2LaneB.json` 的宮格容量、bulk link
上限及 Channel 加好友 URL，啟動時驗證數量公式與 URL host。具備共用 F4 SQL 預算時註冊轉接，
容量帳沿用 F4 的組織及固定 GoodShepherd2Platform SQL 部署設定，註冊與解析皆不建表或開線。
同時具備 F3、平台容量帳及 C-038 角色代碼時，Host 註冊單人切換與固定、無 Cookie 的 LINE 傳輸。
已配置容量帳與教會 LIFF 時預設採線 C 核對的 gs2.groupleader，明確空值可停用。角色仍須逐筆讀回。
固定測試組織的邀請資料端同時以同一 scoped D365InviteCodeService 提供發碼／一般兌換與管理員文字分派契約；
管理員邀請只交付已驗候選，邀請耗用及失敗窗口清除由線 A 綁定交易與 Contact、角色、稽核同筆提交。
Host 同時有短期 LINE 租約與權威單人切換時，組裝圖面、D365 宮格帳和會友名單。申請 LIFF 僅供 S-A，教會作業只需要教會 LIFF。
具備權威宮格操作轉接器與持久容量帳時才一起啟用 enqueue、分批閘門與 handler，避免排入無法執行的工作。
角色宮格同步的提交後派工僅在正式處理器就緒時註冊。處理器沿用單人切換、C-012 與 F3，確認後才完成意圖。
同時註冊組織級週期待辦恢復，由 F4 運作及排空，不建立第二個排程器。
MapLaneB 映射帶 LIFF Authentication Filter 的 QR route，Church 與 Channel 作用範圍由共用 token resolver
及 Host `LiffOptions` 提供。F8 與固定組織組態
已齊備時，另外註冊 G1-6 教會設定寫入服務。教會識別卡入口同樣使用 LIFF 驗證，
缺少該服務時不處理寫入。角色異動票證借用既有資料保護金鑰環，與固定組織及 LIFF 操作者綁定。
Logo 上傳需由部署明確啟用，並具備 F7、F8、F4 權威轉接及平台 SQL。公開素材仍由 F7 單一 owner 提供，
到期回收借用 F4 持久工作及同教會雙鎖，參數在註冊時完成驗證。
註冊與本人資料入口使用固定組織及 LIFF 組態。送審須具備 F9、F8 與 F5，F4 到期工作沿用整合 Host。
MemberBinding 資料 owner 與正式 F4 MenuSetService 到齊時才註冊同交易用途處理器；正式邀請文字入口仍須三種用途 owner 全部齊備。
邀請文字只在註冊權威範圍解析與原兌換服務時啟用。處理器只借用當次原事件及正式教會範圍。
佈告讀取與管理借用固定測試組織、教會與 LIFF 組態；F8 及資料保護金鑰環由 Host 持有。
Reply 需要行事曆與本人通知來源，並使用同一驗簽事件、配發及教會選擇。HTTP 傳輸由 Host 於停止時釋放。
G2-1 的 D365 正式週列讀取與寫入由同一 scoped store 提供，限制固定 goodshepherd20 測試組織；簽到 Reply 另待教會 Channel 權威，代登透過本次 F6 身分與十筆授權版本提交出席及稽核，離線記憶體儲存不接產品。
G2-1 經文 Reply D365 adapter 僅在固定 goodshepherd20 Host 註冊；每次資料操作先核對暫定 CR-B-011 的已發布 metadata gate，缺欄鍵或保留契約不符時於資料列 I/O 前 fail closed。
G2-3 關懷頁票借同一部署金鑰環，保護當次頁面與原教會。固定 goodshepherd20 Host 先註冊 Care D365 adapters，再依實際來源、交易、收件權威、排程與傳輸依賴決定是否登記各自 F4 handler；未設定偵測門檻時不強迫啟動，部分或無效門檻則阻止錯誤組態啟動。所有候選操作仍先經 Published metadata gate，缺欄鍵、原小組或同交易 owner 即 fail closed，不代表資料列流程已接通。升級與自動結案 F4 僅在原事件來源、正式交易、排程器與兩個時鐘先到位時登記。未接正式來源的測試站只解析離線候選與 Core 規則。
G2-4 固定 goodshepherd20 Host 可解析共用的 D365 adapter candidate；現行欄位／權威缺件時其操作於資料列 I/O 前拒絕。Greeting F4 只在 AddLaneB 呼叫時已由 Host 提供全部正式規劃、授權、原子額度及 F5 owner 才註冊，之後加入的 candidate 不得補足 readiness。
G3-1 的 D365 viewer/read adapter 與事件、封鎖日 writer 僅註冊於固定 goodshepherd20。缺原事件、受眾或同交易 commit fence 時 writer 仍可解析，但資料操作 fail closed；註冊與解析本身不代表授權或可寫，資料列操作仍先驗已發布結構。提醒與停課通知透過 F4 保存原工作鍵，只在同時提供正式工作來源、批次 store 與 F5 原事件 gateway 時註冊。G3-3 首次服務預設只在固定 goodshepherd20 註冊 D365 store，逐次驗 Published schema、教會範圍及既有列投影後原子建立缺列；最高人數、描述與原因仍由版次化內嵌 seed 保存。CandidatePlanner 借用教會時鐘。四項服事 F4 通知只在 goodshepherd20 且已有耐久原工作、送達及對帳權威時登記。原邀請 postback 另須正式名額、原邀請與回覆 owner 全部具備。G4-5 帳期狀態 writer 只以 CR-B-013【暫定】候選註冊於固定 goodshepherd20，資料列操作須先通過已發布 metadata gate；E0、測試字軌與正式帳務／共通發票權威未齊時 InvoiceHosting 不註冊 consumer。G5-4 啟動時驗證 ready 的固定監控來源。
使用邊界與維護：此檔不從 request 選產品、組織、教會、Channel、角色或加好友 URL，不保存 Session、
使用者、token、快取或背景工作。Options 是單一 Host 的公開部署快照；F4、LIFF actor、D365 lease、
LINE client 與 QR stream 的生命週期各由既有共用 owner 負責，字型集合與 immutable Font 由 Host DI 唯一持有至停止；模板清冊唯讀，合成像素只在單次操作中建立並由呼叫端確定釋放。本組合入口不建立外部連線。
容量帳與 F7 登記只保留部署級連線組態到 Host 停止。SQL 命令獨占短期連線，完成後關閉實體連線。
G1-6 管理員交接 routes 於 MapLaneB 映射，沿用 F6／F8／F3 的即時權威與既有邀請服務，專用操作憑據不與線 A 第二管理員發碼互通。
G2-2 固定 goodshepherd20 Host 註冊週報、完整快照、測試教會／歷史 List、牧養樹、F8 帶領節點及 F5 區長路由資料端；只有組合依賴齊備時才由 WeeklyHosting 登記端點與 F4 工作。F8 Group 來源僅以同教會啟用牧養樹、正式小組長 List 和節點區長關聯建立一次請求樹，缺權限或關聯即拒絕。
維護與驗證：變更須遵守 01B 檔案歸屬及 `lane-B.md` 狀態，不修改 Program、線 A／C composition 或
D365 schema；由 Web.Tests LaneB 測試、CompositionTests、Options 啟動驗證、全方案建置與文件／位元組
守門驗證。空缺的加好友 URL 對應會使 endpoint fail closed，不代表實機 QR 已驗收。
*/
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using LineMessagingProcessor.Core.ChannelPool;
using LineMessagingProcessor.Core.Gateway;
using LineMessagingProcessor.RichMenus;
using SixLabors.Fonts;
using SpeechMessage.Access;
using SpeechMessage.Approvals;
using SpeechMessage.Assets;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd2.Web.Liff;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd.Core.Service;
using SpeechMessageProducts.GoodShepherd.Core.Calendar;
using SpeechMessageProducts.GoodShepherd.Core.Greeting;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd2.Web.Bulletin;
using SpeechMessageProducts.GoodShepherd.Core.CareTasks;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd.Core.InvoiceBridge;
using SpeechMessageProducts.GoodShepherd.Core.WeeklyRollup;
using SpeechMessageProducts.GoodShepherd.Core.Pastoral;
using SpeechMessageProducts.GoodShepherd2.Web.Care;
using SpeechMessageProducts.GoodShepherd2.Web.Calendar;
using SpeechMessageProducts.GoodShepherd2.Web.Greeting;
using SpeechMessageProducts.GoodShepherd2.Web.Invoice;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd2.Web.Daily;
using SpeechMessageProducts.GoodShepherd2.Web.Daily.Seed;
using SpeechMessageProducts.GoodShepherd2.Web.Composition;
using SpeechMessageProducts.GoodShepherd2.Web.Members;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;
using SpeechMessageProducts.GoodShepherd2.Web.Service;
using SpeechMessageProducts.GoodShepherd2.Web.Weekly;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.LaneB;

/// <summary>線 B 的固定組合入口；具體服務只由線 B 工作包註冊。</summary>
internal static class LaneBComposition
{
    /// <summary>註冊線 B 部署設定、宮格與教會設定服務，啟動時驗證預算及各項組合前置條件。</summary>
    /// <param name="builder">Program 唯一建立的 Host builder。</param>
    public static void AddLaneB(WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        AddPastoralTreeReader(builder);
        if (Guid.TryParseExact(builder.Configuration["Channels:OrganizationId"], "D", out var groupOrganization) &&
            groupOrganization == VerseSeedImporter.TestOrganizationId &&
            builder.Services.Any(item => item.ServiceType == typeof(SchedulingOptions)))
        {
            builder.Services.TryAddSingleton<IAccessGroupSource>(provider =>
                new D365WeeklyAccessGroupSource(provider.GetRequiredService<SchedulingOptions>()));
        }
        T01SiteProbe.AddIfEnabled(builder);
        builder.Services.TryAddSingleton(new ReadySourcePolicy(builder.Configuration));
        AddCareDetectionSource(builder);
        AddCareDataAdapters(builder);
        AddCareTaskOperations(builder.Services);
        AddCareDetection(builder);
        AddServiceSlotStore(builder);
        builder.AddServiceInvitationReplies();
        AddServiceInvitations(builder.Services);
        AddServicePlanning(builder.Services);
        AddServiceDefaultsStore(builder);
        AddServiceNotifications(builder);
        AddCalendarAuthority(builder);
        AddCalendarNotifications(builder);
        CalendarEndpoints.Add(builder.Services);
        AddCareDispatch(builder);
        AddCareFollowUp(builder);
        AddGreetingD365CapStore(builder);
        GreetingHosting.Add(builder.Services);
        AddGreetingD365Adapter(builder);
        AddBillingInvoiceStatusStore(builder);
        InvoiceHosting.Add(builder);
        if (builder.Services.Any(item => item.ServiceType == typeof(SchedulingOptions)) &&
            builder.Services.Any(item => item.ServiceType == typeof(IDataverseConnectionManager)) &&
            builder.Services.Any(item => item.ServiceType == typeof(IChurchClock)) &&
            Guid.TryParseExact(builder.Configuration["Channels:OrganizationId"], "D", out var attendanceOrganization) &&
            attendanceOrganization == VerseSeedImporter.TestOrganizationId)
        {
            builder.Services.TryAddScoped(provider => new D365AttendanceWeeklyStore(
                provider.GetRequiredService<IChurchClock>(),
                provider.GetRequiredService<IDataverseConnectionManager>(),
                provider.GetRequiredService<SchedulingOptions>()));
            builder.Services.TryAddScoped<IAttendanceWriter>(provider =>
                provider.GetRequiredService<D365AttendanceWeeklyStore>());
            builder.Services.TryAddScoped<IAttendanceQuery>(provider =>
                provider.GetRequiredService<D365AttendanceWeeklyStore>());
            builder.Services.TryAddScoped<ID365AttendanceSourceWriter>(provider =>
                provider.GetRequiredService<D365AttendanceWeeklyStore>());
            builder.Services.TryAddScoped<D365WeeklyDirectories>(provider => new D365WeeklyDirectories(
                provider.GetRequiredService<IDataverseConnectionManager>(),
                provider.GetRequiredService<SchedulingOptions>(),
                provider.GetRequiredService<IChurchClock>()));
            builder.Services.TryAddScoped<IWeeklyTenantDirectory>(provider =>
                provider.GetRequiredService<D365WeeklyDirectories>());
            builder.Services.TryAddScoped<IWeeklyAttendanceListMappingSource>(provider =>
                provider.GetRequiredService<D365WeeklyDirectories>());
            builder.Services.TryAddScoped<D365WeeklyReportIdentityReader>(provider =>
                new D365WeeklyReportIdentityReader(provider.GetRequiredService<IDataverseConnectionManager>(),
                    provider.GetRequiredService<WeeklyDeployment>(), provider.GetRequiredService<IChurchClock>(),
                    provider.GetRequiredService<IWeeklyAttendanceListMappingSource>()));
            builder.Services.TryAddScoped<IWeeklyReportStore>(provider => new D365WeeklyReportStore(
                provider.GetRequiredService<IDataverseConnectionManager>(), provider.GetRequiredService<WeeklyDeployment>(),
                provider.GetRequiredService<IChurchClock>(), provider.GetRequiredService<IWeeklyAttendanceListMappingSource>(),
                provider.GetRequiredService<IPastoralTreeReader>(), provider.GetRequiredService<D365WeeklyReportIdentityReader>()));
            builder.Services.TryAddScoped<D365WeeklySnapshotStore>(provider => new D365WeeklySnapshotStore(
                provider.GetRequiredService<IDataverseConnectionManager>(),
                provider.GetRequiredService<WeeklyDeployment>()));
            builder.Services.TryAddScoped<IWeeklySnapshotStore>(provider =>
                provider.GetRequiredService<D365WeeklySnapshotStore>());
            builder.Services.TryAddScoped<IWeeklyAreaDirectory>(provider => new D365WeeklyAreaDirectory(
                provider.GetRequiredService<IChurchClock>(), provider.GetRequiredService<IPastoralTreeReader>(),
                provider.GetRequiredService<IWeeklyAttendanceListMappingSource>(),
                provider.GetRequiredService<IDataverseConnectionManager>(), provider.GetRequiredService<SchedulingOptions>()));
            if (builder.Services.Any(item => item.ServiceType == typeof(IAccessPolicy)))
            {
                builder.Services.TryAddScoped<IWeeklyAccessAuthority>(provider => new D365WeeklyAccessAuthority(
                    provider.GetRequiredService<IDataverseConnectionManager>(),
                    provider.GetRequiredService<SchedulingOptions>(), provider.GetRequiredService<IChurchClock>(),
                    provider.GetRequiredService<IPastoralTreeReader>(),
                    provider.GetRequiredService<IWeeklyAttendanceListMappingSource>(),
                    provider.GetRequiredService<IAccessPolicy>()));
            }
            if (builder.Services.Any(item => item.ServiceType == typeof(IAccessPolicy)) &&
                builder.Services.Any(item => item.ServiceType == typeof(LiffOptions)))
            {
                builder.Services.TryAddScoped<MenuJobChannelAuthority>();
                builder.Services.TryAddScoped<IWeeklyAreaRecipientAuthority>(provider =>
                    new D365WeeklyAreaRecipientAuthority(provider.GetRequiredService<WeeklyDeployment>(),
                        provider.GetRequiredService<IWeeklyAreaDirectory>(), provider.GetRequiredService<IAccessPolicy>(),
                        provider.GetRequiredService<MenuJobChannelAuthority>()));
            }
        }
        AddDailyProxyAttendance(builder);
        AddPrayerSubmission(builder);
        if (builder.Services.Any(item => item.ServiceType == typeof(SchedulingOptions)) &&
            builder.Services.Any(item => item.ServiceType == typeof(IDataverseConnectionManager)) &&
            Guid.TryParseExact(builder.Configuration["Channels:OrganizationId"], "D", out var verseOrganization) &&
            verseOrganization == VerseSeedImporter.TestOrganizationId)
        {
            builder.Services.TryAddScoped(provider => new D365VerseSeedImportOperation(
                provider.GetRequiredService<IDataverseConnectionManager>(),
                provider.GetRequiredService<SchedulingOptions>()));
            if (builder.Services.Any(item => item.ServiceType == typeof(LiffOptions)))
            {
                builder.Services.TryAddSingleton(TimeProvider.System);
                builder.Services.TryAddScoped<MenuJobChannelAuthority>();
                builder.Services.TryAddScoped<D365VerseReplySource>(provider =>
                {
                    var deployment = provider.GetRequiredService<SchedulingOptions>();
                    if (deployment.Product != GoodShepherd2Product.Name || deployment.OrganizationId != verseOrganization)
                        throw new InvalidOperationException("經文 Reply adapter 僅允許固定 goodshepherd20 測試組織。");
                    return new D365VerseReplySource(provider.GetRequiredService<IDataverseConnectionManager>(),
                        deployment, provider.GetRequiredService<MenuJobChannelAuthority>(),
                        provider.GetRequiredService<TimeProvider>());
                });
                builder.Services.TryAddScoped<ICheckInVerseReplySource>(provider =>
                    provider.GetRequiredService<D365VerseReplySource>());
            }
        }
        if (builder.Services.Any(item => item.ServiceType == typeof(SchedulingOptions)) &&
            builder.Services.Any(item => item.ServiceType == typeof(LiffOptions)) &&
            builder.Services.Any(item => item.ServiceType == typeof(IDataverseConnectionManager)) &&
            Guid.TryParseExact(builder.Configuration["Channels:OrganizationId"], "D", out var inviteOrganization) &&
            inviteOrganization == VerseSeedImporter.TestOrganizationId)
        {
            builder.Services.TryAddSingleton(TimeProvider.System);
            builder.Services.AddDataProtection();
            builder.Services.TryAddScoped<D365InviteWebhookScopeResolver>();
            builder.Services.TryAddScoped<IInviteWebhookScopeResolver>(provider =>
            {
                var deployment = provider.GetRequiredService<SchedulingOptions>();
                if (deployment.OrganizationId != inviteOrganization || deployment.Product != GoodShepherd2Product.Name)
                    throw new InvalidOperationException("邀請 Webhook 必須使用固定的 goodshepherd20 測試組織及產品。");
                return provider.GetRequiredService<D365InviteWebhookScopeResolver>();
            });
            builder.Services.TryAddScoped<MenuJobChannelAuthority>();
            builder.Services.TryAddScoped<IInviteScopeVerifier>(provider =>
                provider.GetRequiredService<MenuJobChannelAuthority>());
            builder.Services.TryAddScoped<D365InviteCodeService>(provider =>
            {
                var deployment = provider.GetRequiredService<SchedulingOptions>();
                if (deployment.OrganizationId != inviteOrganization || deployment.Product != GoodShepherd2Product.Name)
                    throw new InvalidOperationException("邀請資料端必須使用固定 goodshepherd20 測試組織及產品。");
                return new D365InviteCodeService(provider.GetRequiredService<IDataverseConnectionManager>(), deployment,
                    provider.GetRequiredService<IInviteScopeVerifier>(),
                    provider.GetRequiredService<IDataProtectionProvider>(), provider.GetRequiredService<TimeProvider>());
            });
            builder.Services.TryAddScoped<IInviteCodeService>(provider =>
                provider.GetRequiredService<D365InviteCodeService>());
            builder.Services.TryAddScoped<IInviteMessageRedemptionService>(provider =>
                provider.GetRequiredService<D365InviteCodeService>());
            builder.Services.TryAddScoped<IProxyRegistrationDraftStore>(provider =>
                provider.GetRequiredService<D365InviteCodeService>());
        }
        if (builder.Services.Any(item => item.ServiceType == typeof(SchedulingOptions)) &&
            builder.Services.Any(item => item.ServiceType == typeof(LiffOptions)) &&
            builder.Services.Any(item => item.ServiceType == typeof(IDataverseConnectionManager)) &&
            builder.Services.Any(item => item.ServiceType == typeof(ICurrentTenantSelectionStore)))
        {
            builder.Services.TryAddScoped<MenuJobChannelAuthority>();
            builder.Services.TryAddScoped<ICheckInEventAuthority, D365CheckInEventAuthority>();
        }

        if (builder.Services.Any(item => item.ServiceType == typeof(SchedulingOptions)) &&
            builder.Services.Any(item => item.ServiceType == typeof(LiffOptions)))
        {
            builder.Services.AddDataProtection();
            builder.Services.TryAddSingleton(provider => new DailyPrayerTickets(
                provider.GetRequiredService<IDataProtectionProvider>(),
                provider.GetRequiredService<SchedulingOptions>().OrganizationId,
                provider.GetRequiredService<LiffOptions>().MessagingChannelKey));
            builder.Services.TryAddSingleton(provider => new CarePageTickets(
                provider.GetRequiredService<IDataProtectionProvider>(),
                provider.GetRequiredService<SchedulingOptions>().OrganizationId,
                provider.GetRequiredService<LiffOptions>().MessagingChannelKey));
            if (builder.Services.Any(item => item.ServiceType == typeof(IPrayerSubmissionWriter)) &&
                builder.Services.Any(item => item.ServiceType == typeof(IChurchClock)))
                builder.Services.TryAddScoped<PrayerService>();
        }

        // 讀取權威可以先接好。站內交易擁有者尚未接入時，簽到分派仍保持停用。
        if (builder.Services.Any(item => item.ServiceType == typeof(ICheckInEventAuthority)) &&
            builder.Services.Any(item => item.ServiceType == typeof(IAttendanceWriter)) &&
            builder.Services.Any(item => item.ServiceType == typeof(IChurchClock)))
        {
            if (builder.Services.Any(item => item.ServiceType == typeof(IChannelCredentialSource)))
            {
                builder.Services.TryAddKeyedSingleton(CheckInLineReplySender.TransportKey, (_, _) => new SocketsHttpHandler
                {
                    UseCookies = false,
                    AllowAutoRedirect = false,
                    ConnectTimeout = TimeSpan.FromSeconds(5),
                    PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                    MaxConnectionsPerServer = 16
                });
                builder.Services.TryAddScoped<ICheckInReplySender, CheckInLineReplySender>();
            }

            if (builder.Services.Any(item => item.ServiceType == typeof(ICheckInReplySender)))
            {
                builder.Services.TryAddScoped<CheckInService>();
                builder.Services.TryAddEnumerable(ServiceDescriptor.Scoped<IChurchMessageHandler, CheckInHandler>());
            }
        }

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
        if (Guid.TryParseExact(builder.Configuration["Channels:OrganizationId"], "D", out var settingsOrganization)
            && builder.Services.Any(descriptor => descriptor.ServiceType == typeof(IAccessPolicy))
            && settingsOrganization != Guid.Empty)
        {
            builder.Services.TryAddSingleton(TimeProvider.System);
            builder.Services.AddDataProtection();
            builder.Services.AddSingleton(provider => new RoleChangeTickets(
                provider.GetRequiredService<IDataProtectionProvider>(), settingsOrganization));
            builder.Services.AddScoped(provider => new TenantSettingsHostService(
                provider.GetRequiredService<IAccessPolicy>(), provider.GetRequiredService<IDataverseConnectionManager>(),
                provider.GetRequiredService<TimeProvider>(), settingsOrganization, provider.GetService<RoleMenuSyncSchedule>()));
        }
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
            if (builder.Services.Any(descriptor => descriptor.ServiceType == typeof(IRoleMenuSyncSwitch)))
            {
                builder.Services.TryAddScoped<MenuJobChannelAuthority>();
                builder.Services.AddScoped<IScheduledJobHandler, RoleMenuSyncJob>();
                builder.Services.AddScoped<IScheduledJobHandler, RoleMenuSyncRecovery>();
                builder.Services.AddScoped<RoleMenuSyncSchedule>();
                builder.Services.AddHostedService<RoleMenuSyncRecoveryRegistration>();
            }
        }
        else
        {
            // 權威操作與持久容量帳均就緒後，才能允許排入宮格工作。
            builder.Services.AddScoped<IMenuSetService, UnconfiguredMenuSetService>();
        }
        AddMemberInvitePurposeHandler(builder);
        AddLogoUpload(builder, settingsOrganization);
        if (builder.Services.Any(descriptor => descriptor.ServiceType == typeof(SchedulingOptions)) &&
            builder.Services.Any(descriptor => descriptor.ServiceType == typeof(IDataverseConnectionManager)) &&
            builder.Services.Any(descriptor => descriptor.ServiceType == typeof(IJobScheduler)))
        {
            builder.Services.TryAddSingleton(TimeProvider.System);
            builder.Services.AddScoped<IScheduledJobHandler>(provider => new DraftPurgeJob(
                provider.GetRequiredService<IDataverseConnectionManager>(),
                provider.GetRequiredService<SchedulingOptions>().OrganizationId,
                provider.GetRequiredService<TimeProvider>()));
            builder.Services.AddHostedService<DraftExpiryRegistration>();
        }
        if (builder.Services.Any(descriptor => descriptor.ServiceType == typeof(SchedulingOptions)) &&
            builder.Services.Any(descriptor => descriptor.ServiceType == typeof(LiffOptions)))
        {
            builder.Services.TryAddSingleton(TimeProvider.System);
            builder.Services.AddDataProtection();
            builder.Services.TryAddScoped<MenuJobChannelAuthority>();
            if (builder.Services.Any(descriptor => descriptor.ServiceType == typeof(IAccessPolicy)) &&
                builder.Services.Any(descriptor => descriptor.ServiceType == typeof(IDataverseConnectionManager)))
                builder.Services.AddScoped<RegistrationReviewQueue>();
            if (builder.Services.Any(descriptor => descriptor.ServiceType == typeof(IApprovalService)) &&
                builder.Services.Any(descriptor => descriptor.ServiceType == typeof(IApprovalActorResolver)) &&
                builder.Services.Any(descriptor => descriptor.ServiceType == typeof(IAccessPolicy)) &&
                builder.Services.Any(descriptor => descriptor.ServiceType == typeof(ILinePushGateway)))
                builder.Services.AddScoped<RegistrationReviewHandler>();
            if (settingsOrganization == VerseSeedImporter.TestOrganizationId &&
                builder.Services.Any(descriptor => descriptor.ServiceType == typeof(IAccessPolicy)) &&
                builder.Services.Any(descriptor => descriptor.ServiceType == typeof(IDataverseConnectionManager)))
            {
                builder.Services.TryAddSingleton(TimeProvider.System);
                builder.Services.TryAddScoped<D365RegistrationReviewSelectionStore>();
                builder.Services.TryAddScoped<IRegistrationReviewSelectionStore>(provider =>
                    provider.GetRequiredService<D365RegistrationReviewSelectionStore>());
                builder.Services.TryAddScoped<D365RegistrationReviewDecisionStore>();
                builder.Services.TryAddScoped<IRegistrationReviewDecisionStore>(provider =>
                    provider.GetRequiredService<D365RegistrationReviewDecisionStore>());
            }
            builder.Services.AddScoped<RegistrationDraftSubmission>();
            if (builder.Services.Any(descriptor => descriptor.ServiceType == typeof(IDataverseConnectionManager)))
                builder.Services.AddScoped<MemberProfileReader>();
            builder.Services.AddSingleton(provider => new RegistrationSubmissionTickets(
                provider.GetRequiredService<IDataProtectionProvider>(), provider.GetRequiredService<SchedulingOptions>().OrganizationId,
                provider.GetRequiredService<LiffOptions>(), provider.GetRequiredService<TimeProvider>()));
        }
        AddProxyRegistrationPurposeHandler(builder, settingsOrganization);
        if (builder.Services.Any(descriptor => descriptor.ServiceType == typeof(IInviteWebhookScopeResolver)) &&
            builder.Services.Any(descriptor => descriptor.ServiceType == typeof(IInviteCodeService)) &&
            builder.Services.Any(descriptor => descriptor.ServiceType == typeof(IInviteMessageRedemptionService)) &&
            builder.Services.Count(descriptor => descriptor.ServiceType == typeof(IInvitePurposeHandler)) == 3)
            builder.Services.TryAddEnumerable(ServiceDescriptor.Scoped<IChurchMessageHandler, InviteRedeemTextHandler>());
        if (settingsOrganization != Guid.Empty &&
            builder.Services.Any(descriptor => descriptor.ServiceType == typeof(SchedulingOptions)) &&
            builder.Services.Any(descriptor => descriptor.ServiceType == typeof(LiffOptions)) &&
            builder.Services.Any(descriptor => descriptor.ServiceType == typeof(IDataverseConnectionManager)))
        {
            var coworkerRole = ReadBulletinRoleCode(builder.Configuration["Bulletin:CoworkerRoleCode"]);
            var leaderRole = ReadBulletinRoleCode(builder.Configuration["MenuSets:GroupLeaderRoleCode"] ?? "gs2.groupleader");
            builder.Services.TryAddScoped<MenuJobChannelAuthority>();
            builder.Services.TryAddScoped<D365BulletinViewerSource>(provider =>
            {
                var deployment = provider.GetRequiredService<SchedulingOptions>();
                if (deployment.OrganizationId != settingsOrganization || deployment.Product != GoodShepherd2Product.Name)
                    throw new InvalidOperationException("佈告權威必須使用同一固定測試組織及產品。");
                return new D365BulletinViewerSource(provider.GetRequiredService<IDataverseConnectionManager>(),
                    provider.GetRequiredService<MenuJobChannelAuthority>(), deployment,
                    provider.GetRequiredService<LiffOptions>(), coworkerRole, leaderRole);
            });
            builder.Services.TryAddScoped<IBulletinViewerSource>(provider => provider.GetRequiredService<D365BulletinViewerSource>());
            var writer = builder.Configuration["Bulletin:RegistrationDraftWriterId"];
            if (writer is not null)
            {
                if (!Guid.TryParseExact(writer, "D", out var writerId) || writerId == Guid.Empty)
                    throw new InvalidOperationException("公告原註冊來源的寫入者設定無效。");
                builder.Services.TryAddScoped<IBulletinRegistrationOriginAuthority>(_ => new D365BulletinRegistrationOriginAuthority(writerId));
            }
            if (builder.Services.Any(descriptor => descriptor.ServiceType == typeof(IBulletinRegistrationOriginAuthority)))
            {
                builder.Services.TryAddEnumerable(ServiceDescriptor.Scoped<IBulletinPersonalNoticeSource, D365RegistrationApprovalNotices>());
                builder.Services.TryAddScoped<IBulletinReplySupplementSource, D365BulletinReplySupplementSource>();
            }
            if (builder.Services.Any(descriptor => descriptor.ServiceType == typeof(IBulletinReplySupplementSource)) &&
                builder.Services.Any(descriptor => descriptor.ServiceType == typeof(ICurrentTenantSelectionStore)))
                builder.Services.TryAddScoped<IBulletinReplyReader, D365BulletinReplyReader>();
            if (builder.Services.Any(descriptor => descriptor.ServiceType == typeof(IAccessPolicy)))
            {
                builder.Services.AddScoped(provider =>
                {
                    var deployment = provider.GetRequiredService<SchedulingOptions>();
                    if (deployment.OrganizationId != settingsOrganization || deployment.Product != GoodShepherd2Product.Name)
                        throw new InvalidOperationException("公告管理必須使用同一固定測試組織及產品。");
                    return new BulletinAdministration(provider.GetRequiredService<IAccessPolicy>(),
                        provider.GetRequiredService<IDataverseConnectionManager>(),
                        provider.GetRequiredService<TimeProvider>(), settingsOrganization);
                });
                builder.Services.AddSingleton(provider =>
                    new BulletinAdminTickets(provider.GetRequiredService<IDataProtectionProvider>(), settingsOrganization));
            }
        }
        if (settingsOrganization != Guid.Empty &&
            builder.Services.Any(descriptor => descriptor.ServiceType == typeof(IBulletinViewerSource)) &&
            builder.Services.Any(descriptor => descriptor.ServiceType == typeof(IDataverseConnectionManager)))
            builder.Services.TryAddScoped(provider => new D365BulletinReader(
                provider.GetRequiredService<IDataverseConnectionManager>(), settingsOrganization));

        if (builder.Services.Any(descriptor => descriptor.ServiceType == typeof(IBulletinReplyReader)) &&
            builder.Services.Any(descriptor => descriptor.ServiceType == typeof(IChannelCredentialSource)))
        {
            builder.Services.AddKeyedSingleton(BulletinLineReplySender.TransportKey, (_, _) => new SocketsHttpHandler
            {
                UseCookies = false,
                AllowAutoRedirect = false,
                ConnectTimeout = TimeSpan.FromSeconds(5),
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                MaxConnectionsPerServer = 16
            });
            builder.Services.TryAddScoped<IBulletinReplySender, BulletinLineReplySender>();
            builder.Services.TryAddEnumerable(ServiceDescriptor.Scoped<IChurchMessageHandler, BulletinReplyHandler>());
            builder.Services.TryAddKeyedSingleton(InviteRedeemLineReplySender.TransportKey, (_, _) => new SocketsHttpHandler
            {
                UseCookies = false,
                AllowAutoRedirect = false,
                ConnectTimeout = TimeSpan.FromSeconds(5),
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                MaxConnectionsPerServer = 16
            });
            builder.Services.TryAddScoped<IInviteRedeemReplySender, InviteRedeemLineReplySender>();
        }
        WeeklyHosting.Add(builder);
    }

    /// <summary>只在固定 goodshepherd20 且正式 F4 會友宮格服務可用時註冊 MemberBinding 交易 owner。</summary>
    internal static void AddMemberInvitePurposeHandler(WebApplicationBuilder builder)
    {
        var services = builder.Services;
        if (!services.Any(descriptor => descriptor.ServiceType == typeof(SchedulingOptions)) ||
            !services.Any(descriptor => descriptor.ServiceType == typeof(IDataverseConnectionManager)) ||
            !services.Any(descriptor => descriptor.ServiceType == typeof(IInviteScopeVerifier)) ||
            !services.Any(descriptor => descriptor.ServiceType == typeof(IInviteMessageRedemptionService)) ||
            !services.Any(descriptor => descriptor.ServiceType == typeof(IInviteWebhookScopeResolver)) ||
            services.LastOrDefault(descriptor => descriptor.ServiceType == typeof(IMenuSetService))?.ImplementationType !=
                typeof(MenuSetService) ||
            !Guid.TryParseExact(builder.Configuration["Channels:OrganizationId"], "D", out var organizationId) ||
            organizationId != VerseSeedImporter.TestOrganizationId)
            return;

        services.TryAddScoped<D365MemberInviteBindingStore>(provider =>
        {
            var deployment = provider.GetRequiredService<SchedulingOptions>();
            if (deployment.Product != GoodShepherd2Product.Name || deployment.OrganizationId != organizationId)
                throw new InvalidOperationException("會友邀請綁定只能使用固定 goodshepherd20 測試部署。");
            return new D365MemberInviteBindingStore(provider.GetRequiredService<IDataverseConnectionManager>(),
                provider.GetRequiredService<IInviteScopeVerifier>(), deployment,
                provider.GetRequiredService<TimeProvider>());
        });
        services.TryAddScoped<IMemberInviteBindingStore>(provider =>
            provider.GetRequiredService<D365MemberInviteBindingStore>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IInvitePurposeHandler, MemberInvitePurposeHandler>());
    }

    /// <summary>只在固定 goodshepherd20 且原事件 Reply 傳輸可用時註冊代註冊續作導引。</summary>
    private static void AddProxyRegistrationPurposeHandler(WebApplicationBuilder builder, Guid settingsOrganization)
    {
        var services = builder.Services;
        if (settingsOrganization != VerseSeedImporter.TestOrganizationId ||
            !services.Any(descriptor => descriptor.ServiceType == typeof(SchedulingOptions)) ||
            !services.Any(descriptor => descriptor.ServiceType == typeof(LiffOptions)) ||
            !services.Any(descriptor => descriptor.ServiceType == typeof(IDataProtectionProvider)) ||
            !services.Any(descriptor => descriptor.ServiceType == typeof(IProxyRegistrationDraftStore)) ||
            !services.Any(descriptor => descriptor.ServiceType == typeof(RegistrationReviewHandler)) ||
            !services.Any(descriptor => descriptor.ServiceType == typeof(IChannelCredentialSource)) ||
            !Guid.TryParseExact(builder.Configuration["Channels:OrganizationId"], "D", out var organizationId) ||
            organizationId != VerseSeedImporter.TestOrganizationId)
            return;

        services.TryAddKeyedSingleton(InviteRedeemLineReplySender.TransportKey, (_, _) => new SocketsHttpHandler
        {
            UseCookies = false,
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(5),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            MaxConnectionsPerServer = 16
        });
        services.TryAddScoped<IInviteRedeemReplySender, InviteRedeemLineReplySender>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IInvitePurposeHandler, ProxyRegistrationPurposeHandler>());
    }

    /// <summary>只有部署組態明確指向 goodshepherd20 時才註冊 G1-6 完整樹讀取器。</summary>
    private static void AddPastoralTreeReader(WebApplicationBuilder builder)
    {
        var services = builder.Services;
        if (!services.Any(descriptor => descriptor.ServiceType == typeof(SchedulingOptions)) ||
            !services.Any(descriptor => descriptor.ServiceType == typeof(IDataverseConnectionManager)) ||
            !Guid.TryParseExact(builder.Configuration["Channels:OrganizationId"], "D", out var organizationId) ||
            organizationId != VerseSeedImporter.TestOrganizationId)
            return;

        services.TryAddScoped<D365PastoralTreeReader>(provider =>
        {
            var deployment = provider.GetRequiredService<SchedulingOptions>();
            if (deployment.Product != GoodShepherd2Product.Name || deployment.OrganizationId != organizationId)
                throw new InvalidOperationException("牧養樹資料端必須與固定 goodshepherd20 測試部署相符。");
            return new D365PastoralTreeReader(provider.GetRequiredService<IDataverseConnectionManager>(), deployment);
        });
        services.TryAddScoped<IPastoralTreeReader>(provider => provider.GetRequiredService<D365PastoralTreeReader>());
    }

    /// <summary>固定 goodshepherd20 測試部署且授權、時鐘與 D365 租約前置齊備時，註冊小組代登 owner。</summary>
    private static void AddDailyProxyAttendance(WebApplicationBuilder builder)
    {
        var services = builder.Services;
        var configuredLiff = new LiffOptions(
            builder.Configuration["Liff:LoginChannelId"] ?? "",
            builder.Configuration["Liff:MessagingChannelKey"] ?? "",
            builder.Configuration["Liff:LiffId"] ?? "");
        var registeredLiff = services.FirstOrDefault(item => item.ServiceType == typeof(LiffOptions))?.ImplementationInstance
            as LiffOptions;
        if (!services.Any(item => item.ServiceType == typeof(SchedulingOptions)) ||
            !services.Any(item => item.ServiceType == typeof(IDataverseConnectionManager)) ||
            !services.Any(item => item.ServiceType == typeof(IChurchClock)) ||
            !services.Any(item => item.ServiceType == typeof(IAccessPolicy)) ||
            registeredLiff != configuredLiff || !configuredLiff.IsConfigured ||
            !Guid.TryParseExact(builder.Configuration["Channels:OrganizationId"], "D", out var organizationId) ||
            organizationId != VerseSeedImporter.TestOrganizationId)
            return;

        // 只在 F6 request scope 借用已驗身分。交易內以各原列版本防止權限及教會配發在讀寫之間變更。
        if (services.Any(item => item.ServiceType == typeof(GoodShepherd2LiffActorResolver)))
        {
            services.AddHttpContextAccessor();
            services.TryAddScoped<D365ProxyAttendanceAuthorityFenceReader>(provider =>
                new D365ProxyAttendanceAuthorityFenceReader(provider.GetRequiredService<IHttpContextAccessor>(),
                    provider.GetRequiredService<LiffOptions>(), provider.GetRequiredService<IChurchClock>(),
                    provider.GetRequiredService<GoodShepherd2LiffActorResolver>().GetVerifiedIdentity));
            services.TryAddScoped<ID365ProxyAttendanceAuthorityFenceReader>(provider =>
                provider.GetRequiredService<D365ProxyAttendanceAuthorityFenceReader>());
            services.TryAddScoped<ID365PrayerSubmissionAuthorityFenceReader>(provider =>
                provider.GetRequiredService<D365ProxyAttendanceAuthorityFenceReader>());
            services.TryAddScoped<IProxyAttendanceWriter>(provider => new D365ProxyAttendanceWriter(
                provider.GetRequiredService<IDataverseConnectionManager>(), provider.GetRequiredService<SchedulingOptions>(),
                provider.GetRequiredService<IChurchClock>(), provider.GetRequiredService<ID365ProxyAttendanceAuthorityFenceReader>(),
                D365ProxyAttendanceSchemaCapability.Verify));
        }

        if (!services.Any(item => item.ServiceType == typeof(IProxyAttendanceWriter)))
            return;

        services.TryAddScoped(provider => new ProxyAttendanceService(
            provider.GetRequiredService<IChurchClock>(), provider.GetRequiredService<IProxyAttendanceWriter>()));
        services.TryAddScoped<D365ProxyAttendanceOwner>(provider => new D365ProxyAttendanceOwner(
            provider.GetRequiredService<IDataverseConnectionManager>(),
            provider.GetRequiredService<SchedulingOptions>(),
            provider.GetRequiredService<LiffOptions>(),
            provider.GetRequiredService<IChurchClock>(),
            provider.GetRequiredService<IAccessPolicy>(),
            provider.GetRequiredService<ProxyAttendanceService>()));
        services.TryAddScoped<IDailyProxyAttendance>(provider =>
            provider.GetRequiredService<D365ProxyAttendanceOwner>());
    }

    /// <summary>只在固定 goodshepherd20、Published gate 依賴及提交時 authority reader 齊備時註冊 Prayer writer。</summary>
    private static void AddPrayerSubmission(WebApplicationBuilder builder)
    {
        var services = builder.Services;
        if (!services.Any(item => item.ServiceType == typeof(SchedulingOptions)) ||
            !services.Any(item => item.ServiceType == typeof(IDataverseConnectionManager)) ||
            !services.Any(item => item.ServiceType == typeof(IChurchClock)) ||
            !services.Any(item => item.ServiceType == typeof(ID365PrayerSubmissionAuthorityFenceReader)) ||
            !Guid.TryParseExact(builder.Configuration["Channels:OrganizationId"], "D", out var organizationId) ||
            organizationId != VerseSeedImporter.TestOrganizationId)
            return;

        services.TryAddScoped<D365PrayerSubmissionWriter>(provider => new D365PrayerSubmissionWriter(
            provider.GetRequiredService<IDataverseConnectionManager>(),
            provider.GetRequiredService<SchedulingOptions>(), provider.GetRequiredService<IChurchClock>(),
            provider.GetRequiredService<ID365PrayerSubmissionAuthorityFenceReader>()));
        services.TryAddScoped<IPrayerSubmissionWriter>(provider =>
            provider.GetRequiredService<D365PrayerSubmissionWriter>());
    }

    /// <summary>只接受部署明確指定的穩定 F8 角色代碼；空白停用該種受眾，無效格式拒絕啟動。</summary>
    private static string? ReadBulletinRoleCode(string? code)
    {
        if (string.IsNullOrEmpty(code))
            return null;
        if (code.Length > 64 || code.Any(character => !(char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-')))
            throw new InvalidOperationException("佈告受眾的角色代碼格式無效。");
        return code;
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

            services.AddScoped(provider => new MenuMemberSwitchOperation(
                provider.GetRequiredService<MenuJobChannelAuthority>(), provider.GetRequiredService<MenuJobMemberRoster>(), code));
            services.AddScoped<IMenuMemberSwitchOperation>(provider => provider.GetRequiredService<MenuMemberSwitchOperation>());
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
        if (services.Any(descriptor => descriptor.ServiceType == typeof(MenuMemberSwitchOperation)))
            services.TryAddScoped<IRoleMenuSyncSwitch, RoleMenuSyncSwitch>();
    }

    /// <summary>組合明確啟用的追蹤發布，不開 SQL 或建立資料表。發布及續排必須使用同一固定組織。</summary>
    private static void AddLogoUpload(WebApplicationBuilder builder, Guid organization)
    {
        if (!builder.Configuration.GetValue<bool>("ChurchLogo:UploadEnabled"))
            return;

        var services = builder.Services;
        if (organization == Guid.Empty || !services.Any(descriptor => descriptor.ServiceType == typeof(TenantSettingsHostService)) ||
            !services.Any(descriptor => descriptor.ServiceType == typeof(AssetOptions)) ||
            !services.Any(descriptor => descriptor.ServiceType == typeof(IPublicAssetStore)) ||
            !services.Any(descriptor => descriptor.ServiceType == typeof(IMenuBuildJobOperations)) ||
            !services.Any(descriptor => descriptor.ServiceType == typeof(IMenuBuildCapacity)) ||
            !Guid.TryParseExact(builder.Configuration["Scheduling:OrganizationId"], "D", out var schedulingOrganization) ||
            schedulingOrganization != organization)
            throw new InvalidOperationException("Logo 上傳需要同組織的 F7、F8 及 F4 宮格部署。");

        var sql = new SqlConnectionStringBuilder(builder.Configuration.GetConnectionString("Platform"))
        {
            ApplicationName = "SpeechMessage.GoodShepherd2.TrackedLogo",
            ConnectTimeout = 5,
            ConnectRetryCount = 0,
            Enlist = false,
            Pooling = false
        };
        if (sql.InitialCatalog != "GoodShepherd2Platform" || sql.Encrypt == SqlConnectionEncryptOption.Optional ||
            sql.TrustServerCertificate)
            throw new InvalidOperationException("Logo 上傳需要專用加密的平台 SQL 連線。");
        var connectionString = sql.ConnectionString;
        var reclaimOptions = builder.Configuration.GetSection("ChurchLogo:Reclaim").Get<TrackedLogoReclaimOptions>()
            ?? new TrackedLogoReclaimOptions();
        reclaimOptions.Validate();
        services.AddDataProtection();
        services.AddSingleton(provider => new LogoUploadTickets(provider.GetRequiredService<IDataProtectionProvider>(), organization));
        services.AddSingleton(new SqlTrackedLogoRegistry(() => new SqlConnection(connectionString)));
        services.AddSingleton(provider => new TrackedLogoFileGate(provider.GetRequiredService<AssetOptions>()));
        services.AddSingleton(reclaimOptions);
        services.AddScoped<TrackedLogoReclaimSchedule>();
        services.AddScoped<TrackedLogoReclaimer>();
        services.AddScoped<IScheduledJobHandler, TrackedLogoReclaimJob>();
        services.AddScoped(provider => new LogoChangeHandler(provider.GetRequiredService<IPublicAssetStore>(),
            provider.GetRequiredService<TrackedLogoFileGate>(), provider.GetRequiredService<TrackedLogoReclaimSchedule>()));
        services.AddScoped(provider => new ChurchLogoReferenceAuthority(provider.GetRequiredService<IDataverseConnectionManager>(),
            organization, provider.GetRequiredService<AssetOptions>()));
        services.TryAddScoped<MenuJobChannelAuthority>();
        services.AddScoped<LogoUploadServices>();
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

    /// <summary>已有正式權威與 F4 接點才組裝偵測；未定門檻由部署明填，空值不得啟用或造成假缺席。</summary>
    private static void AddCareDetection(WebApplicationBuilder builder)
    {
        var services = builder.Services;
        if (!services.Any(item => item.ServiceType == typeof(ICareDetectionSource)) ||
            !services.Any(item => item.ServiceType == typeof(ICareTaskTransactions)) ||
            !services.Any(item => item.ServiceType == typeof(SchedulingOptions)) ||
            !services.Any(item => item.ServiceType == typeof(IJobScheduler)) ||
            !services.Any(item => item.ServiceType == typeof(IChurchClock)))
            return;

        var config = builder.Configuration.GetSection("Care:Detection");
        var configuredValues = new[]
        {
            config["RecentWeeks"], config["BaselineWeeks"],
            config["MinimumFrequencyDropPercentagePoints"], config["NewVisitorFollowUpWeeks"]
        };
        if (configuredValues.All(string.IsNullOrWhiteSpace))
            return;

        var recent = config.GetValue<int>("RecentWeeks");
        var baseline = config.GetValue<int>("BaselineWeeks");
        var drop = config.GetValue<decimal>("MinimumFrequencyDropPercentagePoints");
        var followUp = config.GetValue<int>("NewVisitorFollowUpWeeks");
        if (recent is < 1 or > 11 || baseline is < 1 or > 11 || recent + baseline > 12 ||
            drop is <= 0 or > 100 || followUp is < 1 or > 11)
            throw new InvalidOperationException("關懷偵測需明確且有效的伺服器門檻設定。");
        var policy = new CareDetectionPolicy(recent, baseline, drop, followUp);
        services.TryAddScoped<CareTaskService>();
        services.TryAddScoped(provider => new CareDetectionSchedule(provider.GetRequiredService<SchedulingOptions>().OrganizationId,
            provider.GetRequiredService<IChurchClock>(), provider.GetRequiredService<IJobScheduler>()));
        services.AddScoped<IScheduledJobHandler>(provider => new CareDetectionHandler(
            provider.GetRequiredService<SchedulingOptions>().OrganizationId, provider.GetRequiredService<IChurchClock>(),
            provider.GetRequiredService<ICareDetectionSource>(), provider.GetRequiredService<CareTaskService>(), policy));
    }

    /// <summary>
    /// 只在核定測試部署接通兩類 F4 後續作業。此方法必須在候選交易註冊前執行，
    /// 避免已登記的耐久工作由僅能讀 metadata 的候選消費。
    /// </summary>
    private static void AddCareFollowUp(WebApplicationBuilder builder)
    {
        var services = builder.Services;
        if (!Guid.TryParseExact(builder.Configuration["Channels:OrganizationId"], "D", out var organizationId) ||
            organizationId != D365CareSchemaCapability.GoodsShepherd20Organization)
            return;
        if (services.Any(item => item.ServiceType == typeof(ICareFollowUpEventAuthority)) &&
            services.Any(item => item.ServiceType == typeof(IDataverseConnectionManager)) &&
            services.Any(item => item.ServiceType == typeof(IAccessGroupSource)) &&
            services.Any(item => item.ServiceType == typeof(IAccessPolicy)) &&
            services.Any(item => item.ServiceType == typeof(SchedulingOptions)))
            services.TryAddScoped<ICareFollowUpWorkSource, D365CareFollowUpWorkSource>();

        if (!services.Any(item => item.ServiceType == typeof(ICareFollowUpWorkSource)) ||
            !services.Any(item => item.ServiceType == typeof(ICareTaskTransactions)) ||
            !services.Any(item => item.ServiceType == typeof(IJobScheduler)) ||
            !services.Any(item => item.ServiceType == typeof(IClock)) ||
            !services.Any(item => item.ServiceType == typeof(IChurchClock)) ||
            !services.Any(item => item.ServiceType == typeof(SchedulingOptions)))
            return;

        AddCareTaskOperations(services);
        services.TryAddScoped(provider => new CareFollowUpSchedule(RequireDeployment(provider),
            provider.GetRequiredService<IJobScheduler>()));
        services.AddScoped<IScheduledJobHandler>(provider => new CareEscalationF4Handler(RequireDeployment(provider),
            provider.GetRequiredService<ICareFollowUpWorkSource>(), provider.GetRequiredService<CareEscalationJob>()));
        services.AddScoped<IScheduledJobHandler>(provider => new CareAutoCloseF4Handler(RequireDeployment(provider),
            provider.GetRequiredService<ICareFollowUpWorkSource>(), provider.GetRequiredService<CareAutoCloseHandler>()));

        // 真正使用的是不可變部署快照，僅 Channels 組態命中不能讓其他產品或組織執行工作。
        static Guid RequireDeployment(IServiceProvider provider)
        {
            var deployment = provider.GetRequiredService<SchedulingOptions>();
            if (deployment.Product != GoodShepherd2Product.Name ||
                deployment.OrganizationId != D365CareSchemaCapability.GoodsShepherd20Organization)
                throw new InvalidOperationException("關懷後續工作只能使用固定 goodshepherd20 測試部署。");
            return deployment.OrganizationId;
        }
    }

    /// <summary>只在 Host 已提供原子 Care 交易與各自時鐘時註冊純 Core 操作服務，不建立或登記 F4 工作。</summary>
    private static void AddCareTaskOperations(IServiceCollection services)
    {
        if (!services.Any(item => item.ServiceType == typeof(ICareTaskTransactions)))
            return;

        if (services.Any(item => item.ServiceType == typeof(IClock)))
            services.TryAddScoped<CareEscalationJob>();
        if (services.Any(item => item.ServiceType == typeof(IChurchClock)))
            services.TryAddScoped<CareAutoCloseHandler>();
    }

    /// <summary>僅在固定 goodshepherd20 測試組織註冊 Care 資料介面；每個 adapter 仍以 Published metadata 與權威缺件 fail closed。這些候選於 F4 檢查後加入，以免正常啟動依賴尚未適用的偵測組態。</summary>
    private static void AddCareDataAdapters(WebApplicationBuilder builder)
    {
        var services = builder.Services;
        if (!services.Any(item => item.ServiceType == typeof(SchedulingOptions)) ||
            !services.Any(item => item.ServiceType == typeof(IDataverseConnectionManager)) ||
            !Guid.TryParseExact(builder.Configuration["Channels:OrganizationId"], "D", out var organizationId) ||
            organizationId != D365CareSchemaCapability.GoodsShepherd20Organization)
            return;

        services.TryAddScoped<D365CareTaskTransactions>(provider => new D365CareTaskTransactions(
            provider.GetRequiredService<IDataverseConnectionManager>(), provider.GetRequiredService<SchedulingOptions>()));
        services.TryAddScoped<ICareTaskTransactions>(provider => provider.GetRequiredService<D365CareTaskTransactions>());
        if (services.Any(item => item.ServiceType == typeof(IChurchClock)))
            services.TryAddScoped<CareTaskService>();
        services.TryAddScoped<D365CareOperations>(provider => new D365CareOperations(
            provider.GetRequiredService<IDataverseConnectionManager>(), provider.GetRequiredService<SchedulingOptions>(),
            provider.GetService<IAccessPolicy>(), provider.GetService<IAccessGroupSource>(),
            provider.GetService<CareTaskService>()));
        services.TryAddScoped<ICareOperations>(provider => provider.GetRequiredService<D365CareOperations>());
        services.TryAddScoped<D365CareDispatchAuthority>(provider => new D365CareDispatchAuthority(
            provider.GetRequiredService<IDataverseConnectionManager>(), provider.GetRequiredService<SchedulingOptions>(),
            provider.GetService<ICareOperations>(), provider.GetService<MenuJobChannelAuthority>(),
            provider.GetService<LiffOptions>()));
        services.TryAddScoped<ICareDispatchAuthority>(provider => provider.GetRequiredService<D365CareDispatchAuthority>());
    }

    /// <summary>只在核定 goodshepherd20 測試組織註冊唯讀關懷來源；交易權威缺席時不會啟用 F4 handler。</summary>
    private static void AddCareDetectionSource(WebApplicationBuilder builder)
    {
        var services = builder.Services;
        if (!services.Any(item => item.ServiceType == typeof(SchedulingOptions)) ||
            !services.Any(item => item.ServiceType == typeof(IDataverseConnectionManager)) ||
            !services.Any(item => item.ServiceType == typeof(IChurchClock)) ||
            !Guid.TryParseExact(builder.Configuration["Channels:OrganizationId"], "D", out var organizationId) ||
            organizationId != D365CareSchemaCapability.GoodsShepherd20Organization)
            return;

        services.TryAddScoped<ICareDetectionSource>(provider =>
        {
            var deployment = provider.GetRequiredService<SchedulingOptions>();
            if (deployment.Product != GoodShepherd2Product.Name || deployment.OrganizationId != organizationId)
                throw new InvalidOperationException("關懷來源僅能使用固定 goodshepherd20 測試部署。");
            return new D365CareDetectionSource(provider.GetRequiredService<IDataverseConnectionManager>(),
                deployment, provider.GetRequiredService<IChurchClock>());
        });
    }

    /// <summary>只在固定 goodshepherd20 註冊 Calendar viewer/read 與 D365 writer；缺正式同交易來源 fence 時 writer 仍解析得到，但其資料操作 fail closed。</summary>
    private static void AddCalendarAuthority(WebApplicationBuilder builder)
    {
        var services = builder.Services;
        if (!services.Any(item => item.ServiceType == typeof(SchedulingOptions)) ||
            !services.Any(item => item.ServiceType == typeof(LiffOptions)) ||
            !services.Any(item => item.ServiceType == typeof(IDataverseConnectionManager)) ||
            !Guid.TryParseExact(builder.Configuration["Channels:OrganizationId"], "D", out var organizationId) ||
            organizationId != D365CalendarAuthority.GoodsShepherd20Organization)
            return;

        // 已驗身分與原通道必須由本次 scope 提供，缺少交易權威時不可開啟排程。
        if (services.Any(item => item.ServiceType == typeof(IReminderCommitAuthority)))
            services.TryAddScoped<IReminderDeliveryStore, D365ReminderDeliveryStore>();

        services.TryAddScoped<D365CalendarAuthority>(provider =>
        {
            var deployment = provider.GetRequiredService<SchedulingOptions>();
            if (deployment.Product != GoodShepherd2Product.Name || deployment.OrganizationId != organizationId)
                throw new InvalidOperationException("日曆權威僅能使用固定 goodshepherd20 測試部署。");
            return new D365CalendarAuthority(provider.GetRequiredService<IDataverseConnectionManager>(), deployment);
        });
        services.TryAddScoped<ICalendarViewerAuthority>(provider =>
            provider.GetRequiredService<D365CalendarAuthority>());
        services.TryAddScoped<ICalendarReadAuthority>(provider =>
            provider.GetRequiredService<D365CalendarAuthority>());
        if (services.Any(item => item.ServiceType == typeof(IChurchClock)))
        {
            services.TryAddScoped<ICalendarEventWriter>(provider => new D365CalendarEventWriter(
                provider.GetRequiredService<IDataverseConnectionManager>(), provider.GetRequiredService<SchedulingOptions>(),
                provider.GetRequiredService<IChurchClock>(), provider.GetService<ICalendarProjectionCommitFence>()));
            services.TryAddScoped<IBlockedDateWriter>(provider => new D365BlockedDateWriter(
                provider.GetRequiredService<IDataverseConnectionManager>(), provider.GetRequiredService<SchedulingOptions>(),
                provider.GetService<ICalendarProjectionCommitFence>()));
        }
    }

    /// <summary>只在同時有已驗工作來源、批次 store 和原 F5 回執的核定測試組織啟用 F4 接點。</summary>
    private static void AddCalendarNotifications(WebApplicationBuilder builder)
    {
        var services = builder.Services;
        if (!Guid.TryParseExact(builder.Configuration["Channels:OrganizationId"], "D", out var organization) ||
            organization != D365CalendarAuthority.GoodsShepherd20Organization ||
            !services.Any(item => item.ServiceType == typeof(SchedulingOptions)) ||
            !services.Any(item => item.ServiceType == typeof(IJobScheduler)) ||
            !services.Any(item => item.ServiceType == typeof(IChurchClock)) ||
            !services.Any(item => item.ServiceType == typeof(ICalendarNotificationWorkSource)) ||
            !services.Any(item => item.ServiceType == typeof(IReminderDeliveryStore)) ||
            !services.Any(item => item.ServiceType == typeof(IReminderDeliveryGateway)))
            return;

        services.TryAddScoped<ReminderDispatchJob>();
        services.TryAddScoped<CancellationNotice>();
        services.TryAddScoped<CalendarNotificationSchedule>();
        services.AddScoped<IScheduledJobHandler>(provider =>
            CreateCalendarNotificationJob(provider, CalendarNotificationKind.Reminder));
        services.AddScoped<IScheduledJobHandler>(provider =>
            CreateCalendarNotificationJob(provider, CalendarNotificationKind.Cancellation));
    }

    /// <summary>解析時再比對實際排程組織，確保公開設定與排程器的固定組織沒有分歧。</summary>
    private static CalendarNotificationJob CreateCalendarNotificationJob(IServiceProvider provider, CalendarNotificationKind kind)
    {
        var deployment = provider.GetRequiredService<SchedulingOptions>();
        if (deployment.Product != GoodShepherd2Product.Name ||
            deployment.OrganizationId != D365CalendarAuthority.GoodsShepherd20Organization)
            throw new InvalidOperationException("日曆通知只允許固定 goodshepherd20 排程。");
        return new CalendarNotificationJob(kind, provider.GetRequiredService<ICalendarNotificationWorkSource>(),
            provider.GetRequiredService<ReminderDispatchJob>(), provider.GetRequiredService<CancellationNotice>());
    }

    /// <summary>
    /// 只有固定部署、F8 Care 操作、教會 Channel／LIFF 權威及唯一 F5 閘道都有配置時才提供關懷派送。每次工作由 F4 建立 scope，
    /// 解析後自動歸還借用依賴。未接真實權威時不使用離線資料，也不留下等待實作的後備通知。
    /// </summary>
    private static void AddCareDispatch(WebApplicationBuilder builder)
    {
        var services = builder.Services;
        if (!services.Any(item => item.ServiceType == typeof(ICareDispatchAuthority)) ||
            !services.Any(item => item.ServiceType == typeof(ICareOperations)) ||
            !services.Any(item => item.ServiceType == typeof(MenuJobChannelAuthority)) ||
            !services.Any(item => item.ServiceType == typeof(LiffOptions)) ||
            !services.Any(item => item.ServiceType == typeof(SchedulingOptions)) ||
            !services.Any(item => item.ServiceType == typeof(ILinePushGateway)) ||
            !Guid.TryParseExact(builder.Configuration["Channels:OrganizationId"], "D", out var organizationId) ||
            organizationId != D365CareSchemaCapability.GoodsShepherd20Organization)
            return;

        services.AddScoped<IScheduledJobHandler>(provider => new CareDispatchJob(
            RequireDeployment(provider, organizationId),
            provider.GetRequiredService<ICareDispatchAuthority>(), provider.GetRequiredService<ILinePushGateway>()));

        static Guid RequireDeployment(IServiceProvider provider, Guid expectedOrganizationId)
        {
            var deployment = provider.GetRequiredService<SchedulingOptions>();
            if (deployment.Product != GoodShepherd2Product.Name ||
                deployment.OrganizationId != expectedOrganizationId ||
                deployment.OrganizationId != D365CareSchemaCapability.GoodsShepherd20Organization)
                throw new InvalidOperationException("關懷派送只能使用核定 goodshepherd20 測試部署。");
            return deployment.OrganizationId;
        }
    }

    /// <summary>先提供固定組織的 fail-closed 日額度資料介面，供後續 GreetingHosting 做完整 owner readiness 檢查。</summary>
    private static void AddGreetingD365CapStore(WebApplicationBuilder builder)
    {
        var services = builder.Services;
        if (!services.Any(item => item.ServiceType == typeof(SchedulingOptions)) ||
            !services.Any(item => item.ServiceType == typeof(IDataverseConnectionManager)) ||
            !Guid.TryParseExact(builder.Configuration["Channels:OrganizationId"], "D", out var organizationId) ||
            organizationId != D365GreetingSchemaCapability.GoodsShepherd20Organization)
            return;

        services.TryAddScoped<D365GreetingCapStore>(provider => new D365GreetingCapStore(
            provider.GetRequiredService<IDataverseConnectionManager>(), provider.GetRequiredService<SchedulingOptions>()));
        services.TryAddScoped<IGreetingCapStore>(provider => provider.GetRequiredService<D365GreetingCapStore>());
    }

    /// <summary>GreetingHosting readiness 完成後才補上唯讀 authority 與 delivery candidates；缺件不會誤啟 F4。</summary>
    private static void AddGreetingD365Adapter(WebApplicationBuilder builder)
    {
        var services = builder.Services;
        if (!services.Any(item => item.ServiceType == typeof(SchedulingOptions)) ||
            !services.Any(item => item.ServiceType == typeof(IDataverseConnectionManager)) ||
            !services.Any(item => item.ServiceType == typeof(IChurchClock)) ||
            !Guid.TryParseExact(builder.Configuration["Channels:OrganizationId"], "D", out var organizationId) ||
            organizationId != D365GreetingSchemaCapability.GoodsShepherd20Organization)
            return;

        services.TryAddScoped<D365GreetingAdapterCandidate>(provider => new D365GreetingAdapterCandidate(
            provider.GetRequiredService<IDataverseConnectionManager>(), provider.GetRequiredService<SchedulingOptions>(),
            provider.GetRequiredService<IChurchClock>()));
        services.TryAddScoped<IGreetingPlanAuthority>(provider =>
            provider.GetRequiredService<D365GreetingAdapterCandidate>());
        services.TryAddScoped<IGreetingAuthority>(provider =>
            provider.GetRequiredService<D365GreetingAdapterCandidate>());
        services.TryAddScoped<IGreetingDelivery>(provider =>
            provider.GetRequiredService<D365GreetingAdapterCandidate>());
    }

    /// <summary>只在固定 goodshepherd20 註冊 CR-B-013 帳期投影候選；每次資料列寫入前仍須通過已發布 metadata gate。</summary>
    private static void AddBillingInvoiceStatusStore(WebApplicationBuilder builder)
    {
        var services = builder.Services;
        if (!services.Any(item => item.ServiceType == typeof(SchedulingOptions)) ||
            !services.Any(item => item.ServiceType == typeof(IDataverseConnectionManager)) ||
            !Guid.TryParseExact(builder.Configuration["Channels:OrganizationId"], "D", out var organizationId) ||
            organizationId != D365BillingInvoiceStatusSchemaCapability.GoodsShepherd20Organization)
            return;

        services.TryAddScoped<D365BillingInvoiceStatusStore>(provider =>
        {
            var deployment = provider.GetRequiredService<SchedulingOptions>();
            if (deployment.Product != GoodShepherd2Product.Name || deployment.OrganizationId != organizationId)
                throw new InvalidOperationException("帳期發票狀態只允許固定 goodshepherd20 測試部署。");
            return new D365BillingInvoiceStatusStore(provider.GetRequiredService<IDataverseConnectionManager>(), deployment);
        });
        services.TryAddScoped<IBillingInvoiceStatusStore>(provider =>
            provider.GetRequiredService<D365BillingInvoiceStatusStore>());
    }

    /// <summary>借用既有驗簽分派、原事件 Reply 與名額權威，只有正式交易已組裝才註冊服事回覆。</summary>
    private static void AddServiceInvitations(IServiceCollection services)
    {
        if (!services.Any(item => item.ServiceType == typeof(IServiceSlotStore)) ||
            !services.Any(item => item.ServiceType == typeof(IServiceInvitationReplyAuthority)) ||
            !services.Any(item => item.ServiceType == typeof(IServiceInvitationReplySender)) ||
            !services.Any(item => item.ServiceType == typeof(IChurchClock)))
            return;

        services.TryAddScoped<InvitationFlow>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IChurchMessageHandler, ServicePostbackHandler>());
    }

    /// <summary>只在固定 goodshepherd20 且具備 Dataverse manager 時註冊 G3-3 名額 adapter。</summary>
    private static void AddServiceSlotStore(WebApplicationBuilder builder)
    {
        var services = builder.Services;
        if (!services.Any(item => item.ServiceType == typeof(SchedulingOptions)) ||
            !services.Any(item => item.ServiceType == typeof(IDataverseConnectionManager)) ||
            !Guid.TryParseExact(builder.Configuration["Channels:OrganizationId"], "D", out var organizationId) ||
            organizationId != D365ServiceSlotStore.GoodsShepherd20Organization)
            return;

        services.TryAddScoped<D365ServiceSlotStore>(provider => new D365ServiceSlotStore(
            provider.GetRequiredService<IDataverseConnectionManager>(),
            provider.GetRequiredService<SchedulingOptions>()));
        services.TryAddScoped<IServiceSlotStore>(provider =>
            provider.GetRequiredService<D365ServiceSlotStore>());
    }

    /// <summary>教會時鐘已提供時註冊純服事順位規劃器；不啟用資料讀取、持久寫入、邀請或 F4 工作。</summary>
    private static void AddServicePlanning(IServiceCollection services)
    {
        if (!services.Any(item => item.ServiceType == typeof(IChurchClock)))
            return;

        services.TryAddScoped<ConflictChecker>();
        services.TryAddScoped<CandidatePlanner>();
    }

    /// <summary>只在固定 goodshepherd20 測試 Host 提供服事預設 store，不補足名額或 F4 權威。</summary>
    private static void AddServiceDefaultsStore(WebApplicationBuilder builder)
    {
        var services = builder.Services;
        if (!services.Any(item => item.ServiceType == typeof(SchedulingOptions)) ||
            !services.Any(item => item.ServiceType == typeof(IDataverseConnectionManager)) ||
            !Guid.TryParseExact(builder.Configuration["Channels:OrganizationId"], "D", out var organizationId) ||
            organizationId != D365GreetingSchemaCapability.GoodsShepherd20Organization)
            return;

        services.TryAddScoped<D365ServiceDefaultsStore>(provider => new D365ServiceDefaultsStore(
            provider.GetRequiredService<IDataverseConnectionManager>(), provider.GetRequiredService<SchedulingOptions>()));
        services.TryAddScoped<IServiceDefaultsStore>(provider => provider.GetRequiredService<D365ServiceDefaultsStore>());
        if (services.Any(item => item.ServiceType == typeof(IAccessPolicy)) &&
            services.Any(item => item.ServiceType == typeof(LiffOptions)))
            services.TryAddScoped<IServiceAdministrationAuthority>(provider => new D365ServiceAdministrationAuthority(
                provider.GetRequiredService<IAccessPolicy>(), provider.GetRequiredService<IDataverseConnectionManager>(),
                provider.GetRequiredService<SchedulingOptions>(), provider.GetRequiredService<LiffOptions>()));
    }

    /// <summary>只在固定測試組織且 F4、原工作來源與派送權威同時齊備時啟用四種服事通知。</summary>
    private static void AddServiceNotifications(WebApplicationBuilder builder)
    {
        var services = builder.Services;
        if (!Guid.TryParseExact(builder.Configuration["Channels:OrganizationId"], "D", out var organization) ||
            organization != ServiceNoticeJob.ApprovedOrganizationId ||
            !services.Any(item => item.ServiceType == typeof(SchedulingOptions)) ||
            !services.Any(item => item.ServiceType == typeof(IJobScheduler)) ||
            !services.Any(item => item.ServiceType == typeof(IChurchClock)) ||
            !services.Any(item => item.ServiceType == typeof(IServiceNoticeWorkSource)) ||
            !services.Any(item => item.ServiceType == typeof(IServiceNotificationOwner)))
            return;

        services.TryAddScoped<ServiceNoticeSchedule>();
        foreach (var kind in Enum.GetValues<ServiceNoticeKind>())
            services.AddScoped<IScheduledJobHandler>(provider => CreateServiceNoticeJob(provider, kind));
    }

    /// <summary>產生特定用途的工作，解析時再核對 F4 實際部署產品與組織。</summary>
    private static ServiceNoticeJob CreateServiceNoticeJob(IServiceProvider provider, ServiceNoticeKind kind)
    {
        var deployment = provider.GetRequiredService<SchedulingOptions>();
        if (deployment.Product != GoodShepherd2Product.Name || deployment.OrganizationId != ServiceNoticeJob.ApprovedOrganizationId)
            throw new InvalidOperationException("服事通知只允許固定 goodshepherd20 排程。");

        return new ServiceNoticeJob(kind, provider.GetRequiredService<IServiceNoticeWorkSource>(),
            provider.GetRequiredService<IServiceNotificationOwner>(), provider.GetRequiredService<IChurchClock>());
    }

    /// <summary>線 B 映射經 LIFF 驗證的教會 QR、設定、標誌上傳、會友註冊及佈告路由。</summary>
    /// <param name="endpoints">Program.BuildApplication 建立的 endpoint builder。</param>
    public static void MapLaneB(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        AdminHandoverEndpoints.Map(endpoints);
        ChurchQrEndpoints.MapEndpoints(endpoints);
        SettingsEndpoints.MapEndpoints(endpoints);
        LogoUploadEndpoints.MapEndpoints(endpoints);
        RegisterEndpoints.MapEndpoints(endpoints);
        DailyEndpoints.MapEndpoints(endpoints);
        CareEndpoints.MapEndpoints(endpoints);
        CalendarEndpoints.MapEndpoints(endpoints);
        ServiceAdminEndpoints.MapEndpoints(endpoints);
        ServiceDashboardEndpoints.MapEndpoints(endpoints);
        BulletinReadEndpoints.MapEndpoints(endpoints);
        BulletinAdminEndpoints.MapEndpoints(endpoints);
    }
}
