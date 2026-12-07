/*
 * 檔案整體說明
 *
 * 目的與定位：G4-0 的只新增、Active 替代鍵和已發布檢視驗收，也可用前期匯出做離線規劃。
 * 主要功能與流程：好牧人比對生命週期舊基準、核定計畫、平台送出標記、立即寫前匯出與獨立發布匯出，
 * 同一唯讀 SDK 租約驗發布快照、七表的正式 GUID／物件型別碼、欄位、鍵、選項標籤及 Core 元件。
 * 其他兩複本仍分別使用原本的離線匯出比較。新表原生差異依正式規則移除，既有結構必須完整相同。
 * 信任邊界與生命週期：只有明示選取 G4-0 的好牧人案例會借環境鎖、組織鎖及固定測試組織租約。
 * 本機證據由有界讀取器關閉，單案租約同步排空後釋放，再歸還組態與鎖。資料僅有中繼資料純值，
 * 不接觸付款資料、憑證本文或業務資料列，不建背景工作或寫入 D365。
 * 維護與驗證：任一證據缺件、異組織、漂移、未啟用鍵或未發布檢視均拒絕。資料列拒重與兩教會清理
 * 仍依獨立業務驗收證據判定。
 */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using PowerPlatform.Dataverse.Client;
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

/// <summary>實機讀回須明示目前工作包。預設測試不開啟 SDK 或封存。</summary>
public sealed class G4ReadbackFactAttribute : FactAttribute
{
    /// <summary>僅接受固定的 G4-0 工作包開關。</summary>
    public G4ReadbackFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("GS2_D365_READBACK") != "G4-0")
            Skip = "G4 readback requires GS2_D365_READBACK=G4-0.";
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

/// <summary>離線比對其他產品與前期計畫，並依固定授權驗好牧人已發布結果。</summary>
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

    /// <summary>
    /// 以兩個核定計畫保全生命週期及平台分界。另借固定租約逐一讀取發布證據，七表的原生影響依既有守門驗證。
    /// </summary>
    [G4ReadbackFact]
    [Trait("Category", "LiveGS2")]
    [Trait("Kind", "D365Readback")]
    [Trait("WP", "G4-0")]
    public void G4_Published_Platform_Delta_And_Lifecycle_Labels_Match_Goodshepherd20()
    {
        const string organization = "goodshepherd20";
        var folder = Path.GetFullPath(Path.Combine(RequiredPath("GS2_G4_EXPORT_DIRECTORY"), organization));
        SchemaDeploymentCli.EnsureNoLinks(folder);
        var repository = DeploymentCli.FindRepositoryRoot();
        var catalog = OrganizationCatalog.Load(repository);
        var target = catalog.GetTest(organization);
        var definition = SchemaFiles.LoadG4PlatformPhase(repository, organization);
        var lifecycle = SchemaFiles.LoadG4LifecyclePhase(repository, organization);

        var before = ReadSnapshot(folder, "before.json");
        var after = ReadSnapshot(folder, "after.json");
        var lifecycleBefore = ReadSnapshot(folder, "lifecycle-before.json");
        var lifecyclePlan = ReadPlan(folder, "lifecycle-plan.json");
        var platformPlan = ReadPlan(folder, "platform-plan.json");
        G4ProductPhase.RequireBaseline(definition, before);
        G4ProductPhase.RequireBaseline(definition, after);
        Assert.Equal(organization, before.Organization);
        Assert.Equal(organization, after.Organization);
        Assert.Equal(organization, lifecycleBefore.Organization);
        Assert.Equal(Enumerable.Range(100000000, 7), LifecycleField(lifecycleBefore).Options);
        SchemaPlanner.ValidatePlan(lifecyclePlan, lifecycle, lifecycleBefore, catalog);
        G4ProductPhase.RequireLifecycleApply(lifecyclePlan, lifecycleBefore);
        Assert.Equal(2, lifecyclePlan.Operations.Count);
        G4ProductPhase.RequireLifecycleDelta(lifecycleBefore, before, lifecyclePlan);

        Assert.Equal(SchemaFiles.HashValue(before), platformPlan.Fingerprint);
        SchemaPlanner.ValidatePlan(platformPlan, definition, before, catalog);
        G4ProductPhase.RequirePlatformAddOnly(platformPlan, before);
        Assert.Equal(127, platformPlan.Operations.Count);
        var completed = SchemaPlanner.Create(lifecycle, before, DateTimeOffset.UnixEpoch, catalog);
        Assert.Empty(completed.Operations);
        Assert.Empty(completed.PendingKeys);

        var sharedDirectory = DeploymentCli.GetSharedOrganizationLockDirectory();
        var lockDirectory = Path.Combine(Path.GetDirectoryName(sharedDirectory)!, "locks");
        using var environmentLock = G3SamplingSdk.BorrowEnvironmentLock(lockDirectory, DateTimeOffset.UtcNow,
            out var remaining, purpose: "Phase12PlatformFirst");
        using var deadline = new CancellationTokenSource(remaining < TimeSpan.FromMinutes(5) ? remaining : TimeSpan.FromMinutes(5));
        var ct = deadline.Token;
        var artifactRoot = Path.Combine(repository, "artifacts", "d365", organization);
        using var organizationLock = OrganizationWriteLock.Acquire(artifactRoot, TimeSpan.FromSeconds(20), sharedDirectory, ct);
        RequirePlatformAttempt(sharedDirectory, before, platformPlan);
        var configuration = DeploymentConfiguration.Create(typeof(UserSecretsOrganizationConnector).Assembly);
        using var configurationOwner = (IDisposable)configuration;
        var connector = new UserSecretsOrganizationConnector(configuration);
        using var lease = connector.Connect(organization);
        var service = Assert.IsType<OnPremiseClient>(lease.Service);
        service.Timeout = TimeSpan.FromSeconds(90);
        ProductionGuard.VerifyServer(service, target, ct);

        var published = SchemaMetadata.Read(service, target, ct, retrieveAsIfPublished: false);
        G4ProductPhase.RequireBaseline(definition, published);
        Assert.Equal(SchemaFiles.HashValue(published), SchemaFiles.HashValue(after));

        var (created, components) = ReadPublishedPlatform(service, definition, published, ct);
        G4ProductPhase.RequirePlatformExistingUnchanged(before, after, created, components, ct);
        var platform = SchemaPlanner.Create(definition, published, DateTimeOffset.UnixEpoch, catalog);
        Assert.Empty(platform.Operations);
        Assert.Empty(platform.PendingKeys);
        var views = UiViewDeployment.Plan(service, definition, published, ct, publishedOnly: true);
        Assert.Equal(5, views.Views.Count);
        Assert.Equal(0, views.Changes);

        var beforeLifecycleField = LifecycleField(before);
        var afterLifecycleField = LifecycleField(published);
        Assert.Equal(beforeLifecycleField.Id, afterLifecycleField.Id);
        Assert.Equal(Enumerable.Range(100000000, 9), afterLifecycleField.Options);
        ct.ThrowIfCancellationRequested();
        var response = Assert.IsType<RetrieveAttributeResponse>(service.Execute(new RetrieveAttributeRequest
        {
            MetadataId = afterLifecycleField.Id, RetrieveAsIfPublished = false
        }));
        ct.ThrowIfCancellationRequested();
        Assert.Equal("account", response.AttributeMetadata.EntityLogicalName);
        G4ProductPhase.RequireLifecycleLabels(before, response.AttributeMetadata);
        G4ProductPhase.RequireLifecycleLabels(published, response.AttributeMetadata);
        output.WriteLine("Exact G4 published delta verified for {0} tables, five views and nine lifecycle options.", created.Count);
    }

    /// <summary>其他複本保留獨立匯出驗收。只驗平台表及 Active 鍵，且各自的原生命週期欄維持完整相同。</summary>
    /// <param name="organization">固定其他產品的核定測試複本，由證據根分開定位。</param>
    [G4ReadbackTheory]
    [InlineData("construction")]
    [InlineData("association")]
    [Trait("Category", "LiveGS2")]
    [Trait("Kind", "D365Readback")]
    [Trait("WP", "G4-0")]
    public void G4_Other_Test_Copies_Compare_Independent_Exports(string organization)
    {
        var folder = Path.Combine(RequiredPath("GS2_G4_EXPORT_DIRECTORY"), organization);
        var definition = SchemaFiles.LoadG4PlatformPhase(DeploymentCli.FindRepositoryRoot(), organization);
        var before = ReadSnapshot(folder, "before.json");
        var after = ReadSnapshot(folder, "after.json");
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

        var prior = before.Entities.Single(entity => entity.LogicalName == "account").Fields
            .SingleOrDefault(field => field.LogicalName == "new_lifecyclestatus");
        var current = after.Entities.Single(entity => entity.LogicalName == "account").Fields
            .SingleOrDefault(field => field.LogicalName == "new_lifecyclestatus");
        Assert.Equal(SchemaFiles.HashValue(prior), SchemaFiles.HashValue(current));
    }

    /// <summary>
    /// 依發布匯出中的正式 GUID 讀整張新表，獨立核對型別碼與欄、索引及查閱歸屬。Core 只允許清冊所列
    /// 欄鍵及由已發布雙端身分綁定的查閱關聯，原投影守門再驗列 ID、根及全部既有結構。
    /// </summary>
    private static (IReadOnlyCollection<G4PlatformNativeAdditions.CreatedTable> Created,
        IReadOnlyDictionary<(int Type, Guid ObjectId), Guid> Components) ReadPublishedPlatform(
        PowerPlatform.Dataverse.Client.OnPremiseClient service, SchemaDefinition definition, SchemaSnapshot published, CancellationToken ct)
    {
        var created = new List<G4PlatformNativeAdditions.CreatedTable>(definition.Entities.Count);
        var components = new Dictionary<(int Type, Guid ObjectId), Guid>();
        foreach (var entity in definition.Entities)
        {
            var snapshot = Assert.Single(published.Entities, row => row.LogicalName == entity.LogicalName);
            ct.ThrowIfCancellationRequested();
            var metadata = Assert.IsType<RetrieveEntityResponse>(service.Execute(new RetrieveEntityRequest
            {
                MetadataId = snapshot.Id, EntityFilters = EntityFilters.All, RetrieveAsIfPublished = false
            })).EntityMetadata;
            ct.ThrowIfCancellationRequested();
            Assert.Equal(snapshot.Id, metadata.MetadataId);
            Assert.Equal(snapshot.LogicalName, metadata.LogicalName);
            Assert.True(metadata.ObjectTypeCode is >= 10_000);
            created.Add(new(snapshot.LogicalName, snapshot.Id, metadata.ObjectTypeCode!.Value));
            components.Add((1, snapshot.Id), snapshot.Id);

            foreach (var field in entity.Fields)
            {
                ct.ThrowIfCancellationRequested();
                var observed = Assert.Single(snapshot.Fields, row => row.LogicalName == field.LogicalName);
                Assert.True(SchemaPlanner.Matches(field, observed, entity.Audit), entity.LogicalName + "." + field.LogicalName);
                Assert.Equal(entity.Audit || field.RequiresAudit, observed.Audit);
                Assert.Equal(field.Options.Select(option => option.Value).Order(), observed.Options);
                var attribute = Assert.Single(metadata.Attributes, row => row.LogicalName == field.LogicalName);
                Assert.Equal(observed.Id, attribute.MetadataId);
                components.Add((2, observed.Id), snapshot.Id);
                if (field.Type == "choice")
                    RequireChoiceLabels(field, Assert.IsType<PicklistAttributeMetadata>(attribute));
                if (field.Type == "lookup")
                {
                    var target = Assert.Single(published.Entities, row => row.LogicalName == field.Target);
                    // 清冊查閱的方法固定建於 referencing 端，兩個端點與正式 SchemaName 均需相符。
                    var relation = Assert.Single(metadata.ManyToOneRelationships, row =>
                        row.ReferencingEntity == entity.LogicalName && row.ReferencingAttribute == field.LogicalName);
                    Assert.Equal("new_" + entity.LogicalName + "_" + field.LogicalName, relation.SchemaName);
                    Assert.Equal(target.LogicalName, relation.ReferencedEntity);
                    Assert.Equal(target.PrimaryId, relation.ReferencedAttribute);
                    Assert.True(relation.MetadataId is { } relationshipId && relationshipId != Guid.Empty);
                    components.Add((10, relation.MetadataId!.Value), snapshot.Id);
                }
            }

            Assert.Equal(entity.Keys.Count, snapshot.Keys.Count);
            foreach (var key in entity.Keys)
            {
                var observed = Assert.Single(snapshot.Keys, row => row.LogicalName == key.LogicalName);
                var sdk = Assert.Single(metadata.Keys, row => row.LogicalName == key.LogicalName);
                Assert.Equal("Active", observed.Status);
                Assert.Equal(EntityKeyIndexStatus.Active, sdk.EntityKeyIndexStatus);
                Assert.Equal(observed.Id, sdk.MetadataId);
                Assert.Equal(key.Attributes.Order(StringComparer.Ordinal), observed.Attributes);
                Assert.Equal(observed.Attributes, sdk.KeyAttributes.Order(StringComparer.Ordinal));
                components.Add((14, observed.Id), snapshot.Id);
            }
        }
        return (created, components);
    }

    /// <summary>核對當次已發布局部選項完整值與唯一 LCID 1028 文字，保留正式標籤的精確大小寫及字元。</summary>
    private static void RequireChoiceLabels(SchemaField expected, PicklistAttributeMetadata metadata)
    {
        Assert.Equal(false, metadata.OptionSet.IsGlobal);
        var actual = metadata.OptionSet.Options;
        Assert.Equal(expected.Options.Count, actual.Count);
        foreach (var option in expected.Options)
        {
            var value = Assert.Single(actual, row => row.Value == option.Value);
            var label = Assert.Single(value.Label.LocalizedLabels, row => row.LanguageCode == 1028);
            Assert.Equal(option.Label, label.Label);
        }
    }

    /// <summary>送出標記在正式首寫前重驗生命週期標籤及原基準後建立，只核對固定組織、計畫和快照身分。</summary>
    private static void RequirePlatformAttempt(string sharedDirectory, SchemaSnapshot before, SchemaPlan plan)
    {
        var path = Path.Combine(sharedDirectory, "g4-phase12-platform-first-goodshepherd20", "in-flight.json");
        SchemaDeploymentCli.EnsureNoLinks(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is < 1 or > 8192) throw new InvalidDataException("G4 platform attempt evidence is incomplete.");
        using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 4 });
        var attempt = document.RootElement;
        SchemaFiles.RejectDuplicateProperties(attempt);
        Assert.Equal(before.OrganizationId, attempt.GetProperty("organizationId").GetGuid());
        Assert.Equal(plan.Sha256, attempt.GetProperty("planSha256").GetString());
        Assert.Equal(plan.Fingerprint, attempt.GetProperty("metadataFingerprint").GetString());
    }

    /// <summary>從同組織匯出找唯一原生命週期欄。</summary>
    private static SchemaFieldState LifecycleField(SchemaSnapshot snapshot) => snapshot.Entities.Single(row => row.LogicalName == "account")
        .Fields.Single(row => row.LogicalName == "new_lifecyclestatus");

    /// <summary>快照只讀固定檔名，拒絕重解析點並沿用嚴格證據讀取器。</summary>
    private static SchemaSnapshot ReadSnapshot(string directory, string name)
    {
        var path = Path.Combine(directory, name);
        SchemaDeploymentCli.EnsureNoLinks(path);
        return SchemaFiles.ReadBeforeSnapshot(path);
    }

    /// <summary>計畫檔沿用有界讀取，身分及指紋由呼叫端按原基準重新驗證。</summary>
    private static SchemaPlan ReadPlan(string directory, string name)
    {
        var path = Path.Combine(directory, name);
        SchemaDeploymentCli.EnsureNoLinks(path);
        return SchemaFiles.ReadPlan(path);
    }

    /// <summary>必要證據輸入；讀取失敗不輸出原始值或路徑。</summary>
    private static string RequiredPath(string variable) => Environment.GetEnvironmentVariable(variable) is { Length: > 0 } path
        ? path : throw new InvalidDataException("A readback evidence path is required for " + variable + ".");
}
