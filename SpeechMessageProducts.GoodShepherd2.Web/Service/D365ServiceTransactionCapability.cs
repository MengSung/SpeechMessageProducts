/*
檔案整體說明
目的與定位：描述 G3-3 服事名額持久交易啟用前必須具備的已發布結構與交易證據。
主要功能與流程：呼叫端提供唯讀 metadata 形狀及明確的原事件關聯、同交易提交證據，
本類逐項比對名額、候選、排班、隊伍、隊員及服事歷史表 的主鍵、主名稱、擁有權、稽核、欄位契約、RowVersion 與 Active alternate key，
並在原事件／Channel 關聯或名額、收據、outbox 原子交易證據缺少時回傳穩定缺項。
使用邊界與維護：這是離線守門模型，不連 D365、不建立或修改資料，也不代表交易外掛或伺服器端權威已驗證。
只有能由核准的實際讀回及交易驗收證明的能力，呼叫端才可將對應旗標設為 true。未經驗證不得用分步讀寫替代。
資源與驗證：輸入由呼叫端持有且只在單次比較期間讀取，本檔不保存連線、身分、租約、快取或背景工作。
合成測試以目前 phase 11 形狀注入缺項，確認不完整交易能力必須 fail closed。
*/
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.Xrm.Sdk.Metadata;

namespace SpeechMessageProducts.GoodShepherd2.Web.Service;

/// <summary>唯讀 D365 實體形狀，包含資料擁有與稽核契約、欄位、alternate key 及樂觀並行能力。</summary>
/// <param name="LogicalName">已發布實體邏輯名稱。</param>
/// <param name="PrimaryIdAttribute">已發布實體正式主鍵名稱。</param>
/// <param name="PrimaryNameAttribute">已發布實體主名稱欄位名稱。</param>
/// <param name="OwnershipType">已發布實體資料擁有權類型。</param>
/// <param name="IsAuditEnabled">實體稽核是否啟用。</param>
/// <param name="Attributes">欄位名稱與完整候選 metadata 契約。</param>
/// <param name="Keys">已發布 alternate key 及其欄序、狀態。</param>
/// <param name="SupportsOptimisticConcurrency">已讀回的 RowVersion 條件更新能力。</param>
internal sealed record D365ServiceEntityShape(string LogicalName,
    string? PrimaryIdAttribute, string? PrimaryNameAttribute, OwnershipTypes? OwnershipType, bool? IsAuditEnabled,
    IReadOnlyDictionary<string, D365ServiceAttributeShape> Attributes, IReadOnlyList<D365ServiceKeyShape> Keys,
    bool SupportsOptimisticConcurrency);

/// <summary>已發布 D365 欄位可驗證屬性的不可變摘要，不保留 SDK metadata 物件。</summary>
/// <param name="TypeName">穩定 SDK 型別名稱。</param>
/// <param name="MaxLength">字串最大長度，非字串為 null。</param>
/// <param name="RequiredLevel">欄位必填層級。</param>
/// <param name="Targets">Lookup 的目標實體名稱。</param>
/// <param name="DateTimeBehavior">DateTime 的平台行為名稱。</param>
/// <param name="DateTimeFormat">DateTime 的平台格式名稱。</param>
/// <param name="Options">Choice 可用整數值的排序快照。</param>
/// <param name="Minimum">Whole Number 最小值。</param>
/// <param name="Maximum">Whole Number 最大值。</param>
/// <param name="IsAuditEnabled">欄位稽核是否啟用。</param>
internal sealed record D365ServiceAttributeShape(string TypeName, int? MaxLength,
    AttributeRequiredLevel? RequiredLevel, IReadOnlyList<string> Targets, string? DateTimeBehavior,
    string? DateTimeFormat, IReadOnlyList<int> Options, int? Minimum, int? Maximum, bool? IsAuditEnabled);

/// <summary>唯讀 alternate key 形狀，保留欄序與索引啟用狀態。</summary>
/// <param name="LogicalName">alternate key 邏輯名稱。</param>
/// <param name="Attributes">鍵欄位的 metadata 順序。</param>
/// <param name="IsActive">已發布索引是否為 Active。</param>
internal sealed record D365ServiceKeyShape(string LogicalName, IReadOnlyList<string> Attributes, bool IsActive);

/// <summary>G3-3 正式資料端所需結構及原子交易證據的離線 fail-closed 比較器。</summary>
internal static class D365ServiceTransactionCapability
{
    private static readonly IReadOnlyDictionary<string, D365ServiceAttributeShape> SlotAttributes =
        new Dictionary<string, D365ServiceAttributeShape>(StringComparer.Ordinal)
        {
            ["new_name"] = String(100, AttributeRequiredLevel.ApplicationRequired),
            ["new_tenantid"] = Lookup("account", AttributeRequiredLevel.ApplicationRequired),
            ["new_servicescheduleid"] = Lookup("new_serviceschedule", AttributeRequiredLevel.ApplicationRequired),
            ["new_serviceroleid"] = Lookup("new_servicerole", AttributeRequiredLevel.ApplicationRequired),
            ["new_seq"] = Field("Integer", AttributeRequiredLevel.ApplicationRequired),
            ["new_slotstatus"] = Choice(AttributeRequiredLevel.None, 100000000, 100000001, 100000002,
                100000003, 100000004, 100000005, 100000006),
            ["new_currentrank"] = Field("Integer", AttributeRequiredLevel.None),
            ["new_confirmedcontactid"] = Lookup("contact", AttributeRequiredLevel.None),
            ["new_confirmedon"] = DateTime("UserLocal", "DateAndTime", AttributeRequiredLevel.None)
        };

    private static readonly IReadOnlyDictionary<string, D365ServiceAttributeShape> CandidateAttributes =
        new Dictionary<string, D365ServiceAttributeShape>(StringComparer.Ordinal)
        {
            ["new_name"] = String(100, AttributeRequiredLevel.ApplicationRequired),
            ["new_tenantid"] = Lookup("account", AttributeRequiredLevel.ApplicationRequired),
            ["new_serviceslotid"] = Lookup("new_serviceslot", AttributeRequiredLevel.ApplicationRequired),
            ["new_rank"] = Field("Integer", AttributeRequiredLevel.ApplicationRequired, 1, 3),
            ["new_contactid"] = Lookup("contact", AttributeRequiredLevel.ApplicationRequired),
            ["new_invitedon"] = DateTime("UserLocal", "DateAndTime", AttributeRequiredLevel.None),
            ["new_repliedon"] = DateTime("UserLocal", "DateAndTime", AttributeRequiredLevel.None),
            ["new_reply"] = Choice(AttributeRequiredLevel.None, 100000000, 100000001, 100000002, 100000003, 100000004),
            ["new_declinereason"] = String(200, AttributeRequiredLevel.None),
            ["new_remindcount"] = Field("Integer", AttributeRequiredLevel.None, 0, 2),
            ["new_skipreason"] = String(200, AttributeRequiredLevel.None)
        };

    private static readonly D365ServiceKeyShape SlotKey = new("new_ak_serviceslot",
        Array.AsReadOnly(new[] { "new_seq", "new_serviceroleid", "new_servicescheduleid" }), true);
    private static readonly D365ServiceKeyShape CandidateKey = new("new_ak_slotcandidate",
        Array.AsReadOnly(new[] { "new_rank", "new_serviceslotid" }), true);

    private static D365ServiceAttributeShape Field(string type, AttributeRequiredLevel required,
        int? minimum = null, int? maximum = null) =>
        new(type, null, required, Array.Empty<string>(), null, null, Array.Empty<int>(), minimum, maximum, true);

    private static D365ServiceAttributeShape String(int maxLength, AttributeRequiredLevel required) =>
        new("String", maxLength, required, Array.Empty<string>(), null, null, Array.Empty<int>(), null, null, true);

    private static D365ServiceAttributeShape Lookup(string target, AttributeRequiredLevel required) =>
        new("Lookup", null, required, Array.AsReadOnly(new[] { target }), null, null, Array.Empty<int>(), null, null, true);

    private static D365ServiceAttributeShape DateTime(string behavior, string format, AttributeRequiredLevel required) =>
        new("DateTime", null, required, Array.Empty<string>(), behavior, format, Array.Empty<int>(), null, null, true);

    private static D365ServiceAttributeShape Choice(AttributeRequiredLevel required, params int[] options) =>
        new("Picklist", null, required, Array.Empty<string>(), null, null,
            Array.AsReadOnly(options.OrderBy(value => value).ToArray()), null, null, true);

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

    /// <summary>只驗證草稿交易所用六表。獨立保留原邀請端的關聯及派送權威門檻。</summary>
    internal static IReadOnlyList<string> DraftBlockers(IReadOnlyDictionary<string, D365ServiceEntityShape> published)
    {
        const AttributeRequiredLevel required = AttributeRequiredLevel.ApplicationRequired;
        const AttributeRequiredLevel optional = AttributeRequiredLevel.None;
        var missing = new List<string>();
        CheckEntity("new_serviceslot", SlotAttributes, SlotKey, published, missing);
        CheckEntity("new_slotcandidate", CandidateAttributes, CandidateKey, published, missing);
        var date = DateTime("DateOnly", "DateOnly", required);
        Check("new_serviceteam", ["new_code", "new_tenantid"], ("new_code", String(50, required)));
        Check("new_serviceteammember", ["new_contactid", "new_serviceteamid"],
            ("new_contactid", Lookup("contact", required)), ("new_serviceteamid", Lookup("new_serviceteam", required)));
        Check("new_serviceschedule", ["new_servicedate", "new_session", "new_tenantid"],
            ("new_servicedate", date), ("new_session", String(50, required)),
            ("new_schedulestatus", Choice(optional, 100000000, 100000001)));
        Check("new_servicehistory", ["new_contactid", "new_servicedate", "new_serviceroleid", "new_tenantid"],
            ("new_contactid", Lookup("contact", required)), ("new_servicedate", date),
            ("new_serviceroleid", Lookup("new_servicerole", required)), ("new_completed", Choice(optional, 100000000, 100000001)));
        return missing.AsReadOnly();

        void Check(string table, string[] key, params (string Name, D365ServiceAttributeShape Field)[] fields)
        {
            var attributes = fields.ToDictionary(item => item.Name, item => item.Field, StringComparer.Ordinal);
            attributes.Add("new_name", String(100, required));
            attributes.Add("new_tenantid", Lookup("account", required));
            CheckEntity(table, attributes, new D365ServiceKeyShape("new_ak_" + table[4..], key, true), published, missing);
        }
    }

    /// <summary>驗證單表已發布欄位型別、RowVersion 能力及原欄序 Active 鍵。</summary>
    private static void CheckEntity(string logicalName, IReadOnlyDictionary<string, D365ServiceAttributeShape> requiredAttributes,
        D365ServiceKeyShape requiredKey, IReadOnlyDictionary<string, D365ServiceEntityShape> published,
        List<string> missing)
    {
        if (!published.TryGetValue(logicalName, out var entity) || entity.LogicalName != logicalName)
        {
            missing.Add($"{logicalName}:entity");
            return;
        }

        var expectedPrimaryId = $"{logicalName}id";
        if (!string.Equals(entity.PrimaryIdAttribute, expectedPrimaryId, StringComparison.Ordinal))
            missing.Add($"{logicalName}:primary-id");
        if (!string.Equals(entity.PrimaryNameAttribute, "new_name", StringComparison.Ordinal))
            missing.Add($"{logicalName}:primary-name");
        if (entity.OwnershipType != OwnershipTypes.UserOwned)
            missing.Add($"{logicalName}:ownership");
        if (entity.IsAuditEnabled != true)
            missing.Add($"{logicalName}:audit");

        foreach (var required in requiredAttributes)
        {
            if (!entity.Attributes.TryGetValue(required.Key, out var actual))
                missing.Add($"{logicalName}.{required.Key}:attribute");
            else
                CheckAttribute(logicalName, required.Key, actual, required.Value, missing);
        }

        if (!entity.SupportsOptimisticConcurrency)
            missing.Add($"{logicalName}:rowversion");

        var matchingKeys = entity.Keys.Where(candidate => candidate.LogicalName == requiredKey.LogicalName).Take(2).ToArray();
        if (matchingKeys.Length != 1)
        {
            missing.Add($"{logicalName}.{requiredKey.LogicalName}:key");
            return;
        }

        var key = matchingKeys[0];
        if (!key.Attributes.SequenceEqual(requiredKey.Attributes, StringComparer.Ordinal))
            missing.Add($"{logicalName}.{requiredKey.LogicalName}:key-attributes");
        if (!key.IsActive)
            missing.Add($"{logicalName}.{requiredKey.LogicalName}:key-not-active");
    }

    /// <summary>比對欄型、長度、必填層級、Lookup 目標、日期格式、Choice 值及欄位稽核。</summary>
    private static void CheckAttribute(string entity, string name, D365ServiceAttributeShape actual,
        D365ServiceAttributeShape expected, List<string> missing)
    {
        if (!string.Equals(actual.TypeName, expected.TypeName, StringComparison.Ordinal))
            missing.Add($"{entity}.{name}:type:{expected.TypeName}");
        if (actual.MaxLength != expected.MaxLength)
            missing.Add($"{entity}.{name}:max-length:{expected.MaxLength?.ToString(CultureInfo.InvariantCulture) ?? "none"}");
        if (actual.RequiredLevel != expected.RequiredLevel)
            missing.Add($"{entity}.{name}:required:{expected.RequiredLevel}");
        if (!actual.Targets.SequenceEqual(expected.Targets, StringComparer.Ordinal))
            missing.Add($"{entity}.{name}:lookup-target");
        if (!string.Equals(actual.DateTimeBehavior, expected.DateTimeBehavior, StringComparison.Ordinal) ||
            !string.Equals(actual.DateTimeFormat, expected.DateTimeFormat, StringComparison.Ordinal))
            missing.Add($"{entity}.{name}:datetime-format");
        if (!actual.Options.SequenceEqual(expected.Options))
            missing.Add($"{entity}.{name}:choice-options");
        // 未設限的整數在 SDK 可能帶平台預設上下界，僅要求足以保存實際順位或序號。
        if (expected.TypeName == "Integer" && expected.Minimum is null && expected.Maximum is null
            ? actual.Minimum is > 1 || actual.Maximum < (name == "new_currentrank" ? 3 : 1)
            : actual.Minimum != expected.Minimum || actual.Maximum != expected.Maximum)
            missing.Add($"{entity}.{name}:range");
        if (actual.IsAuditEnabled != true)
            missing.Add($"{entity}.{name}:audit");
    }
}
