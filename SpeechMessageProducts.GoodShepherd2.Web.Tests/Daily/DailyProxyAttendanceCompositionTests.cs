/*
檔案整體說明
目的與定位：驗證 G2-1 代登名單 owner 僅在核定 goodshepherd20 測試組織及 F8、時鐘與 D365 依賴齊備時接入 AddLaneB。
主要功能與流程：以最小 Host builder 組出固定或錯誤組織，檢查固定組織下的 D365 出席查詢與寫入介面共用同一 scoped weekly store；代登讀取與 F6 身分來源則另受同交易 writer 與部署 Messaging Channel 註冊條件保護。
使用邊界與維護：測試只建構 DI 容器，不啟動 Host、不取用 SQL、D365 或 LINE。替身不保存主體或跨測例狀態，容器及 scope 由測例 Dispose。此組合測試保護缺提交時權威或有效 Channel 時的封閉行為，不證明測試組織的實際欄鍵、角色權限或資料寫入。
*/
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SpeechMessage.Access;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd2.Web.Daily;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using SpeechMessageProducts.GoodShepherd2.Web.Liff;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Daily;

/// <summary>固定測試 Host 中驗證代登資料擁有者與 Core service 的組合契約。</summary>
public sealed class DailyProxyAttendanceCompositionTests
{
    private const string OrganizationId = "ec4d281b-bbe7-f111-8cce-00155d007916";
    private const string MessagingChannel = "1234";

    /// <summary>缺同交易 writer 時整組代登端點維持未註冊。</summary>
    [Fact]
    public void AddLaneB_LeavesProxyAttendanceUnregisteredWithoutAtomicWriter()
    {
        var builder = CreateBuilder(OrganizationId);

        LaneBComposition.AddLaneB(builder);

        using var provider = builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        Assert.Null(services.GetService<IDailyProxyAttendance>());
        Assert.Null(services.GetService<IProxyAttendanceWriter>());
        Assert.Null(services.GetService<ProxyAttendanceService>());
        var store = services.GetRequiredService<D365AttendanceWeeklyStore>();
        Assert.Same(store, services.GetRequiredService<IAttendanceQuery>());
        Assert.Same(store, services.GetRequiredService<IAttendanceWriter>());
        Assert.IsAssignableFrom<ID365AttendanceSourceWriter>(store);
    }

    /// <summary>正式 F6 解析器與固定測試組態完整時，應解析同交易代登器，各 request scope 各自取得授權來源。</summary>
    [Fact]
    public void AddLaneB_ResolvesAtomicProxyWriterForScopedLiffIdentity()
    {
        var builder = CreateBuilder(OrganizationId);
        builder.Services.AddScoped<ILiffRoleResolver>(_ => Mock.Of<ILiffRoleResolver>());
        builder.Services.AddScoped<ICurrentTenantSelectionStore>(_ => Mock.Of<ICurrentTenantSelectionStore>());
        builder.Services.AddScoped<GoodShepherd2LiffActorResolver>();
        LaneBComposition.AddLaneB(builder);

        using var provider = builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var first = provider.CreateScope();
        using var second = provider.CreateScope();
        var writer = first.ServiceProvider.GetRequiredService<IProxyAttendanceWriter>();
        Assert.IsType<D365ProxyAttendanceWriter>(writer);
        Assert.IsType<D365ProxyAttendanceOwner>(first.ServiceProvider.GetRequiredService<IDailyProxyAttendance>());
        Assert.IsType<D365ProxyAttendanceAuthorityFenceReader>(
            first.ServiceProvider.GetRequiredService<ID365ProxyAttendanceAuthorityFenceReader>());
        Assert.IsType<D365PrayerSubmissionWriter>(first.ServiceProvider.GetRequiredService<IPrayerSubmissionWriter>());
        Assert.IsType<PrayerService>(first.ServiceProvider.GetRequiredService<PrayerService>());
        Assert.Same(first.ServiceProvider.GetRequiredService<ID365ProxyAttendanceAuthorityFenceReader>(),
            first.ServiceProvider.GetRequiredService<ID365PrayerSubmissionAuthorityFenceReader>());
        Assert.NotSame(writer, second.ServiceProvider.GetRequiredService<IProxyAttendanceWriter>());
        Assert.NotSame(first.ServiceProvider.GetRequiredService<ID365ProxyAttendanceAuthorityFenceReader>(),
            second.ServiceProvider.GetRequiredService<ID365ProxyAttendanceAuthorityFenceReader>());
    }

    /// <summary>已有符合同交易授權契約的 writer 註冊時，才組裝代登讀取 owner 及 Core 轉接。</summary>
    [Fact]
    public void AddLaneB_RegistersProxyDirectoryWhenAtomicWriterExists()
    {
        var builder = CreateBuilder(OrganizationId);
        builder.Services.AddScoped<IProxyAttendanceWriter>(_ => Mock.Of<IProxyAttendanceWriter>());

        LaneBComposition.AddLaneB(builder);

        using var provider = builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        Assert.IsType<D365ProxyAttendanceOwner>(services.GetRequiredService<IDailyProxyAttendance>());
        Assert.IsType<ProxyAttendanceService>(services.GetRequiredService<ProxyAttendanceService>());
    }

    /// <summary>錯誤組織不得取得線 B 的代登端點資料 owner。</summary>
    [Fact]
    public void AddLaneB_DoesNotRegisterDailyProxyOwnerForOtherOrganization()
    {
        var builder = CreateBuilder("00000000-0000-0000-0000-000000000001");

        LaneBComposition.AddLaneB(builder);

        using var provider = builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();
        Assert.Null(scope.ServiceProvider.GetService<IDailyProxyAttendance>());
        Assert.Null(scope.ServiceProvider.GetService<IAttendanceQuery>());
        Assert.Null(scope.ServiceProvider.GetService<IAttendanceWriter>());
        Assert.Null(scope.ServiceProvider.GetService<IProxyAttendanceWriter>());
        Assert.Null(scope.ServiceProvider.GetService<ProxyAttendanceService>());
    }

    /// <summary>缺少有效 LIFF channel 時不註冊代登 writer consumer，避免交易範圍取自 request。</summary>
    [Fact]
    public void AddLaneB_DoesNotRegisterDailyProxyOwnerWithoutLiffChannel()
    {
        var builder = CreateBuilder(OrganizationId);
        builder.Services.Remove(builder.Services.Single(descriptor => descriptor.ServiceType == typeof(LiffOptions)));
        builder.Services.AddSingleton(new LiffOptions("", "", ""));
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Liff:LoginChannelId"] = "",
            ["Liff:MessagingChannelKey"] = ""
        });
        builder.Services.AddScoped<IProxyAttendanceWriter>(_ => Mock.Of<IProxyAttendanceWriter>());

        LaneBComposition.AddLaneB(builder);

        using var provider = builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();
        Assert.Null(scope.ServiceProvider.GetService<IDailyProxyAttendance>());
        Assert.Null(scope.ServiceProvider.GetService<ProxyAttendanceService>());
    }

    /// <summary>DI 中的 LIFF 快照與部署設定不同時不註冊代登 owner，避免提交至另一個 Channel 範圍。</summary>
    [Fact]
    public void AddLaneB_DoesNotRegisterDailyProxyOwnerWhenLiffSnapshotDiffersFromConfiguration()
    {
        var builder = CreateBuilder(OrganizationId);
        builder.Services.Remove(builder.Services.Single(descriptor => descriptor.ServiceType == typeof(LiffOptions)));
        builder.Services.AddSingleton(new LiffOptions("5678", "9999", "1234-abcd"));
        builder.Services.AddScoped<IProxyAttendanceWriter>(_ => Mock.Of<IProxyAttendanceWriter>());

        LaneBComposition.AddLaneB(builder);

        using var provider = builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();
        Assert.Null(scope.ServiceProvider.GetService<IDailyProxyAttendance>());
        Assert.Null(scope.ServiceProvider.GetService<ProxyAttendanceService>());
    }

    /// <summary>缺少提交時 F6／Channel 權威 reader 時，Prayer writer 保持關閉，避免把普通查詢當成授權。</summary>
    [Fact]
    public void AddLaneB_LeavesPrayerWriterUnregisteredWithoutAuthorityReader()
    {
        var builder = CreateBuilder(OrganizationId);

        LaneBComposition.AddLaneB(builder);

        using var provider = builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();
        Assert.Null(scope.ServiceProvider.GetService<IPrayerSubmissionWriter>());
        Assert.Null(scope.ServiceProvider.GetService<D365PrayerSubmissionWriter>());
        Assert.Null(scope.ServiceProvider.GetService<PrayerService>());
    }

    /// <summary>只有固定 goodshepherd20 且 authority reader 已登記時才解析 Prayer writer；此測試不開 D365。</summary>
    [Fact]
    public void AddLaneB_RegistersPrayerWriterWhenAuthorityReaderExists()
    {
        var builder = CreateBuilder(OrganizationId);
        builder.Services.AddScoped<ID365PrayerSubmissionAuthorityFenceReader>(_ =>
            Mock.Of<ID365PrayerSubmissionAuthorityFenceReader>());

        LaneBComposition.AddLaneB(builder);

        using var provider = builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();
        Assert.IsType<D365PrayerSubmissionWriter>(scope.ServiceProvider.GetRequiredService<IPrayerSubmissionWriter>());
        Assert.IsType<D365PrayerSubmissionWriter>(scope.ServiceProvider.GetRequiredService<D365PrayerSubmissionWriter>());
        Assert.IsType<PrayerService>(scope.ServiceProvider.GetRequiredService<PrayerService>());
    }

    /// <summary>每案使用隔離的合成依賴，解析測試不開連線或執行排程。</summary>
    private static WebApplicationBuilder CreateBuilder(string organization)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Channels:OrganizationId"] = organization,
            ["Liff:LoginChannelId"] = "5678",
            ["Liff:MessagingChannelKey"] = MessagingChannel,
            ["Liff:LiffId"] = "1234-abcd"
        });
        if (Guid.TryParseExact(organization, "D", out var organizationId))
            builder.Services.AddSingleton(new SchedulingOptions("GoodShepherd2", organizationId,
                "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true"));
        builder.Services.AddSingleton<IChurchClock>(new SpeechMessage.Localization.ChurchClock());
        builder.Services.AddSingleton(new LiffOptions("5678", MessagingChannel, "1234-abcd"));
        builder.Services.AddSingleton(Mock.Of<IDataverseConnectionManager>());
        builder.Services.AddSingleton(Mock.Of<IAccessPolicy>());
        return builder;
    }
}
