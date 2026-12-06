/*
 * 檔案整體說明
 *
 * 目的與定位：提供 G3-0 第 11 階段的唯讀結構、檢視及只新增驗收入口，
 * 並使用已保存的 G2 匯出檢驗本批規劃。G2 匯出只用於離線規劃證據。
 * 主要流程：驗前後匯出的正式組織及原有結構完整性，讀回候選欄位，
 * 驗證索引為 Active 且選項符合，並由部署工具核對已發布檢視 XML。
 * 若第 11 階段尚未套用、沒有獨立的兩份匯出或帶入其他複本，本測試會明確拒絕。
 * 隔離與生命週期：每案只使用當次有界匯出純值，檔案由 SchemaFiles 讀取後立即關閉。
 * 唯讀 SDK 驗證需顯式選取 G3-0，由配置擁有者、三分鐘期限及工具自身租約釋放；
 * 不保存連線、個資與測試業務列，也不建立種子、資料列、背景作業或其他資源。
 * 驗證斷言包含合成的錯誤組織、缺前期表、目標表數及只新增操作，避免把離線證據冒稱實機讀回。
 */
using System;
using System.IO;
using System.Linq;
using System.Threading;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live.Gs2;

/// <summary>只有明示輸入上一期的本機匯出時才跑額外的離線規劃證據。</summary>
public sealed class G3PriorExportFactAttribute : FactAttribute
{
    /// <summary>一般方案測試不要求先前取證路徑，不以缺少輸入冒稱通過。</summary>
    public G3PriorExportFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GS2_G3_PRIOR_EXPORT")))
            Skip = "The G3 candidate plan requires the locally preserved G2 export.";
    }
}

/// <summary>明示選取 G3-0 才啟用的讀回入口；預設測試不接觸環境。</summary>
public sealed class G3ReadbackFactAttribute : FactAttribute
{
    /// <summary>使用共同讀回開關的工作包值，防止普通測試去讀測試複本或證據。</summary>
    public G3ReadbackFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("GS2_D365_READBACK") != "G3-0")
            Skip = "G3 readback requires GS2_D365_READBACK=G3-0.";
    }
}

/// <summary>第 11 階段的唯讀結構、檢視及前後匯出測試。</summary>
public sealed class G3ReadbackTests(ITestOutputHelper output)
{
    /// <summary>以真實的前一期匯出執行純值規劃，故意注入異組織及缺漏前一期表兩種拒絕情境。</summary>
    [G3PriorExportFact]
    [Trait("Category", "G3OfflineExport")]
    public void G3_Planner_Prior_Phase_Export_Produces_Only_New_G3_Operations()
    {
        var definition = SchemaFiles.LoadG3ProductPhase(DeploymentCli.FindRepositoryRoot());
        var before = SchemaFiles.ReadBeforeSnapshot(RequiredPath("GS2_G3_PRIOR_EXPORT"));
        var fingerprint = SchemaFiles.HashValue(before);
        Assert.Throws<InvalidDataException>(() => SchemaPlanner.Create(definition,
            before with { OrganizationId = Guid.NewGuid() }, DateTimeOffset.UnixEpoch));
        var absentPriorTable = before.Entities.Where(entity => entity.LogicalName != "new_caretask").ToArray();
        Assert.Throws<InvalidDataException>(() => SchemaPlanner.Create(definition,
            before with { Entities = absentPriorTable }, DateTimeOffset.UnixEpoch));
        var inactivePriorIndex = before.Entities.Select(entity => entity.LogicalName == "new_caretask"
            ? entity with { Keys = entity.Keys.Select(key => key with { Status = "Pending" }).ToArray() }
            : entity).ToArray();
        Assert.Throws<InvalidDataException>(() => SchemaPlanner.Create(definition,
            before with { Entities = inactivePriorIndex }, DateTimeOffset.UnixEpoch));
        var plan = SchemaPlanner.Create(definition, before, DateTimeOffset.UnixEpoch);
        SchemaPlanner.ValidatePlan(plan, definition, before);
        Assert.Equal(fingerprint, SchemaFiles.HashValue(before));
        var existing = before.Entities.Select(entity => entity.LogicalName).ToHashSet(StringComparer.Ordinal);
        Assert.Empty(plan.PendingKeys);
        Assert.Equal(22, plan.Operations.Count(operation => operation.Kind == "CreateEntity"));
        Assert.Equal(20, plan.Operations.Count(operation => operation.Kind == "CreateKey"));
        Assert.All(plan.Operations, operation =>
        {
            Assert.DoesNotContain(operation.Entity, existing);
            Assert.True(operation.Kind is "CreateEntity" or "CreateAttribute" or "CreateLookup" or "CreateKey"
                or "IncludeEntity" or "IncludeAttribute" or "IncludeKey", operation.Kind);
        });
        output.WriteLine("Schema SHA-256: {0}", plan.SchemaHash);
        output.WriteLine("Plan SHA-256: {0}", plan.Sha256);
        foreach (var group in plan.Operations.GroupBy(operation => operation.Kind))
            output.WriteLine("{0}: {1}", group.Key, group.Count());
    }

    /// <summary>正式唯讀 verify 要求六份 XML 及所有已發布結構相符，索引啟用缺一則測試失敗。</summary>
    [G3ReadbackFact]
    [Trait("Category", "LiveGS2")]
    [Trait("Kind", "D365Readback")]
    [Trait("WP", "G3-0")]
    public void Schema_Verify_NoDrift_And_View_Hash_Matches()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var configuration = DeploymentConfiguration.Create(typeof(UserSecretsOrganizationConnector).Assembly);
        using var configurationOwner = (IDisposable)configuration;
        var connector = new UserSecretsOrganizationConnector(configuration);
        using var summary = new StringWriter();
        var result = DeploymentCli.Run(["verify", "--org", "goodshepherd20", "--phase", "11"],
            connector, summary, _ => { }, cancellationToken: deadline.Token);
        Assert.Equal(0, result);
    }

    /// <summary>兩份不同的匯出必須保留原結構並實際新增全部候選表，核對欄、鍵及已發布的樂觀並行。</summary>
    [G3ReadbackFact]
    [Trait("Category", "LiveGS2")]
    [Trait("Kind", "D365Readback")]
    [Trait("WP", "G3-0")]
    public void Schema_AddOnly_BeforeAfterExport_And_Slot_OptimisticConcurrency_Enabled()
    {
        var beforePath = RequiredPath("GS2_D365_EXPORT_BEFORE");
        var afterPath = RequiredPath("GS2_D365_EXPORT_AFTER");
        Assert.False(Path.GetFullPath(beforePath).Equals(Path.GetFullPath(afterPath),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
        var before = SchemaFiles.ReadBeforeSnapshot(beforePath);
        var after = SchemaFiles.ReadBeforeSnapshot(afterPath);
        G3ProductPhase.RequireBaseline(before);
        G3ProductPhase.RequireBaseline(after);
        var definition = SchemaFiles.LoadG3ProductPhase(DeploymentCli.FindRepositoryRoot());
        RequireExpectedMetadataDelta(before, after, definition);
        foreach (var expected in definition.Entities)
        {
            Assert.DoesNotContain(before.Entities, entity => entity.LogicalName == expected.LogicalName);
            var actual = Assert.Single(after.Entities, entity => entity.LogicalName == expected.LogicalName);
            Assert.Equal(expected.OwnershipType, actual.Ownership);
            Assert.True(actual.Audit);
            if (expected.OptimisticConcurrency.HasValue)
                Assert.Equal(expected.OptimisticConcurrency, actual.OptimisticConcurrency);
            foreach (var field in expected.Fields)
            {
                var published = Assert.Single(actual.Fields, item => item.LogicalName == field.LogicalName);
                Assert.True(SchemaPlanner.Matches(field, published, requireAudit: true), field.LogicalName);
                Assert.Equal(field.Options.Select(option => option.Value).Order(), published.Options.Order());
            }
            foreach (var key in expected.Keys)
            {
                var published = Assert.Single(actual.Keys, item => item.LogicalName == key.LogicalName);
                Assert.Equal("Active", published.Status);
                Assert.Equal(key.Attributes.Order(StringComparer.Ordinal), published.Attributes.Order(StringComparer.Ordinal));
            }
        }
    }

    /// <summary>
    /// 獨立檢驗只新增第 11 階段新表。保護原表欄／鍵／局部選項集合，
    /// 並保留核心比較對既有正式 ID 與系統查閱擴展的原有檢查。
    /// </summary>
    internal static void RequireExpectedMetadataDelta(SchemaSnapshot before, SchemaSnapshot after, SchemaDefinition definition)
    {
        SchemaAddOnlyReadbackTests.Compare(before, after);
        var earlierIds = before.Entities.Select(entity => entity.Id).ToHashSet();
        Assert.Equal(definition.Entities.Select(entity => entity.LogicalName).Order(StringComparer.Ordinal),
            after.Entities.Where(entity => !earlierIds.Contains(entity.Id)).Select(entity => entity.LogicalName).Order(StringComparer.Ordinal));
        var afterTables = after.Entities.ToDictionary(entity => entity.Id);
        foreach (var earlier in before.Entities)
        {
            var current = afterTables[earlier.Id];
            Assert.Equal(earlier.Fields.Count, current.Fields.Count);
            Assert.Equal(earlier.Keys.Count, current.Keys.Count);
            var fields = current.Fields.ToDictionary(field => field.Id);
            foreach (var field in earlier.Fields)
                Assert.Equal(field.Options.Order(), fields[field.Id].Options.Order());
        }
    }

    /// <summary>取得呼叫端指定的證據檔，缺漏時回報環境欄位名稱，避免輸出原始路徑或內容。</summary>
    private static string RequiredPath(string variable) => Environment.GetEnvironmentVariable(variable) is { Length: > 0 } path
        ? path : throw new InvalidDataException("A readback evidence file is required for " + variable + ".");
}
