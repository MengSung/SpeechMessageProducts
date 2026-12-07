/*
檔案整體說明
目的與定位：驗證 goodshepherd20 的同輪行事曆 CreateEntity 兩來源讀回，只辨識正式 SDK 回應的表和主欄。
主要功能與流程：核對建表前後整個組織的規劃投影，且四個原端點及停事表的原始純值逐項相等。
比較前僅在本次暫存投影逆轉已知的七個多型欄、八個實體型別選項及十六個 filter／二十一個 step。
以原 new_approval 的訊息和步驟形狀錨定新平台註冊，完整保留兩來源中的原列、識別與原始證據。
使用邊界與維護：呼叫端持原組織鎖，提供釘選的當次首寫基準、原方案定義、同步正式回應及兩個獨立讀回。
本檔只產生同回合正式根、物件型別及純值摘要，不發送 SDK、改方案、發布或自行採信舊收據。
所有暫存集合僅存活至本次比對結束，沒有快取、背景程序或跨命令資源。缺原件、漂移或取消不回傳部分證據。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Threading;
using Microsoft.Xrm.Sdk.Metadata;
using Flow = SpeechMessage.Dynamics.Deployment.Schema.G3SamplingContinuation;
using Scalar = SpeechMessage.Dynamics.Deployment.UiMetadataPublicationGuard.Scalar;
using Snapshot = SpeechMessage.Dynamics.Deployment.UiMetadataPublicationGuard.Snapshot;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>只依同回合純值接受核定的行事曆建表結果，不持有 SDK 或外部資源。</summary>
internal static class G3CalendarTableObservation
{
    private const string Table = G3CalendarSamplingPlan.Table;
    private const string PrimaryName = "new_name";
    private const string PrimaryKey = Table + "id";
    private const string Attributes = Table + ".Attributes";
    private const string AttributePrefix = Attributes + "[id:";
    private static readonly Guid OrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");
    private static readonly string[] OldWireTables = ["account", "contact", "list", "new_approval", G3DateOnlySampling.Table];
    private static readonly string[] WireCollections = ["OneToManyRelationships", "ManyToOneRelationships", "ManyToManyRelationships", "Privileges"];
    private static readonly HashSet<(string Table, string Field)> SystemLookups =
    [
        ("asyncoperation", "regardingobjectid"), ("bulkdeletefailure", "regardingobjectid"),
        ("mailboxtrackingfolder", "regardingobjectid"), ("principalobjectattributeaccess", "objectid"),
        ("processsession", "regardingobjectid"), ("syncerror", "regardingobjectid"), ("userentityinstancedata", "objectid")
    ];
    private static readonly HashSet<(string Table, string Field)> TypeChoices =
    [
        ("duplicaterule", "matchingentitytypecode"), ("duplicaterule", "baseentitytypecode"), ("importmap", "targetentity"),
        ("msdyn_callablecontext", "msdyn_EntityOTC"), ("msdyn_playbookactivity", "msdyn_activityType"),
        ("similarityrule", "baseentitytypecode"), ("similarityrule", "matchingentitytypecode"), ("sla", "objecttypecode")
    ];

    /// <summary>保存本輪正式身分、根與透過既有序列化器各自計算的雙來源雜湊。</summary>
    internal sealed record Evidence(Guid EntityId, Guid PrimaryAttributeId, int ObjectTypeCode,
        SchemaComponentState Root, string PublishedSha256, string WorkingSha256);

    /// <summary>
    /// 先各自驗證原基準及正式建表後增量，再要求兩來源完整等值。任一其他欄、已存在的註冊、
    /// 方案根或原始 wire 有變均拒絕；呼叫端負責原件雜湊、已驗鎖及 UI 基準。
    /// </summary>
    internal static Evidence Compare(SchemaEntity entity, Flow.Readback before, Flow.Readback after,
        Guid entityId, Guid primaryAttributeId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (entity is not { LogicalName: Table, IsNew: true, PrimaryName: PrimaryName, OwnershipType: "UserOwned", Audit: true } ||
            entityId == Guid.Empty || primaryAttributeId == Guid.Empty || entityId == primaryAttributeId)
            throw Invalid();
        var primary = entity.Fields.SingleOrDefault(field => field.LogicalName == PrimaryName);
        if (primary is not { Type: "string", Required: true, Secured: false, MaxLength: 100 })
            throw Invalid();

        var published = CheckSource(entity, primary, before.Published, after.Published, entityId, primaryAttributeId, ct);
        var working = CheckSource(entity, primary, before.Working, after.Working, entityId, primaryAttributeId, ct);
        if (published != working || !SameWire(before.Published.Wire, before.Working.Wire, ct) ||
            !SameWire(after.Published.Wire, after.Working.Wire, ct) ||
            SchemaFiles.HashValue(before.Published.Metadata) != SchemaFiles.HashValue(before.Working.Metadata) ||
            SchemaFiles.HashValue(after.Published.Metadata) != SchemaFiles.HashValue(after.Working.Metadata))
            throw Invalid();

        var publishedHash = G3SamplingExecution.SourceEvidenceHash(after.Published);
        var workingHash = G3SamplingExecution.SourceEvidenceHash(after.Working);
        ct.ThrowIfCancellationRequested();
        return new(entityId, primaryAttributeId, working.ObjectTypeCode, working.Root, publishedHash, workingHash);
    }

    /// <summary>守門各自使用對應基準。只有表、根及經核准的原生增量可從比較用投影移除。</summary>
    private static (int ObjectTypeCode, SchemaComponentState Root) CheckSource(SchemaEntity entity, SchemaField primary,
        Flow.Source before, Flow.Source after, Guid entityId, Guid primaryAttributeId, CancellationToken ct)
    {
        RequireBounded(before);
        RequireBounded(after);
        var prior = before.Metadata;
        var current = after.Metadata;
        if (prior.Entities.Any(row => row.LogicalName == Table || row.Id == entityId) ||
            prior.Components.Any(row => row.ObjectId == entityId))
            throw Invalid();

        var created = current.Entities.SingleOrDefault(row => row.LogicalName == Table);
        var root = current.Components.SingleOrDefault(row => row.Type == 1 && row.ObjectId == entityId);
        if (created is null || created.Id != entityId || created.PrimaryId != PrimaryKey || created.PrimaryName != PrimaryName ||
            created.Ownership != entity.OwnershipType || created.Audit != entity.Audit || created.Managed != false ||
            entity.OptimisticConcurrency.HasValue && created.OptimisticConcurrency != entity.OptimisticConcurrency ||
            created.Keys.Count != 0 || root is not { RootBehavior: 0, RootId: null } ||
            root.Id == Guid.Empty || root.Id == entityId || root.Id == primaryAttributeId || prior.Components.Any(row => row.Id == root.Id))
            throw Invalid();

        var objectTypeCode = CheckWire(entity, primary, before, after, created, primaryAttributeId, ct);
        var (filters, steps) = ReverseRegistrations(prior, current);
        var normalized = current with
        {
            Entities = ReverseEntities(current, objectTypeCode, ct),
            Components = current.Components.Where(row => row != root).ToArray(),
            Filters = filters,
            Steps = steps
        };
        if (SchemaFiles.HashValue(prior) != SchemaFiles.HashValue(normalized))
            throw Invalid();
        return (objectTypeCode, root);
    }

    /// <summary>沿現有 metadata 與 wire 預算核對組織身分。重複名稱或鍵不得進入純值摘要計算。</summary>
    private static void RequireBounded(Flow.Source source)
    {
        var metadata = source.Metadata;
        if (metadata.OrganizationId != OrganizationId || metadata.Organization != "goodshepherd20" || metadata.LanguageCode != 1028 ||
            metadata.Entities.Count is < 1 or > 4096 ||
            metadata.Entities.Select(row => row.LogicalName).Distinct(StringComparer.Ordinal).Count() != metadata.Entities.Count ||
            !UniqueIds(metadata.Entities.Select(row => row.Id)) ||
            metadata.Components.Count > 50_000 || metadata.Filters.Count > 50_000 || metadata.Steps.Count > 50_000 ||
            !UniqueIds(metadata.Components.Select(row => row.Id)) || !UniqueIds(metadata.Filters.Select(row => row.Id)) ||
            !UniqueIds(metadata.Steps.Select(row => row.Id)) || source.Wire.Values.Count is < 1 or > 500_000 ||
            source.Wire.CapturedBytes is < 0 or > 64L * 1024 * 1024)
            throw Invalid();
    }

    /// <summary>建立後的原始表及主欄必須符合正式回應。舊資料以同一原始路徑及確切型別逐值比對。</summary>
    private static int CheckWire(SchemaEntity entity, SchemaField primary, Flow.Source before, Flow.Source after,
        SchemaEntityState created, Guid primaryAttributeId, CancellationToken ct)
    {
        var old = before.Wire.Values;
        var current = after.Wire.Values;
        foreach (var name in OldWireTables)
        {
            var original = before.Metadata.Entities.SingleOrDefault(row => row.LogicalName == name) ?? throw Invalid();
            CheckTableRoot(old, original);
        }
        foreach (var pair in old)
        {
            ct.ThrowIfCancellationRequested();
            var separator = pair.Key.IndexOf('.', StringComparison.Ordinal);
            var name = separator < 0 ? pair.Key : pair.Key[..separator];
            if (!OldWireTables.Contains(name, StringComparer.Ordinal) ||
                !current.TryGetValue(pair.Key, out var value) || value != pair.Value)
                throw Invalid();
        }

        CheckTableRoot(current, created);
        UiMetadataPublicationGuard.RequireCreatedTable(after.Wire, entity, created.Id, primaryAttributeId);
        if (current.GetValueOrDefault(Table + ".PrimaryIdAttribute") != Text(PrimaryKey) ||
            current.GetValueOrDefault(Table + ".PrimaryNameAttribute") != Text(PrimaryName) ||
            current.GetValueOrDefault(Table + ".IsManaged") != Boolean(false) ||
            current.GetValueOrDefault(Table + ".IsActivity") != Boolean(false) ||
            current.GetValueOrDefault(Table + ".HasNotes") != Boolean(false) ||
            current.GetValueOrDefault(Table + ".IsAuditEnabled.Value") != Boolean(true) ||
            current.GetValueOrDefault(Table + ".OwnershipType") != new Scalar(typeof(OwnershipTypes).FullName!, (long)OwnershipTypes.UserOwned) ||
            current.GetValueOrDefault(Table + ".ObjectTypeCode") is not { Type: "System.Int32", Value: int objectTypeCode } || objectTypeCode < 10_000)
            throw Invalid();

        RequireLabel(current, Table + ".DisplayName", entity.DisplayName);
        RequireLabel(current, Table + ".DisplayCollectionName", entity.PluralName);
        RequireLabel(current, AttributePrefix + primaryAttributeId.ToString("D") + "].DisplayName", primary.DisplayName);
        CheckFields(current, created, primary, primaryAttributeId, ct);
        CheckRawTree(old, current, ct);
        return objectTypeCode;
    }

    /// <summary>已核定的基礎語系顯示名須和官方使用者標籤逐項相同，且沿用同一個未受管正式標籤。</summary>
    private static void RequireLabel(IReadOnlyDictionary<string, Scalar> wire, string root, string text)
    {
        var localized = root + ".LocalizedLabels[lcid:1028]";
        var user = root + ".UserLocalizedLabel";
        var language = new Scalar("System.Int32", 1028);
        if (wire.GetValueOrDefault(root) != Contract(typeof(Microsoft.Xrm.Sdk.Label)) ||
            wire.GetValueOrDefault(root + ".LocalizedLabels") != new Scalar("Collection", 1) ||
            wire.GetValueOrDefault(localized + ".MetadataId") is not { Type: "System.Guid", Value: Guid id } ||
            id == Guid.Empty || wire.GetValueOrDefault(user + ".MetadataId") != GuidValue(id))
            throw Invalid();

        Check(localized);
        Check(user);

        void Check(string path)
        {
            if (wire.GetValueOrDefault(path) != Contract(typeof(Microsoft.Xrm.Sdk.LocalizedLabel)) ||
                wire.GetValueOrDefault(path + ".Label") != Text(text) ||
                wire.GetValueOrDefault(path + ".LanguageCode") != language ||
                wire.GetValueOrDefault(path + ".IsManaged") != Boolean(false))
                throw Invalid();
        }
    }

    /// <summary>固定正式 EntityMetadata 根及官方集合。封存基準變短時即使兩來源一致也拒絕。</summary>
    private static void CheckTableRoot(IReadOnlyDictionary<string, Scalar> wire, SchemaEntityState entity)
    {
        var name = entity.LogicalName;
        if (wire.GetValueOrDefault(name) != Contract(typeof(EntityMetadata)) ||
            wire.GetValueOrDefault(name + ".MetadataId") != GuidValue(entity.Id) ||
            wire.GetValueOrDefault(name + ".LogicalName") != Text(name) ||
            wire.GetValueOrDefault(name + ".Attributes") != new Scalar("Collection", entity.Fields.Count) ||
            wire.GetValueOrDefault(name + ".Keys") != new Scalar("Collection", entity.Keys.Count) ||
            WireCollections.Any(collection =>
                wire.GetValueOrDefault(name + "." + collection) is not { Type: "Collection", Value: int and >= 0 and <= 4096 }))
            throw Invalid();
    }

    /// <summary>
    /// 逐欄驗證真 SDK 契約與正式 GUID、名稱。主名稱與原生主鍵必須保留其型別和身分，
    /// 其他 new_ 欄不屬建表階段，不可因兩來源一致即採認。
    /// </summary>
    private static void CheckFields(IReadOnlyDictionary<string, Scalar> wire, SchemaEntityState created,
        SchemaField requested, Guid primaryAttributeId, CancellationToken ct)
    {
        if (created.Fields.Count is < 2 or > 2048 || !UniqueIds(created.Fields.Select(field => field.Id)) ||
            created.Fields.Select(field => field.LogicalName).Distinct(StringComparer.Ordinal).Count() != created.Fields.Count)
            throw Invalid();
        var primary = created.Fields.SingleOrDefault(field => field.LogicalName == PrimaryName);
        var key = created.Fields.SingleOrDefault(field => field.LogicalName == PrimaryKey);
        if (primary is null || primary.Id != primaryAttributeId || !SchemaPlanner.Matches(requested, primary, true) ||
            key is not { Type: "Uniqueidentifier" } || key.Id == created.Id)
            throw Invalid();

        foreach (var field in created.Fields)
        {
            ct.ThrowIfCancellationRequested();
            if (field.Id == created.Id || field.LogicalName.StartsWith("new_", StringComparison.Ordinal) &&
                field.LogicalName is not (PrimaryName or PrimaryKey))
                throw Invalid();
            var path = AttributePrefix + field.Id.ToString("D") + "]";
            if (wire.GetValueOrDefault(path) is not { Type: "Contract", Value: string name } ||
                typeof(EntityMetadata).Assembly.GetType(name) is not { } type || !typeof(AttributeMetadata).IsAssignableFrom(type) ||
                !Attribute.IsDefined(type, typeof(DataContractAttribute)) ||
                wire.GetValueOrDefault(path + ".MetadataId") != GuidValue(field.Id) ||
                wire.GetValueOrDefault(path + ".LogicalName") != Text(field.LogicalName))
                throw Invalid();

            if (field.Id == primaryAttributeId && (type != typeof(StringAttributeMetadata) ||
                wire.GetValueOrDefault(path + ".IsPrimaryName") != Boolean(true) ||
                wire.GetValueOrDefault(path + ".MaxLength") != new Scalar("System.Int32", requested.MaxLength) ||
                wire.GetValueOrDefault(path + ".IsAuditEnabled.Value") != Boolean(true) ||
                wire.GetValueOrDefault(path + ".IsSecured") != Boolean(false) ||
                wire.GetValueOrDefault(path + ".RequiredLevel.Value") !=
                    new Scalar(typeof(AttributeRequiredLevel).FullName!, (long)AttributeRequiredLevel.ApplicationRequired)))
                throw Invalid();
            // D365 9.1 實際以基底 AttributeMetadata 投影新表主鍵。主鍵仍須是正式 Uniqueidentifier。
            if (field.Id == key.Id && (type != typeof(AttributeMetadata) ||
                wire.GetValueOrDefault(path + ".AttributeType") != new Scalar(typeof(AttributeTypeCode).FullName!, (long)AttributeTypeCode.Uniqueidentifier) ||
                wire.GetValueOrDefault(path + ".IsPrimaryId") != Boolean(true)))
                throw Invalid();

        }
    }

    /// <summary>
    /// 只在比較用副本中移掉核定平台新增項，並要求每個預期欄恰有一筆。
    /// 不調整原順序或原內容，任何其他欄或實體位移由原全量摘要拒絕。
    /// </summary>
    private static SchemaEntityState[] ReverseEntities(SchemaSnapshot current, int objectTypeCode, CancellationToken ct)
    {
        var seenLookups = new HashSet<(string Table, string Field)>();
        var seenChoices = new HashSet<(string Table, string Field)>();
        var entities = new List<SchemaEntityState>(current.Entities.Count - 1);
        foreach (var entity in current.Entities)
        {
            ct.ThrowIfCancellationRequested();
            if (entity.LogicalName == Table) continue;
            if (!SystemLookups.Any(scope => scope.Table == entity.LogicalName) && !TypeChoices.Any(scope => scope.Table == entity.LogicalName))
            {
                entities.Add(entity);
                continue;
            }
            entities.Add(entity with { Fields = entity.Fields.Select(field => Reverse(entity.LogicalName, field)).ToArray() });
        }
        if (!seenLookups.SetEquals(SystemLookups) || !seenChoices.SetEquals(TypeChoices))
            throw Invalid();
        return entities.ToArray();

        SchemaFieldState Reverse(string name, SchemaFieldState field)
        {
            ct.ThrowIfCancellationRequested();
            var scope = (name, field.LogicalName);
            if (SystemLookups.Contains(scope))
            {
                if (!seenLookups.Add(scope) || field.Type != "lookup" || field.Targets.Count(target => target == Table) != 1)
                    throw Invalid();
                return field with { Targets = field.Targets.Where(target => target != Table).ToArray() };
            }
            if (TypeChoices.Contains(scope))
            {
                if (!seenChoices.Add(scope) || field.Type != "choice" || field.Options.Count(option => option == objectTypeCode) != 1)
                    throw Invalid();
                return field with { Options = field.Options.Where(option => option != objectTypeCode).ToArray() };
            }
            return field;
        }
    }

    /// <summary>
    /// 原生 filter／step 只接受現存 peer 的完整形狀且使用當輪新 ID。
    /// 原有 filter、step、處理器、排名與其他設定逐值回到同一份基準。
    /// </summary>
    private static (SchemaFilterState[] Filters, SchemaStepState[] Steps) ReverseRegistrations(SchemaSnapshot prior, SchemaSnapshot current)
    {
        var peerFilters = prior.Filters.Where(filter => filter.Primary == "new_approval").ToArray();
        var native = current.Filters.Where(filter => filter.Primary == Table).ToArray();
        var peerIds = peerFilters.Select(filter => filter.Id).ToHashSet();
        var nativeIds = native.Select(filter => filter.Id).ToHashSet();
        var peerSteps = prior.Steps.Where(step => peerIds.Contains(step.FilterId)).ToArray();
        var nativeSteps = current.Steps.Where(step => nativeIds.Contains(step.FilterId)).ToArray();
        var nativeStepIds = nativeSteps.Select(step => step.Id).ToHashSet();
        if (prior.Filters.Any(filter => filter.Primary == Table || nativeIds.Contains(filter.Id)) ||
            prior.Steps.Any(step => nativeIds.Contains(step.FilterId) || nativeStepIds.Contains(step.Id)) ||
            native.Length != 16 || nativeSteps.Length != 21 || peerFilters.Length != 16 || peerSteps.Length != 21 ||
            native.Any(filter => filter.Secondary != "none" || filter.MessageId == Guid.Empty) ||
            native.Select(filter => filter.MessageId).Distinct().Count() != 16 ||
            !ConnectedSteps(native, nativeSteps) || !ConnectedSteps(peerFilters, peerSteps) ||
            Signature(native, nativeSteps) != Signature(peerFilters, peerSteps))
            throw Invalid();

        return (current.Filters.Where(filter => !nativeIds.Contains(filter.Id)).ToArray(),
            current.Steps.Where(step => !nativeStepIds.Contains(step.Id)).ToArray());
    }

    /// <summary>每個原生 step 必須與其正式 filter 的 message 相同，且處理者不缺值。</summary>
    private static bool ConnectedSteps(SchemaFilterState[] filters, SchemaStepState[] steps)
    {
        var messages = filters.ToDictionary(filter => filter.Id, filter => filter.MessageId);
        return steps.All(step => step.MessageId == messages[step.FilterId] && step.HandlerId != Guid.Empty);
    }

    /// <summary>原生形狀以 message 分組，組內保留全部步驟的安全相關純值及重數。</summary>
    private static string Signature(SchemaFilterState[] filters, SchemaStepState[] steps)
    {
        var byFilter = steps.ToLookup(step => step.FilterId);
        return SchemaFiles.HashValue(filters.OrderBy(filter => filter.MessageId).Select(filter => new
        {
            filter.MessageId,
            filter.Secondary,
            Steps = byFilter[filter.Id].Select(step => SchemaFiles.HashValue(new
            {
                step.MessageId, step.HandlerId, step.Stage, step.Mode, step.Rank, step.State, step.FilteringAttributes
            })).Order(StringComparer.Ordinal).ToArray()
        }).ToArray());
    }

    /// <summary>對應來源的 raw 字典須一對一等值，包含未特別消費的屬性與集合節點。</summary>
    private static bool SameWire(Snapshot first, Snapshot second, CancellationToken ct)
    {
        if (first.Values.Count != second.Values.Count || first.CapturedBytes != second.CapturedBytes) return false;
        foreach (var entry in first.Values)
        {
            ct.ThrowIfCancellationRequested();
            if (!second.Values.TryGetValue(entry.Key, out var value) || entry.Value != value) return false;
        }
        return true;
    }

/// <summary>驗證新表原子樹每層的父契約和集合重數，包含選項、翻譯、關聯及權限的完整形狀。</summary>
    private static void CheckRawTree(IReadOnlyDictionary<string, Scalar> old, IReadOnlyDictionary<string, Scalar> current, CancellationToken ct)
    {
        var contracts = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var childCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var pair in current)
        {
            ct.ThrowIfCancellationRequested();
            if (old.ContainsKey(pair.Key)) continue;
            if (pair.Key.Length > 2048 ||
                pair.Key != Table && !pair.Key.StartsWith(Table + ".", StringComparison.Ordinal))
                throw Invalid();
            if (pair.Value.Type == "Contract")
            {
                if (pair.Value.Value is not string name || typeof(EntityMetadata).Assembly.GetType(name) is not { IsClass: true } type ||
                    !Attribute.IsDefined(type, typeof(DataContractAttribute)))
                    throw Invalid();
                if (!contracts.ContainsKey(name))
                    contracts.Add(name, SdkMembers(type));
            }
            if (pair.Key == Table) continue;

            var item = pair.Key.EndsWith(']');
            var separator = pair.Key.LastIndexOf(item ? '[' : '.');
            if (separator <= Table.Length - 1 || !current.TryGetValue(pair.Key[..separator], out var parent))
                throw Invalid();
            var childName = item ? pair.Key[(separator + 1)..^1] : pair.Key[(separator + 1)..];
            if (item ? parent.Type != "Collection" || !KnownItem(childName, pair.Key, pair.Value, current)
                : !KnownProperty(parent, childName, pair.Value))
                throw Invalid();
            var parentPath = pair.Key[..separator];
            childCounts[parentPath] = childCounts.GetValueOrDefault(parentPath) + 1;
        }
        foreach (var pair in current)
        {
            ct.ThrowIfCancellationRequested();
            if (old.ContainsKey(pair.Key)) continue;
            var children = childCounts.GetValueOrDefault(pair.Key);
            if (pair.Value.Type == "Contract" && children != contracts[(string)pair.Value.Value!].Count ||
                pair.Value.Type == "Collection" && (pair.Value.Value is not int count || count is < 0 or > 4096 || children != count))
                throw Invalid();
        }

        bool KnownProperty(Scalar parent, string childName, Scalar child)
        {
            if (parent.Type == "DateTime")
                return childName == "Kind" && child is { Type: "DateTimeKind", Value: int and >= 0 and <= 2 };
            if (parent is not { Type: "Contract", Value: string name })
                return false;
            if (!contracts.TryGetValue(name, out var members))
            {
                // 字典枚舉順序不保證父節點比子節點先到，從同一 SDK 契約安全取得形狀。
                if (typeof(EntityMetadata).Assembly.GetType(name) is not { IsClass: true } type ||
                    !Attribute.IsDefined(type, typeof(DataContractAttribute)))
                    return false;
                members = SdkMembers(type);
                contracts.Add(name, members);
            }
            return members.Contains(childName);
        }
    }

    /// <summary>復用原投影的正式識別，核對欄、關聯、選項及語系的 raw 身分與路徑一致。</summary>
    private static bool KnownItem(string identity, string path, Scalar value, IReadOnlyDictionary<string, Scalar> wire)
    {
        var separator = identity.IndexOf(':', StringComparison.Ordinal);
        if (separator <= 0) return false;
        var key = identity[(separator + 1)..];
        return identity[..separator] switch
        {
            "id" => Guid.TryParseExact(key, "D", out var id) && id != Guid.Empty &&
                value.Type == "Contract" && wire.GetValueOrDefault(path + ".MetadataId") == GuidValue(id),
            "text" => key.Length <= 128 && value == Text(key),
            "int" => value is { Type: "System.Int32", Value: int number } && key == FormattableString.Invariant($"{number}"),
            "option" => MatchesInt("Value"),
            "lcid" => MatchesInt("LanguageCode"),
            "index" => int.TryParse(key, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var position) &&
                position is >= 1 and <= 4096 && key == FormattableString.Invariant($"{position}"),
            _ => false
        };

        bool MatchesInt(string property) => value.Type == "Contract" &&
            wire.GetValueOrDefault(path + "." + property) is { Type: "System.Int32", Value: int number } &&
            key == FormattableString.Invariant($"{number}");
    }

    /// <summary>比對原 SDK 的全量 DataMember 投影，包括基底及非公開的正式契約成員。</summary>
    private static HashSet<string> SdkMembers(Type type)
    {
        var members = new HashSet<string>(StringComparer.Ordinal);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        for (var current = type; current is not null && current != typeof(object); current = current.BaseType)
        {
            if (current.Assembly != typeof(EntityMetadata).Assembly ||
                current.GetFields(flags).Any(field => field.GetCustomAttribute<DataMemberAttribute>(false) is not null))
                throw Invalid();
            foreach (var property in current.GetProperties(flags))
                if (property.Name != nameof(MetadataBase.HasChanged) && property.GetCustomAttribute<DataMemberAttribute>(false) is not null &&
                    !members.Add(property.Name))
                    throw Invalid();
        }
        return members.Count != 0 ? members : throw Invalid();
    }

    /// <summary>任一空或重複的正式識別使整個來源無法辨識。</summary>
    private static bool UniqueIds(IEnumerable<Guid> candidates)
    {
        var seen = new HashSet<Guid>();
        return candidates.All(id => id != Guid.Empty && seen.Add(id));
    }

    /// <summary>SDK 原子樹中宣告的確切契約型別。</summary>
    private static Scalar Contract(Type type) => new("Contract", type.FullName);

    /// <summary>保留來源中明確的 Guid 數值。</summary>
    private static Scalar GuidValue(Guid id) => new("System.Guid", id);

    /// <summary>保留來源的大小寫與字串型別。</summary>
    private static Scalar Text(string value) => new("System.String", value);

    /// <summary>只有明確布林值符合旗標，缺值一律拒絕。</summary>
    private static Scalar Boolean(bool value) => new("System.Boolean", value);

    /// <summary>不在例外中回傳整個組織的中繼資料。</summary>
    private static InvalidDataException Invalid() =>
        new("G3 calendar table observation does not match the same approved operation.");
}
