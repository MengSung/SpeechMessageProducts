/*
檔案整體說明
目的與定位：保護 G1-7 明選與原 F9 決定資料端只在核定測試組織註冊。
主要功能與流程：使用合成 Host、固定測試部署、無網路 SDK manager 與 F8 policy，確認明選保存服務只在
核定 goodshepherd20 組織註冊，並確認錯誤組織不得取得任一 owner。Scoped 服務只在解析時建立，建構本身不開啟 SDK。
使用邊界與維護：DI provider 與 scope 均由案例 Dispose，Mock 不啟動連線或保存請求身分。此測試只驗 Host
解析及組織隔離，不代表實際交易欄鍵、D365 寫入、Contact 綁定、稽核或 LiveGS2 已通過。
驗證方式：建置 Web Host service provider 並解析服務，核對 scoped lifetime 及錯誤組織不註冊。
*/
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SpeechMessage.Access;
using SpeechMessage.Approvals;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd2.Web.Daily.Seed;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using SpeechMessageProducts.GoodShepherd2.Web.Members;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Members;

/// <summary>確認固定測試組織只解析專用 F9 決定 owner，其他組織完全不註冊。</summary>
public sealed class RegistrationDecisionCompositionTests
{
    private const string Organization = "ec4d281b-bbe7-f111-8cce-00155d007916";
    private const string OtherOrganization = "00000000-0000-0000-0000-000000000001";
    private const string Channel = "1234567890";

    /// <summary>固定 goodshepherd20 解析 scoped 明選及原 F9 決定資料端，其他組織不能解析任一 owner。</summary>
    [Theory]
    [InlineData(Organization, true)]
    [InlineData(OtherOrganization, false)]
    public void LaneBComposition_RegistersDecisionStoreOnlyForFixedTestOrganization(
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
        Assert.Equal(expected ? 1 : 0, decisionStores.Length);

        var selectionStores = builder.Services.Where(item =>
            item.ServiceType == typeof(IRegistrationReviewSelectionStore)).ToArray();
        Assert.Equal(expected ? 1 : 0, selectionStores.Length);
        if (!expected)
            return;
        Assert.Equal(ServiceLifetime.Scoped, Assert.Single(selectionStores).Lifetime);
        Assert.Equal(ServiceLifetime.Scoped, Assert.Single(decisionStores).Lifetime);

        using var provider = builder.Services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IRegistrationReviewSelectionStore>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IRegistrationReviewDecisionStore>());
    }

    /// <summary>
    /// 已提交的核准決定須以原 OperationId 將本人 Contact 切到一般會友宮格；拒絕決定不得建立該 F4 工作。
    /// 合成 IMenuSetService 捕捉排程純值並注入呼叫取消，斷言固定 Channel／教會／Contact／角色／冪等鍵及唯一呼叫。
    /// </summary>
    [Fact]
    public async Task ApprovedDecision_SchedulesMemberMenuWithOriginalOperationId()
    {
        var menuSets = new Mock<IMenuSetService>(MockBehavior.Strict);
        var channelId = Guid.NewGuid();
        var churchId = Guid.NewGuid();
        var contactId = Guid.NewGuid();
        var operationId = Guid.NewGuid();
        menuSets.Setup(item => item.SwitchMemberMenuAsync(
                It.Is<MenuSetMemberSwitchRequest>(request =>
                    request.ChannelId == channelId && request.ChurchId == churchId &&
                    request.ContactId == contactId && request.IdempotencyKey == operationId &&
                    request.MenuRole == MenuRole.Member), It.Is<CancellationToken>(token => !token.IsCancellationRequested)))
            .ReturnsAsync(operationId);

        await D365RegistrationReviewDecisionStore.ScheduleApprovedMenuIntentAsync(menuSets.Object,
            channelId, churchId, contactId, operationId, ApprovalDecision.Approve);

        menuSets.VerifyAll();
    }

    /// <summary>拒絕決定不得為未綁定或未核准的 Contact 排入一般會友宮格。</summary>
    [Fact]
    public async Task RejectedDecision_DoesNotScheduleMemberMenu()
    {
        var menuSets = new Mock<IMenuSetService>(MockBehavior.Strict);
        await D365RegistrationReviewDecisionStore.ScheduleApprovedMenuIntentAsync(menuSets.Object,
            Guid.NewGuid(), Guid.NewGuid(), null, Guid.NewGuid(), ApprovalDecision.Reject);
        menuSets.VerifyNoOtherCalls();
    }
}
