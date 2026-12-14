/*
檔案整體說明
目的與定位：測試 G3-1 的 AddLaneB 日曆 F4 接線及原工作範圍。
主要流程：為固定與非固定組織建立不啟動的容器，注入單案 scheduler、原工作來源、派送 store 及 gateway。
檢查雙處理器的註冊及排程鍵；注入跨教會回執、無效原工作本文與原事件查詢 IOException，確認越界、無效本文及未知查詢結果
都不會觸發持久派送或被誤判為已查無工作。
使用邊界與維護：SDK、SQL、LINE 皆不連線。mock 只活在單一測試方法或 DI scope，測試結束確定釋放 scope 和容器；
確認是否註冊與故障隔離，不冒充發布結構、持久排程觸發或 LINE 傳輸通過。
*/
using System.IO;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Calendar;
using SpeechMessageProducts.GoodShepherd2.Web.Calendar;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Calendar;

/// <summary>測試日曆工作只有完整來源與固定組織才接線，避免提交無法執行或越權的派送。</summary>
public sealed class CalendarNotificationF4Tests
{
    private static readonly Guid Organization = D365CalendarAuthority.GoodsShepherd20Organization;
    private static readonly string[] ExpectedHandlers = ["calendar-cancellation", "calendar-reminder"];

    /// <summary>完整具備正式來源與固定組織時解析兩個 handler。缺任一條件時不允許排程。</summary>
    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    public void AddLaneB_RequiresFixedOrganizationAndSource(bool approvedOrganization, bool includeSource, bool expected)
    {
        var configured = approvedOrganization ? Organization : Guid.NewGuid();
        var scheduler = new Mock<IJobScheduler>(MockBehavior.Strict);
        var builder = WebApplication.CreateSlimBuilder();
        builder.Configuration["Channels:OrganizationId"] = configured.ToString("D");
        builder.Services.AddSingleton(new SchedulingOptions("GoodShepherd2", configured,
            "Server=synthetic.invalid;Database=unused;Integrated Security=true"));
        builder.Services.AddSingleton(scheduler.Object);
        builder.Services.AddSingleton(Mock.Of<IChurchClock>());
        builder.Services.AddScoped(_ => Mock.Of<IReminderDeliveryStore>());
        builder.Services.AddScoped(_ => Mock.Of<IReminderDeliveryGateway>());
        if (includeSource)
            builder.Services.AddScoped(_ => Mock.Of<ICalendarNotificationWorkSource>());
        LaneBComposition.AddLaneB(builder);

        using var provider = builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();
        var handlers = scope.ServiceProvider.GetServices<IScheduledJobHandler>().OfType<CalendarNotificationJob>()
            .Select(handler => handler.Name).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(expected ? ExpectedHandlers : [], handlers);
        Assert.Equal(expected, scope.ServiceProvider.GetService<CalendarNotificationSchedule>() is not null);
        Assert.Equal(expected, scope.ServiceProvider.GetService<ReminderDispatchJob>() is not null);
        Assert.Equal(expected, scope.ServiceProvider.GetService<CancellationNotice>() is not null);
        scheduler.VerifyNoOtherCalls();
    }

    /// <summary>同一 GUID 在兩種用途用不同鍵，原工作重送固定本文，跨教會的來源回執不得觸發持久派送或傳輸。</summary>
    [Fact]
    public async Task ScheduleAndExecution_KeepOriginalWorkAndRejectForeignRecipient()
    {
        var scheduler = new Mock<IJobScheduler>(MockBehavior.Strict);
        var scope = new JobScope("GoodShepherd2", Organization, Guid.NewGuid());
        var workId = Guid.NewGuid();
        var through = new DateTimeOffset(2026, 12, 12, 0, 0, 0, TimeSpan.Zero);
        var keys = new List<JobKey>();
        scheduler.Setup(owner => owner.ScheduleAsync(It.IsAny<JobKey>(), through, scope, JsonSerializer.Serialize(workId),
                It.IsAny<CancellationToken>()))
            .Callback<JobKey, DateTimeOffset, JobScope, string, CancellationToken>((key, _, _, _, _) => keys.Add(key))
            .Returns(Task.CompletedTask);

        var schedule = new CalendarNotificationSchedule(scheduler.Object);
        await schedule.ScheduleReminderAsync(scope, workId, through, default);
        await schedule.ScheduleReminderAsync(scope, workId, through, default);
        await schedule.ScheduleCancellationAsync(scope, workId, through, default);
        Assert.Equal(3, keys.Count);
        Assert.Equal(keys[0], keys[1]);
        Assert.NotEqual(keys[0], keys[2]);

        var source = new Mock<ICalendarNotificationWorkSource>(MockBehavior.Strict);
        var foreign = new CalendarScope(Organization, Guid.NewGuid(), Guid.NewGuid(), "Asia/Taipei");
        source.Setup(owner => owner.ReadReminderAsync(scope, workId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CalendarReminderWork(workId, foreign, through));
        var clock = new ChurchClock();
        var store = new Mock<IReminderDeliveryStore>(MockBehavior.Strict);
        var gateway = new Mock<IReminderDeliveryGateway>(MockBehavior.Strict);
        var dispatch = new ReminderDispatchJob(clock, store.Object, gateway.Object);
        var handler = new CalendarNotificationJob(CalendarNotificationKind.Reminder, source.Object,
            dispatch, new CancellationNotice(clock, dispatch));

        await Assert.ThrowsAsync<InvalidOperationException>(() => handler.ExecuteAsync(scope, JsonSerializer.Serialize(workId), default));
        store.VerifyNoOtherCalls();
        gateway.VerifyNoOtherCalls();
    }

    /// <summary>空白本文或空 GUID 在查詢來源前拒絕，保護 F4 不把無效識別轉成查無或派送。</summary>
    [Theory]
    [InlineData("")]
    [InlineData("\"00000000-0000-0000-0000-000000000000\"")]
    public async Task ExecuteAsync_RejectsInvalidOriginalWorkBeforeSourceLookup(string payload)
    {
        var source = new Mock<ICalendarNotificationWorkSource>(MockBehavior.Strict);
        var clock = new ChurchClock();
        var store = new Mock<IReminderDeliveryStore>(MockBehavior.Strict);
        var gateway = new Mock<IReminderDeliveryGateway>(MockBehavior.Strict);
        var dispatch = new ReminderDispatchJob(clock, store.Object, gateway.Object);
        var handler = new CalendarNotificationJob(CalendarNotificationKind.Reminder, source.Object,
            dispatch, new CancellationNotice(clock, dispatch));
        var scope = new JobScope("GoodShepherd2", Organization, Guid.NewGuid());

        await Assert.ThrowsAsync<InvalidOperationException>(() => handler.ExecuteAsync(scope, payload, default));

        source.VerifyNoOtherCalls();
        store.VerifyNoOtherCalls();
        gateway.VerifyNoOtherCalls();
    }

    /// <summary>原工作讀取故障須原樣傳遞，不能轉為權威查無或進入提醒保留與傳輸。</summary>
    [Fact]
    public async Task ExecuteAsync_PreservesOriginalSourceFailureWithoutDispatch()
    {
        var scope = new JobScope("GoodShepherd2", Organization, Guid.NewGuid());
        var workId = Guid.NewGuid();
        var fault = new IOException("Synthetic calendar source failure.");
        var source = new Mock<ICalendarNotificationWorkSource>(MockBehavior.Strict);
        source.Setup(owner => owner.ReadReminderAsync(scope, workId, It.IsAny<CancellationToken>()))
            .Returns(new ValueTask<CalendarReminderWork?>(Task.FromException<CalendarReminderWork?>(fault)));
        var clock = new ChurchClock();
        var store = new Mock<IReminderDeliveryStore>(MockBehavior.Strict);
        var gateway = new Mock<IReminderDeliveryGateway>(MockBehavior.Strict);
        var dispatch = new ReminderDispatchJob(clock, store.Object, gateway.Object);
        var handler = new CalendarNotificationJob(CalendarNotificationKind.Reminder, source.Object,
            dispatch, new CancellationNotice(clock, dispatch));

        var thrown = await Assert.ThrowsAsync<IOException>(() =>
            handler.ExecuteAsync(scope, JsonSerializer.Serialize(workId), default));

        Assert.Same(fault, thrown);
        source.Verify(owner => owner.ReadReminderAsync(scope, workId, It.IsAny<CancellationToken>()), Times.Once);
        source.VerifyNoOtherCalls();
        store.VerifyNoOtherCalls();
        gateway.VerifyNoOtherCalls();
    }
}
