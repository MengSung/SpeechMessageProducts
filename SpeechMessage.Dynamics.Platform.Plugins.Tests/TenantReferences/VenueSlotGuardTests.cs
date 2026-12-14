/*
檔案整體說明
目的與定位：驗證好牧人測試組織場地時段鎖的同步新增守門。用與發行組件同源的外掛及合成 SDK 上下文，
測試範圍：注入缺查閱、錯目標、空主鍵、錯複本及非同步管線，除唯一有效參照外全部必須拒絕。
資源與隔離：各案例自行建立上下文與 Target，嚴格替身只借用該上下文，不借用組織服務、不寫入資料。
案例完成後無快取或外部資源；離線結果只證明守門邏輯，註冊與交易外清理另以 LiveGS2 讀回。
*/
using System;
using Microsoft.Xrm.Sdk;
using Moq;
using SpeechMessage.Dynamics.Venue.Guards;
using Xunit;

namespace SpeechMessage.Dynamics.Platform.Plugins.Tests.TenantReferences;

/// <summary>用獨立事件驗證登入複本、資料表、事件階段及必要場地主鍵，拒絕時只傳固定欄名。</summary>
public sealed class VenueSlotGuardTests
{
    /// <summary>只有正確複本的同步建立且具非空場地參照可成功，任何隱式資料存取都由嚴格替身拒絕。</summary>
    [Theory]
    [InlineData("valid")]
    [InlineData("missing")]
    [InlineData("empty")]
    [InlineData("wrong-table")]
    [InlineData("wrong-copy")]
    [InlineData("asynchronous")]
    public void RequiresVenueReference(string scenario)
    {
        var target = new Entity("new_venueslotlock");
        if (scenario != "missing")
            target["new_venueid"] = new EntityReference(scenario == "wrong-table" ? "account" : "new_venue",
                scenario == "empty" ? Guid.Empty : Guid.NewGuid());
        var context = new Mock<IPluginExecutionContext>();
        context.SetupGet(x => x.OrganizationId).Returns(scenario == "wrong-copy" ? Guid.NewGuid() :
            new Guid("ec4d281b-bbe7-f111-8cce-00155d007916"));
        context.SetupGet(x => x.OrganizationName).Returns("goodshepherd20");
        context.SetupGet(x => x.Mode).Returns(scenario == "asynchronous" ? 1 : 0);
        context.SetupGet(x => x.Stage).Returns(10);
        context.SetupGet(x => x.MessageName).Returns("Create");
        context.SetupGet(x => x.PrimaryEntityName).Returns(target.LogicalName);
        context.SetupGet(x => x.InputParameters).Returns(new ParameterCollection { ["Target"] = target });
        var provider = new Mock<IServiceProvider>(MockBehavior.Strict);
        provider.Setup(x => x.GetService(typeof(IPluginExecutionContext))).Returns(context.Object);
        var plugin = new VenueSlotGuardPlugin("{\"entity\":\"new_venueslotlock\"}");
        if (scenario == "valid")
            plugin.Execute(provider.Object);
        else
            Assert.Throws<InvalidPluginExecutionException>(() => plugin.Execute(provider.Object));
    }
}
