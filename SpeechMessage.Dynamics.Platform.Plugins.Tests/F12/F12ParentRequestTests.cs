/*
檔案整體說明
目的與定位：以合成的 Xrm 父 Action 管線驗證 CX-034 的固定訊息、輸入型別和正式組織約束。
主要流程：建立合法同案建戶參數，逐案加入假授權、變動訊息、非同步或錯欄／版次型別，確認皆在任何持久化前拒絕。
使用邊界與維護：每個測試擁有自己的 Mock 和 ParameterCollection，不連 D365、無背景工作或持久狀態。
測試只證平台參數解析與命令邊界。實際 Custom API 上的角色、時鐘、交易、登錄及精確清理另有事證。
*/
using System;
using Microsoft.Xrm.Sdk;
using Moq;
using SpeechMessage.Dynamics.Platform.Plugins.F12;
using Xunit;

namespace SpeechMessage.Dynamics.Platform.Plugins.Tests.F12;

/// <summary>拒絕從 caller 取執行身分、權限、回合或時鐘；只解析固定業務識別。</summary>
public sealed class F12ParentRequestTests
{
    /// <summary>合法父上下文只能解析同一原案、保留 ID、版本、代碼及原建戶操作。</summary>
    [Fact]
    public void ReadsOnlyTheOriginalBusinessRequest()
    {
        var context = Context("none");
        var result = F12ParentRequest.Read(context.Object);
        Assert.Equal(F12ParentVerb.Create, result.Verb);
        Assert.Equal((Guid)context.Object.InputParameters["ApplicationId"], result.Scope.ApplicationId);
        Assert.Equal("1002", result.Scope.ApplicationVersion);
        Assert.Equal("g001", result.Scope.Code);
        Assert.Equal((Guid)context.Object.InputParameters["ReservationId"], result.ReservationId);
        Assert.Equal(2, result.Generation);
        Assert.Equal((Guid)context.Object.InputParameters["OperationId"], result.Operation);
        Assert.Equal(Guid.Empty, result.AccountId);
    }

    /// <summary>逐案變造單一必要守門，防止普通 Host、錯組織或假參數掉進受限建戶路徑。</summary>
    [Theory]
    [InlineData("external-message")]
    [InlineData("unprefixed-message")]
    [InlineData("wrong-organization")]
    [InlineData("outside-transaction")]
    [InlineData("async")]
    [InlineData("nested")]
    [InlineData("wrong-stage")]
    [InlineData("unauthenticated")]
    [InlineData("unvalidated-clock")]
    [InlineData("input-actor")]
    [InlineData("input-round")]
    [InlineData("stolen-generation")]
    [InlineData("alternate-code-spelling")]
    [InlineData("unexpected-version")]
    [InlineData("wrong-action-case")]
    public void RejectsUntrustedContextAndNoncanonicalArguments(string fault)
    {
        var context = Context(fault);
        Assert.Throws<InvalidOperationException>(() => F12ParentRequest.Read(context.Object));
    }

    /// <summary>合成資料只提供固定平台上下文及本案例獨占的輸入。</summary>
    private static Mock<IPluginExecutionContext> Context(string fault)
    {
        var request = new Mock<IPluginExecutionContext>();
        var parameters = new ParameterCollection
        {
            ["ApplicationId"] = Guid.NewGuid(), ["ApplicationVersion"] = "1002", ["TenantCode"] = "g001",
            ["ReservationId"] = Guid.NewGuid(), ["Generation"] = 2, ["OperationId"] = Guid.NewGuid(),
        };
        switch (fault)
        {
            case "unvalidated-clock": parameters["Utc"] = DateTime.UtcNow; break;
            case "input-actor": parameters["Operator"] = Guid.NewGuid(); break;
            case "input-round": parameters["Round"] = Guid.NewGuid(); break;
            case "stolen-generation": parameters["Generation"] = 2L; break;
            case "alternate-code-spelling": parameters["TenantCode"] = "G001"; break;
            case "unexpected-version": parameters["ApplicationVersion"] = " 1002"; break;
        }

        request.SetupGet(context => context.InputParameters).Returns(parameters);
        request.SetupGet(context => context.MessageName).Returns(fault switch
        {
            "external-message" => "Create",
            "unprefixed-message" => "F12CreateReservedAccount",
            "wrong-action-case" => "new_f12createreservedaccount",
            _ => "new_F12CreateReservedAccount"
        });
        request.SetupGet(context => context.OrganizationName).Returns("goodshepherd20");
        request.SetupGet(context => context.OrganizationId).Returns(fault == "wrong-organization" ? Guid.NewGuid() :
            new Guid("ec4d281b-bbe7-f111-8cce-00155d007916"));
        request.SetupGet(context => context.InitiatingUserId).Returns(fault == "unauthenticated" ? Guid.Empty : Guid.NewGuid());
        request.SetupGet(context => context.UserId).Returns(Guid.NewGuid());
        request.SetupGet(context => context.CorrelationId).Returns(Guid.NewGuid());
        request.SetupGet(context => context.IsInTransaction).Returns(fault != "outside-transaction");
        request.SetupGet(context => context.Mode).Returns(fault == "async" ? 1 : 0);
        request.SetupGet(context => context.Depth).Returns(fault == "nested" ? 2 : 1);
        request.SetupGet(context => context.Stage).Returns(fault == "wrong-stage" ? 20 : 30);
        return request;
    }
}
