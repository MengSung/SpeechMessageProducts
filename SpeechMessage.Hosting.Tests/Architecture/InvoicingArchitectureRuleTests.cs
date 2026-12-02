/*
 * 檔案整體說明
 *
 * 目的與定位：驗證電子發票開工加入方案的四個類別庫恰好具有可維護的相依方向，
 * 以及測試資料庫夾具不會併入產品或執行期共用程式庫。
 * 主要功能與流程：合成各自獨立的專案評估圖並呼叫正式架構守門，
 * 注入基礎層反向、近似專案及產品參考測試輔助庫等錯誤，核對規則代號及參考兩端。
 * 使用邊界與維護：本檔為離線純資料測試，不讀取產品來源、資料庫、金鑰或連線。
 * 專案圖只由個別案例擁有，呼叫結束後即可回收；全方案評估測試另外核對真實方案。
 */
using System;
using System.Collections.Generic;
using Xunit;

namespace SpeechMessage.Architecture.Tests;

/// <summary>
/// 驗證新增發票元件沿同一個全方案相依守門分類；同名變體與產品誤用夾具都要被拒絕。
/// </summary>
public sealed class InvoicingArchitectureRuleTests
{
    /// <summary>唯讀目標集合僅保存框架識別，不蒐集當次案例輸入或狀態。</summary>
    private static readonly IReadOnlyList<string> Net10Targets = Array.AsReadOnly(new[] { "net10.0" });

    /// <summary>
    /// 依照預定的 ASP.NET Core 排程方向、通道到核心及測試夾具到核心相依，
    /// 錯放任何節點或漏掉精確分類時，實際守門必須使空診斷斷言失敗。
    /// </summary>
    [Fact]
    public void Invoicing_ApprovedProjectGraph_IsAccepted()
    {
        Assert.Empty(ArchitectureRules.Validate(new[]
        {
            Project("SpeechMessage.Invoicing"),
            Project("SpeechMessage.Scheduling"),
            Project("SpeechMessage.Invoicing.MofGateway", "SpeechMessage.Invoicing"),
            Project("SpeechMessage.Invoicing.AspNetCore", "SpeechMessage.Invoicing", "SpeechMessage.Scheduling"),
            Project("SpeechMessage.Invoicing.TestSupport", "SpeechMessage.Invoicing"),
            Project("SpeechMessageProducts.GoodShepherd.Hosting", "SpeechMessage.Invoicing.AspNetCore")
        }));
    }

    /// <summary>
    /// 以反向引用及正常向下的錯誤引用注入違規。後者需由專門的測試庫邊界擋下，
    /// 避免因目前層級恰好禁止而漏掉日後較高層的執行期消費者。
    /// </summary>
    /// <param name="source">來源專案的完整名稱。</param>
    /// <param name="target">被引用專案的完整名稱。</param>
    /// <param name="rule">應出現的固定規則代號。</param>
    [Theory]
    [InlineData("SpeechMessage.Invoicing", "SpeechMessage.Invoicing.MofGateway", "LayerDirection")]
    [InlineData("SpeechMessageProducts.GoodShepherd.Hosting", "SpeechMessage.Invoicing.TestSupport", "DeploymentIsolation")]
    public void Invoicing_InvalidProjectEdges_AreRejected(string source, string target, string rule)
    {
        var violation = Assert.Single(ArchitectureRules.Validate(new[] { Project(source, target), Project(target) }));
        Assert.Equal(new ArchitectureViolation(rule, source, "net10.0", target), violation);
    }

    /// <summary>以任意近似名稱注入未核定節點，確認診斷仍為 UnknownProject。</summary>
    [Fact]
    public void Invoicing_UnknownLookalike_IsRejected()
    {
        const string name = "SpeechMessage.Invoicing.MofGateway.Other";
        var violation = Assert.Single(ArchitectureRules.Validate(new[] { Project(name) }));
        Assert.Equal(new ArchitectureViolation("UnknownProject", name, "net10.0", name), violation);
    }

    /// <summary>建立僅由當次案例擁有的 net10.0 純資料節點，直接參考均使用完整名稱。</summary>
    private static ArchitectureProject Project(string name, params string[] references) =>
        new(name, "net10.0", Net10Targets, references, Array.Empty<string>(), false);
}
