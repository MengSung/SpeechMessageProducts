/*
檔案整體說明
目的與定位：驗證 G2-3 關懷的 Lane B 組合根只在固定 goodshepherd20 及相依服務齊備時註冊 D365 adapter、純 Core 操作與 F4 handler。
主要功能與流程：使用記憶體服務替身建立 AddLaneB 的 Host 組合，檢查固定測試組織可解析 Care task transaction、operations、dispatch authority，
以及偵測／派送 F4 handler 與升級／自動結案 Core 操作；錯誤組織、缺少交易、時鐘或偵測來源時確認不越界註冊。
測試只建構 DI 容器，不呼叫排程器、Dataverse 或 LINE，無法證明資料列交易、F4 持久工作、Published 欄鍵或正式派送已完成。
使用邊界與維護：每個測例獨立建立 DI 容器；替身只提供本案解析所需的無狀態契約，不保存請求、租戶資料或背景工作。
本測試保護固定組織 adapter 的 AddLaneB 啟用條件、偵測／派送 handler 的 F4 路由、Core 操作解析，以及缺少正式原事件權威時不註冊升級／自動結案 F4 的拒絕契約；不代表正式資料交易、F4 持久工作、D365 欄鍵或測試站部署已驗收。
*/
using LineMessagingProcessor.Core.Gateway;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using SpeechMessage.Access;
using SpeechMessage.Localization;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.CareTasks;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd2.Web.Care;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Care;

/// <summary>固定測試 Host 中驗證關懷偵測／派送的 F4 handler 與升級／結案 Core 操作各自的註冊條件。</summary>
public sealed class CareHostCompositionTests
{
    private static readonly Guid OrganizationId = Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916");

    /// <summary>權威與傳輸依賴齊備時，AddLaneB 註冊偵測／派送 F4 handler，並解析交易所需的 Core 操作。</summary>
    [Fact]
    public void AddLaneB_ResolvesCareDetectionAndDispatchF4HandlersWhenAuthoritiesExist()
    {
        var builder = CreateBuilder(includeDetectionAuthority: true);
        using var provider = BuildServices(builder);
        using var scope = provider.CreateScope();

        var handlers = scope.ServiceProvider.GetServices<IScheduledJobHandler>().ToArray();

        Assert.Contains(handlers, handler => handler is CareDetectionHandler);
        Assert.Contains(handlers, handler => handler is CareDispatchJob);
        Assert.Contains(handlers, handler => handler.Name == CareDetectionHandler.HandlerName);
        Assert.Contains(handlers, handler => handler.Name == CareDispatchJob.HandlerName);
        Assert.IsType<CareEscalationJob>(scope.ServiceProvider.GetRequiredService<CareEscalationJob>());
        Assert.IsType<CareAutoCloseHandler>(scope.ServiceProvider.GetRequiredService<CareAutoCloseHandler>());
    }

    /// <summary>
    /// 保護 AddLaneB 先註冊固定 goodshepherd20 D365 adapter、再解析偵測及派送 F4 的產品組合契約。
    /// 使用合成 Dataverse manager 與既有無狀態排程／傳輸替身，不呼叫 SDK；斷言三個資料介面及兩個 handler 都可解析，
    /// 同時保留 LiveGS2 未執行的界線。任何註冊順序回歸都會使至少一個 handler 或 adapter 缺席。
    /// </summary>
    [Fact]
    public void AddLaneB_RegistersD365CareAdaptersBeforeF4Composition()
    {
        var builder = CreateBuilder(includeDetectionAuthority: false, addLaneB: false);
        builder.Configuration["Channels:OrganizationId"] = OrganizationId.ToString("D");
        builder.Services.RemoveAll<ICareTaskTransactions>();
        builder.Services.RemoveAll<ICareDispatchAuthority>();
        builder.Services.RemoveAll<ICareOperations>();
        builder.Services.RemoveAll<ICareDetectionSource>();
        builder.Services.AddSingleton(Mock.Of<IDataverseConnectionManager>());

        LaneBComposition.AddLaneB(builder);
        using var provider = BuildServices(builder);
        using var scope = provider.CreateScope();

        Assert.IsType<D365CareTaskTransactions>(scope.ServiceProvider.GetRequiredService<ICareTaskTransactions>());
        Assert.IsType<D365CareOperations>(scope.ServiceProvider.GetRequiredService<ICareOperations>());
        Assert.IsType<D365CareDispatchAuthority>(scope.ServiceProvider.GetRequiredService<ICareDispatchAuthority>());
        var handlers = scope.ServiceProvider.GetServices<IScheduledJobHandler>().ToArray();
        Assert.Contains(handlers, handler => handler is CareDetectionHandler);
        Assert.Contains(handlers, handler => handler is CareDispatchJob);
    }

    /// <summary>只有固定部署同時取得原事件來源及真實交易契約時，F4 才能解析後續工作；合成 Host 不啟動排程。</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void AddLaneB_RegistersCareFollowUpOnlyWithOriginalAuthority(bool approvedOrganization, bool hasSource)
    {
        var builder = CreateBuilder(includeDetectionAuthority: false, addLaneB: false);
        builder.Configuration["Channels:OrganizationId"] = (approvedOrganization ? OrganizationId : Guid.NewGuid()).ToString("D");
        if (hasSource)
            builder.Services.AddScoped<ICareFollowUpWorkSource>(_ => new SyntheticCareFollowUpSource());
        LaneBComposition.AddLaneB(builder);
        using var provider = BuildServices(builder);
        using var scope = provider.CreateScope();

        var enabled = approvedOrganization && hasSource;
        var handlers = scope.ServiceProvider.GetServices<IScheduledJobHandler>().ToArray();
        Assert.Equal(enabled, handlers.Any(handler => handler is CareEscalationF4Handler));
        Assert.Equal(enabled, handlers.Any(handler => handler is CareAutoCloseF4Handler));
        Assert.Equal(enabled, scope.ServiceProvider.GetService<CareFollowUpSchedule>() is not null);
    }

    /// <summary>
    /// 固定測試組織即使已有 Dataverse、F8 群組與政策依賴，缺少耐久原事件權威仍不得解析 D365 後續來源。
    /// 這保護未知交易結果 fail closed，避免把合成或目前任務列誤當成 F4 原事件；測試不連線、不建立排程。
    /// </summary>
    [Fact]
    public void AddLaneB_DoesNotRegisterD365FollowUpSourceWithoutOriginalEventAuthority()
    {
        var builder = CreateBuilder(includeDetectionAuthority: false, addLaneB: false);
        builder.Configuration["Channels:OrganizationId"] = OrganizationId.ToString("D");
        builder.Services.AddSingleton(Mock.Of<IDataverseConnectionManager>());
        builder.Services.AddSingleton(Mock.Of<IAccessGroupSource>());
        builder.Services.AddSingleton(Mock.Of<IAccessPolicy>());

        LaneBComposition.AddLaneB(builder);
        using var provider = BuildServices(builder);
        using var scope = provider.CreateScope();

        Assert.Null(scope.ServiceProvider.GetService<ICareFollowUpWorkSource>());
        Assert.DoesNotContain(scope.ServiceProvider.GetServices<IScheduledJobHandler>(),
            handler => handler is CareEscalationF4Handler or CareAutoCloseF4Handler);
    }

    /// <summary>
    /// 原事件權威、Dataverse lease、F8 群組及政策均由 Host 提供時，AddLaneB 才解析 D365 後續來源。
    /// 僅驗證 DI 的型別與隔離條件，未宣稱事件查詢、欄鍵讀回、交易或 LiveGS2 已完成。
    /// </summary>
    [Fact]
    public void AddLaneB_ResolvesD365FollowUpSourceWhenAllAuthoritiesExist()
    {
        var builder = CreateBuilder(includeDetectionAuthority: false, addLaneB: false);
        builder.Configuration["Channels:OrganizationId"] = OrganizationId.ToString("D");
        builder.Services.AddSingleton(Mock.Of<IDataverseConnectionManager>());
        builder.Services.AddSingleton(Mock.Of<IAccessGroupSource>());
        builder.Services.AddSingleton(Mock.Of<IAccessPolicy>());
        builder.Services.AddSingleton(Mock.Of<ICareFollowUpEventAuthority>());

        LaneBComposition.AddLaneB(builder);
        using var provider = BuildServices(builder);
        using var scope = provider.CreateScope();

        Assert.IsType<D365CareFollowUpWorkSource>(scope.ServiceProvider.GetRequiredService<ICareFollowUpWorkSource>());
    }

    /// <summary>缺少正式偵測來源時不得只註冊無法工作的 F4 handler，派送 handler 亦維持獨立前置判斷。</summary>
    [Fact]
    public void AddLaneB_DoesNotPartiallyRegisterCareJobsWithoutDetectionAuthority()
    {
        var builder = CreateBuilder(includeDetectionAuthority: false);
        using var provider = BuildServices(builder);
        using var scope = provider.CreateScope();

        var handlers = scope.ServiceProvider.GetServices<IScheduledJobHandler>().ToArray();

        Assert.DoesNotContain(handlers, handler => handler is CareDetectionHandler);
        Assert.Contains(handlers, handler => handler is CareDispatchJob);
    }

    /// <summary>
    /// 防止只配置部分 Care 偵測政策時以預設值啟動或靜默停用工作。
    /// 測試提供合成來源與交易依賴、故意缺少基準週數，並斷言 AddLaneB 在註冊 handler 前拒絕組態。
    /// 這保護部署門檻完整性，不建立排程、Dataverse lease、測試資料或背景 task。
    /// </summary>
    [Fact]
    public void AddLaneB_RejectsPartiallyConfiguredCareDetectionPolicy()
    {
        var builder = CreateBuilder(includeDetectionAuthority: true, addLaneB: false);
        builder.Configuration["Care:Detection:BaselineWeeks"] = null;

        var exception = Assert.Throws<InvalidOperationException>(() => LaneBComposition.AddLaneB(builder));

        Assert.Contains("關懷偵測需明確且有效的伺服器門檻設定", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(builder.Services, descriptor => descriptor.ServiceType == typeof(CareDetectionHandler));
    }

    /// <summary>缺少 Care 交易或任一必要時鐘時，不註冊無法完成的純 Core 操作服務。</summary>
    [Theory]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    public void AddLaneB_DoesNotRegisterCareOperationsWithoutTheirRequiredOwners(
        bool includeTransactions, bool includeUtcClock, bool includeChurchClock)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddSingleton(new SchedulingOptions("GoodShepherd2", OrganizationId,
            "Server=unused;Database=Synthetic;Integrated Security=true;Encrypt=true"));
        builder.Services.AddSingleton(Mock.Of<IJobScheduler>());
        if (includeUtcClock)
            builder.Services.AddSingleton(Mock.Of<IClock>());
        if (includeChurchClock)
            builder.Services.AddSingleton(Mock.Of<IChurchClock>());
        if (includeTransactions)
            builder.Services.AddSingleton(Mock.Of<ICareTaskTransactions>());

        LaneBComposition.AddLaneB(builder);
        using var provider = BuildServices(builder);
        using var scope = provider.CreateScope();

        Assert.Equal(includeTransactions && includeUtcClock,
            scope.ServiceProvider.GetService<CareEscalationJob>() is not null);
        Assert.Equal(includeTransactions && includeChurchClock,
            scope.ServiceProvider.GetService<CareAutoCloseHandler>() is not null);
    }

    /// <summary>唯讀 Care 來源只在 Channels 組織與不可變部署同為核定測試組織時可解析。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AddLaneB_RegistersCareReadSourceOnlyForApprovedTestOrganization(bool approvedOrganization)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration["Channels:OrganizationId"] = approvedOrganization
            ? OrganizationId.ToString("D") : Guid.NewGuid().ToString("D");
        builder.Services.AddSingleton(new SchedulingOptions("GoodShepherd2", OrganizationId,
            "Server=unused;Database=Synthetic;Integrated Security=true;Encrypt=true"));
        builder.Services.AddSingleton(Mock.Of<IDataverseConnectionManager>());
        builder.Services.AddSingleton(Mock.Of<IChurchClock>());
        builder.Services.AddSingleton(Mock.Of<IClock>());

        LaneBComposition.AddLaneB(builder);
        using var provider = BuildServices(builder);
        using var scope = provider.CreateScope();

        var source = scope.ServiceProvider.GetService<ICareDetectionSource>();
        if (approvedOrganization)
            Assert.IsType<D365CareDetectionSource>(source);
        else
            Assert.Null(source);
        Assert.DoesNotContain(scope.ServiceProvider.GetServices<IScheduledJobHandler>(),
            handler => handler is CareDetectionHandler);
    }

    /// <summary>固定 goodshepherd20 可解析 D365 候選。既有排程器、時鐘及傳輸存在但偵測政策未配置時，啟動仍應成功且候選不啟用 F4。</summary>
    [Fact]
    public void AddLaneB_ResolvesCareCandidatesWithoutRegisteringF4()
    {
        var builder = CreateBuilder(includeDetectionAuthority: false, addLaneB: false);
        builder.Configuration["Channels:OrganizationId"] = OrganizationId.ToString("D");
        builder.Configuration["Care:Detection:RecentWeeks"] = null;
        builder.Configuration["Care:Detection:BaselineWeeks"] = null;
        builder.Configuration["Care:Detection:MinimumFrequencyDropPercentagePoints"] = null;
        builder.Configuration["Care:Detection:NewVisitorFollowUpWeeks"] = null;
        builder.Services.RemoveAll<ICareTaskTransactions>();
        builder.Services.RemoveAll<ICareDispatchAuthority>();
        builder.Services.RemoveAll<ICareOperations>();
        builder.Services.RemoveAll<MenuJobChannelAuthority>();
        builder.Services.AddSingleton(Mock.Of<IDataverseConnectionManager>());
        builder.Services.AddSingleton<ILinePushGateway>(Mock.Of<ILinePushGateway>());

        LaneBComposition.AddLaneB(builder);
        using var provider = BuildServices(builder);
        using var scope = provider.CreateScope();

        Assert.IsType<D365CareTaskTransactions>(scope.ServiceProvider.GetRequiredService<ICareTaskTransactions>());
        Assert.IsType<D365CareOperations>(scope.ServiceProvider.GetRequiredService<ICareOperations>());
        Assert.IsType<D365CareDispatchAuthority>(scope.ServiceProvider.GetRequiredService<ICareDispatchAuthority>());

        var handlers = scope.ServiceProvider.GetServices<IScheduledJobHandler>().ToArray();
        Assert.DoesNotContain(handlers, handler => handler is CareDetectionHandler or CareDispatchJob);
        Assert.Null(scope.ServiceProvider.GetService<ICareFollowUpWorkSource>());
        Assert.DoesNotContain(handlers, handler => handler is CareEscalationF4Handler or CareAutoCloseF4Handler);
        Assert.IsType<CareEscalationJob>(scope.ServiceProvider.GetRequiredService<CareEscalationJob>());
        Assert.IsType<CareAutoCloseHandler>(scope.ServiceProvider.GetRequiredService<CareAutoCloseHandler>());
    }

    /// <summary>Channels 組織與固定 D365 部署不一致時，不可註冊任何 Care D365 資料端或 F4 handler。</summary>
    [Fact]
    public void AddLaneB_DoesNotRegisterCareD365AdaptersForAnotherOrganization()
    {
        var builder = CreateBuilder(includeDetectionAuthority: false, addLaneB: false);
        builder.Configuration["Channels:OrganizationId"] = Guid.NewGuid().ToString("D");
        builder.Services.RemoveAll<ICareTaskTransactions>();
        builder.Services.RemoveAll<ICareDispatchAuthority>();
        builder.Services.RemoveAll<ICareOperations>();
        builder.Services.AddSingleton(Mock.Of<IDataverseConnectionManager>());
        builder.Services.AddSingleton<ILinePushGateway>(Mock.Of<ILinePushGateway>());

        LaneBComposition.AddLaneB(builder);
        using var provider = BuildServices(builder);
        using var scope = provider.CreateScope();

        Assert.Null(scope.ServiceProvider.GetService<ICareTaskTransactions>());
        Assert.Null(scope.ServiceProvider.GetService<ICareOperations>());
        Assert.Null(scope.ServiceProvider.GetService<ICareDispatchAuthority>());
        Assert.DoesNotContain(scope.ServiceProvider.GetServices<IScheduledJobHandler>(),
            handler => handler is CareDetectionHandler or CareDispatchJob);
    }

    /// <summary>建立明確政策設定及核定測試組織，避免 AddLaneB 從執行環境推導關懷門檻。</summary>
    private static WebApplicationBuilder CreateBuilder(bool includeDetectionAuthority, bool addLaneB = true)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration["Channels:OrganizationId"] = OrganizationId.ToString("D");
        builder.Configuration["Care:Detection:RecentWeeks"] = "6";
        builder.Configuration["Care:Detection:BaselineWeeks"] = "6";
        builder.Configuration["Care:Detection:MinimumFrequencyDropPercentagePoints"] = "25";
        builder.Configuration["Care:Detection:NewVisitorFollowUpWeeks"] = "4";
        builder.Services.AddSingleton(new SchedulingOptions("GoodShepherd2", OrganizationId,
            "Server=unused;Database=Synthetic;Integrated Security=true;Encrypt=true"));
        builder.Services.AddSingleton(Mock.Of<IChurchClock>());
        builder.Services.AddSingleton(Mock.Of<IClock>());
        builder.Services.AddSingleton(Mock.Of<IJobScheduler>());
        builder.Services.AddSingleton(Mock.Of<ICareTaskTransactions>());
        builder.Services.AddSingleton(Mock.Of<ICareOperations>());
        builder.Services.AddSingleton<ICareDispatchAuthority, EmptyDispatchAuthority>();
        builder.Services.AddSingleton(Mock.Of<ILinePushGateway>());
        var liff = new LiffOptions("login-channel-test", "messaging-channel-test", "liff-test-123");
        var dataverse = Mock.Of<IDataverseConnectionManager>();
        builder.Services.AddSingleton(liff);
        builder.Services.AddSingleton(new MenuJobChannelAuthority(dataverse,
            new SchedulingOptions("GoodShepherd2", OrganizationId,
                "Server=unused;Database=Synthetic;Integrated Security=true;Encrypt=true"), liff));
        if (includeDetectionAuthority)
            builder.Services.AddSingleton<ICareDetectionSource, EmptyDetectionSource>();
        if (addLaneB)
            LaneBComposition.AddLaneB(builder);
        return builder;
    }

    /// <summary>建構只含服務註冊的容器，不啟動 Host 或任何外部連線。</summary>
    private static ServiceProvider BuildServices(WebApplicationBuilder builder) =>
        builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

    /// <summary>固定空批次替身；解析測試不執行 F4，也不取得或保存業務資料。</summary>
    private sealed class EmptyDetectionSource : ICareDetectionSource
    {
        /// <summary>若測試意外執行偵測，取消照常傳遞並以未知拒絕，避免假資料觸發任務建立。</summary>
        public Task<CareDetectionBatch?> ReadAsync(AttendanceScope scope, DateTimeOffset scheduledForUtc,
            DateTime triggerWeek, int maximumSeries, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<CareDetectionBatch?>(null);
        }
    }

    /// <summary>固定拒絕的派送替身；此組合測試只解析 F4 handler，不許發送任何訊息。</summary>
    private sealed class EmptyDispatchAuthority : ICareDispatchAuthority
    {
        /// <summary>未有合成原保留事件，因此永遠不交付可派送資料。</summary>
        public ValueTask<CareDispatchReservation?> ReadReservedAsync(AttendanceScope scope, Guid eventId,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return ValueTask.FromResult<CareDispatchReservation?>(null);
        }

        /// <summary>無原事件就不可能解析當前收件人。</summary>
        public ValueTask<CareDispatchBinding?> ResolveCurrentAsync(CareDispatchReservation reservation,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return ValueTask.FromResult<CareDispatchBinding?>(null);
        }
    }
}
