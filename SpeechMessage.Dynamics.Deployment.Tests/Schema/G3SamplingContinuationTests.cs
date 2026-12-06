/*
檔案整體說明
目的與定位：離線驗 G3 核定樣本的同輪收據能排除已發送和異組織資料，只回未送出的操作。
主要流程：原始組織匯出由正式規劃器重算，再以單案合成的讀回與 SDK 回應重播各個斷點。
注入遺失回應、錯誤摘要、欄位身分、雙來源差異及未知純值，確定拒絕續跑，不發布部分結果。
使用邊界與維護：僅讀明示的封存證據，正式讀取器在解析後立即關閉檔案。無網路、部署、
業務資料、憑證或背景作業。各案模型彼此獨立，結束後無待釋放的連線或跨案狀態。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Xrm.Sdk.Metadata;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessage.Dynamics.Deployment.Tests.Live.Gs2;
using Xunit;
using Flow = SpeechMessage.Dynamics.Deployment.Schema.G3SamplingContinuation;
using Scalar = SpeechMessage.Dynamics.Deployment.UiMetadataPublicationGuard.Scalar;
using Snapshot = SpeechMessage.Dynamics.Deployment.UiMetadataPublicationGuard.Snapshot;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>重播兩筆原核定新增，驗完整純值、唯一正式身分及同輪續作邊界。</summary>
public sealed class G3SamplingContinuationTests
{
    private const string Table = "new_blockeddate";
    private const string Column = "new_startdate";
    private const string Attributes = Table + ".Attributes";

    /// <summary>最小樣本各階段只回尚未送出的原操作。一般規劃器仍拒絕部分既有表。</summary>
    [G3PriorExportFact]
    public void Returns_Only_The_Unsent_Operations_From_The_Original_Sample()
    {
        var f = Setup();
        var empty = f.Journal with { TableStatus = Flow.Status.NotSent, Table = null };
        var remaining = Verify(f, empty, null, null, f.Before);
        Assert.Collection(remaining,
            row => Assert.Equal(new Flow.Remaining(new("CreateEntity", Table, "new_name", Guid.Empty), null), row),
            row => Assert.Equal(new Flow.Remaining(new("CreateAttribute", Table, Column, Guid.Empty), null), row));
        var field = Assert.Single(Verify(f, f.Journal, f.AfterTable, null, f.AfterTable));
        Assert.Equal(new Flow.Remaining(new("CreateAttribute", Table, Column, Guid.Empty), f.EntityId), field);
        Assert.Empty(Verify(f, Complete(f, f.AfterColumn), f.AfterTable, f.AfterColumn, f.AfterColumn));
        var published = f.AfterColumn with { Published = f.AfterColumn.Working };
        Assert.Empty(Verify(f, Complete(f, published), f.AfterTable, published, published));
        var definition = SchemaFiles.LoadG3ProductPhase(f.Root);
        Assert.Throws<InvalidDataException>(() => SchemaPlanner.Create(definition, f.AfterTable.Working.Metadata, DateTimeOffset.UnixEpoch));
    }

    /// <summary>送件中斷、缺 ID、同名換 ID 和未由獨立摘要固定的收據一律拒絕。</summary>
    [G3PriorExportFact]
    public void Rejects_Lost_And_Replaced_Receipts()
    {
        var f = Setup();
        Assert.Throws<InvalidDataException>(() => Verify(f, f.Journal with { TableStatus = Flow.Status.InFlight, Table = null }, null, null, f.Before));
        Assert.Throws<InvalidDataException>(() => Verify(f, f.Journal with { ColumnStatus = Flow.Status.InFlight }, f.AfterTable, null, f.AfterTable));
        Assert.Throws<InvalidDataException>(() => Verify(f, f.Journal with { Table = null }, f.AfterTable, null, f.AfterTable));
        var wrongTable = f.Journal with { Table = f.Journal.Table! with { EntityId = Guid.NewGuid() } };
        var wrongPrimary = f.Journal with { Table = f.Journal.Table! with { PrimaryId = Guid.NewGuid() } };
        Assert.Throws<InvalidDataException>(() => Verify(f, wrongTable, f.AfterTable, null, f.AfterTable));
        Assert.Throws<InvalidDataException>(() => Verify(f, wrongPrimary, f.AfterTable, null, f.AfterTable));
        var completed = Complete(f, f.AfterColumn);
        var wrongField = completed with { Column = completed.Column! with { Id = Guid.NewGuid() } };
        Assert.Throws<InvalidDataException>(() => Verify(f, wrongField, f.AfterTable, f.AfterColumn, f.AfterColumn));
        Assert.Throws<InvalidDataException>(() => Flow.Verify(f.Root, f.Plan, f.Before, f.Baseline,
            f.Journal, "wrong", f.AfterTable, null, f.AfterTable, CancellationToken.None));
        Assert.Throws<OperationCanceledException>(() => Flow.Verify(f.Root, f.Plan, f.Before, f.Baseline, f.Journal,
            SchemaFiles.HashValue(f.Journal), f.AfterTable, null, f.AfterTable, new CancellationToken(true)));
    }

    /// <summary>完整雙來源比對拒絕別線改動、異組織、欄序或新預設漂移，即使事後有新摘要也不能補救。</summary>
    [G3PriorExportFact]
    public void Rejects_Foreign_Org_And_Both_Source_Drift()
    {
        var f = Setup();
        var altered = f.AfterTable with { Working = Change(f.AfterTable.Working, "contact.Description", new("System.String", "其他線")) };
        Assert.Throws<InvalidDataException>(() => Verify(f, f.Journal, f.AfterTable, null, altered));
        var wrongOrg = f.AfterTable with { Published = f.AfterTable.Published with
            { Metadata = f.AfterTable.Published.Metadata with { OrganizationId = Guid.NewGuid() } } };
        Assert.Throws<InvalidDataException>(() => Verify(f, f.Journal, f.AfterTable, null, wrongOrg));
        var incomplete = new Dictionary<string, Scalar>(f.Before.Working.Wire.Values, StringComparer.Ordinal);
        Assert.True(incomplete.Remove("contact.Privileges"));
        var shortSource = f.Before.Working with { Wire = new(incomplete) };
        Assert.Throws<InvalidDataException>(() => Flow.Prepare(f.Root, f.Baseline.OperationId, f.Plan, new(shortSource, shortSource), CancellationToken.None));
        var root = Attributes + "[id:" + f.ColumnId.ToString("D") + "]";
        var unknown = f.AfterColumn with { Working = Change(f.AfterColumn.Working, root + ".MetadataId", new("Unknown", f.ColumnId)) };
        Assert.Throws<InvalidDataException>(() => Flow.Fingerprint(unknown, CancellationToken.None));
        var unsupported = f.AfterColumn with { Working = Change(f.AfterColumn.Working, root + ".UnknownServerDefault", new("System.Boolean", true)) };
        Assert.Throws<InvalidDataException>(() => Verify(f, Complete(f, unsupported), f.AfterTable, unsupported, unsupported));
        var wrongDate = f.AfterColumn with { Working = Change(f.AfterColumn.Working, root + ".DateTimeBehavior.Value", new("System.String", "UserLocal")) };
        Assert.Throws<InvalidDataException>(() => Verify(f, Complete(f, wrongDate), f.AfterTable, wrongDate, wrongDate));
        var publishedOnly = f.AfterColumn with { Published = f.AfterColumn.Working, Working = f.AfterTable.Working };
        Assert.Throws<InvalidDataException>(() => Verify(f, Complete(f, publishedOnly), f.AfterTable, publishedOnly, publishedOnly));
    }

    /// <summary>完成的同輪欄位回應和雙來源摘要。</summary>
    private static Flow.Journal Complete(Fixture f, Flow.Readback after) =>
        f.Journal with { ColumnStatus = Flow.Status.Captured, Column = new(f.ColumnId, Flow.Fingerprint(after, CancellationToken.None)) };

    /// <summary>依單案原基線及收據供離線重播。</summary>
    private static IReadOnlyList<Flow.Remaining> Verify(Fixture f, Flow.Journal journal, Flow.Readback? table,
        Flow.Readback? column, Flow.Readback current) => Flow.Verify(f.Root, f.Plan, f.Before, f.Baseline,
            journal, SchemaFiles.HashValue(journal), table, column, current, CancellationToken.None);

    /// <summary>只變更故障注入的單一讀回。</summary>
    private static Flow.Source Change(Flow.Source input, string path, Scalar value) =>
        input with { Wire = new Snapshot(new Dictionary<string, Scalar>(input.Wire.Values, StringComparer.Ordinal) { [path] = value }) };

    /// <summary>以封存匯出建立首寫前計畫，樣本相關 SDK 純值為合成。</summary>
    private static Fixture Setup()
    {
        var root = DeploymentCli.FindRepositoryRoot();
        var metadata = SchemaFiles.ReadBeforeSnapshot(Environment.GetEnvironmentVariable("GS2_G3_PRIOR_EXPORT")!);
        var definition = SchemaFiles.LoadG3ProductPhase(root);
        var savedPlan = Environment.GetEnvironmentVariable("GS2_G3_SAMPLING_PLAN");
        var plan = string.IsNullOrWhiteSpace(savedPlan) ? SchemaPlanner.Create(definition, metadata, DateTimeOffset.UnixEpoch) : SchemaFiles.ReadPlan(savedPlan);
        var wire = new Dictionary<string, Scalar>(StringComparer.Ordinal);
        foreach (var entity in metadata.Entities.Where(row => G3ProductPhase.IsExistingTarget(row.LogicalName)))
        {
            wire.Add(entity.LogicalName, new("Contract", typeof(EntityMetadata).FullName));
            wire.Add(entity.LogicalName + ".MetadataId", new("System.Guid", entity.Id));
            wire.Add(entity.LogicalName + ".Description", new("null", null));
            AddCollections(wire, entity.LogicalName, entity.Fields.Count, entity.Keys.Count);
        }
        var old = new Flow.Source(metadata, new(wire));
        var before = new Flow.Readback(old, old);
        var baseline = Flow.Prepare(root, Guid.NewGuid(), plan, before, CancellationToken.None);
        var entityId = Guid.NewGuid();
        var primaryId = Guid.NewGuid();
        var columnId = Guid.NewGuid();
        var primary = Attributes + "[id:" + primaryId.ToString("D") + "]";
        var tableWire = new Dictionary<string, Scalar>(wire, StringComparer.Ordinal)
        {
            [Table] = new("Contract", typeof(EntityMetadata).FullName),
            [Table + ".MetadataId"] = new("System.Guid", entityId),
            [Table + ".LogicalName"] = new("System.String", Table),
            [Table + ".PrimaryNameAttribute"] = new("System.String", "new_name"),
            [Table + ".OwnershipType"] = new(typeof(OwnershipTypes).FullName!, (long)OwnershipTypes.UserOwned),
            [Table + ".IsAuditEnabled.Value"] = new("System.Boolean", true),
            [primary] = new("Contract", typeof(StringAttributeMetadata).FullName),
            [primary + ".MetadataId"] = new("System.Guid", primaryId),
            [primary + ".LogicalName"] = new("System.String", "new_name"),
            [primary + ".MaxLength"] = new("System.Int32", 100),
            [primary + ".IsAuditEnabled.Value"] = new("System.Boolean", true),
            [primary + ".IsSecured"] = new("System.Boolean", false),
            [primary + ".RequiredLevel.Value"] = new(typeof(AttributeRequiredLevel).FullName!, (long)AttributeRequiredLevel.ApplicationRequired),
        };
        AddCollections(tableWire, Table, 1, 0);
        var primaryState = new SchemaFieldState(primaryId, "new_name", "string", 100, "ApplicationRequired", false, [], "", "", [], false, true);
        var created = new SchemaEntityState(entityId, Table, Table + "id", "new_name", "UserOwned", true, true, false, [primaryState], []);
        var createdMetadata = metadata with
        {
            Entities = [.. metadata.Entities, created],
            Components = [.. metadata.Components, new(Guid.NewGuid(), 1, entityId) { RootBehavior = 0 }]
        };
        var tableSource = new Flow.Source(createdMetadata, new(tableWire));
        var afterTable = new Flow.Readback(tableSource, tableSource);
        var path = Attributes + "[id:" + columnId.ToString("D") + "]";
        var columnWire = new Dictionary<string, Scalar>(tableWire, StringComparer.Ordinal) { [Attributes] = new("Collection", 2) };
        var spec = definition.Entities.Single(row => row.LogicalName == Table).Fields.Single(row => row.LogicalName == Column);
        var delta = new UiMetadataPublicationGuard.SchemaDelta();
        delta.Add(delta.CaptureAttribute(Table, SchemaDeploymentEngine.Attribute(spec, true, metadata.LanguageCode), CancellationToken.None), columnId);
        foreach (var piece in delta.Additions.Single().Values) columnWire.Add(path + piece.Key, piece.Value);
        var field = new SchemaFieldState(columnId, Column, "datetime", null, "ApplicationRequired", false, [], "DateOnly", "DateOnly", [], false, true);
        var final = new Flow.Source(createdMetadata with { Entities = [.. metadata.Entities, created with { Fields = [primaryState, field] }] }, new(columnWire));
        var journal = new Flow.Journal(baseline, Flow.Status.Captured, new(entityId, primaryId, Flow.Fingerprint(afterTable, CancellationToken.None)),
            Flow.Status.NotSent, null);
        return new(root, plan, baseline, before, afterTable, new(tableSource, final), journal, entityId, columnId);
    }

    /// <summary>補齊合成證據中的固定 SDK 集合摘要，由純值護欄驗證不缺項。</summary>
    private static void AddCollections(Dictionary<string, Scalar> wire, string entity, int fields, int keys)
    {
        wire.Add(entity + ".Attributes", new("Collection", fields));
        wire.Add(entity + ".Keys", new("Collection", keys));
        foreach (var name in new[] { ".OneToManyRelationships", ".ManyToOneRelationships", ".ManyToManyRelationships", ".Privileges" })
            wire.Add(entity + name, new("Collection", 0));
    }

    /// <summary>測試單案基線、回應及衍生純值，無可釋放資源。</summary>
    private sealed record Fixture(string Root, SchemaPlan Plan, Flow.Baseline Baseline, Flow.Readback Before, Flow.Readback AfterTable,
        Flow.Readback AfterColumn, Flow.Journal Journal, Guid EntityId, Guid ColumnId);
}
