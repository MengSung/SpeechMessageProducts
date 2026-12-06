/*
檔案整體說明
目的與定位：好牧人 2.0 G2-2 唯一的 Web／F4 接線。重用同一 Host 連線、時鐘和
排程的所有權，未提供正式資料端時拒絕週報，沒有記憶體後備資料庫。
主要功能與流程：從固定部署檢查有效組織。原出席讀端與歷史 List 權威對照均可解析時
才能註冊 scoped 出席轉接。僅在正式資料端完整時註冊 F4 排程處理器。
週六截止後在台北 00:05 由 F4 執行組織層入口，再向各已驗教會排入自己期別的單次工作。
使用邊界與維護：名冊只活一個 F4 工作，最大一千個教會，先驗整份名冊再逐筆排程。
排程 scope、產品、tenant、期別及 payload 均重驗，同鍵符合 F4 原有唯一性。
所有背景執行、SQL、關機取消、告警、資源排空都沿用 F4。啟動瞬間的明確異常先交
共用 diagnostics，再向上拋出；本檔不建立 timer、LINE client 或其他容器。
*/
using Microsoft.Extensions.DependencyInjection.Extensions;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd.Core.Pastoral;
using SpeechMessageProducts.GoodShepherd.Core.WeeklyRollup;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessageProducts.GoodShepherd2.Web.Weekly;

/// <summary>以正式部署組織即時取得具測試執行資格的教會，名冊來源需逐列核對其範圍。</summary>
internal interface IWeeklyTenantDirectory
{
    /// <summary>返回該組織已授權執行週報的完整教會名冊，來源須自行歸還資料租約。</summary>
    Task<IReadOnlyList<WeeklyScope>> ReadAsync(Guid organization, CancellationToken cancellationToken);
}

/// <summary>利用現有 Host 與 F4 owner，依正式資料端配置控制 G2-2 的使用範圍。</summary>
internal static class WeeklyHosting
{
    /// <summary>從唯一 Host builder 讀固定設定並在所有產品組合完成後，配置可用的服務。</summary>
    internal static void Add(WebApplicationBuilder builder)
    {
        if (builder.Configuration["Scheduling:OrganizationId"] is not { } configured) return;
        if (!Guid.TryParseExact(configured, "D", out var organization) || organization == Guid.Empty)
            throw new InvalidOperationException("週報需要有效的固定部署組織。");
        if (builder.Configuration["Channels:OrganizationId"] is { } channelOrganization &&
            (!Guid.TryParseExact(channelOrganization, "D", out var channels) || channels != organization))
            throw new InvalidOperationException("週報排程與 Channel 的部署組織必須相同。");

        builder.Host.ConfigureContainer<IServiceCollection>((_, services) =>
        {
            services.TryAddSingleton(new WeeklyDeployment(organization));
            AddAvailableDependencies(services);
        });
    }

    /// <summary>只組合完整依賴；測試可明確提供純值假實作，產品缺正式依賴時不自動替代。</summary>
    private static void AddAvailableDependencies(IServiceCollection services)
    {
        bool Has<T>() => services.Any(descriptor => descriptor.ServiceType == typeof(T) && !descriptor.IsKeyedService);
        if (Has<IAttendanceQuery>() && Has<IWeeklyAttendanceListMappingSource>())
            services.TryAddScoped<IWeeklyAttendanceQuery, WeeklyAttendanceQueryAdapter>();
        if (Has<IPastoralTreeReader>() && Has<IWeeklyReportStore>() && Has<IWeeklyAttendanceQuery>() && Has<IChurchClock>())
            services.TryAddScoped<WeeklyReportService>();
        if (Has<IWeeklySnapshotStore>())
            services.TryAddScoped<PastorDashboardQuery>();
        if (Has<IWeeklyAreaRecipientAuthority>() && Has<LineMessagingProcessor.Core.Gateway.ILinePushGateway>())
            services.TryAddScoped<IWeeklyAreaReportSender, WeeklyAreaLineSender>();

        if (!Has<IWeeklyReportStore>() || !Has<IWeeklyAttendanceQuery>() || !Has<IWeeklySnapshotStore>() ||
            !Has<IWeeklyAreaDirectory>() || !Has<IWeeklyAreaReportSender>() || !Has<IWeeklyTenantDirectory>() ||
            !Has<IChurchClock>() || !Has<IJobScheduler>())
            return;

        services.TryAddSingleton<WeeklyRollupGate>();
        services.TryAddScoped<WeeklyRollupJob>();
        services.TryAddScoped<AreaLeaderReportJob>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IScheduledJobHandler, WeeklyScheduleJob>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IScheduledJobHandler, WeeklyPublishJob>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, WeeklyScheduleRegistration>());
    }
}

/// <summary>以穩定組織鍵建立 F4 週期定義，沒有本服務擁有的背景工作或連線。</summary>
/// <param name="deployment">固定產品的正式組織。</param>
/// <param name="scheduler">Host 現有的 F4 持久化排程。</param>
/// <param name="diagnostics">Host 共用的告警所有者。</param>
internal sealed class WeeklyScheduleRegistration(WeeklyDeployment deployment, IJobScheduler scheduler,
    ExceptionDiagnostics diagnostics) : IHostedService
{
    /// <summary>只註冊唯一週期定義，台北週六 00:05 取得上一個已截止週；錯過排程由 F4 管理。</summary>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await scheduler.ScheduleRecurringAsync(new JobKey(GoodShepherd2Product.Name, WeeklyScheduleJob.JobName, "weekly"),
                "5 0 * * 6", "Asia/Taipei", new JobScope(GoodShepherd2Product.Name, deployment.Organization, null),
                "{}", cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            diagnostics.Report(exception, "GoodShepherd2.Weekly.Register", cancellationToken);
            throw;
        }
    }

    /// <summary>既有 F4 擁有執行與排空，關機不刪除持久化週期定義或另啟工作。</summary>
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>F4 組織層 handler，按已驗名冊以固定期別鍵排入各教會工作。</summary>
/// <param name="deployment">唯一本機產品部署中的組織。</param>
/// <param name="directory">借用較短生命週期的正式測試教會名冊。</param>
/// <param name="scheduler">借入現有 F4 owner。</param>
/// <param name="clock">以同一 UTC 瞬間計算名冊週鍵。</param>
internal sealed class WeeklyScheduleJob(WeeklyDeployment deployment, IWeeklyTenantDirectory directory,
    IJobScheduler scheduler, IChurchClock clock) : IScheduledJobHandler
{
    /// <summary>固定 F4 週期工作名稱，不能由使用者或任務本文選擇。</summary>
    internal const string JobName = "gs2-weekly-schedule";

    /// <summary>以固定名稱接收 F4 先經組織守門的工作。</summary>
    public string Name => JobName;

    /// <summary>只接受部署組織層空本文，驗完整名冊後用各教會及正式週鍵排入自己的 handler。</summary>
    public async Task ExecuteAsync(JobScope scope, string payloadJson, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (scope.Product != GoodShepherd2Product.Name || scope.OrganizationId != deployment.Organization ||
            scope.TenantId is not null || payloadJson != "{}")
            throw new InvalidOperationException("週報週期工作超出固定部署範圍。");

        var churches = await directory.ReadAsync(deployment.Organization, ct).ConfigureAwait(false);
        if (churches.Count > WeeklySnapshot.MaximumGroups)
            throw new InvalidOperationException("週報教會名冊超過工作上限。");
        var confirmed = churches.ToArray();
        var ids = new HashSet<Guid>();
        foreach (var church in confirmed)
            if (church.OrganizationId != deployment.Organization || church.ChurchId == Guid.Empty || !ids.Add(church.ChurchId))
                throw new InvalidOperationException("週報教會名冊含跨組織、空值或重複識別。");

        var now = clock.UtcNow.ToUniversalTime();
        foreach (var church in confirmed)
        {
            ct.ThrowIfCancellationRequested();
            var current = WeeklyPeriod.At(church, clock, now);
            var prior = new WeeklyPeriod(church, current.LocalSunday.AddDays(-7));
            var key = new JobKey(GoodShepherd2Product.Name, WeeklyPublishJob.JobName,
                $"{church.ChurchId:N}_{prior.WeekKey}");
            var target = new JobScope(GoodShepherd2Product.Name, deployment.Organization, church.ChurchId);
            await scheduler.ScheduleAsync(key, now, target, $"\"{prior.WeekKey}\"", ct).ConfigureAwait(false);
        }
    }
}

/// <summary>F4 的單教會週報工作，完整落版後才向該教會區長發送。</summary>
/// <param name="deployment">固定部署組織，與 F4 及週報 API 共用。</param>
/// <param name="clock">用於重驗指定週已結束。</param>
/// <param name="job">彙總、版控及發布的 Core 作業。</param>
/// <param name="query">查同一期別已發布快照，作為重試的原訊息內容。</param>
/// <param name="notices">只向權威同區收件者交付的 Core 作業。</param>
internal sealed class WeeklyPublishJob(WeeklyDeployment deployment, IChurchClock clock, WeeklyRollupJob job,
    PastorDashboardQuery query, AreaLeaderReportJob notices) : IScheduledJobHandler
{
    /// <summary>固定的單教會工作種類，用於 F4 處理器和穩定工作鍵。</summary>
    internal const string JobName = "gs2-weekly-publish";

    /// <summary>供 F4 依權威工作名稱選擇此處理器。</summary>
    public string Name => JobName;

    /// <summary>驗證固定組織、教會、大小與已截止日期；重試沿用已發布版以固定送訊本文。</summary>
    public async Task ExecuteAsync(JobScope scope, string payloadJson, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (scope.Product != GoodShepherd2Product.Name || scope.OrganizationId != deployment.Organization ||
            scope.TenantId is not Guid church || church == Guid.Empty || payloadJson is not { Length: 10 } ||
            payloadJson[0] != '"' || payloadJson[9] != '"' ||
            !PastorDashboardEndpoints.TryParseWeek(payloadJson.Substring(1, 8), out var sunday))
            throw new InvalidOperationException("週報發布工作範圍或週鍵無效。");
        var expected = new WeeklyScope(deployment.Organization, church);
        var period = new WeeklyPeriod(expected, sunday);
        if (sunday >= WeeklyPeriod.At(expected, clock, clock.UtcNow).LocalSunday)
            throw new InvalidOperationException("週報發布工作必須指定已截止週。");

        var snapshot = await query.ReadChurchAsync(period, ct).ConfigureAwait(false);
        if (snapshot is null && !await job.RunAsync(period, ct).ConfigureAwait(false) &&
            await query.ReadChurchAsync(period, ct).ConfigureAwait(false) is null)
            throw new InvalidOperationException("週報尚未取得可發送的完整快照。");
        await notices.RunAsync(period, ct).ConfigureAwait(false);
    }
}
