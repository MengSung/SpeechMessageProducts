/*
檔案整體說明
目的與定位：G2-3 關懷 D365 介接的固定 goodshepherd20 結構能力守門，供後續資料來源與交易 adapter 在任何資料存取前呼叫。
主要功能與流程：以單次 Host 擁有的 Dataverse lease 驗 WhoAmI 組織，再以 RetrieveAsIfPublished=false 讀取
new_caretask 與 new_carelog。檢查正式主鍵、versionnumber、樂觀並行及 new_ak_caretask 欄鍵與 Active 狀態，
回傳有限純值能力結果。任何結構差異 fail closed；現行已發布契約的 new_carelog 沒有原操作唯一鍵，因此永遠回報
不可交易，直到資料契約增加可核對操作鍵與 Active alternate key。
使用邊界與維護：固定組織 GUID 及 GoodShepherd2 產品在本檔驗證，呼叫端不能以租戶或工作資料覆寫。SDK 同步讀取
在租約內完成，例外時標記 fault 並仍 Dispose，僅回純值，不保存 service、租約、使用者資料或跨次快取。
本檔絕不呼叫 Create／Update；後續正式 adapter 必須在 capability 成功且有經核定 CareLog 對帳鍵後另行實作，
並由 F4/HTTP Host 擁有租約逾時、取消、排空與告警。合成 SDK 測試只驗離線守門，不代表實機讀回。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Care;

/// <summary>Care 的唯讀 D365 capability gate。它不提供任何資料列讀寫介面。</summary>
internal static class D365CareSchemaCapability
{
    /// <summary>已核定測試組織 goodshepherd20 的固定 D365 OrganizationId。</summary>
    internal static readonly Guid GoodsShepherd20Organization = Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916");

    private static readonly string[] TaskKey = ["new_tenantid", "new_contactid", "new_reason", "new_triggerweek"];
    private static readonly string[] TaskFields =
    [
        "new_name", "new_tenantid", "new_contactid", "new_reason", "new_triggerweek", "new_assigneecontactid",
        "new_dueon", "new_taskstatus", "new_resultcode", "new_escalationlevel"
    ];
    private static readonly string[] CareLogFields =
    ["new_name", "new_tenantid", "new_caretaskid", "new_actorcontactid", "new_loggedon", "new_resultcode", "new_operationid"];
    private static readonly string[] CareLogOperationKey = ["new_tenantid", "new_operationid"];

    /// <summary>以固定部署組織取得一次 lease，在同一 service 驗 WhoAmI 並讀兩表 metadata。</summary>
    /// <param name="manager">Host 擁有的 Dataverse manager，本方法只借用及歸還 lease。</param>
    /// <param name="expectedOrganizationId">部署設定中的組織 ID，必須是 goodshepherd20。</param>
    /// <param name="cancellationToken">呼叫端取消；同步 SDK 返回前保留 lease，返回後才傳遞取消。</param>
    /// <returns>精簡結構狀態；只有交易安全能力完整且有原操作對帳鍵時才可交易。</returns>
    internal static CareSchemaReadiness Read(IDataverseConnectionManager manager, Guid expectedOrganizationId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(manager);
        if (expectedOrganizationId != GoodsShepherd20Organization)
            throw new InvalidOperationException("關懷介接的固定 goodshepherd20 組織身分不符。");

        return GoodShepherd2SchedulingCrmLease.Execute(manager, GoodsShepherd20Organization,
            ReadMetadata, cancellationToken);
    }

    /// <summary>只在已由本方法 WhoAmI 驗證的同一租約內讀取兩表 metadata。</summary>
    private static CareSchemaReadiness ReadMetadata(IOrganizationService service)
    {
        var blockers = new List<string>();
        var task = ReadPublished(service, "new_caretask");
        var log = ReadPublished(service, "new_carelog");
        ValidateTable(task, "new_caretask", "new_caretaskid", blockers);
        ValidateTable(log, "new_carelog", "new_carelogid", blockers);
        ValidateFields(task, "new_caretask", TaskFields, blockers);
        ValidateFields(log, "new_carelog", CareLogFields, blockers);
        if (!HasActiveKey(task, "new_ak_caretask", TaskKey))
            blockers.Add("new_caretask 的 new_ak_caretask 欄鍵或 Active 狀態不符");

        var operationId = log.Attributes?.SingleOrDefault(attribute => attribute.LogicalName == "new_operationid");
        if (operationId is not StringAttributeMetadata { MaxLength: 36 } ||
            !HasActiveKey(log, "new_ak_carelog_operation", CareLogOperationKey))
            blockers.Add("new_carelog 未發布可對帳的原操作唯一鍵");
        return new CareSchemaReadiness(blockers.Count == 0, blockers.AsReadOnly());
    }

    /// <summary>執行單表已發布 metadata 讀取，拒絕 null、錯型別或錯實體回應。</summary>
    private static EntityMetadata ReadPublished(IOrganizationService service, string logicalName)
    {
        var response = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = logicalName,
            EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
            RetrieveAsIfPublished = false
        }) as RetrieveEntityResponse;
        if (response?.EntityMetadata is not { } metadata || metadata.LogicalName != logicalName)
            throw new InvalidOperationException("關懷資料表的已發布 metadata 回應無效。");
        return metadata;
    }

    /// <summary>檢查正式主鍵、versionnumber 及 SDK 樂觀並行能力。</summary>
    private static void ValidateTable(EntityMetadata metadata, string table, string primaryId, List<string> blockers)
    {
        if (metadata.PrimaryIdAttribute != primaryId ||
            metadata.Attributes?.Any(attribute => attribute.LogicalName == primaryId && attribute is UniqueIdentifierAttributeMetadata) != true)
            blockers.Add($"{table} 正式主鍵 {primaryId} 缺失或型別不符");
        if (metadata.Attributes?.Any(attribute => attribute.LogicalName == "versionnumber" && attribute is BigIntAttributeMetadata) != true)
            blockers.Add($"{table} 缺少 BigInt versionnumber");
        if (metadata.IsOptimisticConcurrencyEnabled != true)
            blockers.Add($"{table} 未啟用樂觀並行");
    }

    /// <summary>拒絕已發布 metadata 缺少 phase 10 契約明列欄位的資料表。</summary>
    private static void ValidateFields(EntityMetadata metadata, string table, string[] required, List<string> blockers)
    {
        var fields = metadata.Attributes?.Select(attribute => attribute.LogicalName).ToHashSet(StringComparer.Ordinal);
        if (fields is null)
        {
            blockers.Add($"{table} 缺少欄位 metadata");
            return;
        }

        foreach (var field in required)
            if (!fields.Contains(field))
                blockers.Add($"{table} 缺少已發布欄位 {field}");
    }

    /// <summary>鍵名及欄位集合皆精確比對，並只接受平台確認完成的 Active 索引。</summary>
    private static bool HasActiveKey(EntityMetadata metadata, string name, string[] attributes)
    {
        var key = metadata.Keys?.SingleOrDefault(candidate => candidate.LogicalName == name);
        return key?.EntityKeyIndexStatus == EntityKeyIndexStatus.Active && key.KeyAttributes is { Length: > 0 } actual &&
            actual.Length == attributes.Length && attributes.All(attribute => actual.Contains(attribute, StringComparer.Ordinal));
    }
}

/// <summary>關懷資料表 capability 結果，不包含 SDK metadata 可變物件或任何連線資源。</summary>
/// <param name="CanTransact">只有所有已核定結構及重試對帳鍵就緒時才為 true。</param>
/// <param name="Blockers">有限且不含資料列／個資的固定阻斷原因。</param>
internal sealed record CareSchemaReadiness(bool CanTransact, IReadOnlyList<string> Blockers);
