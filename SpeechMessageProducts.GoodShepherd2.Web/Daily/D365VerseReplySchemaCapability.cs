/*
檔案整體說明
目的與定位：G2-1 暫定經文歷史與原事件收據結構的唯讀能力守門。
主要功能與流程：只對固定 goodshepherd20 借用短期 SDK 租約，驗 WhoAmI 後以 RetrieveAsIfPublished=false
讀兩個候選實體，精確核對 Primary ID／Name、欄位 RequiredLevel、欄型、長度、Lookup target、父列刪除策略、
父列合併策略、Audit、Owner、Concurrency、Active key 欄序及 NoVerseAvailable 選項值，最後回傳不含 SDK 物件的能力純值。
使用邊界與維護：本檔絕不建立或修改結構及資料。欄鍵為 CR-B-011 暫定草案，任何未知、缺欄或不符都回報
未就緒；呼叫端只有明確 IsReady 才可繼續。租約由共用 helper 在同步讀取完成後 fault／Dispose，沒有快取、
背景工作或資源所有權轉移。合成 SDK 測試不代表 D365 已發布讀回，收據保存期限未核定前清理仍停用。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Daily;

/// <summary>以只讀已發布 metadata 判定暫定 G2-1 兩表是否完全具備原子歷史／收據交易條件。</summary>
internal static class D365VerseReplySchemaCapability
{
    /// <summary>核定測試組織 goodshepherd20 的固定 Dataverse OrganizationId。</summary>
    internal static readonly Guid GoodsShepherd20Organization = Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916");

    private static readonly string[] HistoryKeyAttributes = ["new_tenantid", "new_contactid"];
    private static readonly string[] ReceiptKeyAttributes = ["new_operationid"];

    /// <summary>只在 goodshepherd20 以 WhoAmI 驗證同一租約讀取兩表正式 metadata。</summary>
    /// <param name="manager">Host 擁有的固定產品連線 manager，只借用及歸還 lease。</param>
    /// <param name="expectedOrganizationId">部署預期組織，必須等於 goodshepherd20。</param>
    /// <param name="cancellationToken">呼叫端取消；同步 metadata SDK 返回後再傳遞。</param>
    /// <returns>固定原因阻斷清單；只有所有暫定結構完全符合時 IsReady 為 true。</returns>
    internal static VerseReplySchemaReadiness Read(IDataverseConnectionManager manager,
        Guid expectedOrganizationId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(manager);
        if (expectedOrganizationId != GoodsShepherd20Organization)
            throw new InvalidOperationException("經文回覆 schema gate 僅允許固定 goodshepherd20 組織。");
        return GoodShepherd2SchedulingCrmLease.Execute(manager, expectedOrganizationId, ReadMetadata, cancellationToken);
    }

    /// <summary>在一個 WhoAmI 已驗證的租約內讀取候選兩表及父關聯，不觸及任何資料列。</summary>
    private static VerseReplySchemaReadiness ReadMetadata(IOrganizationService service)
    {
        var blockers = new List<string>();
        var history = ReadPublished(service, "new_gs2versehistory",
            EntityFilters.Entity | EntityFilters.Attributes, blockers);
        var receipt = ReadPublished(service, "new_gs2versereceipt",
            EntityFilters.Entity | EntityFilters.Attributes, blockers);
        if (history is not null)
        {
            ValidateEntity(history, "new_gs2versehistory", "new_gs2versehistoryid", "new_name",
                "new_ak_gs2versehistory_contact", HistoryKeyAttributes, blockers);
            ValidateHistoryFields(history, blockers);
        }
        if (receipt is not null)
        {
            ValidateEntity(receipt, "new_gs2versereceipt", "new_gs2versereceiptid", "new_name",
                "new_ak_gs2versereceipt_operation", ReceiptKeyAttributes, blockers);
            ValidateReceiptFields(receipt, blockers);
        }
        if (history is not null || receipt is not null)
        {
            var account = ReadPublished(service, "account", EntityFilters.Entity | EntityFilters.Relationships, blockers);
            var contact = ReadPublished(service, "contact", EntityFilters.Entity | EntityFilters.Relationships, blockers);
            if (account is not null)
            {
                if (history is not null)
                    RequireDeleteRestrictMergeCascade(account, "new_gs2versehistory", "new_tenantid", blockers);
                if (receipt is not null)
                    RequireDeleteRestrictMergeCascade(account, "new_gs2versereceipt", "new_tenantid", blockers);
            }
            if (contact is not null)
            {
                if (history is not null)
                    RequireDeleteRestrictMergeCascade(contact, "new_gs2versehistory", "new_contactid", blockers);
                if (receipt is not null)
                    RequireDeleteRestrictMergeCascade(contact, "new_gs2versereceipt", "new_contactid", blockers);
            }
        }
        return new VerseReplySchemaReadiness(blockers.Count == 0, blockers.AsReadOnly());
    }

    /// <summary>取得指定實體已發布 metadata，錯誤回應只累計固定阻斷原因。</summary>
    private static EntityMetadata? ReadPublished(IOrganizationService service, string logicalName,
        EntityFilters entityFilters, List<string> blockers)
    {
        var response = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = logicalName,
            EntityFilters = entityFilters,
            RetrieveAsIfPublished = false
        }) as RetrieveEntityResponse;
        if (response?.EntityMetadata is not { } metadata || metadata.LogicalName != logicalName)
        {
            blockers.Add($"{logicalName} 已發布 metadata 缺失或回應實體錯誤");
            return null;
        }
        return metadata;
    }

    /// <summary>精確驗證 UserOwned／Audit／Primary ID／版本欄及兩個暫定 Active key 的欄位順序。</summary>
    private static void ValidateEntity(EntityMetadata metadata, string table, string primaryId, string primaryName,
        string keyName, string[] keyAttributes, List<string> blockers)
    {
        if (metadata.PrimaryIdAttribute != primaryId ||
            metadata.Attributes?.Any(attribute =>
                attribute.LogicalName == primaryId && attribute is UniqueIdentifierAttributeMetadata) != true)
            blockers.Add($"{table} 正式主鍵缺失或型別不符");
        if (metadata.Attributes?.Any(attribute =>
                attribute.LogicalName == "versionnumber" && attribute is BigIntAttributeMetadata) != true)
            blockers.Add($"{table} 缺少 BigInt versionnumber");
        if (metadata.PrimaryNameAttribute != primaryName)
            blockers.Add($"{table} PrimaryNameAttribute 必須是 {primaryName}");
        if (metadata.IsOptimisticConcurrencyEnabled != true)
            blockers.Add($"{table} 未啟用樂觀並行");
        if (metadata.OwnershipType != OwnershipTypes.UserOwned || metadata.IsAuditEnabled?.Value != true)
            blockers.Add($"{table} Owner 或 Audit 與暫定契約不符");

        var keys = metadata.Keys?.Where(key => key?.LogicalName == keyName).Take(2).ToArray();
        if (keys is not [{ EntityKeyIndexStatus: EntityKeyIndexStatus.Active, KeyAttributes: { } attributes }] ||
            !attributes.SequenceEqual(keyAttributes, StringComparer.Ordinal))
            blockers.Add($"{table} 的 {keyName} 欄位順序或 Active 狀態不符");
    }

    /// <summary>檢查 Contact 歷史必要欄位的邏輯型別、長度及 Lookup target。</summary>
    private static void ValidateHistoryFields(EntityMetadata metadata, List<string> blockers)
    {
        RequireString(metadata, "new_name", 100, "new_gs2versehistory", blockers, required: true);
        RequireLookup(metadata, "new_tenantid", "account", "new_gs2versehistory", blockers, required: true);
        RequireLookup(metadata, "new_contactid", "contact", "new_gs2versehistory", blockers, required: true);
        if (Field(metadata, "new_recentverseids") is not MemoAttributeMetadata { MaxLength: 4000 } recentIds ||
            !IsRequired(recentIds))
            blockers.Add("new_gs2versehistory.new_recentverseids 必須為必填 Memo(4000)");
    }

    /// <summary>檢查事件收據、終態選項、可空經文 Lookup 及 UserLocal 日期欄位。</summary>
    private static void ValidateReceiptFields(EntityMetadata metadata, List<string> blockers)
    {
        RequireString(metadata, "new_name", 100, "new_gs2versereceipt", blockers, required: true);
        RequireString(metadata, "new_operationid", 36, "new_gs2versereceipt", blockers, required: true);
        RequireLookup(metadata, "new_tenantid", "account", "new_gs2versereceipt", blockers, required: true);
        RequireLookup(metadata, "new_contactid", "contact", "new_gs2versereceipt", blockers, required: true);
        RequireLookup(metadata, "new_channelid", "new_linechannel", "new_gs2versereceipt", blockers, required: true);
        RequireOptionalLookup(metadata, "new_verseid", "new_verse", "new_gs2versereceipt", blockers);
        var status = Field(metadata, "new_selectionstatus") as PicklistAttributeMetadata;
        var values = status?.OptionSet?.Options?.Select(option => option.Value).ToArray();
        if (values is not [100000000, 100000001] || status is null || !IsRequired(status))
            blockers.Add("new_gs2versereceipt.new_selectionstatus 選項值不符");
        if (Field(metadata, "new_selectedon") is not DateTimeAttributeMetadata
            { Format: DateTimeFormat.DateAndTime, DateTimeBehavior.Value: "UserLocal" } selectedOn ||
            !IsRequired(selectedOn))
            blockers.Add("new_gs2versereceipt.new_selectedon 必須為必填 UserLocal DateAndTime");
    }

    /// <summary>只接受固定 String 欄型、最大長度及核定的必填程度。</summary>
    private static void RequireString(EntityMetadata metadata, string field, int length, string table,
        List<string> blockers, bool required)
    {
        if (Field(metadata, field) is not StringAttributeMetadata { MaxLength: var actual } attribute ||
            actual != length || required && !IsRequired(attribute))
            blockers.Add($"{table}.{field} String 長度不符");
    }

    /// <summary>只接受單一且精確 target 的 Lookup 與核定必填程度。</summary>
    private static void RequireLookup(EntityMetadata metadata, string field, string target, string table,
        List<string> blockers, bool required)
    {
        if (Field(metadata, field) is not LookupAttributeMetadata { Targets: { Length: 1 } targets } ||
            targets[0] != target || required && !IsRequired(Field(metadata, field)))
            blockers.Add($"{table}.{field} Lookup target 不符");
    }

    /// <summary>確認終態允許 null 的 Lookup 確為選填，避免 NoVerseAvailable 無法保存。</summary>
    private static void RequireOptionalLookup(EntityMetadata metadata, string field, string target, string table,
        List<string> blockers)
    {
        var attribute = Field(metadata, field);
        if (attribute is not LookupAttributeMetadata { Targets: { Length: 1 } targets } || targets[0] != target ||
            attribute.RequiredLevel?.Value != AttributeRequiredLevel.None)
            blockers.Add($"{table}.{field} 必須為選填 Lookup({target})");
    }

    /// <summary>父實體讀回的唯一關聯須精確符合 Delete=Restrict 與 Merge=Cascade 的既有平台契約。</summary>
    private static void RequireDeleteRestrictMergeCascade(EntityMetadata parent, string childTable, string field,
        List<string> blockers)
    {
        var relationships = parent.OneToManyRelationships?.Where(relationship =>
            relationship?.ReferencingEntity == childTable && relationship.ReferencingAttribute == field)
            .Take(2).ToArray();
        if (relationships is not [{ CascadeConfiguration.Delete: CascadeType.Restrict,
                CascadeConfiguration.Merge: CascadeType.Cascade }])
            blockers.Add($"{childTable}.{field} 必須符合 Delete=Restrict、Merge=Cascade");
    }

    /// <summary>只接受明確必填或平台系統必填欄位；None、unknown 與缺失 RequiredLevel 均拒絕。</summary>
    private static bool IsRequired(AttributeMetadata? attribute) =>
        attribute?.RequiredLevel?.Value is AttributeRequiredLevel.ApplicationRequired or AttributeRequiredLevel.SystemRequired;

    /// <summary>取得同名唯一屬性；缺漏或重名均回 null 並由呼叫端 fail closed。</summary>
    private static AttributeMetadata? Field(EntityMetadata metadata, string logicalName)
    {
        var fields = metadata.Attributes?.Where(attribute => attribute?.LogicalName == logicalName).Take(2).ToArray();
        return fields is [var field] ? field : null;
    }
}
