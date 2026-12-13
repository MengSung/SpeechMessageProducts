/*
檔案整體說明
目的與定位：G2-1 Prayer 寫入器的只讀 Published metadata gate，依既有 CR-B-014 暫定候選驗證兩張資料表。
主要功能與流程：在固定 goodshepherd20 組織租約中驗 WhoAmI，讀取 `new_gs2prayersubmission`、
`new_gs2prayerwindow` 與 Account／Contact 關聯，核對主鍵、Primary Name、UserOwned、Audit、樂觀並行、
String／Memo／UserLocal 欄型、RequiredLevel、Active key 欄序及 Lookup Delete／Merge 行為。
使用邊界與維護：本檔只讀 schema，不建立或修改結構、資料列、租約外狀態或快取。任何缺欄或差異均不就緒，
且阻斷原因不含資料列值。候選並非已發布讀回或 schema 核准；正式 writer 只有在本 gate 與獨立提交時 authority
fence reader 均就緒後才可由 Host 組合。lease 由共用 helper 唯一取得、fault 及 Dispose。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Daily;

/// <summary>CR-B-014 Prayer 兩表候選的只讀結構守門，不含 D365 SDK 或資料列狀態。</summary>
internal static class D365PrayerSubmissionSchemaCapability
{
    /// <summary>核定測試組織 goodshepherd20 的固定 Dataverse OrganizationId。</summary>
    internal static readonly Guid GoodsShepherd20Organization = Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916");

    private static readonly string[] SubmissionKey = ["new_operationid"];
    private static readonly string[] WindowKey = ["new_contactid", "new_tenantid"];

    /// <summary>借用一次固定組織租約，在同一 SDK service 驗證 WhoAmI 與 Published 欄鍵。</summary>
    /// <param name="manager">Host 擁有的 Dataverse manager，只借用其短期 lease。</param>
    /// <param name="expectedOrganizationId">必須為固定 goodshepherd20 組織。</param>
    /// <param name="cancellationToken">呼叫端取消；同步 metadata I/O 返回後才釋放 lease。</param>
    /// <returns>僅包含固定原因阻斷碼的純值結果。</returns>
    internal static PrayerSubmissionSchemaReadiness Read(IDataverseConnectionManager manager,
        Guid expectedOrganizationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(manager);
        if (expectedOrganizationId != GoodsShepherd20Organization)
            throw new InvalidOperationException("Prayer metadata gate 僅允許固定 goodshepherd20 組織。");
        return GoodShepherd2SchedulingCrmLease.Execute(manager, expectedOrganizationId,
            service => Read(service, expectedOrganizationId), cancellationToken);
    }

    /// <summary>在呼叫端已驗 WhoAmI 的 service 上檢查兩張候選表與父列關聯。</summary>
    internal static PrayerSubmissionSchemaReadiness Read(IOrganizationService service,
        Guid expectedOrganizationId)
    {
        ArgumentNullException.ThrowIfNull(service);
        if (expectedOrganizationId != GoodsShepherd20Organization)
            throw new InvalidOperationException("Prayer metadata gate 僅允許固定 goodshepherd20 組織。");

        var blockers = new List<string>();
        var submission = ReadPublished(service, "new_gs2prayersubmission");
        var window = ReadPublished(service, "new_gs2prayerwindow");
        ValidateEntity(submission, "new_gs2prayersubmission", "new_gs2prayersubmissionid",
            "new_ak_gs2prayersubmission_operation", SubmissionKey, blockers);
        ValidateEntity(window, "new_gs2prayerwindow", "new_gs2prayerwindowid",
            "new_ak_gs2prayerwindow_contact", WindowKey, blockers);
        ValidateSubmissionFields(submission, blockers);
        ValidateWindowFields(window, blockers);
        ValidateParentRelationships(service, blockers);
        return new PrayerSubmissionSchemaReadiness(blockers.Count == 0, blockers.AsReadOnly());
    }

    /// <summary>只接受明確回傳的已發布 entity metadata，不採用未發布候選或錯實體投影。</summary>
    private static EntityMetadata ReadPublished(IOrganizationService service, string logicalName)
    {
        var response = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = logicalName,
            EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
            RetrieveAsIfPublished = false
        }) as RetrieveEntityResponse;
        if (response?.EntityMetadata is not { } metadata || metadata.LogicalName != logicalName)
            throw new InvalidOperationException("Prayer 已發布 metadata 回應無效。");
        return metadata;
    }

    /// <summary>精確核對正式主鍵、版本、UserOwned／Audit／Concurrency 與唯一 Active alternate key。</summary>
    private static void ValidateEntity(EntityMetadata metadata, string table, string primaryId,
        string keyName, string[] keyAttributes, List<string> blockers)
    {
        if (metadata.PrimaryIdAttribute != primaryId ||
            Field(metadata, primaryId)?.AttributeType != AttributeTypeCode.Uniqueidentifier)
            blockers.Add($"{table} 正式主鍵或主鍵型別不符");
        if (metadata.PrimaryNameAttribute != "new_name")
            blockers.Add($"{table} Primary Name 必須為 new_name");
        if (Field(metadata, "versionnumber") is not BigIntAttributeMetadata)
            blockers.Add($"{table} 缺少 BigInt versionnumber");
        if (metadata.OwnershipType != OwnershipTypes.UserOwned || metadata.IsAuditEnabled?.Value != true ||
            metadata.IsOptimisticConcurrencyEnabled != true)
            blockers.Add($"{table} Owner、Audit 或樂觀並行與暫定契約不符");
        var keys = metadata.Keys?.Where(key => key?.LogicalName == keyName).Take(2).ToArray();
        if (keys is not [{ EntityKeyIndexStatus: EntityKeyIndexStatus.Active, KeyAttributes: { } actual }] ||
            !actual.SequenceEqual(keyAttributes, StringComparer.Ordinal))
            blockers.Add($"{table} 的 {keyName} 欄序或 Active 狀態不符");
    }

    /// <summary>Submission 原事件列必須保存同一提交所需的 scope、Channel、本文與 UTC 時間。</summary>
    private static void ValidateSubmissionFields(EntityMetadata metadata, List<string> blockers)
    {
        RequireString(metadata, "new_name", 100, "new_gs2prayersubmission", blockers);
        RequireString(metadata, "new_operationid", 36, "new_gs2prayersubmission", blockers);
        RequireString(metadata, "new_channelid", 20, "new_gs2prayersubmission", blockers);
        RequireLookup(metadata, "new_tenantid", "account", "new_gs2prayersubmission", blockers);
        RequireLookup(metadata, "new_contactid", "contact", "new_gs2prayersubmission", blockers);
        var body = Field(metadata, "new_body");
        if (body is not MemoAttributeMetadata { MaxLength: 2000 } || !IsRequired(body) ||
            body.IsAuditEnabled?.Value != true)
            blockers.Add("new_gs2prayersubmission.new_body 必須為必填且 Audit=true 的 Memo(2000)");
        var submitted = Field(metadata, "new_submittedon");
        if (submitted is not DateTimeAttributeMetadata
            { Format: DateTimeFormat.DateAndTime, DateTimeBehavior.Value: "UserLocal" } || !IsRequired(submitted) ||
            submitted.IsAuditEnabled?.Value != true)
            blockers.Add("new_gs2prayersubmission.new_submittedon 必須為必填、Audit=true 的 UserLocal DateAndTime");
    }

    /// <summary>窗口僅作每 Contact 交易 fence，不重複保存正文或提交時間。</summary>
    private static void ValidateWindowFields(EntityMetadata metadata, List<string> blockers)
    {
        RequireString(metadata, "new_name", 100, "new_gs2prayerwindow", blockers);
        RequireLookup(metadata, "new_tenantid", "account", "new_gs2prayerwindow", blockers);
        RequireLookup(metadata, "new_contactid", "contact", "new_gs2prayerwindow", blockers);
        RequireString(metadata, "new_generation", 19, "new_gs2prayerwindow", blockers);
    }

    /// <summary>父列已發布關聯必須吻合暫定 Delete／Merge；任何缺失或重複均阻斷資料列 I/O。</summary>
    private static void ValidateParentRelationships(IOrganizationService service, List<string> blockers)
    {
        var account = ReadParent(service, "account");
        var contact = ReadParent(service, "contact");
        RequireDeleteRestrictMergeCascade(account, "new_gs2prayersubmission", "new_tenantid", blockers);
        RequireDeleteRestrictMergeCascade(account, "new_gs2prayerwindow", "new_tenantid", blockers);
        RequireDeleteRestrictMergeCascade(contact, "new_gs2prayersubmission", "new_contactid", blockers);
        RequireDeleteRestrictMergeCascade(contact, "new_gs2prayerwindow", "new_contactid", blockers);
    }

    /// <summary>只讀指定父列完整 relationship projection，供精確檢查 Delete 與 Merge 行為。</summary>
    private static EntityMetadata ReadParent(IOrganizationService service, string logicalName)
    {
        var response = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = logicalName,
            EntityFilters = EntityFilters.Entity | EntityFilters.Relationships,
            RetrieveAsIfPublished = false
        }) as RetrieveEntityResponse;
        if (response?.EntityMetadata is not { } metadata || metadata.LogicalName != logicalName)
            throw new InvalidOperationException("Prayer parent relationship metadata 回應無效。");
        return metadata;
    }

    /// <summary>一個欄位只接受精確 String 長度及明確 required level。</summary>
    private static void RequireString(EntityMetadata metadata, string field, int length, string table,
        List<string> blockers)
    {
        if (Field(metadata, field) is not StringAttributeMetadata { MaxLength: var actual } attribute ||
            actual != length || !IsRequired(attribute) || attribute.IsAuditEnabled?.Value != true)
            blockers.Add($"{table}.{field} 必須為必填、Audit=true 的 String({length})");
    }

    /// <summary>單一 Lookup 必須指向唯一指定的實體並為必填。</summary>
    private static void RequireLookup(EntityMetadata metadata, string field, string target, string table,
        List<string> blockers)
    {
        if (Field(metadata, field) is not LookupAttributeMetadata { Targets: { Length: 1 } targets } attribute ||
            targets[0] != target || !IsRequired(attribute) || attribute.IsAuditEnabled?.Value != true)
            blockers.Add($"{table}.{field} 必須為必填且 Audit=true 的 Lookup({target})");
    }

    /// <summary>合併仍可能重定位父列，候選只接受 Delete=Restrict、Merge=Cascade。</summary>
    private static void RequireDeleteRestrictMergeCascade(EntityMetadata parent, string childTable, string field,
        List<string> blockers)
    {
        var relationships = parent.OneToManyRelationships?.Where(relationship =>
            relationship?.ReferencingEntity == childTable && relationship.ReferencingAttribute == field)
            .Take(2).ToArray();
        if (relationships is not [{ CascadeConfiguration.Delete: CascadeType.Restrict,
                CascadeConfiguration.Merge: CascadeType.Cascade }])
            blockers.Add($"{childTable}.{field} relationship 必須為 Delete=Restrict、Merge=Cascade");
    }

    /// <summary>只接受必填或系統必填，不將 unknown／None 視為有效。</summary>
    private static bool IsRequired(AttributeMetadata? attribute) =>
        attribute?.RequiredLevel?.Value is AttributeRequiredLevel.ApplicationRequired or AttributeRequiredLevel.SystemRequired;

    /// <summary>同名欄位重複或缺少時回 null，交由呼叫端 fail closed。</summary>
    private static AttributeMetadata? Field(EntityMetadata metadata, string logicalName)
    {
        var matches = metadata.Attributes?.Where(attribute => attribute?.LogicalName == logicalName).Take(2).ToArray();
        return matches is [var field] ? field : null;
    }
}

/// <summary>候選 Prayer Published metadata 結果，不保留 metadata SDK 物件。</summary>
/// <param name="IsReady">所有欄鍵均符合暫定候選時為 true，不代表資料列授權或交易 owner 可用。</param>
/// <param name="Blockers">不含資料列資料或個資的固定阻斷原因。</param>
internal sealed record PrayerSubmissionSchemaReadiness(bool IsReady, IReadOnlyList<string> Blockers);
