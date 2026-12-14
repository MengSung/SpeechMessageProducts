/*
檔案整體說明

目的與定位：提供所有正式變更單共用的只新增實體、欄位、查閱關聯與鍵 scope，取代逐單新增 CLI 白名單程式碼。
主要流程：CX-034 與其專屬儲存須逐值符合固定定義。schema loader 將變更單編號、工作包、組織與組織 ID 綁定到純值定義；本檔核對新舊實體、欄位、查閱及鍵清冊，再依 planner 操作逐項比對，另限合批中的核定局部選項依正式值逐項補缺，其他只接受 CreateEntity／CreateAttribute／CreateLookup／CreateKey 與對應的方案納入。
信任邊界：schema 是變更單清冊而非使用者命令列，CLI 仍負責固定 schema 目錄、測試組織目標、操作鎖與 server 身分；本檔不持有 SDK、憑證、lease、檔案或 D365 資料。
失敗處理與生命週期：未宣告的新表或新欄、錯誤主欄或元件身分、舊欄／鍵漂移、非新增操作、重複操作、組織或 plan 雜湊不符均拒絕。類別只處理當次呼叫純值，不保留結果或背景工作。
驗證方式：合成 plan 測試正向新增及更新、刪除、越界、重複、錯組織等拒絕。離線測試不代表 D365 已 Published 或 apply 成功。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>通用變更單 add-only 操作範圍；白名單由變更單清冊提供，主欄只能隨新表建立，既有元件的 ID 由 Apply 重算計畫確認。</summary>
internal static class SchemaAddOnlyScope
{
    /// <summary>所有變更單共用的一個 phase 路由，不含任何單張變更單編號。</summary>
    internal const string Option = "change-order-add-only";

    /// <summary>確認 schema 帶有完整且合理的變更單身份，新表必須明列 owner，有租戶欄的 UserOwned 表必須開啟稽核。</summary>
    internal static void RequireDefinition(SchemaDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.PhaseScope != Option || definition.ChangeOrderId is null || definition.WorkPackage is null ||
            definition.Organization is null || !definition.OrganizationId.HasValue || definition.OrganizationId.Value == Guid.Empty ||
            definition.ChangeOrderId != F12ReservationSchema.Source && !ValidChangeOrderId(definition.ChangeOrderId) || !ValidWorkPackage(definition.WorkPackage) ||
            definition.Organization is not ("goodshepherd20" or "construction" or "association") ||
            definition.SchemaVersion != 1 || definition.ActivePhase is < 1 or > 16 ||
            definition.Entities is null || definition.Entities.Count is < 1 or > 32 ||
            definition.Views is null || definition.Views.Count != 0 || definition.Forms is null || definition.Forms.Count != 0 ||
            definition.Entities.Any(entity => entity is null || entity.Keys is null || entity.Keys.Count > 8 ||
                entity.Fields is null || entity.Fields.Count is < 1 or > 128 ||
                entity.IsNew && (entity.OwnershipType is not ("UserOwned" or "OrganizationOwned") ||
                    entity.OwnershipType == "UserOwned" && !entity.Audit &&
                    entity.Fields.Any(field => field?.LogicalName == "new_tenantid"))))
            throw Invalid();

        foreach (var entity in definition.Entities)
        foreach (var field in entity.Fields)
        {
            if (field is null) throw Invalid();
            if (BatchChoiceExpansion.IsTarget(definition, entity.LogicalName, field.LogicalName))
                BatchChoiceExpansion.RequireDefinition(definition, entity, field);
        }

        if ((definition.ChangeOrderId == F12ReservationSchema.Source || F12ReservationSchema.ContainsStorage(definition)) &&
            SchemaFiles.HashValue(definition) != SchemaFiles.HashValue(F12ReservationSchema.ChangeOrder()))
            throw Invalid();
    }

    /// <summary>
    /// 要求重算的 plan 僅含清冊明列的新增表、欄位、lookup、替代鍵及其方案納入操作，未建元件不能借用既有 ID。
    /// 只有離線預檢可保留尚未 Active 的鍵供報告，正式 plan 與 apply 仍拒絕。
    /// </summary>
    internal static void RequireOnlyAdditions(SchemaPlan plan, SchemaDefinition definition, bool requireOperations = true,
        bool allowPendingKeys = false, bool batchSource = false)
    {
        ArgumentNullException.ThrowIfNull(plan);
        RequireDefinition(definition);
        if (plan.Organization != definition.Organization || plan.OrganizationId != definition.OrganizationId ||
            plan.SchemaHash != SchemaFiles.Hash(definition) || plan.Ui is not null || plan.RetainedOwnership is { Count: > 0 } ||
            plan.SchemaVersion != 1 || plan.CreatedUtc.Offset != TimeSpan.Zero || plan.Operations is null ||
            plan.PendingKeys is null || plan.Operations.Count > 16_384 ||
            requireOperations && plan.Operations.Count == 0 || !IsSha256(plan.Fingerprint) ||
            !IsSha256(plan.Sha256) || SchemaFiles.HashValue(plan with { Sha256 = "" }) != plan.Sha256 ||
            !allowPendingKeys && plan.PendingKeys.Count != 0)
            throw Invalid();

        var entities = definition.Entities.ToDictionary(entity => entity.LogicalName, StringComparer.Ordinal);
        var createdTables = plan.Operations.Where(operation => operation is { Kind: "CreateEntity" })
            .Select(operation => operation.Entity).ToHashSet(StringComparer.Ordinal);
        var seen = new HashSet<(string Kind, string Entity, string Name)>();
        var optionValues = new HashSet<(string Entity, string Name, int Value)>();
        foreach (var operation in plan.Operations)
        {
            if (operation is null || string.IsNullOrWhiteSpace(operation.Kind) || string.IsNullOrWhiteSpace(operation.Entity) ||
                string.IsNullOrWhiteSpace(operation.Name) || !entities.TryGetValue(operation.Entity, out var entity) ||
                operation.ChangeOrderId != definition.ChangeOrderId)
                throw Invalid();

            if (batchSource && operation.Kind == "AddOptionValue" && operation.OptionValue is int value)
            {
                BatchChoiceExpansion.RequireOperation(definition, entity, operation);
                if (!optionValues.Add((operation.Entity, operation.Name, value))) throw Invalid();
                continue;
            }
            if (operation.OptionValue is not null || operation.OptionLabel is not null ||
                operation.Kind == "CreateAttribute" && BatchChoiceExpansion.IsTarget(definition, operation.Entity, operation.Name) ||
                !seen.Add((operation.Kind, operation.Entity, operation.Name)))
                throw Invalid();

            switch (operation.Kind)
            {
                case "CreateEntity":
                    if (!entity.IsNew || operation.Name != entity.PrimaryName || operation.Id != Guid.Empty)
                        throw Invalid();
                    break;
                case "CreateAttribute":
                case "CreateLookup":
                {
                    var field = entity.Fields.SingleOrDefault(item => item.LogicalName == operation.Name);
                    if (field is null || operation.Id != Guid.Empty ||
                        createdTables.Contains(operation.Entity) && operation.Name == entity.PrimaryName ||
                        (operation.Kind == "CreateLookup") != (field.Type == "lookup"))
                        throw Invalid();
                    break;
                }
                case "CreateKey":
                    if (operation.Id != Guid.Empty || !entity.Keys.Any(key => key.LogicalName == operation.Name))
                        throw Invalid();
                    break;
                case "IncludeEntity":
                    if (operation.Name != operation.Entity || createdTables.Contains(operation.Entity) != (operation.Id == Guid.Empty) ||
                        operation.Id == Guid.Empty && !seen.Contains(("CreateEntity", operation.Entity, entity.PrimaryName)))
                        throw Invalid();
                    break;
                case "IncludeAttribute":
                {
                    var field = entity.Fields.SingleOrDefault(item => item.LogicalName == operation.Name);
                    var createKind = field?.Type == "lookup" ? "CreateLookup" : "CreateAttribute";
                    var isNewComponent = seen.Contains((createKind, operation.Entity, operation.Name)) ||
                        operation.Name == entity.PrimaryName && seen.Contains(("CreateEntity", operation.Entity, operation.Name));
                    // 新欄尚無 component id 時，planner 會先 Create 再以空 id Include；既有欄納入則必須帶已讀回 id。
                    if (field is null || isNewComponent != (operation.Id == Guid.Empty))
                        throw Invalid();
                    break;
                }
                case "IncludeKey":
                {
                    var isNewComponent = seen.Contains(("CreateKey", operation.Entity, operation.Name));
                    // 新替代鍵的 component id 由 CreateKey 回傳；既有鍵納入必須攜帶已發布的正式 id。
                    if (!entity.Keys.Any(key => key.LogicalName == operation.Name) || isNewComponent != (operation.Id == Guid.Empty))
                        throw Invalid();
                    break;
                }
                default:
                    throw Invalid();
            }
        }

        foreach (var (kind, entity, name) in seen)
        {
            var include = kind switch
            {
                "CreateEntity" => (Kind: "IncludeEntity", Name: entity),
                "CreateAttribute" or "CreateLookup" => (Kind: "IncludeAttribute", Name: name),
                "CreateKey" => (Kind: "IncludeKey", Name: name),
                _ => default
            };
            if (include.Kind is not null && !seen.Contains((include.Kind, entity, include.Name!)) ||
                kind == "CreateEntity" && !seen.Contains(("IncludeAttribute", entity, name)))
                throw Invalid();
        }
    }

    /// <summary>只接受固定格式 CR-A／CR-B／R2-C 編號，不將原始任意文字帶入部署記錄。</summary>
    private static bool ValidChangeOrderId(string value) =>
        value.Length is >= 5 and <= 32 &&
        (value.StartsWith("CR-A-", StringComparison.Ordinal) || value.StartsWith("CR-B-", StringComparison.Ordinal) ||
         value.StartsWith("R2-C-", StringComparison.Ordinal)) && value.All(character =>
            char.IsAsciiLetterOrDigit(character) || character == '-');

    /// <summary>工作包代碼限制為短 ASCII 字母數字及連字號。</summary>
    private static bool ValidWorkPackage(string value) =>
        value.Length is >= 3 and <= 16 && value.All(character => char.IsAsciiLetterOrDigit(character) || character == '-');

    /// <summary>驗證 64 位十六進位 SHA-256 表示。</summary>
    private static bool IsSha256(string value) => value.Length == 64 && value.All(char.IsAsciiHexDigitUpper);

    private static InvalidDataException Invalid() => new("Change-order schema plan is outside its add-only scope.");
}
