/*
 * 檔案整體說明
 * 目的與定位：用合成 Dataverse 列驗 G1-5 的管理員綁定讀回，保護受限實機入口的判定條件。
 * 主要流程：提供本輪教會、配發、邀請、Contact 及 F8 角色，逐案注入不同 Channel、原事件不符、
 * 同一 Channel 的異教會邀請、由不同 Contact 兌換、舊兌換、重複 Contact 或角色停用；已發布中繼資料另驗綁定欄長度與稽核。
 * 每個案例只有當次的記憶體資料與嚴格 SDK 替身，另注入原事件稽核缺失、錯配與重複，並驗證原回覆遺失後的唯讀續查。
 * 使用邊界與維護：不連測試組織、不寫入資料、不啟動工作。接受案例必須通過完整關聯；
 * 拒絕案例不將既有或其他教會的資料發布為本輪證據。查詢紀錄只在個別測試存活。
 */
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>保護原兌換事件、正式教會、現有配發、唯一 Contact 和有效管理員指派的關聯。</summary>
public sealed class AdminBindingReadbackTests
{
    /// <summary>只允許本輪管理員兌換、同一 Contact 的唯一有效角色及原事件稽核。模擬錯配、重複及回覆遺失，並以同一輪主鍵續查。</summary>
    [Theory]
    [InlineData("matching", true)]
    [InlineData("old-redemption", false)]
    [InlineData("wrong-invite-channel", false)]
    [InlineData("foreign-invite-on-same-channel", false)]
    [InlineData("invite-used-by-another-contact", false)]
    [InlineData("wrong-event", false)]
    [InlineData("wrong-subject", false)]
    [InlineData("wrong-slot-owner", false)]
    [InlineData("wrong-contact-tenant", false)]
    [InlineData("wrong-contact-line-id", false)]
    [InlineData("duplicate-legacy-contact", false)]
    [InlineData("paged-contact-results", false)]
    [InlineData("wrong-role-tenant", false)]
    [InlineData("disabled-role", false)]
    [InlineData("old-assignment", false)]
    [InlineData("duplicate-assignment", false)]
    [InlineData("missing-audit", false)]
    [InlineData("wrong-audit-event", false)]
    [InlineData("wrong-audit-tenant", false)]
    [InlineData("wrong-audit-entity", false)]
    [InlineData("wrong-audit-invite", false)]
    [InlineData("old-audit", false)]
    [InlineData("duplicate-audit", false)]
    [InlineData("paged-audit-results", false)]
    [InlineData("lost-response-replay", true)]
    public void AdminBindingReadback_RequiresSameRoundRedeemedInvitationAndRole(string fault, bool expected)
    {
        const string line = "U0123456789abcdef0123456789abcdef";
        const string binding = "cba33fc148696b94778250ecc69eeeb2c4ebf954e12a4b75bb4cb69354f96c88";
        const string digest = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        var church = Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa");
        var otherChurch = Guid.NewGuid();
        var channel = Guid.NewGuid();
        var slot = Guid.NewGuid();
        var invite = Guid.NewGuid();
        var contact = Guid.NewGuid();
        var role = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var auditId = Guid.NewGuid();
        var start = new DateTime(2026, 12, 5, 0, 0, 0, DateTimeKind.Utc);
        var used = start.AddSeconds(2);
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);

        ArrangeRow(sdk, new Entity("account", church)
        {
            ["new_tenantcode"] = "g103", ["new_product"] = "GoodShepherd2",
            ["new_istenant"] = new OptionSetValue(100000001), ["new_istesttenant"] = new OptionSetValue(100000001),
            ["statecode"] = new OptionSetValue(0), ["new_channelslot"] = new EntityReference("new_channelslot", slot)
        });
        ArrangeRow(sdk, new Entity("new_memberinvite", invite)
        {
            ["new_tenantid"] = new EntityReference("account", fault == "foreign-invite-on-same-channel" ? otherChurch : church), ["new_purpose"] = new OptionSetValue(100000000),
            ["new_channelid"] = new EntityReference("new_linechannel", fault == "wrong-invite-channel" ? Guid.NewGuid() : channel),
            ["new_usedbycontactid"] = new EntityReference("contact", fault == "invite-used-by-another-contact" ? Guid.NewGuid() : contact),
            ["new_usedon"] = fault == "old-redemption" ? start.AddSeconds(-1) : used,
            ["new_expireson"] = start.AddDays(1),
            ["new_redeemoperationid"] = (fault == "wrong-event" ? Guid.NewGuid() : operation).ToString("D"),
            ["new_redeemersubjectdigest"] = fault == "wrong-subject" ? new string('a', 64) : digest
        });
        ArrangeRow(sdk, new Entity("new_channelslot", slot)
        {
            ["new_tenant"] = new EntityReference("account", fault == "wrong-slot-owner" ? Guid.NewGuid() : church),
            ["new_channel"] = new EntityReference("new_linechannel", channel),
            ["new_slotstatus"] = new OptionSetValue(100000001), ["statecode"] = new OptionSetValue(0)
        });
        ArrangeRow(sdk, new Entity("new_linechannel", channel)
        {
            ["new_product"] = "GoodShepherd2", ["new_channeltype"] = new OptionSetValue(100000001),
            ["new_channelstatus"] = new OptionSetValue(100000001), ["statecode"] = new OptionSetValue(0)
        });
        ArrangeRow(sdk, new Entity("contact", contact)
        {
            ["new_gs2linebindingkey"] = binding,
            ["parentcustomerid"] = new EntityReference("account", fault == "wrong-contact-tenant" ? Guid.NewGuid() : church),
            ["new_lineid"] = fault == "wrong-contact-line-id" ? "U00000000000000000000000000000000" : line,
            ["statecode"] = new OptionSetValue(0)
        });
        ArrangeUnique(sdk, "contact", fault == "duplicate-legacy-contact" || fault == "paged-contact-results",
            fault == "paged-contact-results", new Entity("contact", contact), ("parentcustomerid", church), ("new_lineid", line));
        ArrangeUnique(sdk, "new_role", false, false, new Entity("new_role", role)
        {
            ["new_tenantid"] = new EntityReference("account", fault == "wrong-role-tenant" ? Guid.NewGuid() : church),
            ["new_code"] = "admin", ["new_isadmin"] = new OptionSetValue(100000001),
            ["statecode"] = new OptionSetValue(fault == "disabled-role" ? 1 : 0)
        }, ("new_tenantid", church), ("new_code", "admin"));
        ArrangeUnique(sdk, "new_roleassignment", fault == "duplicate-assignment", false,
            new Entity("new_roleassignment", Guid.NewGuid())
            {
                ["new_contactid"] = new EntityReference("contact", contact), ["new_roleid"] = new EntityReference("new_role", role),
                ["statecode"] = new OptionSetValue(0), ["createdon"] = fault == "old-assignment" ? start.AddSeconds(-1) : used
            }, ("new_contactid", contact), ("new_roleid", role));

        var audit = new Entity("new_auditentry", auditId)
        {
            ["new_tenantid"] = new EntityReference("account", fault == "wrong-audit-tenant" ? Guid.NewGuid() : church),
            ["new_eventid"] = (fault == "wrong-audit-event" ? Guid.NewGuid() : operation).ToString("D"),
            ["new_entity"] = fault == "wrong-audit-entity" ? "contact" : "new_memberinvite",
            ["new_recordid"] = (fault == "wrong-audit-invite" ? Guid.NewGuid() : invite).ToString("D"),
            ["createdon"] = fault == "old-audit" ? start.AddSeconds(-1) : used
        };
        ArrangeUnique(sdk, "new_auditentry", fault == "duplicate-audit", fault == "paged-audit-results",
            fault == "missing-audit" ? null : audit, ("new_tenantid", church), ("new_eventid", operation.ToString("D")));

        var run = new AdminBindingReadback("g103", church, channel, invite, contact, operation, digest, binding, start, start.AddMinutes(1));
        if (fault == "lost-response-replay")
        {
            // 第一輪成功結果刻意丟棄。第二輪必須用相同穩定原事件讀回，兩輪都只使用唯讀 SDK。
            Assert.True(run.Matches(sdk.Object, CancellationToken.None));
            Assert.True(run.Matches(sdk.Object, CancellationToken.None));
            sdk.Verify(service => service.RetrieveMultiple(It.Is<QueryExpression>(query => query.EntityName == "new_auditentry")),
                Times.Exactly(2));
            return;
        }

        Assert.Equal(expected, run.Matches(sdk.Object, CancellationToken.None));
        // Channel 相同時仍以邀請的教會與實際兌換人為準；拒絕前不得讀其他綁定資料。
        if (fault is "foreign-invite-on-same-channel" or "invite-used-by-another-contact")
        {
            sdk.Verify(service => service.Retrieve(It.Is<string>(table => table != "account" && table != "new_memberinvite"),
                It.IsAny<Guid>(), It.IsAny<ColumnSet>()), Times.Never);
            sdk.Verify(service => service.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Never);
        }
    }

    /// <summary>保護 CR-A-007 的已發布唯一鍵及欄位稽核。注入未啟用鍵、資料表或欄位未啟用稽核、長度錯誤及欄位錯配，並驗證中繼資料查詢次數。</summary>
    [Theory]
    [InlineData("active", true, 2)]
    [InlineData("pending", false, 1)]
    [InlineData("wrong-column", false, 1)]
    [InlineData("duplicate", false, 1)]
    [InlineData("entity-audit-disabled", false, 1)]
    [InlineData("entity-audit-missing", false, 1)]
    [InlineData("audit-disabled", false, 2)]
    [InlineData("audit-missing", false, 2)]
    [InlineData("wrong-length", false, 2)]
    [InlineData("wrong-attribute", false, 2)]
    public void PublishedBindingKey_RequiresActiveExactIndexAndAuditedColumn(string scenario, bool expected, int expectedReads)
    {
        var index = new EntityKeyMetadata
        {
            LogicalName = "new_ak_gs2linebinding",
            KeyAttributes = [scenario == "wrong-column" ? "new_lineid" : "new_gs2linebindingkey"]
        };
        typeof(EntityKeyMetadata).GetProperty(nameof(index.EntityKeyIndexStatus))!.SetValue(index,
            scenario == "pending" ? EntityKeyIndexStatus.Pending : EntityKeyIndexStatus.Active);
        var metadata = new EntityMetadata
        {
            LogicalName = "contact",
            IsAuditEnabled = scenario == "entity-audit-missing" ? null : new BooleanManagedProperty(scenario != "entity-audit-disabled")
        };
        typeof(EntityMetadata).GetProperty(nameof(metadata.Keys))!.SetValue(metadata,
            scenario == "duplicate" ? new[] { index, index } : new[] { index });
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.Execute(It.Is<RetrieveEntityRequest>(item => item.LogicalName == "contact" &&
                item.EntityFilters == (EntityFilters.Entity | EntityFilters.Attributes) && !item.RetrieveAsIfPublished)))
            .Returns(new RetrieveEntityResponse { Results = { ["EntityMetadata"] = metadata } });

        var attribute = new StringAttributeMetadata
        {
            LogicalName = scenario == "wrong-attribute" ? "new_lineid" : "new_gs2linebindingkey",
            MaxLength = scenario == "wrong-length" ? 63 : 64,
            IsAuditEnabled = scenario == "audit-missing" ? null : new BooleanManagedProperty(scenario != "audit-disabled")
        };
        sdk.Setup(service => service.Execute(It.Is<RetrieveAttributeRequest>(item =>
                item.EntityLogicalName == "contact" && item.LogicalName == "new_gs2linebindingkey" && !item.RetrieveAsIfPublished)))
            .Returns(new RetrieveAttributeResponse { Results = { ["AttributeMetadata"] = attribute } });

        Assert.Equal(expected, AdminBindingReadback.PublishedBindingContractIsReady(sdk.Object, CancellationToken.None));
        Assert.Equal(expectedReads, sdk.Invocations.Count);
    }

    /// <summary>嚴格替身核對正式主鍵，確認讀回不要求邀請碼雜湊、卡片、頻道權杖或名稱。</summary>
    private static void ArrangeRow(Mock<IOrganizationService> sdk, Entity row) =>
        sdk.Setup(service => service.Retrieve(row.LogicalName, row.Id, It.IsAny<ColumnSet>()))
            .Returns((string _, Guid _, ColumnSet columns) =>
            {
                Assert.DoesNotContain("new_codehash", columns.Columns);
                Assert.DoesNotContain("new_channelsecret", columns.Columns);
                Assert.DoesNotContain("fullname", columns.Columns);
                return row;
            });

    /// <summary>只許每個唯一性探測使用兩列上限與完整等值鍵；回傳特定重複或分頁故障。</summary>
    private static void ArrangeUnique(Mock<IOrganizationService> sdk, string table, bool duplicate, bool paged, Entity? row,
        params (string Field, object Key)[] keys) =>
        sdk.Setup(service => service.RetrieveMultiple(It.Is<QueryExpression>(query => query.EntityName == table)))
            .Returns((QueryExpression query) =>
            {
                Assert.Equal(2, query.TopCount);
                Assert.Equal(keys.Length, query.Criteria.Conditions.Count);
                foreach (var (field, key) in keys)
                    Assert.Contains(query.Criteria.Conditions, condition => condition.AttributeName == field &&
                        condition.Operator == ConditionOperator.Equal && Equals(Assert.Single(condition.Values), key));
                return new EntityCollection(row is null ? [] : duplicate ? [row, new Entity(table, Guid.NewGuid())] : [row])
                {
                    MoreRecords = paged
                };
            });
}
