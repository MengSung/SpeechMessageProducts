/*
檔案整體說明
目的與定位：為電子發票閘道的可信測試主機組合賣方設定、已授權的解析器及憑證輪替服務。
主要功能與流程：由主機指定權威 SQL 連線和時間來源，登錄同一資料庫的賣方查詢、秘密租約及輪替，核心服務仍要求主機驗證呼叫身分。
使用邊界與維護：本入口只管理伺服器端服務，沒有 HTTP 或平台傳輸註冊。不得以請求資料替換 SQL 連線或秘密來源。
根容器擁有 User Secrets 快照，停止並排空送件後處置。SQL 命令與交易分別由單次查詢、輪替或借用租約擁有，不和其他賣方分享短命狀態。
*/
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Sellers;

namespace SpeechMessage.Invoicing.MofGateway.PlatformApi;

/// <summary>供測試閘道組合根使用，不從任何產品或 HTTP 要求推導秘密材料。</summary>
public static class SellerRegistration
{
    /// <summary>以同一權威庫建立賣方及輪替服務，只在顯式選用後載入專用測試秘密。</summary>
    /// <param name="services">目前主機的組合服務；呼叫身分由主機另行登錄。</param>
    /// <param name="connectionString">由主機固定配置且與發票資料及派送佇列共用的 SQL 連線。</param>
    /// <returns>同一服務集合。</returns>
    public static IServiceCollection AddInvoicingSellers(this IServiceCollection services, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ISellerProfileStore>(_ => new SqlSellerProfileStore(connectionString));
        services.TryAddSingleton<ISellerResolver, SellerResolver>();
        services.TryAddSingleton<ISellerSecretSource, UserSecretsSellerSecretSource>();
        services.TryAddSingleton<ISellerCredentialProvider>(provider => new SellerCredentialProvider(connectionString,
            provider.GetRequiredService<ISellerSecretSource>(), provider.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton(provider => new CredentialRotation(connectionString, provider.GetRequiredService<TimeProvider>()));
        return services;
    }
}
