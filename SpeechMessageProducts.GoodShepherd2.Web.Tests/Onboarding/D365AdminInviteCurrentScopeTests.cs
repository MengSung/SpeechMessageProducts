/*
 * 檔案整體說明
 *
 * 目的與定位：保護 G1-5 IAdminInviteCurrentScope 對目前教會及測試 Channel 的 F3 權威讀取契約。
 * 主要功能與流程：以合成 MenuJobChannelAuthority、WhoAmI、Account／slot／Channel 聯結資料與單次租約，
 * 驗證有效 Actor 只收到同教會目前 Channel 的 InviteScope 純值，錯誤產品、空身分、跨教會歸屬、
 * 錯誤公開 Channel、重複列、錯誤組織與呼叫端預取消均不會發布未核驗範圍。
 * 使用邊界與維護：所有依賴均為本測試建立的 Moq SDK／manager，不連 D365、LINE、銀行或測試站。
 * 每個測試 owner 建立一個 lease，並以 fault/dispose 計數斷言權威查詢的資源生命週期；服務本身不擁有 manager。
 * 故障注入及決定性斷言：WhoAmI 組織錯誤與重複資料列必須拋出並先標記 fault 再 Dispose；
 * 可預期的未授權投影回 null 並正常 Dispose；無效 Actor／預取消不得取得 lease 或呼叫 SDK。
 * 這些合成結果不代表 goodshepherd20 Published 欄鍵、角色授權或 LiveGS2 實機已驗收。
 */
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Access;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd2.Web;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>驗證 F3 配發投影、固定 goodshepherd20 身分與租約排空。</summary>
public sealed class D365AdminInviteCurrentScopeTests
{
    private static readonly Guid OrganizationId = D365TenantApplicationAccountLookup.TestOrganizationId;

    /// <summary>有效的同教會配發只返回 Channel GUID 純值，而且必須在方法完成前歸還租約。</summary>
    [Fact]
    public async Task ResolveAsync_ValidF3Assignment_ReturnsDetachedChurchScopeAndReleasesLease()
    {
        var tenant = Guid.NewGuid();
        var channel = Guid.NewGuid();
        var setup = CreateAuthority(tenant, channel, "valid");
        var adapter = new D365AdminInviteCurrentScope(setup.Authority);

        InviteScope? result = await adapter.ResolveAsync(
            new Actor(Guid.NewGuid(), tenant, GoodShepherd2Product.Name), CancellationToken.None);

        Assert.Equal(new InviteScope(tenant, channel), result);
        Assert.Equal(["dispose"], setup.Releases);
        setup.Manager.Verify(value => value.Acquire(It.IsAny<CancellationToken>()), Times.Once);
        setup.Service.Verify(value => value.Execute(It.IsAny<WhoAmIRequest>()), Times.Once);
        setup.Service.Verify(value => value.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Once);
        setup.Service.VerifyNoOtherCalls();
    }

    /// <summary>caller 不能用錯誤產品或空 Contact／教會建立任意 F3 查詢。</summary>
    [Theory]
    [InlineData("product")]
    [InlineData("contact")]
    [InlineData("tenant")]
    public async Task ResolveAsync_InvalidActor_ReturnsNullWithoutAcquiringLease(string invalidPart)
    {
        var tenant = Guid.NewGuid();
        var setup = CreateAuthority(tenant, Guid.NewGuid(), "valid");
        var adapter = new D365AdminInviteCurrentScope(setup.Authority);
        var actor = new Actor(invalidPart == "contact" ? Guid.Empty : Guid.NewGuid(),
            invalidPart == "tenant" ? Guid.Empty : tenant,
            invalidPart == "product" ? "OtherProduct" : GoodShepherd2Product.Name);

        Assert.Null(await adapter.ResolveAsync(actor, CancellationToken.None));

        setup.Manager.Verify(value => value.Acquire(It.IsAny<CancellationToken>()), Times.Never);
        setup.Service.VerifyNoOtherCalls();
        Assert.Empty(setup.Releases);
    }

    /// <summary>呼叫端預取消在 lease 前停止，沒有 SDK 請求或留下需清理的資源。</summary>
    [Fact]
    public async Task ResolveAsync_PreCanceledRequest_ThrowsWithoutAcquiringLease()
    {
        var tenant = Guid.NewGuid();
        var setup = CreateAuthority(tenant, Guid.NewGuid(), "valid");
        var adapter = new D365AdminInviteCurrentScope(setup.Authority);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => adapter.ResolveAsync(
            new Actor(Guid.NewGuid(), tenant, GoodShepherd2Product.Name), cancellation.Token));

        setup.Manager.Verify(value => value.Acquire(It.IsAny<CancellationToken>()), Times.Never);
        setup.Service.VerifyNoOtherCalls();
        Assert.Empty(setup.Releases);
    }

    /// <summary>配發反向教會或固定公開 Channel 不符時拒絕範圍，仍確定歸還已成功使用的 lease。</summary>
    [Theory]
    [InlineData("foreign-tenant")]
    [InlineData("wrong-channel")]
    [InlineData("missing-assignment")]
    public async Task ResolveAsync_UnmatchedF3Assignment_ReturnsNullAndReleasesLease(string scenario)
    {
        var tenant = Guid.NewGuid();
        var setup = CreateAuthority(tenant, Guid.NewGuid(), scenario);
        var adapter = new D365AdminInviteCurrentScope(setup.Authority);

        InviteScope? result = await adapter.ResolveAsync(
            new Actor(Guid.NewGuid(), tenant, GoodShepherd2Product.Name), CancellationToken.None);

        Assert.Null(result);
        Assert.Equal(["dispose"], setup.Releases);
        setup.Service.Verify(value => value.Execute(It.IsAny<WhoAmIRequest>()), Times.Once);
        setup.Service.Verify(value => value.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Once);
        setup.Service.VerifyNoOtherCalls();
    }

    /// <summary>錯誤組織或重複配發是權威故障而非「沒有 Channel」，須保存失敗並釋放 lease。</summary>
    [Theory]
    [InlineData("wrong-organization")]
    [InlineData("duplicate")]
    public async Task ResolveAsync_AuthorityFault_PreservesFailureAndFaultsLease(string scenario)
    {
        var tenant = Guid.NewGuid();
        var setup = CreateAuthority(tenant, Guid.NewGuid(), scenario);
        var adapter = new D365AdminInviteCurrentScope(setup.Authority);

        await Assert.ThrowsAsync<InvalidOperationException>(() => adapter.ResolveAsync(
            new Actor(Guid.NewGuid(), tenant, GoodShepherd2Product.Name), CancellationToken.None));

        Assert.Equal(["fault", "dispose"], setup.Releases);
    }

    /// <summary>以完整的 D365 F3 查詢形狀建立隔離 SDK，僅在此測試持有 manager、service 及 lease。</summary>
    private static AuthorityFixture CreateAuthority(Guid tenant, Guid channel, string scenario)
    {
        var slot = Guid.NewGuid();
        const string messagingKey = "2012804957";
        var releases = new List<string>();
        var row = new Entity("account", tenant)
        {
            ["new_istenant"] = new OptionSetValue(100000001),
            ["new_istesttenant"] = new OptionSetValue(100000001),
            ["statecode"] = new OptionSetValue(0),
            ["new_channelslot"] = new EntityReference("new_channelslot", slot),
            ["slot.new_channelslotid"] = new AliasedValue("new_channelslot", "new_channelslotid", slot),
            ["slot.new_tenant"] = new AliasedValue("new_channelslot", "new_tenant",
                new EntityReference("account", scenario == "foreign-tenant" ? Guid.NewGuid() : tenant)),
            ["slot.new_slotstatus"] = new AliasedValue("new_channelslot", "new_slotstatus", new OptionSetValue(100000001)),
            ["slot.statecode"] = new AliasedValue("new_channelslot", "statecode", new OptionSetValue(0)),
            ["slot.new_channel"] = new AliasedValue("new_channelslot", "new_channel",
                new EntityReference("new_linechannel", channel)),
            ["channel.new_linechannelid"] = new AliasedValue("new_linechannel", "new_linechannelid", channel),
            ["channel.new_channelid"] = new AliasedValue("new_linechannel", "new_channelid",
                scenario == "wrong-channel" ? "2012804958" : messagingKey),
            ["channel.new_product"] = new AliasedValue("new_linechannel", "new_product", GoodShepherd2Product.Name),
            ["channel.new_channeltype"] = new AliasedValue("new_linechannel", "new_channeltype", new OptionSetValue(100000001)),
            ["channel.new_channelstatus"] = new AliasedValue("new_linechannel", "new_channelstatus", new OptionSetValue(100000002)),
            ["channel.statecode"] = new AliasedValue("new_linechannel", "statecode", new OptionSetValue(0))
        };
        var service = new Mock<IOrganizationService>(MockBehavior.Strict);
        service.Setup(value => value.Execute(It.IsAny<WhoAmIRequest>())).Returns(new WhoAmIResponse
        {
            Results = new ParameterCollection
            {
                ["OrganizationId"] = scenario == "wrong-organization" ? Guid.NewGuid() : OrganizationId,
                ["UserId"] = Guid.NewGuid(),
                ["BusinessUnitId"] = Guid.NewGuid()
            }
        });
        service.Setup(value => value.RetrieveMultiple(It.IsAny<QueryBase>())).Returns((QueryBase query) =>
        {
            var expression = Assert.IsType<QueryExpression>(query);
            Assert.Equal("account", expression.EntityName);
            Assert.Equal(2, expression.TopCount);
            Assert.Contains(expression.Criteria.Conditions,
                condition => condition.AttributeName == "accountid" &&
                    Assert.Single(condition.Values).Equals(tenant));
            return scenario switch
            {
                "missing-assignment" => new EntityCollection([]),
                "duplicate" => new EntityCollection([row, row]),
                _ => new EntityCollection([row])
            };
        });

        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(value => value.Service).Returns(service.Object);
        lease.Setup(value => value.MarkFaulted()).Callback(() => releases.Add("fault"));
        lease.Setup(value => value.Dispose()).Callback(() => releases.Add("dispose"));
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);
        var deployment = new SchedulingOptions("GoodShepherd2", OrganizationId,
            "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true");
        var authority = new MenuJobChannelAuthority(manager.Object, deployment,
            new LiffOptions("2012805991", messagingKey, "synthetic-liff-id"));
        return new AuthorityFixture(authority, manager, service, releases);
    }

    /// <summary>測試自己擁有的單案替身，直到驗證結束都不交給其他測試共用。</summary>
    private sealed record AuthorityFixture(MenuJobChannelAuthority Authority,
        Mock<IDataverseConnectionManager> Manager, Mock<IOrganizationService> Service, List<string> Releases);
}
