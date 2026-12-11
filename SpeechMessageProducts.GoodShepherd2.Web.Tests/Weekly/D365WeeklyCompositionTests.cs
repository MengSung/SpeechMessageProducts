/*
檔案整體說明
目的與定位：驗證 AddLaneB 在固定 goodshepherd20 測試組態下註冊 G2-2 七個 D365 介面，並由 WeeklyHosting 把完整服務接入 F4。
主要功能與流程：使用真正 LaneBComposition 與 WeeklyHosting，只以合成 D365 manager、F8 policy、ChurchClock、F4 scheduler 及 F5 gateway 組建 Host；逐一解析 report、snapshot、area、recipient、tenant、List mapping、access authority 與出席轉接，檢查週報端點依賴及 F4 schedule/publish handlers 可用。
使用邊界與維護：測試不啟動 Host、不執行 SQL/D365/LINE I/O、不保留租約或背景作業。固定組織來自核定 goodshepherd20 常數，不能以開發者組織或 request 值替代。
故障注入與決定性斷言：用假 D365 連線管理器避免外部連線，並確認所有服務只能解析成正式 D365 adapter，兩個 F4 handler 與 recurring schedule registration 同時存在；這只證明離線組合，不代表 Published metadata、部署站或 LiveGS2 通過。
*/
using LineMessagingProcessor.Core.Gateway;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SpeechMessage.Access;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd.Core.WeeklyRollup;
using SpeechMessageProducts.GoodShepherd2.Web.Daily.Seed;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using SpeechMessageProducts.GoodShepherd2.Web.Weekly;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Weekly;

/// <summary>以真正 LaneBComposition 確認 G2-2 資料端、F8、F5 及 F4 依賴能完整解析。</summary>
public sealed class D365WeeklyCompositionTests
{
    /// <summary>固定測試組織下七個 ports 均指向正式 D365 adapter，並登記 F4 週期及週報工作。</summary>
    [Fact]
    public async Task AddLaneB_RegistersWeeklyD365PortsAndF4Handlers()
    {
        var builder = WebApplication.CreateBuilder();
        await using var diagnostics = new ExceptionDiagnostics(Path.GetTempPath(), outputOptions: new(false, false));
        var organization = D365WeeklyDirectories.GoodShepherd20Organization;
        builder.Configuration["Channels:OrganizationId"] = organization.ToString("D");
        builder.Configuration["Scheduling:OrganizationId"] = organization.ToString("D");
        builder.Services.AddSingleton(new SchedulingOptions("GoodShepherd2", organization,
            "Server=127.0.0.1;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true"));
        builder.Services.AddSingleton(new LiffOptions("test-messaging-channel", "test-liff", "test-application"));
        builder.Services.AddSingleton(Mock.Of<IDataverseConnectionManager>(MockBehavior.Strict));
        builder.Services.AddSingleton(Mock.Of<IChurchClock>(MockBehavior.Strict));
        builder.Services.AddSingleton(Mock.Of<IAccessPolicy>(MockBehavior.Strict));
        builder.Services.AddSingleton(Mock.Of<IJobScheduler>(MockBehavior.Strict));
        builder.Services.AddSingleton(Mock.Of<ILinePushGateway>(MockBehavior.Strict));
        builder.Services.AddSingleton(diagnostics);

        LaneBComposition.AddLaneB(builder);

        using var app = builder.Build();
        using var scope = app.Services.CreateScope();
        var services = scope.ServiceProvider;

        Assert.IsType<D365WeeklyReportStore>(services.GetRequiredService<IWeeklyReportStore>());
        Assert.IsType<D365WeeklySnapshotStore>(services.GetRequiredService<IWeeklySnapshotStore>());
        Assert.IsType<D365WeeklyAreaDirectory>(services.GetRequiredService<IWeeklyAreaDirectory>());
        Assert.IsType<D365WeeklyAreaRecipientAuthority>(services.GetRequiredService<IWeeklyAreaRecipientAuthority>());
        Assert.IsType<D365WeeklyDirectories>(services.GetRequiredService<IWeeklyTenantDirectory>());
        Assert.IsType<D365WeeklyDirectories>(services.GetRequiredService<IWeeklyAttendanceListMappingSource>());
        Assert.IsType<D365WeeklyAccessAuthority>(services.GetRequiredService<IWeeklyAccessAuthority>());
        Assert.IsType<D365WeeklyAccessGroupSource>(app.Services.GetRequiredService<IAccessGroupSource>());
        Assert.IsType<WeeklyAttendanceQueryAdapter>(services.GetRequiredService<IWeeklyAttendanceQuery>());
        Assert.NotNull(services.GetRequiredService<WeeklyReportService>());
        Assert.NotNull(services.GetRequiredService<WeeklyRollupJob>());
        Assert.NotNull(services.GetRequiredService<AreaLeaderReportJob>());
        var jobs = services.GetServices<IScheduledJobHandler>().Select(job => job.Name).ToHashSet(StringComparer.Ordinal);
        Assert.Contains(WeeklyScheduleJob.JobName, jobs);
        Assert.Contains(WeeklyPublishJob.JobName, jobs);
        Assert.Contains(app.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>(),
            service => service is WeeklyScheduleRegistration);
    }
}
