/*
檔案整體說明
目的與定位：G2-4 生日與紀念日祝福的唯讀 D365 能力檢查，供資料 adapter 與 Host 判斷來源是否具備安全前置。
主要功能與流程：只允許固定 goodshepherd20 組織，借用一個 Dataverse lease 驗 WhoAmI，再以
RetrieveAsIfPublished=false 讀取 Contact、new_greetinglog 與 CR-B-016 候選日額度表 metadata。精確檢查 Contact 日期與三態偏好欄、
年度意圖欄型、String(36) 原送出鍵、String(19) D19 政策版次、日額度教會欄稽核、UserOwned／Audit／RowVersion、欄型及 Active 唯一鍵，回傳不含 SDK 物件的固定阻斷清單。
使用邊界與維護：本檔只讀結構，不讀或寫資料列、不送 LINE、不排 F4，也不證明角色、適用同意、教會政策、
有效 Channel 綁定、偏好 ACL、正式卡片或前一年已接受卡權威。這些必要權威目前明確維持未就緒，呼叫端不得
因 schema 通過而啟用功能。租約由共用 helper 在同步 SDK 返回後 fault／Dispose；本檔不保存身份、連線、快取或背景工作。
合成 SDK 測試只驗固定組織、已發布 metadata 與零寫入，不代表 D365 實機讀回或 F4／F5 驗收。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Greeting;

/// <summary>G2-4 只讀 schema 與權威完整度閘門，不暴露資料列寫入操作。</summary>
internal static class D365GreetingSchemaCapability
{
    /// <summary>核定 goodshepherd20 測試組織的固定 OrganizationId。</summary>
    internal static readonly Guid GoodsShepherd20Organization = Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916");

    private static readonly string[] AnnualKey = ["new_contactid", "new_eventtype", "new_tenantid", "new_year"];
    private static readonly string[] DeliveryOperationKey = ["new_deliveryoperationid"];
    private static readonly string[] DailyCapKey = ["new_localdate", "new_tenantid"];
    private static readonly string[] MissingAuthorities =
    [
        "Contact.new_gs2blessingenabled 的有效 ACL 與同事件稽核尚未證明",
        "教會發送時間與生日／紀念日政策權威尚未提供",
        "適用同意權威尚未提供",
        "有效角色與同 Channel 綁定權威尚未提供",
        "正式卡片清冊與前一年已接受卡權威尚未提供",
        "原子每日額度、F5 原 claim 與未知結果對帳權威尚未提供"
    ];

    /// <summary>只在固定部署組織讀取已發布 Contact 與祝福年度紀錄 metadata。</summary>
    /// <param name="manager">Host 擁有的固定產品 Dataverse manager，本方法只借用及歸還 lease。</param>
    /// <param name="expectedOrganizationId">部署預期組織，必須是 goodshepherd20。</param>
    /// <param name="cancellationToken">呼叫端取消；同步 SDK 返回及 lease 歸還後傳遞。</param>
    /// <returns>完整欄鍵檢查與尚缺權威來源的固定清單；metadata 通過本身不會令 CanOperate 為 true。</returns>
    internal static GreetingSchemaReadiness Read(IDataverseConnectionManager manager,
        Guid expectedOrganizationId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(manager);
        if (expectedOrganizationId != GoodsShepherd20Organization)
            throw new InvalidOperationException("祝福 schema gate 僅允許固定 goodshepherd20 組織。");

        return GoodShepherd2SchedulingCrmLease.Execute(manager, GoodsShepherd20Organization,
            ReadPublishedMetadata, cancellationToken);
    }

    /// <summary>於單一 WhoAmI 已驗證租約讀取兩組結構，並將外部授權前置保持為明確阻斷。</summary>
    private static GreetingSchemaReadiness ReadPublishedMetadata(IOrganizationService service)
    {
        var contactBlockers = new List<string>();
        var annualLogBlockers = new List<string>();
        var dailyCapBlockers = new List<string>();
        var contact = ReadPublished(service, "contact", contactBlockers);
        var log = ReadPublished(service, "new_greetinglog", annualLogBlockers);
        var dailyCap = ReadPublished(service, "new_greetingdailycap", dailyCapBlockers);
        if (contact is not null)
            ValidateContact(contact, contactBlockers);
        if (log is not null)
            ValidateAnnualLog(log, annualLogBlockers);
        if (dailyCap is not null)
            ValidateDailyCap(dailyCap, dailyCapBlockers);
        var blockers = contactBlockers.Concat(annualLogBlockers).Concat(dailyCapBlockers)
            .Concat(MissingAuthorities).ToArray();
        return new GreetingSchemaReadiness(contactBlockers.Count == 0, annualLogBlockers.Count == 0,
            false, Array.AsReadOnly(blockers)) { DailyCapSchemaReady = dailyCapBlockers.Count == 0 };
    }

    /// <summary>拒絕非已發布、空值或回應實體錯置的 metadata。</summary>
    private static EntityMetadata? ReadPublished(IOrganizationService service, string logicalName,
        List<string> blockers)
    {
        var response = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = logicalName,
            EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
            RetrieveAsIfPublished = false
        }) as RetrieveEntityResponse;
        if (response?.EntityMetadata is not { } metadata || metadata.LogicalName != logicalName)
        {
            blockers.Add($"{logicalName} 已發布 metadata 缺失或回應實體錯誤");
            return null;
        }
        return metadata;
    }

    /// <summary>核對 Contact 主鍵、日期欄及候選三態偏好 Choice 的型別與選項值。</summary>
    private static void ValidateContact(EntityMetadata metadata, List<string> blockers)
    {
        ValidatePrimaryAndConcurrency(metadata, "contact", "contactid", blockers);
        if (Field(metadata, "parentcustomerid") is not LookupAttributeMetadata { Targets: { Length: > 0 } targets } ||
            !targets.Contains("account", StringComparer.Ordinal))
            blockers.Add("contact.parentcustomerid 缺少 Account Lookup target");
        RequireDateOnly(metadata, "birthdate", "contact", blockers);
        RequireDateOnly(metadata, "anniversary", "contact", blockers);

        var preference = Field(metadata, "new_gs2blessingenabled") as PicklistAttributeMetadata;
        var preferenceValues = preference?.OptionSet?.Options?.Select(option => option.Value).ToArray();
        var validPreference = preference?.OptionSet?.IsGlobal == false && preference.IsAuditEnabled?.Value == true &&
            preferenceValues is { Length: 2 } values && values[0] == 100000000 && values[1] == 100000001;
        if (!validPreference)
            blockers.Add("contact.new_gs2blessingenabled 局部三態偏好欄或選項值未發布");
    }

    /// <summary>核對已發布年度祝福表的主鍵、Owner、Audit、並行能力及四欄 Active key。</summary>
    private static void ValidateAnnualLog(EntityMetadata metadata, List<string> blockers)
    {
        ValidatePrimaryAndConcurrency(metadata, "new_greetinglog", "new_greetinglogid", blockers);
        if (metadata.OwnershipType != OwnershipTypes.UserOwned || metadata.IsAuditEnabled?.Value != true)
            blockers.Add("new_greetinglog 必須是 UserOwned 並啟用 Audit");

        RequireString(metadata, "new_name", 100, blockers);
        RequireLookup(metadata, "new_tenantid", "account", blockers);
        RequireLookup(metadata, "new_contactid", "contact", blockers);
        RequireString(metadata, "new_cardcode", 50, blockers);
        RequireInteger(metadata, "new_year", blockers);
        RequirePicklist(metadata, "new_eventtype", [100000000, 100000001, 100000002], blockers);
        RequirePicklist(metadata, "new_result", [100000000, 100000001, 100000002], blockers);
        RequireString(metadata, "new_deliveryoperationid", 36, blockers);
        RequireString(metadata, "new_policyversion", 19, blockers);
        RequireDateOnly(metadata, "new_localdate", "new_greetinglog", blockers);
        RequirePicklist(metadata, "new_deliverystate",
            [100000000, 100000001, 100000002, 100000003, 100000004], blockers);
        RequireApplicationRequired(metadata, "new_deliveryoperationid", "new_greetinglog", blockers);
        RequireApplicationRequired(metadata, "new_localdate", "new_greetinglog", blockers);
        RequireApplicationRequired(metadata, "new_deliverystate", "new_greetinglog", blockers);
        RequireApplicationRequired(metadata, "new_policyversion", "new_greetinglog", blockers);
        if (!HasActiveKey(metadata, "new_ak_greetinglog_deliveryoperation", DeliveryOperationKey))
            blockers.Add("new_greetinglog.new_ak_greetinglog_deliveryoperation 欄序或 Active 狀態不符");
        if (Field(metadata, "new_senton") is not DateTimeAttributeMetadata
            { Format: DateTimeFormat.DateAndTime, DateTimeBehavior.Value: "UserLocal" })
            blockers.Add("new_greetinglog.new_senton 必須是 UserLocal DateAndTime");

        var keys = metadata.Keys?.Where(key => key?.LogicalName == "new_ak_greetinglog").Take(2).ToArray();
        if (keys is not [{ EntityKeyIndexStatus: EntityKeyIndexStatus.Active, KeyAttributes: { } fields }] ||
            !fields.SequenceEqual(AnnualKey, StringComparer.Ordinal))
            blockers.Add("new_greetinglog.new_ak_greetinglog 欄序或 Active 狀態不符");
    }

    /// <summary>核對 CR-B-016 的同教會台北曆日日額度帳本，缺少或漂移時不得嘗試任何資料列交易。</summary>
    private static void ValidateDailyCap(EntityMetadata metadata, List<string> blockers)
    {
        ValidatePrimaryAndConcurrency(metadata, "new_greetingdailycap", "new_greetingdailycapid", blockers);
        if (metadata.OwnershipType != OwnershipTypes.UserOwned || metadata.IsAuditEnabled?.Value != true)
            blockers.Add("new_greetingdailycap 必須是 UserOwned 並啟用 Audit");

        RequireDailyCapString(metadata, "new_name", 100, blockers);
        RequireDailyCapLookup(metadata, "new_tenantid", "account", blockers);
        if (Field(metadata, "new_localdate") is not DateTimeAttributeMetadata
            { Format: DateTimeFormat.DateOnly, DateTimeBehavior.Value: "UserLocal" })
            blockers.Add("new_greetingdailycap.new_localdate 必須是 UserLocal DateOnly");
        RequireIntegerField(metadata, "new_reservedcount", blockers);
        RequireIntegerField(metadata, "new_acceptedcount", blockers);
        RequireIntegerField(metadata, "new_maximumcount", blockers);
        RequireDailyCapString(metadata, "new_policyversion", 19, blockers);
        foreach (var requiredField in new[]
        {
            "new_name", "new_tenantid", "new_localdate", "new_reservedcount", "new_acceptedcount", "new_policyversion"
        })
            RequireApplicationRequired(metadata, requiredField, "new_greetingdailycap", blockers);
        if (Field(metadata, "new_maximumcount")?.RequiredLevel?.Value != AttributeRequiredLevel.None)
            blockers.Add("new_greetingdailycap.new_maximumcount 必須是選填 Integer");
        if (!HasActiveKey(metadata, "new_ak_greetingdailycap", DailyCapKey))
            blockers.Add("new_greetingdailycap.new_ak_greetingdailycap 欄序或 Active 狀態不符");
    }

    /// <summary>共同核對正式主鍵、BigInt versionnumber 與 SDK RowVersion 條件更新能力。</summary>
    private static void ValidatePrimaryAndConcurrency(EntityMetadata metadata, string table, string primaryId,
        List<string> blockers)
    {
        if (metadata.PrimaryIdAttribute != primaryId || Field(metadata, primaryId)?.AttributeType != AttributeTypeCode.Uniqueidentifier)
            blockers.Add($"{table} 正式主鍵 {primaryId} 缺失或型別不符");
        if (Field(metadata, "versionnumber") is not BigIntAttributeMetadata)
            blockers.Add($"{table} 缺少 BigInt versionnumber");
        if (metadata.IsOptimisticConcurrencyEnabled != true)
            blockers.Add($"{table} 未啟用樂觀並行");
    }

    /// <summary>接受明確列出的 UserLocal DateOnly 欄位，不推測 UTC 或工作站時區。</summary>
    private static void RequireDateOnly(EntityMetadata metadata, string field, string table, List<string> blockers)
    {
        if (Field(metadata, field) is not DateTimeAttributeMetadata
            { Format: DateTimeFormat.DateOnly, DateTimeBehavior.Value: "UserLocal" })
            blockers.Add($"{table}.{field} 必須是 UserLocal DateOnly");
    }

    /// <summary>要求 exact string 長度，欄位同名但型別或長度不同時拒絕。</summary>
    private static void RequireString(EntityMetadata metadata, string field, int length, List<string> blockers)
    {
        if (Field(metadata, field) is not StringAttributeMetadata { MaxLength: var actual } || actual != length)
            blockers.Add($"new_greetinglog.{field} String 長度不符");
    }

    /// <summary>要求單一 exact Lookup target，避免多型或其他實體 Lookup 被當成教會／會友欄位。</summary>
    private static void RequireLookup(EntityMetadata metadata, string field, string target, List<string> blockers)
    {
        if (Field(metadata, field) is not LookupAttributeMetadata { Targets: { Length: 1 } targets } ||
            targets[0] != target)
            blockers.Add($"new_greetinglog.{field} Lookup target 不符");
    }

    /// <summary>只接受指定選項集合與次序，缺漏或新增未知值均拒絕操作。</summary>
    private static void RequirePicklist(EntityMetadata metadata, string field, int[] values, List<string> blockers)
    {
        var actual = (Field(metadata, field) as PicklistAttributeMetadata)?.OptionSet?.Options?
            .Select(option => option.Value).ToArray();
        if (actual is null || actual.Length != values.Length ||
            !actual.Where(value => value.HasValue).Select(value => value.GetValueOrDefault()).SequenceEqual(values))
            blockers.Add($"new_greetinglog.{field} Choice 值不符");
    }

    /// <summary>要求 Int32 年份欄，拒絕字串或寬度不同的儲存欄。</summary>
    private static void RequireInteger(EntityMetadata metadata, string field, List<string> blockers)
    {
        if (Field(metadata, field) is not IntegerAttributeMetadata)
            blockers.Add($"new_greetinglog.{field} 必須是 Integer");
    }

    /// <summary>要求唯一且精確的日額度欄型；重複或缺欄皆拒絕而不作寬鬆轉型。</summary>
    private static void RequireIntegerField(EntityMetadata metadata, string field, List<string> blockers)
    {
        if (Field(metadata, field) is not IntegerAttributeMetadata)
            blockers.Add($"new_greetingdailycap.{field} 必須是 Integer");
    }

    /// <summary>依 CR-B-016 候選拒絕欄位必填程度漂移，避免以欄型相同推定資料契約相同。</summary>
    private static void RequireApplicationRequired(EntityMetadata metadata, string field, string table,
        List<string> blockers)
    {
        if (Field(metadata, field)?.RequiredLevel?.Value != AttributeRequiredLevel.ApplicationRequired)
            blockers.Add($"{table}.{field} 必須是 ApplicationRequired");
    }

    /// <summary>核對日額度指定欄的單一字串定義與精確長度。</summary>
    private static void RequireDailyCapString(EntityMetadata metadata, string field, int length,
        List<string> blockers)
    {
        var matches = metadata.Attributes?.Where(attribute => attribute.LogicalName == field).Take(2).ToArray();
        if (matches is not [StringAttributeMetadata { MaxLength: var actual }] || actual != length)
            blockers.Add($"new_greetingdailycap.{field} 必須是 String({length})");
    }

    /// <summary>核對日額度教會 Lookup 唯一指向 Account，實體層稽核無法代替欄位稽核。</summary>
    private static void RequireDailyCapLookup(EntityMetadata metadata, string field, string target,
        List<string> blockers)
    {
        var matches = metadata.Attributes?.Where(attribute => attribute.LogicalName == field).Take(2).ToArray();
        if (matches is not [LookupAttributeMetadata { Targets: { Length: 1 } targets }] || targets[0] != target)
            blockers.Add($"new_greetingdailycap.{field} 必須是 Lookup({target})");
        else if (matches[0].IsAuditEnabled?.Value != true)
            blockers.Add($"new_greetingdailycap.{field} 必須啟用 Audit");
    }

    /// <summary>缺欄、欄名重複或 metadata collection 無效均回 null 交由呼叫端 fail closed。</summary>
    private static AttributeMetadata? Field(EntityMetadata metadata, string logicalName)
    {
        var fields = metadata.Attributes?.Where(attribute => attribute?.LogicalName == logicalName).Take(2).ToArray();
        return fields is [var field] ? field : null;
    }

    /// <summary>鍵名稱、唯一欄位集合、欄序及 Published Active 狀態皆須與候選完全一致。</summary>
    private static bool HasActiveKey(EntityMetadata metadata, string name, string[] fields)
    {
        var matches = metadata.Keys?.Where(key => key?.LogicalName == name).Take(2).ToArray();
        return matches is [{ EntityKeyIndexStatus: EntityKeyIndexStatus.Active, KeyAttributes: { } actual }] &&
            actual.SequenceEqual(fields, StringComparer.Ordinal) &&
            actual.Distinct(StringComparer.Ordinal).Count() == actual.Length;
    }
}

/// <summary>G2-4 的純值 read-only 能力結果；結構通過與正式祝福權威就緒分開表示。</summary>
/// <param name="ContactSchemaReady">Contact 主鍵、日期與偏好欄 metadata 全部符合。</param>
/// <param name="AnnualLogSchemaReady">年度祝福表欄型、Owner、Audit、RowVersion 與 Active key 符合。</param>
/// <param name="CanOperate">只有結構及所有資料／授權／派送權威齊備才可為 true；本 gate 不持有那些權威。</param>
/// <param name="Blockers">固定阻斷原因，不含 D365 row、身份或個人欄值。</param>
internal sealed record GreetingSchemaReadiness(bool ContactSchemaReady, bool AnnualLogSchemaReady,
    bool CanOperate, IReadOnlyList<string> Blockers)
{
    /// <summary>CR-B-016 日額度表欄鍵符合暫定候選；不代表同交易 owner 或權限已就緒。</summary>
    internal bool DailyCapSchemaReady { get; init; }
}
