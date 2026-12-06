/*
檔案整體說明
目的與定位：驗證 G1-6 角色授予沿用權威會友與角色組合鍵，並在同教會世代中提交指派、稽核及同步意圖。
主要功能與流程：以合成 SDK 分別回傳未指派、停用、已啟用及錯教會的角色。核對真實儲存程式組成
的交易與正式指派識別，並證明新增權限不會被用來重新啟用同一筆資料，重送也不會新建指派或稽核。
以舊同步意圖注入原列版本、異教會、異會友與版本不符，確認續寫採正式主鍵及 CAS，錯誤內容送出零交易。
使用邊界與維護：合成 SDK、資料及替身狀態僅屬當次案例，無外部連線、背景工作或真實寫入。
此測試驗證請求契約與邊界，實機須另查替代鍵與交易相容性。
*/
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

/// <summary>鎖定首次授予、重新啟用、同指派重送及教會隔離。</summary>
public sealed class RoleAssignmentGrantTests
{
    /// <summary>首次授予與重新啟用分別檢查 F8 的新增或修改。只取得個人範圍時不借組織租約。</summary>
    [Theory]
    [InlineData(false, AccessOperation.Create)]
    [InlineData(true, AccessOperation.Update)]
    public async Task Grant_HostRequiresTenantPermissionForRequestedOperation(bool reactivate, AccessOperation expected)
    {
        var caller = new LiffActor(Guid.NewGuid(), Guid.NewGuid(), []);
        var access = new Mock<IAccessPolicy>(MockBehavior.Strict);
        access.Setup(x => x.AuthorizeAsync(new Actor(caller.ContactId, caller.TenantId, "GoodShepherd2"),
                "new_roleassignment", expected, new DataScope(caller.TenantId, null, null), default))
            .ReturnsAsync(new AccessDecision(true, ScopeLevel.Self, "synthetic"));
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        var host = new TenantSettingsHostService(access.Object, manager.Object, TimeProvider.System, Guid.NewGuid());

        await Assert.ThrowsAsync<TenantSettingsPermissionDeniedException>(() => host.GrantRoleAssignmentAsync(
            caller, Guid.NewGuid(), Guid.NewGuid(), reactivate, Guid.NewGuid(), default));
        access.VerifyAll();
        manager.VerifyNoOtherCalls();
    }

    /// <summary>合法異動只寫入一筆指派與稽核，其他狀態不能轉成未授權的寫入。</summary>
    [Theory]
    [InlineData("create", false)]
    [InlineData("reactivate", true)]
    [InlineData("replay", false)]
    [InlineData("inactive", false)]
    [InlineData("missing", true)]
    [InlineData("other-church", false)]
    [InlineData("duplicate", false)]
    [InlineData("foreign-intent", false)]
    [InlineData("wrong-intent-contact", false)]
    [InlineData("wrong-intent-version", false)]
    public void Grant_UsesOneAuthoritativeAssignment(string scenario, bool reactivate)
    {
        var organization = Guid.NewGuid();
        var church = Guid.NewGuid();
        var actor = new Actor(Guid.NewGuid(), church, "GoodShepherd2");
        var member = Guid.NewGuid();
        var role = Guid.NewGuid();
        var assignment = Guid.NewGuid();
        var eventId = Guid.NewGuid();
        var syncId = Guid.NewGuid();
        var syncKey = $"role-menu-sync-{member:N}";
        var submittedId = Guid.Empty;
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(x => x.Retrieve("contact", It.IsAny<Guid>(), It.IsAny<ColumnSet>()))
            .Returns<string, Guid, ColumnSet>((_, id, _) => new Entity("contact", id)
            {
                ["parentcustomerid"] = new EntityReference("account", church),
                ["statecode"] = new OptionSetValue(0)
            });
        sdk.Setup(x => x.Retrieve("new_role", role, It.IsAny<ColumnSet>())).Returns(new Entity("new_role", role)
        {
            ["new_tenantid"] = new EntityReference("account", scenario == "other-church" ? Guid.NewGuid() : church),
            ["new_isadmin"] = new OptionSetValue(100000000),
            ["statecode"] = new OptionSetValue(0)
        });
        sdk.Setup(x => x.Execute(It.IsAny<RetrieveEntityRequest>()))
            .Returns<OrganizationRequest>(request => Metadata(Assert.IsType<RetrieveEntityRequest>(request).LogicalName));
        sdk.Setup(x => x.RetrieveMultiple(It.IsAny<QueryExpression>())).Returns<QueryBase>(request =>
        {
            var query = Assert.IsType<QueryExpression>(request);
            if (query.EntityName == "new_tenantsetting")
            {
                var key = Assert.IsType<string>(Assert.Single(query.Criteria.Conditions.Single(x => x.AttributeName == "new_settingkey").Values));
                if (key == D365RoleAssignmentStore.RevisionKey)
                    return new EntityCollection();
                Assert.Equal(syncKey, key);
                Assert.Equal(church, Assert.Single(query.Criteria.Conditions.Single(x => x.AttributeName == "new_tenantid").Values));
                return new EntityCollection(scenario is "reactivate" or "foreign-intent" or "wrong-intent-contact" or "wrong-intent-version" ? [new Entity("new_tenantsetting", syncId)
                {
                    RowVersion = "17",
                    ["new_tenantid"] = new EntityReference("account", scenario == "foreign-intent" ? Guid.NewGuid() : church),
                    ["new_settingkey"] = syncKey,
                    ["new_settingversion"] = 2,
                    ["new_value"] = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        version = scenario == "wrong-intent-version" ? 3 : 2,
                        value = new { contactId = scenario == "wrong-intent-contact" ? Guid.NewGuid() : member, eventId = Guid.NewGuid() }
                    })
                }] : []);
            }
            Assert.Equal("new_roleassignment", query.EntityName);
            Assert.Equal(member, Assert.Single(query.Criteria.Conditions.Single(x => x.AttributeName == "new_contactid").Values));
            Assert.Equal(role, Assert.Single(query.Criteria.Conditions.Single(x => x.AttributeName == "new_roleid").Values));
            return new EntityCollection(scenario switch
            {
                "reactivate" or "inactive" => [Row(1)],
                "replay" => [Row(0)],
                "duplicate" => [Row(0), Row(0)],
                _ => []
            });
        });
        sdk.Setup(x => x.Execute(It.IsAny<ExecuteTransactionRequest>())).Returns<OrganizationRequest>(request =>
        {
            var transaction = Assert.IsType<ExecuteTransactionRequest>(request);
            Assert.Equal(4, transaction.Requests.Count);
            var revision = Assert.IsType<CreateRequest>(transaction.Requests[0]).Target;
            Assert.Equal(D365RoleAssignmentStore.RevisionKey, revision.GetAttributeValue<string>("new_settingkey"));
            if (reactivate)
            {
                var update = Assert.IsType<UpdateRequest>(transaction.Requests[1]);
                Assert.Equal(assignment, update.Target.Id);
                Assert.Equal("42", update.Target.RowVersion);
                Assert.Equal(0, update.Target.GetAttributeValue<OptionSetValue>("statecode").Value);
                Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
                submittedId = update.Target.Id;
            }
            else
            {
                var created = Assert.IsType<CreateRequest>(transaction.Requests[1]).Target;
                Assert.Equal(member, created.GetAttributeValue<EntityReference>("new_contactid").Id);
                Assert.Equal(role, created.GetAttributeValue<EntityReference>("new_roleid").Id);
                Assert.NotEqual(Guid.Empty, created.Id);
                submittedId = created.Id;
            }
            var audit = Assert.IsType<CreateRequest>(transaction.Requests[2]).Target;
            Assert.Equal(eventId.ToString("D"), audit.GetAttributeValue<string>("new_eventid"));
            Assert.Equal(submittedId.ToString("D"), audit.GetAttributeValue<string>("new_recordid"));
            Assert.Equal("0", audit.GetAttributeValue<string>("new_after"));
            Entity sync;
            if (reactivate)
            {
                var update = Assert.IsType<UpdateRequest>(transaction.Requests[3]);
                Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
                sync = update.Target;
                Assert.Equal(syncId, sync.Id);
                Assert.Equal("17", sync.RowVersion);
                Assert.Equal(0, sync.GetAttributeValue<OptionSetValue>("statecode").Value);
                Assert.Equal(-1, sync.GetAttributeValue<OptionSetValue>("statuscode").Value);
                Assert.Equal(4, sync.Attributes.Count);
            }
            else
            {
                sync = Assert.IsType<CreateRequest>(transaction.Requests[3]).Target;
                Assert.Equal(church, sync.GetAttributeValue<EntityReference>("new_tenantid").Id);
                Assert.Equal(syncKey, sync.GetAttributeValue<string>("new_settingkey"));
            }
            Assert.Equal("new_tenantsetting", sync.LogicalName);
            Assert.Equal(reactivate ? 3 : 1, sync.GetAttributeValue<int>("new_settingversion"));
            using var intent = System.Text.Json.JsonDocument.Parse(sync.GetAttributeValue<string>("new_value"));
            var value = intent.RootElement.GetProperty("value");
            Assert.Equal(eventId, value.GetProperty("eventId").GetGuid());
            Assert.Equal(member, value.GetProperty("contactId").GetGuid());
            return new ExecuteTransactionResponse();
        });

        (Guid AssignmentId, bool NeedsMenuSync) Run() => D365RoleAssignmentStore.Grant(sdk.Object, organization, actor, member, role, reactivate,
            eventId, DateTimeOffset.UtcNow, default);
        if (scenario is "create" or "reactivate")
        {
            var actual = Run();
            Assert.Equal((submittedId, true), actual);
        }
        else if (scenario == "replay")
            Assert.Equal((assignment, false), Run());
        else if (scenario == "other-church")
            Assert.Throws<TenantSettingsPermissionDeniedException>(() => Run());
        else if (scenario is "duplicate" or "foreign-intent" or "wrong-intent-contact" or "wrong-intent-version")
            Assert.Throws<InvalidOperationException>(() => Run());
        else
            Assert.Throws<TenantSettingVersionConflictException>(() => Run());
        sdk.Verify(x => x.Execute(It.IsAny<ExecuteTransactionRequest>()),
            scenario is "create" or "reactivate" ? Times.Once() : Times.Never());

        Entity Row(int state) => new("new_roleassignment", assignment)
        {
            RowVersion = "42",
            ["new_contactid"] = new EntityReference("contact", member),
            ["new_roleid"] = new EntityReference("new_role", role),
            ["statecode"] = new OptionSetValue(state)
        };
    }

    /// <summary>只供合成 SDK 使用，模擬既有的三個索引鍵與資料列版本能力。</summary>
    private static RetrieveEntityResponse Metadata(string entity)
    {
        var key = entity switch
        {
            "new_tenantsetting" => new EntityKeyMetadata { LogicalName = "new_ak_tenantsetting", KeyAttributes = ["new_tenantid", "new_settingkey"] },
            "new_auditentry" => new EntityKeyMetadata { LogicalName = "new_ak_auditevent", KeyAttributes = ["new_tenantid", "new_eventid"] },
            "new_roleassignment" => new EntityKeyMetadata { LogicalName = "new_ak_roleassignment", KeyAttributes = ["new_contactid", "new_roleid"] },
            _ => throw new InvalidOperationException("Unexpected synthetic metadata request.")
        };
        typeof(EntityKeyMetadata).GetProperty(nameof(EntityKeyMetadata.EntityKeyIndexStatus))!.SetValue(key, EntityKeyIndexStatus.Active);
        var metadata = new EntityMetadata { LogicalName = entity };
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Keys))!.SetValue(metadata, new[] { key });
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.IsOptimisticConcurrencyEnabled))!.SetValue(metadata, true);
        return new RetrieveEntityResponse { Results = new ParameterCollection { ["EntityMetadata"] = metadata } };
    }
}
