/*
檔案整體說明
目的與定位：驗證 G1-6 牧養節點的 D365 資料交易，所有組織及教會身分均為測試建立。
主要功能與流程：以合成 SDK 觀察設定世代、節點和稽核請求，並在模擬交易內注入同版
競爭及過期版本。確認不能提交循環或只寫部分節點，且異動保留正式主鍵。
使用邊界與維護：每案只持有自己的 SDK 替身及暫存資料，無外部連線或資格。兩個請求
完成後才結束併行案例。實機交易與外部寫入端另行驗收。
*/
using System.ServiceModel;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Access;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Settings;

/// <summary>鎖定牧養節點新增與搬移的整樹版本、單筆交易及正式識別契約。</summary>
public sealed class PastoralTreeWriteTests
{
    /// <summary>從受保護入口驗證操作權限、跨表單拒絕、確認提交及確定的 RowVersion 衝突。</summary>
    [Theory]
    [InlineData(true, "valid", 200)]
    [InlineData(false, "valid", 200)]
    [InlineData(true, "foreign-tag", 412)]
    [InlineData(false, "wrong-form", 412)]
    [InlineData(true, "denied", 403)]
    [InlineData(false, "narrow", 403)]
    [InlineData(false, "cas-conflict", 409)]
    [InlineData(true, "untrusted-body", 400)]
    public async Task EditEndpoint_ReauthorizesScopeAndRequiresMatchingForm(bool create, string scenario, int status)
    {
        var sdk = Setup(out var actor, out _, out var child, out _);
        var organization = Guid.NewGuid();
        sdk.Setup(x => x.Execute(It.IsAny<WhoAmIRequest>())).Returns(new WhoAmIResponse
        {
            Results = new ParameterCollection
            {
                ["OrganizationId"] = organization, ["UserId"] = Guid.NewGuid(), ["BusinessUnitId"] = Guid.NewGuid()
            }
        });
        sdk.Setup(x => x.Execute(It.IsAny<ExecuteTransactionRequest>())).Returns(() =>
            scenario == "cas-conflict" ? throw new FaultException<OrganizationServiceFault>(
                new ExecuteTransactionFault { FaultedRequestIndex = 0, ErrorCode = unchecked((int)0x80060882) })
                : new ExecuteTransactionResponse());
        var access = new Mock<IAccessPolicy>(MockBehavior.Strict);
        var operation = create ? AccessOperation.Create : AccessOperation.Update;
        access.Setup(x => x.AuthorizeAsync(actor, "new_pastoralnode", operation,
            new DataScope(actor.TenantId, null, null), CancellationToken.None))
            .ReturnsAsync(new AccessDecision(scenario != "denied", scenario == "narrow" ? ScopeLevel.Group : ScopeLevel.Tenant, "synthetic"));
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(x => x.Service).Returns(sdk.Object);
        lease.Setup(x => x.MarkFaulted());
        lease.Setup(x => x.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(x => x.Acquire(CancellationToken.None)).Returns(lease.Object);
        var host = new TenantSettingsHostService(access.Object, manager.Object, TimeProvider.System, organization);
        var subject = new LiffActor(actor.ContactId, actor.TenantId, []);
        var context = new DefaultHttpContext();
        var form = scenario == "foreign-tag" ? new LiffActor(Guid.NewGuid(), actor.TenantId, []) : subject;
        context.Items[LiffAuthenticationFilter.ActorItemKey] = subject;
        context.Request.Headers.IfMatch = scenario == "wrong-form" ? host.CreateEditTag(form, 1)
            : host.CreatePastoralEditTag(form, 1);
        context.Request.ContentType = "application/json";
        var body = create ? """{"expectedVersion":1,"parentId":null,"name":"同名節點"}"""
            : $$"""{"expectedVersion":1,"parentId":null,"nodeId":"{{child.Id:D}}"}""";
        if (scenario == "untrusted-body")
            body = """{"expectedVersion":1,"parentId":null,"name":"節點","tenantId":"forged"}""";
        using var request = new MemoryStream(Encoding.UTF8.GetBytes(body));
        context.Request.Body = request;

        var result = await SettingsEndpoints.EditPastoralTreeAsync(context, host, create);

        Assert.Equal(status, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal("no-store", context.Response.Headers.CacheControl);
        Assert.True(request.CanRead);
        var enteredTransaction = status is 200 or 409;
        sdk.Verify(x => x.Execute(It.IsAny<ExecuteTransactionRequest>()), enteredTransaction ? Times.Once() : Times.Never());
        lease.Verify(x => x.Dispose(), enteredTransaction ? Times.Once() : Times.Never());
        lease.Verify(x => x.MarkFaulted(), status == 409 ? Times.Once() : Times.Never());
        access.Verify(x => x.AuthorizeAsync(actor, "new_pastoralnode", operation, It.IsAny<DataScope>(), CancellationToken.None),
            status is 400 or 412 ? Times.Never() : Times.Once());
        if (status == 200)
            Assert.Equal(host.CreatePastoralEditTag(subject, 2), context.Response.Headers.ETag);
        else
            Assert.Equal(0, context.Response.Headers.ETag.Count);
    }

    /// <summary>注入過期和循環，核對成功案例的節點層級、稽核與固定世代條件。</summary>
    [Theory]
    [InlineData("create")]
    [InlineData("move")]
    [InlineData("move-subtree")]
    [InlineData("cycle")]
    [InlineData("stale")]
    [InlineData("timeout")]
    public void Write_UsesOneGuardedTransaction(string scenario)
    {
        var sdk = Setup(out var actor, out var root, out var child, out var sibling);
        var id = scenario switch { "create" => Guid.NewGuid(), "cycle" or "move-subtree" => root.Id, _ => child.Id };
        var parent = scenario switch { "create" => root.Id, "cycle" => child.Id, "move-subtree" => sibling.Id, _ => (Guid?)null };
        var eventId = Guid.NewGuid();
        var organization = Guid.NewGuid();
        var timeout = new TimeoutException("合成交易結果不明");
        sdk.Setup(x => x.Execute(It.IsAny<ExecuteTransactionRequest>())).Returns<OrganizationRequest>(request =>
        {
            var transaction = Assert.IsType<ExecuteTransactionRequest>(request);
            Assert.Equal(scenario == "move-subtree" ? 4 : 3, transaction.Requests.Count);
            var guard = Assert.IsType<UpdateRequest>(transaction.Requests[0]);
            Assert.Equal("42", guard.Target.RowVersion);
            Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, guard.ConcurrencyBehavior);
            Assert.Equal(2, guard.Target["new_settingversion"]);
            Assert.Contains("layerName", Assert.IsType<string>(guard.Target["new_value"]), StringComparison.Ordinal);
            if (scenario == "create")
            {
                var target = Assert.IsType<CreateRequest>(transaction.Requests[1]).Target;
                Assert.Equal(id, target.Id);
                Assert.Equal(id.ToString("N"), target["new_code"]);
                Assert.Equal(actor.TenantId, target.GetAttributeValue<EntityReference>("new_tenantid").Id);
                Assert.Equal(parent, target.GetAttributeValue<EntityReference>("new_parentnodeid").Id);
                Assert.Equal(2, target["new_level"]);
            }
            else if (scenario == "move-subtree")
            {
                var moved = Assert.IsType<UpdateRequest>(transaction.Requests[1]);
                Assert.Equal(root.Id, moved.Target.Id);
                Assert.Equal(sibling.Id, moved.Target.GetAttributeValue<EntityReference>("new_parentnodeid").Id);
                Assert.Equal(2, moved.Target["new_level"]);
                var descendant = Assert.IsType<UpdateRequest>(transaction.Requests[2]);
                Assert.Equal(child.Id, descendant.Target.Id);
                Assert.Equal("58", descendant.Target.RowVersion);
                Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, descendant.ConcurrencyBehavior);
                Assert.Equal(3, descendant.Target["new_level"]);
                Assert.Single(descendant.Target.Attributes);
            }
            else
            {
                var update = Assert.IsType<UpdateRequest>(transaction.Requests[1]);
                Assert.Equal(id, update.Target.Id);
                Assert.Equal("58", update.Target.RowVersion);
                Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
                Assert.Equal(1, update.Target["new_level"]);
                Assert.Null(update.Target["new_parentnodeid"]);
            }
            var audit = Assert.IsType<CreateRequest>(transaction.Requests[^1]).Target;
            Assert.Equal("new_pastoralnode", audit["new_entity"]);
            Assert.Equal(id.ToString("D"), audit["new_recordid"]);
            Assert.Equal(eventId.ToString("D"), audit["new_eventid"]);
            Assert.Equal(actor.ContactId, audit.GetAttributeValue<EntityReference>("new_actorcontactid").Id);
            if (scenario == "move")
                Assert.Contains(root.Id.ToString("D"), Assert.IsType<string>(audit["new_before"]), StringComparison.Ordinal);
            Assert.Contains(id.ToString("D"), Assert.IsType<string>(audit["new_after"]), StringComparison.Ordinal);
            if (scenario == "timeout")
                throw timeout;
            return new ExecuteTransactionResponse();
        });

        var result = Record.Exception(() => D365PastoralTreeStore.Edit(sdk.Object, organization, actor,
            id, scenario == "create" ? "小組" : null, parent, scenario == "stale" ? 0 : 1,
            eventId, DateTimeOffset.UtcNow, CancellationToken.None));

        if (scenario == "cycle") Assert.IsType<PastoralTreeInputException>(result);
        else if (scenario == "stale") Assert.IsType<TenantSettingVersionConflictException>(result);
        else if (scenario == "timeout") Assert.Same(timeout, result);
        else Assert.Null(result);
        sdk.Verify(x => x.Execute(It.IsAny<ExecuteTransactionRequest>()),
            scenario is "cycle" or "stale" ? Times.Never() : Times.Once());
    }

    /// <summary>兩個獨立提交各搬不同的根，驗證兩者競爭同一個列版本，模擬資料庫只允許一筆。</summary>
    [Fact]
    public async Task Write_ConcurrentOppositeMovesShareOneGuard()
    {
        var sdk = Setup(out var actor, out var first, out _, out var second);
        var organization = Guid.NewGuid();
        var committed = 0;
        var conflict = new InvalidOperationException("合成版本競爭");
        sdk.Setup(x => x.Execute(It.IsAny<ExecuteTransactionRequest>())).Returns<OrganizationRequest>(request =>
        {
            var transaction = Assert.IsType<ExecuteTransactionRequest>(request);
            var guard = Assert.IsType<UpdateRequest>(transaction.Requests[0]);
            Assert.Equal("42", guard.Target.RowVersion);
            Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, guard.ConcurrencyBehavior);
            if (Interlocked.CompareExchange(ref committed, 1, 0) != 0)
                throw conflict;
            return new ExecuteTransactionResponse();
        });
        var outcomes = await Task.WhenAll(Task.Run(() => Submit(first.Id, second.Id)), Task.Run(() => Submit(second.Id, first.Id)));
        Assert.Single(outcomes, failure => failure is null);
        Assert.Single(outcomes, failure => ReferenceEquals(failure, conflict));
        sdk.Verify(x => x.Execute(It.IsAny<ExecuteTransactionRequest>()), Times.Exactly(2));

        Exception? Submit(Guid id, Guid parent) => Record.Exception(() =>
            D365PastoralTreeStore.Edit(sdk.Object, organization, actor, id, null, parent, 1,
                Guid.NewGuid(), DateTimeOffset.UtcNow, CancellationToken.None));
    }

    /// <summary>配置只回傳同教會完整樹與既有有版本設定列的合成 SDK，各案獨立擁有。</summary>
    private static Mock<IOrganizationService> Setup(out Actor actor, out Entity root, out Entity child, out Entity sibling)
    {
        var church = Guid.NewGuid();
        var contact = Guid.NewGuid();
        actor = new Actor(contact, church, "GoodShepherd2");
        var tenant = new EntityReference("account", church);
        root = Node(null);
        child = Node(root.Id);
        sibling = Node(null);
        Entity[] nodes = [root, child, sibling];
        var revision = new Entity("new_tenantsetting", Guid.NewGuid())
        {
            RowVersion = "42",
            ["new_tenantid"] = tenant,
            ["new_settingkey"] = "pastoral-structure",
            ["new_settingversion"] = 1,
            ["new_value"] = """{"version":1,"value":{"layerName":"牧區"}}"""
        };
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(x => x.Retrieve("contact", contact, It.IsAny<ColumnSet>())).Returns(new Entity("contact", contact)
        {
            ["statecode"] = new OptionSetValue(0),
            ["parentcustomerid"] = tenant
        });
        sdk.Setup(x => x.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(request =>
            new EntityCollection(Assert.IsType<QueryExpression>(request).EntityName == "new_tenantsetting" ? [revision] : nodes));
        sdk.Setup(x => x.Execute(It.IsAny<RetrieveEntityRequest>())).Returns<OrganizationRequest>(request =>
        {
            var entity = Assert.IsType<RetrieveEntityRequest>(request).LogicalName;
            var (keyName, field) = entity switch
            {
                "new_pastoralnode" => ("new_ak_pastoralnode", "new_code"),
                "new_tenantsetting" => ("new_ak_tenantsetting", "new_settingkey"),
                _ => ("new_ak_auditevent", "new_eventid")
            };
            var key = new EntityKeyMetadata { LogicalName = keyName, KeyAttributes = ["new_tenantid", field] };
            typeof(EntityKeyMetadata).GetProperty(nameof(EntityKeyMetadata.EntityKeyIndexStatus))!.SetValue(key, EntityKeyIndexStatus.Active);
            var metadata = new EntityMetadata { LogicalName = entity };
            typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.IsOptimisticConcurrencyEnabled))!.SetValue(metadata, true);
            typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Keys))!.SetValue(metadata, new[] { key });
            return new RetrieveEntityResponse { Results = new ParameterCollection { ["EntityMetadata"] = metadata } };
        });
        return sdk;

        Entity Node(Guid? parent) => new("new_pastoralnode", Guid.NewGuid())
        {
            RowVersion = "58",
            ["new_name"] = "同名節點",
            ["new_tenantid"] = tenant,
            ["new_parentnodeid"] = parent is Guid id ? new EntityReference("new_pastoralnode", id) : null
        };
    }
}
