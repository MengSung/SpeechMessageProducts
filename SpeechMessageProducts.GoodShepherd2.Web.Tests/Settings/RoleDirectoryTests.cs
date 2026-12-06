/*
檔案整體說明
目的與定位：驗證 G1-6 權限管理用的角色清單，只以個案擁有的 F8、LIFF 及 SDK 替身執行。
主要功能與流程：驗證合法同名角色及管理員旗標。讀取指定會友的指派時，注入異教會的
會友或角色、查詢途中的操作者轉籍、重複業務鍵、部分結果和 F8 權限拒絕，並驗證資料租約歸還。
使用邊界與維護：測試不連線。每案核對拒絕時不發布候選，並確認已借租約於操作完成後歸還。
*/
using Microsoft.AspNetCore.Http;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Access;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Settings;

/// <summary>鎖定角色清單的權威教會、F8 範圍與正式角色身分。</summary>
public sealed class RoleDirectoryTests
{
    /// <summary>宮格轉接只採同快照中啟用的角色與指派，停用任一方都不得取得管理或帶領身分。</summary>
    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    public void MenuRoles_RequiresEnabledRoleAndAssignment(bool activeRole, bool activeAssignment, bool expected)
    {
        var church = Guid.NewGuid();
        var contact = Guid.NewGuid();
        var groupLeader = Guid.NewGuid();
        var actor = new Actor(contact, church, "GoodShepherd2");
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(x => x.Retrieve("contact", contact, It.IsAny<ColumnSet>()))
            .Returns(new Entity("contact", contact)
            {
                ["statecode"] = new OptionSetValue(0),
                ["parentcustomerid"] = new EntityReference("account", church)
            });
        sdk.Setup(x => x.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(request =>
        {
            var query = Assert.IsType<QueryExpression>(request);
            if (query.EntityName == "new_role")
                return new EntityCollection([Role(groupLeader, church, "gs2.groupleader", true, activeRole)]);
            Assert.Equal("new_roleassignment", query.EntityName);
            return new EntityCollection([new Entity("new_roleassignment", Guid.NewGuid())
            {
                ["new_contactid"] = new EntityReference("contact", contact),
                ["new_roleid"] = new EntityReference("new_role", groupLeader),
                ["statecode"] = new OptionSetValue(activeAssignment ? 0 : 1)
            }]);
        });

        Assert.Equal((expected, expected),
            D365RoleDirectory.ReadActiveMenuRoles(sdk.Object, actor, "gs2.groupleader", default));
        Assert.Equal((expected, false),
            D365RoleDirectory.ReadActiveMenuRoles(sdk.Object, actor, "another-code", default));
    }

    /// <summary>資料源的會友、角色及指派必須互相吻合，否則不發布任何部分權限資料。</summary>
    [Theory]
    [InlineData("valid")]
    [InlineData("foreign-contact")]
    [InlineData("transferred")]
    [InlineData("caller-transferred")]
    [InlineData("foreign-role")]
    [InlineData("duplicate-role")]
    [InlineData("denied")]
    public async Task Assignments_ValidateMemberAndRoleWithinChurch(string scenario)
    {
        var organization = Guid.NewGuid();
        var church = Guid.NewGuid();
        var caller = Guid.NewGuid();
        var member = Guid.NewGuid();
        var role = Guid.NewGuid();
        var assignment = Guid.NewGuid();
        var actor = new Actor(caller, church, "GoodShepherd2");
        var access = new Mock<IAccessPolicy>(MockBehavior.Strict);
        access.Setup(x => x.AuthorizeAsync(actor, "new_roleassignment", AccessOperation.Read,
                new DataScope(church, null, null), CancellationToken.None))
            .ReturnsAsync(new AccessDecision(scenario != "denied", ScopeLevel.Tenant, "synthetic"));
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        var readAssignments = false;
        sdk.Setup(x => x.Execute(It.IsAny<WhoAmIRequest>())).Returns(new WhoAmIResponse
        {
            Results = new ParameterCollection
            {
                ["OrganizationId"] = organization, ["UserId"] = Guid.NewGuid(), ["BusinessUnitId"] = Guid.NewGuid()
            }
        });
        sdk.Setup(x => x.Retrieve("contact", It.IsAny<Guid>(), It.IsAny<ColumnSet>()))
            .Returns<string, Guid, ColumnSet>((_, id, _) => new Entity("contact", id)
            {
                ["statecode"] = new OptionSetValue(0),
                ["parentcustomerid"] = new EntityReference("account",
                    (id == member && (scenario == "foreign-contact" || scenario == "transferred" && readAssignments)) ||
                    (id == caller && scenario == "caller-transferred" && readAssignments)
                        ? Guid.NewGuid() : church)
            });
        sdk.Setup(x => x.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(request =>
        {
            var query = Assert.IsType<QueryExpression>(request);
            if (query.EntityName == "new_role")
                return new EntityCollection([Role(role, church, "administrator", true, true)]);
            Assert.Equal("new_roleassignment", query.EntityName);
            readAssignments = true;
            var condition = Assert.Single(query.Criteria.Conditions);
            Assert.Equal("new_contactid", condition.AttributeName);
            Assert.Equal(member, Assert.Single(condition.Values));
            Entity Row(Guid id) => new("new_roleassignment", id)
            {
                ["new_contactid"] = new EntityReference("contact", member),
                ["new_roleid"] = new EntityReference("new_role", scenario == "foreign-role" ? Guid.NewGuid() : role),
                ["statecode"] = new OptionSetValue(0)
            };
            return new EntityCollection(scenario == "duplicate-role" ? [Row(assignment), Row(Guid.NewGuid())] : [Row(assignment)]);
        });
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(x => x.Service).Returns(sdk.Object);
        lease.Setup(x => x.MarkFaulted());
        lease.Setup(x => x.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(x => x.Acquire(CancellationToken.None)).Returns(lease.Object);
        var host = new TenantSettingsHostService(access.Object, manager.Object, TimeProvider.System, organization);
        var context = new DefaultHttpContext();
        context.Items[LiffAuthenticationFilter.ActorItemKey] = new LiffActor(caller, church, []);
        context.Request.QueryString = new QueryString($"?contactId={member:D}");

        if (scenario is "foreign-role" or "duplicate-role")
            await Assert.ThrowsAsync<InvalidOperationException>(() => RoleEndpoints.ReadAssignmentsAsync(context, host));
        else
        {
            var result = await RoleEndpoints.ReadAssignmentsAsync(context, host);
            Assert.Equal(scenario == "valid" ? 200 : 403, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
            if (scenario == "valid")
            {
                var records = Assert.IsAssignableFrom<IReadOnlyList<RoleAssignmentDirectoryEntry>>(
                    Assert.IsAssignableFrom<IValueHttpResult>(result).Value);
                var record = Assert.Single(records);
                Assert.Equal(assignment, record.Id);
                Assert.Equal(role, record.RoleId);
                Assert.True(record.IsActive);
            }
            else Assert.Null((result as IValueHttpResult)?.Value);
        }
        Assert.Equal("no-store", context.Response.Headers.CacheControl);
        access.VerifyAll();
        lease.Verify(x => x.Dispose(), scenario == "denied" ? Times.Never() : Times.Once());
        sdk.Verify(x => x.RetrieveMultiple(It.Is<QueryExpression>(q => q.EntityName == "new_roleassignment")),
            scenario is "denied" or "foreign-contact" ? Times.Never() : Times.Once());
    }

    /// <summary>只有授權且完整的清單可以發布。其他教會、同 ID、權限拒絕與部分頁面均保留錯誤。</summary>
    [Theory]
    [InlineData("valid")]
    [InlineData("foreign")]
    [InlineData("duplicate")]
    [InlineData("partial")]
    [InlineData("caller-transferred")]
    [InlineData("denied")]
    public async Task Read_RoleDirectoryPreservesIdentityAndScope(string scenario)
    {
        var organization = Guid.NewGuid();
        var church = Guid.NewGuid();
        var contact = Guid.NewGuid();
        var otherChurch = Guid.NewGuid();
        var access = new Mock<IAccessPolicy>(MockBehavior.Strict);
        access.Setup(x => x.AuthorizeAsync(new Actor(contact, church, "GoodShepherd2"), "new_role",
            AccessOperation.Read, new DataScope(church, null, null), CancellationToken.None))
            .ReturnsAsync(new AccessDecision(scenario != "denied", ScopeLevel.Tenant, "synthetic"));
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(x => x.Execute(It.IsAny<WhoAmIRequest>())).Returns(new WhoAmIResponse
        {
            Results = new ParameterCollection
            {
                ["OrganizationId"] = organization, ["UserId"] = Guid.NewGuid(), ["BusinessUnitId"] = Guid.NewGuid()
            }
        });
        var readRoles = false;
        sdk.Setup(x => x.Retrieve("contact", contact, It.IsAny<ColumnSet>())).Returns(() => new Entity("contact", contact)
        {
            ["statecode"] = new OptionSetValue(0),
            ["parentcustomerid"] = new EntityReference("account",
                scenario == "caller-transferred" && readRoles ? otherChurch : church)
        });
        var first = Guid.NewGuid();
        var second = scenario == "duplicate" ? first : Guid.NewGuid();
        sdk.Setup(x => x.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(request =>
        {
            var query = Assert.IsType<QueryExpression>(request);
            Assert.Equal("new_role", query.EntityName);
            var condition = Assert.Single(query.Criteria.Conditions);
            Assert.Equal("new_tenantid", condition.AttributeName);
            Assert.Equal(church, Assert.Single(condition.Values));
            readRoles = true;
            return new EntityCollection([
                Role(first, church, "administrator", true, true),
                Role(second, scenario == "foreign" ? otherChurch : church, "other", false, false)
            ]) { MoreRecords = scenario == "partial" };
        });
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(x => x.Service).Returns(sdk.Object);
        lease.Setup(x => x.MarkFaulted());
        lease.Setup(x => x.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(x => x.Acquire(CancellationToken.None)).Returns(lease.Object);
        var host = new TenantSettingsHostService(access.Object, manager.Object, TimeProvider.System, organization);
        var context = new DefaultHttpContext();
        context.Request.QueryString = new QueryString($"?tenantId={otherChurch:D}");
        context.Items[LiffAuthenticationFilter.ActorItemKey] = new LiffActor(contact, church, []);

        if (scenario is "valid" or "denied" or "caller-transferred")
        {
            var result = await RoleEndpoints.ReadAsync(context, host);
            Assert.Equal(scenario == "valid" ? 200 : 403, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
            if (scenario == "valid")
            {
                var roles = Assert.IsAssignableFrom<IReadOnlyList<RoleDirectoryEntry>>(Assert.IsAssignableFrom<IValueHttpResult>(result).Value);
                Assert.Equal(new[] { first, second }, roles.Select(role => role.Id));
                Assert.Equal(roles[0].Name, roles[1].Name);
                Assert.True(roles[0].IsAdministrator);
                Assert.False(roles[1].IsActive);
            }
            else Assert.Null((result as IValueHttpResult)?.Value);
        }
        else await Assert.ThrowsAsync<InvalidOperationException>(() => RoleEndpoints.ReadAsync(context, host));
        Assert.Equal("no-store", context.Response.Headers.CacheControl);
        access.VerifyAll();
        lease.Verify(x => x.Dispose(), scenario == "denied" ? Times.Never() : Times.Once());
        lease.Verify(x => x.MarkFaulted(), scenario is "valid" or "denied" ? Times.Never() : Times.Once());
    }

    /// <summary>建立合成角色，刻意重用顯示名但保留每筆正式權威欄位。</summary>
    private static Entity Role(Guid id, Guid church, string code, bool administrator, bool active) =>
        new("new_role", id)
        {
            ["new_tenantid"] = new EntityReference("account", church),
            ["new_name"] = "同名角色",
            ["new_code"] = code,
            ["statecode"] = new OptionSetValue(active ? 0 : 1),
            ["new_isadmin"] = new OptionSetValue(administrator ? 100000001 : 100000000)
        };
}
