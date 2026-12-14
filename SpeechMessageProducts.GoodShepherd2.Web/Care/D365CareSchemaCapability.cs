/*
檔案整體說明
派送層級的選項集合依 CR-B-015 逐碼核對，讀寫共用封閉映射，拒絕不明受眾。
目的與定位：G2-3 關懷 D365 介接的固定 goodshepherd20 結構守門，提供核心任務／結果、outbox 投遞及建立所需週快照的分層檢查，供資料來源與交易 adapter 在資料列存取前呼叫。
主要功能與流程：以單次 Host 擁有的 Dataverse lease 驗 WhoAmI 組織，再以 RetrieveAsIfPublished=false 讀取
new_caretask、new_carelog、new_caredeliveryoutbox、new_pastoralnode 與 G2-2 週快照。檢查正式主鍵、versionnumber、樂觀並行、
與交易入口共用的原小組 Lookup 及其 Restrict／NoCascade 關聯、兩個持久表的 Active 欄鍵與 outbox 欄位形狀，回傳有限純值候選結果。
任何對應路徑的結構差異 fail closed；核心讀寫不受不相關的投遞表阻塞，建立另需完整投遞與週快照、F4 另需 outbox readiness。`SchemaReady` 僅表示合成候選形狀相符，不表示交易、角色授權、F4 poller 或實機已就緒。
使用邊界與維護：固定組織 GUID 及 GoodShepherd2 產品在本檔驗證，呼叫端不能以租戶或工作資料覆寫。SDK 同步讀取
在租約內完成，例外時標記 fault 並仍 Dispose，僅回純值，不保存 service、租約、使用者資料或跨次快取。
本檔絕不呼叫 Create／Update；後續正式 adapter 必須在 capability 成功且有經核定 CareLog 對帳鍵後另行實作，
並由 F4/HTTP Host 擁有租約逾時、取消、排空與告警。合成 SDK 測試只驗離線候選守門，不代表實機讀回。
*/
using SpeechMessageProducts.GoodShepherd.Core.CareTasks;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Care;

/// <summary>CR-B-015 派送列與核心任務層級間的純值轉換，未知碼不得推定為任何接手角色。</summary>
internal static class CareDeliveryLevel
{
    /// <summary>交易建立與原事件對帳使用同一組已發布選項，任務本身的整數欄不經此轉換。</summary>
    internal static int Encode(CareEscalationLevel level) => level switch
    {
        CareEscalationLevel.Group => 100000000,
        CareEscalationLevel.Area => 100000001,
        CareEscalationLevel.Pastor => 100000002,
        _ => throw new InvalidOperationException("關懷派送層級無法編碼。")
    };

    /// <summary>只接受已發布的三個選項，防止誤用任務整數或增設的未知選項造成越權派送。</summary>
    internal static CareEscalationLevel Decode(int value) => value switch
    {
        100000000 => CareEscalationLevel.Group,
        100000001 => CareEscalationLevel.Area,
        100000002 => CareEscalationLevel.Pastor,
        _ => throw new InvalidOperationException("關懷派送層級選項不符。")
    };
}

/// <summary>Care 的唯讀 D365 候選結構 gate。通過只代表形狀相符，不提供資料列讀寫或 Host 啟用授權。</summary>
internal static class D365CareSchemaCapability
{
    /// <summary>已核定測試組織 goodshepherd20 的固定 D365 OrganizationId。</summary>
    internal static readonly Guid GoodsShepherd20Organization = Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916");

    private static readonly string[] TaskKey = ["new_contactid", "new_reason", "new_tenantid", "new_triggerweek"];
    private static readonly string[] TaskFields =
    [
        "new_name", "new_tenantid", "new_contactid", "new_reason", "new_triggerweek", "new_assigneecontactid",
        "new_dueon", "new_taskstatus", "new_resultcode", "new_escalationlevel"
    ];
    private static readonly string[] CareLogFields =
    ["new_name", "new_tenantid", "new_caretaskid", "new_actorcontactid", "new_loggedon", "new_resultcode", "new_operationid"];
    private static readonly string[] CareLogOperationKey = ["new_operationid", "new_tenantid"];
    private const string OutboxTable = "new_caredeliveryoutbox";
    private const string WeeklySnapshotTable = "new_gs2weeklysnapshot";
    private static readonly string[] OutboxKey = ["new_eventid", "new_tenantid"];

    /// <summary>以固定部署組織取得一次 lease，在同一 service 驗 WhoAmI 並讀 Care 與週快照 metadata。</summary>
    /// <param name="manager">Host 擁有的 Dataverse manager，本方法只借用及歸還 lease。</param>
    /// <param name="expectedOrganizationId">部署設定中的組織 ID，必須是 goodshepherd20。</param>
    /// <param name="cancellationToken">呼叫端取消；同步 SDK 返回前保留 lease，返回後才傳遞取消。</param>
    /// <returns>精簡結構狀態；SchemaReady 只確認候選結構，不等同交易或 F4 接線可用。</returns>
    internal static CareSchemaReadiness Read(IDataverseConnectionManager manager, Guid expectedOrganizationId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(manager);
        if (expectedOrganizationId != GoodsShepherd20Organization)
            throw new InvalidOperationException("關懷介接的固定 goodshepherd20 組織身分不符。");

        return GoodShepherd2SchedulingCrmLease.Execute(manager, GoodsShepherd20Organization,
            ReadMetadata, cancellationToken);
    }

    /// <summary>以固定 goodshepherd20 租約只驗證 CareTask／CareLog 核心讀寫路徑所需結構。</summary>
    /// <param name="manager">Host 擁有的 Dataverse manager，本方法只借用及歸還一筆短期 lease。</param>
    /// <param name="expectedOrganizationId">必須是已核定測試組織 goodshepherd20。</param>
    /// <param name="cancellationToken">同步 SDK 讀取完成後才傳遞的呼叫端取消訊號。</param>
    /// <returns>核心結構的唯讀 readiness，不包含業務列或使用者資料。</returns>
    internal static CareSchemaReadiness ReadCore(IDataverseConnectionManager manager, Guid expectedOrganizationId,
        CancellationToken cancellationToken = default)
    {
        ValidateManagerAndOrganization(manager, expectedOrganizationId);
        return GoodShepherd2SchedulingCrmLease.Execute(manager, GoodsShepherd20Organization, service =>
        {
            var blockers = D365CareTaskTransactions.ReadCoreSchemaReadiness(service);
            return new CareSchemaReadiness(blockers.Count == 0, blockers);
        }, cancellationToken);
    }

    /// <summary>以固定 goodshepherd20 租約驗證核心與 F4 outbox 結構，不要求建立專用週快照。</summary>
    /// <param name="manager">Host 擁有的 Dataverse manager，本方法只借用及歸還一筆短期 lease。</param>
    /// <param name="expectedOrganizationId">必須是已核定測試組織 goodshepherd20。</param>
    /// <param name="cancellationToken">同步 SDK 讀取完成後才傳遞的呼叫端取消訊號。</param>
    /// <returns>核心與 outbox 的唯讀 readiness，不包含業務列或 LINE 識別。</returns>
    internal static CareSchemaReadiness ReadForDispatch(IDataverseConnectionManager manager, Guid expectedOrganizationId,
        CancellationToken cancellationToken = default)
    {
        ValidateManagerAndOrganization(manager, expectedOrganizationId);
        return GoodShepherd2SchedulingCrmLease.Execute(manager, GoodsShepherd20Organization, service =>
        {
            var blockers = D365CareTaskTransactions.ReadCoreSchemaReadiness(service).ToList();
            blockers.AddRange(ReadOutboxSchemaBlockers(service));
            var uniqueBlockers = Array.AsReadOnly(blockers.Distinct(StringComparer.Ordinal).ToArray());
            return new CareSchemaReadiness(uniqueBlockers.Count == 0, uniqueBlockers);
        }, cancellationToken);
    }

    /// <summary>共用固定測試組織檢查，避免不同 readiness 入口接受不同部署。</summary>
    private static void ValidateManagerAndOrganization(IDataverseConnectionManager manager, Guid expectedOrganizationId)
    {
        ArgumentNullException.ThrowIfNull(manager);
        if (expectedOrganizationId != GoodsShepherd20Organization)
            throw new InvalidOperationException("關懷介接的固定 goodshepherd20 組織身分不符。");
    }

    /// <summary>只在已由本方法 WhoAmI 驗證的同一租約內讀取固定 Care 四表、原小組關聯及週快照 metadata。</summary>
    private static CareSchemaReadiness ReadMetadata(IOrganizationService service)
    {
        var blockers = new List<string>();
        var task = ReadPublished(service, "new_caretask");
        var log = ReadPublished(service, "new_carelog");
        var outbox = ReadPublished(service, OutboxTable);
        var pastoralNode = ReadPublished(service, "new_pastoralnode");
        var weeklySnapshot = ReadPublished(service, WeeklySnapshotTable);
        ValidateTable(task, "new_caretask", "new_caretaskid", blockers);
        ValidateTable(log, "new_carelog", "new_carelogid", blockers);
        ValidateFields(task, "new_caretask", TaskFields, blockers);
        ValidateFields(log, "new_carelog", CareLogFields, blockers);
        ValidateOriginalGroup(task, blockers);
        ValidateDeliverySchema(outbox, weeklySnapshot, blockers);
        ValidateOriginalGroupRelationship(pastoralNode, blockers);
        if (!HasActiveTaskKey(task))
            blockers.Add("new_caretask 的 new_ak_caretask 欄鍵或 Active 狀態不符");

        var operationId = log.Attributes?.SingleOrDefault(attribute => attribute.LogicalName == "new_operationid");
        if (!IsRequiredOperationId(operationId) ||
            !HasActiveKey(log, "new_ak_carelog_operation", CareLogOperationKey))
            blockers.Add("new_carelog 未發布可對帳的原操作唯一鍵");
        return new CareSchemaReadiness(blockers.Count == 0, blockers.AsReadOnly());
    }

    /// <summary>建立交易與重查均由同租約核對已發布投遞鍵和週快照版次，拒絕未完成索引。</summary>
    internal static void RequireDeliverySchema(IOrganizationService service)
    {
        var blockers = new List<string>();
        ValidateDeliverySchema(ReadPublished(service, OutboxTable), ReadPublished(service, WeeklySnapshotTable), blockers);
        if (blockers.Count != 0)
            throw new D365CareTaskTransactionsUnavailableException(nameof(D365CareTaskTransactions.CreateAsync), blockers);
    }

    /// <summary>共用同一組投遞欄型與主鍵限制，避免離線盤點與實際建案接受不同條件。</summary>
    private static void ValidateDeliverySchema(EntityMetadata outbox, EntityMetadata weeklySnapshot, List<string> blockers)
    {
        ValidateOutboxSchema(outbox, blockers);
        ValidateWeeklySnapshotVersion(weeklySnapshot, blockers);
    }

    /// <summary>核對派送 outbox 自身的主鍵、併發、欄位與原事件 Active key。</summary>
    private static void ValidateOutboxSchema(EntityMetadata outbox, List<string> blockers)
    {
        ValidateTable(outbox, OutboxTable, "new_caredeliveryoutboxid", blockers);
        ValidateOutboxFields(outbox, blockers);
        if (!HasActiveKey(outbox, "new_ak_caredeliveryoutbox", OutboxKey))
            blockers.Add("new_caredeliveryoutbox 未讀回 (new_eventid,new_tenantid) Active 鍵");
    }

    /// <summary>讀取既有 F4 投遞所需的 outbox 結構，不要求新任務建立專用的週快照。</summary>
    /// <param name="service">由呼叫端目前租約持有的 Dataverse service。</param>
    /// <returns>派送 outbox 結構缺項的唯讀快照。</returns>
    internal static IReadOnlyList<string> ReadOutboxSchemaBlockers(IOrganizationService service)
    {
        var blockers = new List<string>();
        ValidateOutboxSchema(ReadPublished(service, OutboxTable), blockers);
        return Array.AsReadOnly(blockers.Distinct(StringComparer.Ordinal).ToArray());
    }

    /// <summary>G2-2 proposed 版本欄固定按 String(19) 驗 Published metadata；缺實體或欄位均阻止依快照寫關懷任務。</summary>
    private static void ValidateWeeklySnapshotVersion(EntityMetadata metadata, List<string> blockers)
    {
        var matches = metadata.Attributes?.Where(attribute => attribute.LogicalName == "new_version").Take(2).ToArray();
        if (matches is not [StringAttributeMetadata { MaxLength: 19 }])
            blockers.Add("new_gs2weeklysnapshot.new_version proposed String(19) 未見於 Published metadata");
    }

    /// <summary>執行單表已發布 metadata 讀取，拒絕 null、錯型別或錯實體回應。</summary>
    private static EntityMetadata ReadPublished(IOrganizationService service, string logicalName)
    {
        var response = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = logicalName,
            EntityFilters = EntityFilters.Entity | EntityFilters.Attributes | EntityFilters.Relationships,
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
            metadata.Attributes?.SingleOrDefault(attribute => attribute.LogicalName == primaryId)?.AttributeType != AttributeTypeCode.Uniqueidentifier)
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

    /// <summary>核對建案時固定保存的原牧養節點 Lookup，不可用 Contact 當前可變歸屬重建舊任務授權。</summary>
    internal static void ValidateOriginalGroup(EntityMetadata task, List<string> blockers)
    {
        var fields = task.Attributes?.Where(attribute => attribute.LogicalName == "new_originalgroupid").Take(2).ToArray();
        var lookup = fields is [LookupAttributeMetadata value] ? value : null;
        if (lookup is not { Targets: { Length: 1 } targets } || targets[0] != "new_pastoralnode" ||
            lookup.RequiredLevel?.Value != AttributeRequiredLevel.None)
            blockers.Add("new_caretask.new_originalgroupid 必須是選填 Lookup(new_pastoralnode)");
    }

    /// <summary>只接受由候選契約列出的 payload 欄型與上限，避免把收件路由或秘密交給通用字串欄。</summary>
    private static void ValidateOutboxFields(EntityMetadata outbox, List<string> blockers)
    {
        RequireString(outbox, "new_name", 100, blockers);
        RequireLookup(outbox, "new_tenantid", "account", blockers);
        RequireLookup(outbox, "new_caretaskid", "new_caretask", blockers);
        RequireString(outbox, "new_eventid", 36, blockers);
        RequireLookup(outbox, "new_recipientcontactid", "contact", blockers);
        RequireString(outbox, "new_channelkey", 20, blockers);
        RequireString(outbox, "new_liffid", 128, blockers);
        var levels = outbox.Attributes?.Where(field => field.LogicalName == "new_level").Take(2).ToArray();
        if (levels is not [PicklistAttributeMetadata { OptionSet: { IsGlobal: false, Options: { Count: 3 } options } }] ||
            options.Select(option => option?.Value).Order().ToArray() is not [100000000, 100000001, 100000002])
            blockers.Add($"{OutboxTable}.new_level 必須為小組、區域、牧者三碼局部 Choice");
    }

    /// <summary>原牧養節點不得透過刪除或合併父列而改寫歷史任務的歸屬。</summary>
    internal static void ValidateOriginalGroupRelationship(EntityMetadata pastoralNode, List<string> blockers)
    {
        var relationships = pastoralNode.OneToManyRelationships?.Where(relationship =>
            relationship?.ReferencingEntity == "new_caretask" &&
            relationship.ReferencingAttribute == "new_originalgroupid").Take(2).ToArray();
        if (relationships is not [{ CascadeConfiguration.Delete: CascadeType.Restrict,
                CascadeConfiguration.Merge: CascadeType.NoCascade }])
            blockers.Add("new_caretask.new_originalgroupid relationship 必須 Delete=Restrict 且 Merge=NoCascade");
    }

    /// <summary>欄位重名、欄型或上限不同均拒絕，不以寬鬆轉型掩蓋發布差異。</summary>
    private static void RequireString(EntityMetadata metadata, string field, int length, List<string> blockers)
    {
        var matches = metadata.Attributes?.Where(attribute => attribute.LogicalName == field).Take(2).ToArray();
        if (matches is not [StringAttributeMetadata { MaxLength: var actual }] || actual != length)
            blockers.Add($"{OutboxTable}.{field} 必須為 String({length})");
    }

    /// <summary>Lookup 必須恰指向核定實體，不把同名但錯 target 的識別當成正式範圍。</summary>
    private static void RequireLookup(EntityMetadata metadata, string field, string target, List<string> blockers)
    {
        var matches = metadata.Attributes?.Where(attribute => attribute.LogicalName == field).Take(2).ToArray();
        if (matches is not [LookupAttributeMetadata { Targets: { Length: 1 } targets }] || targets[0] != target)
            blockers.Add($"{OutboxTable}.{field} 必須為 Lookup({target})");
    }

    /// <summary>原操作欄與交易入口共用已發布限制，避免空值繞過唯一鍵及重送對帳。</summary>
    internal static bool IsRequiredOperationId(AttributeMetadata? field) =>
        field is StringAttributeMetadata { MaxLength: 36, RequiredLevel.Value: AttributeRequiredLevel.ApplicationRequired };

    /// <summary>依 goodshepherd20 已發布的 SDK 原序查核，結構檢查與交易入口共用相同條件。</summary>
    internal static bool HasActiveTaskKey(EntityMetadata task) =>
        HasActiveKey(task, "new_ak_caretask", TaskKey);

    /// <summary>鍵名、欄位順序及平台 Active 狀態皆須精確相符候選定義。</summary>
    internal static bool HasActiveKey(EntityMetadata metadata, string name, string[] attributes)
    {
        var keys = metadata.Keys?.Where(candidate => candidate.LogicalName == name).ToArray();
        if (keys is not { Length: 1 }) return false;
        var key = keys[0];
        return key?.EntityKeyIndexStatus == EntityKeyIndexStatus.Active && key.KeyAttributes is { Length: > 0 } actual &&
            actual.SequenceEqual(attributes, StringComparer.Ordinal);
    }
}

/// <summary>關懷資料表 capability 結果，不包含 SDK metadata 可變物件或任何連線資源。</summary>
/// <param name="SchemaReady">候選欄鍵結構相符時為 true；不表示產品交易、角色權威或 F4 已可啟用。</param>
/// <param name="Blockers">有限且不含資料列／個資的固定阻斷原因。</param>
internal sealed record CareSchemaReadiness(bool SchemaReady, IReadOnlyList<string> Blockers);
