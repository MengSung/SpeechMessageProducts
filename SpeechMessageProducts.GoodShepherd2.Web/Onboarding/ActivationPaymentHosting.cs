/*
 * 檔案整體說明
 * 目的與定位：在固定測試商店與 goodshepherd20 啟用 G1-3 原單查證及核定的 REGULAR 付款。
 * 主要流程：沿現有 CardReturn 已驗 sandbox profile，註冊每次操作的原單轉接與意圖服務。未配置定期方案時，
 * 仍可查已保存的原單。只有 F4 已註冊時才接續付款成功後的 F3、生命週期和宮格。
 * 使用邊界與維護：所有排程、回跳網址、教會組織與 profile 由 Host 設定；未核定或錯誤設定不啟用建單。
 * 資源與驗證：只登錄 DI descriptor，不開連線、啟動背景工作或記錄憑證。實際 SDK 與銀行 I/O 由 scoped
 * 服務持有其租約，F4 及 F3 owner 照舊。合成測試驗證有／無組態及原單結果邊界，測試站另需權威回執。
 */
using System.Globalization;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SpeechMessage.Payments.Abstractions;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Activation;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>只在固定測試組織內裝配已授權的付款查詢及選用的 REGULAR 提交。</summary>
internal static class ActivationPaymentHosting
{
    /// <summary>回跳 Host 已核定的沙箱測試站根，提交網址不可由請求或轉送標頭組裝。</summary>
    internal const string ReturnEndpoint = "https://gs2-test.speechmessage.com.tw" + ActivationCardReturn.Route;

    /// <summary>設定未指向核定測試組織或無原單查詢 capability 時，不註冊產品付款寫入。</summary>
    internal static void Add(WebApplicationBuilder builder, string profile)
    {
        var services = builder.Services;
        if (!Guid.TryParseExact(builder.Configuration["Channels:OrganizationId"], "D", out var organizationId) ||
            organizationId != D365TenantApplicationAccountLookup.TestOrganizationId ||
            !services.Any(descriptor => descriptor.ServiceType == typeof(IPaymentMerchantOrderQueryGateway)))
            return;

        var options = builder.Configuration.GetSection("GoodShepherd2:Onboarding:Activation");
        var terms = ReadTerms(options.GetSection("Regular"));
        services.TryAddScoped<D365ActivationIntentStore>();
        services.TryAddScoped<IActivationIntentStore>(provider => provider.GetRequiredService<D365ActivationIntentStore>());
        services.TryAddScoped(provider => new ActivationOriginalOrderQuery(
            provider.GetRequiredService<IPaymentMerchantOrderQueryGateway>(), profile));
        services.TryAddScoped<IActivationPaymentGateway>(provider => new ActivationRegularGateway(
            provider.GetRequiredService<IPaymentGateway>(), provider.GetRequiredService<ActivationOriginalOrderQuery>(),
            profile, new Uri(ReturnEndpoint), terms));
        services.TryAddScoped<ActivationService>();

        if (!services.Any(descriptor => descriptor.ServiceType == typeof(SchedulingOptions))) return;
        if (!int.TryParse(options["TrialDays"], NumberStyles.None, CultureInfo.InvariantCulture, out int trialDays) ||
            trialDays is < 1 or > 30)
            throw new InvalidOperationException("Activation lifecycle requires a valid trial length.");
        services.TryAddScoped<ActivationSlotRequest>();
        services.TryAddScoped<ITenantLifecycleStore>(provider => new D365ActivationLifecycleStore(
            provider.GetRequiredService<IDataverseConnectionManager>(),
            provider.GetRequiredService<IActivationIntentStore>(), provider.GetRequiredService<TimeProvider>(), trialDays));
        services.TryAddScoped<ITenantLifecycleService, TenantLifecycleService>();
        services.TryAddScoped<ActivationCallbackHandler>();
    }

    /// <summary>由部署範圍明確指定完整銀行排程。三值全缺保持查證可用，部分或無效值則拒絕啟動。</summary>
    internal static ActivationRegularTerms? ReadTerms(IConfigurationSection section)
    {
        if (!section.Exists()) return null;
        if (!int.TryParse(section["Count"], NumberStyles.None, CultureInfo.InvariantCulture, out int count) ||
            !int.TryParse(section["Frequency"], NumberStyles.None, CultureInfo.InvariantCulture, out int interval) ||
            new ActivationRegularTerms(count, section["Period"] ?? "", interval) is not { IsValid: true } terms)
            throw new InvalidOperationException("Activation regular payment settings are invalid.");
        return terms;
    }
}
