/*
檔案整體說明
目的與定位：驗證 G1-6 撤銷 F8 管理指派前，以正式指派、會友與角色判斷是否還有可管理本教會的人。
主要功能與流程：合成 SDK 交付完整或分頁未完成的管理員指派，注入異教會、停用會友及重複資料。
斷言最後一筆不能撤銷，另一筆有效同教會指派可通過，錯誤資料不被當成有效的替代指派。
使用邊界與維護：所有 GUID 及 SDK 替身由案例持有。讀取同步返回，沒有遠端連線、交易或背景資源。
離線測試只證明候選驗證，正式撤權仍需同交易驗證版本。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Settings;

/// <summary>保護最後一位管理員判斷的正式資料列與教會邊界。</summary>
public sealed class RoleRevocationGuardTests
{
    /// <summary>完整名冊扣除指定指派後，必須仍有有效管理員，異常來源不得授權寫入。</summary>
    [Theory]
    [InlineData("last")]
    [InlineData("eligible")]
    [InlineData("same-contact")]
    [InlineData("foreign-contact")]
    [InlineData("disabled-contact")]
    [InlineData("duplicate")]
    [InlineData("duplicate-contact-role")]
    [InlineData("partial")]
    public void Roles_RemoveLastAdmin_Rejected(string scenario)
    {
        var church = Guid.NewGuid();
        var target = Guid.NewGuid();
        var member = Guid.NewGuid();
        var role = Guid.NewGuid();
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        var original = Row(target, member, role);
        var other = Row(scenario == "duplicate" ? target : Guid.NewGuid(),
            scenario is "same-contact" or "duplicate-contact-role" ? member : Guid.NewGuid(),
            scenario == "duplicate-contact-role" ? role : Guid.NewGuid());
        if (scenario == "foreign-contact")
            other["member.parentcustomerid"] = new AliasedValue("contact", "parentcustomerid", new EntityReference("account", Guid.NewGuid()));
        if (scenario == "disabled-contact")
            other["member.statecode"] = new AliasedValue("contact", "statecode", new OptionSetValue(1));
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryExpression>())).Returns<QueryBase>(request =>
        {
            var query = Assert.IsType<QueryExpression>(request);
            Assert.Equal("new_roleassignment", query.EntityName);
            Assert.Contains(query.LinkEntities, link => link.LinkToEntityName == "new_role" &&
                link.LinkCriteria.Conditions.Any(condition => condition.AttributeName == "new_tenantid" &&
                    Equals(Assert.Single(condition.Values), church)));
            Assert.Contains(query.LinkEntities, link => link.LinkToEntityName == "contact" &&
                link.LinkCriteria.Conditions.Any(condition => condition.AttributeName == "parentcustomerid" &&
                    Equals(Assert.Single(condition.Values), church)));
            return new EntityCollection(scenario == "last" ? [original] : [original, other])
            {
                MoreRecords = scenario == "partial"
            };
        });

        void Check() => RoleRevocationGuard.RequireRemainingAdministrator(sdk.Object, church, target, default);
        if (scenario is "eligible" or "same-contact")
            Check();
        else if (scenario == "last")
            Assert.Throws<LastChurchAdministratorException>(Check);
        else
            Assert.Throws<InvalidOperationException>(Check);
        sdk.VerifyAll();

        Entity Row(Guid assignmentId, Guid contactId, Guid roleId) => new("new_roleassignment", assignmentId)
        {
            ["new_contactid"] = new EntityReference("contact", contactId),
            ["new_roleid"] = new EntityReference("new_role", roleId),
            ["statecode"] = new OptionSetValue(0),
            ["member.contactid"] = new AliasedValue("contact", "contactid", contactId),
            ["member.parentcustomerid"] = new AliasedValue("contact", "parentcustomerid", new EntityReference("account", church)),
            ["member.statecode"] = new AliasedValue("contact", "statecode", new OptionSetValue(0)),
            ["role.new_roleid"] = new AliasedValue("new_role", "new_roleid", roleId),
            ["role.new_tenantid"] = new AliasedValue("new_role", "new_tenantid", new EntityReference("account", church)),
            ["role.new_isadmin"] = new AliasedValue("new_role", "new_isadmin", new OptionSetValue(100000001)),
            ["role.statecode"] = new AliasedValue("new_role", "statecode", new OptionSetValue(0))
        };
    }
}
