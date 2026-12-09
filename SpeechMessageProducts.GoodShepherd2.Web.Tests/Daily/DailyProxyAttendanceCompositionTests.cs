/*
檔案整體說明
目的與定位：驗證 G2-1 代登 owner 僅在核定 goodshepherd20 測試組織及 F8、時鐘與 D365 依賴齊備時接入 AddLaneB。
主要功能與流程：以最小 Host builder 組出固定或錯誤組織，檢查 `IDailyProxyAttendance`、`IProxyAttendanceWriter` 與 `ProxyAttendanceService` 的解析條件，並確認讀寫介面由同一 scoped owner 負責。
使用邊界與維護：測試只建構 DI 容器，不啟動 Host、不取用 SQL、D365 或 LINE。替身不保存主體或跨測例狀態，容器及 scope 由測例 Dispose。此組合測試不證明測試組織的實際欄鍵、角色權限或資料寫入。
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

    /// <summary>固定 goodshepherd20 與權威依賴齊備時解析讀寫 owner 及其 ProxyAttendanceService。</summary>
    [Fact]
    public void AddLaneB_RegistersDailyProxyOwnerOnlyForAuthorizedTestOrganization()
    {
        var builder = CreateBuilder(OrganizationId);

        LaneBComposition.AddLaneB(builder);

        using var provider = builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        var owner = services.GetRequiredService<D365ProxyAttendanceOwner>();
        Assert.Same(owner, services.GetRequiredService<IDailyProxyAttendance>());
        Assert.Same(owner, services.GetRequiredService<IProxyAttendanceWriter>());
        Assert.IsType<ProxyAttendanceService>(services.GetRequiredService<ProxyAttendanceService>());
        Assert.IsAssignableFrom<ID365AttendanceSourceWriter>(services.GetRequiredService<D365AttendanceWeeklyStore>());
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
