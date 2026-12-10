/*
 * 檔案整體說明
 *
 * 目的與定位：界定 CR-A-011 對 G3 場地既有結構的固定只新增範圍，供部署器在 goodshepherd20 讀回、規劃與套用前驗證。
 * 主要功能與流程：核對版控 SchemaDefinition 的三個實體、欄位型別、RequiredLevel、Choices、Owner/Audit/concurrency 與兩把替代鍵；以當輪 snapshot 驗證 G3 基線、既有 venue／slotlock Active keys、選填父 Lookup；最後檢查完整計畫只包含清冊中的 Create／Include 操作。
 * 信任邊界：只接受 goodshepherd20 正式組織 ID 與 SpeechMessageCore 未受管理方案；不讀業務列、不產生授權、不改任何既有欄位／鍵，也不以應用鎖替代 Dataverse key。
 * 失敗行為：任何未知實體、欄位、Lookup 目標、Option 值、欄位碰撞、鍵序漂移、unpublished 差異或非新增操作都拒絕整份計畫。歷史 null parent 鎖仍保留原定義。
 * 資源與隔離：純值檢查借用單次命令 snapshot，不持有 SDK、租約、快取、背景工作或檔案；連線、before/after、發布與 Dispose 由部署 CLI／引擎負責。
 * 驗證方式：單元測試以精確 G3 snapshot 與 operation 注入正反例；LiveGS2 與 fresh D365 Published metadata 讀回是另一層實機證據。
 */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Xrm.Sdk.Metadata;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>CR-A-011 固定 goodshepherd20 結構範圍；不承接一般 phase 11 的新表建立權。</summary>
internal static class G3VenueBookingChangeOrder
{
    /// <summary>專用 plan scope，進入 schema hash 並避免與完整 phase 11 清單混用。</summary>
    internal const string Scope = "cr-a-011";

    /// <summary>沿用 G3 product phase 的已發布欄位 phase 編號。</summary>
    internal const int Number = 11;

    private static readonly Guid GoodshepherdOrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");

    private static readonly string[] VenueFields =
    [
        "new_needsapproval", "new_holdhours", "new_beforebufferslots", "new_afterbufferslots",
        "new_maximumattendance", "new_maximumquantity"
    ];

    private static readonly string[] BookingFields =
    [
        "new_requestkey", "new_originalrequestid", "new_approvalversion", "new_escalationstage",
        "new_attendance", "new_quantity", "new_weeklyoccurrences"
    ];

    private static readonly string[] IntentFields =
    [
        "new_name", "new_tenantid", "new_bookingid", "new_operationkey", "new_intentkind",
        "new_bookingversion", "new_status", "new_leaseexpireson"
    ];

    /// <summary>只將三個正式 Lookup 目標視為 CR-A-011 已知參照；其他名字不得進入候選。</summary>
    internal static bool IsDeclaredTarget(string entity) =>
        entity is "account" or "new_venuebooking";

    /// <summary>固定欄位的 Dataverse wire 型別是否有本批受限離線參照契約。</summary>
    internal static bool HasServerWireReference(SchemaField field, string entity) =>
        (entity, field.LogicalName, field.Type) is
            ("new_venue", "new_needsapproval", "boolean") or
            ("new_venue", "new_holdhours", "integer") or
            ("new_venue", "new_beforebufferslots", "integer") or
            ("new_venue", "new_afterbufferslots", "integer") or
            ("new_venue", "new_maximumattendance", "integer") or
            ("new_venue", "new_maximumquantity", "integer") or
            ("new_venuebooking", "new_requestkey", "string") or
            ("new_venuebooking", "new_originalrequestid", "uniqueidentifier") or
            ("new_venuebooking", "new_approvalversion", "bigint") or
            ("new_venuebooking", "new_escalationstage", "integer") or
            ("new_venuebooking", "new_attendance", "integer") or
            ("new_venuebooking", "new_quantity", "integer") or
            ("new_venuebooking", "new_weeklyoccurrences", "integer") or
            ("new_venueintent", "new_name", "string") or
            ("new_venueintent", "new_tenantid", "lookup") or
            ("new_venueintent", "new_bookingid", "lookup") or
            ("new_venueintent", "new_operationkey", "string") or
            ("new_venueintent", "new_intentkind", "choice") or
            ("new_venueintent", "new_bookingversion", "bigint") or
            ("new_venueintent", "new_status", "choice") or
            ("new_venueintent", "new_leaseexpireson", "datetime");

    /// <summary>只辨識 CR-A-011 已宣告欄位名稱，供 metadata 正規化器拒絕其他既有欄位。</summary>
    internal static bool IsAllowedFieldName(string entity, string field) =>
        entity == "new_venue" && VenueFields.Contains(field, StringComparer.Ordinal) ||
        entity == "new_venuebooking" && BookingFields.Contains(field, StringComparer.Ordinal) ||
        entity == "new_venueintent" && IntentFields.Contains(field, StringComparer.Ordinal);

    /// <summary>回傳每個固定 CR-A-011 欄位唯一允許的 SDK metadata 型別。</summary>
    internal static Type AttributeMetadataType(string entity, string field) => (entity, field) switch
    {
        ("new_venue", "new_needsapproval") => typeof(BooleanAttributeMetadata),
        ("new_venue", "new_holdhours" or "new_beforebufferslots" or "new_afterbufferslots" or
            "new_maximumattendance" or "new_maximumquantity") => typeof(IntegerAttributeMetadata),
        ("new_venuebooking", "new_requestkey") => typeof(StringAttributeMetadata),
        ("new_venuebooking", "new_originalrequestid") => typeof(UniqueIdentifierAttributeMetadata),
        ("new_venuebooking", "new_approvalversion") => typeof(BigIntAttributeMetadata),
        ("new_venuebooking", "new_escalationstage" or "new_attendance" or "new_quantity" or "new_weeklyoccurrences") => typeof(IntegerAttributeMetadata),
        ("new_venueintent", "new_name" or "new_operationkey") => typeof(StringAttributeMetadata),
        ("new_venueintent", "new_tenantid" or "new_bookingid") => typeof(LookupAttributeMetadata),
        ("new_venueintent", "new_intentkind" or "new_status") => typeof(PicklistAttributeMetadata),
        ("new_venueintent", "new_bookingversion") => typeof(BigIntAttributeMetadata),
        ("new_venueintent", "new_leaseexpireson") => typeof(DateTimeAttributeMetadata),
        _ => throw Invalid()
    };

    /// <summary>既有 booking 主名稱欄的確切 Lookup 顯示名稱長度，不從寫後服務端值推測。</summary>
    internal static int LookupNameLength(SchemaField? field) =>
        field is { Type: "lookup", Target: "new_venuebooking", CascadeMerge: "NoCascade" } ? 100 : 0;

    /// <summary>只接受 CR-A-011 的固定三實體、精確欄位、欄位型別與 key schema。</summary>
    internal static void RequireScope(SchemaDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.PhaseScope != Scope || definition.ActivePhase != Number ||
            definition.SchemaVersion != 1 || definition.Solution != "SpeechMessageCore" ||
            definition.Publisher != "SpeechMessagePublisher" || definition.Prefix != "new" ||
            definition.Views.Count != 0 || definition.Forms.Count != 0 || definition.Entities.Count != 3)
            throw Invalid();

        var entities = definition.Entities.ToDictionary(entity => entity.LogicalName, StringComparer.Ordinal);
        RequireExistingEntity(entities, "new_venue", VenueFields);
        RequireExistingEntity(entities, "new_venuebooking", BookingFields);
        RequireIntent(entities);
        RequireVenueFields(entities["new_venue"]);
        RequireBookingFields(entities["new_venuebooking"]);
        RequireIntentFields(entities["new_venueintent"]);
    }

    /// <summary>
    /// 套用前核對固定測試組織、G2/G3 前置表、已發布 Active key 與場地鎖選填 parent lookup。
    /// Existing identity／欄位值之外的完整 published/unpublished wire delta 由 SchemaDeploymentEngine 另驗。
    /// </summary>
    internal static void RequireBaseline(SchemaDefinition definition, SchemaSnapshot snapshot)
    {
        RequireScope(definition);
        G3ProductPhase.RequireCrA011Baseline(snapshot);
        if (snapshot.Organization != "goodshepherd20" || snapshot.OrganizationId != GoodshepherdOrganizationId ||
            snapshot.Solutions is not [{ Name: "SpeechMessageCore", Managed: false } solution] ||
            snapshot.Publishers.SingleOrDefault(publisher => publisher.Id == solution.PublisherId) is not
                { Name: "SpeechMessagePublisher", Prefix: "new" })
            throw Invalid();

        var productTables = snapshot.Entities.Count(entity => G3ProductPhase.IsNewTable(entity.LogicalName));
        if (productTables != 22)
            throw Invalid();

        var venue = RequirePublishedEntity(snapshot, "new_venue", "new_venueid", "UserOwned");
        RequireExistingKey(venue, "new_ak_venue", "Active", "new_code", "new_tenantid");

        var booking = RequirePublishedEntity(snapshot, "new_venuebooking", "new_venuebookingid", "UserOwned");
        if (booking.Keys.Count > 1 || booking.Keys.Count == 1 &&
            !KeyShapeMatches(booking.Keys[0], "new_ak_venuebooking", "new_requestkey"))
            throw Invalid();

        var slotLock = RequirePublishedEntity(snapshot, "new_venueslotlock", "new_venueslotlockid", "OrganizationOwned");
        RequireExistingKey(slotLock, "new_ak_venueslotlock", "Active", "new_slotkey", "new_venueid");
        if (slotLock.Fields.SingleOrDefault(field => field.LogicalName == "new_bookingid") is not
                { Type: "lookup", Required: "None", Targets.Count: 1 } parent ||
            parent.Targets[0] != "new_venuebooking" || parent.Managed != false)
            throw Invalid();

        var intent = snapshot.Entities.SingleOrDefault(entity => entity.LogicalName == "new_venueintent");
        if (intent is not null &&
            (intent.Id == Guid.Empty || intent.PrimaryId != "new_venueintentid" || intent.PrimaryName != "new_name" ||
             intent.Ownership != "UserOwned" || intent.Audit != true || intent.OptimisticConcurrency != true ||
             intent.Managed != false || intent.Keys.Count > 1 ||
             intent.Keys.Count == 1 && !KeyShapeMatches(intent.Keys[0], "new_ak_venueintent", "new_operationkey")))
            throw Invalid();
    }

    /// <summary>拒絕任何未列出的操作、修改動詞或跨實體元件，並核對 plan 綁定本輪 definition 與 baseline。</summary>
    internal static void RequireOnlyAdditions(SchemaPlan plan, SchemaSnapshot before, SchemaDefinition definition)
    {
        RequireBaseline(definition, before);
        if (plan.Organization != "goodshepherd20" || plan.OrganizationId != GoodshepherdOrganizationId ||
            plan.Fingerprint != SchemaFiles.HashValue(before) || plan.SchemaHash != SchemaFiles.Hash(definition) ||
            plan.Ui is not null || plan.Operations.Count > 64 ||
            plan.PendingKeys.Any(key => key is not ("new_venuebooking.new_ak_venuebooking" or
                "new_venueintent.new_ak_venueintent")))
            throw Invalid();

        var planned = new HashSet<string>(StringComparer.Ordinal);
        foreach (var operation in plan.Operations)
        {
            var identity = operation.Kind + ":" + operation.Entity + ":" + operation.Name;
            if (!planned.Add(identity))
                throw Invalid();

            switch (operation.Kind)
            {
                case "CreateEntity":
                    if (operation.Entity != "new_venueintent" || operation.Name != "new_name" || operation.Id != Guid.Empty ||
                        before.Entities.Any(entity => entity.LogicalName == operation.Entity))
                        throw Invalid();
                    break;
                case "CreateAttribute":
                case "CreateLookup":
                {
                    var entity = definition.Entities.SingleOrDefault(item => item.LogicalName == operation.Entity);
                    var field = entity?.Fields.SingleOrDefault(item => item.LogicalName == operation.Name);
                    var existing = before.Entities.SingleOrDefault(item => item.LogicalName == operation.Entity)?
                        .Fields.SingleOrDefault(item => item.LogicalName == operation.Name);
                    if (entity is null || field is null || existing is not null || operation.Id != Guid.Empty ||
                        (operation.Kind == "CreateLookup") != (field.Type == "lookup") ||
                        !HasServerWireReference(field, entity.LogicalName))
                        throw Invalid();
                    break;
                }
                case "CreateKey":
                {
                    var entity = definition.Entities.SingleOrDefault(item => item.LogicalName == operation.Entity);
                    var key = entity?.Keys.SingleOrDefault(item => item.LogicalName == operation.Name);
                    var existing = before.Entities.SingleOrDefault(item => item.LogicalName == operation.Entity)?
                        .Keys.SingleOrDefault(item => item.LogicalName == operation.Name);
                    if (entity is null || key is null || existing is not null || operation.Id != Guid.Empty ||
                        !IsAllowedKey(entity.LogicalName, key))
                        throw Invalid();
                    break;
                }
                case "IncludeEntity":
                case "IncludeAttribute":
                case "IncludeKey":
                    if (!IsAllowedInclude(operation, definition, before))
                        throw Invalid();
                    break;
                default:
                    throw Invalid();
            }
        }
    }

    /// <summary>只有本變更單明列的兩張既有 G3 表能進入擴充定義。</summary>
    internal static bool IsExistingEntity(string name) => name is "new_venue" or "new_venuebooking";

    private static bool IsAllowedInclude(SchemaOperation operation, SchemaDefinition definition, SchemaSnapshot before)
    {
        var entity = definition.Entities.SingleOrDefault(item => item.LogicalName == operation.Entity);
        if (entity is null) return false;
        var current = before.Entities.SingleOrDefault(item => item.LogicalName == operation.Entity);
        return operation.Kind switch
        {
            "IncludeEntity" => operation.Name == operation.Entity &&
                (current is null ? operation.Id == Guid.Empty : operation.Id == current.Id),
            "IncludeAttribute" => entity.Fields.Any(field => field.LogicalName == operation.Name) &&
                (current?.Fields.SingleOrDefault(field => field.LogicalName == operation.Name) is { } existing
                    ? operation.Id == existing.Id : operation.Id == Guid.Empty),
            "IncludeKey" => entity.Keys.Any(key => key.LogicalName == operation.Name) &&
                (current?.Keys.SingleOrDefault(key => key.LogicalName == operation.Name) is { } existing
                    ? operation.Id == existing.Id : operation.Id == Guid.Empty),
            _ => false
        };
    }

    /// <summary>既有場地表只能新增固定欄位，原 owner、audit 與並行契約不變。</summary>
    private static void RequireExistingEntity(Dictionary<string, SchemaEntity> entities, string name, string[] fields)
    {
        if (!entities.TryGetValue(name, out var entity) || entity.IsNew || entity.LogicalName != name ||
            entity.OwnershipType != "UserOwned" || !entity.Audit ||
            entity.OptimisticConcurrency != true || entity.PrimaryName != "new_name" ||
            entity.Fields.Count != fields.Length ||
            !entity.Fields.Select(field => field.LogicalName).ToHashSet(StringComparer.Ordinal).SetEquals(fields))
            throw Invalid();
    }

    /// <summary>新意圖表的所有欄與索引均由本清單定義，拒絕額外建立權。</summary>
    private static void RequireIntent(Dictionary<string, SchemaEntity> entities)
    {
        if (!entities.TryGetValue("new_venueintent", out var intent) || !intent.IsNew ||
            intent.OwnershipType != "UserOwned" || !intent.Audit || intent.OptimisticConcurrency != true ||
            intent.PrimaryName != "new_name" || intent.Fields.Select(field => field.LogicalName)
                .ToHashSet(StringComparer.Ordinal).SetEquals(IntentFields) is false ||
            intent.Keys.Count != 1 || !KeyMatches(intent.Keys[0], "new_ak_venueintent", "new_operationkey"))
            throw Invalid();
    }

    private static void RequireVenueFields(SchemaEntity entity)
    {
        RequireField(entity, "new_needsapproval", "boolean", required: false, options: [new(0, "否"), new(1, "是")]);
        RequireInteger(entity, "new_holdhours", required: false, 1, 168);
        RequireInteger(entity, "new_beforebufferslots", required: false, 0, 8);
        RequireInteger(entity, "new_afterbufferslots", required: false, 0, 8);
        RequireInteger(entity, "new_maximumattendance", required: false, 1, int.MaxValue);
        RequireInteger(entity, "new_maximumquantity", required: false, 1, int.MaxValue);
        if (entity.Keys.Count != 0) throw Invalid();
    }

    private static void RequireBookingFields(SchemaEntity entity)
    {
        RequireField(entity, "new_requestkey", "string", required: true, maxLength: 64);
        RequireField(entity, "new_originalrequestid", "uniqueidentifier", required: true);
        RequireBigInt(entity, "new_approvalversion", required: true);
        RequireInteger(entity, "new_escalationstage", required: true, 0, 2);
        RequireInteger(entity, "new_attendance", required: true, 1, int.MaxValue);
        RequireInteger(entity, "new_quantity", required: true, 1, int.MaxValue);
        RequireInteger(entity, "new_weeklyoccurrences", required: true, 1, 12);
        if (entity.Keys.Count != 1 ||
            !KeyMatches(entity.Keys[0], "new_ak_venuebooking", "new_requestkey"))
            throw Invalid();
    }

    private static void RequireIntentFields(SchemaEntity entity)
    {
        RequireField(entity, "new_name", "string", required: true, maxLength: 100);
        RequireField(entity, "new_tenantid", "lookup", required: true, target: "account", merge: "Cascade");
        RequireField(entity, "new_bookingid", "lookup", required: true, target: "new_venuebooking", merge: "NoCascade");
        RequireField(entity, "new_operationkey", "string", required: true, maxLength: 64);
        RequireField(entity, "new_intentkind", "choice", required: true, options: [
            new(100000000, "開啟簽核"), new(100000001, "排定提醒"), new(100000002, "排定升級"),
            new(100000003, "排定到期檢查"), new(100000004, "提醒簽核者"), new(100000005, "升級簽核"),
            new(100000006, "更新行事曆"), new(100000007, "移除行事曆")]);
        RequireBigInt(entity, "new_bookingversion", required: true);
        RequireField(entity, "new_status", "choice", required: true, options: [
            new(100000000, "待處理"), new(100000001, "已領取"), new(100000002, "已完成"), new(100000003, "失敗")]);
        RequireField(entity, "new_leaseexpireson", "datetime", required: false, behavior: "UserLocal", format: "DateAndTime");
    }

    private static void RequireField(SchemaEntity entity, string name, string type, bool required,
        int maxLength = 0, string? target = null, string? merge = null, string behavior = "", string format = "",
        params SchemaOption[] options)
    {
        var field = entity.Fields.SingleOrDefault(item => item.LogicalName == name);
        if (field is null || field.Type != type || field.Required != required || field.MaxLength != maxLength ||
            field.Target != (target ?? "") || field.CascadeMerge != merge || field.Behavior != behavior ||
            field.Format != format || field.Options.Count != options.Length ||
            !field.Options.SequenceEqual(options))
            throw Invalid();
    }

    private static void RequireInteger(SchemaEntity entity, string name, bool required, int minimum, int maximum)
    {
        var field = entity.Fields.SingleOrDefault(item => item.LogicalName == name);
        if (field is not { Type: "integer" } || field.Required != required ||
            field.Minimum != minimum || field.Maximum != maximum)
            throw Invalid();
    }

    private static void RequireBigInt(SchemaEntity entity, string name, bool required)
    {
        var field = entity.Fields.SingleOrDefault(item => item.LogicalName == name);
        if (field is not { Type: "bigint" } || field.Required != required)
            throw Invalid();
    }

    private static bool IsAllowedKey(string entity, SchemaKey key) =>
        entity == "new_venuebooking" && KeyMatches(key, "new_ak_venuebooking", "new_requestkey") ||
        entity == "new_venueintent" && KeyMatches(key, "new_ak_venueintent", "new_operationkey");

    private static bool KeyMatches(SchemaKeyState key, string name, params string[] attributes) =>
        key.LogicalName == name && key.Attributes.SequenceEqual(attributes, StringComparer.Ordinal);

    private static bool KeyMatches(SchemaKey key, string name, params string[] attributes) =>
        key.LogicalName == name && key.Attributes.SequenceEqual(attributes, StringComparer.Ordinal);

    private static SchemaEntityState RequirePublishedEntity(SchemaSnapshot snapshot, string name, string primaryId, string ownership)
    {
        var entity = snapshot.Entities.SingleOrDefault(item => item.LogicalName == name);
        if (entity is null || entity.Id == Guid.Empty || entity.PrimaryId != primaryId ||
            entity.PrimaryName != "new_name" || entity.Ownership != ownership || entity.Audit != true ||
            entity.OptimisticConcurrency != true || entity.Managed != false)
            throw Invalid();
        return entity;
    }

    private static void RequireExistingKey(SchemaEntityState entity, string name, string status, params string[] attributes)
    {
        var key = entity.Keys.SingleOrDefault(item => item.LogicalName == name);
        if (key is null || key.Status != status || !key.Attributes.SequenceEqual(attributes, StringComparer.Ordinal))
            throw Invalid();
    }

    /// <summary>新增鍵可能正在建索引，規劃先比身分與欄序，Active 由正式驗收另行強制。</summary>
    private static bool KeyShapeMatches(SchemaKeyState key, string name, params string[] attributes) =>
        key.LogicalName == name && key.Attributes.SequenceEqual(attributes, StringComparer.Ordinal);

    private static InvalidDataException Invalid() =>
        new("CR-A-011 schema, published baseline, or add-only plan is outside its fixed goodshepherd20 scope.");
}
