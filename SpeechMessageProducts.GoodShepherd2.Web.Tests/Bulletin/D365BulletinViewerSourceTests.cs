/*
檔案整體說明
目的與定位：驗證 G1-9 佈告權威來源，在使用受眾權限前證明同教會會友、目前配發及小組 Lookup。
主要功能與流程：以單案合成 SDK 交付配發、Contact、小組／牧養節點、F8 角色與指派。注入不同 Channel、
錯教會小組、停用角色或指派及匯出錯誤，核對所發布的權威受眾與查詢停止點。範圍不明不得發布。
使用邊界與維護：合成資料不含 LINE 憑證或真實會友，無網路。SDK 由測試借出，決定性核對每案租約
當次歸還，失敗維持零候選，並檢查未知資料時的淘汰。正式 g201／T01 權限與 SDK 讀回另驗。
*/
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Bulletin;
using SpeechMessageProducts.GoodShepherd2.Web.Bulletin;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Bulletin;

/// <summary>以現有資料欄位模擬同一組織的有效配發及會友受眾，禁止以 LIFF 角色聲稱補資格。</summary>
public sealed class D365BulletinViewerSourceTests
{
    /// <summary>以獨立的角色、小組與配發資料驅動查詢，驗證不存在或受限的參與方式與確定性歸還。</summary>
    [Theory]
    [InlineData("ordinary")]
    [InlineData("coworker")]
    [InlineData("role-disabled")]
    [InlineData("assignment-disabled")]
    [InlineData("same-group")]
    [InlineData("foreign-group")]
    [InlineData("foreign-channel")]
    [InlineData("leader-both-links")]
    [InlineData("leader-no-links")]
    [InlineData("leader-conflicting-links")]
    public async Task Resolve_UsesVerifiedChurchChannelAndAssignments(string scenario)
    {
        var organization = Guid.NewGuid();
        var church = Guid.NewGuid();
        var contact = Guid.NewGuid();
        var slot = Guid.NewGuid();
        var channel = Guid.NewGuid();
        var group = Guid.NewGuid();
        var node = Guid.NewGuid();
        var role = Guid.NewGuid();
        var options = new LiffOptions("123", "456", "synthetic");
        var deployment = new SchedulingOptions("GoodShepherd2", organization, "Server=unused;Database=Synthetic;Integrated Security=true;Encrypt=true");
        var actor = new LiffActor(contact, church, ["gs2.coworker", "gs2.groupleader"]);
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(x => x.Execute(It.IsAny<WhoAmIRequest>())).Returns(new WhoAmIResponse
        {
            Results = new ParameterCollection
            {
                ["OrganizationId"] = organization, ["UserId"] = Guid.NewGuid(), ["BusinessUnitId"] = Guid.NewGuid()
            }
        });
        var account = new Entity("account", church)
        {
            ["new_istenant"] = new OptionSetValue(100000001), ["new_istesttenant"] = new OptionSetValue(100000001),
            ["statecode"] = new OptionSetValue(0), ["new_channelslot"] = new EntityReference("new_channelslot", slot),
            ["slot.new_channelslotid"] = new AliasedValue("new_channelslot", "new_channelslotid", slot),
            ["slot.new_tenant"] = new AliasedValue("new_channelslot", "new_tenant", AccountRef(church)),
            ["slot.new_slotstatus"] = new AliasedValue("new_channelslot", "new_slotstatus", new OptionSetValue(100000001)),
            ["slot.statecode"] = new AliasedValue("new_channelslot", "statecode", new OptionSetValue(0)),
            ["slot.new_channel"] = new AliasedValue("new_channelslot", "new_channel", new EntityReference("new_linechannel", channel)),
            ["channel.new_linechannelid"] = new AliasedValue("new_linechannel", "new_linechannelid", channel),
            ["channel.new_channelid"] = new AliasedValue("new_linechannel", "new_channelid", scenario == "foreign-channel" ? "999" : "456"),
            ["channel.new_product"] = new AliasedValue("new_linechannel", "new_product", "GoodShepherd2"),
            ["channel.new_channeltype"] = new AliasedValue("new_linechannel", "new_channeltype", new OptionSetValue(100000001)),
            ["channel.statecode"] = new AliasedValue("new_linechannel", "statecode", new OptionSetValue(0)),
            ["channel.new_channelstatus"] = new AliasedValue("new_linechannel", "new_channelstatus", new OptionSetValue(100000001))
        };
        var member = new Entity("contact", contact)
        {
            ["statecode"] = new OptionSetValue(0), ["parentcustomerid"] = AccountRef(church)
        };
        if (scenario is "same-group" or "foreign-group")
            member["new_cell_list_contact"] = new EntityReference("list", group);
        sdk.Setup(x => x.Retrieve("contact", contact, It.IsAny<ColumnSet>())).Returns(member);
        sdk.Setup(x => x.Retrieve("list", group, It.IsAny<ColumnSet>())).Returns(new Entity("list", group)
        {
            ["statecode"] = new OptionSetValue(0), ["new_pastoralnodeid"] = new EntityReference("new_pastoralnode", node)
        });
        sdk.Setup(x => x.Retrieve("new_pastoralnode", node, It.IsAny<ColumnSet>())).Returns(new Entity("new_pastoralnode", node)
        {
            ["statecode"] = new OptionSetValue(0), ["new_isactive"] = new OptionSetValue(100000001),
            ["new_tenantid"] = AccountRef(scenario == "foreign-group" ? Guid.NewGuid() : church)
        });
        var leaderRole = scenario.StartsWith("leader-", StringComparison.Ordinal);
        var hasAssignment = leaderRole || scenario is "coworker" or "role-disabled" or "assignment-disabled";
        var bearing = new Entity("list", group)
        {
            ["statecode"] = new OptionSetValue(0),
            ["new_pastoralnodeid"] = new EntityReference("new_pastoralnode", node),
            ["new_contact_family_leader_list"] = new EntityReference("contact", contact),
            ["node.new_pastoralnodeid"] = new AliasedValue("new_pastoralnode", "new_pastoralnodeid", node),
            ["node.new_tenantid"] = new AliasedValue("new_pastoralnode", "new_tenantid", AccountRef(church)),
            ["node.statecode"] = new AliasedValue("new_pastoralnode", "statecode", new OptionSetValue(0)),
            ["node.new_isactive"] = new AliasedValue("new_pastoralnode", "new_isactive", new OptionSetValue(100000001)),
            ["node.new_leadercontactid"] = new AliasedValue("new_pastoralnode", "new_leadercontactid",
                new EntityReference("contact", scenario == "leader-conflicting-links" ? Guid.NewGuid() : contact))
        };
        var staff = new Entity("new_role", role)
        {
            ["new_name"] = "合成角色", ["new_code"] = leaderRole ? "gs2.groupleader" : "gs2.coworker", ["new_tenantid"] = AccountRef(church),
            ["statecode"] = new OptionSetValue(scenario == "role-disabled" ? 1 : 0),
            ["new_isadmin"] = new OptionSetValue(100000000)
        };
        var assignment = new Entity("new_roleassignment", Guid.NewGuid())
        {
            ["new_contactid"] = new EntityReference("contact", contact),
            ["new_roleid"] = new EntityReference("new_role", role),
            ["statecode"] = new OptionSetValue(scenario == "assignment-disabled" ? 1 : 0)
        };
        sdk.Setup(x => x.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(query => Assert.IsType<QueryExpression>(query).EntityName switch
        {
            "account" => new EntityCollection([account]),
            "new_role" => new EntityCollection(hasAssignment ? [staff] : []),
            "new_roleassignment" => new EntityCollection(hasAssignment ? [assignment] : []),
            "list" when leaderRole => new EntityCollection(scenario == "leader-no-links" ? [] : [bearing]),
            _ => throw new InvalidOperationException("未預期的佈告權威查詢。")
        });
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(x => x.Service).Returns(sdk.Object);
        lease.Setup(x => x.Dispose());
        if (scenario == "leader-conflicting-links")
            lease.Setup(x => x.MarkFaulted());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(x => x.Acquire(default)).Returns(lease.Object);
        var channels = new MenuJobChannelAuthority(manager.Object, deployment, options);
        var source = new D365BulletinViewerSource(manager.Object, channels, deployment, options, "gs2.coworker", "gs2.groupleader");
        if (scenario == "leader-conflicting-links")
        {
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await source.ResolveAsync(actor, default));
            lease.Verify(x => x.MarkFaulted(), Times.Once);
            lease.Verify(x => x.Dispose(), Times.Once);
            return;
        }
        var result = await source.ResolveAsync(actor, default);

        if (scenario == "foreign-channel")
        {
            Assert.Null(result);
            sdk.Verify(x => x.Retrieve("contact", contact, It.IsAny<ColumnSet>()), Times.Never);
        }
        else
        {
            Assert.NotNull(result);
            Assert.Equal(church, result.Value.ChurchId);
            Assert.Equal(contact, result.Value.ContactId);
            Assert.Equal(scenario == "coworker", result.Value.IsCoworker);
            Assert.Equal(scenario == "leader-both-links", result.Value.IsGroupLeader);
            Assert.Equal<Guid?>(scenario == "same-group" ? group : null, result.Value.GroupId);
        }

        lease.Verify(x => x.Dispose(), Times.Once);
    }

    /// <summary>從驗簽頻道讀原會友及正式公告。模擬多教會、選擇改派及來源未齊，確保不跨範圍出卡。</summary>
    [Theory]
    [InlineData("single", true)]
    [InlineData("foreign-channel", false)]
    [InlineData("unknown", false)]
    [InlineData("shared-selected", true)]
    [InlineData("shared-missing", false)]
    [InlineData("shared-changed", false)]
    [InlineData("supplement-missing", false)]
    [InlineData("binding-drift", false)]
    [InlineData("duplicate-church", false)]
    [InlineData("wrong-slot-owner", false)]
    public async Task WebhookSnapshot_UsesVerifiedMembershipAndRequiresAllSources(string scenario, bool expected)
    {
        var organization = Guid.NewGuid();
        var church = Guid.NewGuid();
        var otherChurch = Guid.NewGuid();
        var contact = Guid.NewGuid();
        var otherContact = Guid.NewGuid();
        var channel = Guid.NewGuid();
        var now = new DateTimeOffset(2026, 12, 5, 16, 0, 0, TimeSpan.Zero);
        var options = new LiffOptions("123", "456", "synthetic");
        var deployment = new SchedulingOptions("GoodShepherd2", organization, "Server=unused;Database=Synthetic;Integrated Security=true;Encrypt=true");
        var subject = "U" + new string('a', 32);
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(x => x.Execute(It.IsAny<WhoAmIRequest>())).Returns(new WhoAmIResponse
        {
            Results = new ParameterCollection
            {
                ["OrganizationId"] = organization, ["UserId"] = Guid.NewGuid(), ["BusinessUnitId"] = Guid.NewGuid()
            }
        });
        var account = ScopedAccount(church, channel, "456");
        account["new_product"] = "GoodShepherd2";
        var member = BoundContact(contact, church, subject, account);
        sdk.Setup(x => x.Retrieve("contact", contact, It.IsAny<ColumnSet>())).Returns(member);
        sdk.Setup(x => x.Retrieve("account", church, It.IsAny<ColumnSet>())).Returns(account);
        var shared = scenario.StartsWith("shared-", StringComparison.Ordinal);
        var bindingReads = 0;
        sdk.Setup(x => x.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(candidate =>
        {
            var query = Assert.IsType<QueryExpression>(candidate);
            switch (query.EntityName)
            {
                case "contact":
                    Assert.Contains(query.Criteria.Conditions, c => c.AttributeName == "new_lineid" && Equals(c.Values[0], subject));
                    Assert.Contains(query.LinkEntities[0].LinkEntities[0].LinkEntities[0].LinkCriteria.Conditions,
                        c => c.AttributeName == "new_channelid" && Equals(c.Values[0], "456"));
                    bindingReads++;
                    if (scenario == "wrong-slot-owner")
                        member["slot.new_tenant"] = new AliasedValue("new_channelslot", "new_tenant", AccountRef(otherChurch));
                    if (scenario == "duplicate-church")
                        return new EntityCollection([member, BoundContact(otherContact, church, subject, account)]);
                    if (scenario == "unknown" || scenario == "binding-drift" && bindingReads == 3)
                        return new EntityCollection();
                    return new EntityCollection(shared ?
                        [member, BoundContact(otherContact, otherChurch, subject, ScopedAccount(otherChurch, channel, "456"))] : [member]);
                case "account": return new EntityCollection([account]);
                case "new_role":
                case "new_roleassignment": return new EntityCollection();
                case "new_bulletin":
                    Assert.Contains(query.Criteria.Conditions, c => c.AttributeName == "new_tenantid" && Equals(c.Values[0], church));
                    var bulletin = new Entity("new_bulletin", Guid.NewGuid())
                    {
                        ["new_tenantid"] = AccountRef(church), ["new_name"] = "合成公告", ["statecode"] = new OptionSetValue(0),
                        ["new_bulletinstatus"] = new OptionSetValue(100000001), ["new_audience"] = new OptionSetValue(100000000),
                        ["new_publishon"] = now.UtcDateTime.AddHours(-1)
                    };
                    return new EntityCollection([bulletin]);
                default: throw new InvalidOperationException("非預期的佈告查詢。");
            }
        });
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(x => x.Service).Returns(sdk.Object);
        lease.Setup(x => x.MarkFaulted());
        lease.Setup(x => x.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(x => x.Acquire(default)).Returns(lease.Object);
        var selections = new Mock<ICurrentTenantSelectionStore>(MockBehavior.Strict);
        selections.SetupSequence(x => x.GetAsync("GoodShepherd2", "456", subject, default))
            .Returns(Task.FromResult<Guid?>(scenario == "shared-missing" ? null : contact))
            .Returns(Task.FromResult<Guid?>(scenario == "shared-changed" ? otherContact : contact));
        var channels = new MenuJobChannelAuthority(manager.Object, deployment, options);
        var viewers = new D365BulletinViewerSource(manager.Object, channels, deployment, options, null, null);
        var supplement = new ReplySupplement(church, contact, now, scenario == "supplement-missing");
        var source = new D365BulletinReplyReader(manager.Object, deployment, options, selections.Object, viewers,
            supplement, new FixedBulletinClock(now));

        if (scenario is "duplicate-church" or "wrong-slot-owner")
        {
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await source.ReadAsync("456", subject, default));
            lease.Verify(x => x.MarkFaulted(), Times.Once);
            lease.Verify(x => x.Dispose(), Times.Once);
            sdk.Verify(x => x.Retrieve("contact", It.IsAny<Guid>(), It.IsAny<ColumnSet>()), Times.Never);
            return;
        }

        var snapshot = await source.ReadAsync(scenario == "foreign-channel" ? "999" : "456", subject, default);

        if (expected)
        {
            Assert.NotNull(snapshot);
            Assert.Equal(contact, snapshot.Viewer.ContactId);
            Assert.Equal(church, snapshot.Viewer.ChurchId);
            Assert.Equal("456", snapshot.ChannelKey);
            Assert.Single(snapshot.Announcements);
            Assert.Single(snapshot.Notices);
        }
        else
            Assert.Null(snapshot);

        var borrows = scenario switch { "foreign-channel" => 0, "unknown" or "shared-missing" => 1, _ => 2 };
        lease.Verify(x => x.Dispose(), Times.Exactly(borrows));
        selections.Verify(x => x.GetAsync("GoodShepherd2", "456", subject, default),
            Times.Exactly(shared ? scenario == "shared-missing" ? 1 : 2 : 0));
    }

    /// <summary>回傳本測試之正式 Contact 資料及已驗 Channel 聯結別名，保留來源屬性身分。</summary>
    private static Entity BoundContact(Guid id, Guid church, string subject, Entity account)
    {
        var member = new Entity("contact", id)
        {
            ["parentcustomerid"] = AccountRef(church), ["statecode"] = new OptionSetValue(0), ["new_lineid"] = subject,
            ["tenant.accountid"] = new AliasedValue("account", "accountid", church),
            ["tenant.new_product"] = new AliasedValue("account", "new_product", "GoodShepherd2")
        };
        foreach (var column in new[] { "statecode", "new_istenant", "new_istesttenant", "new_channelslot" })
            member["tenant." + column] = new AliasedValue("account", column, account[column]);
        foreach (var field in account.Attributes.Where(field => field.Value is AliasedValue))
            member[field.Key] = field.Value;
        return member;
    }

    /// <summary>組出單次教會的雙向名額及正式頻道，驗證 D365 讀回不借用其他範圍。</summary>
    private static Entity ScopedAccount(Guid church, Guid channel, string key)
    {
        var slot = Guid.NewGuid();
        return new Entity("account", church)
        {
            ["new_istenant"] = new OptionSetValue(100000001), ["new_istesttenant"] = new OptionSetValue(100000001),
            ["statecode"] = new OptionSetValue(0), ["new_channelslot"] = new EntityReference("new_channelslot", slot),
            ["slot.new_channelslotid"] = new AliasedValue("new_channelslot", "new_channelslotid", slot),
            ["slot.new_tenant"] = new AliasedValue("new_channelslot", "new_tenant", AccountRef(church)),
            ["slot.new_slotstatus"] = new AliasedValue("new_channelslot", "new_slotstatus", new OptionSetValue(100000001)),
            ["slot.statecode"] = new AliasedValue("new_channelslot", "statecode", new OptionSetValue(0)),
            ["slot.new_channel"] = new AliasedValue("new_channelslot", "new_channel", new EntityReference("new_linechannel", channel)),
            ["channel.new_linechannelid"] = new AliasedValue("new_linechannel", "new_linechannelid", channel),
            ["channel.new_channelid"] = new AliasedValue("new_linechannel", "new_channelid", key),
            ["channel.new_product"] = new AliasedValue("new_linechannel", "new_product", "GoodShepherd2"),
            ["channel.new_channeltype"] = new AliasedValue("new_linechannel", "new_channeltype", new OptionSetValue(100000001)),
            ["channel.statecode"] = new AliasedValue("new_linechannel", "statecode", new OptionSetValue(0)),
            ["channel.new_channelstatus"] = new AliasedValue("new_linechannel", "new_channelstatus", new OptionSetValue(100000001))
        };
    }

    /// <summary>提供受本案例控制的第二、三張卡。資料不含 SDK 引用或跨案例狀態。</summary>
    private sealed class ReplySupplement(Guid church, Guid contact, DateTimeOffset time, bool absent) : IBulletinReplySupplementSource
    {
        /// <summary>核對公告讀取器傳入的唯一會友範圍。模擬缺少權威來源時回空值。</summary>
        public BulletinReplySupplement? Read(IOrganizationService service, BulletinNoticeScope scope, DateTimeOffset asOf, CancellationToken ct)
        {
            Assert.Equal(church, scope.Viewer.ChurchId);
            Assert.Equal(contact, scope.Viewer.ContactId);
            Assert.Equal(time, asOf);
            return absent ? null : new BulletinReplySupplement([],
                [new MyNoticeRow(Guid.NewGuid(), church, contact, MyNoticeKind.ApprovalResult, "合成審核通知", time)]);
        }
    }

    /// <summary>固定各項資料採用的同一查詢時刻，不建立計時器。</summary>
    private sealed class FixedBulletinClock(DateTimeOffset now) : TimeProvider
    {
        /// <summary>交付同一測試的純值時刻。</summary>
        public override DateTimeOffset GetUtcNow() => now;
    }

    /// <summary>回傳合成教會的正式 Lookup 形狀。</summary>
    private static EntityReference AccountRef(Guid id) => new("account", id);
}
