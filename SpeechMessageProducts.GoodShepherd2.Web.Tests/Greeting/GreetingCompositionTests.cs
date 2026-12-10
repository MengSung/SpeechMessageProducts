/*
檔案整體說明
目的與定位：保護 G2-4 Greeting 的 Web 組合邊界，確認固定 GoodShepherd2／goodshepherd20 部署與正式 F4 排程契約、資料、授權、額度及派送依賴都齊備後才註冊工作處理器。
主要功能與流程：使用有效但不會開線的排程設定、合成時鐘及 Moq 介面替身建立 DI 容器，呼叫 GreetingHosting.Add，解析規劃與派送兩個 scoped F4 handler；另移除一項權威依賴，確認不會留下部分註冊。
使用邊界與維護：測試不呼叫 D365、SQL、F4 runtime 或 LINE，不把測試替身註冊為產品服務。測試容器及 scope 由 using 確定釋放，替身不持有背景工作、連線或可變跨案例狀態。
驗證契約：只有固定產品、固定 goodshepherd20 組織及完整依賴必須提供兩個固定名稱的 handler 與可解析的 Core 業務服務；錯產品、錯組織或缺少任一依賴時，不得註冊 F4 功能。成功只代表離線組合可解析，不代表正式資料端、交易或推播已接線。
*/
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Greeting;
using SpeechMessageProducts.GoodShepherd2.Web.Greeting;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Greeting;

/// <summary>驗證 Greeting Host 只在必要權威完整時接入 F4，並可由每次工作的 DI scope 建立處理器。</summary>
public sealed class GreetingCompositionTests
{
    private static readonly Guid OrganizationId = Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916");

    /// <summary>
    /// 保護完整組合下的 F4 契約：依賴存在時同一 scope 可解析規劃、派送兩個 handler 及核心規則服務。
    /// 合成替身不執行資料讀寫或外部傳輸，決定性斷言是兩個固定路由各恰好註冊一次且能解析。
    /// </summary>
    [Fact]
    public void GreetingHostingRegistersBothF4HandlersWhenAllAuthoritiesArePresent()
    {
        var services = CreateServices();
        GreetingHosting.Add(services);

        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var handlers = scope.ServiceProvider.GetServices<IScheduledJobHandler>().ToArray();

        Assert.Collection(handlers,
            handler => Assert.Equal("greeting-plan", handler.Name),
            handler => Assert.Equal("greeting-dispatch", handler.Name));
        Assert.IsType<GreetingPlanner>(scope.ServiceProvider.GetRequiredService<GreetingPlanner>());
        Assert.IsType<GreetingCap>(scope.ServiceProvider.GetRequiredService<GreetingCap>());
        Assert.IsType<GreetingJob>(scope.ServiceProvider.GetRequiredService<GreetingJob>());
        Assert.NotSame(handlers[0], handlers[1]);
    }

    /// <summary>
    /// 保護 F4 不會接收依賴不完整的祝福工作。移除規劃資料權威後，設定與其他合成權威仍存在，
    /// 但兩個 handler 及其 scoped 業務服務都不得註冊，避免只排規劃或只處理派送。
    /// </summary>
    [Fact]
    public void GreetingHostingDoesNotPartiallyRegisterWhenPlanAuthorityIsMissing()
    {
        var services = CreateServices(missingDependency: nameof(IGreetingPlanAuthority));
        GreetingHosting.Add(services);

        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();

        Assert.Empty(scope.ServiceProvider.GetServices<IScheduledJobHandler>());
        Assert.Null(scope.ServiceProvider.GetService<GreetingPlanner>());
        Assert.Null(scope.ServiceProvider.GetService<GreetingCap>());
        Assert.Null(scope.ServiceProvider.GetService<GreetingJob>());
    }

    /// <summary>
    /// 逐一移除 F4 與祝福資料流程的每個必要依賴，注入啟動時可能出現的組態缺件。
    /// 決定性斷言是每個缺件都不註冊規劃或派送 handler，也不註冊可被其他入口誤用的核心業務服務。
    /// 全程使用合成服務，不建立 F4 worker、D365／SQL 連線或 LINE 傳輸。
    /// </summary>
    [Theory]
    [InlineData(nameof(IGreetingPlanAuthority))]
    [InlineData(nameof(IGreetingAuthority))]
    [InlineData(nameof(IGreetingCapStore))]
    [InlineData(nameof(IGreetingDelivery))]
    [InlineData(nameof(IJobScheduler))]
    [InlineData(nameof(IChurchClock))]
    public void GreetingHosting_FailsClosedForEveryMissingDependency(string missingDependency)
    {
        var services = CreateServices(missingDependency);
        GreetingHosting.Add(services);

        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();

        Assert.Empty(scope.ServiceProvider.GetServices<IScheduledJobHandler>());
        Assert.Null(scope.ServiceProvider.GetService<GreetingPlanner>());
        Assert.Null(scope.ServiceProvider.GetService<GreetingCap>());
        Assert.Null(scope.ServiceProvider.GetService<GreetingJob>());
    }

    /// <summary>祝福 F4 僅能在核定產品及 goodshepherd20 組織解析，其他部署即使依賴齊備也保持關閉。</summary>
    [Theory]
    [InlineData("GoodButler", "ec4d281b-bbe7-f111-8cce-00155d007916")]
    [InlineData("GoodShepherd2", "00000000-0000-0000-0000-000000000001")]
    public void GreetingHosting_DoesNotRegisterHandlersOutsideApprovedDeployment(string product, string organization)
    {
        var services = CreateServices(product, Guid.Parse(organization));
        GreetingHosting.Add(services);

        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();

        Assert.Empty(scope.ServiceProvider.GetServices<IScheduledJobHandler>());
        Assert.Null(scope.ServiceProvider.GetService<GreetingPlanner>());
        Assert.Null(scope.ServiceProvider.GetService<GreetingCap>());
        Assert.Null(scope.ServiceProvider.GetService<GreetingJob>());
    }

    /// <summary>建立單一測試擁有的最小 Host 服務集合，並可精確移除一項依賴注入缺件。</summary>
    /// <param name="missingDependency">要從合成容器移除的型別名稱；空值代表全部依賴齊備。</param>
    /// <returns>可供 GreetingHosting 條件檢查的合成服務集合。</returns>
    private static ServiceCollection CreateServices(string? missingDependency = null) =>
        CreateServices("GoodShepherd2", OrganizationId, missingDependency);

    /// <summary>建立只供組合邊界測試使用的排程快照，可獨立替換產品或組織以驗證拒絕路徑。</summary>
    private static ServiceCollection CreateServices(string product, Guid organizationId, string? missingDependency = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton(new SchedulingOptions(product, organizationId,
            "Server=localhost;Database=GreetingCompositionTests;Encrypt=True;TrustServerCertificate=False;"));
        AddIfPresent<IJobScheduler>(services, missingDependency);
        AddIfPresent<IChurchClock>(services, missingDependency);
        AddIfPresent<IGreetingAuthority>(services, missingDependency);
        AddIfPresent<IGreetingCapStore>(services, missingDependency);
        AddIfPresent<IGreetingDelivery>(services, missingDependency);
        if (missingDependency != nameof(IGreetingPlanAuthority))
            services.AddSingleton<IGreetingPlanAuthority, EmptyPlanAuthority>();

        return services;
    }

    /// <summary>只在非故障案例註冊合成替身，讓每次測試精確模擬單一缺件。</summary>
    /// <typeparam name="T">Host 需要的固定服務契約。</typeparam>
    /// <param name="services">本案例獨占的 DI 服務集合。</param>
    /// <param name="missingDependency">缺件型別名稱。</param>
    private static void AddIfPresent<T>(IServiceCollection services, string? missingDependency) where T : class
    {
        if (missingDependency != typeof(T).Name)
            services.AddSingleton(Mock.Of<T>());
    }

    /// <summary>提供固定空頁的離線來源，驗證容器可解析內部 Host 權威而不做代理或執行資料存取。</summary>
    private sealed class EmptyPlanAuthority : IGreetingPlanAuthority
    {
        /// <summary>本測試僅解析 handler，不請求資料；若流程呼叫此處，回傳無更多資料的空來源結果。</summary>
        public Task<GreetingPlanPage?> ReadPageAsync(GreetingScope scope, DateTimeOffset scheduledUtc,
            Guid afterContactId, int maximumRows, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<GreetingPlanPage?>(null);
        }
    }
}
