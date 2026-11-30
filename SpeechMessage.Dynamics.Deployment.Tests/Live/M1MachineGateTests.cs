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
    /// <summary>缺少明確確認、空回合、非正規字元或另一路徑都在取得外部資源前拒絕。</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("00000000000000000000000000000000")]
    [InlineData("AC9DE17C926C4DCE8ECA66266FB85D74")]
    [InlineData(" ac9de17c926c4dce8eca66266fb85d74")]
    [InlineData("../ac9de17c926c4dce8eca66266fb85d74")]
    public void MachineRunRefusesMissingOrNonCanonicalOptIn(string? value)
    {
        Assert.Throws<InvalidDataException>(() => M1MachineGate.RequireMachineRunId(value));
    }

    /// <summary>精確且非空的 GUID 才是證據根使用的本輪正式識別，不能由測試自動生成繞過意圖。</summary>
    [Fact]
    public void MachineRunAcceptsExactOptIn()
    {
        Assert.Equal(new Guid("ac9de17c-926c-4dce-8eca-66266fb85d74"),
            M1MachineGate.RequireMachineRunId("ac9de17c926c4dce8eca66266fb85d74"));
    }

    /// <summary>有未確認的先前機器意圖時，新 GUID 不可掩蓋現場狀態，查明後才准另開。</summary>
    [Fact]
    public void PreviousAttemptWithNoCleanupProofBlocksFreshRun()
    {
        var root = Directory.CreateTempSubdirectory("speechmessage-m1-prior-");
        var id = Guid.NewGuid().ToString("N");
        var previous = root.CreateSubdirectory(id);
        var evidence = Path.Combine(previous.FullName, id + ".machine-intent.json");
        try
        {
            M1MachineGate.RequireNoOutstandingMachineRuns(root.FullName);
            File.WriteAllText(evidence, "{}");
            Assert.Throws<InvalidDataException>(() => M1MachineGate.RequireNoOutstandingMachineRuns(root.FullName));
        }
        finally
        {
            File.Delete(evidence);
            previous.Delete();
            root.Delete();
        }
    }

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
