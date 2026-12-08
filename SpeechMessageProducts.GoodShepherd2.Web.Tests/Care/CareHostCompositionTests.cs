/*
檔案整體說明
目的與定位：驗證 G2-3 關懷 F4 工作由 GoodShepherd2 Lane B 組合根依完整依賴條件註冊。
主要功能與流程：使用記憶體服務替身建立 AddLaneB 的最小 Host 組合，檢查偵測與派送 handler 能解析，
並在缺少權威偵測來源時確定兩個 F4 handler 都不會被部分註冊。測試不呼叫排程器、Dataverse 或 LINE。
使用邊界與維護：每個測例獨立建立 DI 容器；替身只提供本案解析所需的無狀態契約，不保存請求、租戶資料或背景工作。
本測試保護 F4 handler 的 AddLaneB 啟用條件及解析契約，不能代表正式資料交易、D365 欄鍵或測試站部署已驗收。
*/
using LineMessagingProcessor.Core.Gateway;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.CareTasks;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd2.Web.Care;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Care;

/// <summary>固定測試 Host 中驗證關懷偵測及投遞工作有條件地經 AddLaneB 接入 F4。</summary>
public sealed class CareHostCompositionTests
{
    private static readonly Guid OrganizationId = Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916");

    /// <summary>權威與 F4/F5 依賴齊備時，AddLaneB 必須註冊且能解析偵測及派送 handler。</summary>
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

    /// <summary>建立明確政策設定及核定測試組織，避免 AddLaneB 從執行環境推導關懷門檻。</summary>
    private static WebApplicationBuilder CreateBuilder(bool includeDetectionAuthority)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration["Care:Detection:RecentWeeks"] = "6";
        builder.Configuration["Care:Detection:BaselineWeeks"] = "6";
        builder.Configuration["Care:Detection:MinimumFrequencyDropPercentagePoints"] = "25";
        builder.Configuration["Care:Detection:NewVisitorFollowUpWeeks"] = "4";
        builder.Services.AddSingleton(new SchedulingOptions("GoodShepherd2", OrganizationId,
            "Server=unused;Database=Synthetic;Integrated Security=true;Encrypt=true"));
        builder.Services.AddSingleton(Mock.Of<IChurchClock>());
        builder.Services.AddSingleton(Mock.Of<IJobScheduler>());
        builder.Services.AddSingleton(Mock.Of<ICareTaskTransactions>());
        builder.Services.AddSingleton<ICareDispatchAuthority, EmptyDispatchAuthority>();
        builder.Services.AddSingleton(Mock.Of<ILinePushGateway>());
        if (includeDetectionAuthority)
            builder.Services.AddSingleton<ICareDetectionSource, EmptyDetectionSource>();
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
