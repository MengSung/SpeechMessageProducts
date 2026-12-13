/*
檔案整體說明
目的與定位：保護 F12 父交易在 Windows 取樣時使用同次開機識別和高解析度計數器的契約。
主要流程：以合成的節點、系統查詢狀態、開機識別、刻度和牆鐘建立觀察值。交給既有權威判定，
核對同一開機才可延續錨點，並逐項注入查詢失敗、長度異常、節點不符和時鐘格式錯誤。
隔離與生命週期：只使用個案內的純值，斷言時間來自單調刻度且異常時拒絕。無平台連線、背景工作、
計時器或需釋放的原生資源。Windows 原生呼叫權限、實機結構及兩程序取得同一開機識別須另行驗收。
*/
using System;
using SpeechMessage.Dynamics.Platform.Plugins.F12;
using Xunit;

namespace SpeechMessage.Dynamics.Platform.Plugins.Tests.F12;

/// <summary>以固定的 Windows 回傳形狀驗證單次取樣。所有案例都可在離線測試宿主執行。</summary>
public sealed class F12WindowsClockTests
{
    /// <summary>
    /// 合成錨點與本次取樣相隔兩秒，牆鐘多出十毫秒。權威時間須只增加兩秒，
    /// 改成重開機後的識別時，即使節點、牆鐘與刻度完全相同也必須拒絕舊錨點。
    /// </summary>
    [Fact]
    public void ObservationBindsCounterToCurrentBoot()
    {
        var boot = Guid.NewGuid();
        var utc = new DateTime(2026, 12, 13, 2, 0, 0, DateTimeKind.Utc);
        var anchor = new F12ClockAnchor("D365APP01", boot, 3, utc, 1000, 1000,
            utc.AddSeconds(1), utc.AddMinutes(1), TimeSpan.FromMilliseconds(50));
        var wall = utc.AddMilliseconds(2010);
        var observation = F12WindowsClock.Validate("D365APP01", 0, 32, boot, true, 3000, 1000, wall);
        Assert.Equal(new F12ClockObservation("D365APP01", boot, 3000, 1000, wall), observation);
        Assert.Equal(utc.AddSeconds(2), F12ClockAuthority.Read(anchor, observation).Utc);

        var restarted = F12WindowsClock.Validate("D365APP01", 0, 32, Guid.NewGuid(), true, 3000, 1000, wall);
        Assert.Throws<InvalidOperationException>(() => F12ClockAuthority.Read(anchor, restarted));
    }

    /// <summary>
    /// 每次只破壞一個來源，查詢失敗時即使緩衝區仍含合法識別也不得採用。
    /// 固定錯誤碼確保拒絕時不向呼叫端帶出主機、原生狀態或開機識別。
    /// </summary>
    [Theory]
    [InlineData("node")]
    [InlineData("status")]
    [InlineData("truncated")]
    [InlineData("oversized")]
    [InlineData("boot")]
    [InlineData("fallback")]
    [InlineData("negative-counter")]
    [InlineData("frequency")]
    [InlineData("wall-kind")]
    public void RejectsUnusableWindowsSample(string fault)
    {
        var wall = new DateTime(2026, 12, 13, 2, 0, 0, DateTimeKind.Utc);
        var error = Assert.Throws<InvalidOperationException>(() => F12WindowsClock.Validate(
            fault == "node" ? "D365APP02" : "D365APP01",
            fault == "status" ? -1 : 0,
            fault switch { "truncated" => 16, "oversized" => 33, _ => 32 },
            fault == "boot" ? Guid.Empty : Guid.NewGuid(),
            fault != "fallback",
            fault == "negative-counter" ? -1 : 3000,
            fault == "frequency" ? 0 : 1000,
            fault == "wall-kind" ? DateTime.SpecifyKind(wall, DateTimeKind.Unspecified) : wall));
        Assert.Equal("GS2_F12_WINDOWS_CLOCK_REJECTED", error.Message);
    }
}
