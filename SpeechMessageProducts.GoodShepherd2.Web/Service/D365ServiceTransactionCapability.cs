/*
檔案整體說明
目的與定位：描述 G3-3 服事名額持久交易啟用前必須具備的已發布結構與交易證據。
主要功能與流程：呼叫端提供唯讀 metadata 形狀及明確的原事件關聯、同交易提交證據，
本類逐項比對 new_serviceslot、new_slotcandidate 的既有欄位、RowVersion 與 Active alternate key，
並在原事件／Channel 關聯或名額、收據、outbox 原子交易證據缺少時回傳穩定缺項。
使用邊界與維護：這是離線守門模型，不連 D365、不建立或修改資料，也不代表交易外掛或伺服器端權威已驗證。
只有能由核准的實際讀回及交易驗收證明的能力，呼叫端才可將對應旗標設為 true。未經驗證不得用分步讀寫替代。
資源與驗證：輸入由呼叫端持有且只在單次比較期間讀取，本檔不保存連線、身分、租約、快取或背景工作。
合成測試以目前 phase 11 形狀注入缺項，確認不完整交易能力必須 fail closed。
*/
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace SpeechMessageProducts.GoodShepherd2.Web.Service;

/// <summary>唯讀 D365 實體形狀，包含型別、alternate key 及是否支援樂觀並行。</summary>
/// <param name="LogicalName">已發布實體邏輯名稱。</param>
/// <param name="Attributes">欄位名稱與 SDK metadata 型別。</param>
/// <param name="Keys">已發布 alternate key 及其欄序、狀態。</param>
/// <param name="SupportsOptimisticConcurrency">已讀回的 RowVersion 條件更新能力。</param>
internal sealed record D365ServiceEntityShape(string LogicalName,
    IReadOnlyDictionary<string, string> Attributes, IReadOnlyList<D365ServiceKeyShape> Keys,
    bool SupportsOptimisticConcurrency);

/// <summary>唯讀 alternate key 形狀，保留欄序與索引啟用狀態。</summary>
/// <param name="LogicalName">alternate key 邏輯名稱。</param>
/// <param name="Attributes">鍵欄位的 metadata 順序。</param>
/// <param name="IsActive">已發布索引是否為 Active。</param>
internal sealed record D365ServiceKeyShape(string LogicalName, IReadOnlyList<string> Attributes, bool IsActive);

/// <summary>G3-3 正式資料端所需結構及原子交易證據的離線 fail-closed 比較器。</summary>
internal static class D365ServiceTransactionCapability
{
    private static readonly IReadOnlyDictionary<string, string> SlotAttributes =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["new_tenantid"] = "Lookup",
            ["new_servicescheduleid"] = "Lookup",
            ["new_serviceroleid"] = "Lookup",
            ["new_seq"] = "Integer",
            ["new_slotstatus"] = "Picklist",
            ["new_currentrank"] = "Integer",
            ["new_confirmedcontactid"] = "Lookup",
            ["new_confirmedon"] = "DateTime"
        };

    private static readonly IReadOnlyDictionary<string, string> CandidateAttributes =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["new_tenantid"] = "Lookup",
            ["new_serviceslotid"] = "Lookup",
            ["new_rank"] = "Integer",
            ["new_contactid"] = "Lookup",
            ["new_invitedon"] = "DateTime",
            ["new_repliedon"] = "DateTime",
            ["new_reply"] = "Picklist",
            ["new_declinereason"] = "String",
            ["new_remindcount"] = "Integer",
            ["new_skipreason"] = "String"
        };

    private static readonly D365ServiceKeyShape SlotKey = new("new_ak_serviceslot",
        Array.AsReadOnly(new[] { "new_seq", "new_serviceroleid", "new_servicescheduleid" }), true);
    private static readonly D365ServiceKeyShape CandidateKey = new("new_ak_slotcandidate",
        Array.AsReadOnly(new[] { "new_rank", "new_serviceslotid" }), true);

    /// <summary>
    /// 比較目前已發布 metadata 和額外的交易證據，不完整時回傳排序穩定的缺項清單。
    /// 原事件關聯必須能保存並驗證原 Channel，交易證據必須涵蓋名額、原事件收據及唯一 outbox。
    /// </summary>
    /// <param name="published">只讀的已發布 metadata 快照；缺少實體以未包含該項表示。</param>
    /// <param name="hasOriginalOperationChannelCorrelation">是否有已核實的持久欄位／權威關聯可回到原操作及原 Channel。</param>
    /// <param name="hasAtomicSlotReceiptOutbox">是否有已驗證同交易提交名額、原事件收據與派送 outbox 的能力。</param>
    /// <returns>能力缺項；空集合僅代表輸入快照符合比較條件，不代表實機資料或交易驗收完成。</returns>
    internal static IReadOnlyList<string> FindMissing(
        IReadOnlyDictionary<string, D365ServiceEntityShape> published,
        bool hasOriginalOperationChannelCorrelation,
        bool hasAtomicSlotReceiptOutbox)
    {
        ArgumentNullException.ThrowIfNull(published);
        var missing = new List<string>();
        CheckEntity("new_serviceslot", SlotAttributes, SlotKey, published, missing);
        CheckEntity("new_slotcandidate", CandidateAttributes, CandidateKey, published, missing);
        if (!hasOriginalOperationChannelCorrelation)
            missing.Add("original-operation-channel-correlation:unverified");
        if (!hasAtomicSlotReceiptOutbox)
            missing.Add("slot-receipt-outbox-atomic-transaction:unverified");
        return Array.AsReadOnly(missing.OrderBy(item => item, StringComparer.Ordinal).ToArray());
    }

    /// <summary>驗證單表已發布欄位型別、RowVersion 能力及原欄序 Active 鍵。</summary>
    private static void CheckEntity(string logicalName, IReadOnlyDictionary<string, string> requiredAttributes,
        D365ServiceKeyShape requiredKey, IReadOnlyDictionary<string, D365ServiceEntityShape> published,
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
