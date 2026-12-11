/*
檔案整體說明

目的與定位：限定線 B R2-C-024 剩餘 G2-2 週報欄與週快照表的 goodshepherd20 只新增部署，避免一般 phase 10 其他產品結構混入本批。
主要流程：固定 schema 載入器提供既有週報的四個缺欄與一張 UserOwned、Audit、Concurrency 快照表；本檔精確驗證 RequiredLevel、欄型／長度、Choice、Lookup、唯一鍵及版本欄，再檢查 fresh plan 與 apply 使用相同組織、schema hash、metadata fingerprint 及核定操作集合。
輸入輸出與依賴：僅處理 SchemaFiles 與 SchemaPlanner 的純值。CLI 負責 server 身分、D365 lease、機器組織鎖及由操作者取得的環境鎖，本檔不持有 SDK、連線或業務資料。
信任邊界與不變條件：部署只限 goodshepherd20；現有週報實體只接受四個新增欄，不修改實體 Audit、既有欄或既有鍵；快照只允許明列七欄與 `(new_tenantid,new_weekkey)` 唯一鍵。大快照 Memo 僅本 scope 可使用精確一百萬字元。
失敗處理與資源生命週期：schema 漂移、錯誤 RequiredLevel、未知 option、scope 越界、非新增操作或非核定組織均 fail closed；本類別不配置外部資源。
驗證方式：離線測試透過固定 parser、schema 欄位變異、plan 操作變異及錯組織 connector 注入驗證；測試通過不代表 D365 已發布，需另完成 fresh plan、apply、verify、after export 及 Published 欄鍵回讀。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>核對 R2-C-024 剩餘週報欄及快照表的固定 G2-2 部署範圍。</summary>
internal static class R2C024WeeklyPersistenceChangeOrder
{
    /// <summary>專用 CLI scope，與已完成欄位及完整 phase 10 批次分離。</summary>
    internal const string Scope = "r2-c-024-weekly-persistence";
    /// <summary>本單仍位於既有 G2 phase 10。</summary>
    internal const int Number = 10;
    /// <summary>只允許核定測試組織。</summary>
    internal const string Organization = "goodshepherd20";
    /// <summary>部署工具核對過的正式測試組織識別碼。</summary>
    internal static readonly Guid OrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");
    internal const string Report = "new_group_present_weekly_report";
    internal const string Snapshot = "new_gs2weeklysnapshot";
    internal const string SnapshotKey = "new_ak_gs2weeklysnapshot_tenant_week";

    internal static readonly string[] ReportFields =
        ["new_gs2presentcount", "new_gs2newcomercount", "new_gs2expiresweek", "new_gs2retentionstatus"];
    internal static readonly string[] SnapshotFields =
        ["new_name", "new_tenantid", "new_weekkey", "new_version", "new_payload", "new_expiresweek", "new_retentionstatus"];

    /// <summary>快照的 Account 查閱只能指向固定已存在教會實體。</summary>
    internal static bool IsDeclaredTarget(string target) => target == "account";

    /// <summary>要求兩實體的完整核定結構，既有週報只可增欄且不能更動已發布基線政策。</summary>
    internal static void RequireScope(SchemaDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.PhaseScope != Scope || definition.ActivePhase != Number || definition.SchemaVersion != 1 ||
            definition.Solution != "SpeechMessageCore" || definition.Publisher != "SpeechMessagePublisher" ||
            definition.Prefix != "new" || definition.Views.Count != 0 || definition.Forms.Count != 0 ||
            definition.Entities.Count != 2)
            throw Invalid();

        var entities = definition.Entities.ToDictionary(entity => entity.LogicalName, StringComparer.Ordinal);
        if (!entities.TryGetValue(Report, out var report) || !entities.TryGetValue(Snapshot, out var snapshot)) throw Invalid();
        if (report.IsNew || report.Fields.Count != ReportFields.Length || report.Keys.Count != 0 ||
            !report.Fields.Select(field => field.LogicalName).Order(StringComparer.Ordinal).SequenceEqual(ReportFields.Order(StringComparer.Ordinal)))
            throw Invalid();
        RequireField(report, "new_gs2presentcount", "integer", required: true);
        RequireField(report, "new_gs2newcomercount", "integer", required: true);
        RequireField(report, "new_gs2expiresweek", "string", maxLength: 8);
        RequireField(report, "new_gs2retentionstatus", "choice", options:
            [new SchemaOption(100000000, "有效"), new SchemaOption(100000001, "待清理")]);

        if (!snapshot.IsNew || snapshot.OwnershipType != "UserOwned" || snapshot.Audit != true ||
            snapshot.OptimisticConcurrency != true || snapshot.PrimaryName != "new_name" ||
            snapshot.Fields.Count != SnapshotFields.Length || snapshot.Keys.Count != 1 ||
            !snapshot.Fields.Select(field => field.LogicalName).Order(StringComparer.Ordinal).SequenceEqual(SnapshotFields.Order(StringComparer.Ordinal)))
            throw Invalid();
        RequireField(snapshot, "new_name", "string", maxLength: 100, required: true);
        RequireField(snapshot, "new_tenantid", "lookup", required: true, target: "account", merge: "Cascade");
        RequireField(snapshot, "new_weekkey", "string", maxLength: 8, required: true);
        RequireField(snapshot, "new_version", "string", maxLength: 19, required: true);
        RequireField(snapshot, "new_payload", "memo", maxLength: 1_000_000, required: true);
        RequireField(snapshot, "new_expiresweek", "string", maxLength: 8, required: true);
        RequireField(snapshot, "new_retentionstatus", "choice", required: true, options:
            [new SchemaOption(100000000, "有效"), new SchemaOption(100000001, "待清理")]);
        var key = snapshot.Keys[0];
        if (key.LogicalName != SnapshotKey || !key.Attributes.SequenceEqual(["new_tenantid", "new_weekkey"])) throw Invalid();
    }

    /// <summary>apply 計畫只可建快照表或建立／納入此單欄及其唯一鍵，並校驗原始 metadata 指紋。</summary>
    internal static void RequireOnlyAdditions(SchemaPlan plan, SchemaDefinition definition, bool requireOperations = true)
    {
        ArgumentNullException.ThrowIfNull(plan);
        RequireScope(definition);
        if (plan.Organization != Organization || plan.OrganizationId != OrganizationId ||
            plan.SchemaHash != SchemaFiles.Hash(definition) || plan.Ui is not null ||
            (requireOperations && plan.Operations.Count == 0) || plan.Operations.Count > 32 ||
            plan.PendingKeys.Count != 0 || !IsSha256(plan.Fingerprint))
            throw Invalid();

        var entities = definition.Entities.ToDictionary(entity => entity.LogicalName, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var operation in plan.Operations)
        {
            if (!seen.Add(operation.Kind + ":" + operation.Entity + ":" + operation.Name) ||
                !entities.TryGetValue(operation.Entity, out var entity)) throw Invalid();
            switch (operation.Kind)
            {
                case "CreateEntity":
                    if (!entity.IsNew || operation.Entity != Snapshot || operation.Name != entity.PrimaryName || operation.Id != Guid.Empty) throw Invalid();
                    break;
                case "CreateAttribute":
                case "CreateLookup":
                {
                    var field = entity.Fields.SingleOrDefault(item => item.LogicalName == operation.Name);
                    if (field is null || operation.Id != Guid.Empty ||
                        (operation.Kind == "CreateLookup") != (field.Type == "lookup")) throw Invalid();
                    break;
                }
                case "CreateKey":
                    if (operation.Id != Guid.Empty || operation.Entity != Snapshot || operation.Name != SnapshotKey) throw Invalid();
                    break;
                case "IncludeEntity":
                    if (operation.Entity != Snapshot || operation.Name != Snapshot) throw Invalid();
                    break;
                case "IncludeAttribute":
                    if (!entity.Fields.Any(field => field.LogicalName == operation.Name)) throw Invalid();
                    break;
                case "IncludeKey":
                    if (operation.Entity != Snapshot || operation.Name != SnapshotKey) throw Invalid();
                    break;
                default:
                    throw Invalid();
            }
        }
    }

    private static void RequireField(SchemaEntity entity, string name, string type, int? maxLength = null,
        bool required = false, string? target = null, string? merge = null, SchemaOption[]? options = null)
    {
        var field = entity.Fields.SingleOrDefault(item => item.LogicalName == name);
        if (field is null || field.Type != type || field.MaxLength != (maxLength ?? 0) || field.Required != required ||
            field.Target != (target ?? "") || field.CascadeMerge != merge || field.Secured || field.Phase != Number ||
            field.Behavior.Length != 0 || field.Format.Length != 0 || field.Minimum.HasValue || field.Maximum.HasValue ||
            !field.Options.SequenceEqual(options ?? []) ||
            field.RequiresAudit != (entity.LogicalName == Report))
            throw Invalid();
    }

    private static bool IsSha256(string value) => value.Length == 64 && value.All(Uri.IsHexDigit);
    private static InvalidDataException Invalid() => new("R2-C-024 weekly persistence plan is outside its approved scope.");
}
