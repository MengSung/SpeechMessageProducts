/*
檔案整體說明
目的與定位：驗證 G1-6 角色異動 HTTP 使用伺服器票證，且不同使用者、教會及組織不可共用。
主要功能與流程：以臨時金鑰核發三種操作票證，注入竄改、異主體、未知 JSON 欄位及授權撤回。
核對相同票證保留原識別，F8 每次提交重新判斷，拒絕路徑不借任何 SDK。
會友查詢用合成資料驗證同名不同 ID 保留，重複主鍵、異教會、查詢途中轉籍及截斷均不發布。
使用邊界與維護：每案自行擁有 HTTP 本文、臨時金鑰及替身。本檔不建立網路、背景程序或外部資料，
使用完畢即釋放串流；測試結果限 HTTP 與授權邊界，實機交易另行驗證。
*/
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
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

/// <summary>核對操作形狀及票證隔離，未獲當次教會級權限不進資料交易。</summary>
public sealed class RoleChangeTicketTests
{
    /// <summary>模擬同名會友與不完整或異範圍的權威結果。只發布整批同教會的正式主鍵，回傳前再次查操作者。</summary>
    [Theory]
    [InlineData("matched")]
    [InlineData("duplicate")]
    [InlineData("foreign")]
    [InlineData("moved")]
    [InlineData("limited")]
    public void MemberSearch_PublishesOnlyCompleteSameChurchRows(string scenario)
    {
        var actor = new Actor(Guid.NewGuid(), Guid.NewGuid(), "GoodShepherd2");
        const string name = "合成同名會友";
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        var checks = 0;
        sdk.Setup(value => value.Retrieve("contact", actor.ContactId, It.IsAny<ColumnSet>()))
            .Returns(() => Row(actor.ContactId, ++checks == 2 && scenario == "moved" ? Guid.NewGuid() : actor.TenantId));
        sdk.Setup(value => value.RetrieveMultiple(It.IsAny<QueryExpression>())).Returns<QueryBase>(input =>
        {
            var query = Assert.IsType<QueryExpression>(input);
            Assert.Equal("contact", query.EntityName);
            Assert.Equal(100, query.PageInfo.Count);
            Assert.Equal(actor.TenantId, Assert.Single(query.Criteria.Conditions.Single(c => c.AttributeName == "parentcustomerid").Values));
            var search = query.Criteria.Conditions.Single(c => c.AttributeName == "fullname");
            Assert.Equal(ConditionOperator.Equal, search.Operator);
            Assert.Equal(name, Assert.Single(search.Values));
            return new EntityCollection([Row(first, actor.TenantId),
                Row(scenario == "duplicate" ? first : second, scenario == "foreign" ? Guid.NewGuid() : actor.TenantId)])
                { MoreRecords = scenario == "limited" };
        });
        IReadOnlyList<RoleMemberSearchEntry> Search() => D365RoleDirectory.SearchMembers(sdk.Object, actor, name, default);
        if (scenario == "matched")
        {
            Assert.Equal(new[] { new RoleMemberSearchEntry(first, name), new RoleMemberSearchEntry(second, name) }, Search());
            Assert.Equal(2, checks);
        }
        else if (scenario == "moved")
            Assert.Throws<TenantSettingsPermissionDeniedException>(() => Search());
        else if (scenario == "limited")
            Assert.Throws<RoleMemberSearchLimitException>(() => Search());
        else
            Assert.Throws<InvalidOperationException>(() => Search());
        sdk.Verify(value => value.RetrieveMultiple(It.IsAny<QueryExpression>()), Times.Once());

        static Entity Row(Guid id, Guid church) => new("contact", id)
        {
            ["fullname"] = name,
            ["statecode"] = new OptionSetValue(0),
            ["parentcustomerid"] = new EntityReference("account", church)
        };
    }

    /// <summary>核發時授權，隨後撤回權限；相同票證可讀同一事件，但實際提交收到 403。</summary>
    [Theory]
    [InlineData("grant", AccessOperation.Create)]
    [InlineData("reactivate", AccessOperation.Update)]
    [InlineData("revoke", AccessOperation.Update)]
    public async Task Apply_RechecksPermissionForOriginalOperation(string action, AccessOperation required)
    {
        var organization = Guid.NewGuid();
        var actor = new LiffActor(Guid.NewGuid(), Guid.NewGuid(), []);
        var target = Guid.NewGuid();
        var role = Guid.NewGuid();
        var input = action == "revoke"
            ? JsonSerializer.SerializeToUtf8Bytes(new { action, assignmentId = target })
            : JsonSerializer.SerializeToUtf8Bytes(new { action, contactId = target, roleId = role });
        using var body = new MemoryStream(input);
        var access = new Mock<IAccessPolicy>(MockBehavior.Strict);
        access.SetupSequence(policy => policy.AuthorizeAsync(new Actor(actor.ContactId, actor.TenantId, "GoodShepherd2"),
                "new_roleassignment", required, new DataScope(actor.TenantId, null, null), default))
            .ReturnsAsync(new AccessDecision(true, ScopeLevel.Tenant, "synthetic"))
            .ReturnsAsync(new AccessDecision(false, ScopeLevel.Self, "synthetic-revoked"));
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(value => value.Execute(It.IsAny<WhoAmIRequest>())).Returns(new WhoAmIResponse
        {
            Results = new ParameterCollection
            {
                ["OrganizationId"] = organization, ["UserId"] = Guid.NewGuid(), ["BusinessUnitId"] = Guid.NewGuid()
            }
        });
        sdk.Setup(value => value.RetrieveMultiple(It.IsAny<QueryExpression>())).Returns(new EntityCollection());
        sdk.Setup(value => value.Retrieve("contact", actor.ContactId, It.IsAny<ColumnSet>())).Returns(new Entity("contact", actor.ContactId)
        {
            ["parentcustomerid"] = new EntityReference("account", actor.TenantId),
            ["statecode"] = new OptionSetValue(0)
        });
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(value => value.Service).Returns(sdk.Object);
        lease.Setup(value => value.Dispose());
        manager.Setup(value => value.Acquire(default)).Returns(lease.Object);
        var service = new TenantSettingsHostService(access.Object, manager.Object, TimeProvider.System, organization);
        var keys = new EphemeralDataProtectionProvider();
        var tickets = new RoleChangeTickets(keys, organization);
        var issue = Context(actor);
        issue.Request.ContentType = "application/json";
        issue.Request.Body = body;
        var result = Assert.IsAssignableFrom<IValueHttpResult>(await RoleEndpoints.IssueChangeAsync(issue, service, tickets));
        var ticket = Assert.IsType<string>(result.Value!.GetType().GetProperty("ticket")!.GetValue(result.Value));
        var original = Assert.IsType<RoleChangeOperation>(tickets.Read(actor, ticket));
        Assert.Equal(target, original.Target);
        Assert.NotEqual(Guid.Empty, original.EventId);
        Assert.Equal(0, original.ExpectedRevision);
        Assert.Equal(original, tickets.Read(actor, ticket));
        Assert.Null(tickets.Read(new LiffActor(actor.ContactId, Guid.NewGuid(), []), ticket));
        Assert.Null(tickets.Read(new LiffActor(Guid.NewGuid(), actor.TenantId, []), ticket));
        Assert.Null(new RoleChangeTickets(keys, Guid.NewGuid()).Read(actor, ticket));
        Assert.Null(tickets.Read(actor, "A" + ticket));

        var apply = Context(actor);
        apply.Request.Headers["X-Role-Change-Ticket"] = ticket;
        Assert.Equal(403, Assert.IsAssignableFrom<IStatusCodeHttpResult>(
            await RoleEndpoints.ApplyChangeAsync(apply, service, tickets)).StatusCode);
        Assert.Equal("no-store", issue.Response.Headers.CacheControl);
        Assert.Equal("no-store", apply.Response.Headers.CacheControl);
        access.Verify(policy => policy.AuthorizeAsync(It.IsAny<Actor>(), "new_roleassignment", required,
            It.IsAny<DataScope>(), default), Times.Exactly(2));
        manager.Verify(value => value.Acquire(default), Times.Once());
        lease.Verify(value => value.Dispose(), Times.Once());
        lease.Verify(value => value.MarkFaulted(), Times.Never());
    }

    /// <summary>本文的重複或未知欄位在任何授權呼叫前拒絕。</summary>
    [Theory]
    [InlineData("{\"action\":\"revoke\",\"action\":\"grant\"}")]
    [InlineData("{\"action\":\"revoke\",\"eventId\":\"12345678-1234-1234-1234-123456789000\"}")]
    public async Task Issue_RejectsUntrustedRequestShape(string json)
    {
        var organization = Guid.NewGuid();
        var access = new Mock<IAccessPolicy>(MockBehavior.Strict);
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        var service = new TenantSettingsHostService(access.Object, manager.Object, TimeProvider.System, organization);
        var request = Context(new LiffActor(Guid.NewGuid(), Guid.NewGuid(), []));
        using var body = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json));
        request.Request.ContentType = "application/json";
        request.Request.Body = body;
        var result = await RoleEndpoints.IssueChangeAsync(request, service,
            new RoleChangeTickets(new EphemeralDataProtectionProvider(), organization));
        Assert.Equal(400, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        access.VerifyNoOtherCalls();
        manager.VerifyNoOtherCalls();
    }

    /// <summary>模擬官方篩選器已驗證的單次 HTTP 主體，無真實權杖或伺服器。</summary>
    private static DefaultHttpContext Context(LiffActor actor)
    {
        var context = new DefaultHttpContext();
        context.Items[LiffAuthenticationFilter.ActorItemKey] = actor;
        return context;
    }
}
