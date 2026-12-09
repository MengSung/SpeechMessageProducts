/*
檔案整體說明
目的與定位：保護 G1-7 的 F9 決定交易 owner 在權威同交易接點尚未提供時維持關閉。
主要功能與流程：使用合成 Host、固定測試部署、無網路 SDK manager 與 F8 policy，確認明選保存服務只在
核定 goodshepherd20 組織註冊，而 F9 決定 owner 仍未註冊。錯誤組織不得取得任何一種 owner。
使用邊界與維護：DI provider 與 scope 均由案例 Dispose，Mock 不啟動連線或保存請求身分。此測試只驗 Host
解析及組織隔離，不代表交易欄鍵、F9 決定、Contact 綁定、稽核、草稿終態、F4 宮格意圖或 LiveGS2 通過。
驗證方式：實際建置 Web Host service provider 並解析服務，核對 scoped lifetime 及錯誤組織不註冊。
*/
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SpeechMessage.Access;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Daily.Seed;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using SpeechMessageProducts.GoodShepherd2.Web.Members;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Members;

/// <summary>確認 F9 決定 owner 缺少原子交易依據時，Host 不會暴露可提交決定的服務。</summary>
public sealed class RegistrationDecisionCompositionTests
{
    private const string Organization = "ec4d281b-bbe7-f111-8cce-00155d007916";
    private const string OtherOrganization = "00000000-0000-0000-0000-000000000001";
    private const string Channel = "1234567890";

    /// <summary>固定 goodshepherd20 僅解析明選 owner；F9 決定 owner 在同交易接點缺席時維持關閉。</summary>
    [Theory]
    [InlineData(Organization, true)]
    [InlineData(OtherOrganization, false)]
    public void LaneBComposition_LeavesDecisionStoreClosedUntilAtomicOwnerExists(
        string organization, bool expected)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Channels:OrganizationId"] = organization
        });
        if (Guid.TryParseExact(organization, "D", out var organizationId))
            builder.Services.AddSingleton(new SchedulingOptions("GoodShepherd2", organizationId,
                "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true"));
        builder.Services.AddSingleton(new LiffOptions("5678", Channel, "1234-abcd"));
        builder.Services.AddSingleton<IDataverseConnectionManager>(
            new Mock<IDataverseConnectionManager>(MockBehavior.Strict).Object);
        builder.Services.AddSingleton<IAccessPolicy>(Mock.Of<IAccessPolicy>());

        LaneBComposition.AddLaneB(builder);

        var decisionStores = builder.Services.Where(item =>
            item.ServiceType == typeof(IRegistrationReviewDecisionStore)).ToArray();
        Assert.Empty(decisionStores);

        var selectionStores = builder.Services.Where(item =>
            item.ServiceType == typeof(IRegistrationReviewSelectionStore)).ToArray();
        Assert.Equal(expected ? 1 : 0, selectionStores.Length);
        if (!expected)
            return;
        Assert.Equal(ServiceLifetime.Scoped, Assert.Single(selectionStores).Lifetime);

        using var provider = builder.Services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IRegistrationReviewSelectionStore>());
        Assert.Null(scope.ServiceProvider.GetService<IRegistrationReviewDecisionStore>());
    }
}
