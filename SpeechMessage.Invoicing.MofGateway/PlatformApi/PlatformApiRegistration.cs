/*
 * 檔案整體說明
 * 目的與定位：為有核定測試網址的部署組合根註冊營業人查詢元件；沒有預設公網環境。
 * 主要功能與流程：先驗證固定網址與選用時間設定，從指定 User Secrets 讀取測試應用身分，
 * 再建立無 Cookie、重導及記錄器的命名 HTTP 工廠，組合短命連線與共用例外告警。
 * 使用邊界與維護：必須由可信組合根在測試啟用前完成 E0 核對，不讀取來自請求的賣方或連線資料。
 * 根容器為傳輸與連線池 owner，命名工廠只借用；診斷依主機的關閉順序釋放。單應用配置與秘密隨部署存活，沒有重載暫存或跨應用字典。
 * 缺網址或秘密立即拒絕註冊。離線案例使用合成網址與假交換，永不載入實機設定。
 */
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http;
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Models;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessage.Invoicing.MofGateway.PlatformApi;

/// <summary>將財政部查詢用的受控網路出口組合到已核准測試的服務集合。</summary>
public static class PlatformApiRegistration
{
    internal const string UserSecretsId = "SpeechMessage.Invoicing.Handoff";
    internal const string ConfigurationPath = "Invoicing:PlatformApi";

    /// <summary>部署核對 E0 後明確加入查詢能力。秘密只從專用 User Secrets 讀取，不合併一般配置。</summary>
    /// <param name="services">主機擁有的服務集合，提供共用 ExceptionDiagnostics。</param>
    /// <param name="configuration">主機固定配置，包含已核定的 TestEndpoint。</param>
    /// <param name="serialConnectionString">該 AppID 唯一的 SQL 序號權威庫，由部署組合根提供。</param>
    /// <param name="authorizedSeller">由可信部署固定選擇的完整賣方範圍；不得來自呼叫時輸入。</param>
    /// <returns>原服務集合，供組合根完成其他元件註冊。</returns>
    public static IServiceCollection AddMofPlatformQueries(this IServiceCollection services,
        IConfiguration configuration, string serialConnectionString, SellerScope authorizedSeller)
    {
        ArgumentNullException.ThrowIfNull(authorizedSeller);
        if (authorizedSeller.SellerId == Guid.Empty || string.IsNullOrWhiteSpace(authorizedSeller.Product) ||
            (authorizedSeller.Kind, authorizedSeller.TenantId) is not ((SellerKind.Platform, null) or (SellerKind.Tenant, not null)) ||
            authorizedSeller.TenantId == Guid.Empty)
        {
            throw new InvalidOperationException("財政部查詢需要已驗證且完整的測試賣方設定。");
        }

        var section = configuration.GetSection(ConfigurationPath);
        var endpoint = PlatformApiClient.ValidateTestEndpoint(
            Uri.TryCreate(section["TestEndpoint"], UriKind.Absolute, out var uri) ? uri : null);
        var timestampOffset = section.GetValue("TimestampOffsetSeconds", PlatformApiProtocol.DefaultTimestampOffset);
        _ = PlatformApiProtocol.Timestamp(DateTimeOffset.UnixEpoch, timestampOffset);

        using var secrets = (ConfigurationRoot)new ConfigurationBuilder().AddUserSecrets(UserSecretsId).Build();
        var appId = secrets[ConfigurationPath + ":AppId"];
        var apiKey = secrets[ConfigurationPath + ":ApiKey"];
        if (string.IsNullOrWhiteSpace(appId) || string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException("缺少財政部查詢測試應用的 User Secrets。");
        }

        var serials = new SqlPlatformApiSerialStore(serialConnectionString);
        ConfigureTransport(services);
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(provider => new PlatformApiClient(
            provider.GetRequiredService<IHttpClientFactory>(), serials,
            provider.GetRequiredService<ExceptionDiagnostics>(), provider.GetRequiredService<TimeProvider>(),
            endpoint, appId, apiKey, timestampOffset, TimeSpan.FromSeconds(10)));
        services.AddSingleton<IPlatformQueryClient>(provider => new SellerBoundPlatformQueries(
            provider.GetRequiredService<PlatformApiClient>(), authorizedSeller));
        return services;
    }

    /// <summary>註冊不帶身分的唯一傳輸。根容器擁有連線池，命名工廠只借用，不排程額外的 handler 輪替。</summary>
    internal static IHttpClientBuilder ConfigureTransport(IServiceCollection services,
        Func<HttpMessageHandler>? handlerFactory = null)
    {
        services.AddKeyedSingleton<HttpMessageHandler>(PlatformApiClient.ClientName,
            (_, _) => (handlerFactory ?? PlatformApiClient.CreateHandler)());
        services.Configure<HttpClientFactoryOptions>(PlatformApiClient.ClientName,
            options => options.SuppressHandlerScope = true);

        // 連線本身依 PooledConnectionLifetime 更換；工廠不另外建立或處置根容器所擁有的連線池。
        return services.AddHttpClient(PlatformApiClient.ClientName, client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(provider => new BorrowedTransport(
                provider.GetRequiredKeyedService<HttpMessageHandler>(PlatformApiClient.ClientName)))
            .SetHandlerLifetime(Timeout.InfiniteTimeSpan)
            .RemoveAllLoggers();
    }

    /// <summary>讓命名工廠借用已註冊的傳輸，不取得連線池所有權。</summary>
    private sealed class BorrowedTransport(HttpMessageHandler handler) : HttpMessageHandler
    {
        private readonly HttpMessageInvoker _invoker = new(handler, disposeHandler: false);

        /// <summary>傳遞單次交換和取消，請求與回覆各自由上層釋放。</summary>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            _invoker.SendAsync(request, cancellationToken);

        /// <summary>結束包裝，不處置根容器持有的傳輸。</summary>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _invoker.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
