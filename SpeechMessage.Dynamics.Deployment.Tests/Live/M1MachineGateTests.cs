/*
檔案整體說明
目的與定位：離線保護 M1 機器預演對 1.3 五項相依的完成判定，不執行任何實機動作。
主要功能與流程：用合成的清冊列測試缺包、重複包、完成字樣偽裝與實機待補，確認只有每包唯一且符合完成階梯才通過。
使用邊界與維護：合成資料只留在單案記憶體；不接觸實機、User Secrets 或狀態檔，不建立程序或可共享資源。實機入口仍須檢查核定目標及三鎖。
*/
using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>相依不足必須在開連線或持久化新驗收意圖前拒絕。</summary>
[Trait("Category", "Offline")]
[Trait("WP", "M1")]
public sealed class M1MachineGateTests
{
    /// <summary>只有固定相依的明確完成狀態可放行，備註與重複不提供替代授權。</summary>
    [Theory]
    [InlineData("complete", true)]
    [InlineData("pending", false)]
    [InlineData("missing", false)]
    [InlineData("duplicate", false)]
    [InlineData("fake", false)]
    public void RequireDependencies_AcceptsOnlyUniqueCompletedPackages(string fault, bool accepted)
    {
        var lines = new List<string>
        {
            Row("F5", "完成"), Row("F6", "完成（測試環境驗證）"), Row("F7", "完成"), Row("F9", "完成"),
            Row("F12", fault == "pending" ? "自動測試通過（實機待補）" : fault == "fake" ? "完成之前" : "完成")
        };
        if (fault == "missing") lines.RemoveAt(4);
        if (fault == "duplicate") lines.Add(Row("F12", "完成"));
        if (accepted) M1MachineGate.RequireDependencies(lines);
        else Assert.Throws<InvalidDataException>(() => M1MachineGate.RequireDependencies(lines));

        static string Row(string package, string status) => $"| {package} | 名稱 | 1 | A | 2027-01-04 | 2027-01-05 | — | 預期 | {status} | 完成字樣只是備註 |";
    }
}
