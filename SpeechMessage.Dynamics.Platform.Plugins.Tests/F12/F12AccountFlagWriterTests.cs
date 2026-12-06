/*
檔案整體說明
目的與定位：保護 CX-034 受限 F12 確認旗標的 Xrm 更新形狀與正式回執投影。
主要流程：以合成帳戶與同步 Action 上下文測試原 Lookup、版本、正式代碼與組織信任邊界。真 SDK UpdateRequest 必須帶 RowVersion 且只改旗標。
使用邊界與維護：每案使用獨立 mock，不建立遠端連線或背景資源。模擬錯誤回讀時應拋出，回滾由平台或外層合成事務所有者負責。
*/
using System;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Dynamics.Platform.Plugins.F12;
using Xunit;

namespace SpeechMessage.Dynamics.Platform.Plugins.Tests.F12;

/// <summary>確認旗標不得因 caller 提供其他列、錯 Lookup 或失敗回讀而產生正式回執。</summary>
public sealed class F12AccountFlagWriterTests
{
    /// <summary>寫前同一案件與版本且未設旗標時，唯一 update 只設測試旗標，成功投影正式新版本。</summary>
    [Theory]
    [InlineData("valid")]
    [InlineData("wrong-lookup")]
    [InlineData("unchanged-flag")]
    [InlineData("wrong-scope")]
    [InlineData("version-drift")]
    public void WritesOnlyTheFlagForTheExactOwnedAccount(string variation)
    {
        var accountId = Guid.NewGuid();
        var org = new Guid("ec4d281b-bbe7-f111-8cce-00155d007916");
        var app = Guid.NewGuid();
        var reservation = Guid.NewGuid();
        var create = Guid.NewGuid();
        var authorization = new F12Authorization("goodshepherd20", org, Guid.NewGuid(), Guid.NewGuid(), false, null);
        var scope = new F12Scope(app, "app-v1", "g115");
        var owned = new F12Account(accountId, app, scope.Code, "200", false)
        {
            ApplicationTable = "new_tenantapplication", ReservationId = reservation, CreateOperation = create,
        };
        var started = new DateTime(2026, 12, 6, 4, 0, 0, DateTimeKind.Utc);
        var parent = new F12Reservation(reservation, authorization, scope, Guid.NewGuid(), 1, started, started.AddMinutes(1))
        {
            State = F12State.Created, Account = owned, Generation = 2, CreateOperation = create,
        };
        var context = new Mock<IPluginExecutionContext>();
        context.SetupGet(x => x.IsInTransaction).Returns(true);
        context.SetupGet(x => x.OrganizationId).Returns(org);
        context.SetupGet(x => x.OrganizationName).Returns("goodshepherd20");
        context.SetupGet(x => x.InitiatingUserId).Returns(authorization.Operator);
        var service = new Mock<IOrganizationService>(MockBehavior.Strict);
        var previous = new Entity("account", accountId)
        {
            RowVersion = variation == "version-drift" ? "202" : "200",
            ["new_product"] = "GoodShepherd2",
            ["new_tenantcode"] = "g115",
            ["new_f12protectedcode"] = variation == "wrong-scope" ? "g116" : "g115",
            ["new_applicationid"] = new EntityReference(variation == "wrong-lookup" ? "contact" : "new_tenantapplication", app),
        };
        var current = new Entity("account", accountId) { RowVersion = "201" };
        foreach (var entry in previous.Attributes)
            current[entry.Key] = entry.Value;
        if (variation != "unchanged-flag")
            current["new_istesttenant"] = new OptionSetValue(100000001);
        service.SetupSequence(x => x.Retrieve("account", accountId, It.IsAny<ColumnSet>())).Returns(previous).Returns(current);
        if (variation is "valid" or "unchanged-flag")
        {
            service.Setup(x => x.Execute(It.IsAny<UpdateRequest>())).Callback<OrganizationRequest>(request =>
            {
                var update = Assert.IsType<UpdateRequest>(request);
                Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
                Assert.Equal(accountId, update.Target.Id);
                Assert.Equal("200", update.Target.RowVersion);
                var only = Assert.Single(update.Target.Attributes);
                Assert.Equal("new_istesttenant", only.Key);
                Assert.Equal(100000001, Assert.IsType<OptionSetValue>(only.Value).Value);
            }).Returns(new UpdateResponse());
        }

        if (variation != "valid")
        {
            Assert.Throws<InvalidOperationException>(() => F12AccountFlagWriter.Set(service.Object, context.Object, parent, owned));
            return;
        }

        var updated = F12AccountFlagWriter.Set(service.Object, context.Object, parent, owned);
        Assert.Equal(owned with { Version = "201", TestTenant = true }, updated);
    }
}
