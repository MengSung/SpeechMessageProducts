/*
檔案整體說明

目的與定位：本檔約束 goodshepherd20 合批的兩張局部選項擴充單。CR-A-016 承接 CR-A-012 的差勤事件，CR-A-021 擴充試用工作。
主要流程：依固定組織、單號、工作包及欄位核對清冊，要求原有值完整且新增值在核定集合內。部分成功後只容許規劃缺項，禁止重建欄或修改舊標籤。
信任邊界：快照只有數值，另由引擎以同一租約取得工作或已發布 SDK 欄位，核對正式識別、局部政策、稽核與每個 1028 標籤。任何漂移直接中止。
隔離與生命週期：本檔只同步比較呼叫端提供的結構純值和 SDK 屬性，不保存租戶、服務、連線或共用可變集合。取消和租約由引擎上層管理。
驗證方式：合成兩種清冊、部分完成與篡改資料，驗證逐值缺項、錯誤來源、既有值遺失及標籤不符的拒絕路徑。
*/
using System;
using System.IO;
using System.Linq;
using Microsoft.Xrm.Sdk.Metadata;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>集中定義合批可補選項的既有欄與新增數值邊界，供規劃、套用與獨立讀回共用。</summary>
internal static class BatchChoiceExpansion
{
    /// <summary>只有兩個完整來源與欄位配對可擴充。原始建表清冊仍走原本的精確集合驗證。</summary>
    internal static bool IsTarget(SchemaDefinition source, string entity, string name) =>
        source.PhaseScope == SchemaAddOnlyScope.Option && source.Organization == "goodshepherd20" &&
        source.OrganizationId == SchemaChangeOrderBatch.TestOrganizationId &&
        (source.ChangeOrderId, source.WorkPackage, source.ActivePhase, entity, name) is
            ("CR-A-016", "G3-4", 11, "new_leaveoutbox", "new_eventkind") or
            ("CR-A-021", "G4-2", 12, "new_gs2trialjob", "new_jobkind");

    /// <summary>用固定中文清冊約束原值及新值，禁止借新增值名義挪用原值或改寫原欄型別。</summary>
    internal static void RequireDefinition(SchemaDefinition source, SchemaEntity entity, SchemaField field)
    {
        string[] labels = field.LogicalName == "new_eventkind"
            ? ["申請送出", "審核決定", "停班調整", "封鎖日", "行事曆", "通知"]
            : ["D1", "D5", "D8", "D11", "D12", "試用到期", "原單維護對帳", "保留期清理", "宮格換版", "啟動定期扣款"];
        if (entity.IsNew || field.Phase != source.ActivePhase ||
            field is not { Type: "choice", Required: true, RequiresAudit: true, Secured: false } ||
            field.Options is null || !field.Options.SequenceEqual(labels.Select((label, index) => new SchemaOption(100000000 + index, label))))
            throw Invalid();
    }

    /// <summary>核對欄位與原選項皆存在，已補值可為任意核准子集。讀回時連本輪前已存在的新值也不能遺失。</summary>
    internal static void RequireBaseline(SchemaSnapshot snapshot, SchemaEntityState? table, SchemaField field,
        SchemaFieldState? actual, SchemaFieldState? prior = null)
    {
        if (snapshot.LanguageCode != 1028 || table is not { Managed: false, Audit: true } || table.Id == Guid.Empty ||
            actual is not { ChoiceIsGlobal: false } || actual.Id == Guid.Empty || !SchemaPlanner.Matches(field, actual, true))
            throw Invalid();
        var values = actual.Options.ToHashSet();
        if (values.Count != actual.Options.Count || !values.IsSubsetOf(field.Options.Select(option => option.Value)) ||
            !values.IsSupersetOf(Enumerable.Range(100000000, OriginalCount(field))) ||
            prior is not null && !values.IsSupersetOf(prior.Options))
            throw Invalid();
    }

    /// <summary>逐項拒絕建欄、補回遺失原值及任何清冊外的數值或標籤。欄位 ID 另由快照重算計畫比對。</summary>
    internal static void RequireOperation(SchemaDefinition source, SchemaEntity entity, SchemaOperation operation)
    {
        var field = entity.Fields.SingleOrDefault(item => item.LogicalName == operation.Name);
        if (field is null || !IsTarget(source, entity.LogicalName, field.LogicalName) || operation.Id == Guid.Empty ||
            !field.Options.Skip(OriginalCount(field)).Any(option =>
                option.Value == operation.OptionValue && option.Label == operation.OptionLabel))
            throw Invalid();
    }

    /// <summary>同一欄 SDK 值須逐一對上投影。缺少、重複或異動任何繁中標籤皆使整份證據失效。</summary>
    internal static void RequireLabels(SchemaField field, SchemaFieldState actual, AttributeMetadata metadata)
    {
        if (metadata is not PicklistAttributeMetadata
            { IsAuditEnabled.Value: true, OptionSet: { IsGlobal: false, Options: { } options } } ||
            metadata.MetadataId != actual.Id || metadata.LogicalName != field.LogicalName ||
            !options.Select(option => option.Value).Order().SequenceEqual(actual.Options.Select(value => (int?)value).Order()))
            throw Invalid();
        foreach (var option in options)
        {
            var labels = option.Label?.LocalizedLabels.Where(label => label.LanguageCode == 1028).Take(2).ToArray();
            if (labels is not [{ Label: var label }] ||
                !field.Options.Any(expected => expected.Value == option.Value && expected.Label == label))
                throw Invalid();
        }
    }

    private static int OriginalCount(SchemaField field) => field.LogicalName == "new_eventkind" ? 3 : 5;

    private static InvalidDataException Invalid() =>
        new("Batch local option identity, original values, audit or LCID 1028 labels conflict with the approved change order.");
}
