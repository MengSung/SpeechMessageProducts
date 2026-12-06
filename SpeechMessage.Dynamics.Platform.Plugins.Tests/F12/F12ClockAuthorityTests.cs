/*
檔案整體說明
目的與定位：驗 CX-034 F12 權威時間在跨程序同一啟動階段的單調到期契約。
主要流程：用固定 UTC、節點、啟動階段、單調刻度與外部已提交高水位建立兩份合成觀察；
各案只改一項時間來源，確保時鐘回退、節點切換、證據過期或缺持久高水位皆守門。
使用邊界與維護：不使用主機實際時鐘、環境變數、計時器、網路或共享狀態。測試只驗純值判定，
不能證明正式節點取得真正啟動身分或跨程序單調取樣。
*/
using System;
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

    /// <summary>合成外部時鐘回執，已提交高水位不依賴正在執行的保留列交易。</summary>
    private static F12ClockAnchor Evidence(Guid boot) =>
        new("D365APP01", boot, 7, Anchor, 1000, 1000, Anchor.AddSeconds(29),
            Anchor.AddMinutes(1), TimeSpan.FromSeconds(2));

    /// <summary>同啟動階段第二程序來源，牆鐘比單調時間早半秒。</summary>
    private static F12ClockObservation Observe(Guid boot) =>
        new("D365APP01", boot, 31000, 1000, Anchor.AddMilliseconds(29500));
}
