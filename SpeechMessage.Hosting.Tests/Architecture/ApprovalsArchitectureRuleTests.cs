/*
 * 檔案整體說明
 *
 * 目的與定位：在線 A 唯一架構測試宿主保護 F9 審核引擎的精確分類，不替線 B 實作審核流程。
 * 層序決策：既有 Access 為 50、產品 Hosting 為 60、Web 為 100，因此採 55，
 * 使 Approvals 可向下使用 Access／Hosting／LineMessagingProcessor.Core，再由產品組合根消費。
 * 主要功能與流程：每案建立獨立 ArchitectureProject 合成圖，呼叫真正 ArchitectureRules；
 * 正例驗單 net10 與既有 SDK，故障注入涵蓋反向、產品、ToolUtility、未知近名、目標錯配與測試旗標。
 * 決定性斷言核對完整規則、來源、目標及依賴身分，不能以 UnknownProject 冒充正確的參考拒絕。
 * 使用邊界與資源：不讀線 B 專案、不評估真方案、不連 SDK／網路／實機，也不建立背景工作。
 * 圖與來源只有當次同步測試生命週期，不含租戶或登入資料；R2 所借 metadata 由規則 finally Dispose。
 * 維護與驗證：只跑本類別及受影響的合成 Architecture 篩選，證據留在 repo 外；離線結果不是 F9 實機驗收。
 */
using System;
using System.Linq;
using Xunit;

namespace SpeechMessage.Architecture.Tests;

/// <summary>
/// 以真正規則的可觀察診斷驗證 Approvals 精確白名單與隔離邊界；
/// 所有輸入均由案例區域持有，不反射私有 Layer，也不以原始碼文字冒充行為測試。
/// </summary>
public sealed class ApprovalsArchitectureRuleTests
{
    /// <summary>唯一核定的共用審核引擎名稱；相似名稱不因共用前綴取得權限。</summary>
    private const string ApprovalsName = "SpeechMessage.Approvals";

    /// <summary>
    /// 漏登或誤放第 50 層會拒絕合法 Access 依賴；合成三個下層節點與既有 SDK 套件，
    /// 空診斷同時證明單 net10 引擎不誤套雙目標的 SDK 禁令，且不實際載入 SDK。
    /// </summary>
    [Fact]
    public void Approvals_AccessHostingCoreAndExistingSdk_AreAllowed()
    {
        var approvals = Project(ApprovalsName, "net10.0", "net10.0",
            "SpeechMessage.Access", "SpeechMessage.Hosting", "LineMessagingProcessor.Core") with
        {
            Packages = new[] { "Microsoft.PowerPlatform.Dataverse.Client", "Microsoft.CrmSdk.CoreAssemblies" }
        };
        Assert.Empty(ArchitectureRules.Validate(new[]
        {
            approvals,
            Project("SpeechMessage.Access", "net10.0", "net10.0"),
            Project("SpeechMessage.Hosting", "net10.0", "net10.0"),
            Project("LineMessagingProcessor.Core", "net10.0", "net462;net10.0")
        }));
    }

    /// <summary>
    /// 產品組合根應可向下使用審核引擎；精確第 60 層的案例能抓出誤放到產品層或更高層。
    /// 每列只建立當次純值圖，不執行產品啟動或授權邏輯。
    /// </summary>
    /// <param name="consumer">既有且精確分類的產品組合根。</param>
    [Theory]
    [InlineData("SpeechMessageProducts.GoodShepherd.Hosting")]
    [InlineData("SpeechMessageProducts.ChurchReport")]
    [InlineData("SpeechMessageProducts.LineWebhook")]
    [InlineData("SpeechMessageProducts.GoodShepherd2.Web")]
    public void Approvals_ProductConsumers_AreAllowed(string consumer)
    {
        Assert.Empty(ArchitectureRules.Validate(new[]
        {
            Project(consumer, "net10.0", "net10.0", ApprovalsName),
            Project(ApprovalsName, "net10.0", "net10.0")
        }));
    }

    /// <summary>
    /// 向 Access、Hosting 與 Core 注入反向邊，必須精確回報層序拒絕；
    /// Core 的兩個目標另須各自拒絕引用單 net10 引擎，不能以未知分類失敗取代判定。
    /// </summary>
    /// <param name="foundation">被注入反向邊的既有下層專案。</param>
    /// <param name="target">本次合成評估目標。</param>
    /// <param name="targets">該專案的完整宣告目標。</param>
    [Theory]
    [InlineData("SpeechMessage.Access", "net10.0", "net10.0")]
    [InlineData("SpeechMessage.Hosting", "net10.0", "net10.0")]
    [InlineData("LineMessagingProcessor.Core", "net10.0", "net462;net10.0")]
    [InlineData("LineMessagingProcessor.Core", "net462", "net462;net10.0")]
    public void Approvals_FoundationReverseReferences_AreRejected(string foundation, string target, string targets)
    {
        var violations = ArchitectureRules.Validate(new[]
        {
            Project(foundation, target, targets, ApprovalsName),
            Project(ApprovalsName, "net10.0", "net10.0")
        });
        var dual = foundation == "LineMessagingProcessor.Core";
        Assert.Equal(dual ? 2 : 1, violations.Count);
        Assert.All(violations, item =>
        {
            Assert.Equal(foundation, item.Project);
            Assert.Equal(target, item.Target);
            Assert.Equal(ApprovalsName, item.Dependency);
        });
        Assert.Contains(violations, item => item.Rule == "LayerDirection");
        Assert.Equal(dual, violations.Any(item => item.Rule == "DualTargetReference"));
    }

    /// <summary>
    /// 共用引擎即使向下引用產品核心仍須拒絕；高層產品另觸發 LayerDirection。
    /// 精確集合防止新增產品身分或只靠錯誤層序掩蓋 SharedToProduct 遺漏。
    /// </summary>
    /// <param name="product">刻意注入的產品依賴。</param>
    /// <param name="targets">產品的單目標或雙目標宣告。</param>
    /// <param name="upward">產品是否高於第 55 層。</param>
    [Theory]
    [InlineData("SpeechMessageProducts.GoodShepherd.Core", "net462;net10.0", false)]
    [InlineData("SpeechMessageProducts.GoodShepherd.Hosting", "net10.0", true)]
    [InlineData("SpeechMessageProducts.ChurchReport", "net10.0", true)]
    [InlineData("SpeechMessageProducts.LineWebhook", "net10.0", true)]
    [InlineData("SpeechMessageProducts.GoodShepherd2.Web", "net10.0", true)]
    public void Approvals_ProductDependencies_AreRejected(string product, string targets, bool upward)
    {
        var violations = ArchitectureRules.Validate(new[]
        {
            Project(ApprovalsName, "net10.0", "net10.0", product),
            Project(product, "net10.0", targets)
        });
        Assert.Equal(upward ? 2 : 1, violations.Count);
        Assert.All(violations, item =>
        {
            Assert.Equal(ApprovalsName, item.Project);
            Assert.Equal("net10.0", item.Target);
            Assert.Equal(product, item.Dependency);
        });
        Assert.Contains(violations, item => item.Rule == "SharedToProduct");
        Assert.Equal(upward, violations.Any(item => item.Rule == "LayerDirection"));
    }

    /// <summary>
    /// ToolUtility 家族雖位於較低層仍不可成為審核引擎依賴；
    /// 精確單一診斷使只加 Layer、卻放行舊工具的實作必定失敗。
    /// </summary>
    /// <param name="tool">已登錄的工具家族完整名稱。</param>
    /// <param name="targets">保留工具的真實目標形狀。</param>
    [Theory]
    [InlineData("ToolUtility", "net10.0")]
    [InlineData("ToolUtility.Core", "net462;net10.0")]
    [InlineData("ToolUtility.Core.PluginSubset", "net462;net10.0")]
    public void Approvals_ToolUtilityDependencies_AreRejected(string tool, string targets)
    {
        Assert.Equal(new ArchitectureViolation("ApprovalsToolUtilityReference", ApprovalsName, "net10.0", tool),
            Assert.Single(ArchitectureRules.Validate(new[]
            {
                Project(ApprovalsName, "net10.0", "net10.0", tool),
                Project(tool, "net10.0", targets)
            })));
    }

    /// <summary>
    /// 注入缺少目標節點的工具參考，仍須同時保留工具禁令與 MissingProject；
    /// 防止先執行缺節點 continue 而繞過精確引擎邊界。
    /// </summary>
    [Fact]
    public void Approvals_MissingToolUtilityNode_DoesNotHideForbiddenReference()
    {
        var violations = ArchitectureRules.Validate(new[]
        {
            Project(ApprovalsName, "net10.0", "net10.0", "ToolUtility")
        });
        Assert.Equal(2, violations.Count);
        Assert.Contains(new ArchitectureViolation("ApprovalsToolUtilityReference", ApprovalsName, "net10.0", "ToolUtility"), violations);
        Assert.Contains(new ArchitectureViolation("MissingProject", ApprovalsName, "net10.0", "ToolUtility"), violations);
    }

    /// <summary>
    /// 套件、還原相依及普通組件參考也不得繞過 ToolUtility 禁令；
    /// 三種合成輸入皆由真正評估資料欄位交給規則，不讀產物或載入 DLL。
    /// </summary>
    /// <param name="kind">本列故障注入的實際依賴欄位。</param>
    [Theory]
    [InlineData("Package")]
    [InlineData("Restored")]
    [InlineData("Assembly")]
    public void Approvals_ToolUtilityArtifacts_AreRejected(string kind)
    {
        var project = Project(ApprovalsName, "net10.0", "net10.0");
        var forbidden = new[] { "ToolUtility.Core" };
        project = kind switch
        {
            "Package" => project with { Packages = forbidden },
            "Restored" => project with { RestoredDependencies = forbidden },
            _ => project with { AssemblyReferences = forbidden }
        };
        Assert.Equal(new ArchitectureViolation("ApprovalsToolUtilityReference", ApprovalsName, "net10.0", "ToolUtility.Core"),
            Assert.Single(ArchitectureRules.Validate(new[] { project })));
    }

    /// <summary>
    /// 近名、大小寫變體及未標測試的後綴均不得取得白名單；
    /// 注入下層產品參考後必須精確回報 UnknownProject 與 SharedToProduct，不能只依前綴分類。
    /// </summary>
    /// <param name="name">不在精確白名單的節點名稱。</param>
    [Theory]
    [InlineData("SpeechMessage.Approvals.Other")]
    [InlineData("SpeechMessage.ApprovalsPretender")]
    [InlineData("SpeechMessage.approvals")]
    [InlineData("Pretend.SpeechMessage.Approvals")]
    [InlineData("SpeechMessage.Approvals.Tests")]
    [InlineData("SpeechMessage.Approvals.Tests.Other")]
    [InlineData("Unclassified.Approvals")]
    public void Approvals_UnknownOrSimilarNames_AreRejected(string name)
    {
        const string product = "SpeechMessageProducts.GoodShepherd.Core";
        var violations = ArchitectureRules.Validate(new[]
        {
            Project(name, "net10.0", "net10.0", product),
            Project(product, "net10.0", "net462;net10.0")
        });
        Assert.Equal(2, violations.Count);
        Assert.Contains(new ArchitectureViolation("UnknownProject", name, "net10.0", name), violations);
        Assert.Contains(new ArchitectureViolation("SharedToProduct", name, "net10.0", product), violations);
    }

    /// <summary>
    /// Approvals.Tests 只由實際 IsTest 旗標分類，不在 Layer 加入測試後綴豁免。
    /// 同一純值節點移除旗標後須恢復未知與產品依賴拒絕，且已分類引擎不得產生額外診斷。
    /// </summary>
    /// <param name="name">正式測試名稱及任意測試探針名稱。</param>
    [Theory]
    [InlineData("SpeechMessage.Approvals.Tests")]
    [InlineData("Unclassified.ApprovalsProbe")]
    public void Approvals_TestClassification_RequiresExplicitTestMarker(string name)
    {
        var approvals = Project(ApprovalsName, "net10.0", "net10.0");
        var product = Project("SpeechMessageProducts.GoodShepherd.Core", "net10.0", "net462;net10.0");
        var test = Project(name, "net10.0", "net10.0", ApprovalsName, product.Name) with { IsTest = true };
        Assert.Empty(ArchitectureRules.Validate(new[] { test, approvals, product }));
        var violations = ArchitectureRules.Validate(new[] { test with { IsTest = false }, approvals, product });
        Assert.Equal(2, violations.Count);
        Assert.Contains(new ArchitectureViolation("UnknownProject", name, "net10.0", name), violations);
        Assert.Contains(new ArchitectureViolation("SharedToProduct", name, "net10.0", product.Name), violations);
    }

    /// <summary>
    /// Tests 不能以名稱擴大豁免：真實測試旗標仍須遵守全域舊 ASP.NET 套件禁令。
    /// 將禁止套件注入測試節點，只允許精確套件診斷，證明早期 continue 沒有吞掉既有守門。
    /// </summary>
    [Fact]
    public void Approvals_TestMarker_DoesNotExemptLegacyPackages()
    {
        var test = Project("SpeechMessage.Approvals.Tests", "net10.0", "net10.0") with
        {
            IsTest = true,
            Packages = new[] { "Microsoft.AspNetCore.Mvc" }
        };
        Assert.Equal(new ArchitectureViolation("LegacyAspNetCorePackage", test.Name, "net10.0", "Microsoft.AspNetCore.Mvc"),
            Assert.Single(ArchitectureRules.Validate(new[] { test })));
    }

    /// <summary>
    /// 純 net10 引擎不得借用通用 net462 白名單或多目標宣告；
    /// 注入不符目標但不放參考，精確區分 ApprovalsTarget 與原有 ProductTarget，避免框架雜訊掩蓋失敗。
    /// </summary>
    /// <param name="target">本次合成評估目標。</param>
    /// <param name="targets">完整宣告目標，包含晚到的非 net10 目標。</param>
    /// <param name="genericRejection">是否同時違反全域產品框架白名單。</param>
    [Theory]
    [InlineData("net462", "net462", false)]
    [InlineData("net48", "net48", true)]
    [InlineData("net8.0", "net8.0", true)]
    [InlineData("net10.0", "net462;net10.0", false)]
    [InlineData("net462", "net462;net10.0", false)]
    [InlineData("net10.0", "net10.0;net8.0", false)]
    public void Approvals_NonNet10OrMultipleTargets_AreRejected(string target, string targets, bool genericRejection)
    {
        var violations = ArchitectureRules.Validate(new[] { Project(ApprovalsName, target, targets) });
        Assert.Equal(genericRejection ? 2 : 1, violations.Count);
        Assert.Contains(new ArchitectureViolation("ApprovalsTarget", ApprovalsName, target,
            target == "net10.0" ? targets : target), violations);
        Assert.Equal(genericRejection, violations.Any(item => item.Rule == "ProductTarget"));
    }

    /// <summary>
    /// 沙箱 Plugin 的 net462 產物不得取得 net10 審核引擎；
    /// 精確沙箱診斷證明合法向下層序仍不能取代相容框架護欄，不把合成圖宣稱為實際產物驗證。
    /// </summary>
    [Fact]
    public void Approvals_SandboxConsumer_IsRejected()
    {
        const string sandbox = "SpeechMessage.Dynamics.Plugins";
        var violations = ArchitectureRules.Validate(new[]
        {
            Project(sandbox, "net462", "net462", ApprovalsName),
            Project(ApprovalsName, "net10.0", "net10.0")
        });
        // 沙箱雖在第 100 層、向下參考在層序上合法，仍必須拒絕非雙目標引擎。
        Assert.Equal(new ArchitectureViolation("SandboxReference", sandbox, "net462", ApprovalsName), Assert.Single(violations));
    }

    /// <summary>
    /// 共用審核契約可公開，但不能順帶放寬 Web 一般服務的 R2 邊界。
    /// 合成同命名空間來源由真正 Roslyn 掃描，metadata 所有權仍由規則同步釋放。
    /// </summary>
    [Fact]
    public void Approvals_PublicContract_DoesNotExemptHostTypes()
    {
        var approvals = Project(ApprovalsName, "net10.0", "net10.0") with
        {
            Sources = new[] { new ArchitectureSource("Contract.cs", "namespace SpeechMessage.Approvals; public interface IApprovalContract {}") }
        };
        Assert.Empty(ArchitectureRules.ValidateSource(new[] { approvals }));
        var host = Project("SpeechMessageProducts.GoodShepherd2.Web", "net10.0", "net10.0", ApprovalsName) with
        {
            Sources = new[] { new ArchitectureSource("Service.cs", "namespace SpeechMessage.Approvals; public sealed class ApprovalService {}") }
        };
        var violation = Assert.Single(ArchitectureRules.ValidateSource(new[] { host, approvals }));
        Assert.Equal("R2HostPublicType", violation.Rule);
        Assert.Equal(host.Name, violation.Project);
        Assert.Equal("SpeechMessage.Approvals.ApprovalService", violation.Dependency);
    }

    /// <summary>
    /// 建立單次測試擁有的獨立純值節點；不評估線 B 專案、不載入 SDK，也不保存跨測試狀態。
    /// 目標集合與精確參考由呼叫案例明列，回傳值只在該次同步驗證存活。
    /// </summary>
    /// <param name="name">完整且區分大小寫的專案名稱。</param>
    /// <param name="target">本次評估目標。</param>
    /// <param name="targets">以分號分隔的完整宣告目標。</param>
    /// <param name="references">精確直接參考名稱。</param>
    /// <returns>只由目前案例持有的評估節點。</returns>
    private static ArchitectureProject Project(string name, string target, string targets, params string[] references) =>
        new(name, target, targets.Split(';'), references, Array.Empty<string>(), false);
}
