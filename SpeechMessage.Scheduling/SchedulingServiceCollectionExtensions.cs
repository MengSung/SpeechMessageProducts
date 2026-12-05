/*
檔案整體說明
目的與定位：F4 單一產品每個 Host 的唯一 DI 組合入口。一般模式註冊持久工作與預算，專用模式只借用已部署 SQL 結構的同一份預算。
主要功能與流程：先驗單一部署註冊，再建立唯一runtime、scheduler、固定dispatcher及scoped速率預算；runtime建構前即解析並驗證固定產品的限額。借用Hosting既有ExceptionDiagnostics與Localization時鐘，產品另注入每次執行的scope validator及handler。
使用邊界與維護：註冊不開 SQL、不建立隱藏容器、不改 Hangfire 全域設定。兩種模式互斥，各由 DI 擁有唯一 runtime。專用模式不對其他組合暴露排程設定，也無 hosted service、dispatcher 或 worker；兩種模式都在容器釋放時排空操作並清除專用池。
*/
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling.Hangfire;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessage.Scheduling;

/// <summary>排程器組合根入口；不接受HTTP指定的產品或連線。</summary>
public static class SchedulingServiceCollectionExtensions
{
    /// <summary>完整註冊單一部署owner；產品必須提供既有diagnostics及scope validator，缺少依賴時明確失敗。</summary>
    public static IServiceCollection AddProductScheduling(this IServiceCollection services, SchedulingOptions options)
    {
        RequireUnregisteredRuntime(services, options);
        if (services.Any(s => s.ServiceType == typeof(IJobScheduler)))
            throw new InvalidOperationException("Scheduling is already registered for this host.");
        services.AddSingleton(options);
        services.AddSingleton(provider => ChannelRateLimits.Read(provider.GetService<IConfiguration>(), options.Product));
        RegisterRateBudget(services);
        services.AddSingleton<HangfireSchedulingRuntime>();
        services.AddSingleton<IHostedService>(provider => provider.GetRequiredService<HangfireSchedulingRuntime>());
        services.AddSingleton<IJobScheduler, HangfireJobScheduler>();
        services.AddSingleton(provider => provider.GetRequiredService<HangfireSchedulingRuntime>().CreateDispatcher());
        return services;
    }

    /// <summary>
    /// 為既有結構註冊同一 F4 預算，不安裝結構、不公開排程設定或啟動工作。呼叫端必須在任何外部寫入前處理 SQL 拒絕；
    /// 每次用獨立 scope，Host 容器釋放時等待所有操作歸還。
    /// </summary>
    public static IServiceCollection AddExistingChannelRateBudget(this IServiceCollection services, SchedulingOptions options,
        IConfiguration configuration)
    {
        RequireUnregisteredRuntime(services, options);
        ArgumentNullException.ThrowIfNull(configuration);
        var rateLimits = ChannelRateLimits.Read(configuration, options.Product);
        RegisterRateBudget(services);
        services.AddSingleton(provider => new HangfireSchedulingRuntime(options,
            provider.GetRequiredService<IServiceScopeFactory>(), provider.GetRequiredService<IChurchClock>(),
            provider.GetRequiredService<ExceptionDiagnostics>(), rateLimits, budgetOnly: true));
        return services;
    }

    /// <summary>在變動容器前檢查兩種模式共用的所有權，避免一個 Host 在同一資料庫分別排空兩個 runtime。</summary>
    private static void RequireUnregisteredRuntime(IServiceCollection services, SchedulingOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        if (services.Any(s => s.ServiceType == typeof(HangfireSchedulingRuntime) ||
            s.ServiceType == typeof(SchedulingOptions) || s.ServiceType == typeof(IChannelRateBudget)))
            throw new InvalidOperationException("Scheduling is already registered for this host.");
    }

    /// <summary>兩種模式共用 Host 的 UTC 時鐘及 scoped SQL 實作。</summary>
    private static void RegisterRateBudget(IServiceCollection services)
    {
        services.TryAddSingleton<IClock, SystemClock>();
        services.TryAddSingleton<IChurchClock, ChurchClock>();
        services.AddScoped<ScheduledJobExecution>();
        services.AddScoped<IChannelRateBudget, SqlChannelRateBudget>();
    }

    /// <summary>
    /// 為明確需要 Channel 工作順序的產品額外註冊 scoped 閘門；既有 F4 工作及速率預算無需此入口。
    /// </summary>
    public static IServiceCollection AddChannelJobGate(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddScoped<IChannelJobGate, SqlChannelJobGate>();
        return services;
    }
}
