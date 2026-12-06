/*
檔案整體說明
目的與定位：驗證 G1-9 的公告管理服務在單次固定組織租約內執行草稿、發布及下架交易。
主要功能與流程：以嚴格合成 F8、SDK、時間與公告版本，覆蓋範圍拒絕、兩種狀態更新、過期、列版本衝突、
回覆遺失後同事件續查、異操作者稽核、管理清單的正式版本與小組範圍。驗證原版更新或首次草稿建立與單筆稽核同提交。模擬草稿或稽核缺一、異教會及異內容，拒絕再次提交。
使用邊界與維護：合成 SDK 及資料只活本案例，沒有外部登入、D365、SQL 或 LINE；每條已借租約
均驗證歸還，未授權從未借出。配發、正式交易並行與站內角色權限另依實機驗收。
*/
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Access;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd.Core.Bulletin;
using SpeechMessageProducts.GoodShepherd2.Web.Bulletin;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Bulletin;

/// <summary>鎖定公告的教會級授權、列版本、前後值稽核與權威作業續查。</summary>
public sealed class BulletinAdministrationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 16, 0, 0, TimeSpan.Zero);

    /// <summary>權威依據不足不提交，發布或下架只提交同教會公告與一份稽核，成功重送只讀回。</summary>
    [Theory]
    [InlineData("publish")]
    [InlineData("withdraw")]
    [InlineData("other-scope")]
    [InlineData("other-church")]
    [InlineData("stale-version")]
    [InlineData("expired")]
    [InlineData("replay-after-commit")]
    [InlineData("lost-reply")]
    [InlineData("other-actor-receipt")]
    [InlineData("already-published-other-event")]
    public async Task ChangeStatus_UsesTenantAuthorizationAndOriginalEvent(string scenario)
    {
        var organization = Guid.NewGuid();
        var church = Guid.NewGuid();
        var person = Guid.NewGuid();
        var id = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var previousPublication = Now.AddDays(-1).UtcDateTime;
        var withdraw = scenario == "withdraw";
        var existingPublished = withdraw || scenario is "replay-after-commit" or "other-actor-receipt" or "already-published-other-event";
        var actor = new LiffActor(person, church, ["admin"]);
        var access = new Mock<IAccessPolicy>(MockBehavior.Strict);
        access.Setup(x => x.AuthorizeAsync(new Actor(person, church, "GoodShepherd2"), "new_bulletin",
           AccessOperation.Update, new DataScope(church, null, null), default))
            .ReturnsAsync(new AccessDecision(true, scenario == "other-scope" ? ScopeLevel.Group : ScopeLevel.Tenant, "offline"));

        var sdk = SetupChurchSdk(organization, church, person);

        var row = new Entity("new_bulletin", id)
        {
            RowVersion = existingPublished ? "8" : "7",
            ["new_tenantid"] = new EntityReference("account", scenario == "other-church" ? Guid.NewGuid() : church),
            ["statecode"] = new OptionSetValue(0),
            ["new_name"] = "合成公告",
            ["new_bulletinstatus"] = new OptionSetValue((int)(existingPublished ? BulletinStatus.Published : BulletinStatus.Draft)),
            ["new_audience"] = new OptionSetValue((int)BulletinAudience.Everyone)
        };
        if (existingPublished)
            row["new_publishon"] = previousPublication;
        if (scenario == "expired")
            row["new_expireson"] = Now.UtcDateTime.AddSeconds(-1);
        var committed = scenario is "replay-after-commit" or "other-actor-receipt";
        var receipt = new Entity("new_auditentry", Guid.NewGuid())
        {
            ["new_tenantid"] = new EntityReference("account", church),
            ["new_actorcontactid"] = new EntityReference("contact", scenario == "other-actor-receipt" ? Guid.NewGuid() : person),
            ["new_entity"] = "new_bulletin", ["new_field"] = "new_bulletinstatus",
            ["new_eventid"] = operation.ToString("D"), ["new_recordid"] = id.ToString("D"),
            ["new_before"] = "100000000", ["new_after"] = "100000001", ["new_at"] = previousPublication
        };
        sdk.Setup(x => x.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(request =>
        {
            var query = Assert.IsType<QueryExpression>(request);
            Assert.Contains(query.Criteria.Conditions, condition => condition.AttributeName == "new_tenantid" &&
                condition.Operator == ConditionOperator.Equal && Equals(condition.Values[0], church));
            if (query.EntityName == "new_auditentry")
            {
                Assert.Contains(query.Criteria.Conditions, condition => condition.AttributeName == "new_eventid" &&
                    Equals(condition.Values[0], operation.ToString("D")));
                return new EntityCollection(committed ? [receipt] : []);
            }

            Assert.Equal("new_bulletin", query.EntityName);
            Assert.Contains(query.Criteria.Conditions, condition => condition.AttributeName == "new_bulletinid" &&
                Equals(condition.Values[0], id));
            Assert.DoesNotContain("new_body", query.ColumnSet.Columns);
            return new EntityCollection([row]);
        });
        var calls = 0;
        var status = withdraw ? BulletinStatus.Withdrawn : BulletinStatus.Published;
        sdk.Setup(x => x.Execute(It.IsAny<ExecuteTransactionRequest>())).Returns<OrganizationRequest>(candidate =>
        {
            calls++;
            var request = Assert.IsType<ExecuteTransactionRequest>(candidate);
            Assert.Collection(request.Requests, part =>
            {
                var update = Assert.IsType<UpdateRequest>(part);
                Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
                Assert.Equal(id, update.Target.Id);
                Assert.Equal(row.RowVersion, update.Target.RowVersion);
                Assert.Equal((int)status, update.Target.GetAttributeValue<OptionSetValue>("new_bulletinstatus").Value);
                if (withdraw)
                    Assert.False(update.Target.Contains("new_publishon"));
                else
                    Assert.Equal(Now.UtcDateTime, update.Target.GetAttributeValue<DateTime>("new_publishon"));
            }, part =>
            {
                var audit = Assert.IsType<CreateRequest>(part).Target;
                Assert.Equal("new_auditentry", audit.LogicalName);
                Assert.Equal(operation.ToString("D"), audit.GetAttributeValue<string>("new_eventid"));
                Assert.Equal(id.ToString("D"), audit.GetAttributeValue<string>("new_recordid"));
                Assert.Equal(person, audit.GetAttributeValue<EntityReference>("new_actorcontactid").Id);
                Assert.Equal(church, audit.GetAttributeValue<EntityReference>("new_tenantid").Id);
                Assert.Equal(withdraw ? "100000001" : "100000000", audit.GetAttributeValue<string>("new_before"));
                Assert.Equal(withdraw ? "100000002" : "100000001", audit.GetAttributeValue<string>("new_after"));
            });
            if (scenario == "lost-reply")
            {
                row.RowVersion = "8";
                row["new_bulletinstatus"] = new OptionSetValue((int)BulletinStatus.Published);
                row["new_publishon"] = Now.UtcDateTime;
                receipt["new_at"] = Now.UtcDateTime;
                committed = true;
                throw new TimeoutException("合成交易已提交，回覆遺失。");
            }
            return new ExecuteTransactionResponse();
        });

        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(x => x.Service).Returns(sdk.Object);
        lease.Setup(x => x.MarkFaulted());
        lease.Setup(x => x.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(x => x.Acquire(default)).Returns(lease.Object);
        var administration = new BulletinAdministration(access.Object, manager.Object, new FixedClock(), organization);
        var version = scenario switch { "stale-version" => "6", "replay-after-commit" => "7", _ => row.RowVersion };
        var write = () => administration.ChangeStatusAsync(actor, id, operation, status, version, default);

        if (scenario == "lost-reply")
            await Assert.ThrowsAsync<TimeoutException>(write);

        if (scenario is "publish" or "withdraw" or "replay-after-commit" or "lost-reply")
        {
            var result = await write();
            Assert.Equal(status, result.Status);
            Assert.Equal(id, result.Id);
            Assert.Equal(existingPublished ? previousPublication : Now.UtcDateTime, result.PublishedAt?.UtcDateTime);
        }
        else if (scenario == "other-scope")
            await Assert.ThrowsAsync<UnauthorizedAccessException>(write);
        else
            await Assert.ThrowsAnyAsync<InvalidOperationException>(write);

        Assert.Equal(scenario is "publish" or "withdraw" or "lost-reply" ? 1 : 0, calls);
        var borrows = scenario switch { "other-scope" => 0, "lost-reply" => 2, _ => 1 };
        manager.Verify(x => x.Acquire(default), Times.Exactly(borrows));
        lease.Verify(x => x.Dispose(), Times.Exactly(borrows));
    }

    /// <summary>合成 SDK 交易同時保存草稿與原事件。注入回覆遺失、孤立列、異操作者及不同內容，核對續查只保留一筆並排空租約。</summary>
    [Theory]
    [InlineData("create")]
    [InlineData("lost-reply")]
    [InlineData("duplicate-audit")]
    [InlineData("already-published")]
    [InlineData("missing-audit")]
    [InlineData("missing-draft")]
    [InlineData("different-body")]
    [InlineData("different-actor")]
    [InlineData("different-church")]
    [InlineData("different-group-church")]
    [InlineData("tenant-create-required")]
    public async Task CreateDraft_UsesOriginalTransactionAndRejectsConflictingReceipts(string scenario)
    {
        var organization = Guid.NewGuid();
        var church = Guid.NewGuid();
        var person = Guid.NewGuid();
        var group = Guid.NewGuid();
        var node = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var actor = new LiffActor(person, church, ["admin"]);
        const string title = "合成公告";
        const string body = "測試草稿\n保留換行";
        var expiry = Now.AddDays(1);
        var expected = BulletinService.PrepareDraft(church, operation, title, body, BulletinAudience.Group, new BulletinGroup(church, group));
        var access = new Mock<IAccessPolicy>(MockBehavior.Strict);
        access.Setup(x => x.AuthorizeAsync(new Actor(person, church, "GoodShepherd2"), "new_bulletin",
            AccessOperation.Create, new DataScope(church, null, null), default))
            .ReturnsAsync(new AccessDecision(true, scenario == "tenant-create-required" ? ScopeLevel.Group : ScopeLevel.Tenant, "offline"));
        var sdk = SetupChurchSdk(organization, church, person);
        sdk.Setup(x => x.Retrieve("list", group, It.IsAny<ColumnSet>())).Returns(new Entity("list", group)
        {
            ["statecode"] = new OptionSetValue(0), ["new_pastoralnodeid"] = new EntityReference("new_pastoralnode", node)
        });
        sdk.Setup(x => x.Retrieve("new_pastoralnode", node, It.IsAny<ColumnSet>())).Returns(new Entity("new_pastoralnode", node)
        {
            ["statecode"] = new OptionSetValue(0), ["new_isactive"] = new OptionSetValue(100000001),
            ["new_tenantid"] = new EntityReference("account", scenario == "different-group-church" ? Guid.NewGuid() : church)
        });

        Entity? draft = null;
        Entity? audit = null;
        var duplicateAudit = false;
        sdk.Setup(x => x.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(request =>
        {
            var query = Assert.IsType<QueryExpression>(request);
            Assert.Equal(2, query.TopCount);
            Assert.Contains(query.Criteria.Conditions, condition => condition.AttributeName == "new_tenantid" &&
                condition.Operator == ConditionOperator.Equal && Equals(condition.Values[0], church));
            if (query.EntityName == "new_auditentry")
            {
                Assert.Contains(query.Criteria.Conditions, condition => condition.AttributeName == "new_eventid" &&
                    Equals(condition.Values[0], operation.ToString("D")));
                return new EntityCollection(audit is null ? [] : duplicateAudit ? [audit, audit] : [audit]);
            }

            Assert.Equal("new_bulletin", query.EntityName);
            Assert.Contains(query.Criteria.Conditions, condition => condition.AttributeName == "new_code" &&
                Equals(condition.Values[0], expected.Code));
            return new EntityCollection(draft is null ? [] : [draft]);
        });

        var writes = 0;
        sdk.Setup(x => x.Execute(It.IsAny<ExecuteTransactionRequest>())).Returns<OrganizationRequest>(candidate =>
        {
            writes++;
            var request = Assert.IsType<ExecuteTransactionRequest>(candidate);
            Assert.Collection(request.Requests, part =>
            {
                draft = Assert.IsType<CreateRequest>(part).Target;
                Assert.Equal("new_bulletin", draft.LogicalName);
                Assert.NotEqual(Guid.Empty, draft.Id);
                Assert.Equal(church, draft.GetAttributeValue<EntityReference>("new_tenantid").Id);
                Assert.Equal(expected.Code, draft.GetAttributeValue<string>("new_code"));
                Assert.Equal(title, draft.GetAttributeValue<string>("new_name"));
                Assert.Equal(body, draft.GetAttributeValue<string>("new_body"));
                Assert.Equal(group, draft.GetAttributeValue<EntityReference>("new_audiencelistid").Id);
                Assert.Equal((int)BulletinStatus.Draft, draft.GetAttributeValue<OptionSetValue>("new_bulletinstatus").Value);
                Assert.False(draft.Contains("new_publishon"));
                Assert.Equal(expiry.UtcDateTime, draft.GetAttributeValue<DateTime>("new_expireson"));
                draft["statecode"] = new OptionSetValue(0);
            }, part =>
            {
                audit = Assert.IsType<CreateRequest>(part).Target;
                Assert.Equal("new_auditentry", audit.LogicalName);
                Assert.Equal(church, audit.GetAttributeValue<EntityReference>("new_tenantid").Id);
                Assert.Equal(person, audit.GetAttributeValue<EntityReference>("new_actorcontactid").Id);
                Assert.Equal(operation.ToString("D"), audit.GetAttributeValue<string>("new_eventid"));
                Assert.Equal(draft!.Id.ToString("D"), audit.GetAttributeValue<string>("new_recordid"));
                Assert.Null(audit.GetAttributeValue<string>("new_before"));
                Assert.Equal("100000000", audit.GetAttributeValue<string>("new_after"));
                Assert.DoesNotContain(audit.Attributes.Values, value => Equals(value, title) || Equals(value, body));
                audit.Id = Guid.NewGuid();
            });
            if (scenario == "lost-reply")
                throw new TimeoutException("合成交易已提交，回覆遺失。");
            return new ExecuteTransactionResponse();
        });

        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(x => x.Service).Returns(sdk.Object);
        lease.Setup(x => x.MarkFaulted());
        lease.Setup(x => x.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(x => x.Acquire(default)).Returns(lease.Object);
        var administration = new BulletinAdministration(access.Object, manager.Object, new FixedClock(), organization);
        var create = () => administration.CreateDraftAsync(actor, operation, "  " + title + "  ", body, BulletinAudience.Group, group, default, expiry.AddMilliseconds(120));

        if (scenario == "tenant-create-required")
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(create);
            manager.Verify(x => x.Acquire(default), Times.Never);
            Assert.Equal(0, writes);
            return;
        }

        if (scenario == "different-group-church")
        {
            await Assert.ThrowsAsync<BulletinWriteConflictException>(create);
            lease.Verify(x => x.Dispose(), Times.Once);
            Assert.Equal(0, writes);
            return;
        }

        if (scenario == "lost-reply")
            await Assert.ThrowsAsync<TimeoutException>(create);
        else
        {
            var created = await create();
            Assert.Equal(draft!.Id, created.Id);
        }

        switch (scenario)
        {
            case "duplicate-audit": duplicateAudit = true; break;
            case "already-published":
                draft!["new_bulletinstatus"] = new OptionSetValue((int)BulletinStatus.Published);
                draft["new_publishon"] = Now.UtcDateTime.AddMinutes(1);
                break;
            case "missing-audit": audit = null; break;
            case "missing-draft": draft = null; break;
            case "different-body": draft!["new_body"] = "變更內容"; break;
            case "different-actor": audit!["new_actorcontactid"] = new EntityReference("contact", Guid.NewGuid()); break;
            case "different-church": draft!["new_tenantid"] = new EntityReference("account", Guid.NewGuid()); break;
        }

        if (scenario is "create" or "lost-reply" or "already-published")
        {
            var result = await create();
            Assert.Equal(draft!.Id, result.Id);
            Assert.Equal(title, result.Title);
            Assert.Equal(scenario == "already-published" ? BulletinStatus.Published : BulletinStatus.Draft, result.Status);
            Assert.Equal(group, result.GroupId);
            Assert.Equal(expiry, result.ExpiresAt);
        }
        else
            await Assert.ThrowsAsync<InvalidOperationException>(create);

        Assert.Equal(1, writes);
        lease.Verify(x => x.Dispose(), Times.Exactly(2));
    }

    /// <summary>驗證列表教會級授權、查詢範圍、正式列版本與整頁身份唯一性。資料錯配或重複時不交付部分結果。</summary>
    [Theory]
    [InlineData("same-name")]
    [InlineData("other-church")]
    [InlineData("duplicate")]
    [InlineData("conflicting-version")]
    [InlineData("no-tenant-read")]
    [InlineData("next-page")]
    [InlineData("transferred")]
    [InlineData("group-options")]
    [InlineData("other-group-church")]
    public async Task ManagementDirectory_UsesCurrentChurchAndUniqueOfficialRows(string scenario)
    {
        var organization = Guid.NewGuid();
        var church = Guid.NewGuid();
        var person = Guid.NewGuid();
        var isGroup = scenario is "group-options" or "other-group-church";
        var actor = new LiffActor(person, church, []);
        var access = new Mock<IAccessPolicy>(MockBehavior.Strict);
        access.Setup(x => x.AuthorizeAsync(new Actor(person, church, "GoodShepherd2"), "new_bulletin",
                isGroup ? AccessOperation.Create : AccessOperation.Read, new DataScope(church, null, null), default))
            .ReturnsAsync(new AccessDecision(true, scenario == "no-tenant-read" ? ScopeLevel.Group : ScopeLevel.Tenant, "offline"));
        var sdk = SetupChurchSdk(organization, church, person);
        if (scenario == "transferred")
        {
            sdk.SetupSequence(x => x.Retrieve("contact", person, It.IsAny<ColumnSet>()))
                .Returns(new Entity("contact", person)
                {
                    ["statecode"] = new OptionSetValue(0), ["parentcustomerid"] = new EntityReference("account", church)
                })
                .Returns(new Entity("contact", person)
                {
                    ["statecode"] = new OptionSetValue(0), ["parentcustomerid"] = new EntityReference("account", Guid.NewGuid())
                });
        }
        var first = Guid.NewGuid();
        var second = scenario == "duplicate" ? first : Guid.NewGuid();
        var node = Guid.NewGuid();
        sdk.Setup(x => x.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(candidate =>
        {
            var query = Assert.IsType<QueryExpression>(candidate);
            Assert.Equal(2, query.PageInfo.PageNumber);
            Assert.Equal(50, query.PageInfo.Count);
            Assert.False(query.ColumnSet.AllColumns);
            if (isGroup)
            {
                Assert.Equal("list", query.EntityName);
                var link = Assert.Single(query.LinkEntities);
                Assert.Equal("new_pastoralnode", link.LinkToEntityName);
                Assert.Contains(link.LinkCriteria.Conditions, condition => condition.AttributeName == "new_tenantid" &&
                    Equals(condition.Values[0], church));
                var group = new Entity("list", first)
                {
                    ["listname"] = "同名小組", ["statecode"] = new OptionSetValue(0),
                    ["new_pastoralnodeid"] = new EntityReference("new_pastoralnode", node),
                    ["node.new_pastoralnodeid"] = new AliasedValue("new_pastoralnode", "new_pastoralnodeid", node),
                    ["node.new_tenantid"] = new AliasedValue("new_pastoralnode", "new_tenantid",
                        new EntityReference("account", scenario == "other-group-church" ? Guid.NewGuid() : church)),
                    ["node.statecode"] = new AliasedValue("new_pastoralnode", "statecode", new OptionSetValue(0)),
                    ["node.new_isactive"] = new AliasedValue("new_pastoralnode", "new_isactive", new OptionSetValue(100000001))
                };
                return new EntityCollection([group]);
            }

            Assert.Equal("new_bulletin", query.EntityName);
            Assert.DoesNotContain("new_body", query.ColumnSet.Columns);
            Assert.Contains(query.Criteria.Conditions, condition => condition.AttributeName == "new_tenantid" &&
                Equals(condition.Values[0], church));
            Assert.Collection(query.Orders, order => Assert.Equal("createdon", order.AttributeName),
                order => Assert.Equal("new_bulletinid", order.AttributeName));
            var otherChurch = scenario == "other-church" ? Guid.NewGuid() : church;
            return new EntityCollection([Announcement(first, church, 713, null),
                Announcement(second, otherChurch, 714, scenario == "conflicting-version" ? "715" : "714")])
            { MoreRecords = scenario == "next-page" };
        });
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(x => x.Service).Returns(sdk.Object);
        lease.Setup(x => x.MarkFaulted());
        lease.Setup(x => x.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(x => x.Acquire(default)).Returns(lease.Object);
        var administration = new BulletinAdministration(access.Object, manager.Object, new FixedClock(), organization);

        if (scenario == "no-tenant-read")
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => administration.ReadDirectoryAsync(actor, 2, default));
        else if (scenario is "same-name" or "next-page")
        {
            var page = await administration.ReadDirectoryAsync(actor, 2, default);
            Assert.Equal(scenario == "next-page", page.HasMore);
            Assert.Collection(page.Items, item =>
            {
                Assert.Equal(first, item.Id);
                Assert.Equal("713", item.Version);
            }, item =>
            {
                Assert.Equal(second, item.Id);
                Assert.Equal("714", item.Version);
            });
        }
        else if (scenario == "group-options")
        {
            var page = await administration.ReadGroupOptionsAsync(actor, 2, default);
            Assert.Equal(first, Assert.Single(page.Items).Id);
        }
        else if (scenario == "other-group-church")
            await Assert.ThrowsAsync<InvalidOperationException>(() => administration.ReadGroupOptionsAsync(actor, 2, default));
        else
            await Assert.ThrowsAsync<InvalidOperationException>(() => administration.ReadDirectoryAsync(actor, 2, default));

        var leases = scenario == "no-tenant-read" ? 0 : 1;
        manager.Verify(x => x.Acquire(default), Times.Exactly(leases));
        lease.Verify(x => x.Dispose(), Times.Exactly(leases));
        sdk.Verify(x => x.Execute(It.IsAny<ExecuteTransactionRequest>()), Times.Never);
    }

    /// <summary>建立同名不同正式識別的合成草稿，供驗證版本取得及不同教會不混入。</summary>
    private static Entity Announcement(Guid id, Guid church, long version, string? rowVersion) => new("new_bulletin", id)
    {
        RowVersion = rowVersion,
        ["new_name"] = "同名公告", ["new_tenantid"] = new EntityReference("account", church),
        ["statecode"] = new OptionSetValue(0), ["versionnumber"] = version,
        ["new_bulletinstatus"] = new OptionSetValue((int)BulletinStatus.Draft),
        ["new_audience"] = new OptionSetValue((int)BulletinAudience.Everyone)
    };

    /// <summary>組合固定測試組織、有效會友及已發布鍵。呼叫端持有 mock，無真實 SDK 或連線資源。</summary>
    private static Mock<IOrganizationService> SetupChurchSdk(Guid organization, Guid church, Guid person)
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(x => x.Execute(It.IsAny<WhoAmIRequest>())).Returns(new WhoAmIResponse
        {
            Results = new ParameterCollection
            {
                ["OrganizationId"] = organization, ["UserId"] = Guid.NewGuid(), ["BusinessUnitId"] = Guid.NewGuid()
            }
        });
        sdk.Setup(x => x.Retrieve("contact", person, It.IsAny<ColumnSet>())).Returns(new Entity("contact", person)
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

    /// <summary>模擬已發布鍵與列版本能力，供正式掛接的 metadata 驗證讀取。</summary>
    private static RetrieveEntityResponse Metadata(string logicalName)
    {
        var bulletin = logicalName == "new_bulletin";
        var key = new EntityKeyMetadata
        {
            LogicalName = bulletin ? "new_ak_bulletin" : "new_ak_auditevent",
            KeyAttributes = ["new_tenantid", bulletin ? "new_code" : "new_eventid"]
        };
        typeof(EntityKeyMetadata).GetProperty(nameof(EntityKeyMetadata.EntityKeyIndexStatus))!.SetValue(key, EntityKeyIndexStatus.Active);
        var metadata = new EntityMetadata { LogicalName = logicalName };
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.IsOptimisticConcurrencyEnabled))!.SetValue(metadata, true);
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Keys))!.SetValue(metadata, new[] { key });
        return new RetrieveEntityResponse { Results = new ParameterCollection { ["EntityMetadata"] = metadata } };
    }

    /// <summary>測試擁有的固定 UTC 時刻，沒有計時器或工作。</summary>
    private sealed class FixedClock : TimeProvider
    {
        /// <summary>以已知值驗證首次發布及下架保留時間。</summary>
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
