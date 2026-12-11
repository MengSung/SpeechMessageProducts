/*
檔案整體說明

目的與定位：限定線 B R2-C-024 所需 G2-2 週報代禱、備註及牧養路徑欄的部署範圍，避免為三個尚未發布的欄位套用 phase 10 其他產品結構。
主要流程：固定組織與 phase scope 載入唯一版控候選，核對既有週報實體及 new_gs2prayer／new_gs2notes 的 Memo(400)、new_nodepathsnapshot 的 Memo(4000)，並確認三欄均 Audit=true；部署計畫及 apply 前後再次檢查 schema hash 和操作清冊。
輸入輸出與依賴：只處理 SchemaFiles 解析出的純值 schema 與 SchemaPlanner 計畫；CLI 另負責伺服器身分、SDK lease、環境鎖及組織寫入鎖，本類別不連線、不持有租約或業務資料。
信任邊界與不變條件：僅允許 goodshepherd20；只允許 new_group_present_weekly_report 的 new_gs2prayer、new_gs2notes、new_nodepathsnapshot 三欄 CreateAttribute 或相符 IncludeAttribute，拒絕其他欄、實體、索引、檢視、更新及刪除。
失敗處理與資源生命週期：候選漂移、hash 不符、組織不符或任何超出三欄範圍的操作均以 InvalidDataException fail closed；本類別不建立外部資源。
驗證方式：離線測試覆蓋欄型、長度、稽核、組織及操作越界；測試通過不代表 D365 已發布，仍須另行完成 fresh plan、apply、verify 及 Published metadata 讀回。
*/
using System;
using System.IO;
using System.Linq;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>將 R2-C-024 週報路徑快照欄限定為 goodshepherd20 的單欄只新增部署。</summary>
internal static class R2C024WeeklyPathChangeOrder
{
    /// <summary>此變更單獨立於完整 phase 10 的固定 CLI scope。</summary>
    internal const string Scope = "r2-c-024-weekly-path";

    /// <summary>欄位屬於既有 G2 phase 10。</summary>
    internal const int Number = 10;

    /// <summary>唯一允許的測試組織。</summary>
    internal const string Organization = "goodshepherd20";

    /// <summary>部署工具核對過的 goodshepherd20 組織識別碼。</summary>
    internal static readonly Guid OrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");

    /// <summary>唯一既有實體。</summary>
    internal const string Entity = "new_group_present_weekly_report";
    internal static readonly string[] Fields = ["new_gs2prayer", "new_gs2notes", "new_nodepathsnapshot"];

    /// <summary>固定 schema 必須保持單一既有實體、三欄、無鍵及無 UI。</summary>
    internal static void RequireScope(SchemaDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.PhaseScope != Scope || definition.ActivePhase != Number || definition.SchemaVersion != 1 ||
            definition.Solution != "SpeechMessageCore" || definition.Publisher != "SpeechMessagePublisher" ||
            definition.Prefix != "new" || definition.Views.Count != 0 || definition.Forms.Count != 0 ||
            definition.Entities.Count != 1)
            throw Invalid();

        var entity = definition.Entities[0];
        if (entity.LogicalName != Entity || entity.IsNew || entity.Fields.Count != Fields.Length || entity.Keys.Count != 0 ||
            !entity.Fields.Select(field => field.LogicalName).Order(StringComparer.Ordinal).SequenceEqual(Fields.Order(StringComparer.Ordinal)))
            throw Invalid();
        foreach (var field in entity.Fields)
        {
            var expectedLength = field.LogicalName == "new_nodepathsnapshot" ? 4000 : 400;
            var required = field.LogicalName is "new_gs2prayer" or "new_gs2notes";
            if (field.Type != "memo" || field.MaxLength != expectedLength || field.Phase != Number ||
                !field.RequiresAudit || field.Required != required || field.Secured || field.Target != "" ||
                field.Behavior != "" || field.Format != "")
                throw Invalid();
        }
    }

    /// <summary>apply 計畫只能建立或納入三個指定欄位，不能因完整 phase 10 清單帶入其他元件。</summary>
    internal static void RequireOnlyAdditions(SchemaPlan plan, SchemaDefinition definition, bool requireOperations = true)
    {
        ArgumentNullException.ThrowIfNull(plan);
        RequireScope(definition);
        if (plan.Organization != Organization || plan.OrganizationId != OrganizationId ||
            plan.SchemaHash != SchemaFiles.Hash(definition) || plan.Ui is not null ||
            (requireOperations && plan.Operations.Count == 0) || plan.Operations.Count > 6 || plan.PendingKeys.Count != 0 ||
            plan.Fingerprint.Length != 64 || plan.Fingerprint.Any(character => !Uri.IsHexDigit(character)))
            throw Invalid();

        var seen = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
        if (plan.Operations.Any(operation => operation.Entity != Entity || !Fields.Contains(operation.Name, StringComparer.Ordinal) ||
            operation.Kind is not ("CreateAttribute" or "IncludeAttribute") || operation.Id != Guid.Empty ||
            !seen.Add(operation.Kind + ":" + operation.Name))) throw Invalid();
    }

    private static InvalidDataException Invalid() => new("R2-C-024 plan is outside its approved three-field scope.");
}
