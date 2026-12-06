/*
檔案整體說明
目的與定位：離線核對第 11 階段最小 DateOnly 取樣的同輪續作收據，只計算原計畫的兩筆建立操作。
主要流程：保全原計畫雜湊、組織快照指紋、雙來源純值及操作 ID。依序核對持久發送標記、SDK
正式表／主欄／日期欄 ID、各回應後的雙來源及當前讀回。整個組織依原規劃投影比對，另對
G3 的所有既有查閱端點及本次新表比對完整 SDK 純值。未知日期欄增量會停止，不從寫後證據採認新預設。
使用邊界與維護：可信外層負責同一組織鎖、完整 SDK 投影、檔案先寫後讀及獨立保全摘要。
呼叫端須在每個 SDK 首寫前持久記錄發送，收到正式 ID 後先保存該 ID，再保存檢查點及獨立摘要。
只有最新摘要與同鎖當前讀回可供續作，舊收據即使雜湊正確也不能指揮新寫入。
任一發送未完成不得重送。雜湊用於完整性，不是簽章或部署授權。完整組織中查閱端點外的功能
只驗規劃投影，外層須另驗 UI 與鎖期間的隔離。本檔不寫檔、不借 SDK、不納入方案或發布。
資源只存活於單次有界比對，沒有跨組織狀態、背景工作或可釋放連線。失敗與取消均無部分輸出。
*/
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Xrm.Sdk.Metadata;
using Scalar = SpeechMessage.Dynamics.Deployment.UiMetadataPublicationGuard.Scalar;
using Snapshot = SpeechMessage.Dynamics.Deployment.UiMetadataPublicationGuard.Snapshot;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>只為同一當次取樣計算未發送的核定新增操作，回傳物件不供一般 Apply 使用。</summary>
internal static class G3SamplingContinuation
{
    private const string Table = G3DateOnlySampling.Table;
    private const string Column = G3DateOnlySampling.Column;
    private const string Attributes = Table + ".Attributes";
    private static readonly Guid OrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");

    /// <summary>外層保存的完整規劃投影及固定作用範圍的完整原子樹，兩者須同一次讀回。</summary>
    internal sealed record Source(SchemaSnapshot Metadata, Snapshot Wire);

    /// <summary>正式已發布和含未發布兩來源，不共用可變 SDK 物件。</summary>
    internal sealed record Readback(Source Published, Source Working);

    /// <summary>首寫前獨立保全的操作、原計畫及組織指紋，另以完整雙來源綁定同輪基線。</summary>
    internal sealed record Baseline(Guid OperationId, Guid OrganizationId, string PlanSha256,
        string PlanFingerprint, string BeforeReadbackSha256);

    /// <summary>尚未發送、已標記發送但證據未齊、已取得正式回應且保全檢查點。</summary>
    internal enum Status { NotSent, InFlight, Captured }

    /// <summary>建表 ID、原主名稱欄 ID 及完成後雙來源摘要，不能用名稱重查補發送失聯的真實 ID。</summary>
    internal sealed record TableReceipt(Guid EntityId, Guid PrimaryId, string ReadbackSha256);

    /// <summary>日期欄正式 ID 及同輪完成後的雙來源摘要。</summary>
    internal sealed record ColumnReceipt(Guid Id, string ReadbackSha256);

    /// <summary>按固定順序保全的兩個發送標記及正式回應。已標記但未保全的狀態一律停止。</summary>
    internal sealed record Journal(Baseline Before, Status TableStatus, TableReceipt? Table,
        Status ColumnStatus, ColumnReceipt? Column);

    /// <summary>保留原核定操作，第二步另綁已證實的正式父表 ID。</summary>
    internal sealed record Remaining(SchemaOperation Original, Guid? ParentEntityId);

    /// <summary>原計畫須對同輪完整組織投影重算。所有既有作用端點均需完整且雙來源等值。</summary>
    internal static Baseline Prepare(string repositoryRoot, Guid operationId, SchemaPlan plan, Readback before, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var selection = G3DateOnlySampling.Select(repositoryRoot, plan, before.Working.Metadata);
        return Seal(operationId, plan, before, selection, ct);
    }

    /// <summary>對已重算原計畫的雙來源建立封閉摘要。原選取與摘要在同一次驗證內使用。</summary>
    private static Baseline Seal(Guid operationId, SchemaPlan plan, Readback before, G3DateOnlySampling.Selection selection, CancellationToken ct)
    {
        if (operationId == Guid.Empty || plan.PendingKeys.Count != 0 || selection.OrganizationId != OrganizationId)
            throw Invalid();
        var published = Inspect(before.Published, ct);
        var working = Inspect(before.Working, ct);
        if (published != working || published.HasSample || published.Metadata != plan.Fingerprint)
            throw Invalid();
        return new(operationId, selection.OrganizationId, plan.Sha256, plan.Fingerprint, Fingerprint(published, working));
    }

    /// <summary>檢查點使用完整雙來源雜湊，呼叫端須在證據關閉且讀回後獨立保全。</summary>
    internal static string Fingerprint(Readback readback, CancellationToken ct) =>
        Fingerprint(Inspect(readback.Published, ct), Inspect(readback.Working, ct));

    /// <summary>只驗可信同輪資料。兩個已驗摘要須由獨立持久紀錄傳入，不能從待驗檔重新採信。</summary>
    internal static IReadOnlyList<Remaining> Verify(string repositoryRoot, SchemaPlan plan, Readback before, Baseline trustedBaseline,
        Journal journal, string trustedJournalSha256, Readback? afterTable, Readback? afterColumn, Readback current, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (journal.Before != trustedBaseline || SchemaFiles.HashValue(journal) != trustedJournalSha256 ||
            journal.TableStatus is not (Status.NotSent or Status.Captured) ||
            journal.ColumnStatus is not (Status.NotSent or Status.Captured))
            throw Invalid();

        var selection = G3DateOnlySampling.Select(repositoryRoot, plan, before.Working.Metadata);
        if (Seal(trustedBaseline.OperationId, plan, before, selection, ct) != trustedBaseline)
            throw Invalid();
        if (journal.TableStatus == Status.NotSent)
        {
            if (journal.Table != null || journal.ColumnStatus != Status.NotSent || journal.Column != null ||
                afterTable != null || afterColumn != null || Fingerprint(current, ct) != trustedBaseline.BeforeReadbackSha256)
                throw Invalid();
            // 目前無表可綁。欄操作只代表原核定順序，始終須等本輪表收據保全後再重驗。
            return Array.AsReadOnly<Remaining>([new(selection.CreateEntity, null), new(selection.CreateAttribute, null)]);
        }

        if (journal.Table is not { } table || afterTable == null || table.EntityId == Guid.Empty ||
            table.PrimaryId == Guid.Empty || table.EntityId == table.PrimaryId)
            throw Invalid();
        var tableStamp = VerifyTable(selection, before.Working, afterTable, table, ct);
        var currentStamp = Fingerprint(current, ct);
        if (journal.ColumnStatus == Status.NotSent)
        {
            if (journal.Column != null || afterColumn != null || currentStamp != tableStamp)
                throw Invalid();
            return Array.AsReadOnly<Remaining>([new(selection.CreateAttribute, table.EntityId)]);
        }

        if (journal.Column is not { } column || afterColumn == null || column.Id == Guid.Empty ||
            column.Id == table.EntityId || column.Id == table.PrimaryId)
            throw Invalid();
        var columnStamp = VerifyColumn(selection, afterTable, table, afterColumn, column, ct);
        if (currentStamp != columnStamp)
            throw Invalid();
        return Array.Empty<Remaining>();
    }

    /// <summary>新表只可出現在記錄的回應 ID 上，主欄及所有既有端點須在兩來源完整一致。</summary>
    private static string VerifyTable(G3DateOnlySampling.Selection selection, Source before, Readback after,
        TableReceipt receipt, CancellationToken ct)
    {
        var published = Inspect(after.Published, ct);
        var working = Inspect(after.Working, ct);
        if (published != working || !working.HasSample)
            throw Invalid();
        var original = Inspect(before, ct);
        if (working.ExistingMetadata != original.Metadata || working.ExistingWire != original.ExistingWire)
            throw Invalid();
        var entity = after.Working.Metadata.Entities.Single(row => row.LogicalName == Table);
        var primary = entity.Fields.SingleOrDefault(field => field.LogicalName == selection.Entity.PrimaryName);
        var expectedPrimary = selection.Entity.Fields.Single(field => field.LogicalName == selection.Entity.PrimaryName);
        if (entity.Id != receipt.EntityId || entity.PrimaryId != Table + "id" || entity.PrimaryName != selection.Entity.PrimaryName ||
            entity.Ownership != selection.Entity.OwnershipType || entity.Audit != selection.Entity.Audit || entity.Managed != false ||
            entity.Keys.Count != 0 || primary == null || primary.Id != receipt.PrimaryId || !SchemaPlanner.Matches(expectedPrimary, primary, true) ||
            entity.Fields.Any(field => !KnownFieldType(field.Type)))
            throw Invalid();
        UiMetadataPublicationGuard.RequireCreatedTable(after.Working.Wire, selection.Entity, receipt.EntityId, receipt.PrimaryId);
        var wire = after.Working.Wire.Values;
        var primaryRoot = FieldRoot(receipt.PrimaryId);
        if (!wire.TryGetValue(primaryRoot + ".MaxLength", out var maxLength) || maxLength != new Scalar("System.Int32", expectedPrimary.MaxLength) ||
            !wire.TryGetValue(primaryRoot + ".IsAuditEnabled.Value", out var audit) || audit != new Scalar("System.Boolean", true) ||
            !wire.TryGetValue(primaryRoot + ".IsSecured", out var secured) || secured != new Scalar("System.Boolean", false) ||
            !wire.TryGetValue(primaryRoot + ".RequiredLevel.Value", out var required) ||
            required != new Scalar(typeof(AttributeRequiredLevel).FullName!, (long)AttributeRequiredLevel.ApplicationRequired))
            throw Invalid();
        if (!wire.TryGetValue(Attributes, out var count) || count != new Scalar("Collection", entity.Fields.Count) ||
            !wire.TryGetValue(Table + ".Keys", out var keyCount) || keyCount != new Scalar("Collection", 0))
            throw Invalid();
        var fieldRoots = entity.Fields.Select(field => FieldRoot(field.Id)).ToHashSet(StringComparer.Ordinal);
        if (fieldRoots.Count != entity.Fields.Count || entity.Fields.Any(field => field.Id == Guid.Empty) ||
            !wire.Keys.Where(path => path.StartsWith(Attributes + "[id:", StringComparison.Ordinal) &&
                path.IndexOf('.', Attributes.Length + 1) < 0).ToHashSet(StringComparer.Ordinal).SetEquals(fieldRoots))
            throw Invalid();
        foreach (var field in entity.Fields)
        {
            ct.ThrowIfCancellationRequested();
            if (field.LogicalName.StartsWith("new_", StringComparison.Ordinal) &&
                field.LogicalName != entity.PrimaryName && field.LogicalName != entity.PrimaryId)
                throw Invalid();
            var root = FieldRoot(field.Id);
            if (!wire.TryGetValue(root, out var shape) || shape is not { Type: "Contract", Value: string shapeName } ||
                typeof(EntityMetadata).Assembly.GetType(shapeName) is not { } shapeType || !typeof(AttributeMetadata).IsAssignableFrom(shapeType) ||
                field.Id == receipt.PrimaryId && shapeType != typeof(StringAttributeMetadata) ||
                !wire.TryGetValue(root + ".MetadataId", out var id) || id != new Scalar("System.Guid", field.Id) ||
                !wire.TryGetValue(root + ".LogicalName", out var name) || name != new Scalar("System.String", field.LogicalName))
                throw Invalid();
        }
        var actual = Fingerprint(published, working);
        return actual == receipt.ReadbackSha256 ? actual : throw Invalid();
    }

    /// <summary>以原送件工廠計算欄位完整原子樹。沒有 DateOnly 線上預設的核定規則，額外成員一律拒絕。</summary>
    private static string VerifyColumn(G3DateOnlySampling.Selection selection, Readback before, TableReceipt table,
        Readback after, ColumnReceipt receipt, CancellationToken ct)
    {
        var delta = new UiMetadataPublicationGuard.SchemaDelta();
        delta.Add(delta.CaptureAttribute(Table,
            SchemaDeploymentEngine.Attribute(selection.Field, selection.Entity.Audit, selection.LanguageCode), ct), receipt.Id);
        var root = FieldRoot(receipt.Id);
        VerifyColumnSource(before.Working, after.Working, selection.Field, table, receipt.Id, root, delta.Additions.Single().Values, ct);
        // 已發布來源可與建表檢查點完全相同。若欄已可見，須同工作來源精確一致。
        var published = Inspect(after.Published, ct);
        var working = Inspect(after.Working, ct);
        if (published != Inspect(before.Published, ct) && published != working)
            throw Invalid();
        var actual = Fingerprint(published, working);
        return actual == receipt.ReadbackSha256 ? actual : throw Invalid();
    }

    /// <summary>輕量投影及完整原子樹只允許同一欄新增，完整查閱端點及數目仍參與比較。</summary>
    private static void VerifyColumnSource(Source before, Source after, SchemaField planned, TableReceipt table, Guid id, string root,
        IReadOnlyDictionary<string, Scalar> expected, CancellationToken ct)
    {
        var entity = after.Metadata.Entities.SingleOrDefault(row => row.LogicalName == Table && row.Id == table.EntityId) ?? throw Invalid();
        var field = entity.Fields.SingleOrDefault(row => row.Id == id && row.LogicalName == Column);
        if (field == null || !SchemaPlanner.Matches(planned, field, true) || field.Options.Count != 0 ||
            before.Metadata.Entities.Single(row => row.LogicalName == Table).Fields.Any(row => row.Id == id || row.LogicalName == Column))
            throw Invalid();
        var old = after.Metadata with
        {
            Entities = after.Metadata.Entities.Select(row => row == entity
                ? row with { Fields = row.Fields.Where(item => item.Id != id).ToArray() } : row).ToArray()
        };
        if (SchemaFiles.HashValue(old) != SchemaFiles.HashValue(before.Metadata) ||
            before.Wire.Values[Attributes] != new Scalar("Collection", entity.Fields.Count - 1))
            throw Invalid();
        var wire = new Dictionary<string, Scalar>(before.Wire.Values, StringComparer.Ordinal)
        {
            [Attributes] = new("Collection", entity.Fields.Count)
        };
        foreach (var pair in expected)
            if (!wire.TryAdd(root + pair.Key, pair.Value)) throw Invalid();
        if (WireHash(wire, ct) != WireHash(after.Wire.Values, ct))
            throw Invalid();
    }

    /// <summary>固定作用端點與樣本表須齊備且同正式 ID。組織其他規劃相關資料仍參與完整指紋。</summary>
    private static SourceStamp Inspect(Source source, CancellationToken ct)
    {
        if (source.Metadata.OrganizationId != OrganizationId || source.Metadata.Organization != "goodshepherd20" ||
            source.Metadata.Entities.Count > 4096 || source.Wire.CapturedBytes is < 0 or > 64L * 1024 * 1024)
            throw Invalid();
        var entities = source.Metadata.Entities.ToDictionary(row => row.LogicalName, StringComparer.Ordinal);
        if (entities.Values.Any(row => row.Id == Guid.Empty) || entities.Values.Select(row => row.Id).Distinct().Count() != entities.Count)
            throw Invalid();
        var scoped = entities.Values.Where(row => G3ProductPhase.IsExistingTarget(row.LogicalName)).ToList();
        if (scoped.Count != 4) throw Invalid();
        var sample = entities.GetValueOrDefault(Table);
        if (sample != null) scoped.Add(sample);
        foreach (var entity in scoped)
        {
            if (!source.Wire.Values.TryGetValue(entity.LogicalName, out var contract) ||
                contract != new Scalar("Contract", typeof(EntityMetadata).FullName) ||
                !source.Wire.Values.TryGetValue(entity.LogicalName + ".MetadataId", out var id) ||
                id != new Scalar("System.Guid", entity.Id) ||
                source.Wire.Values.GetValueOrDefault(entity.LogicalName + ".Attributes") != new Scalar("Collection", entity.Fields.Count) ||
                source.Wire.Values.GetValueOrDefault(entity.LogicalName + ".Keys") != new Scalar("Collection", entity.Keys.Count))
                throw Invalid();
            foreach (var collection in new[] { ".OneToManyRelationships", ".ManyToOneRelationships", ".ManyToManyRelationships", ".Privileges" })
                if (source.Wire.Values.GetValueOrDefault(entity.LogicalName + collection) is not { Type: "Collection" })
                    throw Invalid();
        }
        var names = scoped.Select(row => row.LogicalName).ToHashSet(StringComparer.Ordinal);
        var existingWire = new SortedDictionary<string, Scalar>(StringComparer.Ordinal);
        foreach (var pair in source.Wire.Values)
        {
            ct.ThrowIfCancellationRequested();
            var separator = pair.Key.IndexOf('.', StringComparison.Ordinal);
            var name = separator < 0 ? pair.Key : pair.Key[..separator];
            if (!names.Contains(name)) throw Invalid();
            if (name != Table) existingWire.Add(pair.Key, pair.Value);
        }

        var metadata = source.Metadata;
        var existing = metadata;
        if (sample != null)
        {
            // CreateEntity 帶原 solution 名稱，僅認同表的原生完整根。新增子元件、filters 或 UI 不能被當作此兩步已完成。
            var roots = metadata.Components.Where(row => row.Type == 1 && row.ObjectId == sample.Id).ToArray();
            if (roots.Length > 1 || roots.Any(row => row.Id == Guid.Empty || row.RootBehavior != 0 || row.RootId != null))
                throw Invalid();
            existing = metadata with
            {
                Entities = metadata.Entities.Where(row => row.LogicalName != Table).ToArray(),
                Components = metadata.Components.Where(row => !roots.Contains(row)).ToArray()
            };
        }
        var metadataHash = SchemaFiles.HashValue(metadata);
        var wireHash = WireHash(source.Wire.Values, ct);
        return sample == null ? new(false, metadataHash, metadataHash, wireHash, wireHash)
            : new(true, metadataHash, SchemaFiles.HashValue(existing), wireHash, WireHash(existingWire, ct));
    }

    /// <summary>原子樹保持全量。限制節點、路徑及文字容量，未辨識型別不交給 JSON 雜湊器。</summary>
    private static string WireHash(IReadOnlyDictionary<string, Scalar> values, CancellationToken ct)
    {
        if (values.Count is < 1 or > 500_000) throw Invalid();
        var sorted = new SortedDictionary<string, Scalar>(StringComparer.Ordinal);
        long characters = 0;
        foreach (var pair in values)
        {
            ct.ThrowIfCancellationRequested();
            if (pair.Key.Length is < 1 or > 2048 || !KnownScalar(pair.Value))
                throw Invalid();
            characters += pair.Key.Length + pair.Value.Type.Length + (pair.Value.Value is string text ? text.Length : 0);
            if (characters > 16 * 1024 * 1024) throw Invalid();
            sorted.Add(pair.Key, pair.Value);
        }
        var hash = SchemaFiles.HashValue(sorted);
        ct.ThrowIfCancellationRequested();
        return hash;
    }

    /// <summary>限定原投影所能使用的純值及 SDK 型別，拒絕任意 CLR 或偽造型別標記。</summary>
    private static bool KnownScalar(Scalar scalar) => scalar.Type switch
    {
        "null" => scalar.Value == null,
        "Collection" => scalar.Value is int count && count is >= 0 and <= 4096,
        "DateTime" => scalar.Value is long ticks && ticks is >= 0 and <= 3155378975999999999L,
        "DateTimeKind" => scalar.Value is int kind && kind is >= 0 and <= 2,
        "Contract" => scalar.Value is string name && typeof(EntityMetadata).Assembly.GetType(name) is { IsClass: true } contract &&
            Attribute.IsDefined(contract, typeof(System.Runtime.Serialization.DataContractAttribute)),
        _ => scalar.Value is long code && KnownSdkEnum(scalar.Type, code) ||
            scalar.Value is (string or bool or Guid or char or byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal) &&
            scalar.Value.GetType().FullName == scalar.Type
    };

    /// <summary>只接受 SDK 宣告的正式 enum 數值。數字轉型截位或未知合成旗標保守拒絕。</summary>
    private static bool KnownSdkEnum(string name, long number)
    {
        if (typeof(EntityMetadata).Assembly.GetType(name) is not { IsEnum: true } type)
            return false;
        var value = Enum.ToObject(type, number);
        return Enum.IsDefined(type, value) && Convert.ToInt64(value, CultureInfo.InvariantCulture) == number;
    }

    /// <summary>原生系統欄保留已知 SDK 類型；核定的主欄及樣本欄另做功能形狀比對。</summary>
    private static bool KnownFieldType(string type) => type is "string" or "memo" or "integer" or "lookup" or "datetime" or "choice" ||
        Enum.TryParse<AttributeTypeCode>(type, out var kind) && Enum.IsDefined(kind) && kind.ToString() == type;

    /// <summary>完整雙來源有序摘要。已發布來源不能代替工作來源。</summary>
    private static string Fingerprint(SourceStamp published, SourceStamp working) => SchemaFiles.HashValue(new { published, working });

    /// <summary>欄位的原子樹只以同輪正式 GUID 定位。</summary>
    private static string FieldRoot(Guid id) => Attributes + "[id:" + id.ToString("D") + "]";

    /// <summary>同一來源完整與原有端點摘要，供比對而非續作授權。</summary>
    private sealed record SourceStamp(bool HasSample, string Metadata, string ExistingMetadata, string Wire, string ExistingWire);

    /// <summary>不向外洩漏完整中繼資料或未知欄值。</summary>
    private static InvalidDataException Invalid() => new("G3 sampling continuation requires an unchanged same-operation receipt.");
}
