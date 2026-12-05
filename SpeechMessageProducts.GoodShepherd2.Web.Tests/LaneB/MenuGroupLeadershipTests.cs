/*
檔案整體說明
目的與定位：驗證 C-038 小組長判斷的同教會範圍與兩個帶領來源一致性。
主要功能與流程：以合成 SDK 查詢回傳有效列、帶領人衝突、異教會、重複節點與不完整分頁。
使用邊界與維護：每案獨占替身和合成主鍵，不持有外部租約、連線、憑證或個資。斷言只有同教會、
兩個 Lookup 精確一致且有有效 F8 指派時取得小組長身分。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.LaneB;

/// <summary>模擬 C-038 的名單投影，檢查拒絕時不產生小組長決策。</summary>
public sealed class MenuGroupLeadershipTests
{
    /// <summary>只有兩種帶領來源一致且有有效 F8 指派才能授權，權威投影有異常一律中止。</summary>
    [Theory]
    [InlineData("valid", true)]
    [InlineData("valid", false)]
    [InlineData("empty", true)]
    [InlineData("mismatch", true)]
    [InlineData("reverse-mismatch", true)]
    [InlineData("foreign", true)]
    [InlineData("duplicate", true)]
    [InlineData("partial", true)]
    public void C038_ReadsBothLeadershipSourcesWithinChurch(string scenario, bool assigned)
    {
        var church = Guid.NewGuid();
        var contact = Guid.NewGuid();
        var node = Guid.NewGuid();
        var row = new Entity("list", Guid.NewGuid())
        {
            ["statecode"] = new OptionSetValue(0),
            ["new_contact_family_leader_list"] = new EntityReference("contact", scenario == "reverse-mismatch" ? Guid.NewGuid() : contact),
            ["new_pastoralnodeid"] = new EntityReference("new_pastoralnode", node),
            ["node.new_pastoralnodeid"] = new AliasedValue("new_pastoralnode", "new_pastoralnodeid", node),
            ["node.new_tenantid"] = new AliasedValue("new_pastoralnode", "new_tenantid",
                new EntityReference("account", scenario == "foreign" ? Guid.NewGuid() : church)),
            ["node.new_isactive"] = new AliasedValue("new_pastoralnode", "new_isactive", new OptionSetValue(100000001)),
            ["node.statecode"] = new AliasedValue("new_pastoralnode", "statecode", new OptionSetValue(0)),
            ["node.new_leadercontactid"] = new AliasedValue("new_pastoralnode", "new_leadercontactid",
                new EntityReference("contact", scenario == "mismatch" ? Guid.NewGuid() : contact))
        };
        var result = new EntityCollection { MoreRecords = scenario == "partial" };
        if (scenario != "empty") result.Entities.Add(row);
        if (scenario == "duplicate") result.Entities.Add(row);
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(s => s.RetrieveMultiple(It.IsAny<QueryExpression>())).Returns<QueryBase>(raw =>
        {
            var query = Assert.IsType<QueryExpression>(raw);
            Assert.Equal("list", query.EntityName);
            var link = Assert.Single(query.LinkEntities);
            Assert.Equal("new_pastoralnode", link.LinkToEntityName);
            Assert.Contains(link.LinkCriteria.Conditions,
                condition => condition.AttributeName == "new_tenantid" && Equals(Assert.Single(condition.Values), church));
            var alternatives = Assert.Single(query.Criteria.Filters);
            Assert.Equal(LogicalOperator.Or, alternatives.FilterOperator);
            Assert.Equal(2, alternatives.Conditions.Count);
            Assert.All(alternatives.Conditions, condition => Assert.Equal(contact, Assert.Single(condition.Values)));
            return result;
        });

        if (scenario is "valid" or "empty")
            Assert.Equal(scenario == "valid" && assigned,
                MenuGroupLeadership.Read(sdk.Object, church, contact, assigned, default));
        else
            Assert.Throws<InvalidOperationException>(() => MenuGroupLeadership.Read(sdk.Object, church, contact, assigned, default));
        sdk.Verify(s => s.RetrieveMultiple(It.IsAny<QueryExpression>()), Times.Once);
    }
}
