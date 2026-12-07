/*
 * 檔案整體說明
 * 目的與定位：G4-2 同原試用世代的補查、轉正換版與精確清理工作，接入 F4 所擁有的處理範圍。
 * 主要功能與流程：Channel 部署組織及 F4 固定產品／組織一致才接線。每次工作再核對教會及單一原試用 ID，
 * 確認範圍後委派權威處理器；持久資料層擁有原單診斷及後續工作。
 * 使用邊界與維護：沒有任何資料端可由工作本文選取。缺權威服務、非核定測試組織或 malformed 工作本文皆拒絕。
 * 資源與驗證：DI 擁有操作服務，F4 擁有排程、重試與排空。本檔不啟動計時器或多工，完成／失敗均等待操作返回。
 */
using Microsoft.Extensions.DependencyInjection.Extensions;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Activation;
using SpeechMessageProducts.GoodShepherd.Core.Lifecycle;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

namespace SpeechMessageProducts.GoodShepherd2.Web.Billing;

/// <summary>只在已核定測試組織及 F4 存在時接上權威介面，不以假資料代替。</summary>
internal static class LifecycleJobHosting
{
    /// <summary>註冊已明確具備權威依賴的各個工作，把 Host 時鐘借給領域服務。</summary>
    internal static void Add(IServiceCollection services, string? organization)
    {
        bool Has<T>() => services.Any(descriptor => descriptor.ServiceType == typeof(T));
        if (!Guid.TryParseExact(organization, "D", out var id) || id != D365TenantApplicationAccountLookup.TestOrganizationId ||
            services.SingleOrDefault(descriptor => descriptor.ServiceType == typeof(SchedulingOptions))?.ImplementationInstance is not
                SchedulingOptions options || !IsApprovedDeployment(options))
            return;

        if (Has<ITrialMaintenanceStore>() && Has<ITrialMaintenanceGateway>())
        {
            services.TryAddScoped(provider => new TrialConversionService(provider.GetRequiredService<ITrialMaintenanceStore>(),
                provider.GetRequiredService<ITrialMaintenanceGateway>(), provider.GetRequiredService<TimeProvider>().GetUtcNow));
            services.TryAddScoped<ITrialExpiryProcessor>(provider => provider.GetRequiredService<TrialConversionService>());
            services.AddScoped<IScheduledJobHandler>(provider => new LifecycleJob("trial-payment-reconcile", id,
                provider.GetRequiredService<TrialConversionService>().ReconcileAsync));
        }
        if (Has<IRetentionStore>())
            services.TryAddScoped(provider => new RetentionService(provider.GetRequiredService<IRetentionStore>(),
                provider.GetRequiredService<TimeProvider>().GetUtcNow));
        if (Has<ITenantCleanupAuthority>())
        {
            services.TryAddScoped(provider => new TenantCleanupService(provider.GetRequiredService<ITenantCleanupAuthority>(),
                provider.GetRequiredService<TimeProvider>().GetUtcNow));
            services.AddScoped<IScheduledJobHandler>(provider => new LifecycleJob("trial-retention-cleanup", id,
                provider.GetRequiredService<TenantCleanupService>().RunAsync));
        }
        if (Has<ITrialMenuSwapAuthority>())
        {
            services.TryAddScoped<TrialMenuSwapService>();
            services.AddScoped<IScheduledJobHandler>(provider => new LifecycleJob("trial-menu-swap", id,
                provider.GetRequiredService<TrialMenuSwapService>().RunAsync));
        }
    }

    /// <summary>只接受該產品核定的 F4 測試部署。本機或未配置權威時不應進入任何銀行、宮格與名額操作。</summary>
    internal static bool IsApprovedDeployment(SchedulingOptions? options) =>
        options is { Product: GoodShepherd2Product.Name } &&
        options.OrganizationId == D365TenantApplicationAccountLookup.TestOrganizationId;

    /// <summary>從 F4 已驗作業環境取得固定組織與教會，本文只承載正規 JSON 字串形式的原試用主鍵。</summary>
    private sealed class LifecycleJob(string name, Guid organizationId,
        Func<LifecycleScope, Guid, CancellationToken, Task<TrialLifecycleOutcome>> process) : IScheduledJobHandler
    {
        /// <summary>固定格式名稱，由核定的持久意圖映射到 F4。</summary>
        public string Name => name;

        /// <summary>驗證 F4 本次範圍後交給當次權威依賴，本文無任何實機資料或外部交易資訊。</summary>
        public async Task ExecuteAsync(JobScope scope, string payloadJson, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (scope.Product != GoodShepherd2Product.Name || scope.OrganizationId != organizationId ||
                scope.TenantId is not { } tenantId || tenantId == Guid.Empty ||
                payloadJson is not { Length: 38 } || payloadJson[0] != '"' || payloadJson[^1] != '"' ||
                !Guid.TryParseExact(payloadJson.AsSpan(1, 36), "D", out var trialId) || trialId == Guid.Empty)
                throw new InvalidOperationException("Trial lifecycle job scope is invalid.");
            await process(new LifecycleScope(organizationId, tenantId), trialId, ct).ConfigureAwait(false);
        }
    }
}
