/*
檔案整體說明

目的與定位：提供所有正式變更單共用的既有實體只新增欄位與鍵 scope，取代逐單新增 CLI 白名單程式碼。
主要流程：schema loader 將變更單編號、工作包、組織與組織 ID 綁定到純值定義；本檔核對既有實體集合、欄位清冊、鍵清冊，再以 planner 操作逐項比對，只接受 CreateAttribute/CreateLookup/CreateKey 及其納入操作。
信任邊界：schema 是變更單清冊而非使用者命令列，CLI 仍負責固定 schema 目錄、測試組織目標、操作鎖與 server 身分；本檔不持有 SDK、憑證、lease、檔案或 D365 資料。
失敗處理與生命週期：實體不存在、CreateEntity、新增欄未列、舊欄／鍵漂移、非新增操作、重複操作、組織或 plan 雜湊不符均拒絕。類別只處理當次呼叫純值，不保留結果或背景工作。
驗證方式：合成 plan 測試正向新增及更新、刪除、越界、重複、錯組織等拒絕。離線測試不代表 D365 已 Published 或 apply 成功。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>通用變更單 add-only 操作範圍；白名單完全由變更單 schema 所宣告的既有表欄位與鍵提供。</summary>
internal static class SchemaAddOnlyScope
{
    /// <summary>所有變更單共用的一個 phase 路由，不含任何單張變更單編號。</summary>
    internal const string Option = "change-order-add-only";

    /// <summary>確認 schema 帶有完整且合理的變更單身份，且全部目標都是現存實體。</summary>
    internal static void RequireDefinition(SchemaDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.PhaseScope != Option || definition.ChangeOrderId is null || definition.WorkPackage is null ||
            definition.Organization is null || !definition.OrganizationId.HasValue || definition.OrganizationId.Value == Guid.Empty ||
            !ValidChangeOrderId(definition.ChangeOrderId) || !ValidWorkPackage(definition.WorkPackage) ||
            definition.Organization is not ("goodshepherd20" or "construction" or "association") ||
            definition.SchemaVersion != 1 || definition.ActivePhase is < 1 or > 16 ||
            definition.Entities is null || definition.Entities.Count is < 1 or > 32 ||
            definition.Views is null || definition.Views.Count != 0 || definition.Forms is null || definition.Forms.Count != 0 ||
            definition.Entities.Any(entity => entity is null || entity.IsNew || entity.Keys is null || entity.Keys.Count > 8 ||
                entity.Fields is null || entity.Fields.Count is < 1 or > 128))
            throw Invalid();
    }

    /// <summary>要求即時重算的 plan 僅含清冊明列的新增欄位、lookup、替代鍵及其方案納入操作。</summary>
    internal static void RequireOnlyAdditions(SchemaPlan plan, SchemaDefinition definition, bool requireOperations = true)
    {
        ArgumentNullException.ThrowIfNull(plan);
        RequireDefinition(definition);
        if (plan.Organization != definition.Organization || plan.OrganizationId != definition.OrganizationId ||
            plan.SchemaHash != SchemaFiles.Hash(definition) || plan.Ui is not null || plan.RetainedOwnership is { Count: > 0 } ||
            plan.SchemaVersion != 1 || plan.CreatedUtc.Offset != TimeSpan.Zero || plan.Operations is null ||
            plan.PendingKeys is null || plan.Operations.Count > 16_384 ||
            requireOperations && plan.Operations.Count == 0 || !IsSha256(plan.Fingerprint) ||
            !IsSha256(plan.Sha256) || SchemaFiles.HashValue(plan with { Sha256 = "" }) != plan.Sha256 ||
            plan.PendingKeys.Count != 0)
            throw Invalid();

        var entities = definition.Entities.ToDictionary(entity => entity.LogicalName, StringComparer.Ordinal);
        var createOperations = plan.Operations
            .Where(operation => operation is { Kind: "CreateAttribute" or "CreateLookup" or "CreateKey" })
            .Select(operation => operation.Kind + ":" + operation.Entity + ":" + operation.Name)
            .ToHashSet(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var operation in plan.Operations)
        {
            if (operation is null || string.IsNullOrWhiteSpace(operation.Kind) || string.IsNullOrWhiteSpace(operation.Entity) ||
                string.IsNullOrWhiteSpace(operation.Name) || !entities.TryGetValue(operation.Entity, out var entity) ||
                !seen.Add(operation.Kind + ":" + operation.Entity + ":" + operation.Name))
                throw Invalid();

            switch (operation.Kind)
            {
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
                    if (operation.Id != Guid.Empty || !entity.Keys.Any(key => key.LogicalName == operation.Name))
                        throw Invalid();
                    break;
                case "IncludeEntity":
                    if (operation.Name != operation.Entity || operation.Id == Guid.Empty)
                        throw Invalid();
                    break;
                case "IncludeAttribute":
                {
                    var field = entity.Fields.SingleOrDefault(item => item.LogicalName == operation.Name);
                    var createKind = field?.Type == "lookup" ? "CreateLookup" : "CreateAttribute";
                    var isNewComponent = createOperations.Contains(createKind + ":" + operation.Entity + ":" + operation.Name);
                    // 新欄尚無 component id 時，planner 會先 Create 再以空 id Include；既有欄納入則必須帶已讀回 id。
                    if (field is null || isNewComponent != (operation.Id == Guid.Empty))
                        throw Invalid();
                    break;
                }
                case "IncludeKey":
                {
                    var isNewComponent = createOperations.Contains("CreateKey:" + operation.Entity + ":" + operation.Name);
                    // 新替代鍵的 component id 由 CreateKey 回傳；既有鍵納入必須攜帶已發布的正式 id。
                    if (!entity.Keys.Any(key => key.LogicalName == operation.Name) || isNewComponent != (operation.Id == Guid.Empty))
                        throw Invalid();
                    break;
                }
                default:
                    throw Invalid();
            }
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
