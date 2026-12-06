/*
檔案整體說明
目的與定位：提供 GS2 G5-0 問卷三表、匿名欄邊界及結構重播的實機候選讀回入口。
主要功能與流程：操作者顯式啟用時，使用 Tool 既有唯讀 verify，或讀本機兩份有界的
已發布 metadata 匯出，驗從同一複本只加入 G5 表、欄和鍵，匿名答案不含身分查閱。
完整重播另以同一份最後匯出的已發布 metadata 跑十個正式階段，UI XML 由唯讀 verify 另驗。
使用邊界與維護：預設測試不建立服務端連線。顯式執行走共同固定組織與單次租約守門；
本測試只擁有配置、取消和安全摘要，結束時確定釋放。檔案由 SchemaFiles 讀取完就釋放。
不建立合成問卷、答案或舉手紀錄，不刪除資料。資料庫替代鍵實際拒重另依 02 §7 核驗。
*/
using System;
using System.IO;
using System.Linq;
using System.Threading;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live.Gs2;

/// <summary>普通測試無法誤啟實機。只有獲授權的操作者指定 G5-0 與正式測試篩選器才執行。</summary>
public sealed class G5ReadbackFactAttribute : FactAttribute
{
    /// <summary>缺共同測試開關就明確列為未跑。</summary>
    public G5ReadbackFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("GS2_D365_READBACK") != "G5-0")
            Skip = "G5 readback requires GS2_D365_READBACK=G5-0.";
    }
}

/// <summary>針對同一核定測試複本的唯讀驗收入口，型別或權限政策漂移即失敗。</summary>
[Trait("Category", "LiveGS2")]
[Trait("Kind", "D365Readback")]
[Trait("WP", "G5-0")]
public sealed class G5ReadbackTests
{
    /// <summary>使用正式驗證器重新比對已發布三表、三個檢視及全部 Active 替代鍵。</summary>
    [G5ReadbackFact]
    public void Schema_Verify_NoDrift_And_View_Hash_Matches()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var configuration = DeploymentConfiguration.Create(typeof(UserSecretsOrganizationConnector).Assembly);
        using var configurationOwner = (IDisposable)configuration;
        var connector = new UserSecretsOrganizationConnector(configuration);
        using var summary = new StringWriter();
        Assert.Equal(0, DeploymentCli.Run(["verify", "--org", "goodshepherd20", "--phase", "13-readonly"],
            connector, summary, _ => { }, cancellationToken: deadline.Token));
    }

    /// <summary>必須由不同前後匯出證明只新增問卷實體，且三個替代鍵已發布並具正確欄。</summary>
    [G5ReadbackFact]
    public void Schema_AddOnly_BeforeAfterExport()
    {
        var beforePath = RequiredPath("GS2_D365_EXPORT_BEFORE");
        var afterPath = RequiredPath("GS2_D365_EXPORT_AFTER");
        Assert.False(Path.GetFullPath(beforePath).Equals(Path.GetFullPath(afterPath),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
        var before = Load(beforePath);
        var after = Load(afterPath);
        G5ProductPhase.RequireBaseline(before);
        G5ProductPhase.RequireBaseline(after);
        SchemaAddOnlyReadbackTests.Compare(before, after);
        var definition = Definition();
        var added = after.Entities.Select(entity => entity.LogicalName)
            .Except(before.Entities.Select(entity => entity.LogicalName), StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);
        Assert.Equal(definition.Entities.Select(entity => entity.LogicalName).Order(StringComparer.Ordinal), added);
        var plan = SchemaPlanner.Create(definition, after, DateTimeOffset.UnixEpoch);
        Assert.Empty(plan.Operations);
        Assert.Empty(plan.PendingKeys);
    }

    /// <summary>已發布欄位清單禁止 Contact、精確回答時間、其他身分欄及回連匿名答案的資料關聯。</summary>
    [G5ReadbackFact]
    public void Survey_Answer_HasNoContactLookup()
    {
        var after = Load(RequiredPath("GS2_D365_EXPORT_AFTER"));
        G5ProductPhase.RequireBaseline(after);
        var answer = Assert.Single(after.Entities, entity => entity.LogicalName == "new_surveyanswer");
        Assert.DoesNotContain(answer.Fields, field => field.Targets.Contains("contact", StringComparer.Ordinal));
        var customLookup = Assert.Single(answer.Fields, field =>
            field.LogicalName.StartsWith("new_", StringComparison.Ordinal) && field.Type == "lookup");
        Assert.Equal("new_survey", Assert.Single(customLookup.Targets));
        Assert.Equal("Active", Assert.Single(answer.Keys).Status);
    }

    /// <summary>用同一份最後匯出跑十個正式階段的純值 plan，零結構差異且所有替代鍵已 Active。</summary>
    [G5ReadbackFact]
    public void Replay_Plan_NoChanges()
    {
        var snapshot = Load(RequiredPath("GS2_D365_EXPORT_AFTER"));
        var root = DeploymentCli.FindRepositoryRoot();
        var plans = G5ReplayChecklist.ReplayMetadata(root, snapshot);
        Assert.Equal(10, plans.Count);
        Assert.All(plans, plan =>
        {
            Assert.Equal(snapshot.OrganizationId, plan.OrganizationId);
            Assert.Empty(plan.Operations);
            Assert.Empty(plan.PendingKeys);
        });
    }

    /// <summary>以正式路徑載入三張問卷資料表及對應的受限查詢檢視。</summary>
    private static SchemaDefinition Definition() => SchemaFiles.LoadG5ProductPhase(DeploymentCli.FindRepositoryRoot());

    /// <summary>只讀操作員準備的有界純值匯出檔，拒絕符號連結與聯接點。</summary>
    private static SchemaSnapshot Load(string path)
    {
        SchemaDeploymentCli.EnsureNoLinks(path);
        return SchemaFiles.ReadBeforeSnapshot(path);
    }

    /// <summary>缺匯出明確報缺項，避免檔案名稱或真實裝置路徑進入回執。</summary>
    private static string RequiredPath(string variable) =>
        Environment.GetEnvironmentVariable(variable) is { Length: > 0 } path ? path :
            throw new InvalidDataException("A G5 readback evidence file is required for " + variable + ".");
}
