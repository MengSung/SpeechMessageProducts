/*
檔案整體說明
交易案例須標示 D365WriteReadback，讓唯讀入口只選取無寫入的查詢或結構驗證。
目的與定位：按 01C 提供 G1-8 真實 D365 會友匯入、同檔重送及精確清理的 LiveGS2 驗收。
主要功能與流程：讀取版控的二十筆 M2 範本，使用 G1-8 正式核心。驗收擁有一次專用的測試教會，
核對新增會友主鍵、雙同名、匯入批次範圍及重送結果，再讀回全部候選是否已清除。
使用邊界與維護：僅當執行者設定 G1-8 並符合既有 D365 測試鎖時才借用 goodshepherd20 的租約。
檔案最多 2 MiB，讀完即關閉，測試結束清除位元組。案例不借用現存教會，不發送 LINE 通知。
失敗與驗證：交易結果未知時保留當次寫前證據供查核，避免晚到提交與補償競爭。
*/
using System;
using System.IO;
using SpeechMessageProducts.GoodShepherd.Core.Import;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live.Gs2;

/// <summary>G1-8 的實機光標只接受本工作包的明確 opt-in，發現測試期間不開連線。</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class G1ImportReadbackFactAttribute : FactAttribute
{
    /// <summary>未明確設定 G1-8 時以 xUnit 既有規則略過測試。</summary>
    public G1ImportReadbackFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("GS2_D365_READBACK") != "G1-8")
            Skip = "G1-8 D365 readback requires GS2_D365_READBACK=G1-8.";
    }
}

/// <summary>使用同一正式匯入核心與版控範本驗證資料庫流程。</summary>
[Trait("Category", "LiveGS2")]
[Trait("Kind", "D365WriteReadback")]
[Trait("WP", "G1-8")]
public sealed class G1ImportReadbackTests
{
    /// <summary>建立專用教會，驗收二十筆同檔重送及全輪主鍵清理。</summary>
    [G1ImportReadbackFact]
    public void MemberImport_Template_ReplayAndCleanup() =>
        Gs2ReadbackTestBase.Run(Gs2ReadbackTestBase.OrganizationName, probe =>
        {
            var path = Path.Combine(DeploymentCli.FindRepositoryRoot(), "tools", "GoodShepherd2Test",
                "RehearsalData", "members-template.csv");
            byte[] bytes;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Gs2ReadbackTestBase.Require(stream.Length is > 0 and <= MemberImportTemplate.MaximumBytes, "member CSV size");
                bytes = new byte[stream.Length];
                stream.ReadExactly(bytes);
            }
            try { probe.VerifyMemberImport(bytes); }
            finally { Array.Clear(bytes); }
        }, "G1-8");
}
