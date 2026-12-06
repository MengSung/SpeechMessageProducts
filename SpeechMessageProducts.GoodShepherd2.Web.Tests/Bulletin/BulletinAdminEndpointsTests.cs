/*
檔案整體說明
目的與定位：離線驗證 G1-9 公告管理端點的 F6／F8 邊界、原作業票證及 D365 提交行為。
主要功能與流程：以固定組織、合成 F8 和 SDK 模擬公告與稽核交易，注入遺失回覆、教會切換、
權限撤銷與內容變更。決定性斷言為同作業只提交一次，拒絕時不產生公告或稽核，且租約全部歸還。
使用邊界與維護：每個案例擁有自己的無持久金鑰、請求串流、SDK 紀錄及 mock；沒有測試站登入或網路連線。
測試結束由 using 釋放串流，正式的組織寫入權限與手機走工作包實機驗收。
*/
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Access;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd2.Web.Bulletin;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Bulletin;

/// <summary>以受限 HTTP 輸入及合成持久層保護公告和稽核的教會界線。</summary>
public sealed class BulletinAdminEndpointsTests
{
    /// <summary>以同一原票證模擬失去第一次寫入回覆，或變更教會、內容及有效權限。核對絕無第二次或越權交易。</summary>
    [Theory]
    [InlineData("lost-reply", 200, 1)]
    [InlineData("reconcile-lost", 200, 1)]
    [InlineData("reconcile-absent", 202, 0)]
    [InlineData("reconcile-expired", 202, 0)]
    [InlineData("reconcile-wrong-purpose", 412, 0)]
    [InlineData("reconcile-write-denied", 412, 0)]
    [InlineData("reconcile-other-church", 412, 0)]
    [InlineData("reconcile-revoked", 403, 0)]
    [InlineData("missing-church", 403, 0)]
    [InlineData("other-church", 412, 0)]
    [InlineData("other-contact", 412, 0)]
    [InlineData("other-operation", 412, 0)]
    [InlineData("changed-content", 412, 0)]
    [InlineData("injected-church", 400, 0)]
    [InlineData("revoked", 403, 0)]
    [InlineData("no-ticket", 412, 0)]
    [InlineData("large", 200, 1)]
    [InlineData("too-large", 413, 0)]
    public async Task DraftRoute_HoldsOriginalOperationAndRejectsScopeChanges(string scenario, int expected, int expectedWrites)
    {
        var organization = Guid.NewGuid();
        var church = Guid.NewGuid();
        var contact = Guid.NewGuid();
        var actor = new LiffActor(contact, church, []);
        var access = new Mock<IAccessPolicy>(MockBehavior.Strict);
        var allowed = true;
        access.Setup(x => x.AuthorizeAsync(new Actor(contact, church, "GoodShepherd2"), "new_bulletin",
            AccessOperation.Create, new DataScope(church, null, null), default)).ReturnsAsync(() =>
                new AccessDecision(allowed, ScopeLevel.Tenant, "offline"));
        var sdk = PrepareSdk(organization, church, contact);
        Entity? official = null;
        Entity? audit = null;
        var writes = 0;
        sdk.Setup(x => x.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(request =>
        {
            var query = Assert.IsType<QueryExpression>(request);
            Assert.Contains(query.Criteria.Conditions, c => c.AttributeName == "new_tenantid" && Equals(c.Values[0], church));
            return query.EntityName == "new_bulletin"
                ? new EntityCollection(official is null ? [] : [official])
                : new EntityCollection(audit is null ? [] : [audit]);
        });
        sdk.Setup(x => x.Execute(It.IsAny<ExecuteTransactionRequest>())).Returns<OrganizationRequest>(candidate =>
        {
            writes++;
            var transaction = Assert.IsType<ExecuteTransactionRequest>(candidate);
            Assert.Equal(2, transaction.Requests.Count);
            official = Assert.IsType<CreateRequest>(transaction.Requests[0]).Target;
            official["statecode"] = new OptionSetValue(0);
            audit = Assert.IsType<CreateRequest>(transaction.Requests[1]).Target;
            audit.Id = Guid.NewGuid();
            Assert.Equal(church, official.GetAttributeValue<EntityReference>("new_tenantid").Id);
            Assert.Equal(church, audit.GetAttributeValue<EntityReference>("new_tenantid").Id);
            if (scenario is "lost-reply" or "reconcile-lost")
                throw new TimeoutException("合成交易已提交，回覆遺失。");
            return new ExecuteTransactionResponse();
        });
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(x => x.Service).Returns(sdk.Object);
        lease.Setup(x => x.MarkFaulted());
        lease.Setup(x => x.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(x => x.Acquire(default)).Returns(lease.Object);
        var service = new BulletinAdministration(access.Object, manager.Object, TimeProvider.System, organization);
        var tickets = new BulletinAdminTickets(new EphemeralDataProtectionProvider(), organization,
            scenario == "reconcile-expired" ? new IssuedClock(DateTimeOffset.UtcNow.AddMinutes(-20)) : null);
        var body = scenario == "large" ? new string('中', 4000) : "既定內容";
        var original = JsonSerializer.Serialize(new { action = "draft", title = "合成公告", body, audience = 100000000 });
        using var issueBody = new MemoryStream(Encoding.UTF8.GetBytes(original));
        var issue = await BulletinAdminEndpoints.IssueAsync(Context(actor, issueBody), service, tickets);
        var issued = Assert.IsType<BulletinOperationTickets>(Assert.IsAssignableFrom<IValueHttpResult>(issue).Value);
        var ticket = issued.Ticket;
        var submitActor = scenario switch
        {
            "missing-church" => null,
            "other-church" or "reconcile-other-church" => new LiffActor(contact, Guid.NewGuid(), []),
            "other-contact" => new LiffActor(Guid.NewGuid(), church, []),
            _ => actor
        };
        var request = scenario switch
        {
            "changed-content" => JsonSerializer.Serialize(new { action = "draft", title = "合成公告", body = "異動內容", audience = 100000000 }),
            "other-operation" => JsonSerializer.Serialize(new { action = "publish", id = Guid.NewGuid(), version = "1" }),
            "injected-church" => original[..^1] + ",\"tenantId\":\"" + Guid.NewGuid() + "\"}",
            "too-large" => new string('x', 32769),
            _ => original
        };
        allowed = scenario is not ("revoked" or "reconcile-revoked");
        using var submitBody = new MemoryStream(Encoding.UTF8.GetBytes(request));
        var context = Context(submitActor, submitBody);
        if (scenario != "no-ticket")
            context.Request.Headers["X-Bulletin-Operation-Ticket"] = ticket;

        if (scenario is "lost-reply" or "reconcile-lost")
        {
            await Assert.ThrowsAsync<TimeoutException>(() => BulletinAdminEndpoints.SubmitAsync(context, service, tickets));
            submitBody.Position = 0;
        }

        if (scenario == "reconcile-expired")
        {
            var expired = await BulletinAdminEndpoints.SubmitAsync(context, service, tickets);
            Assert.Equal(412, Assert.IsAssignableFrom<IStatusCodeHttpResult>(expired).StatusCode);
            submitBody.Position = 0;
        }

        if (scenario.StartsWith("reconcile-", StringComparison.Ordinal))
            context.Request.Headers["X-Bulletin-Reconciliation-Ticket"] =
                scenario == "reconcile-wrong-purpose" ? ticket : issued.ReconciliationTicket;
        if (scenario == "reconcile-write-denied")
            context.Request.Headers["X-Bulletin-Operation-Ticket"] = issued.ReconciliationTicket;

        var result = scenario.StartsWith("reconcile-", StringComparison.Ordinal) && scenario != "reconcile-write-denied"
            ? await BulletinAdminEndpoints.ReconcileAsync(context, service, tickets)
            : await BulletinAdminEndpoints.SubmitAsync(context, service, tickets);
        Assert.Equal(expected, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal("no-store", context.Response.Headers.CacheControl);
        Assert.Equal(expectedWrites, writes);
        if (expectedWrites == 1)
        {
            var value = Assert.IsType<SpeechMessageProducts.GoodShepherd.Core.Bulletin.BulletinRow>(
                Assert.IsAssignableFrom<IValueHttpResult>(result).Value);
            Assert.Equal(official!.Id, value.Id);
        }
        var expectedBorrows = scenario switch { "lost-reply" or "reconcile-lost" => 2, "reconcile-absent" or "reconcile-expired" => 1, _ => expectedWrites };
        manager.Verify(x => x.Acquire(default), Times.Exactly(expectedBorrows));
        lease.Verify(x => x.Dispose(), Times.Exactly(expectedBorrows));
    }

    /// <summary>以相同管理權限測本教會的原版本發布、過期版本及異教會正式識別。最後兩案公告與稽核都保持零寫入。</summary>
    [Theory]
    [InlineData("publish", 200, 1)]
    [InlineData("publish-reconcile", 200, 1)]
    [InlineData("other-church-target", 409, 0)]
    [InlineData("stale", 409, 0)]
    public async Task StatusRoute_MutatesOnlyOriginalVersionInActorChurch(string scenario, int expected, int expectedWrites)
    {
        var organization = Guid.NewGuid();
        var church = Guid.NewGuid();
        var contact = Guid.NewGuid();
        var id = Guid.NewGuid();
        var actor = new LiffActor(contact, church, []);
        var access = new Mock<IAccessPolicy>(MockBehavior.Strict);
        access.Setup(x => x.AuthorizeAsync(new Actor(contact, church, "GoodShepherd2"), "new_bulletin",
            AccessOperation.Update, new DataScope(church, null, null), default))
            .ReturnsAsync(new AccessDecision(true, ScopeLevel.Tenant, "offline"));
        var sdk = PrepareSdk(organization, church, contact);
        Entity? receipt = null;
        var announced = new Entity("new_bulletin", id)
        {
            RowVersion = "7",
            ["statecode"] = new OptionSetValue(0),
            ["new_tenantid"] = new EntityReference("account", church),
            ["new_name"] = "合成公告",
            ["new_audience"] = new OptionSetValue(100000000),
            ["new_bulletinstatus"] = new OptionSetValue(100000000)
        };
        sdk.Setup(x => x.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(candidate =>
        {
            var query = Assert.IsType<QueryExpression>(candidate);
            Assert.Contains(query.Criteria.Conditions, c => c.AttributeName == "new_tenantid" && Equals(c.Values[0], church));
            if (query.EntityName == "new_auditentry")
                return new EntityCollection(receipt is null ? [] : [receipt]);
            Assert.Contains(query.Criteria.Conditions, c => c.AttributeName == "new_bulletinid" && Equals(c.Values[0], id));
            if (scenario == "other-church-target")
                return new EntityCollection();
            return new EntityCollection([announced]);
        });
        var writes = 0;
        sdk.Setup(x => x.Execute(It.IsAny<ExecuteTransactionRequest>())).Returns<OrganizationRequest>(candidate =>
        {
            var transaction = Assert.IsType<ExecuteTransactionRequest>(candidate);
            Assert.Equal(2, transaction.Requests.Count);
            var update = Assert.IsType<UpdateRequest>(transaction.Requests[0]);
            Assert.Equal(id, update.Target.Id);
            Assert.Equal("7", update.Target.RowVersion);
            Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
            Assert.Equal(church, Assert.IsType<CreateRequest>(transaction.Requests[1]).Target.GetAttributeValue<EntityReference>("new_tenantid").Id);
            writes++;
            if (scenario == "publish-reconcile")
            {
                announced["new_publishon"] = update.Target["new_publishon"];
                announced["new_bulletinstatus"] = update.Target["new_bulletinstatus"];
                announced.RowVersion = "8";
                receipt = Assert.IsType<CreateRequest>(transaction.Requests[1]).Target;
                receipt.Id = Guid.NewGuid();
                throw new TimeoutException("合成發布已提交，回覆遺失。");
            }
            return new ExecuteTransactionResponse();
        });
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(x => x.Service).Returns(sdk.Object);
        lease.Setup(x => x.Dispose());
        lease.Setup(x => x.MarkFaulted());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(x => x.Acquire(default)).Returns(lease.Object);
        var service = new BulletinAdministration(access.Object, manager.Object, TimeProvider.System, organization);
        var tickets = new BulletinAdminTickets(new EphemeralDataProtectionProvider(), organization);
        var request = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { action = "publish", id, version = scenario == "stale" ? "6" : "7" }));
        using var issueBody = new MemoryStream(request);
        var issue = await BulletinAdminEndpoints.IssueAsync(Context(actor, issueBody), service, tickets);
        using var submitBody = new MemoryStream(request);
        var context = Context(actor, submitBody);
        var issued = Assert.IsType<BulletinOperationTickets>(Assert.IsAssignableFrom<IValueHttpResult>(issue).Value);
        context.Request.Headers["X-Bulletin-Operation-Ticket"] = issued.Ticket;
        if (scenario == "publish-reconcile")
        {
            await Assert.ThrowsAsync<TimeoutException>(() => BulletinAdminEndpoints.SubmitAsync(context, service, tickets));
            submitBody.Position = 0;
            context.Request.Headers["X-Bulletin-Reconciliation-Ticket"] = issued.ReconciliationTicket;
        }
        var result = scenario == "publish-reconcile"
            ? await BulletinAdminEndpoints.ReconcileAsync(context, service, tickets)
            : await BulletinAdminEndpoints.SubmitAsync(context, service, tickets);
        Assert.Equal(expected, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal(expectedWrites, writes);
        lease.Verify(x => x.Dispose(), Times.Exactly(scenario == "publish-reconcile" ? 2 : 1));
    }

    /// <summary>用相同金鑰模擬同登入換教會、換 Contact 或誤用原操作票證。拒絕路徑不進入任何資料端點。</summary>
    [Theory]
    [InlineData("same", true)]
    [InlineData("other-church", false)]
    [InlineData("other-contact", false)]
    [InlineData("wrong-purpose", false)]
    [InlineData("missing", false)]
    public async Task PageContext_BlocksChangedAuthorityBeforeDataAccess(string scenario, bool expected)
    {
        var organization = Guid.NewGuid();
        var tenant = Guid.NewGuid();
        var contact = Guid.NewGuid();
        var original = new LiffActor(contact, tenant, []);
        var current = new LiffActor(scenario == "other-contact" ? Guid.NewGuid() : contact,
            scenario == "other-church" ? Guid.NewGuid() : tenant, []);
        var tickets = new BulletinAdminTickets(new EphemeralDataProtectionProvider(), organization);
        using var services = new ServiceCollection().AddSingleton(tickets).BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Items[LiffAuthenticationFilter.ActorItemKey] = current;
        if (scenario != "missing")
            context.Request.Headers["X-Bulletin-Context"] = scenario == "wrong-purpose" ?
                tickets.Issue(original, new BulletinAdminCommand("draft", "合成稿", null,
                    SpeechMessageProducts.GoodShepherd.Core.Bulletin.BulletinAudience.Everyone, null, null, null, null)).Ticket :
                tickets.IssuePageContext(original);

        var calls = 0;
        var result = await BulletinAdminEndpoints.VerifyPageContext(
            new DefaultEndpointFilterInvocationContext(context, []),
            _ => { calls++; return ValueTask.FromResult<object?>(Results.NoContent()); });
        Assert.Equal(expected ? 204 : 428, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal(expected ? 1 : 0, calls);
    }

    /// <summary>把合成票證的發出時間固定到過去，讓真實保護器驗證期限，無須等待或運行計時器。</summary>
    private sealed class IssuedClock(DateTimeOffset issuedAt) : TimeProvider
    {
        /// <summary>只交付合成票證使用的固定時間。</summary>
        public override DateTimeOffset GetUtcNow() => issuedAt;
    }

    /// <summary>每個請求只借此測試的串流，型別與主體由個案明確輸入。</summary>
    private static DefaultHttpContext Context(LiffActor? actor, Stream body)
    {
        var context = new DefaultHttpContext();
        if (actor is not null)
            context.Items[LiffAuthenticationFilter.ActorItemKey] = actor;
        context.Request.ContentType = "application/json";
        context.Request.Body = body;
        return context;
    }

    /// <summary>建立只有指定組織、教會和會友的 SDK 替身，未設定的存取一律失敗。</summary>
    private static Mock<IOrganizationService> PrepareSdk(Guid organization, Guid church, Guid contact)
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(x => x.Execute(It.IsAny<WhoAmIRequest>())).Returns(new WhoAmIResponse
        {
            Results = new ParameterCollection
            {
                ["OrganizationId"] = organization, ["UserId"] = Guid.NewGuid(), ["BusinessUnitId"] = Guid.NewGuid()
            }
        });
        sdk.Setup(x => x.Retrieve("contact", contact, It.IsAny<ColumnSet>())).Returns(new Entity("contact", contact)
        {
            ["statecode"] = new OptionSetValue(0), ["parentcustomerid"] = new EntityReference("account", church)
        });
        sdk.Setup(x => x.Retrieve("account", church, It.IsAny<ColumnSet>())).Returns(new Entity("account", church)
        {
            ["statecode"] = new OptionSetValue(0), ["new_istenant"] = new OptionSetValue(100000001),
            ["new_istesttenant"] = new OptionSetValue(100000001), ["new_product"] = "GoodShepherd2"
        });
        sdk.Setup(x => x.Execute(It.IsAny<RetrieveEntityRequest>())).Returns<OrganizationRequest>(request =>
            Metadata(Assert.IsType<RetrieveEntityRequest>(request).LogicalName));
        return sdk;
    }

    /// <summary>只回應已知兩列的 Active 唯一鍵，無中繼資料寫入。</summary>
    private static RetrieveEntityResponse Metadata(string entity)
    {
        var isBulletin = entity == "new_bulletin";
        var key = new EntityKeyMetadata
        {
            LogicalName = isBulletin ? "new_ak_bulletin" : "new_ak_auditevent",
            KeyAttributes = ["new_tenantid", isBulletin ? "new_code" : "new_eventid"]
        };
        typeof(EntityKeyMetadata).GetProperty(nameof(EntityKeyMetadata.EntityKeyIndexStatus))!.SetValue(key, EntityKeyIndexStatus.Active);
        var metadata = new EntityMetadata { LogicalName = entity };
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.IsOptimisticConcurrencyEnabled))!.SetValue(metadata, true);
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Keys))!.SetValue(metadata, new[] { key });
        return new RetrieveEntityResponse { Results = new ParameterCollection { ["EntityMetadata"] = metadata } };
    }
}
