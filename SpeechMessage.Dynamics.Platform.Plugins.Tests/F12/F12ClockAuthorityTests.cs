/*
檔案整體說明
目的與定位：驗 CX-034 F12 權威時間在跨程序同一啟動階段的單調到期契約。
主要流程：用固定 UTC、節點、啟動階段、單調刻度與外部已提交高水位建立兩份合成觀察；
各案只改一項時間來源，確保時鐘回退、節點切換、證據過期或缺持久高水位皆守門。嚴格 SDK 替身另驗固定錨點查詢形狀、原始傳輸錯誤與無寫入。
使用邊界與維護：不使用主機實際時鐘、環境變數、計時器、網路或共享狀態。測試只驗唯讀 SDK 投影與純值判定，
不能證明正式節點取得真正啟動身分或跨程序單調取樣。
*/
using System;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Dynamics.Platform.Plugins.F12;
using Xunit;

namespace SpeechMessage.Dynamics.Platform.Plugins.Tests.F12;

/// <summary>同節點同啟動的單調來源可以前進，過期或不一致的取樣不能復活保留。</summary>
public sealed class F12ClockAuthorityTests
{
    private static readonly DateTime Anchor = new(2026, 12, 6, 7, 0, 0, DateTimeKind.Utc);

    /// <summary>刻度與時間換算依權威基準，系統 UTC 有小誤差仍不得伸長到期時間。</summary>
    [Fact]
    public void ReturnsAuthoritativeMonotonicTime()
    {
        var boot = Guid.NewGuid();
        var fence = Evidence(boot);
        var observation = Observe(boot);
        var result = F12ClockAuthority.Read(fence, observation);
        Assert.Equal(fence.Epoch, result.Epoch);
        Assert.Equal(Anchor.AddSeconds(30), result.Utc);
    }

    /// <summary>只變造第一個會拒絕的條件。不信任牆鐘倒退、節點／boot 相似、過期或低於持久高水位的觀察。</summary>
    [Theory]
    [InlineData("node")]
    [InlineData("boot")]
    [InlineData("frequency")]
    [InlineData("old-tick")]
    [InlineData("clock-skew")]
    [InlineData("wall-regression")]
    [InlineData("highwater")]
    [InlineData("expired")]
    [InlineData("non-utc")]
    public void RefusesUnprovenTime(string fault)
    {
        var boot = Guid.NewGuid();
        var fence = Evidence(boot);
        var sample = Observe(boot);
        switch (fault)
        {
            case "node": sample = sample with { Node = "OtherServer" }; break;
            case "boot": sample = sample with { Boot = Guid.NewGuid() }; break;
            case "frequency": sample = sample with { Frequency = 2000 }; break;
            case "old-tick": sample = sample with { Counter = fence.AnchorCounter - 1 }; break;
            case "clock-skew": sample = sample with { WallUtc = sample.WallUtc.AddSeconds(5) }; break;
            case "wall-regression": sample = sample with { WallUtc = Anchor.AddSeconds(28) }; break;
            case "highwater": fence = fence with { CommittedHighWaterUtc = Anchor.AddSeconds(31) }; break;
            case "expired": fence = fence with { ValidThroughUtc = Anchor.AddSeconds(30) }; break;
            case "non-utc": sample = sample with { WallUtc = DateTime.SpecifyKind(sample.WallUtc, DateTimeKind.Unspecified) }; break;
        }

        Assert.Throws<InvalidOperationException>(() => F12ClockAuthority.Read(fence, sample));
    }

    /// <summary>只取固定節點的一份正式列。缺欄、查詢截斷、錯節點或超出整數範圍均拒絕；SDK 故障保留原例外。</summary>
    [Theory]
    [InlineData("valid")]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("page")]
    [InlineData("different-host")]
    [InlineData("no-id")]
    [InlineData("no-high-water")]
    [InlineData("wrong-type")]
    [InlineData("counter-overflow")]
    [InlineData("counter-spaces")]
    [InlineData("invalid-boot")]
    [InlineData("timeout")]
    public void ReadsOnlyOneCommittedAnchor(string fault)
    {
        var boot = Guid.NewGuid();
        var row = new Entity("new_f12clockauthority", fault == "no-id" ? Guid.Empty : Guid.NewGuid())
        {
            ["new_name"] = "D365APP01",
            ["new_host"] = fault == "different-host" ? "D365APP02" : "D365APP01",
            ["new_bootidentity"] = fault == "invalid-boot" ? boot.ToString("N") : boot.ToString("D"),
            ["new_epoch"] = fault == "wrong-type" ? (object)"7" : 7,
            ["new_anchorutc"] = Anchor,
            ["new_anchorticks"] = fault == "counter-overflow" ? "9223372036854775808" :
                fault == "counter-spaces" ? " 1000" : "1000",
            ["new_tickfrequency"] = "1000",
            ["new_highwaterutc"] = Anchor.AddSeconds(29),
            ["new_validthroughutc"] = Anchor.AddMinutes(1),
            ["new_maxwallskewms"] = 2000,
        };
        if (fault == "no-high-water") row.Attributes.Remove("new_highwaterutc");

        var failure = new TimeoutException("synthetic read timeout");
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryExpression>())).Returns<QueryBase>(raw =>
        {
            var query = Assert.IsType<QueryExpression>(raw);
            Assert.Equal("new_f12clockauthority", query.EntityName);
            Assert.Equal(2, query.TopCount);
            Assert.False(query.ColumnSet.AllColumns);
            Assert.Equal(10, query.ColumnSet.Columns.Count);
            var condition = Assert.Single(query.Criteria.Conditions);
            Assert.Equal("new_name", condition.AttributeName);
            Assert.Equal(ConditionOperator.Equal, condition.Operator);
            Assert.Equal("D365APP01", Assert.Single(condition.Values));
            if (fault == "timeout") throw failure;
            var response = new EntityCollection { MoreRecords = fault == "page" };
            if (fault != "missing") response.Entities.Add(row);
            if (fault == "duplicate") response.Entities.Add(row);
            return response;
        });

        if (fault == "valid")
            Assert.Equal(Evidence(boot), F12ClockAuthority.ReadCommittedAnchor(sdk.Object));
        else if (fault == "timeout")
            Assert.Same(failure, Assert.Throws<TimeoutException>(() => F12ClockAuthority.ReadCommittedAnchor(sdk.Object)));
        else
            Assert.Throws<InvalidOperationException>(() => F12ClockAuthority.ReadCommittedAnchor(sdk.Object));
        sdk.Verify(service => service.RetrieveMultiple(It.IsAny<QueryExpression>()), Times.Once());
        sdk.VerifyNoOtherCalls();
    }

    /// <summary>合成外部時鐘回執，已提交高水位不依賴正在執行的保留列交易。</summary>
    private static F12ClockAnchor Evidence(Guid boot) =>
        new("D365APP01", boot, 7, Anchor, 1000, 1000, Anchor.AddSeconds(29),
            Anchor.AddMinutes(1), TimeSpan.FromSeconds(2));

    /// <summary>同啟動階段第二程序來源，牆鐘比單調時間早半秒。</summary>
    private static F12ClockObservation Observe(Guid boot) =>
        new("D365APP01", boot, 31000, 1000, Anchor.AddMilliseconds(29500));
}
