/*
檔案整體說明
目的與定位：以發行組件同源的範圍守門外掛驗證額度快照與匿名問卷答案的同步新增契約。
主要流程：使用合成 SDK 事件注入缺欄、錯誤參照、錯誤複本與步驟錯配，核對固定拒絕訊息及有效事件放行。
資源與隔離：每案擁有自己的外掛、目標及替身，嚴格服務提供者僅交付本次上下文。沒有外部連線或背景工作，
案例返回後即放開參照。實機註冊與平台參照存在性仍須由 LiveGS2 獨立讀回。
*/
using System;
using Microsoft.Xrm.Sdk;
using Moq;
using SpeechMessage.Dynamics.Scope.Guards;
using Xunit;

namespace SpeechMessage.Dynamics.Platform.Plugins.Tests.TenantReferences;

/// <summary>分別驗證兩個步驟的欄位與父實體，避免錯誤設定或事件被誤判為一般缺值。</summary>
public sealed class ScopeGuardTests
{
    /// <summary>同一外掛先放行有效事件，再以獨立事件依次注入無效值，確保前次主鍵不會沿用並精確核對錯誤文字。</summary>
    [Theory]
    [InlineData("new_platformquotasnapshot", "new_channelid", "new_linechannel")]
    [InlineData("new_surveyanswer", "new_surveyid", "new_survey")]
    public void RequiresParentReference(string entity, string field, string parent)
    {
        var plugin = new ScopeGuardPlugin("{\"entity\":\"" + entity + "\"}");
        var valid = new Entity(entity) { [field] = new EntityReference(parent, Guid.NewGuid()) };
        plugin.Execute(Provider(valid, entity));

        var invalidTargets = new[]
        {
            new Entity(entity),
            new Entity(entity) { [field] = null },
            new Entity(entity) { [field] = Guid.NewGuid() },
            new Entity(entity) { [field] = new EntityReference(parent, Guid.Empty) },
            new Entity(entity) { [field] = new EntityReference("account", Guid.NewGuid()) }
        };
        foreach (var target in invalidTargets)
        {
            var error = Assert.Throws<InvalidPluginExecutionException>(() => plugin.Execute(Provider(target, entity)));
            Assert.Equal(field + " is required.", error.Message);
        }
    }

    /// <summary>即使提供有效問卷主鍵，配置與事件不一致、非同步或其他組織也必須在欄位判斷前拒絕。</summary>
    [Theory]
    [InlineData("organization")]
    [InlineData("copy")]
    [InlineData("async")]
    [InlineData("stage")]
    [InlineData("message")]
    [InlineData("primary")]
    [InlineData("target")]
    [InlineData("configuration")]
    public void RejectsWrongPipeline(string fault)
    {
        var plugin = new ScopeGuardPlugin(fault == "configuration"
            ? "{\"entity\":\"new_platformquotasnapshot\"}" : "{\"entity\":\"new_surveyanswer\"}");
        var target = new Entity(fault == "target" ? "new_platformquotasnapshot" : "new_surveyanswer")
        {
            ["new_surveyid"] = new EntityReference("new_survey", Guid.NewGuid())
        };
        var provider = Provider(target, fault == "primary" ? "new_platformquotasnapshot" : "new_surveyanswer", fault);
        var error = Assert.Throws<InvalidPluginExecutionException>(() => plugin.Execute(provider));
        Assert.Equal("Invalid scope pipeline.", error.Message);
    }

    /// <summary>相同父問卷的其他資料表及夾帶自訂欄名的設定都須在建構時拒絕，限制註冊清冊的適用範圍。</summary>
    [Theory]
    [InlineData("{\"entity\":\"new_surveyhandraise\"}")]
    [InlineData("{\"entity\":\"new_surveyanswer\",\"field\":\"new_channelid\"}")]
    [InlineData("")]
    public void RejectsUnknownConfiguration(string configuration)
    {
        var error = Assert.Throws<InvalidPluginExecutionException>(() => new ScopeGuardPlugin(configuration));
        Assert.Equal("Invalid scope configuration.", error.Message);
    }

    /// <summary>建立一次性合成上下文，只覆寫指定故障點。任何額外服務要求都會由嚴格替身立即拒絕。</summary>
    private static IServiceProvider Provider(Entity target, string primary, string fault = "")
    {
        var context = new Mock<IPluginExecutionContext>();
        context.SetupGet(x => x.OrganizationName).Returns(fault == "organization" ? "other" : "goodshepherd20");
        context.SetupGet(x => x.OrganizationId).Returns(fault == "copy" ? Guid.NewGuid() :
            new Guid("ec4d281b-bbe7-f111-8cce-00155d007916"));
        context.SetupGet(x => x.Mode).Returns(fault == "async" ? 1 : 0);
        context.SetupGet(x => x.Stage).Returns(fault == "stage" ? 20 : 10);
        context.SetupGet(x => x.MessageName).Returns(fault == "message" ? "Update" : "Create");
        context.SetupGet(x => x.PrimaryEntityName).Returns(primary);
        context.SetupGet(x => x.InputParameters).Returns(new ParameterCollection { ["Target"] = target });
        var provider = new Mock<IServiceProvider>(MockBehavior.Strict);
        provider.Setup(x => x.GetService(typeof(IPluginExecutionContext))).Returns(context.Object);
        return provider.Object;
    }
}
