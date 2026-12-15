/*
 * 檔案整體說明
 *
 * 目的與定位：限定 CR-A-012 G3-4 差勤交易結構的 goodshepherd20 只新增清冊，供 SchemaFiles、Planner、CLI 與 Engine 共用。
 * 主要流程：精確驗五個目標實體、欄位、型別、Choice、UserOwned／Audit／Concurrency 與 Active key；以當輪 Published metadata
 * 驗現有請假／停班表及 G3 前置，並將已存在的 new_leaveoutbox.new_payload 限定為選填 Audit Memo(4000)。同一 outbox 另有 CR-A-016 已核准的 12 個獨立派送子欄，基線只接受其精確型別與政策；不得將其視為 CR-A-012 欄位或放寬未知欄守門。合批路由把來源定義正規化回本專用 scope，逐項比對專用 plan 操作後才允許附上 CR-A-012 來源編號。
 * 信任邊界與生命週期：只操作由部署 CLI 已核對的 goodshepherd20 純值 snapshot，不讀業務列、不持有 SDK 或租約、不跨命令快取。
 * 失敗處理：欄位碰撞、既有欄型或鍵漂移、payload RequiredLevel／稽核／長度不符、未知 key 狀態、錯誤組織、額外操作與缺失前置均整批拒絕。
 * 驗證方式：合成 schema／snapshot／plan 測試注入額外欄、長度擴張、錯鍵序與跨組織候選；測試不代表 D365 發布讀回。
 */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>CR-A-012 專用清冊與只新增守門，不授予一般 phase 11 的實體擴充權。</summary>
internal static class G3LeaveChangeOrder
{
    /// <summary>此候選的固定 plan scope，避免和完整 G3 phase 11 混用。</summary>
    internal const string Scope = "cr-a-012";

    /// <summary>合批來源清冊使用的固定變更單身份。</summary>
    internal const string ChangeOrderId = "CR-A-012";

    /// <summary>合批來源仍隸屬 G3-4 工作包。</summary>
    internal const string WorkPackage = "G3-4";

    /// <summary>一般變更單清冊使用目前新增操作佇列的 phase 值。</summary>
    internal const int BatchPhase = 12;

    /// <summary>差勤結構屬於已發布 G3 phase 11。</summary>
    internal const int Number = 11;

    private static readonly Guid GoodshepherdOrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");
    private static readonly string[] EntityNames =
        ["new_blockeddate", "new_leaverequest", "new_leaveattachment", "new_leavef9receipt", "new_leaveoutbox"];
    /// <summary>只接受 CR-A-016 已核准的 outbox 子事件欄名與平台型別；基線門只讀這份精確 allowlist，不將其納入 CR-A-012 部署操作。</summary>
    private static readonly Dictionary<string, (string Type, int? MaxLength, string Behavior, string Format)> CrA016OutboxFields =
        new(StringComparer.Ordinal)
        {
            ["new_blockedeventid"] = ("string", 36, "", ""),
            ["new_blockedpayload"] = ("memo", 4000, "", ""),
            ["new_blockeddeliverystate"] = ("string", 16, "", ""),
            ["new_blockedleaseid"] = ("string", 36, "", ""),
            ["new_blockedleaseuntil"] = ("datetime", null, "UserLocal", "DateAndTime"),
            ["new_blockedretryon"] = ("datetime", null, "UserLocal", "DateAndTime"),
            ["new_calendareventid"] = ("string", 36, "", ""),
            ["new_calendarpayload"] = ("memo", 4000, "", ""),
            ["new_calendardeliverystate"] = ("string", 16, "", ""),
            ["new_calendarleaseid"] = ("string", 36, "", ""),
            ["new_calendarleaseuntil"] = ("datetime", null, "UserLocal", "DateAndTime"),
            ["new_calendarretryon"] = ("datetime", null, "UserLocal", "DateAndTime")
        };
    private static readonly int[] CrA016EventKindOptions = [100000003, 100000004, 100000005];
    private static readonly string[] BlockedDateFields = ["new_blockeddatekey"];
    private static readonly string[] LeaveRequestFields =
        ["new_requestkey", "new_deputycontactid", "new_startdate", "new_enddate", "new_businessversion", "new_timezoneid"];
    private static readonly string[] ReceiptFields =
        ["new_name", "new_tenantid", "new_leaverequestid", "new_f9approvalid", "new_requestversion",
         "new_stage", "new_decision", "new_decidingcontactid", "new_decidedon"];
    private static readonly string[] OutboxFields =
        ["new_name", "new_tenantid", "new_leaverequestid", "new_operationid", "new_target", "new_eventkind",
         "new_payloadversion", "new_status", "new_payload", "new_claimid", "new_claimuntil", "new_attemptcount", "new_safeerrorcode"];
    private static readonly string[] AttachmentFields =
        ["new_name", "new_tenantid", "new_leaverequestid", "new_ownercontactid", "new_attachmentid", "new_storagekey",
         "new_mime", "new_bytelength", "new_contenthash", "new_status", "new_closedon", "new_claimid", "new_claimuntil", "new_deletedon"];

    /// <summary>既有表只能是本單明列的請假案與停班日表。</summary>
    internal static bool IsExistingEntity(string name) => name is "new_leaverequest" or "new_blockeddate";

    /// <summary>新 Lookup 只指向固定帳戶、會友、請假案或既有 F9 approval。</summary>
    internal static bool IsDeclaredTarget(string target) =>
        target is "account" or "contact" or "new_leaverequest" or "new_approval";

    /// <summary>固定的 CR-A-012 欄位清冊，供 Metadata projection 與 write-plan gate 共用。</summary>
    internal static bool IsAllowedFieldName(string entity, string field) => entity switch
    {
        "new_blockeddate" => BlockedDateFields.Contains(field, StringComparer.Ordinal),
        "new_leaverequest" => LeaveRequestFields.Contains(field, StringComparer.Ordinal),
        "new_leavef9receipt" => ReceiptFields.Contains(field, StringComparer.Ordinal),
        "new_leaveoutbox" => OutboxFields.Contains(field, StringComparer.Ordinal),
        "new_leaveattachment" => AttachmentFields.Contains(field, StringComparer.Ordinal),
        _ => false
    };

    /// <summary>只對 CR-A-012 明列的欄位啟用建立後 wire metadata 比對。</summary>
    internal static bool HasServerWireReference(SchemaField field, string entity) =>
        IsAllowedFieldName(entity, field.LogicalName) &&
        (field.Type is "string" or "integer" or "lookup" or "datetime" or "choice");

    /// <summary>新查閱的衍生名稱欄長度來自固定 Published 主名稱清冊，不採寫後 metadata 作預期值。</summary>
    internal static int LookupNameLength(SchemaField field) => field is not { Type: "lookup" } ? 0 : field.Target switch
    {
        "account" or "contact" => 160,
        "new_leaverequest" => 100,
        "new_approval" => 120,
        _ => 0
    };

    /// <summary>只接受固定五實體及欄鍵形狀；未列候選不能因為在同一檔案而取得套用權。</summary>
    internal static void RequireScope(SchemaDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.PhaseScope != Scope || definition.ActivePhase != Number || definition.SchemaVersion != 1 ||
            definition.Solution != "SpeechMessageCore" || definition.Publisher != "SpeechMessagePublisher" || definition.Prefix != "new" ||
            definition.Views.Count != 0 || definition.Forms.Count != 0 || definition.Entities.Count != EntityNames.Length)
            throw Invalid();

        var entities = definition.Entities.ToDictionary(entity => entity.LogicalName, StringComparer.Ordinal);
        if (EntityNames.Any(name => !entities.ContainsKey(name))) throw Invalid();
        RequireExisting(entities["new_blockeddate"], BlockedDateFields, "new_ak_blockeddate", ["new_blockeddatekey"]);
        RequireExisting(entities["new_leaverequest"], LeaveRequestFields,
            "new_ak_leaverequest", ["new_requestkey"]);
        RequireNew(entities["new_leavef9receipt"], ReceiptFields, "new_ak_leavef9receipt_approval",
            ["new_tenantid", "new_f9approvalid"]);
        RequireNew(entities["new_leaveoutbox"], OutboxFields, "new_ak_leaveoutbox_operation",
            ["new_tenantid", "new_operationid", "new_target", "new_eventkind"]);
        RequireNew(entities["new_leaveattachment"], AttachmentFields, "new_ak_leaveattachment_id", ["new_attachmentid"]);
        RequireField(entities["new_blockeddate"], "new_blockeddatekey", "string", 64, required: true);
        RequireField(entities["new_leaverequest"], "new_deputycontactid", "lookup", target: "contact", merge: "Cascade");
        RequireField(entities["new_leaverequest"], "new_requestkey", "string", 64, required: true);
        RequireField(entities["new_leaverequest"], "new_startdate", "datetime", behavior: "DateOnly", format: "DateOnly");
        RequireField(entities["new_leaverequest"], "new_enddate", "datetime", behavior: "DateOnly", format: "DateOnly");
        RequireField(entities["new_leaverequest"], "new_businessversion", "string", 19, required: true);
        RequireField(entities["new_leaverequest"], "new_timezoneid", "string", 64, required: true);
        RequireReceiptFields(entities["new_leavef9receipt"]);
        RequireOutboxFields(entities["new_leaveoutbox"]);
        RequireAttachmentFields(entities["new_leaveattachment"]);
    }

    /// <summary>將通用合批清冊精確轉回 CR-A-012 專用 scope，拒絕來源身份、組織或結構欄鍵任何漂移。</summary>
    internal static SchemaDefinition RequireBatchDefinition(SchemaDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.PhaseScope != SchemaAddOnlyScope.Option || definition.ChangeOrderId != ChangeOrderId ||
            definition.WorkPackage != WorkPackage || definition.Organization != "goodshepherd20" ||
            definition.OrganizationId != GoodshepherdOrganizationId || definition.ActivePhase != BatchPhase)
            throw Invalid();

        var specialized = definition with
        {
            PhaseScope = Scope,
            ActivePhase = Number,
            ChangeOrderId = null,
            WorkPackage = null,
            Organization = null,
            OrganizationId = null
        };
        RequireScope(specialized);
        return specialized;
    }

    /// <summary>以專用 planner 重建 CR-A-012 操作，證明標來源的通用批次操作與專用只新增守門完全一致。</summary>
    internal static void RequireBatchPlan(SchemaPlan batchPlan, SchemaDefinition batchDefinition,
        SchemaSnapshot before, OrganizationCatalog catalog)
    {
        var specialized = RequireBatchDefinition(batchDefinition);
        RequireBaseline(specialized, before);
        var scopedPlan = SchemaPlanner.Create(specialized, before, batchPlan.CreatedUtc, catalog);
        RequireOnlyAdditions(scopedPlan, before, specialized);

        var batchOperations = batchPlan.Operations.OrderBy(operation => operation.Kind, StringComparer.Ordinal)
            .ThenBy(operation => operation.Entity, StringComparer.Ordinal).ThenBy(operation => operation.Name, StringComparer.Ordinal)
            .Select(OperationIdentity).ToArray();
        var scopedOperations = scopedPlan.Operations.OrderBy(operation => operation.Kind, StringComparer.Ordinal)
            .ThenBy(operation => operation.Entity, StringComparer.Ordinal).ThenBy(operation => operation.Name, StringComparer.Ordinal)
            .Select(OperationIdentity).ToArray();
        if (!batchOperations.SequenceEqual(scopedOperations)) throw Invalid();
    }

    private static (string Kind, string Entity, string Name, Guid Id, int? OptionValue, string? OptionLabel) OperationIdentity(
        SchemaOperation operation) =>
        (operation.Kind, operation.Entity, operation.Name, operation.Id, operation.OptionValue, operation.OptionLabel);

    /// <summary>套用前驗固定組織、G3 前置、既有差勤欄型及一到五個目標表的不可變身份。</summary>
    internal static void RequireBaseline(SchemaDefinition definition, SchemaSnapshot snapshot)
    {
        RequireScope(definition);
        G3ProductPhase.RequireCrA011Baseline(snapshot);
        if (snapshot.Organization != "goodshepherd20" || snapshot.OrganizationId != GoodshepherdOrganizationId ||
            snapshot.Solutions is not [{ Name: "SpeechMessageCore", Managed: false } solution] ||
            snapshot.Publishers.SingleOrDefault(publisher => publisher.Id == solution.PublisherId) is not
                { Name: "SpeechMessagePublisher", Prefix: "new" } ||
            snapshot.Entities.Count(entity => G3ProductPhase.IsNewTable(entity.LogicalName)) != 22)
            throw Invalid();

        var request = RequireExistingEntity(snapshot, "new_leaverequest", "new_leaverequestid", "new_name");
        if (request.Ownership != "UserOwned" || request.Audit != true || request.OptimisticConcurrency != true)
            throw Invalid();
        RequireField(snapshot, "new_leaverequest", "new_requestkey", "string", 64);
        RequireExistingKey(request, "new_ak_leaverequest", "Active", "new_requestkey");

        var blockedDate = RequireExistingEntity(snapshot, "new_blockeddate", "new_blockeddateid", "new_name");
        if (blockedDate.Ownership != "UserOwned" || blockedDate.Audit != true || blockedDate.OptimisticConcurrency != true ||
            blockedDate.Fields.SingleOrDefault(field => field.LogicalName == "new_reason") is not
                { Type: "string", MaxLength: 200 } ||
            blockedDate.Fields.SingleOrDefault(field => field.LogicalName == "new_startdate") is not
                { Type: "datetime", Behavior: "DateOnly", Format: "DateOnly" } ||
            blockedDate.Fields.SingleOrDefault(field => field.LogicalName == "new_enddate") is not
                { Type: "datetime", Behavior: "DateOnly", Format: "DateOnly" } ||
            blockedDate.Fields.SingleOrDefault(field => field.LogicalName == "new_tenantid") is not
                { Type: "lookup", Targets.Count: 1 } tenant || tenant.Targets[0] != "account" ||
            blockedDate.Fields.SingleOrDefault(field => field.LogicalName == "new_contactid") is not
                { Type: "lookup", Targets.Count: 1 } contact || contact.Targets[0] != "contact" ||
            blockedDate.Keys.Count > 1 || blockedDate.Keys.Count == 1 &&
                (blockedDate.Keys[0].LogicalName != "new_ak_blockeddate" ||
                 !blockedDate.Keys[0].Attributes.SequenceEqual(["new_blockeddatekey"])))
            throw Invalid();

        RequireField(snapshot, "new_blockeddate", "new_tenantid", "lookup", null, targets: ["account"]);
        RequireField(snapshot, "new_blockeddate", "new_contactid", "lookup", null, targets: ["contact"]);
        RequireField(snapshot, "new_blockeddate", "new_startdate", "datetime", null, "DateOnly", "DateOnly");
        RequireField(snapshot, "new_blockeddate", "new_enddate", "datetime", null, "DateOnly", "DateOnly");

        foreach (var entity in definition.Entities.Where(item => item.IsNew))
        {
            var current = snapshot.Entities.SingleOrDefault(item => item.LogicalName == entity.LogicalName);
            if (current is null) continue;
            RequirePublishedIdentity(current, entity);
            var expectedFields = entity.Fields.Select(field => field.LogicalName).ToHashSet(StringComparer.Ordinal);
            var unexpectedFields = current.Fields.Where(field => field.Type != "Virtual" && field.LogicalName != current.PrimaryId &&
                    field.LogicalName.StartsWith("new_", StringComparison.Ordinal) && !expectedFields.Contains(field.LogicalName) &&
                    !IsExpectedLookupNameProjection(entity, field) &&
                    !IsExpectedCrA016OutboxField(entity.LogicalName, field))
                .ToArray();
            if (unexpectedFields.Length != 0)
                throw new InvalidDataException("CR-A-012 schema scope rejected an unlisted published field on " +
                    entity.LogicalName + ": " + string.Join(",", unexpectedFields.Select(field => field.LogicalName)) + ".");
            var unexpectedKeys = current.Keys.Where(key =>
                !entity.Keys.Any(expected => KeyMatches(key, expected.LogicalName, key.Status, expected.Attributes.ToArray()))).ToArray();
            if (unexpectedKeys.Length != 0)
                throw new InvalidDataException("CR-A-012 schema scope rejected an unlisted published key on " +
                    entity.LogicalName + ": " + string.Join(",", unexpectedKeys.Select(key => key.LogicalName)) + ".");
            if (entity.LogicalName == "new_leaveoutbox")
                RequirePublishedOutboxPayload(current);
        }
    }

    /// <summary>只允許原定義與同一完整 before fingerprint 的 Create／Include 操作。</summary>
    internal static void RequireOnlyAdditions(SchemaPlan plan, SchemaSnapshot before, SchemaDefinition definition)
    {
        RequireBaseline(definition, before);
        if (plan.Organization != "goodshepherd20" || plan.OrganizationId != GoodshepherdOrganizationId ||
            plan.Fingerprint != SchemaFiles.HashValue(before) || plan.SchemaHash != SchemaFiles.Hash(definition) ||
            plan.Ui is not null || plan.Operations.Count > 160 ||
            plan.PendingKeys.Any(key => key is not ("new_leaverequest.new_ak_leaverequest" or "new_blockeddate.new_ak_blockeddate" or
                "new_leavef9receipt.new_ak_leavef9receipt_approval" or "new_leaveoutbox.new_ak_leaveoutbox_operation" or
                "new_leaveattachment.new_ak_leaveattachment_id")))
            throw Invalid();

        var planned = new HashSet<string>(StringComparer.Ordinal);
        foreach (var operation in plan.Operations)
        {
            if (!planned.Add(operation.Kind + ":" + operation.Entity + ":" + operation.Name)) throw Invalid();
            var entity = definition.Entities.SingleOrDefault(item => item.LogicalName == operation.Entity);
            var current = before.Entities.SingleOrDefault(item => item.LogicalName == operation.Entity);
            switch (operation.Kind)
            {
                case "CreateEntity":
                    if (entity is not { IsNew: true } || operation.Name != entity.PrimaryName || operation.Id != Guid.Empty || current is not null)
                        throw Invalid();
                    break;
                case "CreateAttribute":
                case "CreateLookup":
                {
                    var field = entity?.Fields.SingleOrDefault(item => item.LogicalName == operation.Name);
                    var existing = current?.Fields.SingleOrDefault(item => item.LogicalName == operation.Name);
                    if (field is null || existing is not null || operation.Id != Guid.Empty ||
                        (operation.Kind == "CreateLookup") != (field.Type == "lookup") || !IsAllowedFieldName(operation.Entity, operation.Name))
                        throw Invalid();
                    break;
                }
                case "CreateKey":
                {
                    var key = entity?.Keys.SingleOrDefault(item => item.LogicalName == operation.Name);
                    var existing = current?.Keys.SingleOrDefault(item => item.LogicalName == operation.Name);
                    if (entity is null || key is null || existing is not null || operation.Id != Guid.Empty ||
                        !IsAllowedKey(entity.LogicalName, key))
                        throw Invalid();
                    break;
                }
                case "IncludeEntity":
                case "IncludeAttribute":
                case "IncludeKey":
                    if (!IsAllowedInclude(operation, entity, current)) throw Invalid();
                    break;
                default:
                    throw Invalid();
            }
        }
    }

    /// <summary>只有 CR-A-012 明列的新 Alternate Key 才能進入 key planner。</summary>
    internal static bool IsAllowedKey(string entity, SchemaKey key) => (entity, key.LogicalName) switch
    {
        ("new_leaverequest", "new_ak_leaverequest") => key.Attributes.SequenceEqual(["new_requestkey"]),
        ("new_blockeddate", "new_ak_blockeddate") => key.Attributes.SequenceEqual(["new_blockeddatekey"]),
        ("new_leavef9receipt", "new_ak_leavef9receipt_approval") => key.Attributes.SequenceEqual(["new_tenantid", "new_f9approvalid"]),
        ("new_leaveoutbox", "new_ak_leaveoutbox_operation") => key.Attributes.SequenceEqual(
            ["new_tenantid", "new_operationid", "new_target", "new_eventkind"]),
        ("new_leaveattachment", "new_ak_leaveattachment_id") => key.Attributes.SequenceEqual(["new_attachmentid"]),
        _ => false
    };

    /// <summary>CR-A-012 規劃可讀取原三值及 CR-A-016 明列三個新增值；未知值、重複值或全域選項仍拒絕。</summary>
    internal static bool MatchesPublishedEventKindExpansion(SchemaEntity entity, SchemaField expected, SchemaFieldState actual)
    {
        if (entity.LogicalName != "new_leaveoutbox" || expected.LogicalName != "new_eventkind" ||
            expected.Type != "choice" || actual.ChoiceIsGlobal != false) return false;

        var original = expected.Options.Select(option => option.Value).Order().ToArray();
        if (!original.SequenceEqual([100000000, 100000001, 100000002])) return false;
        var published = actual.Options;
        var values = published.ToHashSet();
        return published.Count == values.Count && original.All(values.Contains) &&
            values.Except(original).All(value => CrA016EventKindOptions.Contains(value));
    }

    private static bool IsAllowedInclude(SchemaOperation operation, SchemaEntity? entity, SchemaEntityState? current)
    {
        if (entity is null) return false;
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

    private static void RequireExisting(SchemaEntity entity, string[] fields, string? keyName, string[] keyFields)
    {
        if (entity.IsNew || entity.OwnershipType != "UserOwned" || entity.Audit != true || entity.OptimisticConcurrency != true ||
            !entity.Fields.Select(field => field.LogicalName).Order(StringComparer.Ordinal).SequenceEqual(fields.Order(StringComparer.Ordinal)) ||
            (keyName is null ? entity.Keys.Count != 0 : entity.Keys.Count != 1 ||
                entity.Keys[0].LogicalName != keyName || !entity.Keys[0].Attributes.SequenceEqual(keyFields)))
            throw Invalid();
    }

    private static void RequireNew(SchemaEntity entity, string[] fields, string keyName, string[] keyFields)
    {
        if (!entity.IsNew || entity.OwnershipType != "UserOwned" || entity.Audit != true || entity.OptimisticConcurrency != true ||
            entity.PrimaryName != "new_name" || !entity.Fields.Select(field => field.LogicalName)
                .Order(StringComparer.Ordinal).SequenceEqual(fields.Order(StringComparer.Ordinal)) || entity.Keys.Count != 1 ||
            entity.Keys[0].LogicalName != keyName || !entity.Keys[0].Attributes.SequenceEqual(keyFields))
            throw Invalid();
    }

    private static void RequireReceiptFields(SchemaEntity entity)
    {
        RequireField(entity, "new_name", "string", 100, required: true);
        RequireField(entity, "new_tenantid", "lookup", target: "account", required: true, merge: "Cascade");
        RequireField(entity, "new_leaverequestid", "lookup", target: "new_leaverequest", required: true, merge: "NoCascade");
        RequireField(entity, "new_f9approvalid", "lookup", target: "new_approval", required: true, merge: "NoCascade");
        RequireField(entity, "new_requestversion", "string", 19, required: true);
        RequireChoice(entity, "new_stage", (100000000, "代理確認"), (100000001, "主管審核"),
            (100000002, "第二審核人"), (100000003, "已結案"));
        RequireChoice(entity, "new_decision", (100000000, "核准"), (100000001, "退回"));
        RequireField(entity, "new_decidingcontactid", "lookup", target: "contact", required: true, merge: "Cascade");
        RequireField(entity, "new_decidedon", "datetime", behavior: "UserLocal", format: "DateAndTime", required: true);
    }

    private static void RequireOutboxFields(SchemaEntity entity)
    {
        RequireField(entity, "new_name", "string", 100, required: true);
        RequireField(entity, "new_tenantid", "lookup", target: "account", required: true, merge: "Cascade");
        RequireField(entity, "new_leaverequestid", "lookup", target: "new_leaverequest", required: true, merge: "NoCascade");
        RequireField(entity, "new_operationid", "string", 36, required: true);
        RequireChoice(entity, "new_target", (100000000, "F9"), (100000001, "F4"), (100000002, "F5"), (100000003, "行事曆"));
        RequireChoice(entity, "new_eventkind", (100000000, "申請送出"), (100000001, "審核決定"), (100000002, "停班調整"));
        RequireField(entity, "new_payloadversion", "integer", minimum: 1, maximum: 1000, required: true);
        RequireChoice(entity, "new_status", (100000000, "待處理"), (100000001, "已領取"), (100000002, "已完成"), (100000003, "失敗"));
        RequireField(entity, "new_payload", "memo", 4000);
        RequireField(entity, "new_claimid", "string", 36);
        RequireField(entity, "new_claimuntil", "datetime", behavior: "UserLocal", format: "DateAndTime");
        RequireField(entity, "new_attemptcount", "integer", minimum: 0, maximum: 1000000, required: true);
        RequireField(entity, "new_safeerrorcode", "string", 64);
    }

    private static void RequirePublishedOutboxPayload(SchemaEntityState entity)
    {
        if (entity.Fields.SingleOrDefault(field => field.LogicalName == "new_payload") is not
            { Type: "memo", MaxLength: 4000, Required: "None", Audit: true })
            throw Invalid();
    }

    private static void RequireAttachmentFields(SchemaEntity entity)
    {
        RequireField(entity, "new_name", "string", 100, required: true);
        RequireField(entity, "new_tenantid", "lookup", target: "account", required: true, merge: "Cascade");
        RequireField(entity, "new_leaverequestid", "lookup", target: "new_leaverequest", required: true, merge: "NoCascade");
        RequireField(entity, "new_ownercontactid", "lookup", target: "contact", required: true, merge: "Cascade");
        RequireField(entity, "new_attachmentid", "string", 36, required: true);
        RequireField(entity, "new_storagekey", "string", 200, required: true);
        RequireField(entity, "new_mime", "string", 127, required: true);
        RequireField(entity, "new_bytelength", "integer", minimum: 1, maximum: 5242880, required: true);
        RequireField(entity, "new_contenthash", "string", 64, required: true);
        RequireChoice(entity, "new_status", (100000000, "預留"), (100000001, "已發布"), (100000002, "清理中"),
            (100000003, "已刪除"), (100000004, "失敗"));
        RequireField(entity, "new_closedon", "datetime", behavior: "UserLocal", format: "DateAndTime");
        RequireField(entity, "new_claimid", "string", 36);
        RequireField(entity, "new_claimuntil", "datetime", behavior: "UserLocal", format: "DateAndTime");
        RequireField(entity, "new_deletedon", "datetime", behavior: "UserLocal", format: "DateAndTime");
    }

    private static void RequireField(SchemaEntity entity, string name, string type, int maxLength = 0,
        string target = "", string behavior = "", string format = "", bool required = false,
        int? minimum = null, int? maximum = null, string? merge = null)
    {
        var field = entity.Fields.SingleOrDefault(item => item.LogicalName == name);
        if (field is null || field.Type != type || field.MaxLength != maxLength || field.Target != target ||
            field.Behavior != behavior || field.Format != format || field.Required != required ||
            field.Minimum != minimum || field.Maximum != maximum || field.CascadeMerge != merge)
            throw Invalid();
    }

    private static void RequireChoice(SchemaEntity entity, string fieldName, params (int Value, string Label)[] options)
    {
        var field = entity.Fields.SingleOrDefault(item => item.LogicalName == fieldName);
        if (field is not { Type: "choice", Required: true } ||
            !field.Options.Select(item => (item.Value, item.Label)).SequenceEqual(options))
            throw Invalid();
    }

    private static SchemaEntityState RequireExistingEntity(SchemaSnapshot snapshot, string name, string primaryId, string primaryName) =>
        snapshot.Entities.SingleOrDefault(entity => entity.LogicalName == name) is { } entity &&
        entity.PrimaryId == primaryId && entity.PrimaryName == primaryName ? entity : throw Invalid();

    private static SchemaKeyState RequireExistingKey(SchemaEntityState entity, string name, string status, params string[] attributes) =>
        entity.Keys.SingleOrDefault(key => key.LogicalName == name) is { } key && KeyMatches(key, name, status, attributes)
            ? key : throw Invalid();

    private static bool KeyMatches(SchemaKeyState key, string name, string status, params string[] attributes) =>
        key.LogicalName == name && key.Status == status && key.Attributes.Count == attributes.Length &&
        key.Attributes.Order(StringComparer.Ordinal).SequenceEqual(attributes.Order(StringComparer.Ordinal), StringComparer.Ordinal);

    /// <summary>只接受由本表核定 Lookup 自動衍生且型別、長度吻合的名稱欄，不把任意額外自訂欄當平台投影放行。</summary>
    private static bool IsExpectedLookupNameProjection(SchemaEntity expected, SchemaFieldState actual)
    {
        if (actual.Type != "string") return false;

        foreach (var lookup in expected.Fields.Where(field => field.Type == "lookup"))
        {
            var length = LookupNameLength(lookup);
            if (length > 0 && actual.MaxLength == length && actual.LogicalName == lookup.LogicalName + "name") return true;
            var yomiLength = LookupYomiNameLength(lookup);
            if (yomiLength > 0 && actual.MaxLength == yomiLength && actual.LogicalName == lookup.LogicalName + "yominame") return true;
        }

        return false;
    }

    /// <summary>只放行 CR-A-016 明列於同一 outbox 的 12 個 Published 子事件欄，且逐項比對型別、稽核、長度及日期政策。</summary>
    private static bool IsExpectedCrA016OutboxField(string entityName, SchemaFieldState actual)
    {
        if (entityName != "new_leaveoutbox" ||
            !CrA016OutboxFields.TryGetValue(actual.LogicalName, out var expected)) return false;

        return actual.Type == expected.Type && actual.MaxLength == expected.MaxLength && actual.Required == "None" &&
            actual.Secured == false && actual.Managed == false && actual.Audit == true && actual.Targets.Count == 0 &&
            actual.Behavior == expected.Behavior && actual.Format == expected.Format && actual.Options.Count == 0 &&
            actual.ChoiceIsGlobal is null && actual.Minimum is null && actual.Maximum is null;
    }

    /// <summary>Dataverse Contact 的讀音投影欄固定為 450 字，Account 則沿用 160 字；其他目標不產生讀音投影。</summary>
    private static int LookupYomiNameLength(SchemaField lookup) => lookup.Target switch
    {
        "account" => 160,
        "contact" => 450,
        _ => 0
    };

    private static void RequirePublishedIdentity(SchemaEntityState current, SchemaEntity expected)
    {
        if (current.PrimaryId.Length == 0 || current.PrimaryName != expected.PrimaryName ||
            current.Ownership != expected.OwnershipType || current.Audit != expected.Audit ||
            current.OptimisticConcurrency != expected.OptimisticConcurrency || current.Managed != false)
            throw Invalid();
    }

    private static void RequireField(SchemaSnapshot snapshot, string entity, string field, string type, int? maxLength,
        string? behavior = null, string? format = null, string[]? targets = null)
    {
        var state = snapshot.Entities.Single(item => item.LogicalName == entity).Fields.SingleOrDefault(item => item.LogicalName == field);
        if (state is null || state.Type != type || state.MaxLength != maxLength ||
            behavior is not null && state.Behavior != behavior || format is not null && state.Format != format ||
            targets is not null && !state.Targets.SequenceEqual(targets)) throw Invalid();
    }

    private static InvalidDataException Invalid() => new("CR-A-012 schema scope rejected.");
}
