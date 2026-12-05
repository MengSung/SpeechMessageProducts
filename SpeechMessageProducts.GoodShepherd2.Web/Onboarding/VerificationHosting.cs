/*
 * 檔案整體說明
 * 目的與定位：在既有線 A Host 組合入口註冊 C-029 核驗簽章器、案件服務與 T00 處理器。
 * 主要功能與流程：驗證伺服器指定的平台帳戶與固定 T00，透過單一 DI 容器提供簽章器和無跨操作狀態的服務。核驗委派既有 F8、D365 manager 與 Webhook dispatcher。單次 LINE 回覆借用 Host 的 HTTP handler，限制逾時與回應大小，禁用 Cookie 與重新導向。
 * 使用邊界與維護：金鑰只從 Host 組態借用，未配置保持核驗功能停用。包含部分設定或錯誤格式時阻止 Host 啟用核驗。只有主機設定為已交接的測試組織才註冊帳戶建立，操作另核對組織及索引。任何診斷只用固定錯誤。
 * 資源與驗證：解碼緩衝確定清除，由 Host 獨占簽章器與處理器生命週期。處理器借用既有診斷 owner 回報次要租約清理失敗，不新建通知 worker。離線測試驗證核驗資料、租約故障及 Host 既有組合。
 */
using System.Security.Cryptography;
using LineMessagingProcessor.AspNetCore.Webhooks;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SpeechMessage.Access;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Composition;
using SpeechMessageProducts.GoodShepherd2.Web.Webhooks.SpeechMessageOa;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>只在固定平台帳戶、T00 及簽章組態齊備時加入一次核驗處理器。</summary>
internal static class VerificationHosting
{
    /// <summary>核驗專用簽章只能由主機設定傳入，沒有程式預設值。</summary>
    internal const string SigningKey = "GoodShepherd2:Onboarding:VerificationSigningKey";
    /// <summary>平台帳戶由 Host 固定，核驗事件不能選擇其他帳戶。</summary>
    internal const string PlatformAccountKey = "GoodShepherd2:Onboarding:PlatformAccountId";
    /// <summary>僅供單次核驗回覆使用的 HTTP client 名稱。</summary>
    internal const string ReplyClientName = "GoodShepherd2.VerificationReply";

    /// <summary>將核驗路徑接入既有 host 與 queue，不建立其他資源 owner。</summary>
    internal static void Add(WebApplicationBuilder builder)
    {
        string? account = builder.Configuration[PlatformAccountKey];
        string? channel = builder.Configuration["ThreeProducts:Line:T00:ChannelId"];
        if (string.IsNullOrEmpty(builder.Configuration[SigningKey])) return;
        if (!Guid.TryParseExact(account, "D", out Guid platformAccountId) || platformAccountId == Guid.Empty ||
            !WebhookOptions.IsValidChannelId(channel))
            throw new InvalidOperationException("Platform verification configuration is incomplete.");

        builder.Services.TryAddSingleton<IReviewStore, D365TenantApplicationStore>();
        if (Guid.TryParseExact(builder.Configuration["Channels:OrganizationId"], "D", out var organizationId) &&
            organizationId == D365TenantApplicationAccountLookup.TestOrganizationId)
        {
            // 審核工作包可獨立啟動，因此由此組合根保證帳戶建立的 scoped owner 已註冊。
            builder.Services.TryAddScoped<D365TenantApplicationAccountLookup>();
            builder.Services.TryAddScoped<ITenantProvisioning>(provider =>
                provider.GetRequiredService<D365TenantApplicationAccountLookup>());
        }
        builder.Services.TryAddSingleton<IReviewOperatorRoster>(services => new OperatorRoster(
            services.GetRequiredService<IAccessPolicy>(), platformAccountId, GoodShepherd2Product.Name,
            GoodShepherd2OnboardingFeatures.Review));
        builder.Services.AddSingleton(services => CreateSigner(services.GetRequiredService<IConfiguration>()));
        builder.Services.AddSingleton(services => new VerificationService(services.GetRequiredService<IReviewStore>(),
            services.GetRequiredService<IReviewOperatorRoster>(), services.GetRequiredService<IOnboardingClock>(),
            GoodShepherd2Product.Name));
        builder.Services.AddHttpClient(ReplyClientName, client =>
        {
            client.Timeout = TimeSpan.FromSeconds(8);
            client.MaxResponseContentBufferSize = 32 * 1024;
        }).ConfigurePrimaryHttpMessageHandler(static () => new SocketsHttpHandler
        {
            UseCookies = false,
            AllowAutoRedirect = false
        });
        builder.Services.AddScoped<IChurchMessageHandler>(services => new VerificationPostbackHandler(
            services.GetRequiredService<VerificationPostbackSigner>(), services.GetRequiredService<VerificationService>(),
            services.GetRequiredService<IReviewStore>(), services.GetRequiredService<IDataverseConnectionManager>(),
            services.GetRequiredService<IHttpClientFactory>(), services.GetRequiredService<SpeechMessageOaWebhookConfiguration>(),
            services.GetRequiredService<ExceptionDiagnostics>(), platformAccountId, channel!));
    }

    /// <summary>只接收標準 32 位元組金鑰，作用域結束立即清除解碼緩衝。</summary>
    private static VerificationPostbackSigner CreateSigner(IConfiguration configuration)
    {
        Span<byte> decoded = stackalloc byte[32];
        try
        {
            string? value = configuration[SigningKey];
            if (value is not { Length: 44 } || !Convert.TryFromBase64String(value, decoded, out int count) || count != decoded.Length)
                throw new InvalidOperationException("Invalid platform verification signing configuration.");
            return new VerificationPostbackSigner(decoded);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(decoded);
        }
    }
}
