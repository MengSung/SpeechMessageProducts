/*
 * 檔案整體說明
 *
 * 目的與定位：以合成 SDK 驗 G4-0 平台七張表的離線首寫前置、只新增及精確發布邊界。
 * 主要流程：重用 G4 生命週期測試的合成 G3 夾具，驗證同一份核准計畫新增七張表、八鍵與五個檢視。
 * 注入已發布 G3 缺項、原生命週期、待發布 UI、已存在平台表與未知 DateOnly 線上預設，確認停止位置。
 * 以兩組原生訊息範本核對新表、副作用與根元件，注入物件型別碼、目標集合、關聯識別／歸屬及發布後漂移。
 * 隔離與生命週期：每案的 SDK、寫入回執與暫存目錄由合成夾具擁有，所有呼叫同步排空後才清理。
 * 沒有實機、SQL 或網路。通過只證明指定合成回應，真實 D365 預設仍須以已發布原件核對。
 */
using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>離線測試平台首批的明確範圍，不以一般 CLI 或現有生命週期命令執行。</summary>
public sealed class G4PlatformApplyTests
{
    private static readonly string[] LookupTargets = ["account", "contact", "new_linechannel"];

    /// <summary>驗證七表、八鍵、五檢視與精確原生增量，涵蓋明列及由根包含子元件兩種方案回應。</summary>
    /// <param name="implicitChildren">讓替身的 Core 根自動包含關聯、欄與鍵，省略逐筆元件。</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PlatformCandidateCreatesSevenTablesAndOnlyTheExpectedComponents(bool implicitChildren)
    {
        using var fixture = new G4LifecycleApplyTests.Fixture(platform: true);
        var metadata = fixture.Sdk.Metadata;
        metadata.IncludeChildrenThroughRoot = implicitChildren;
        var keysBefore = metadata.KeyCreates;
        var datesBefore = metadata.DateOnlyCreates;
        var viewsBefore = fixture.Sdk.Ui.ViewCreates;
        var plan = fixture.Engine.PlanPlatform(fixture.Definition, default);
        Assert.Equal(7, plan.Operations.Count(operation => operation.Kind == "CreateEntity"));
        Assert.Equal(8, plan.Operations.Count(operation => operation.Kind == "CreateKey"));
        Assert.All(plan.Operations, operation => Assert.True(G4ProductPhase.IsPlatformTable(operation.Entity)));
        Assert.Equal(5, plan.Ui!.Views.Count);
        Assert.Throws<InvalidDataException>(() => fixture.Engine.Apply(plan, fixture.Definition, default));

        var journal = Path.Combine(fixture.Root, "first-attempt");
        var result = fixture.Engine.ApplyPlatform(plan, fixture.Definition, default, journal);
        Assert.True(File.Exists(Path.Combine(journal, "in-flight.json")));

        Assert.Empty(result.Operations);
        Assert.Empty(result.PendingKeys);
        Assert.Equal(0, result.Ui!.Changes);
        Assert.Equal(8, metadata.KeyCreates - keysBefore);
        Assert.Equal(1, metadata.DateOnlyCreates - datesBefore);
        Assert.Equal(5, fixture.Sdk.Ui.ViewCreates - viewsBefore);
        Assert.Empty(fixture.Sdk.Inserts);
        Assert.Contains(false, fixture.Sdk.PreciseReads);
        Assert.Contains(true, fixture.Sdk.PreciseReads);
        var targets = XElement.Parse(Assert.Single(fixture.Sdk.Publications)).Descendants("entity").Select(item => item.Value);
        Assert.Equal(fixture.Definition.Entities.Select(entity => entity.LogicalName).Concat(LookupTargets)
            .Order(StringComparer.Ordinal), targets);
        var before = SchemaFiles.ReadBeforeSnapshot(Path.Combine(fixture.Root, "before-metadata.json"));
        var after = SchemaFiles.ReadBeforeSnapshot(Path.Combine(fixture.Root, "after-metadata.json"));
        Assert.Empty(before.Entities.Where(entity => G4ProductPhase.IsPlatformTable(entity.LogicalName)));
        Assert.Equal(7, after.Entities.Count(entity => G4ProductPhase.IsPlatformTable(entity.LogicalName)));
        Assert.Equal(82, after.Filters.Count - before.Filters.Count);
        Assert.Equal(117, after.Steps.Count - before.Steps.Count);
        var priorComponentIds = before.Components.Select(component => component.Id).ToHashSet();
        var explicitRelationships = after.Components.Where(component => component.Type == 10 &&
            !priorComponentIds.Contains(component.Id)).ToArray();
        if (implicitChildren)
            Assert.Empty(explicitRelationships);
        else
            Assert.NotEmpty(explicitRelationships);
        Assert.Equal(0, fixture.Engine.Verify(fixture.Definition, default).Ui!.Changes);
    }

    /// <summary>第 11 階段的鍵與 UI、或第 12 階段原生命週期有缺項時，完全不進七表首寫。</summary>
    /// <param name="fault">獨立注入的已發布缺項或待發布漂移。</param>
    [Theory]
    [InlineData("g3-key")]
    [InlineData("g3-view")]
    [InlineData("missing-published-option")]
    [InlineData("unpublished-option")]
    [InlineData("old-label")]
    [InlineData("pending-metadata")]
    [InlineData("pending-ui")]
    public void PlatformCandidateRequiresCompletedPublishedPrerequisites(string fault)
    {
        using var fixture = new G4LifecycleApplyTests.Fixture(platform: true);
        var writes = fixture.Sdk.Metadata.WriteCount;
        fixture.Sdk.Inject(fault);

        Assert.Throws<InvalidDataException>(() => fixture.Engine.PlanPlatform(fixture.Definition, default));

        Assert.Equal(writes, fixture.Sdk.Metadata.WriteCount);
        Assert.Empty(fixture.Sdk.Publications);
        Assert.False(File.Exists(Path.Combine(fixture.Root, "before-metadata.json")));
    }

    /// <summary>其他組織與手工改寫的定義不得借用專用接點的權限。</summary>
    [Fact]
    public void PlatformCandidateRejectsOtherOrganizationsAndChangedDefinitions()
    {
        using var fixture = new G4LifecycleApplyTests.Fixture(platform: true);
        var catalog = OrganizationCatalog.LoadDefault();
        var other = new SchemaDeploymentEngine(fixture.Sdk, fixture.Root, new SchemaEngineTests.Clock(),
            catalog.GetTest("construction"), catalog);
        Assert.Throws<InvalidDataException>(() => other.PlanPlatform(fixture.Definition, default));
        Assert.Throws<InvalidDataException>(() => fixture.Engine.PlanPlatform(fixture.Definition with
        {
            Entities = fixture.Definition.Entities.Select(entity => entity.LogicalName == "new_billingperiod"
                ? entity with { DisplayName = "合成未核准名稱" } : entity).ToArray()
        }, default));
        Assert.Empty(fixture.Sdk.PreciseReads);
        Assert.False(File.Exists(Path.Combine(fixture.Root, "before-metadata.json")));
    }

    /// <summary>已產生候選後新出現的未發布 UI 必須在套用入口再次發現，既有寫入數保持不變。</summary>
    [Fact]
    public void PlatformCandidateRejectsPendingUiAddedAfterPlanning()
    {
        using var fixture = new G4LifecycleApplyTests.Fixture(platform: true);
        var plan = fixture.Engine.PlanPlatform(fixture.Definition, default);
        var writes = fixture.Sdk.Metadata.WriteCount;
        fixture.Sdk.Inject("pending-ui");

        Assert.Throws<InvalidDataException>(() => fixture.Engine.ApplyPlatform(plan, fixture.Definition, default));
        Assert.Equal(writes, fixture.Sdk.Metadata.WriteCount);
        Assert.Empty(fixture.Sdk.Publications);
        Assert.False(File.Exists(Path.Combine(fixture.Root, "before-metadata.json")));
    }

    /// <summary>同名表或既有正式元件被混入候選時，單獨的首批守門必須拒絕。</summary>
    [Fact]
    public void PlatformCandidateRefusesPriorTableOrExistingComponent()
    {
        using var fixture = new G4LifecycleApplyTests.Fixture(platform: true);
        var plan = fixture.Engine.PlanPlatform(fixture.Definition, default);
        var before = SchemaMetadata.Read(fixture.Sdk, OrganizationCatalog.LoadDefault().GetTest("goodshepherd20"), default);
        var existing = before.Entities[0] with { LogicalName = "new_billingperiod" };
        Assert.Throws<InvalidDataException>(() => G4ProductPhase.RequirePlatformAddOnly(plan, before with
        {
            Entities = [.. before.Entities, existing]
        }));
        Assert.Throws<InvalidDataException>(() => G4ProductPhase.RequirePlatformAddOnly(plan with
        {
            Operations = [.. plan.Operations, new SchemaOperation("IncludeEntity", "account", "account", before.Entities[0].Id)]
        }, before));
    }

    /// <summary>原生欄位、物件型別或未受權關聯在定向發布前被拒，保留寫前封存且無發布後回執。</summary>
    /// <param name="fault">兩來源一致但與正式表結果不符的原生增量，或未核定的 Core 關聯元件。</param>
    [Theory]
    [InlineData("wrong-platform-otc")]
    [InlineData("missing-platform-target")]
    [InlineData("unknown-platform-relationship")]
    [InlineData("wrong-platform-relationship-root")]
    public void PlatformCandidateRejectsUnprovenNativeDeltasBeforePublish(string fault)
    {
        using var fixture = new G4LifecycleApplyTests.Fixture(platform: true);
        var plan = fixture.Engine.PlanPlatform(fixture.Definition, default);
        fixture.Sdk.Inject(fault);

        Assert.Throws<InvalidDataException>(() => fixture.Engine.ApplyPlatform(plan, fixture.Definition, default));

        Assert.Empty(fixture.Sdk.Publications);
        Assert.True(File.Exists(Path.Combine(fixture.Root, "before-metadata.json")));
        Assert.False(File.Exists(Path.Combine(fixture.Root, "after-metadata.json")));
        Assert.Equal(7, fixture.Sdk.Metadata.Entities.Count(entity => G4ProductPhase.IsPlatformTable(entity.LogicalName)));
    }

    /// <summary>只在定向發布後變動原生步驟或表型別碼，驗已發布版本再個別核對並拒發成功結果。</summary>
    /// <param name="fault">由發布回應注入的簽章或完整表的物件型別碼異動。</param>
    [Theory]
    [InlineData("post-platform-registration")]
    [InlineData("post-platform-otc")]
    public void PlatformCandidateRechecksPublishedNativeDeltas(string fault)
    {
        using var fixture = new G4LifecycleApplyTests.Fixture(platform: true);
        var plan = fixture.Engine.PlanPlatform(fixture.Definition, default);
        fixture.Sdk.Inject(fault);

        Assert.Throws<InvalidDataException>(() => fixture.Engine.ApplyPlatform(plan, fixture.Definition, default));

        Assert.Single(fixture.Sdk.Publications);
        Assert.True(File.Exists(Path.Combine(fixture.Root, "after-metadata.json")));
    }

    /// <summary>未查證的 DateOnly 寫回預設或在先行表出現的新待發布 UI 皆須停在發布之前。</summary>
    /// <param name="fault">只在建立後注入的漂移來源。</param>
    [Theory]
    [InlineData("dateonly-wire")]
    [InlineData("late-prerequisite-ui")]
    [InlineData("late-other-metadata")]
    public void PlatformCandidateDoesNotPublishUnknownServerDefaults(string fault)
    {
        using var fixture = new G4LifecycleApplyTests.Fixture(platform: true);
        var plan = fixture.Engine.PlanPlatform(fixture.Definition, default);
        var injected = false;
        fixture.Sdk.Ui.OnFullMetadataRead = (table, _) =>
        {
            if (table.LogicalName != "new_platformquotasnapshot" || table.Attributes
                .SingleOrDefault(field => field.LogicalName == "new_snapshotdate") is not DateTimeAttributeMetadata date)
                return;
            if (fault == "dateonly-wire")
                date.Description = new Label("合成未核准日期預設", 1028);
            else if (!injected && fault == "late-prerequisite-ui")
                fixture.Sdk.Inject("pending-ui");
            else if (!injected)
            {
                var existing = fixture.Sdk.Metadata.Entities.Single(entity => entity.LogicalName == "new_registration_form");
                existing.IsAuditEnabled = new BooleanManagedProperty(existing.IsAuditEnabled?.Value != true);
            }
            injected = true;
        };

        Assert.Throws<InvalidDataException>(() => fixture.Engine.ApplyPlatform(plan, fixture.Definition, default));
        Assert.True(injected);
        Assert.Empty(fixture.Sdk.Publications);
        Assert.True(File.Exists(Path.Combine(fixture.Root, "before-metadata.json")));
        Assert.False(File.Exists(Path.Combine(fixture.Root, "after-metadata.json")));
    }
}
