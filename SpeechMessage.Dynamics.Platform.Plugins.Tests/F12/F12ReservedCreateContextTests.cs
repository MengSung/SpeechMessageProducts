/*
檔案整體說明
目的與定位：測試 CX-034 受限 F12 子 Create 的 Xrm 管線身分契約，保護原保留與預定主鍵。
主要流程：合成同步父子上下文以及最小帳戶投影，逐項變異父 Action、原操作者、跨組織、跨交易與原 Lookup，包含保留識別未授權、缺少及錯正式 GUID。受權條件完整時才可通過。
使用邊界與維護：Moq 只替代平台提供的唯讀上下文，各測試獨立持有實體及替身，無服務或連線。這些測試驗證本地拒絕判斷，不證明 D365 實際 Action 的管線形狀。
*/
using System;
using Microsoft.Xrm.Sdk;
using Moq;
using SpeechMessage.Dynamics.Platform.Plugins.F12;
using Xunit;

namespace SpeechMessage.Dynamics.Platform.Plugins.Tests.F12;

/// <summary>原父 Action 與同交易的管線身分是必須條件；外部提供的參數不能取代證據。</summary>
public sealed class F12ReservedCreateContextTests
{
    /// <summary>直接 SDK 呼叫及冒用父交易、操作者、帳戶或原案的輸入均不能通過。</summary>
    [Theory]
    [InlineData("valid", true)]
    [InlineData("direct", false)]
    [InlineData("different-message", false)]
    [InlineData("different-correlation", false)]
    [InlineData("different-organization", false)]
    [InlineData("different-executor", false)]
    [InlineData("different-originator", false)]
    [InlineData("outside-transaction", false)]
    [InlineData("different-application-table", false)]
    [InlineData("different-account", false)]
    [InlineData("legacy-flag", false)]
    [InlineData("wrong-shadow-key", false)]
    [InlineData("baseline-valid", true)]
    [InlineData("baseline-missing", false)]
    [InlineData("baseline-wrong-guid", false)]
    [InlineData("baseline-unapproved", false)]
    public void RequiresRealParentTransactionAndExactAccount(string variant, bool expected)
    {
        var org = new Guid("ec4d281b-bbe7-f111-8cce-00155d007916");
        var actor = Guid.NewGuid();
        var user = Guid.NewGuid();
        var correlation = Guid.NewGuid();
        var application = Guid.NewGuid();
        var reservation = Guid.NewGuid();
        var create = Guid.NewGuid();
        var accountId = Guid.NewGuid();
        var retained = variant is "baseline-valid" or "baseline-missing" or "baseline-wrong-guid";
        var auth = new F12Authorization("goodshepherd20", org, actor, Guid.NewGuid(), retained, retained ? "g001" : null);
        var scope = new F12Scope(application, "433", retained ? "g001" : "g101");
        var approved = new F12ApprovedApplication(application, scope.ApplicationVersion, "彩排基準合成教會")
        {
            RetainRehearsalBaseline = retained,
        };
        var hold = new F12Reservation(reservation, auth, scope, Guid.NewGuid(), 1, DateTime.UtcNow, DateTime.UtcNow)
        {
            Generation = 1,
            CreateOperation = create,
            Account = new F12Account(accountId, application, scope.Code, string.Empty, false)
            {
                ApplicationTable = "new_tenantapplication", ReservationId = reservation, CreateOperation = create,
            },
        };
        var parent = BuildContext(variant == "different-message" ? "Create" : "new_F12CreateReservedAccount",
            1, org, actor, user, variant == "different-correlation" ? Guid.NewGuid() : correlation);
        parent.SetupGet(value => value.Stage).Returns(30);
        var child = BuildContext("Create", 2,
            variant == "different-organization" ? Guid.NewGuid() : org,
            variant == "different-originator" ? Guid.NewGuid() : actor,
            variant == "different-executor" ? Guid.NewGuid() : user,
            correlation);
        child.SetupGet(value => value.Stage).Returns(20);
        child.SetupGet(value => value.PrimaryEntityName).Returns("account");
        child.SetupGet(value => value.IsInTransaction).Returns(variant != "outside-transaction");
        if (variant != "direct")
            child.SetupGet(value => value.ParentContext).Returns(parent.Object);
        var target = new Entity("account", variant == "different-account" ? Guid.NewGuid() : accountId)
        {
            ["new_applicationid"] = new EntityReference(
                variant == "different-application-table" ? "contact" : "new_tenantapplication", application),
            ["new_tenantcode"] = scope.Code,
            ["new_f12protectedcode"] = variant == "wrong-shadow-key" ? "g102" : scope.Code,
            ["name"] = approved.Label,
            ["new_istenant"] = new OptionSetValue(100000001),
            ["new_lifecyclestatus"] = new OptionSetValue(100000001),
            ["new_product"] = "GoodShepherd2",
        };
        if (variant == "legacy-flag")
            target["new_istesttenant"] = new OptionSetValue(100000001);

        if (variant is "baseline-valid" or "baseline-wrong-guid" or "baseline-unapproved")
            target["new_f12rehearsalbaselineid"] = (variant == "baseline-wrong-guid" ? Guid.NewGuid() : accountId).ToString("D");
        child.SetupGet(value => value.InputParameters).Returns(new ParameterCollection { ["Target"] = target });

        Assert.Equal(expected, F12ReservedCreateContext.Allows(child.Object, user, hold, approved));
    }

    /// <summary>建立只含平台已解析、當次操作所有的合成管線框架。</summary>
    private static Mock<IPluginExecutionContext> BuildContext(string message, int depth, Guid org, Guid actor, Guid executor, Guid correlation)
    {
        var context = new Mock<IPluginExecutionContext>();
        context.SetupGet(value => value.MessageName).Returns(message);
        context.SetupGet(value => value.Depth).Returns(depth);
        context.SetupGet(value => value.OrganizationId).Returns(org);
        context.SetupGet(value => value.OrganizationName).Returns("goodshepherd20");
        context.SetupGet(value => value.InitiatingUserId).Returns(actor);
        context.SetupGet(value => value.UserId).Returns(executor);
        context.SetupGet(value => value.CorrelationId).Returns(correlation);
        context.SetupGet(value => value.IsInTransaction).Returns(true);
        return context;
    }
}
