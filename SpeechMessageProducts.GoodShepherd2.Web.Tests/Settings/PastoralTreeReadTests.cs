/*
檔案整體說明
目的與定位：驗證管理中心牧養樹的受保護讀取，使用合成 LIFF 主體、F8 與 D365 SDK。
主要功能與流程：注入拒絕、異教會資料、重複主鍵、缺父節點、不完整查詢、讀取期間的版本與會友歸屬變動及取消。
有效情境確認同名正式節點皆發布；失敗情境確認不交付樹且組織租約確定歸還。
使用邊界與維護：每案唯一擁有替身、HTTP context 及取消來源，無共享資料、背景作業、
外部資料庫或網路。SDK 讀取內注入取消，返回後檢查 fault 與 Dispose。
*/
using Microsoft.AspNetCore.Http;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Access;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd.Core.Pastoral;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Settings;

/// <summary>鎖定單次讀取的 F8 教會邊界、正式節點身分與資料租約歸還。</summary>
public sealed class PastoralTreeReadTests
{
    /// <summary>以合成查詢檢查完整樹的發布條件，取消及來源衝突都要釋放短期租約。</summary>
    [Theory]
    [InlineData("valid")]
    [InlineData("empty")]
    [InlineData("denied")]
    [InlineData("narrow")]
    [InlineData("wrong-organization")]
    [InlineData("foreign-contact")]
    [InlineData("foreign-row")]
    [InlineData("duplicate")]
    [InlineData("missing-parent")]
    [InlineData("partial")]
    [InlineData("changed-version")]
    [InlineData("contact-moved")]
    [InlineData("canceled")]
    public async Task Read_OnlyPublishesCompleteAuthorizedTree(string scenario)
    {
        var organization = Guid.NewGuid();
        var church = Guid.NewGuid();
        var contact = Guid.NewGuid();
        var otherChurch = Guid.NewGuid();
        using var cancellation = new CancellationTokenSource();
        var treeWasRead = false;
        var access = new Mock<IAccessPolicy>(MockBehavior.Strict);
        access.Setup(policy => policy.AuthorizeAsync(new Actor(contact, church, "GoodShepherd2"),
            "new_pastoralnode", AccessOperation.Read, new DataScope(church, null, null), cancellation.Token))
            .ReturnsAsync(new AccessDecision(scenario != "denied", scenario == "narrow" ? ScopeLevel.Self : ScopeLevel.Tenant, "synthetic"));

        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.Execute(It.IsAny<WhoAmIRequest>())).Returns(new WhoAmIResponse
        {
            Results = new ParameterCollection
            {
                ["OrganizationId"] = scenario == "wrong-organization" ? Guid.NewGuid() : organization,
                ["UserId"] = Guid.NewGuid(),
                ["BusinessUnitId"] = Guid.NewGuid()
            }
        });
        sdk.Setup(service => service.Retrieve("contact", contact, It.IsAny<ColumnSet>())).Returns(() => new Entity("contact", contact)
        {
            ["statecode"] = new OptionSetValue(0),
            ["parentcustomerid"] = new EntityReference("account",
                scenario == "foreign-contact" || (scenario == "contact-moved" && treeWasRead) ? otherChurch : church)
        });
        var first = new Entity("new_pastoralnode", Guid.NewGuid())
        {
            ["new_name"] = "同名小組",
            ["new_tenantid"] = new EntityReference("account", church)
        };
        var second = new Entity("new_pastoralnode", scenario == "duplicate" ? first.Id : Guid.NewGuid())
        {
            ["new_name"] = "同名小組",
            ["new_tenantid"] = new EntityReference("account", scenario == "foreign-row" ? otherChurch : church),
            ["new_parentnodeid"] = new EntityReference("new_pastoralnode", scenario == "missing-parent" ? Guid.NewGuid() : first.Id)
        };
        var revisionId = Guid.NewGuid();
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(request =>
        {
            var query = Assert.IsType<QueryExpression>(request);
            if (query.EntityName == "new_tenantsetting")
            {
                var version = scenario == "changed-version" && treeWasRead ? 2 : 1;
                var revision = new Entity("new_tenantsetting", revisionId)
                {
                    RowVersion = version == 1 ? "41" : "42",
                    ["new_tenantid"] = new EntityReference("account", church),
                    ["new_settingkey"] = "pastoral-structure",
                    ["new_settingversion"] = version,
                    ["new_value"] = "{}"
                };
                return new EntityCollection(scenario == "empty" ? [] : [revision]);
            }
            Assert.Equal("new_pastoralnode", query.EntityName);
            treeWasRead = true;
            var condition = Assert.Single(query.Criteria.Conditions);
            Assert.Equal("new_tenantid", condition.AttributeName);
            Assert.Equal(church, Assert.Single(condition.Values));
            Assert.Equal("new_pastoralnodeid", query.Orders[^1].AttributeName);
            if (scenario == "canceled")
                cancellation.Cancel();
            return new EntityCollection(scenario == "empty" ? [] : [first, second]) { MoreRecords = scenario == "partial" };
        });
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(value => value.Service).Returns(sdk.Object);
        lease.Setup(value => value.MarkFaulted());
        lease.Setup(value => value.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(cancellation.Token)).Returns(lease.Object);
        var host = new TenantSettingsHostService(access.Object, manager.Object, TimeProvider.System, organization);
        var context = new DefaultHttpContext();
        context.RequestAborted = cancellation.Token;
        context.Request.QueryString = new QueryString($"?tenantId={otherChurch:D}");
        context.Items[LiffAuthenticationFilter.ActorItemKey] = new LiffActor(contact, church, []);

        if (scenario is "valid" or "empty" or "denied" or "narrow" or "foreign-contact" or "changed-version" or "contact-moved")
        {
            var result = await SettingsEndpoints.ReadPastoralTreeAsync(context, host);
            Assert.Equal(scenario switch { "valid" or "empty" => 200, "changed-version" => 409, _ => 403 },
                Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
            if (scenario is "valid" or "empty")
            {
                var view = Assert.IsType<PastoralTreeView>(
                    Assert.IsAssignableFrom<IValueHttpResult>(result).Value);
                Assert.Equal(scenario == "valid" ? 1 : 0, view.Version);
                Assert.Equal(scenario == "valid" ? new[] { first.Id, second.Id } : [], view.Nodes.Select(node => node.Id));
                Assert.Equal(host.CreatePastoralEditTag(new LiffActor(contact, church, []), view.Version), context.Response.Headers.ETag);
            }
            else
                Assert.Equal(0, context.Response.Headers.ETag.Count);
        }
        else if (scenario == "canceled")
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SettingsEndpoints.ReadPastoralTreeAsync(context, host));
        else
            await Assert.ThrowsAsync<InvalidOperationException>(() => SettingsEndpoints.ReadPastoralTreeAsync(context, host));

        Assert.Equal("no-store", context.Response.Headers.CacheControl);
        access.VerifyAll();
        lease.Verify(value => value.Dispose(), scenario is "denied" or "narrow" ? Times.Never() : Times.Once());
        lease.Verify(value => value.MarkFaulted(), scenario is "valid" or "empty" or "denied" or "narrow" ? Times.Never() : Times.Once());
        sdk.Verify(service => service.RetrieveMultiple(It.Is<QueryExpression>(query => query.EntityName == "new_pastoralnode")),
            scenario is "denied" or "narrow" or "foreign-contact" or "wrong-organization" ? Times.Never() : Times.Once());
    }
}
