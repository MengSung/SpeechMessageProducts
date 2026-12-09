/*
檔案整體說明
目的與定位：驗證 G2-1 代登名單 owner 僅在核定 goodshepherd20 測試組織及 F8、時鐘與 D365 依賴齊備時接入 AddLaneB。
主要功能與流程：以最小 Host builder 組出固定或錯誤組織，檢查固定組織下的 D365 出席查詢與寫入介面共用同一 scoped weekly store；代登讀取則另受同交易 writer 註冊條件保護。
使用邊界與維護：測試只建構 DI 容器，不啟動 Host、不取用 SQL、D365 或 LINE。替身不保存主體或跨測例狀態，容器及 scope 由測例 Dispose。此組合測試保護缺提交時權威時的封閉行為，不證明測試組織的實際欄鍵、角色權限或資料寫入。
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

    /// <summary>每案使用隔離的合成依賴，解析測試不開連線或執行排程。</summary>
    private static WebApplicationBuilder CreateBuilder(string organization)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Channels:OrganizationId"] = organization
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
