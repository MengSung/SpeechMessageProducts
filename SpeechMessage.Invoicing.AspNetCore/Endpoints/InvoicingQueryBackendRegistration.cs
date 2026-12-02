/*
檔案整體說明
目的與定位：由可信 Host 組合根註冊 E6 SQL 讀取、偏好、獎項、對帳服務與不可變警示門檻。
主要功能與流程：組合根提供 SQL 連線設定與明確 health threshold，並事先註冊主機管理的 IBuyerPreferenceKeyProvider、平台查詢、caller scope、seller resolver 及買方參照 provider；本 extension 只登錄 scoped SQL store 和 operation services，不連線資料庫、不讀取秘密、不自行建立 Host 或假設身份來源。
使用邊界與維護：缺少 BuyerPreference HMAC provider 時在註冊階段 fail closed；端點的 caller／seller／buyer reference 都由 host 提供，任何服務不保存 HttpContext、Session 或跨請求資料。各 SQL store 每次呼叫擁有短連線並確定釋放，Host 只擁有注入的 provider 及時鐘。由 DI 註冊案例、E6 LocalDB 隔離測試、Release build 與端點 401 零資料呼叫測試驗證。
*/
using Microsoft.Extensions.DependencyInjection;
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Database;
using SpeechMessage.Invoicing.Models;
using SpeechMessage.Invoicing.Services;

namespace SpeechMessage.Invoicing.AspNetCore.Endpoints;

/// <summary>以必填依賴明確啟用 E6 後台服務，不提供身份、秘密、閾值或連線預設值。</summary>
public static class InvoicingQueryBackendRegistration
{
    /// <summary>
    /// 登錄 E6 核心 read/write services。Caller、seller resolver、platform client、buyer reference provider、
    /// HMAC key provider 與 TimeProvider 必須由 Host 先註冊，避免共通層猜測產品身份或金鑰來源。
    /// </summary>
    /// <param name="services">主機擁有的依賴注入服務集合。</param>
    /// <param name="connectionString">由部署組合根提供的同一電子發票 SQL 資料庫連線字串。</param>
    /// <param name="healthThresholds">核定並由 Host 明確設定的非預設健康門檻。</param>
    /// <returns>原服務集合供主機繼續組合。</returns>
    public static IServiceCollection AddInvoicingQueryBackend(this IServiceCollection services,
        string connectionString, InvoicingHealthThresholds healthThresholds)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentNullException.ThrowIfNull(healthThresholds);
        healthThresholds.Validate();
        if (!services.Any(descriptor => descriptor.ServiceType == typeof(IBuyerPreferenceKeyProvider)))
        {
            throw new InvalidOperationException("A host-owned buyer preference HMAC key provider is required.");
        }

        services.AddScoped<IInvoiceReadStore>(provider => new SqlInvoiceQueryStore(connectionString,
            provider.GetRequiredService<TimeProvider>()));
        services.AddScoped<IAwardAndReconciliationStore>(_ => new SqlAwardAndReconciliationStore(connectionString));
        services.AddScoped<IBuyerPreferenceStore>(_ => new SqlBuyerPreferenceStore(connectionString));
        services.AddScoped(serviceProvider => new InvoiceQueryService(
            serviceProvider.GetRequiredService<IInvoiceReadStore>(),
            serviceProvider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<InvoiceQueryService>>()));
        services.AddScoped<InvoiceTimelineService>();
        services.AddScoped<PendingWorkService>();
        services.AddSingleton(healthThresholds);
        services.AddScoped<InvoicingHealthService>();
        services.AddScoped<BuyerPreferenceService>();
        services.AddScoped<AwardMatchService>();
        services.AddScoped<ReconciliationService>();
        return services;
    }
}
