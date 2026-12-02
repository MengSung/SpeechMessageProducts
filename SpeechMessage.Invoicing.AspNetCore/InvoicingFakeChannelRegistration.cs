/*
檔案整體說明
目的與定位：由 ASP.NET Core 組合根明確選用電子發票的離線假通道。
主要功能與流程：只在非 Production 主機且 Invoicing:Channel 設為 Fake 時登錄，同一合成實例供既有預設通道和具名工作路由使用，依賴主機注入時鐘。
使用邊界與維護：登錄只保存服務描述，假通道由服務提供者擁有，僅保存有上限的合成狀態。沒有外部連線、背景工作、秘密或請求資料。以正式主機拒絕解析及非正式主機顯式選用案例驗證。
*/
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Channels.Fake;

namespace SpeechMessage.Invoicing.AspNetCore;

/// <summary>供宿主登錄離線測試通道，不向正式應用提供假通道。</summary>
public static class InvoicingFakeChannelRegistration
{
    /// <summary>完全忽略 Production 或未選擇 Fake 的設定。登錄的合成實例由目前主機服務提供者擁有。</summary>
    /// <param name="services">目前主機的組合服務集合。</param>
    /// <param name="configuration">組合根核定的應用程式設定。</param>
    /// <param name="environment">由主機取得的執行環境，禁止外部請求更改。</param>
    /// <returns>原服務集合。</returns>
    public static IServiceCollection AddInvoicingFakeChannel(this IServiceCollection services,
        IConfiguration configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);
        if (environment.IsProduction() ||
            !string.Equals(configuration["Invoicing:Channel"], "Fake", StringComparison.OrdinalIgnoreCase))
        {
            return services;
        }

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<FakeInvoiceChannel>();
        services.TryAddSingleton<IInvoiceChannel>(provider => provider.GetRequiredService<FakeInvoiceChannel>());
        services.TryAddKeyedSingleton<IInvoiceChannel>("Fake",
            (provider, _) => provider.GetRequiredService<FakeInvoiceChannel>());
        return services;
    }
}
