/*
檔案整體說明
目的與定位：驗證 G1-4 宮格工作的測試教會與現行 Channel 重新授權，保護工作提示無法跨教會或改用其他頻道。
主要功能與流程：以合成 WhoAmI 與 account、名額、頻道的聯結投影模擬 D365。矩陣分別注入不同組織、
正式租戶、錯誤反向歸屬、別名來源不符、不同頻道與重複列，斷言成功時只回純值且租約已歸還。
宮格快照案例使用線 C 已讀回的 C-020 四欄鍵與六態值，以合成資料列驗證每個狀態的程式投影。
建立帳案例驗證 C-020 原作業版本用於精確查詢，跨 Channel 拒絕不會轉成尚未發起的空結果。
品牌案例以合成設定列注入過期意圖、異教會設定及帳戶 Logo 來源不符，單次租約僅交付一致的純值。
首次建置案例確認試用生命週期及既有素材意圖與開通事件分離，未開通直接拒絕。
換版名單案例以同 Channel 的跨教會 Contact、錯誤投影及重複列驗證選擇索引與租約順序。
Host 清理接線以合成 client 驗證權威租約先歸還、其他 Channel 被拒絕、同一 LINE 租約只歸還一次。
單人切換案例精確查 Contact，注入其他教會選擇、停用後其他教會仍有效、Channel 移轉與執行故障。
角色同步轉接用相同 Contact 權威測試無綁定、其他教會優先及停用後原事件解除。
版本案例讓容量帳張數與已發布狀態分別不符，斷言沒有借出 LINE 租約。
容量初始化案例只允許組織級讀取，注入錯誤測試 Channel、不完整盤點及異教會名額。
使用邊界與維護：Moq SDK 與租約只活於單案，無真實連線、個資、秘密或背景工作。組織與投影衝突須先故障
標記再歸還，預期的授權拒絕只歸還。此測試不證明 D365 實機設定或 LINE 權限已就緒。
*/
using System.Text.Json;
using Line.Messaging;
using Microsoft.Extensions.Options;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.LaneB;

/// <summary>在單次組織租約內驗證測試教會、雙向名額歸屬及固定 Messaging Channel。</summary>
public sealed class MenuJobChannelAuthorityTests
{
    /// <summary>容量帳只接受整個測試 Channel 的完整已就緒版本。任何組織、教會、版本或分頁錯誤都拒絕發布。</summary>
    [Theory]
    [InlineData("matched")]
    [InlineData("empty")]
    [InlineData("tenant-scope")]
    [InlineData("different-key")]
    [InlineData("foreign-channel")]
    [InlineData("missing-account")]
    [InlineData("non-test-tenant")]
    [InlineData("different-slot-channel")]
    [InlineData("wrong-reverse-owner")]
    [InlineData("legacy-version")]
    [InlineData("pending")]
    [InlineData("more-records")]
    [InlineData("duplicate-row")]
    [InlineData("two-active-versions")]
    public void ReadInitializationMenus_RequiresCompleteAuthorizedInventory(string scenario)
    {
        var organization = Guid.NewGuid();
        var channel = Guid.NewGuid();
        var firstChurch = Guid.NewGuid();
        var secondChurch = Guid.NewGuid();
        var firstOperation = Guid.NewGuid();
        var secondOperation = Guid.NewGuid();
        var first = CreateMenu(firstChurch, firstOperation, "richmenu-first");
        var second = CreateMenu(scenario == "two-active-versions" ? firstChurch : secondChurch,
            secondOperation, "richmenu-second");
        var releases = new List<string>();
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.Execute(It.IsAny<WhoAmIRequest>())).Returns(new WhoAmIResponse
        {
            Results = new ParameterCollection
            {
                ["OrganizationId"] = organization, ["UserId"] = Guid.NewGuid(), ["BusinessUnitId"] = Guid.NewGuid()
            }
        });
        sdk.Setup(service => service.Execute(It.Is<RetrieveEntityRequest>(request =>
            request.LogicalName == "new_menuset" && !request.RetrieveAsIfPublished)))
            .Returns(() => PublishedMetadata(releases));
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(request =>
        {
            var query = Assert.IsType<QueryExpression>(request);
            Assert.Empty(releases);
            if (query.EntityName == "new_linechannel")
            {
                Assert.Equal(2, query.TopCount);
                Assert.Contains(query.Criteria.Conditions, condition => condition.AttributeName == "new_channelid" &&
                    Equals(Assert.Single(condition.Values), "1234"));
                return new EntityCollection([new Entity("new_linechannel", channel)
                {
                    ["new_channelid"] = scenario == "different-key" ? "9991" : "1234",
                    ["new_product"] = "GoodShepherd2",
                    ["statecode"] = new OptionSetValue(0),
                    ["new_channeltype"] = new OptionSetValue(100000001),
                    ["new_channelstatus"] = new OptionSetValue(100000002)
                }]);
            }

            Assert.Equal("new_menuset", query.EntityName);
            Assert.Equal(1001, query.TopCount);
            Assert.Contains(query.Criteria.Conditions, condition => condition.AttributeName == "new_channelid" &&
                Equals(Assert.Single(condition.Values), channel));
            Assert.Contains(query.Criteria.Filters, filter => filter.FilterOperator == LogicalOperator.Or &&
                filter.Conditions.Any(condition => condition.AttributeName == "new_menustate" &&
                    condition.Operator == ConditionOperator.Null) &&
                filter.Conditions.Any(condition => condition.AttributeName == "new_menustate" &&
                    condition.Operator == ConditionOperator.NotEqual && Equals(Assert.Single(condition.Values), 100000004)));
            var account = Assert.Single(query.LinkEntities);
            Assert.Equal(JoinOperator.LeftOuter, account.JoinOperator);
            Assert.Equal(JoinOperator.LeftOuter, Assert.Single(account.LinkEntities).JoinOperator);
            return new EntityCollection(scenario switch
            {
                "empty" => [],
                "duplicate-row" => [first, first],
                _ => [first, second]
            }) { MoreRecords = scenario == "more-records" };
        });
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(value => value.Service).Returns(sdk.Object);
        lease.Setup(value => value.MarkFaulted()).Callback(() => releases.Add("fault"));
        lease.Setup(value => value.Dispose()).Callback(() => releases.Add("dispose"));
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(default)).Returns(lease.Object);
        var deployment = new SchedulingOptions("GoodShepherd2", organization,
            "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true");
        var authority = new MenuJobChannelAuthority(manager.Object, deployment, new LiffOptions("12345", "1234", ""));
        var scope = new JobScope("GoodShepherd2", organization, scenario == "tenant-scope" ? firstChurch : null);
        var expected = new MenuJobChannel(channel, "1234");

        if (scenario is "matched" or "empty")
        {
            var result = authority.ReadInitializationMenus(scope, expected, default);
            if (scenario == "empty")
                Assert.Empty(result);
            else
                Assert.Collection(result,
                    item => Assert.Equal((first.Id, firstChurch, firstOperation), (item.Row.Id, item.Row.TenantId, item.OperationId)),
                    item => Assert.Equal((second.Id, secondChurch, secondOperation), (item.Row.Id, item.Row.TenantId, item.OperationId)));
            Assert.Equal(["dispose"], releases);
        }
        else
        {
            Assert.Throws<InvalidOperationException>(() => authority.ReadInitializationMenus(scope, expected, default));
            if (scenario == "tenant-scope")
            {
                Assert.Empty(releases);
                manager.VerifyNoOtherCalls();
                sdk.VerifyNoOtherCalls();
            }
            else
                Assert.Equal(["fault", "dispose"], releases);
        }

        Entity CreateMenu(Guid church, Guid operation, string menu)
        {
            var slot = Guid.NewGuid();
            return new Entity("new_menuset", Guid.NewGuid())
            {
                ["new_name"] = "同名測試宮格",
                ["new_tenantid"] = new EntityReference("account", church),
                ["new_channelid"] = new EntityReference("new_linechannel", scenario == "foreign-channel" ? Guid.NewGuid() : channel),
                ["new_menurole"] = "②",
                ["new_templateversion"] = scenario == "legacy-version" ? "v1" : operation.ToString("N"),
                ["new_richmenuid"] = menu,
                ["new_menustate"] = new OptionSetValue(scenario == "pending" ? 100000003 : 100000001),
                ["tenant.accountid"] = new AliasedValue("account", "accountid", scenario == "missing-account" ? Guid.Empty : church),
                ["tenant.statecode"] = new AliasedValue("account", "statecode", new OptionSetValue(0)),
                ["tenant.new_istenant"] = new AliasedValue("account", "new_istenant", new OptionSetValue(100000001)),
                ["tenant.new_istesttenant"] = new AliasedValue("account", "new_istesttenant",
                    new OptionSetValue(scenario == "non-test-tenant" ? 100000000 : 100000001)),
                ["tenant.new_channelslot"] = new AliasedValue("account", "new_channelslot", new EntityReference("new_channelslot", slot)),
                ["slot.new_channelslotid"] = new AliasedValue("new_channelslot", "new_channelslotid", slot),
                ["slot.statecode"] = new AliasedValue("new_channelslot", "statecode", new OptionSetValue(0)),
                ["slot.new_slotstatus"] = new AliasedValue("new_channelslot", "new_slotstatus", new OptionSetValue(100000001)),
                ["slot.new_tenant"] = new AliasedValue("new_channelslot", "new_tenant",
                    new EntityReference("account", scenario == "wrong-reverse-owner" ? Guid.NewGuid() : church)),
                ["slot.new_channel"] = new AliasedValue("new_channelslot", "new_channel",
                    new EntityReference("new_linechannel", scenario == "different-slot-channel" ? Guid.NewGuid() : channel))
            };
        }
    }

    /// <summary>成功回傳前須歸還租約。無權或投影矛盾不得回傳 Channel，且故障不得遺留租約。</summary>
    [Theory]
    [InlineData("valid")]
    [InlineData("published")]
    [InlineData("other-organization")]
    [InlineData("non-test-tenant")]
    [InlineData("other-tenant-in-slot")]
    [InlineData("other-public-channel")]
    [InlineData("wrong-alias-source")]
    [InlineData("duplicate")]
    [InlineData("different-expected-channel")]
    [InlineData("ledger-empty")]
    [InlineData("ledger-denied")]
    [InlineData("registration-valid")]
    [InlineData("registration-duplicate")]
    [InlineData("registration-missing")]
    [InlineData("registration-other-channel")]
    [InlineData("registration-invalid-code")]
    [InlineData("registration-unproven-code")]
    [InlineData("brand-valid")]
    [InlineData("brand-stale")]
    [InlineData("brand-theme-no-logo")]
    [InlineData("brand-theme-with-logo")]
    [InlineData("brand-theme-superseded-logo")]
    [InlineData("brand-initial-after-theme")]
    [InlineData("brand-mirror-mismatch")]
    [InlineData("brand-other-church")]
    [InlineData("brand-channel-mismatch")]
    [InlineData("brand-initial-trial")]
    [InlineData("brand-initial-no-identity")]
    [InlineData("brand-initial-no-logo")]
    [InlineData("brand-initial-pending")]
    [InlineData("roster-other-selected")]
    [InlineData("roster-own-selected")]
    [InlineData("roster-duplicate")]
    [InlineData("roster-wrong-channel")]
    [InlineData("host-cleanup")]
    [InlineData("host-cleanup-wrong-owner")]
    [InlineData("host-cleanup-wrong-channel")]
    [InlineData("switch-own-selected")]
    [InlineData("switch-own-only")]
    [InlineData("switch-other-selected")]
    [InlineData("switch-disabled-alone")]
    [InlineData("switch-disabled-other-active")]
    [InlineData("switch-wrong-contact-owner")]
    [InlineData("switch-channel-moved")]
    [InlineData("switch-line-operation-fault")]
    [InlineData("switch-version-ready")]
    [InlineData("switch-version-quantity-mismatch")]
    [InlineData("switch-version-incomplete")]
    [InlineData("role-sync-unbound")]
    [InlineData("role-sync-other-selected")]
    [InlineData("role-sync-disabled")]
    public async Task ResolveCurrent_RevalidatesScopeAndReturnsLease(string scenario)
    {
        var organization = Guid.NewGuid();
        var tenant = Guid.NewGuid();
        var slot = Guid.NewGuid();
        var channel = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var otherTenant = Guid.NewGuid();
        var sharedUser = "U" + new string('a', 32);
        var soleUser = "U" + new string('b', 32);
        var shared = Contact(tenant, sharedUser, channel);
        var sole = Contact(tenant, soleUser, channel);
        var otherContact = Contact(otherTenant, sharedUser, scenario == "roster-wrong-channel" ? Guid.NewGuid() : channel);
        var readsRoster = scenario.StartsWith("roster-", StringComparison.Ordinal);
        var roleSync = scenario.StartsWith("role-sync-", StringComparison.Ordinal);
        var switches = scenario.StartsWith("switch-", StringComparison.Ordinal) || roleSync;
        var switchVersion = scenario.StartsWith("switch-version-", StringComparison.Ordinal);
        const string readyMemberMenu = "richmenu-ready-member";
        var disabled = scenario is "switch-disabled-alone" or "switch-disabled-other-active" or "role-sync-disabled";
        if (disabled)
            shared["statecode"] = new OptionSetValue(1);
        if (scenario == "role-sync-unbound")
            shared.Attributes.Remove("new_lineid");
        var rosterFault = scenario is "roster-duplicate" or "roster-wrong-channel";
        var hash = new string('a', 64);
        var logo = $"https://synthetic.invalid/GoodShepherd2/{tenant:N}/{hash[..16]}-0123456789abcdef.png";
        var readsBrand = scenario.StartsWith("brand-", StringComparison.Ordinal);
        var registration = scenario.StartsWith("registration-", StringComparison.Ordinal);
        var changedTheme = scenario.StartsWith("brand-theme-", StringComparison.Ordinal) || scenario == "brand-initial-after-theme";
        var withoutLogo = scenario is "brand-theme-no-logo" or "brand-initial-after-theme";
        var themeOperation = Guid.NewGuid();
        var neutralBrand = scenario is "brand-initial-no-identity" or "brand-initial-no-logo";
        var readsSettings = readsBrand && scenario is not ("brand-channel-mismatch" or "brand-initial-pending");
        var row = new Entity("account", tenant)
        {
            ["new_istenant"] = new OptionSetValue(100000001),
            ["new_istesttenant"] = new OptionSetValue(scenario == "non-test-tenant" ? 100000000 : 100000001),
            ["new_tenantcode"] = scenario == "registration-unproven-code" ? "g202" : "g201",
            ["name"] = "帳戶教會",
            ["new_product"] = "GoodShepherd2",
            ["new_lifecyclestatus"] = new OptionSetValue(scenario switch
            {
                "brand-initial-trial" or "brand-initial-no-identity" or "brand-initial-no-logo" => 100000002,
                "brand-initial-pending" => 100000001,
                _ => 100000003
            }),
            ["new_logourl"] = scenario == "brand-mirror-mismatch" ? "https://synthetic.invalid/other.png" : neutralBrand || withoutLogo ? null : logo,
            ["statecode"] = new OptionSetValue(0),
            ["new_channelslot"] = new EntityReference("new_channelslot", slot),
            ["slot.new_channelslotid"] = new AliasedValue("new_channelslot", "new_channelslotid", slot),
            ["slot.new_tenant"] = new AliasedValue(scenario == "wrong-alias-source" ? "account" : "new_channelslot", "new_tenant",
                new EntityReference("account", scenario == "other-tenant-in-slot" ? Guid.NewGuid() : tenant)),
            ["slot.new_channel"] = new AliasedValue("new_channelslot", "new_channel", new EntityReference("new_linechannel", channel)),
            ["slot.new_slotstatus"] = new AliasedValue("new_channelslot", "new_slotstatus", new OptionSetValue(100000001)),
            ["slot.statecode"] = new AliasedValue("new_channelslot", "statecode", new OptionSetValue(0)),
            ["channel.new_linechannelid"] = new AliasedValue("new_linechannel", "new_linechannelid", channel),
            ["channel.new_channelid"] = new AliasedValue("new_linechannel", "new_channelid",
                scenario is "other-public-channel" or "registration-other-channel" ? "9991" : "1234"),
            ["channel.new_product"] = new AliasedValue("new_linechannel", "new_product", "GoodShepherd2"),
            ["channel.new_channeltype"] = new AliasedValue("new_linechannel", "new_channeltype", new OptionSetValue(100000001)),
            ["channel.new_channelstatus"] = new AliasedValue("new_linechannel", "new_channelstatus", new OptionSetValue(100000002)),
            ["channel.statecode"] = new AliasedValue("new_linechannel", "statecode", new OptionSetValue(0))
        };
        var releases = new List<string>();
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.Execute(It.IsAny<WhoAmIRequest>())).Returns(new WhoAmIResponse
        {
            Results = new ParameterCollection
            {
                ["OrganizationId"] = scenario == "other-organization" ? Guid.NewGuid() : organization,
                ["UserId"] = Guid.NewGuid(), ["BusinessUnitId"] = Guid.NewGuid()
            }
        });
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(request =>
        {
            var query = Assert.IsType<QueryExpression>(request);
            if (query.EntityName == "contact")
            {
                if (switches)
                {
                    if (query.LinkEntities.Count == 0)
                    {
                        Assert.Equal(2, query.TopCount);
                        Assert.Contains(query.Criteria.Conditions, condition => condition.AttributeName == "contactid" &&
                            Equals(Assert.Single(condition.Values), shared.Id));
                        return new EntityCollection([scenario == "switch-wrong-contact-owner" ? otherContact : shared]);
                    }
                    Assert.Contains(query.Criteria.Conditions, condition => condition.AttributeName == "new_lineid" &&
                        Equals(Assert.Single(condition.Values), sharedUser));
                    return new EntityCollection(scenario switch
                    {
                        "switch-disabled-alone" or "role-sync-disabled" => [],
                        "switch-disabled-other-active" => [otherContact],
                        "switch-own-only" => [shared],
                        _ => [shared, otherContact]
                    });
                }
                Assert.True(readsRoster);
                Assert.Empty(releases);
                Assert.Equal("contactid", Assert.Single(query.Orders).AttributeName);
                if (query.LinkEntities.Count == 0)
                {
                    Assert.Contains(query.Criteria.Conditions, condition => condition.AttributeName == "parentcustomerid" &&
                        Equals(Assert.Single(condition.Values), tenant));
                    return new EntityCollection([shared, sole]);
                }
                Assert.Contains(query.Criteria.Conditions, condition => condition.AttributeName == "new_lineid" &&
                    condition.Operator == ConditionOperator.In && condition.Values.Count == 2);
                return new EntityCollection(scenario == "roster-duplicate"
                    ? [shared, sole, shared]
                    : [shared, sole, otherContact]);
            }
            if (query.EntityName == "new_tenantsetting")
            {
                Assert.True(readsSettings);
                Assert.Equal(new object[] { tenant, SpeechMessageProducts.GoodShepherd.Core.TenantSettings.SettingKeys.ChurchIdentity },
                    query.Criteria.Conditions.Select(condition => Assert.Single(condition.Values)));
                Assert.Empty(releases);
                if (scenario == "brand-initial-no-identity") return new EntityCollection();
                return new EntityCollection([new Entity("new_tenantsetting", Guid.NewGuid())
                {
                    RowVersion = "42",
                    ["new_tenantid"] = new EntityReference("account", scenario == "brand-other-church" ? Guid.NewGuid() : tenant),
                    ["new_settingkey"] = SpeechMessageProducts.GoodShepherd.Core.TenantSettings.SettingKeys.ChurchIdentity,
                    ["new_settingversion"] = 2,
                    ["new_value"] = JsonSerializer.Serialize(new
                    {
                        version = 2,
                        value = new
                        {
                            churchName = "測試教會",
                            themeColor = "#2F5F4F",
                            logoUrl = neutralBrand || withoutLogo ? null : logo,
                            logoVersion = neutralBrand || withoutLogo ? null : hash,
                            logoSwapOperationId = neutralBrand || withoutLogo ? null : operation.ToString("N"),
                            themeSwapOperationId = changedTheme ? themeOperation.ToString("N") : null
                        }
                    })
                }]);
            }
            if (query.EntityName == "new_menuset")
            {
                if (switchVersion)
                {
                    Assert.Equal(["dispose", "dispose", "dispose"], releases);
                    Assert.Equal(new object[] { tenant, channel, operation.ToString("N") },
                        query.Criteria.Conditions.Select(condition => Assert.Single(condition.Values)));
                    return new EntityCollection([new Entity("new_menuset", Guid.NewGuid())
                    {
                        ["new_name"] = "測試會友宮格",
                        ["new_tenantid"] = new EntityReference("account", tenant),
                        ["new_channelid"] = new EntityReference("new_linechannel", channel),
                        ["new_menurole"] = "②",
                        ["new_templateversion"] = operation.ToString("N"),
                        ["new_richmenuid"] = readyMemberMenu,
                        ["new_menustate"] = new OptionSetValue(scenario == "switch-version-incomplete" ? 100000000 : 100000001)
                    }]);
                }
                if (scenario == "ledger-empty")
                {
                    Assert.Equal(new object[] { tenant, channel, "⑤", operation.ToString("N") },
                        query.Criteria.Conditions.Select(condition => Assert.Single(condition.Values)));
                    Assert.Equal(2, query.TopCount);
                    Assert.Empty(releases);
                    return new EntityCollection();
                }
                Assert.Equal("published", scenario);
                Assert.Equal(new object[] { tenant, channel },
                    query.Criteria.Conditions.Select(condition => Assert.Single(condition.Values)));
                Assert.Empty(releases);
                var menus = Enumerable.Range(0, 6).Select(index => new Entity("new_menuset", Guid.NewGuid())
                {
                    ["new_name"] = "測試宮格",
                    ["new_tenantid"] = new EntityReference("account", tenant),
                    ["new_channelid"] = new EntityReference("new_linechannel", channel),
                    ["new_menurole"] = "①",
                    ["new_templateversion"] = $"v{index}",
                    ["new_menustate"] = new OptionSetValue(100000000 + index)
                });
                return new EntityCollection(menus.ToList());
            }
            Assert.Equal("account", query.EntityName);
            Assert.Equal(readsBrand, query.ColumnSet.Columns.Contains("new_logourl"));
            Assert.Equal(readsBrand || registration, query.ColumnSet.Columns.Contains("new_tenantcode"));
            Assert.Equal(2, query.TopCount);
            Assert.Contains(query.Criteria.Conditions, condition =>
                registration
                    ? condition.AttributeName == "new_tenantcode" && Equals(Assert.Single(condition.Values), "g201")
                    : condition.AttributeName == "accountid" && Equals(Assert.Single(condition.Values), tenant));
            Assert.Equal("new_linechannel", Assert.Single(Assert.Single(query.LinkEntities).LinkEntities).LinkToEntityName);
            if (scenario == "switch-channel-moved" && releases.Count == 2)
                row["channel.new_channelid"] = new AliasedValue("new_linechannel", "new_channelid", "9991");
            return new EntityCollection(scenario switch
            {
                "duplicate" or "registration-duplicate" => [row, row],
                "registration-missing" => [],
                _ => [row]
            });
        });
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(current => current.Service).Returns(sdk.Object);
        lease.Setup(current => current.MarkFaulted()).Callback(() => releases.Add("fault"));
        lease.Setup(current => current.Dispose()).Callback(() => releases.Add("dispose"));
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(CancellationToken.None)).Returns(lease.Object);
        var deployment = new SchedulingOptions("GoodShepherd2", organization,
            "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true");
        var authority = new MenuJobChannelAuthority(manager.Object, deployment, new LiffOptions("12345", "1234", ""));
        var scope = new JobScope("GoodShepherd2", organization, tenant);
        if (scenario is "published" or "ledger-empty")
        {
            sdk.Setup(service => service.Execute(It.IsAny<RetrieveEntityRequest>()))
                .Returns(() => PublishedMetadata(releases));
        }
        if (switchVersion)
            sdk.Setup(service => service.Execute(It.IsAny<RetrieveEntityRequest>()))
                .Returns(() =>
                {
                    Assert.Equal(["dispose", "dispose", "dispose"], releases);
                    return PublishedMetadata([]);
                });
        if (readsSettings)
            sdk.Setup(service => service.Execute(It.Is<RetrieveEntityRequest>(request =>
                request.LogicalName == "new_tenantsetting" && !request.RetrieveAsIfPublished)))
                .Returns(() => PublishedSettingsMetadata(releases));

        if (scenario.StartsWith("host-cleanup", StringComparison.Ordinal))
        {
            var actual = new MenuJobChannel(channel, "1234");
            var line = new TestLineLease(scenario == "host-cleanup-wrong-owner" ? actual with { MessagingKey = "9999" } : actual);
            var factory = new TestLineFactory((job, route) =>
            {
                Assert.Equal(scope, job);
                Assert.Equal(actual, route);
                Assert.Equal(["dispose"], releases);
                return line;
            });
            var services = new MenuBuildJobOperations(authority, null!, null!, factory, null!,
                Options.Create(new MenuSetBudgetOptions()));
            var expected = scenario == "host-cleanup-wrong-channel" ? Guid.NewGuid() : channel;
            var command = new MenuJobCommand(MenuJobOperation.Cleanup, expected, Guid.NewGuid(), null, null);
            if (scenario == "host-cleanup")
            {
                var session = await services.OpenCleanupAsync(scope, command, operation, default);
                Assert.Equal((channel, tenant, operation), (session.ChannelId, session.ChurchId, session.TargetOperationId));
                Assert.Equal(0, line.Releases);
                await session.DisposeAsync();
                await session.DisposeAsync();
            }
            else
                await Assert.ThrowsAsync<InvalidOperationException>(() => services.OpenCleanupAsync(scope, command, operation, default));
            Assert.Equal(scenario == "host-cleanup-wrong-channel" ? 0 : 1, factory.Opens);
            Assert.Equal(factory.Opens, line.Releases);
            Assert.Equal(["dispose"], releases);
        }
        else if (roleSync)
        {
            var selection = new Mock<ICurrentTenantSelectionStore>(MockBehavior.Strict);
            if (scenario == "role-sync-other-selected")
                selection.Setup(store => store.GetAsync(scope.Product, "1234", sharedUser, default))
                    .ReturnsAsync(otherContact.Id);
            var roster = new MenuJobMemberRoster(authority, selection.Object);
            var channelReadback = new MenuJobChannel(channel, "1234");
            var command = new MenuJobCommand(MenuJobOperation.SwitchMember, channel, operation, shared.Id, MenuRole.ChannelDefault);
            var line = new TestLineLease(channelReadback);
            var factory = new TestLineFactory((actualScope, actualChannel) =>
            {
                Assert.True(disabled);
                Assert.Equal(scope, actualScope);
                Assert.Equal(channelReadback, actualChannel);
                Assert.Equal(5, releases.Count);
                return line;
            });
            var switchStep = new TestMemberSwitch((actualScope, actualChannel, actual, member, menuId, client) =>
            {
                Assert.Equal((scope, channelReadback, command), (actualScope, actualChannel, actual));
                Assert.Equal(new MenuJobSwitchMember(shared.Id, sharedUser, false), member);
                Assert.Null(menuId);
                Assert.Same(line.Client, client);
            });
            var operations = new MenuBuildJobOperations(authority, null!, roster, factory, switchStep,
                Options.Create(new MenuSetBudgetOptions()));
            var adapter = new RoleMenuSyncSwitch(roster, new MenuMemberSwitchOperation(authority, roster, "gs2.groupleader"),
                null!, operations);
            await adapter.ApplyAndConfirmAsync(scope, channelReadback, shared.Id, operation, default);
            Assert.All(releases, release => Assert.Equal("dispose", release));
            Assert.Equal(disabled ? 5 : 2, releases.Count);
            Assert.Equal(disabled ? 1 : 0, factory.Opens);
            Assert.Equal(factory.Opens, line.Releases);
            Assert.Equal(factory.Opens, switchStep.Calls);
        }
        else if (switches)
        {
            var selection = new Mock<ICurrentTenantSelectionStore>(MockBehavior.Strict);
            if (!disabled && scenario is not ("switch-wrong-contact-owner" or "switch-own-only"))
                selection.Setup(store => store.GetAsync(scope.Product, "1234", sharedUser, default))
                    .Callback(() => Assert.Equal(["dispose", "dispose"], releases))
                    .ReturnsAsync(scenario == "switch-other-selected" ? otherContact.Id : shared.Id);
            var expected = new MenuJobChannel(channel, "1234");
            var line = new TestLineLease(expected);
            var factory = new TestLineFactory((_, _) =>
            {
                Assert.Equal(switchVersion ? 4 : 3, releases.Count);
                Assert.All(releases, release => Assert.Equal("dispose", release));
                return line;
            });
            var command = new MenuJobCommand(MenuJobOperation.SwitchMember, channel, operation, shared.Id,
                disabled ? MenuRole.ChannelDefault : switchVersion ? MenuRole.Member : MenuRole.ServiceSuspendedMember);
            MenuSwitchCapacityTarget? target = switchVersion
                ? new MenuSwitchCapacityTarget(operation, scenario == "switch-version-quantity-mismatch" ? 2 : 1)
                : null;
            var opens = scenario is "switch-own-selected" or "switch-own-only" or "switch-disabled-alone" or
                "switch-line-operation-fault" or "switch-version-ready";
            var lineFault = scenario == "switch-line-operation-fault";
            var failure = new TimeoutException("合成 LINE 切換逾時");
            var memberSwitch = new TestMemberSwitch((job, route, request, member, menuId, client) =>
            {
                Assert.True(opens);
                Assert.Equal(scope, job);
                Assert.Equal(expected, route);
                Assert.Equal(command, request);
                Assert.Equal(new MenuJobSwitchMember(shared.Id, sharedUser, !disabled), member);
                Assert.Equal(switchVersion ? readyMemberMenu : null, menuId);
                Assert.Same(line.Client, client);
                if (lineFault)
                    throw failure;
            });
            var operations = new MenuBuildJobOperations(authority, null!, new MenuJobMemberRoster(authority, selection.Object),
                factory, memberSwitch, Options.Create(new MenuSetBudgetOptions()));
            if (lineFault)
                Assert.Same(failure, await Assert.ThrowsAsync<TimeoutException>(() =>
                    operations.ExecuteExistingAsync(scope, command, target, default)));
            else if (opens)
                await operations.ExecuteExistingAsync(scope, command, target, default);
            else
                await Assert.ThrowsAsync<InvalidOperationException>(() => operations.ExecuteExistingAsync(scope, command, target, default));
            Assert.Equal(opens ? 1 : 0, factory.Opens);
            Assert.Equal(factory.Opens, line.Releases);
            Assert.Equal(factory.Opens, memberSwitch.Calls);
        }
        else if (readsRoster)
        {
            var selection = new Mock<ICurrentTenantSelectionStore>(MockBehavior.Strict);
            if (!rosterFault)
                selection.Setup(store => store.GetAsync("GoodShepherd2", "1234", sharedUser, default))
                    .Callback(() => Assert.Equal(["dispose"], releases))
                    .ReturnsAsync(scenario == "roster-own-selected" ? shared.Id : otherContact.Id);
            var roster = new MenuJobMemberRoster(authority, selection.Object);
            var expected = new MenuJobChannel(channel, "1234");
            if (rosterFault)
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() => roster.ReadAsync(scope, expected, default));
                Assert.Equal(["fault", "dispose"], releases);
                selection.VerifyNoOtherCalls();
            }
            else
            {
                var result = await roster.ReadAsync(scope, expected, default);
                Assert.Contains(soleUser, result);
                Assert.Equal(scenario == "roster-own-selected", result.Contains(sharedUser));
                Assert.Equal(["dispose", "dispose"], releases);
                selection.Verify(store => store.GetAsync("GoodShepherd2", "1234", sharedUser, default), Times.Once);
                selection.VerifyNoOtherCalls();
            }
        }
        else if (registration)
        {
            var scopeResult = authority.ResolveRegistrationScope(scenario == "registration-invalid-code" ? "G201" : "g201", default);
            if (scenario == "registration-valid")
            {
                Assert.Equal(tenant, scopeResult!.Value.ChurchId);
                Assert.Equal(channel, scopeResult.Value.ChannelId);
            }
            else
                Assert.Null(scopeResult);
            Assert.Equal(scenario == "registration-invalid-code" ? [] : ["dispose"], releases);
        }
        else if (readsBrand)
        {
            var expected = scenario == "brand-channel-mismatch" ? Guid.NewGuid() : channel;
            var initial = neutralBrand || scenario is "brand-initial-trial" or "brand-initial-pending" or "brand-initial-after-theme";
            var intent = scenario switch
            {
                "brand-theme-no-logo" or "brand-theme-with-logo" => themeOperation,
                "brand-stale" => Guid.NewGuid(),
                _ => initial ? Guid.NewGuid() : operation
            };
            if (scenario is "brand-mirror-mismatch" or "brand-other-church")
            {
                Assert.Throws<InvalidOperationException>(() => authority.ReadLogoSwapBrand(scope, expected, intent, default));
                Assert.Equal(["fault", "dispose"], releases);
            }
            else
            {
                var result = initial
                    ? authority.ReadInitialBrand(scope, expected, intent, default)
                    : authority.ReadLogoSwapBrand(scope, expected, intent, default);
                Assert.Equal(["dispose"], releases);
                if (scenario is "brand-valid" or "brand-initial-trial")
                {
                    var brand = Assert.IsType<MenuJobBrand>(result);
                    Assert.Equal(new MenuJobChannel(channel, "1234"), brand.Channel);
                    Assert.Equal(("g201", "測試教會", "#2F5F4F", 2),
                        (brand.TenantCode, brand.ChurchName, brand.ThemeColor, brand.SettingsVersion));
                    var publishedLogo = Assert.IsType<SpeechMessage.Assets.PublicAsset>(brand.Logo);
                    Assert.Equal((logo, hash), (publishedLogo.Url.AbsoluteUri, publishedLogo.Sha256));
                    Assert.Equal(intent, brand.OperationId);
                    Assert.Equal(initial ? MenuSubscriptionStatus.Trial : MenuSubscriptionStatus.Regular, brand.Subscription);
                }
                else if (scenario is "brand-theme-no-logo" or "brand-theme-with-logo")
                {
                    var brand = Assert.IsType<MenuJobBrand>(result);
                    Assert.Equal(("#2F5F4F", intent, 2), (brand.ThemeColor, brand.OperationId, brand.SettingsVersion));
                    Assert.Equal(withoutLogo, brand.Logo is null);
                }
                else if (neutralBrand || scenario == "brand-initial-after-theme")
                {
                    var brand = Assert.IsType<MenuJobBrand>(result);
                    Assert.Null(brand.Logo);
                    Assert.Equal("#2F3C7E", brand.ThemeColor);
                    Assert.Equal(scenario == "brand-initial-no-identity" ? "帳戶教會" : "測試教會", brand.ChurchName);
                    Assert.Equal(intent, brand.OperationId);
                    Assert.Equal(scenario == "brand-initial-after-theme" ? MenuSubscriptionStatus.Regular : MenuSubscriptionStatus.Trial,
                        brand.Subscription);
                }
                else Assert.Null(result);
            }
        }
        else if (scenario is "other-organization" or "duplicate")
        {
            Assert.Throws<InvalidOperationException>(() => authority.ResolveCurrent(scope, CancellationToken.None));
            Assert.Equal(["fault", "dispose"], releases);
        }
        else
        {
            if (scenario == "published")
            {
                var inventory = Assert.IsType<MenuJobInventory>(
                    authority.ReadPublished(scope, channel, CancellationToken.None));
                Assert.Equal(new MenuJobChannel(channel, "1234"), inventory.Channel);
                Assert.Equal(new[]
                {
                    D365MenuSetState.Creating, D365MenuSetState.Ready, D365MenuSetState.Swapping,
                    D365MenuSetState.CleanupPending, D365MenuSetState.Cleaned, D365MenuSetState.Failed
                }, inventory.Menus.Select(menu => menu.State));
                Assert.All(inventory.Menus, menu =>
                {
                    Assert.Equal(tenant, menu.TenantId);
                    Assert.Equal(channel, menu.ChannelId);
                });
            }
            else if (scenario == "different-expected-channel")
                Assert.Null(authority.ReadPublished(scope, Guid.NewGuid(), CancellationToken.None));
            else if (scenario == "ledger-empty")
                Assert.Null(new D365MenuBuildLedger(authority, scope, new MenuJobChannel(channel, "1234"), operation)
                    .Read("⑤", CancellationToken.None));
            else if (scenario == "ledger-denied")
                Assert.Throws<InvalidOperationException>(() => new D365MenuBuildLedger(
                    authority, scope, new MenuJobChannel(Guid.NewGuid(), "1234"), operation)
                    .Read("⑤", CancellationToken.None));
            else if (scenario == "valid")
            {
                var result = authority.ResolveCurrent(scope, CancellationToken.None);
                Assert.Equal(new MenuJobChannel(channel, "1234"), result);
            }
            else
                Assert.Null(authority.ResolveCurrent(scope, CancellationToken.None));
            Assert.Equal(["dispose"], releases);
        }
        sdk.Verify(service => service.RetrieveMultiple(It.IsAny<QueryBase>()),
            scenario is "other-organization" or "registration-invalid-code" ? Times.Never() :
                Times.Exactly(switches ? (scenario switch
                    {
                        "switch-wrong-contact-owner" => 3,
                        "switch-other-selected" or "switch-disabled-other-active" => 4,
                        "role-sync-unbound" => 3,
                        "role-sync-other-selected" => 4,
                        "role-sync-disabled" => 9,
                        _ when switchVersion => 7,
                        _ => 5
                    }) : readsRoster ? (rosterFault ? 3 : 4) :
                    readsSettings || scenario is "published" or "ledger-empty" ? 2 : 1));
        sdk.Verify(service => service.Execute(It.IsAny<RetrieveEntityRequest>()),
            readsSettings || switchVersion || scenario is "published" or "ledger-empty" ? Times.Once() : Times.Never());
    }

    /// <summary>單案合成 LINE 租約，斷言只借用核對過的 client 與確定歸還，沒有網路傳輸。</summary>
    private sealed class TestLineLease(MenuJobChannel channel) : IMenuJobLineLease
    {
        /// <summary>由單案控制以注入錯誤公開鍵。</summary>
        public MenuJobChannel Channel => channel;
        /// <summary>沒有設定動作的 client，任何 SDK 呼叫立即讓測試失敗。</summary>
        public ILineMessagingClient Client { get; } = new Mock<ILineMessagingClient>(MockBehavior.Strict).Object;
        /// <summary>累計歸還次數，供測試檢查唯一所有權。</summary>
        public int Releases { get; private set; }
        /// <summary>只記錄歸還，無實體資源。</summary>
        public ValueTask DisposeAsync()
        {
            Releases++;
            return ValueTask.CompletedTask;
        }
        /// <summary>此測試只開啟及關閉工作，不能啟動查證或刪除。</summary>
        public Task ConfirmNoReferencesAsync(Guid originalOperation, IReadOnlySet<string> ids, CancellationToken ct) =>
            throw new InvalidOperationException("開啟工作時不可改動供應商資源。");
    }

    /// <summary>為單案測試回傳唯一合成租約，核對開啟前已歸還 Dataverse 租約。</summary>
    private sealed class TestLineFactory(Func<JobScope, MenuJobChannel, TestLineLease> open) : IMenuJobLineLeaseFactory
    {
        /// <summary>每次實際到達供應商入口才計數。</summary>
        public int Opens { get; private set; }
        /// <summary>在原作用範圍內交出合成租約，不建立任何背景工作。</summary>
        public Task<IMenuJobLineLease> OpenAsync(JobScope scope, MenuJobChannel channel, CancellationToken ct)
        {
            Opens++;
            return Task.FromResult<IMenuJobLineLease>(open(scope, channel));
        }
    }

    /// <summary>逐案核對轉交給單人切換的權威資料，替身不執行 LINE 或保留外部資源。</summary>
    private sealed class TestMemberSwitch(
        Action<JobScope, MenuJobChannel, MenuJobCommand, MenuJobSwitchMember, string?, ILineMessagingClient> verify)
        : IMenuMemberSwitchOperation
    {
        /// <summary>累計進入單人切換的次數，供測試檢查未授權時沒有呼叫。</summary>
        public int Calls { get; private set; }

        /// <summary>同步檢查傳入的工作、授權及資源歸屬，沒有背景操作或需釋放的狀態。</summary>
        public Task ExecuteAsync(JobScope scope, MenuJobChannel channel, MenuJobCommand command, MenuJobSwitchMember member,
            string? tenantMenuId, ILineMessagingClient line, CancellationToken ct)
        {
            Calls++;
            verify(scope, channel, command, member, tenantMenuId, line);
            return Task.CompletedTask;
        }
    }

    /// <summary>產生有正式主鍵、反向名額及作用範圍的合成會友列，只活在當次測試。</summary>
    private static Entity Contact(Guid church, string user, Guid channel)
    {
        var slot = Guid.NewGuid();
        return new Entity("contact", Guid.NewGuid())
        {
            ["new_lineid"] = user,
            ["parentcustomerid"] = new EntityReference("account", church),
            ["statecode"] = new OptionSetValue(0),
            ["tenant.accountid"] = new AliasedValue("account", "accountid", church),
            ["tenant.statecode"] = new AliasedValue("account", "statecode", new OptionSetValue(0)),
            ["tenant.new_istenant"] = new AliasedValue("account", "new_istenant", new OptionSetValue(100000001)),
            ["tenant.new_channelslot"] = new AliasedValue("account", "new_channelslot", new EntityReference("new_channelslot", slot)),
            ["slot.new_channelslotid"] = new AliasedValue("new_channelslot", "new_channelslotid", slot),
            ["slot.statecode"] = new AliasedValue("new_channelslot", "statecode", new OptionSetValue(0)),
            ["slot.new_slotstatus"] = new AliasedValue("new_channelslot", "new_slotstatus", new OptionSetValue(100000001)),
            ["slot.new_tenant"] = new AliasedValue("new_channelslot", "new_tenant", new EntityReference("account", church)),
            ["slot.new_channel"] = new AliasedValue("new_channelslot", "new_channel", new EntityReference("new_linechannel", channel))
        };
    }

    /// <summary>合成線 C 已發布的雙欄 Active 設定鍵，租約仍由本次查詢持有。</summary>
    private static RetrieveEntityResponse PublishedSettingsMetadata(List<string> releases)
    {
        Assert.Empty(releases);
        var metadata = new EntityMetadata { LogicalName = "new_tenantsetting" };
        var key = new EntityKeyMetadata
        {
            LogicalName = "new_ak_tenantsetting",
            KeyAttributes = ["new_tenantid", "new_settingkey"]
        };
        typeof(EntityKeyMetadata).GetProperty(nameof(key.EntityKeyIndexStatus))!.SetValue(key, EntityKeyIndexStatus.Active);
        typeof(EntityMetadata).GetProperty(nameof(metadata.Keys))!.SetValue(metadata, new[] { key });
        return new RetrieveEntityResponse { Results = new ParameterCollection { ["EntityMetadata"] = metadata } };
    }

    /// <summary>建立合成的已發布結構。兩次讀取與投影讀完前都使用同一租約。</summary>
    internal static RetrieveEntityResponse PublishedMetadata(List<string> releases)
    {
        Assert.Empty(releases);
        var metadata = new EntityMetadata { LogicalName = "new_menuset" };
        var key = new EntityKeyMetadata
        {
            LogicalName = "new_ak_menuset",
            KeyAttributes = ["new_tenantid", "new_channelid", "new_menurole", "new_templateversion"]
        };
        typeof(EntityKeyMetadata).GetProperty(nameof(key.EntityKeyIndexStatus))!.SetValue(key, EntityKeyIndexStatus.Active);
        typeof(EntityMetadata).GetProperty(nameof(metadata.Keys))!.SetValue(metadata, new[] { key });
        var states = new OptionSetMetadata();
        string[] labels = ["建立中", "已就緒", "換版中", "待清理", "已清理", "失敗"];
        for (var index = 0; index < labels.Length; index++)
            states.Options.Add(new OptionMetadata(new Label(labels[index], 1028), 100000000 + index));
        typeof(EntityMetadata).GetProperty(nameof(metadata.Attributes))!.SetValue(metadata, new AttributeMetadata[]
        {
            new PicklistAttributeMetadata { LogicalName = "new_menustate", OptionSet = states }
        });
        return new RetrieveEntityResponse { Results = new ParameterCollection { ["EntityMetadata"] = metadata } };
    }
}
