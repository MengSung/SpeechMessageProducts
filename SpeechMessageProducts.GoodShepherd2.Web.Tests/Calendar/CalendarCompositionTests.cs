/*
檔案整體說明
目的與定位：驗證 G3-1 D365 日曆 viewer/read authority 與事件／封鎖日 writer 由 AddLaneB 限定註冊在核定 goodshepherd20 測試組織，並在資料交易與提醒投遞 owner 缺席時保持 fail closed。
主要功能與流程：建立不啟動的 Host builder，分別設定核定與非核定組織，呼叫正式線 B composition，
檢查 viewer/read 兩個 authority 是否同時註冊，並於核定組織的 scoped provider 解析同一個 D365 authority；
不論原來源同交易條件是否存在，兩個 D365 writer 都可解析，提醒資料層另需原通道與交易權威，缺 fence 時資料操作仍拒絕；
缺派送權威時不註冊提醒工作或停課協調器。
使用邊界與維護：測試替身只提供不會被呼叫的 Dataverse manager 與教會時鐘，不建立 SDK lease、網路連線、
LINE client 或 F4 工作。每個 DI provider 與 scope 都由測試明確 Dispose。測試只證 Host 組合及組織限制，
不代表 Calendar 來源、受眾、交易或 D365 實機已就緒。
*/
using System;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SpeechMessage.Localization;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Calendar;
using SpeechMessageProducts.GoodShepherd2.Web.Calendar;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Calendar;

/// <summary>核對 AddLaneB 只在固定 goodshepherd20 組織註冊可解析的 D365 Calendar 權威。</summary>
public sealed class CalendarCompositionTests
{
    private static readonly Guid OrganizationId = Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916");

    /// <summary>錯誤組織零註冊，核定測試組織提供 scoped authority 與 writer；缺 fence 不會使 writer 操作獲准。</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void AddLaneB_RegistersCalendarAuthorityOnlyForApprovedOrganization(bool approvedOrganization, bool includeFence)
    {
        var configuredOrganization = approvedOrganization ? OrganizationId : Guid.NewGuid();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Configuration["Channels:OrganizationId"] = configuredOrganization.ToString("D");
        builder.Services.AddSingleton(new SchedulingOptions("GoodShepherd2", configuredOrganization,
            "Server=synthetic.invalid;Database=unused;Integrated Security=true"));
        builder.Services.AddSingleton(Mock.Of<IDataverseConnectionManager>());
        builder.Services.AddSingleton(Mock.Of<IChurchClock>());
        builder.Services.AddSingleton(new LiffOptions("12345", "1234", ""));

        if (includeFence)
            builder.Services.AddScoped(_ => Mock.Of<ICalendarProjectionCommitFence>());

        if (includeFence)
            builder.Services.AddScoped(_ => Mock.Of<IReminderCommitAuthority>());
        LaneBComposition.AddLaneB(builder);
        Assert.Equal(approvedOrganization && includeFence,
            builder.Services.Any(item => item.ServiceType == typeof(IReminderDeliveryStore)));

        var viewer = builder.Services.Where(item => item.ServiceType == typeof(ICalendarViewerAuthority));
        var reader = builder.Services.Where(item => item.ServiceType == typeof(ICalendarReadAuthority));
        Assert.Equal(approvedOrganization ? 1 : 0, viewer.Count());
        Assert.Equal(approvedOrganization ? 1 : 0, reader.Count());
        var expectedWriters = approvedOrganization ? 1 : 0;
        Assert.Equal(expectedWriters, builder.Services.Count(item => item.ServiceType == typeof(ICalendarEventWriter)));
        Assert.Equal(expectedWriters, builder.Services.Count(item => item.ServiceType == typeof(IBlockedDateWriter)));
        if (!approvedOrganization)
        {
            using var rejectedProvider = builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
            using var rejectedScope = rejectedProvider.CreateScope();
            Assert.Null(rejectedScope.ServiceProvider.GetService<CalendarService>());
            Assert.Null(rejectedScope.ServiceProvider.GetService<ReminderDispatchJob>());
            Assert.Null(rejectedScope.ServiceProvider.GetService<CancellationNotice>());
            return;
        }

        Assert.Equal(ServiceLifetime.Scoped, Assert.Single(viewer).Lifetime);
        Assert.Equal(ServiceLifetime.Scoped, Assert.Single(reader).Lifetime);
        using var provider = builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();
        var viewerAuthority = scope.ServiceProvider.GetRequiredService<ICalendarViewerAuthority>();
        var readAuthority = scope.ServiceProvider.GetRequiredService<ICalendarReadAuthority>();
        Assert.IsType<D365CalendarAuthority>(viewerAuthority);
        Assert.Same(viewerAuthority, readAuthority);
        if (includeFence)
            Assert.IsType<D365ReminderDeliveryStore>(scope.ServiceProvider.GetRequiredService<IReminderDeliveryStore>());
        Assert.IsType<D365CalendarEventWriter>(scope.ServiceProvider.GetRequiredService<ICalendarEventWriter>());
        Assert.IsType<D365BlockedDateWriter>(scope.ServiceProvider.GetRequiredService<IBlockedDateWriter>());
        Assert.Null(scope.ServiceProvider.GetService<ReminderDispatchJob>());
        Assert.Null(scope.ServiceProvider.GetService<CancellationNotice>());
    }
}
