/*
檔案整體說明
目的與定位：驗證 G3-3 F4 服事通知的 AddLaneB 組合、原工作重送及未知讀回。
主要功能與流程：使用獨立容器和無網路替身檢查固定組織與權威依賴。注入同教會與異教會的耐久工作，
驗證未知只查同原通知鍵，錯誤範圍在查回／傳輸前拒絕。合成排程驗證工作只包含正式主鍵。
使用邊界與維護：測試不啟動 Host、D365、SQL、Hangfire、LINE 或背景程序。容器與作用域逐案釋放，
替身不跨案共享或留下計時器。LiveGS2、實際排程及傳輸另取回執。
*/
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Calendar;
using SpeechMessageProducts.GoodShepherd.Core.Service;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using SpeechMessageProducts.GoodShepherd2.Web.Service;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Service;

/// <summary>F4 只在固定部署及正式通知 owner 齊備時提供四個處理器，工作從同原主鍵續作。</summary>
public sealed class ServiceNoticeF4Tests
{
    /// <summary>在錯誤組織或缺投遞 owner 時，四個處理器和排程入口均不註冊。</summary>
    [Theory]
    [InlineData(true, true, 4)]
    [InlineData(true, false, 0)]
    [InlineData(false, true, 0)]
    public void AddLaneB_RequiresCompleteF4Authority(bool fixedOrganization, bool hasOwner, int expected)
    {
        var organization = fixedOrganization ? ServiceNoticeJob.ApprovedOrganizationId : Guid.NewGuid();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Configuration["Channels:OrganizationId"] = organization.ToString("D");
        builder.Services.AddSingleton(new SchedulingOptions("GoodShepherd2", organization,
            "Server=synthetic.invalid;Database=unused;Integrated Security=true"));
        builder.Services.AddSingleton(Mock.Of<IJobScheduler>());
        builder.Services.AddSingleton(Mock.Of<IChurchClock>());
        builder.Services.AddScoped(_ => Mock.Of<IServiceNoticeWorkSource>());
        if (hasOwner)
            builder.Services.AddScoped(_ => Mock.Of<IServiceNotificationOwner>());
        LaneBComposition.AddLaneB(builder);

        using var provider = builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();
        var handlers = scope.ServiceProvider.GetServices<IScheduledJobHandler>().OfType<ServiceNoticeJob>().ToArray();
        Assert.Equal(expected, handlers.Length);
        Assert.Equal(expected, handlers.Select(handler => handler.Name).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(expected > 0, scope.ServiceProvider.GetService<ServiceNoticeSchedule>() is not null);
    }

    /// <summary>重播同一 F4 工作用固定鍵，未知結果只讀原事件，來源換教會便拒絕，兩案均不得呼叫投遞。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnknownWork_OnlyReconcilesSameOriginal(bool foreignChurch)
    {
        var organization = ServiceNoticeJob.ApprovedOrganizationId;
        var church = Guid.NewGuid();
        var request = new JobScope("GoodShepherd2", organization, church);
        var person = new CalendarScope(organization, foreignChurch ? Guid.NewGuid() : church, Guid.NewGuid(), "Asia/Taipei");
        var key = new ServiceNotificationKey(person, Guid.NewGuid(), ServiceNoticeKind.AcceptedRoster);
        var workId = Guid.NewGuid();
        const ServiceNoticeKind kind = ServiceNoticeKind.AcceptedRoster;
        var due = new DateTimeOffset(2026, 12, 12, 0, 0, 0, TimeSpan.Zero);
        var payload = JsonSerializer.Serialize(workId);
        var scheduler = new Mock<IJobScheduler>(MockBehavior.Strict);
        var expectedJobKey = new JobKey(request.Product, "service-accepted-roster", $"{church:N}.{workId:N}");
        scheduler.Setup(item => item.ScheduleAsync(expectedJobKey, due, request, payload, default)).Returns(Task.CompletedTask);
        var registration = new ServiceNoticeSchedule(scheduler.Object);
        await registration.ScheduleAsync(request, workId, kind, due, default);
        await registration.ScheduleAsync(request, workId, kind, due, default);
        scheduler.Verify(item => item.ScheduleAsync(expectedJobKey, due, request, payload, default), Times.Exactly(2));

        var source = new Mock<IServiceNoticeWorkSource>(MockBehavior.Strict);
        source.Setup(item => item.ReadAsync(request, workId, kind, default))
            .ReturnsAsync(new ServiceNoticeWork(workId, key, due, true));
        source.Setup(item => item.ReconcileAsync(request, workId, key, default))
            .ReturnsAsync(ServiceNoticeOutcome.Accepted);
        var owner = new Mock<IServiceNotificationOwner>(MockBehavior.Strict);
        var handler = new ServiceNoticeJob(kind, source.Object, owner.Object, new ChurchClock());

        if (foreignChurch)
            await Assert.ThrowsAsync<InvalidOperationException>(() => handler.ExecuteAsync(request, payload, default));
        else
            await handler.ExecuteAsync(request, payload, default);
        source.Verify(item => item.ReconcileAsync(request, workId, key, default), foreignChurch ? Times.Never() : Times.Once());
        owner.VerifyNoOtherCalls();
    }
}
