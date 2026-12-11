/*
檔案整體說明

目的與定位：限定 CR-A-013 G2-5 課程管理的 goodshepherd20 結構候選及部署計畫，避免一般測試組織 schema 入口載入任意清單。
主要功能與流程：以固定 scope 驗證三張 UserOwned、Audit、樂觀並行實體，精確核對欄位、繁體 Choice、UserLocal 期限及四把 Alternate Key；plan／apply 前再驗證操作均為該三表的 Create／Include。
輸入輸出與依賴：接受 SchemaFiles 載入的純值定義及 SchemaPlanner 產生的純值計畫，不持有 D365 SDK、組織租約、連線、鎖或業務資料。
信任邊界與不變條件：組織固定為 goodshepherd20，所有邏輯名稱與可接受操作由本檔清冊限定；既有表只可作 Lookup 目標，任何額外實體、欄位、鍵、選項或更新操作均拒絕。
失敗處理與資源生命週期：違反 scope、schema hash、組織身份、操作類型或計畫範圍時拋出 InvalidDataException，由 CLI 在連線或寫入前停止；本檔不建立資源或背景工作。
驗證方式：部署測試以正式 JSON 載入器、欄位／鍵變異、錯誤組織、任意路徑及非新增操作注入故障；離線通過不代表 D365 已發布。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>CR-A-013 固定課程 schema、三張新表和 goodshepherd20 只新增操作的範圍守門。</summary>
internal static class CrA013CourseChangeOrder
{
    /// <summary>此部署清單專用的 CLI phase scope，與一般 phase 10 產品清單隔離。</summary>
    internal const string Scope = "cr-a-013";

    /// <summary>課程結構隸屬既有 G2 phase 10。</summary>
    internal const int Number = 10;

    /// <summary>只允許把 CR-A-013 寫入核定測試組織。</summary>
    internal const string Organization = "goodshepherd20";

    /// <summary>部署工具已核對的 goodshepherd20 正式組織 ID。</summary>
    internal static readonly Guid OrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");

    private static readonly string[] EntityNames =
    [
        "new_gs2courseauthority",
        "new_gs2courseenrollment",
        "new_gs2studentauthority"
    ];

    private static readonly string[] CourseAuthorityFields =
    [
        "new_name", "new_tenantid", "new_coursetype", "new_courseid", "new_capacity",
        "new_reservedcount", "new_requiresapproval", "new_scopekey", "new_createkey"
    ];

    private static readonly string[] CourseEnrollmentFields =
    [
        "new_name", "new_tenantid", "new_contactid", "new_courseauthorityid", "new_registrationformid",
        "new_storlessonid", "new_feeid", "new_enrollmentstatus", "new_paymentstage", "new_orderno",
        "new_feetwd", "new_dueat", "new_requiresapproval", "new_dedupekey"
    ];

    private static readonly string[] StudentAuthorityFields =
    ["new_name", "new_tenantid", "new_contactid", "new_rollcardid", "new_studentid", "new_studentkey"];

    private static readonly (string Entity, string Key, string[] Attributes)[] AlternateKeys =
    [
        ("new_gs2courseauthority", "new_ak_gs2courseauthority_scope", ["new_scopekey"]),
        ("new_gs2courseauthority", "new_ak_gs2courseauthority_create", ["new_tenantid", "new_createkey"]),
        ("new_gs2courseenrollment", "new_ak_gs2courseenrollment_dedupe", ["new_dedupekey"]),
        ("new_gs2studentauthority", "new_ak_gs2studentauthority_contact", ["new_studentkey"])
    ];

    /// <summary>旁表只可查閱本單明列的核心實體，不接受 schema 呼叫端增加新目標。</summary>
    internal static bool IsDeclaredTarget(string target) =>
        target is "account" or "contact" or "new_registration_form" or "new_stor_lessons" or "new_fee" or "new_roll_card";

    /// <summary>確認候選只有三張新表及 CR-A-013 明列欄位、選項、查閱與 Alternate Key。</summary>
    /// <param name="definition">已由 SchemaFiles 解析並基本驗證的固定候選。</param>
    internal static void RequireScope(SchemaDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.PhaseScope != Scope || definition.ActivePhase != Number || definition.SchemaVersion != 1 ||
            definition.Solution != "SpeechMessageCore" || definition.Publisher != "SpeechMessagePublisher" ||
            definition.Prefix != "new" || definition.Views.Count != 0 || definition.Forms.Count != 0 ||
            definition.Entities.Count != EntityNames.Length)
            throw Invalid();

        var entities = definition.Entities.ToDictionary(entity => entity.LogicalName, StringComparer.Ordinal);
        if (EntityNames.Any(name => !entities.ContainsKey(name))) throw Invalid();

        RequireEntity(entities["new_gs2courseauthority"], CourseAuthorityFields);
        RequireEntity(entities["new_gs2courseenrollment"], CourseEnrollmentFields);
        RequireEntity(entities["new_gs2studentauthority"], StudentAuthorityFields);

        RequireField(entities["new_gs2courseauthority"], "new_name", "string", 100, required: true);
        RequireField(entities["new_gs2courseauthority"], "new_tenantid", "lookup", required: true,
            target: "account", merge: "Cascade");
        RequireField(entities["new_gs2courseauthority"], "new_coursetype", "choice", required: true,
            options: [new SchemaOption(100000000, "既有 new_disciple_lessons")]);
        RequireField(entities["new_gs2courseauthority"], "new_courseid", "string", 36, required: true);
        RequireField(entities["new_gs2courseauthority"], "new_capacity", "integer", required: true,
            minimum: 1, maximum: int.MaxValue);
        RequireField(entities["new_gs2courseauthority"], "new_reservedcount", "integer", required: true,
            minimum: 0, maximum: int.MaxValue);
        RequireField(entities["new_gs2courseauthority"], "new_requiresapproval", "boolean", required: true,
            options: [new SchemaOption(0, "否"), new SchemaOption(1, "是")]);
        RequireField(entities["new_gs2courseauthority"], "new_scopekey", "string", 100, required: true);
        RequireField(entities["new_gs2courseauthority"], "new_createkey", "string", 36, required: true);
        RequireKey(entities["new_gs2courseauthority"], AlternateKeys[0].Key, AlternateKeys[0].Attributes);
        RequireKey(entities["new_gs2courseauthority"], AlternateKeys[1].Key, AlternateKeys[1].Attributes);

        RequireField(entities["new_gs2courseenrollment"], "new_name", "string", 100, required: true);
        RequireField(entities["new_gs2courseenrollment"], "new_tenantid", "lookup", required: true,
            target: "account", merge: "Cascade");
        RequireField(entities["new_gs2courseenrollment"], "new_contactid", "lookup", required: true,
            target: "contact", merge: "Cascade");
        RequireField(entities["new_gs2courseenrollment"], "new_courseauthorityid", "lookup", required: true,
            target: "new_gs2courseauthority", merge: "NoCascade");
        RequireField(entities["new_gs2courseenrollment"], "new_registrationformid", "lookup",
            target: "new_registration_form", merge: "NoCascade");
        RequireField(entities["new_gs2courseenrollment"], "new_storlessonid", "lookup", required: true,
            target: "new_stor_lessons", merge: "NoCascade");
        RequireField(entities["new_gs2courseenrollment"], "new_feeid", "lookup",
            target: "new_fee", merge: "NoCascade");
        RequireField(entities["new_gs2courseenrollment"], "new_enrollmentstatus", "choice", required: true,
            options:
            [
                new SchemaOption(100000000, "未繳"), new SchemaOption(100000001, "已繳"),
                new SchemaOption(100000002, "待審核"), new SchemaOption(100000003, "已報名"),
                new SchemaOption(100000004, "已取消")
            ]);
        RequireField(entities["new_gs2courseenrollment"], "new_paymentstage", "choice", required: true,
            options:
            [
                new SchemaOption(100000000, "未送出"), new SchemaOption(100000001, "結果未知"),
                new SchemaOption(100000002, "已確認"), new SchemaOption(100000003, "已拒絕"),
                new SchemaOption(100000004, "已取消")
            ]);
        RequireField(entities["new_gs2courseenrollment"], "new_orderno", "string", 32);
        RequireField(entities["new_gs2courseenrollment"], "new_feetwd", "integer", required: true,
            minimum: 0, maximum: int.MaxValue);
        RequireField(entities["new_gs2courseenrollment"], "new_dueat", "datetime", required: true,
            behavior: "UserLocal", format: "DateAndTime");
        RequireField(entities["new_gs2courseenrollment"], "new_requiresapproval", "boolean", required: true,
            options: [new SchemaOption(0, "否"), new SchemaOption(1, "是")]);
        RequireField(entities["new_gs2courseenrollment"], "new_dedupekey", "string", 100, required: true);
        RequireKey(entities["new_gs2courseenrollment"], AlternateKeys[2].Key, AlternateKeys[2].Attributes);

        RequireField(entities["new_gs2studentauthority"], "new_name", "string", 100, required: true);
        RequireField(entities["new_gs2studentauthority"], "new_tenantid", "lookup", required: true,
            target: "account", merge: "Cascade");
        RequireField(entities["new_gs2studentauthority"], "new_contactid", "lookup", required: true,
            target: "contact", merge: "Cascade");
        RequireField(entities["new_gs2studentauthority"], "new_rollcardid", "lookup", required: true,
            target: "new_roll_card", merge: "NoCascade");
        RequireField(entities["new_gs2studentauthority"], "new_studentid", "string", 100, required: true);
        RequireField(entities["new_gs2studentauthority"], "new_studentkey", "string", 100, required: true);
        RequireKey(entities["new_gs2studentauthority"], AlternateKeys[3].Key, AlternateKeys[3].Attributes);
    }

    /// <summary>阻擋非 goodshepherd20、錯誤 schema hash、非新增動詞及清冊外元件進入 apply。</summary>
    /// <param name="plan">部署器以當輪 server metadata 建立的完整計畫。</param>
    /// <param name="definition">同一固定 CR-A-013 schema 定義。</param>
    internal static void RequireOnlyAdditions(SchemaPlan plan, SchemaDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(plan);
        RequireScope(definition);
        if (plan.Organization != Organization || plan.OrganizationId != OrganizationId ||
            plan.SchemaHash != SchemaFiles.Hash(definition) || plan.Ui is not null || plan.Operations.Count > 128 ||
            !IsSha256(plan.Fingerprint) || plan.PendingKeys.Any(key => !IsAllowedPendingKey(key)))
            throw Invalid();

        var entities = definition.Entities.ToDictionary(entity => entity.LogicalName, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var operation in plan.Operations)
        {
            if (!seen.Add(operation.Kind + ":" + operation.Entity + ":" + operation.Name) ||
                !entities.TryGetValue(operation.Entity, out var entity))
                throw Invalid();

            switch (operation.Kind)
            {
                case "CreateEntity":
                    if (!entity.IsNew || operation.Name != entity.PrimaryName || operation.Id != Guid.Empty) throw Invalid();
                    break;
                case "CreateAttribute":
                case "CreateLookup":
                {
                    var field = entity.Fields.SingleOrDefault(item => item.LogicalName == operation.Name);
                    if (field is null || operation.Id != Guid.Empty ||
                        (operation.Kind == "CreateLookup") != (field.Type == "lookup"))
                        throw Invalid();
                    break;
                }
                case "CreateKey":
                    if (operation.Id != Guid.Empty || !entity.Keys.Any(key => key.LogicalName == operation.Name)) throw Invalid();
                    break;
                case "IncludeEntity":
                    if (operation.Name != operation.Entity) throw Invalid();
                    break;
                case "IncludeAttribute":
                    if (!entity.Fields.Any(field => field.LogicalName == operation.Name)) throw Invalid();
                    break;
                case "IncludeKey":
                    if (!entity.Keys.Any(key => key.LogicalName == operation.Name)) throw Invalid();
                    break;
                default:
                    throw Invalid();
            }
        }
    }

    /// <summary>固定四把 CR-A-013 Alternate Key，不接受欄序、邏輯名稱或鍵數量變更。</summary>
    internal static bool IsAllowedKey(string entity, SchemaKey key) => AlternateKeys.Any(candidate =>
        candidate.Entity == entity && candidate.Key == key.LogicalName && key.Attributes.SequenceEqual(candidate.Attributes));

    private static void RequireEntity(SchemaEntity entity, string[] fields)
    {
        if (!entity.IsNew || entity.OwnershipType != "UserOwned" || entity.Audit != true ||
            entity.OptimisticConcurrency != true || entity.PrimaryName != "new_name" ||
            entity.Fields.Count != fields.Length || entity.Keys.Count != AlternateKeys.Count(candidate => candidate.Entity == entity.LogicalName) ||
            !entity.Fields.Select(field => field.LogicalName).Order(StringComparer.Ordinal).SequenceEqual(fields.Order(StringComparer.Ordinal)) ||
            entity.Keys.Any(key => !IsAllowedKey(entity.LogicalName, key)))
            throw Invalid();
    }

    private static void RequireField(SchemaEntity entity, string name, string type, int? maxLength = null,
        bool required = false, string? target = null, string? merge = null, string? behavior = null,
        string? format = null, int? minimum = null, int? maximum = null, SchemaOption[]? options = null)
    {
        var field = entity.Fields.SingleOrDefault(item => item.LogicalName == name);
        if (field is null || field.Type != type || field.MaxLength != (maxLength ?? 0) || field.Required != required ||
            field.Target != (target ?? "") || field.CascadeMerge != merge || field.Behavior != (behavior ?? "") ||
            field.Format != (format ?? "") || field.Minimum != minimum || field.Maximum != maximum || field.Secured ||
            field.RequiresAudit || field.Phase != Number || !field.Options.SequenceEqual(options ?? []))
            throw Invalid();
    }

    private static void RequireKey(SchemaEntity entity, string name, string[] attributes)
    {
        var key = entity.Keys.SingleOrDefault(item => item.LogicalName == name);
        if (key is null || !key.Attributes.SequenceEqual(attributes) || !IsAllowedKey(entity.LogicalName, key)) throw Invalid();
    }

    private static bool IsAllowedPendingKey(string key) => AlternateKeys.Any(item =>
        key == item.Entity + "." + item.Key);

    private static bool IsSha256(string value) => value.Length == 64 && value.All(char.IsAsciiHexDigit);

    private static InvalidDataException Invalid() =>
        new("CR-A-013 schema or plan is outside its fixed goodshepherd20 add-only scope.");
}
