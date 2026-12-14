/*
檔案整體說明
目的與定位：驗證獨立 F12 組件公開的同步父動作只借用平台給定的執行者，跨組織、重入、錯版或同一主體不得讀回合。
測試範圍：每案重新建立合成管線，以嚴格服務替身檢查執行者識別，並注入不符的 WhoAmI 回覆。拒絕後輸出須維持空白。
使用邊界與維護：只驗證產品入口與服務選取，不主張真實註冊、角色或回滾成功。測試持有各自參數和替身至該案結束，
沒有連線、登入資料、背景工作或共享可變內容。若日後改動傳輸契約，應同步核對下列固定五個保留參數。
*/
using System;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Moq;
using SpeechMessage.Dynamics.F12.Plugins;
using SpeechMessage.Dynamics.Platform.Plugins.F12;
using Xunit;

namespace SpeechMessage.Dynamics.Platform.Plugins.Tests.F12;

/// <summary>直接執行公開入口，證明管線拒絕早於服務借用，核身失敗早於任何資料存取。</summary>
public sealed class F12ParentV2PluginTests
{
    /// <summary>只在合法雙主體管線取得一次執行者服務。錯誤身分不得洩漏至錯誤訊息，且任何失敗都不發布回執。</summary>
    [Theory]
    [InlineData("organization")]
    [InlineData("nested")]
    [InlineData("version")]
    [InlineData("same")]
    [InlineData("caller")]
    public void RejectsInvalidPipelineOrActualCaller(string fault)
    {
        var executor = Guid.NewGuid();
        var output = new ParameterCollection();
        var context = new Mock<IPluginExecutionContext>();
        context.SetupGet(c => c.UserId).Returns(executor);
        context.SetupGet(c => c.InitiatingUserId).Returns(fault == "same" ? executor : Guid.NewGuid());
        context.SetupGet(c => c.OrganizationName).Returns(F12Organization.Name);
        context.SetupGet(c => c.OrganizationId).Returns(fault == "organization" ? Guid.NewGuid() : F12Organization.Id);
        context.SetupGet(c => c.Stage).Returns(30);
        context.SetupGet(c => c.IsInTransaction).Returns(true);
        context.SetupGet(c => c.Depth).Returns(fault == "nested" ? 2 : 1);
        context.SetupGet(c => c.CorrelationId).Returns(Guid.NewGuid());
        context.SetupGet(c => c.MessageName).Returns("new_F12ReserveAccount");
        context.SetupGet(c => c.OutputParameters).Returns(output);
        context.SetupGet(c => c.InputParameters).Returns(new ParameterCollection
        {
            ["WireVersion"] = fault == "version" ? "1" : "2",
            ["ApplicationId"] = Guid.NewGuid().ToString("D"),
            ["OperationId"] = Guid.NewGuid().ToString("D"),
            ["TenantCode"] = "g111",
            ["ApplicationVersion"] = "1"
        });
        var provider = new Mock<IServiceProvider>(MockBehavior.Strict);
        provider.Setup(p => p.GetService(typeof(IPluginExecutionContext))).Returns(context.Object);
        var factory = new Mock<IOrganizationServiceFactory>(MockBehavior.Strict);
        provider.Setup(p => p.GetService(typeof(IOrganizationServiceFactory))).Returns(factory.Object);
        var service = new Mock<IOrganizationService>(MockBehavior.Strict);
        factory.Setup(f => f.CreateOrganizationService(executor)).Returns(service.Object);
        service.Setup(s => s.Execute(It.IsAny<WhoAmIRequest>())).Returns(new WhoAmIResponse
        {
            Results = { ["OrganizationId"] = F12Organization.Id, ["UserId"] = Guid.NewGuid() }
        });

        var error = Assert.Throws<InvalidPluginExecutionException>(() => new F12ParentV2Plugin().Execute(provider.Object));
        Assert.Equal("GS2_F12_PARENT_V2_REJECTED", error.Message);
        Assert.Empty(output);
        var count = fault == "caller" ? Times.Once() : Times.Never();
        factory.Verify(f => f.CreateOrganizationService(executor), count);
        service.Verify(s => s.Execute(It.IsAny<WhoAmIRequest>()), count);
        service.VerifyNoOtherCalls();
        factory.VerifyNoOtherCalls();
    }
}
