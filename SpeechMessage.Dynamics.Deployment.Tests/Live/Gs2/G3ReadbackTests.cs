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
 * 週快照推出前的兩份原件須同時符合固定雜湊，沿原四表契約驗收。其他輸入須通過目前五表基線。
 * 原始前檔以同組織已發布 SDK 讀回的正式表 GUID 和物件型別碼驗原生增量。
 * 續作前檔須重播機器封存的原樣本與正式 ID；只允許該樣本補四欄及核定的查閱衍生欄。
 */
using System;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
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

/// <summary>歷史匯出重播獨立選取，避免要求一般規劃測試提供另一階段的檔案。</summary>
public sealed class G3HistoricalPairFactAttribute : FactAttribute
{
    /// <summary>任一端已指定時即執行，缺另一端由測試明確拒絕。</summary>
    public G3HistoricalPairFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GS2_G3_HISTORICAL_BEFORE")) &&
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GS2_G3_HISTORICAL_AFTER")))
            Skip = "Historical phase 11 replay requires paired local exports.";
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
        var (before, after) = ReadPhasePair(beforePath, afterPath);
        var root = DeploymentCli.FindRepositoryRoot();
        var definition = SchemaFiles.LoadG3ProductPhase(root);
        Guid? sampledTableId = null;
        if (before.Entities.Any(entity => entity.LogicalName == G3DateOnlySampling.Table))
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            var archive = Path.Combine(DeploymentCli.GetSharedOrganizationLockDirectory(), G3SamplingRecovery.SourceDirectory);
            var evidence = G3SamplingRecovery.ReadColumnObservation(root, archive, deadline.Token);
            Assert.Equal(SchemaFiles.HashValue(evidence.Observed.Published.Metadata), SchemaFiles.HashValue(before));
            sampledTableId = evidence.Approval.Journal.Table!.EntityId;
        }

        if (sampledTableId is null)
        {
            // 類型碼只由同組織已發布、同正式 GUID 的 SDK 結果取得，不能從系統欄差集猜測。
            using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            var created = ReadPublishedObjectTypes(definition, after, deadline.Token);
            var normalized = G4PlatformNativeAdditions.NormalizePhase11(before, after, created, deadline.Token);
            RequireExpectedMetadataDelta(before, normalized, definition);
            output.WriteLine("Exact native structures verified for {0} published tables.", created.Length);
        }
        else
        {
            RequireExpectedMetadataDelta(before, after, definition, sampledTableId);
        }
        foreach (var expected in definition.Entities)
        {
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
    /// 明示提供歷史兩端時才離線驗證。整對顛倒、單端重複皆須拒絕；
    /// 正向資料另核對全部既有正式識別及階段二十二表。此測試不建立 SDK 連線。
    /// </summary>
    [G3HistoricalPairFact]
    public void HistoricalPhasePairIsBoundToBothOriginalExports()
    {
        var beforePath = RequiredPath("GS2_G3_HISTORICAL_BEFORE");
        var afterPath = Environment.GetEnvironmentVariable("GS2_G3_HISTORICAL_AFTER");
        if (string.IsNullOrWhiteSpace(afterPath))
            throw new InvalidDataException("Missing paired historical export.");
        var pair = ReadPhasePair(beforePath, afterPath);
        G3ProductPhase.RequirePlanningBaseline(pair.Before);
        Assert.Throws<InvalidDataException>(() => G3ProductPhase.RequireBaseline(pair.Before));
        Assert.Throws<InvalidDataException>(() => G3ProductPhase.RequirePlanningBaseline(
            pair.Before with { Version = "unexpected" }));
        SchemaAddOnlyReadbackTests.Compare(pair.Before, pair.After);
        Assert.Equal(22, pair.After.Entities.Count - pair.Before.Entities.Count);
        Assert.Throws<InvalidDataException>(() => ReadPhasePair(beforePath, beforePath));
        Assert.Throws<InvalidDataException>(() => ReadPhasePair(afterPath, beforePath));
    }

    /// <summary>
    /// 只有 12 月 6 日取樣前至 7 日完工的原始配對早於週快照。
    /// 固定兩端原件並驗證當時四表及所有前置鍵；目前部署及其他配對仍須五表。
    /// 兩個檔案各由同一個限量串流先比對摘要再解析，防止中途換檔。
    /// </summary>
    internal static (SchemaSnapshot Before, SchemaSnapshot After) ReadPhasePair(string beforePath, string afterPath)
    {
        var before = SchemaFiles.ReadBeforeSnapshot(beforePath);
        var after = SchemaFiles.ReadBeforeSnapshot(afterPath);
        if (before.Entities.Any(table => table.LogicalName == "new_gs2weeklysnapshot"))
        {
            G3ProductPhase.RequireBaseline(before);
            G3ProductPhase.RequireBaseline(after);
            return (before, after);
        }

        var original = SchemaFiles.ReadOriginalPhase11Pair(beforePath, afterPath);
        G3ProductPhase.RequireCrA011Baseline(original.Before);
        G3ProductPhase.RequireCrA011Baseline(original.After);
        return original;
    }

    /// <summary>
    /// 獨立檢驗第 11 階段新增的表及原樣本保留。除具正式 ID 的樣本外，原表欄／鍵數和選項集合需一致。
    /// 實機呼叫端必須先重驗樣本原件與 before 等值。一般 G3 批次維持原本的 22 張新表核對。
    /// </summary>
    internal static void RequireExpectedMetadataDelta(SchemaSnapshot before, SchemaSnapshot after, SchemaDefinition definition,
        Guid? sampledTableId = null)
    {
        SchemaAddOnlyReadbackTests.Compare(before, after);
        var earlierIds = before.Entities.Select(entity => entity.Id).ToHashSet();
        var newTables = definition.Entities.Select(entity => entity.LogicalName);
        if (sampledTableId.HasValue)
        {
            _ = Assert.Single(before.Entities, entity => entity.Id == sampledTableId && entity.LogicalName == G3DateOnlySampling.Table);
            newTables = newTables.Where(name => name != G3DateOnlySampling.Table);
        }
        Assert.Equal(newTables.Order(StringComparer.Ordinal),
            after.Entities.Where(entity => !earlierIds.Contains(entity.Id)).Select(entity => entity.LogicalName).Order(StringComparer.Ordinal));
        var afterTables = after.Entities.ToDictionary(entity => entity.Id);
        foreach (var earlier in before.Entities)
        {
            var current = afterTables[earlier.Id];
            if (earlier.Id == sampledTableId)
                RequireSampledTableAdditions(earlier, current);
            else
                Assert.Equal(earlier.Fields.Count, current.Fields.Count);
            Assert.Equal(earlier.Keys.Count, current.Keys.Count);
            var fields = current.Fields.ToDictionary(field => field.Id);
            foreach (var field in earlier.Fields)
                Assert.Equal(field.Options.Order(), fields[field.Id].Options.Order());
        }
    }

    /// <summary>只接受已觀察樣本的剩餘四欄及兩個新查閱的固定系統衍生欄；其餘差異會使讀回失敗。</summary>
    private static void RequireSampledTableAdditions(SchemaEntityState before, SchemaEntityState after)
    {
        var oldIds = before.Fields.Select(field => field.Id).ToHashSet();
        var addedNames = after.Fields.Where(field => !oldIds.Contains(field.Id)).Select(field => field.LogicalName).ToArray();
        var added = addedNames.ToHashSet(StringComparer.Ordinal);
        Assert.Equal(addedNames.Length, added.Count);
        string[] retained = ["new_name", "new_startdate"];
        Assert.Equal(retained, before.Fields.Where(field =>
            field.LogicalName is "new_name" or "new_startdate").Select(field => field.LogicalName).Order(StringComparer.Ordinal));
        string[] required = ["new_contactid", "new_enddate", "new_reason", "new_tenantid"];
        Assert.All(required, name => Assert.True(added.Remove(name), name));
        Assert.All(added, name => Assert.True(name is
            "new_contactidname" or "new_contactidyominame" or "new_tenantidname" or "new_tenantidyominame", name));
    }

    /// <summary>從固定測試組織一次只讀表層，逐個核對正式 GUID 與物件型別碼。租約在純值交付前歸還。</summary>
    private static G4PlatformNativeAdditions.CreatedTable[] ReadPublishedObjectTypes(
        SchemaDefinition definition, SchemaSnapshot exported, CancellationToken ct)
    {
        var target = OrganizationCatalog.LoadDefault().GetTest("goodshepherd20");
        using var configuration = (IDisposable)DeploymentConfiguration.Create(typeof(UserSecretsOrganizationConnector).Assembly);
        var connector = new UserSecretsOrganizationConnector((Microsoft.Extensions.Configuration.IConfiguration)configuration);
        using var lease = connector.Connect(target.Name);
        ProductionGuard.VerifyServer(lease.Service, target, ct);
        ct.ThrowIfCancellationRequested();
        var response = Assert.IsType<RetrieveAllEntitiesResponse>(lease.Service.Execute(new RetrieveAllEntitiesRequest
        {
            EntityFilters = EntityFilters.Entity, RetrieveAsIfPublished = false
        }));
        ct.ThrowIfCancellationRequested();
        var entities = response.EntityMetadata;
        Assert.NotNull(entities);
        Assert.InRange(entities.Length, 22, 4096);
        var expected = definition.Entities.Select(row => row.LogicalName).ToHashSet(StringComparer.Ordinal);
        var chosen = entities.Where(entity => expected.Contains(entity.LogicalName)).ToDictionary(entity => entity.LogicalName, StringComparer.Ordinal);
        Assert.Equal(expected.Count, chosen.Count);
        return definition.Entities.Select(row =>
        {
            ct.ThrowIfCancellationRequested();
            var sdk = chosen[row.LogicalName];
            var snapshot = Assert.Single(exported.Entities, entity => entity.LogicalName == row.LogicalName);
            Assert.Equal(snapshot.Id, sdk.MetadataId);
            Assert.True(sdk.ObjectTypeCode is >= 10_000);
            return new G4PlatformNativeAdditions.CreatedTable(row.LogicalName, snapshot.Id, sdk.ObjectTypeCode!.Value);
        }).ToArray();
    }

    /// <summary>取得呼叫端指定的證據檔，缺漏時回報環境欄位名稱，避免輸出原始路徑或內容。</summary>
    private static string RequiredPath(string variable) => Environment.GetEnvironmentVariable(variable) is { Length: > 0 } path
        ? path : throw new InvalidDataException("A readback evidence file is required for " + variable + ".");
}
