/*
檔案整體說明
目的與定位：讓可信 ASP.NET Core 組合根登錄一個指定平台賣方的電子發票送件工作者及同部署的存證檢查。
主要功能與流程：從組合根提供同賣方授權識別、資料庫資訊、排程範圍。只登錄儲存與執行服務、唯一背景工作者和排程處理器。由組合根另外配置該賣方的可信設定、具名通道與共用排程器。
使用邊界與維護：登錄不連線或取得密鑰；主機關閉時 BackgroundService 排空，資料庫資源由各次 SQL 作業釋放。拒絕重複工作者及不符業務範圍的註冊，不把 HTTP 請求帶入授權。合成主機與 LocalDB 驗證排空及不得跨賣方。
*/
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Database;
using SpeechMessage.Invoicing.Domain;
using SpeechMessage.Invoicing.Models;
using SpeechMessage.Scheduling;

namespace SpeechMessage.Invoicing.AspNetCore.Outbox;

/// <summary>明確啟用發票背景工作，不自動啟用真實通道或其他賣方。</summary>
public static class InvoicingOutboxRegistration
{
    /// <summary>登錄已驗證的平台工作範圍。組合根需提供可信 ISellerProfileStore、具名通道、共用 IJobScheduler 與診斷。</summary>
    /// <param name="services">主機管理的服務清冊。</param>
    /// <param name="seller">部署選擇且已驗證的唯一平台賣方。</param>
    /// <param name="scope">由共用排程器驗證的產品、組織與租戶範圍。</param>
    /// <param name="connectionString">由部署組合根持有的 SQL 連線設定。傳輸從通道另得其配置。</param>
    /// <returns>原服務清冊。</returns>
    public static IServiceCollection AddInvoicingOutbox(this IServiceCollection services, SellerScope seller,
        JobScope scope, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(seller);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        if (seller.Kind != SellerKind.Platform || seller.SellerId == Guid.Empty || seller.TenantId is not null ||
            seller.Product != scope.Product || scope.TenantId is not null || scope.OrganizationId == Guid.Empty)
        {
            throw new ArgumentException("Invoicing outbox requires an authorized platform scope.");
        }

        if (services.Any(entry => entry.ServiceType == typeof(InvoiceOutboxWorker)))
        {
            throw new InvalidOperationException("Invoicing outbox was already registered for this host.");
        }

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<IInvoiceStore>(_ => new SqlInvoiceStore(connectionString));
        services.TryAddScoped<IOutboxStore>(_ => new SqlOutboxStore(connectionString));
        services.TryAddScoped(provider => new SqlIssueExecutionStore(connectionString,
            provider.GetRequiredService<IInvoiceStore>()));
        services.TryAddScoped<IIssueExecutionStore>(provider => provider.GetRequiredService<SqlIssueExecutionStore>());
        services.TryAddScoped<IUnknownIssueStore>(provider => provider.GetRequiredService<SqlIssueExecutionStore>());
        services.TryAddScoped<OperationExecutor>();
        services.TryAddScoped<UnknownResolver>();
        services.TryAddScoped(_ => new SqlDepositDeadlineStore(connectionString));
        services.TryAddScoped(provider => new SqlBlankTrackReader(connectionString, provider.GetRequiredService<TimeProvider>()));
        services.AddScoped<IScheduledJobHandler>(provider =>
            ActivatorUtilities.CreateInstance<InvoiceDepositDeadlineJob>(provider, seller, scope));
        services.AddScoped<IScheduledJobHandler>(provider =>
            ActivatorUtilities.CreateInstance<BlankTrackDeadlineJob>(provider, seller, scope));
        services.AddSingleton(provider => new InvoiceOutboxWorker(provider.GetRequiredService<IServiceScopeFactory>(),
            seller, provider.GetRequiredService<TimeProvider>(), scope));
        services.AddHostedService(provider => provider.GetRequiredService<InvoiceOutboxWorker>());
        return services;
    }
}
