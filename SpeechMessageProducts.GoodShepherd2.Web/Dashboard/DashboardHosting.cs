/*
檔案整體說明
目的與定位：G4-4 營運快照的線 C 組合入口，借用 F4/F11 工作生命週期。
主要功能與流程：只在顯式功能開關、正式排程、平台帳戶、分開的音訊科技 Login audience 與三份權威埠齊備時，
註冊單一每日台北排程及具名 handler。工作每次重驗固定組織和產品、null 租戶及無自訂 payload。
使用邊界與維護：排程及 scope 清理由既有 F4 owner 管理。組合入口只保存公開映射、固定平台及借入服務。
沒有自建 timer、worker、cache 或 D365／SQL 入口。主機啟動註冊真正故障交共用診斷，不以本機排程降級。
停用時不註冊任何工作或資產；已存在的週期定義保留供該排程 owner 依核定流程處理。
*/
using LineMessagingProcessor.AspNetCore.Webhooks;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Dashboard;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Webhooks.SpeechMessageOa;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessageProducts.GoodShepherd2.Web.Dashboard;

/// <summary>主持啟動讀出的固定公開 Login Channel 及營運平台。無單次 HTTP 資料。</summary>
/// <param name="Scope">排程與 API 共用的固定平台隔離鍵。</param>
/// <param name="LoginChannelId">音訊科技的 Login audience，與教會 audience 不得相同。</param>
internal sealed record DashboardDeployment(DashboardScope Scope, string LoginChannelId);

/// <summary>僅由線 C 組合根呼叫，沿用既有 Host 及 F4/F11 owner。</summary>
internal static class DashboardHosting
{
    private const string Name = "operations-dashboard";

    /// <summary>不建立第二個容器，也不在註冊描述子期間解析來源或建立連線。</summary>
    internal static void Add(WebApplicationBuilder builder)
    {
        if (!builder.Configuration.GetValue<bool>("Dashboard:Enabled")) return;
        var services = builder.Services;
        string? login = builder.Configuration["ThreeProducts:Line:SpeechMessageLogin:ChannelId"];
        string? liff = builder.Configuration[SpeechMessageOaA0RichMenuCatalog.LiffIdKey];
        if (!WebhookOptions.IsValidChannelId(login) || login == builder.Configuration["Liff:LoginChannelId"] ||
            liff is not { Length: >= 1 and <= 128 } || liff.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not '-' and not '_') ||
            !Guid.TryParseExact(builder.Configuration[VerificationHosting.PlatformAccountKey], "D", out var platform) ||
            platform == Guid.Empty || !HasSingle<SchedulingOptions>(services) || !HasSingle<IJobScheduler>(services) ||
            !HasSingle<IDashboardSnapshotStore>(services) || !HasSingle<IDashboardSnapshotSource>(services) ||
            !HasSingle<IDashboardAccessAuthority>(services))
            throw new InvalidOperationException("營運儀表板的正式授權、快照或排程設定不完整。");

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(provider =>
        {
            var schedule = provider.GetRequiredService<SchedulingOptions>();
            if (schedule.Product != GoodShepherd2Product.Name || schedule.OrganizationId == Guid.Empty)
                throw new InvalidOperationException("營運儀表板與正式排程組織不相符。");
            return new DashboardDeployment(new DashboardScope(schedule.Product, schedule.OrganizationId, platform), login!);
        });
        services.AddScoped<DashboardSnapshotJob>();
        services.AddScoped<IScheduledJobHandler, DashboardScheduledJob>();
        services.AddHostedService<DashboardScheduleRegistration>();
    }

    /// <summary>每個正式依賴只能有一個未 keyed 的註冊，避免重複 owner 靜默覆蓋。</summary>
    private static bool HasSingle<T>(IServiceCollection services) =>
        services.Count(service => service.ServiceType == typeof(T) && !service.IsKeyedService) == 1;

    /// <summary>啟動期單次註冊每日工作，沒有背景 worker 或獨立連線可由本類處置。</summary>
    private sealed class DashboardScheduleRegistration(DashboardDeployment deployment, IJobScheduler scheduler,
        ExceptionDiagnostics diagnostics) : IHostedService
    {
        /// <summary>以同一組織及平台作穩定工作鍵，重啟只更新原週期設定。</summary>
        public async Task StartAsync(CancellationToken cancellationToken)
        {
            var scope = deployment.Scope;
            try
            {
                var key = new JobKey(scope.Product, Name, $"daily-{scope.OrganizationId:N}-{scope.PlatformAccountId:N}");
                await scheduler.ScheduleRecurringAsync(key, "0 4 * * *", "Asia/Taipei",
                    new JobScope(scope.Product, scope.OrganizationId, null), "{}", cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                diagnostics.Report(error, "GoodShepherd2.OperationsDashboard.Schedule", cancellationToken);
                throw;
            }
        }

        /// <summary>既有 F4 owner 才負責排空與釋放，這裡沒有另行取消或刪除週期定義。</summary>
        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>F4 一次工作 scope 內的產品處理器，只委派可信部署的營運快照。</summary>
    private sealed class DashboardScheduledJob(DashboardDeployment deployment, DashboardSnapshotJob job, TimeProvider clock)
        : IScheduledJobHandler
    {
        /// <summary>固定工作名稱，與寫入排程的 JobKey 相符。</summary>
        public string Name => DashboardHosting.Name;

        /// <summary>重驗 F4 scope 與固定 payload。沒有 HTTP 身分、待處理背景工作或共享 SDK。</summary>
        public Task ExecuteAsync(JobScope scope, string payloadJson, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (scope.Product != deployment.Scope.Product || scope.OrganizationId != deployment.Scope.OrganizationId ||
                scope.TenantId is not null || payloadJson != "{}")
                throw new InvalidOperationException("營運快照排程的範圍不符。");
            return job.RunAsync(deployment.Scope, clock.GetUtcNow(), ct);
        }
    }
}
