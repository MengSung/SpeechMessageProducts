/*
檔案整體說明
目的與定位：測驗 CX-034 受限父 Action 的保留列 CAS 投影，防止用一般更新取代 D365 版本條件。
主要流程：借用模擬的 IOrganizationService 觀察真 SDK UpdateRequest，變造錯組織、非交易、列版本、世代或讀回主鍵。
使用邊界與維護：每案自有 mock 與合成列，不連外，也不持有 SDK client。守門中的平台回傳、鎖與回滾為模型替身，實際能力另驗。
*/
using System;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Dynamics.Platform.Plugins.F12;
using Xunit;

namespace SpeechMessage.Dynamics.Platform.Plugins.Tests.F12;

/// <summary>由真 SDK 命令及精確讀回測試原子鎖列連接點。</summary>
public sealed class F12ReservationRowClaimTests
{
    /// <summary>保留 CAS 必須以原版本只更新世代，再用同一服務取得下一版本與原主鍵。</summary>
    [Fact]
    public void ClaimUsesVersionConditionalSdkUpdate()
    {
        var id = Guid.NewGuid();
        var org = new Guid("ec4d281b-bbe7-f111-8cce-00155d007916");
        var service = new Mock<IOrganizationService>(MockBehavior.Strict);
        service.Setup(x => x.Execute(It.IsAny<UpdateRequest>())).Callback<OrganizationRequest>(raw =>
        {
            var update = Assert.IsType<UpdateRequest>(raw);
            Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
            Assert.Equal("new_f12reservation", update.Target.LogicalName);
            Assert.Equal(id, update.Target.Id);
            Assert.Equal("123", update.Target.RowVersion);
            Assert.Equal(8, Assert.Single(update.Target.Attributes).Value);
        }).Returns(new UpdateResponse());
        service.Setup(x => x.Retrieve("new_f12reservation", id, It.IsAny<ColumnSet>()))
            .Returns(new Entity("new_f12reservation", id) { RowVersion = "124", ["new_generation"] = 8 });

        var actual = F12ReservationRowClaim.Run(service.Object, Context(org, true),
            new Entity("new_f12reservation", id) { RowVersion = "123", ["new_generation"] = 7 });
        Assert.Equal("124", actual.RowVersion);
        Assert.Equal(8, actual.GetAttributeValue<int>("new_generation"));
    }

    /// <summary>組織、交易或保留版本不合直接拒絕；SDK 不被借用。更新成功但錯讀回也不能授權後續。</summary>
    [Theory]
    [InlineData("foreign")]
    [InlineData("outside-transaction")]
    [InlineData("missing-version")]
    [InlineData("invalid-version")]
    [InlineData("exhausted")]
    [InlineData("wrong-readback")]
    [InlineData("same-version")]
    public void RejectsUnprovenClaim(string variant)
    {
        var id = Guid.NewGuid();
        var org = variant == "foreign" ? Guid.NewGuid() : new Guid("ec4d281b-bbe7-f111-8cce-00155d007916");
        var row = new Entity("new_f12reservation", id)
        {
            RowVersion = variant == "missing-version" ? null : variant == "invalid-version" ? "abc" : "123",
            ["new_generation"] = variant == "exhausted" ? int.MaxValue : 7,
        };
        var service = new Mock<IOrganizationService>(MockBehavior.Strict);
        if (variant is "wrong-readback" or "same-version")
        {
            service.Setup(x => x.Execute(It.IsAny<UpdateRequest>())).Returns(new UpdateResponse());
            service.Setup(x => x.Retrieve("new_f12reservation", id, It.IsAny<ColumnSet>()))
                .Returns(new Entity("new_f12reservation", variant == "wrong-readback" ? Guid.NewGuid() : id)
                {
                    RowVersion = variant == "same-version" ? "123" : "124", ["new_generation"] = 8,
                });
        }

        Assert.Throws<InvalidOperationException>(() => F12ReservationRowClaim.Run(service.Object,
            Context(org, variant != "outside-transaction"), row));
    }

    /// <summary>提供當輪固定組織的合成同步管線，以隔離 SDK 原子性與本檔授權判斷。</summary>
    private static IPluginExecutionContext Context(Guid organization, bool isInTransaction)
    {
        var context = new Mock<IPluginExecutionContext>();
        context.SetupGet(x => x.OrganizationId).Returns(organization);
        context.SetupGet(x => x.OrganizationName).Returns("goodshepherd20");
        context.SetupGet(x => x.IsInTransaction).Returns(isInTransaction);
        return context.Object;
    }
}
