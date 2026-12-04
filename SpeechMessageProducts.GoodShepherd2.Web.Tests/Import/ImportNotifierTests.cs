/*
檔案整體說明
目的與定位：驗證 G1-8 完成通知從權威教會角色建立唯一 LINE 收件清冊。
主要流程：以合成 SDK join 結果注入多個有效管理指派、他教會資料與重複 LINE ID，
斷言清冊按 LINE ID 排序、保留正式身分且遇範圍衝突整批拒絕。
使用邊界與維護：每個案例只用記憶體 Entity、查詢與假 SDK，無連線、原始輸入、秘密或外部傳輸。
固定當案 GUID 與收件值由測試本身擁有，例外測試也不持有資料資源。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessageProducts.GoodShepherd2.Web.Import;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Import;

/// <summary>以合成 join 保護管理員收件清冊的範圍及唯一 ID。</summary>
public sealed class ImportNotifierTests
{
    private static readonly string FirstUser = "U" + new string('a', 32);
    private static readonly string SecondUser = "U" + new string('b', 32);

    /// <summary>只取同一教會的有效管理員，順序穩定且同一 Contact 多個管理指派只收到一次。</summary>
    [Fact]
    public void ReadRecipients_UsesStableTenantRoster()
    {
        var tenant = Guid.NewGuid();
        var firstContact = Guid.NewGuid();
        var secondContact = Guid.NewGuid();
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>()))
            .Returns((QueryBase query) =>
            {
                var expression = Assert.IsType<QueryExpression>(query);
                Assert.Equal("new_roleassignment", expression.EntityName);
                var role = Assert.Single(expression.LinkEntities, item => item.LinkToEntityName == "new_role");
                var contact = Assert.Single(expression.LinkEntities, item => item.LinkToEntityName == "contact");
                Assert.Contains(role.LinkCriteria.Conditions, condition =>
                    condition.AttributeName == "new_tenantid" && Equals(tenant, condition.Values[0]));
                Assert.Contains(contact.LinkCriteria.Conditions, condition =>
                    condition.AttributeName == "parentcustomerid" && Equals(tenant, condition.Values[0]));
                return new EntityCollection([Row(tenant, secondContact, SecondUser),
                    Row(tenant, firstContact, FirstUser), Row(tenant, firstContact, FirstUser)]);
            });
        Assert.Equal<string>([FirstUser, SecondUser], ImportNotifier.ReadRecipients(sdk.Object, tenant, CancellationToken.None));
    }

    /// <summary>SDK 越租戶投影與兩筆 Contact 指向同一 LINE ID 均整批拒絕。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReadRecipients_RejectsForeignOrConflictingIdentity(bool foreign)
    {
        var tenant = Guid.NewGuid();
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>())).Returns(new EntityCollection(
            [Row(tenant, Guid.NewGuid(), FirstUser), Row(foreign ? Guid.NewGuid() : tenant, Guid.NewGuid(), FirstUser)]));
        Assert.Throws<InvalidOperationException>(() => ImportNotifier.ReadRecipients(sdk.Object, tenant, CancellationToken.None));
    }

    /// <summary>組合獨立假指派列，join 全部帶正式身分、租戶及狀態。</summary>
    internal static Entity Row(Guid tenant, Guid contact, string line, Guid? roleId = null)
    {
        var role = roleId ?? Guid.NewGuid();
        var parent = new EntityReference("account", tenant);
        return new Entity("new_roleassignment", Guid.NewGuid())
        {
            ["statecode"] = new OptionSetValue(0),
            ["new_roleid"] = new EntityReference("new_role", role),
            ["new_contactid"] = new EntityReference("contact", contact),
            ["role.new_roleid"] = new AliasedValue("new_role", "new_roleid", role),
            ["role.new_tenantid"] = new AliasedValue("new_role", "new_tenantid", parent),
            ["role.new_isadmin"] = new AliasedValue("new_role", "new_isadmin", new OptionSetValue(100000001)),
            ["role.statecode"] = new AliasedValue("new_role", "statecode", new OptionSetValue(0)),
            ["contact.contactid"] = new AliasedValue("contact", "contactid", contact),
            ["contact.parentcustomerid"] = new AliasedValue("contact", "parentcustomerid", parent),
            ["contact.statecode"] = new AliasedValue("contact", "statecode", new OptionSetValue(0)),
            ["contact.new_lineid"] = new AliasedValue("contact", "new_lineid", line)
        };
    }
}
