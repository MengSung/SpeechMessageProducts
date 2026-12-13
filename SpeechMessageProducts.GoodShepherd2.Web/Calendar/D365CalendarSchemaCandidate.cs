/*
檔案整體說明
目的與定位：保存 G3-1 D365 日曆持久層所需的結構候選，讓離線組合及 schema review 能明確辨識目前 Phase 11 結構尚未涵蓋的交易資料。
主要功能與流程：以不可變候選列出事件來源 GUID String(36)、來源版次 String(19) 與本人欄、無法服事日來源欄及單欄唯一鍵，以及 F4 提醒批次保留與 F5 對帳所需的批次實體和唯一鍵。呼叫端提供已發布實體、欄位與鍵的唯讀快照，本類逐項比對並回傳缺項，不產生 SDK request、不建立資料列，也不推定候選已核定或已發布。
使用邊界與維護：此候選只供離線準備及條件式接線守門。事件鍵仍沿用 new_eventkey，資料列併發仍須以已啟用的 D365 RowVersion CAS，必要 alternate key 也須為 Active；投影需要來源版本與關聯，排程另須完整批次持久欄鍵。組織、教會、本人和權限仍由各正式 authority 驗證，不能由候選結構授權。
資源與驗證：所有輸入均為呼叫端持有的快照，不保存連線、租約、身份或共享狀態。合成測試以目前 Phase 11 欄鍵建立 fixture，逐項驗證缺項及完整候選通過條件；它不代表 D365 metadata 實機讀回。
*/
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace SpeechMessageProducts.GoodShepherd2.Web.Calendar;

/// <summary>單一已發布 D365 實體的離線形狀，僅包含正式讀回的欄位型別與 alternate-key 欄位順序。</summary>
/// <param name="LogicalName">D365 實體 logical name。</param>
/// <param name="Attributes">欄位 logical name 到 SDK 型別名稱的唯讀映射。</param>
/// <param name="Keys">資料庫已發布鍵及其欄位順序與索引狀態。</param>
/// <param name="SupportsOptimisticConcurrency">metadata 是否允許以 RowVersion 條件更新。</param>
/// <param name="StringLengths">已讀回字串欄位的最大長度；只對候選要求固定長度的欄位執行比對。</param>
internal sealed record D365CalendarEntityShape(string LogicalName,
    IReadOnlyDictionary<string, string> Attributes, IReadOnlyList<D365CalendarAlternateKeyShape> Keys,
    bool SupportsOptimisticConcurrency, IReadOnlyDictionary<string, int>? StringLengths = null);

/// <summary>單一 D365 alternate key 的離線讀回值。</summary>
/// <param name="LogicalName">alternate key logical name。</param>
/// <param name="Attributes">鍵欄位，保持 metadata 回傳順序。</param>
/// <param name="IsActive">已發布 metadata 是否回報索引狀態為 Active。</param>
internal sealed record D365CalendarAlternateKeyShape(string LogicalName, IReadOnlyList<string> Attributes, bool IsActive);

/// <summary>G3-1 目前 Phase 11 結構與安全持久化所需候選的差異，不執行任何 D365 操作。</summary>
internal static class D365CalendarSchemaCandidate
{
    // 既有鍵沿 goodshepherd20 已發布 SDK 欄序，不能用 schema 清單的宣告順序覆蓋。
    private static readonly D365CalendarAlternateKeyShape EventKey = new("new_ak_calendarevent",
        Array.AsReadOnly(new[] { "new_eventkey", "new_tenantid" }), true);
    private static readonly D365CalendarAlternateKeyShape BlockedDateKey = new("new_ak_blockeddate",
        Array.AsReadOnly(new[] { "new_blockeddatekey" }), true);
    private static readonly D365CalendarAlternateKeyShape ReminderKey = new("new_ak_eventreminder",
        Array.AsReadOnly(new[] { "new_reminderkey" }), true);

    private static readonly IReadOnlyDictionary<string, string> RequiredCalendarEventAttributes =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["new_tenantid"] = "Lookup",
            ["new_name"] = "String",
            ["new_eventtype"] = "Picklist",
            ["new_starton"] = "DateTime",
            ["new_endon"] = "DateTime",
            ["new_audience"] = "Picklist",
            ["new_audiencelistid"] = "Lookup",
            ["new_ismandatory"] = "Picklist",
            ["new_eventkey"] = "String",
            ["new_eventstatus"] = "Picklist",
            ["new_sourcekind"] = "Picklist",
            ["new_sourceid"] = "String",
            ["new_sourceversion"] = "String",
            ["new_contactid"] = "Lookup"
        };

    private static readonly IReadOnlyDictionary<string, string> RequiredBlockedDateAttributes =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["new_tenantid"] = "Lookup",
            ["new_contactid"] = "Lookup",
            ["new_startdate"] = "DateTime",
            ["new_enddate"] = "DateTime",
            ["new_sourcekind"] = "Picklist",
            ["new_sourceid"] = "String",
            ["new_sourceversion"] = "String",
            ["new_blockeddatekey"] = "String"
        };

    private static readonly IReadOnlyDictionary<string, int> RequiredSourceStringLengths =
        new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["new_sourceid"] = 36,
            ["new_sourceversion"] = 19,
            ["new_blockeddatekey"] = 64
        };

    private static readonly IReadOnlyDictionary<string, string> RequiredReminderAttributes =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["new_tenantid"] = "Lookup",
            ["new_eventid"] = "Lookup",
            ["new_contactid"] = "Lookup",
            ["new_remindon"] = "DateTime",
            ["new_reminderkey"] = "String",
            ["new_reminderstatus"] = "Picklist",
            ["new_sendrecordkey"] = "String",
            ["new_dispatchkey"] = "String",
            ["new_dispatchstatus"] = "Picklist",
            ["new_dispatchpayload"] = "Memo"
        };

    private static readonly IReadOnlyDictionary<string, string> RequiredDispatchAttributes =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["new_dispatchkey"] = "String",
            ["new_tenantid"] = "Lookup",
            ["new_contactid"] = "Lookup",
            ["new_throughon"] = "DateTime",
            ["new_payload"] = "Memo",
            ["new_status"] = "Picklist",
            ["new_sendrecordkey"] = "String"
        };

    private static readonly D365CalendarAlternateKeyShape DispatchKey = new("new_ak_reminderdispatch",
        Array.AsReadOnly(new[] { "new_dispatchkey" }), true);

    /// <summary>回傳目前 G3-1 正式 adapter 依賴的完整結構缺項，包含 entity、attribute、type 或 key mismatch。</summary>
    /// <param name="published">只讀 metadata 快照；缺實體應以不包含該實體表示。</param>
    /// <returns>排序穩定的缺項清單，空集合只表示候選形狀完整，不代表授權或寫入已驗證。</returns>
    internal static IReadOnlyList<string> FindMissing(IReadOnlyDictionary<string, D365CalendarEntityShape> published)
    {
        ArgumentNullException.ThrowIfNull(published);
        var missing = new List<string>(FindProjectionGaps(published));
        CheckEntity("new_eventreminder", RequiredReminderAttributes, ReminderKey, published, missing);
        CheckEntity("new_reminderdispatch", RequiredDispatchAttributes, DispatchKey, published, missing);
        return Array.AsReadOnly(missing.OrderBy(item => item, StringComparer.Ordinal).ToArray());
    }

    /// <summary>核對兩張來源投影表完整形狀與原事件鍵，供純投影及完整派送共用。</summary>
    internal static IReadOnlyList<string> FindProjectionGaps(IReadOnlyDictionary<string, D365CalendarEntityShape> published)
    {
        var missing = new List<string>();
        CheckEntity("new_calendarevent", RequiredCalendarEventAttributes, EventKey, published, missing);
        CheckEntity("new_blockeddate", RequiredBlockedDateAttributes, BlockedDateKey, published, missing);
        return Array.AsReadOnly(missing.OrderBy(item => item, StringComparer.Ordinal).ToArray());
    }

    /// <summary>比較單一實體欄位型別與 alternate-key 欄位組合，不接受只同名但形狀不同的 metadata。</summary>
    private static void CheckEntity(string logicalName, IReadOnlyDictionary<string, string> requiredAttributes,
        D365CalendarAlternateKeyShape requiredKey, IReadOnlyDictionary<string, D365CalendarEntityShape> published,
        List<string> missing)
    {
        if (!published.TryGetValue(logicalName, out var entity) || entity.LogicalName != logicalName)
        {
            missing.Add($"{logicalName}:entity");
            return;
        }

        foreach (var required in requiredAttributes)
        {
            if (!entity.Attributes.TryGetValue(required.Key, out var actualType))
                missing.Add($"{logicalName}.{required.Key}:attribute");
            else if (!string.Equals(actualType, required.Value, StringComparison.Ordinal))
                missing.Add($"{logicalName}.{required.Key}:type:{required.Value}");
        }

        foreach (var requiredLength in RequiredSourceStringLengths)
        {
            if (requiredAttributes.ContainsKey(requiredLength.Key) &&
                entity.Attributes.GetValueOrDefault(requiredLength.Key) == "String" &&
                entity.StringLengths?.GetValueOrDefault(requiredLength.Key) != requiredLength.Value)
                missing.Add($"{logicalName}.{requiredLength.Key}:length:{requiredLength.Value}");
        }

        if (!entity.SupportsOptimisticConcurrency)
            missing.Add($"{logicalName}:rowversion");

        var key = entity.Keys.SingleOrDefault(candidate => candidate.LogicalName == requiredKey.LogicalName);
        if (key is null)
        {
            missing.Add($"{logicalName}.{requiredKey.LogicalName}:key");
            return;
        }

        if (!key.Attributes.SequenceEqual(requiredKey.Attributes, StringComparer.Ordinal))
            missing.Add($"{logicalName}.{requiredKey.LogicalName}:key-attributes");
        if (!key.IsActive)
            missing.Add($"{logicalName}.{requiredKey.LogicalName}:key-not-active");
    }
}
