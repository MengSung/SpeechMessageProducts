/*
檔案整體說明
目的與定位：驗證 G2-1 出席 writer、經文種子匯入與經文 Reply adapter 僅在固定 goodshepherd20 測試組織註冊。
主要功能與流程：建立不啟動的 WebApplicationBuilder，分別注入測試組織與非測試組織設定，
呼叫 AddLaneB 後檢查 scoped 描述元並於核定組織下實際解析出席 writer 與匯入操作。測試不呼叫 SDK。
使用邊界與維護：每個 builder 及其 ServiceCollection 由單一案例擁有；注入 manager 只提供型別描述，
不建立 SDK、連線、LINE client 或背景工作。Reply adapter 解析本身不觸及 SDK；實際呼叫先驗固定組織與已發布 metadata，不符合 CR-B-011 暫定 gate 即在資料列 I/O 前拒絕。
*/
using System;
using System.Collections.Generic;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SpeechMessage.Scheduling;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd2.Web.Daily;
using SpeechMessageProducts.GoodShepherd2.Web.Daily.Seed;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using SpeechMessageProducts.GoodShepherd2.Web.Members;
using SpeechMessage.Liff.AspNetCore;
using ToolUtilityNameSpace.Dataverse;
using Moq;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Daily.Seed;

/// <summary>確認經文資料寫入服務沒有接到任意 D365 組態。</summary>
public sealed class VerseSeedCompositionTests
{
    /// <summary>固定測試組織登錄手動呼叫的 scoped 操作，錯誤組織不登錄。</summary>
    [Theory]
    [InlineData("ec4d281b-bbe7-f111-8cce-00155d007916", true)]
    [InlineData("00000000-0000-0000-0000-000000000001", false)]
    [InlineData("not-a-guid", false)]
    public void AddLaneB_RegistersVerseImportOnlyForFixedTestOrganization(string organization, bool expected)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Channels:OrganizationId"] = organization
        });
        var deploymentOrganization = Guid.TryParseExact(organization, "D", out var parsedOrganization)
            ? parsedOrganization : Guid.NewGuid();
        builder.Services.AddSingleton(new SchedulingOptions("GoodShepherd2", deploymentOrganization,
            "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true"));
        builder.Services.AddSingleton(Mock.Of<IDataverseConnectionManager>());
        builder.Services.AddSingleton(Mock.Of<IChurchClock>());
        builder.Services.AddSingleton(new LiffOptions("12345", "1234", ""));

        LaneBComposition.AddLaneB(builder);

        var seedRegistrations = builder.Services.Where(item => item.ServiceType == typeof(D365VerseSeedImportOperation));
        Assert.Equal(expected ? 1 : 0, seedRegistrations.Count());
        if (expected)
            Assert.Equal(ServiceLifetime.Scoped, Assert.Single(seedRegistrations).Lifetime);

        var attendanceRegistrations = builder.Services.Where(item => item.ServiceType == typeof(IAttendanceWriter));
        Assert.Equal(expected ? 1 : 0, attendanceRegistrations.Count());
        var verseReplyRegistrations = builder.Services.Where(item => item.ServiceType == typeof(ICheckInVerseReplySource));
        Assert.Equal(expected ? 1 : 0, verseReplyRegistrations.Count());
        if (expected)
        {
            Assert.Equal(ServiceLifetime.Scoped, Assert.Single(attendanceRegistrations).Lifetime);
            Assert.Equal(ServiceLifetime.Scoped, Assert.Single(verseReplyRegistrations).Lifetime);
            Assert.Contains(builder.Services, item => item.ServiceType == typeof(D365AttendanceWeeklyStore));
            using var provider = builder.Services.BuildServiceProvider();
            using var scope = provider.CreateScope();
            Assert.IsType<D365AttendanceWeeklyStore>(scope.ServiceProvider.GetRequiredService<IAttendanceWriter>());
            Assert.IsType<D365VerseSeedImportOperation>(
                scope.ServiceProvider.GetRequiredService<D365VerseSeedImportOperation>());
            Assert.IsType<D365VerseReplySource>(scope.ServiceProvider.GetRequiredService<ICheckInVerseReplySource>());
            Assert.Null(scope.ServiceProvider.GetService<PrayerService>());
            Assert.IsType<D365InviteCodeService>(scope.ServiceProvider.GetRequiredService<IInviteCodeService>());
            Assert.DoesNotContain(builder.Services, item => item.ImplementationType == typeof(InviteRedeemTextHandler));
        }
        else
            Assert.DoesNotContain(builder.Services, item => item.ServiceType == typeof(IInviteCodeService));
    }
}
