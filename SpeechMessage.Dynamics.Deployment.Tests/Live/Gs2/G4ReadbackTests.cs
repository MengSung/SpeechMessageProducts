/*
 * 檔案整體說明
 *
 * 目的與定位：G4-0 的讀回證據測試。前期已保存匯出可用於離線計畫，當次三複本前後
 * 匯出及產品標籤清單另外驗證已發布結果。這些斷言只比較中繼資料，沒有 SDK 命令。
 * 主要功能與流程：限制正式測試複本，逐表核對新增欄位、兩個付款鍵及所有索引的 Active 狀態。
 * 生命週期選項另外讀取兩份有界標籤輸出，依核定數值逐項核對既有標籤及兩項新增。
 * 信任邊界與生命週期：只讀呼叫端本機證據，既有快照讀取器與個別的標籤檔讀取器皆在解析後
 * 確定關閉檔案。內容是一次性純值，不包含付款資料、憑證、組織服務或背景任務。
 * 維護與驗證：用獨立先前匯出檢查舊值、正式欄 ID 和操作內容。現場證據不足時測試需顯式失敗。
 * 資料列拒重、真實檢視 XML 與兩教會資料清理須另有 D365 受控測試結果，不能由離線結果推論。
 */
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live.Gs2;

/// <summary>只在明示提供前期匯出證據時，才執行本機計畫回歸。</summary>
public sealed class G4PriorExportFactAttribute : FactAttribute
{
    /// <summary>預設測試不要求外部證據路徑，未提供時明確略過。</summary>
    public G4PriorExportFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GS2_G4_PRIOR_EXPORT")))
            Skip = "The G4 lifecycle plan requires the preserved prior product export.";
    }
}

/// <summary>只在提供已保存的其他產品匯出時才執行本機讀回規劃。</summary>
public sealed class G4PriorPlatformTheoryAttribute : TheoryAttribute
{
    /// <summary>缺證據時不把純合成快照案例冒稱實測匯出。</summary>
    public G4PriorPlatformTheoryAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GS2_G4_PLATFORM_PRIOR_ROOT")))
            Skip = "The G4 platform replan requires prior local metadata exports.";
    }
}

/// <summary>現場執行後才選取證據比對，沒有 opt-in 時不開啟任何路徑。</summary>
public sealed class G4ReadbackTheoryAttribute : TheoryAttribute
{
    /// <summary>沿用工作包開關，避免一般測試誤把前期證據當當輪結果。</summary>
    public G4ReadbackTheoryAttribute()
    {
        if (Environment.GetEnvironmentVariable("GS2_D365_READBACK") != "G4-0")
            Skip = "G4 readback requires GS2_D365_READBACK=G4-0.";
    }
}

/// <summary>只比較外部已取得的中繼資料，不連測試組織。</summary>
public sealed class G4ReadbackTests(ITestOutputHelper output)
{
    /// <summary>真實的前期唯讀匯出必須只產生兩項既有欄值追加；缺 G3 前提時平台批次應拒絕。</summary>
    [G4PriorExportFact]
    [Trait("Category", "G4OfflineExport")]
    public void G4_Lifecycle_Prior_Phase_Produces_Exactly_Two_Choice_Additions()
    {
        var root = DeploymentCli.FindRepositoryRoot();
        var before = SchemaFiles.ReadBeforeSnapshot(RequiredPath("GS2_G4_PRIOR_EXPORT"));
        var lifecycle = SchemaFiles.LoadG4LifecyclePhase(root, "goodshepherd20");
        var plan = SchemaPlanner.Create(lifecycle, before, DateTimeOffset.UnixEpoch);
        SchemaPlanner.ValidatePlan(plan, lifecycle, before);
        var actual = before.Entities.Single(entity => entity.LogicalName == "account").Fields
            .Single(field => field.LogicalName == "new_lifecyclestatus");
        Assert.Equal(Enumerable.Range(100000000, 7), actual.Options.Order());
        Assert.Equal("100000007,100000008", string.Join(',', plan.Operations.Select(operation => operation.OptionValue)));
        Assert.All(plan.Operations, operation => Assert.Equal(actual.Id, operation.Id));
        Assert.Throws<InvalidDataException>(() => SchemaPlanner.Create(
            SchemaFiles.LoadG4PlatformPhase(root, "goodshepherd20"), before, DateTimeOffset.UnixEpoch));
        output.WriteLine("Lifecycle schema SHA-256: {0}", plan.SchemaHash);
        output.WriteLine("Lifecycle plan SHA-256: {0}", plan.Sha256);
    }

    /// <summary>以其他產品過去的真實匯出驗只新增。所有操作必須落入新表，且不得往既有 account 加選項。</summary>
    /// <param name="organization">明確指定無教會產品選項的核定測試複本。</param>
    [G4PriorPlatformTheory]
    [InlineData("construction")]
    [InlineData("association")]
    [Trait("Category", "G4OfflineExport")]
    public void G4_Platform_Previous_Exports_Only_Plan_New_Platform_Tables(string organization)
    {
        var directory = Path.Combine(RequiredPath("GS2_G4_PLATFORM_PRIOR_ROOT"), organization);
        var before = SchemaFiles.ReadBeforeSnapshot(Path.Combine(directory, "metadata.json"));
        Assert.Equal(organization, before.Organization);
        var definition = SchemaFiles.LoadG4PlatformPhase(DeploymentCli.FindRepositoryRoot(), organization);
        var plan = SchemaPlanner.Create(definition, before, DateTimeOffset.UnixEpoch);
        SchemaPlanner.ValidatePlan(plan, definition, before);
        Assert.Equal(7, plan.Operations.Count(operation => operation.Kind == "CreateEntity"));
        Assert.Equal(8, plan.Operations.Count(operation => operation.Kind == "CreateKey"));
        Assert.All(plan.Operations, operation => Assert.True(G4ProductPhase.IsPlatformTable(operation.Entity)));
        output.WriteLine("Platform schema SHA-256: {0}", plan.SchemaHash);
        output.WriteLine("Platform plan SHA-256: {0}", plan.Sha256);
        foreach (var group in plan.Operations.GroupBy(operation => operation.Kind))
            output.WriteLine("{0}: {1}", group.Key, group.Count());
    }

    /// <summary>比較當輪前後匯出，證實七張平台新表及 Active 索引，另確認好牧人的既有標籤。</summary>
    /// <param name="organization">經核定的唯一複本，路徑以本次證據根定位。</param>
    [G4ReadbackTheory]
    [InlineData("goodshepherd20")]
    [InlineData("construction")]
    [InlineData("association")]
    [Trait("Category", "LiveGS2")]
    [Trait("Kind", "D365Readback")]
    [Trait("WP", "G4-0")]
    public void Schema_AddOnly_BeforeAfterExport_And_Active_Keys(string organization)
    {
        var folder = Path.Combine(RequiredPath("GS2_G4_EXPORT_DIRECTORY"), organization);
        var root = DeploymentCli.FindRepositoryRoot();
        var definition = SchemaFiles.LoadG4PlatformPhase(root, organization);
        var before = SchemaFiles.ReadBeforeSnapshot(Path.Combine(folder, "before.json"));
        var after = SchemaFiles.ReadBeforeSnapshot(Path.Combine(folder, "after.json"));
        Assert.Equal(organization, before.Organization);
        Assert.Equal(organization, after.Organization);
        SchemaAddOnlyReadbackTests.Compare(before, after);
        G4ProductPhase.RequireBaseline(definition, before);
        var check = SchemaPlanner.Create(definition, after, DateTimeOffset.UnixEpoch);
        Assert.Empty(check.Operations);
        Assert.Empty(check.PendingKeys);
        foreach (var entity in definition.Entities)
        {
            Assert.DoesNotContain(before.Entities, item => item.LogicalName == entity.LogicalName);
            var published = Assert.Single(after.Entities, item => item.LogicalName == entity.LogicalName);
            foreach (var field in entity.Fields)
                Assert.Equal(field.Options.Select(option => option.Value).Order(),
                    Assert.Single(published.Fields, item => item.LogicalName == field.LogicalName).Options.Order());
        }
        if (organization == "goodshepherd20")
        {
            var lifecycle = SchemaFiles.LoadG4LifecyclePhase(root, organization);
            Assert.Empty(SchemaPlanner.Create(lifecycle, after, DateTimeOffset.UnixEpoch).Operations);
            var expected = lifecycle.Entities[0].Fields[0].Options;
            Assert.Equal(expected.Take(7), ReadLabels(Path.Combine(folder, "lifecycle-labels-before.json")));
            Assert.Equal(expected, ReadLabels(Path.Combine(folder, "lifecycle-labels-after.json")));
        }
        else
        {
            var existing = before.Entities.Single(entity => entity.LogicalName == "account");
            var current = after.Entities.Single(entity => entity.LogicalName == "account");
            var prior = existing.Fields.SingleOrDefault(field => field.LogicalName == "new_lifecyclestatus");
            var next = current.Fields.SingleOrDefault(field => field.LogicalName == "new_lifecyclestatus");
            Assert.Equal(SchemaFiles.HashValue(prior), SchemaFiles.HashValue(next));
        }
    }

    /// <summary>
    /// 只讀獨立取得的基礎語言選項清單。檔案所有權由單一測試持有，限制大小及固定成員，
    /// 禁止重複屬性、重複選項身分及空白名稱，排序僅供固定順序比較。
    /// </summary>
    private static SchemaOption[] ReadLabels(string path)
    {
        SchemaDeploymentCli.EnsureNoLinks(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is < 1 or > 8192) throw new InvalidDataException("G4 option labels exceed their evidence budget.");
        using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 8 });
        SchemaFiles.RejectDuplicateProperties(document.RootElement);
        var options = document.RootElement.Deserialize<SchemaOption[]>(SchemaFiles.Json) ?? [];
        if (options.Length is not (7 or 9) || options.Any(option => option is null || string.IsNullOrWhiteSpace(option.Label)) ||
            options.Select(option => option.Value).Distinct().Count() != options.Length)
            throw new InvalidDataException("G4 lifecycle option label evidence is incomplete.");
        return options.OrderBy(option => option.Value).ToArray();
    }

    /// <summary>必要證據輸入；讀取失敗不輸出原始值或路徑。</summary>
    private static string RequiredPath(string variable) => Environment.GetEnvironmentVariable(variable) is { Length: > 0 } path
        ? path : throw new InvalidDataException("A readback evidence path is required for " + variable + ".");
}
