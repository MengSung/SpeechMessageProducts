/*
 * 檔案整體說明
 *
 * 目的與定位：集中 G3-4 D365 adapter 使用的 Published metadata 閘門，避免差勤讀寫程式各自猜測欄型或鍵狀態。
 * 主要流程：每次取得固定 goodshepherd20 SDK lease 後，讀回每張必要實體的 Primary ID／Name、Owner、Audit、
 * 樂觀並行、欄位型別／RequiredLevel、Lookup target、子端與參照端同一關聯身份及明訂的刪除限制與 Active key 欄序；
 * 任一 Published 關聯不存在、重複、雙端 ID／名稱不同或端點不符時，在業務資料列查詢與交易前拒絕。
 * 複合鍵依 goodshepherd20 直接 SDK 讀回逐欄比對，禁止拿排序過的匯出檔推斷順序。
 * 合併寄件匣的封鎖日與行事曆十二欄須各自唯一、選填且開啟稽核，日期須保留 UserLocal 時分。
 * 暫定的 CR-A-012／016 欄位及 Choice 值只描述線 A adapter 的預期契約，Published 讀回未到時固定 fail closed。
 * 使用邊界與隔離：本類只在單次 SDK 操作內使用，沒有 metadata cache、跨組織狀態或資料列；連線與 lease 由呼叫端唯一擁有。
 * 失敗處理與驗證：缺欄、型別／長度／target 不符、鍵未 Active、欄序漂移或回應不完整都拋固定安全例外，
 * 並由外層 lease owner fault／Dispose。合成 metadata 測試驗證正反向形狀；通過不代表 D365 當前已發布。
 */
using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk;

namespace SpeechMessageProducts.GoodShepherd2.Web.Leave;

/// <summary>G3-4 共用 Published metadata 契約及 canonical 業務版次轉換。</summary>
internal static class D365LeaveSchema
{
    internal const string Account = "account";
    internal const string Contact = "contact";
    internal const string StaffProfile = "new_staffprofile";
    internal const string WorkSchedule = "new_workschedule";
    internal const string LeaveType = "new_leavetype";
    internal const string LeaveRequest = "new_leaverequest";
    internal const string LeaveDetail = "new_leavedetail";
    internal const string LeaveLedger = "new_leaveledger";
    internal const string CalendarDay = "new_calendarday";
    internal const string BlockedDate = "new_blockeddate";
    internal const string LeaveF9Receipt = "new_leavef9receipt";
    internal const string LeaveOutbox = "new_leaveoutbox";
    internal const string LeaveAttachment = "new_leaveattachment";
    internal const string LeaveScopeFence = "new_leavescopefence";

    private static readonly string[] RequiredEntities =
    [
        Account, Contact, StaffProfile, WorkSchedule, LeaveType, LeaveRequest, LeaveDetail, LeaveLedger,
        CalendarDay, BlockedDate, LeaveF9Receipt, LeaveOutbox, LeaveAttachment, LeaveScopeFence
    ];

    private static readonly (string Child, string Attribute, string Parent, CascadeType? Delete)[] RequiredRelationships =
    [
        (StaffProfile, "new_tenantid", Account, null),
        (StaffProfile, "new_contactid", Contact, null),
        (StaffProfile, "new_deputycontactid", Contact, null),
        (StaffProfile, "new_approvercontactid", Contact, null),
        (WorkSchedule, "new_tenantid", Account, null),
        (WorkSchedule, "new_staffprofileid", StaffProfile, null),
        (LeaveType, "new_tenantid", Account, null),
        (LeaveRequest, "new_tenantid", Account, null),
        (LeaveRequest, "new_staffprofileid", StaffProfile, null),
        (LeaveRequest, "new_deputycontactid", Contact, null),
        (LeaveRequest, "new_leavetypeid", LeaveType, null),
        (LeaveRequest, "new_approvalid", "new_approval", null),
        (LeaveDetail, "new_tenantid", Account, null),
        (LeaveDetail, "new_leaverequestid", LeaveRequest, null),
        (LeaveLedger, "new_tenantid", Account, null),
        (LeaveLedger, "new_staffprofileid", StaffProfile, null),
        (LeaveLedger, "new_leavetypeid", LeaveType, null),
        (CalendarDay, "new_tenantid", Account, null),
        (BlockedDate, "new_tenantid", Account, null),
        (BlockedDate, "new_contactid", Contact, null),
        (LeaveF9Receipt, "new_tenantid", Account, null),
        (LeaveF9Receipt, "new_leaverequestid", LeaveRequest, null),
        (LeaveF9Receipt, "new_decidingcontactid", Contact, null),
        (LeaveF9Receipt, "new_f9approvalid", "new_approval", null),
        (LeaveOutbox, "new_tenantid", Account, null),
        (LeaveOutbox, "new_leaverequestid", LeaveRequest, null),
        (LeaveAttachment, "new_tenantid", Account, CascadeType.Restrict),
        (LeaveAttachment, "new_leaverequestid", LeaveRequest, CascadeType.Restrict),
        (LeaveAttachment, "new_ownercontactid", Contact, CascadeType.Restrict),
        (LeaveScopeFence, "new_tenantid", Account, null)
    ];

    /// <summary>逐次讀 Published metadata，不使用跨請求快取或工作樹中的舊快照代替目前組織狀態。</summary>
    internal static void VerifyPublished(IOrganizationService service)
    {
        ArgumentNullException.ThrowIfNull(service);
        var entities = RequiredEntities.Select(name => ReadEntity(service, name)).ToArray();
        var byName = entities.ToDictionary(entity => entity.LogicalName!, StringComparer.Ordinal);

        RequirePrimary(byName[Account], "accountid", "name", OwnershipTypes.UserOwned, audit: false, concurrency: true);
        RequirePrimary(byName[Contact], "contactid", "fullname", OwnershipTypes.UserOwned, audit: true, concurrency: true);
        RequirePrimary(byName[StaffProfile], "new_staffprofileid", "new_name", OwnershipTypes.UserOwned, audit: true, concurrency: true);
        RequirePrimary(byName[WorkSchedule], "new_workscheduleid", "new_name", OwnershipTypes.UserOwned, audit: true, concurrency: true);
        RequirePrimary(byName[LeaveType], "new_leavetypeid", "new_name", OwnershipTypes.UserOwned, audit: true, concurrency: true);
        RequirePrimary(byName[LeaveRequest], "new_leaverequestid", "new_name", OwnershipTypes.UserOwned, audit: true, concurrency: true);
        RequirePrimary(byName[LeaveDetail], "new_leavedetailid", "new_name", OwnershipTypes.UserOwned, audit: true, concurrency: true);
        RequirePrimary(byName[LeaveLedger], "new_leaveledgerid", "new_name", OwnershipTypes.UserOwned, audit: true, concurrency: true);
        RequirePrimary(byName[CalendarDay], "new_calendardayid", "new_name", OwnershipTypes.UserOwned, audit: true, concurrency: true);
        RequirePrimary(byName[BlockedDate], "new_blockeddateid", "new_name", OwnershipTypes.UserOwned, audit: true, concurrency: true);
        RequirePrimary(byName[LeaveF9Receipt], "new_leavef9receiptid", "new_name", OwnershipTypes.UserOwned, audit: true, concurrency: true);
        RequirePrimary(byName[LeaveOutbox], "new_leaveoutboxid", "new_name", OwnershipTypes.UserOwned, audit: true, concurrency: true);
        RequirePrimary(byName[LeaveAttachment], "new_leaveattachmentid", "new_name", OwnershipTypes.UserOwned, audit: true, concurrency: true);
        RequirePrimary(byName[LeaveScopeFence], "new_leavescopefenceid", "new_name", OwnershipTypes.UserOwned, audit: true, concurrency: true);

        RequireLookup(byName[StaffProfile], "new_tenantid", Account, required: true);
        RequireLookup(byName[StaffProfile], "new_contactid", Contact, required: true);
        RequireChoice(byName[StaffProfile], "new_isemployee", required: false);
        RequireLookup(byName[StaffProfile], "new_deputycontactid", Contact, required: false);
        RequireLookup(byName[StaffProfile], "new_approvercontactid", Contact, required: false);
        RequireLookup(byName[WorkSchedule], "new_tenantid", Account, required: true);
        RequireLookup(byName[WorkSchedule], "new_staffprofileid", StaffProfile, required: true);
        RequireString(byName[WorkSchedule], "new_pattern", 1000, required: false, memo: true);
        RequireDateOnly(byName[WorkSchedule], "new_effectivedate", required: true);
        RequireKey(byName[WorkSchedule], "new_ak_workschedule", "new_effectivedate", "new_staffprofileid");

        RequireLookup(byName[LeaveType], "new_tenantid", Account, required: true);
        RequireString(byName[LeaveType], "new_code", 30, required: true);
        RequireInteger(byName[LeaveType], "new_version", required: true);
        RequireString(byName[LeaveType], "new_rules", 2000, required: false, memo: true);
        RequireDateOnly(byName[LeaveType], "new_effectivefrom", required: false);
        RequireKey(byName[LeaveType], "new_ak_leavetype", "new_code", "new_tenantid", "new_version");

        RequireLookup(byName[LeaveRequest], "new_tenantid", Account, required: true);
        RequireLookup(byName[LeaveRequest], "new_staffprofileid", StaffProfile, required: true);
        RequireLookup(byName[LeaveRequest], "new_deputycontactid", Contact, required: false);
        RequireLookup(byName[LeaveRequest], "new_leavetypeid", LeaveType, required: true);
        RequireLookup(byName[LeaveRequest], "new_approvalid", "new_approval", required: false);
        RequireString(byName[LeaveRequest], "new_requestkey", 64, required: true);
        RequireString(byName[LeaveRequest], "new_businessversion", 19, required: true);
        RequireString(byName[LeaveRequest], "new_timezoneid", 64, required: true);
        RequireChoice(byName[LeaveRequest], "new_requeststatus", required: false);
        RequireInteger(byName[LeaveRequest], "new_minutes", required: false);
        RequireDateTime(byName[LeaveRequest], "new_starton", DateTimeBehavior.UserLocal, required: true);
        RequireDateTime(byName[LeaveRequest], "new_endon", DateTimeBehavior.UserLocal, required: true);
        RequireDateOnly(byName[LeaveRequest], "new_startdate", required: false);
        RequireDateOnly(byName[LeaveRequest], "new_enddate", required: false);
        RequireKey(byName[LeaveRequest], "new_ak_leaverequest", "new_requestkey");

        RequireLookup(byName[LeaveDetail], "new_tenantid", Account, required: true);
        RequireLookup(byName[LeaveDetail], "new_leaverequestid", LeaveRequest, required: true);
        RequireDateOnly(byName[LeaveDetail], "new_date", required: true);
        RequireInteger(byName[LeaveDetail], "new_minutes", required: false);
        RequireChoice(byName[LeaveDetail], "new_detailstatus", required: false);
        RequireKey(byName[LeaveDetail], "new_ak_leavedetail", "new_date", "new_leaverequestid");

        RequireLookup(byName[LeaveLedger], "new_tenantid", Account, required: true);
        RequireLookup(byName[LeaveLedger], "new_staffprofileid", StaffProfile, required: true);
        RequireLookup(byName[LeaveLedger], "new_leavetypeid", LeaveType, required: true);
        RequireString(byName[LeaveLedger], "new_entrykey", 100, required: true);
        RequireInteger(byName[LeaveLedger], "new_minutes", required: false);
        RequireChoice(byName[LeaveLedger], "new_entrytype", required: false);
        RequireDateTime(byName[LeaveLedger], "new_entryon", DateTimeBehavior.UserLocal, required: false);
        RequireKey(byName[LeaveLedger], "new_ak_leaveledger", "new_entrykey");

        RequireLookup(byName[CalendarDay], "new_tenantid", Account, required: true);
        RequireDateOnly(byName[CalendarDay], "new_date", required: true);
        RequireChoice(byName[CalendarDay], "new_daytype", required: false);
        RequireString(byName[CalendarDay], "new_scopekey", 64, required: true);
        RequireKey(byName[CalendarDay], "new_ak_calendarday", "new_date", "new_scopekey");

        RequireLookup(byName[BlockedDate], "new_tenantid", Account, required: true);
        RequireLookup(byName[BlockedDate], "new_contactid", Contact, required: true);
        RequireDateOnly(byName[BlockedDate], "new_startdate", required: true);
        RequireDateOnly(byName[BlockedDate], "new_enddate", required: true);
        // 此既有欄位 Published 為 String(200)；新 adapter 不改既有結構，且差勤投影不保存理由文字。
        RequireString(byName[BlockedDate], "new_reason", 200, required: false);
        RequireString(byName[BlockedDate], "new_blockeddatekey", 64, required: true);
        RequireKey(byName[BlockedDate], "new_ak_blockeddate", "new_blockeddatekey");

        RequireLookup(byName[LeaveF9Receipt], "new_tenantid", Account, required: true);
        RequireLookup(byName[LeaveF9Receipt], "new_leaverequestid", LeaveRequest, required: true);
        RequireLookup(byName[LeaveF9Receipt], "new_decidingcontactid", Contact, required: true);
        RequireLookup(byName[LeaveF9Receipt], "new_f9approvalid", "new_approval", required: true);
        RequireString(byName[LeaveF9Receipt], "new_requestversion", 19, required: true);
        RequireChoice(byName[LeaveF9Receipt], "new_stage", required: true);
        RequireChoice(byName[LeaveF9Receipt], "new_decision", required: true);
        RequireDateTime(byName[LeaveF9Receipt], "new_decidedon", DateTimeBehavior.UserLocal, required: true);
        RequireDeliveryKey(byName[LeaveF9Receipt]);

        RequireLookup(byName[LeaveOutbox], "new_tenantid", Account, required: true);
        RequireLookup(byName[LeaveOutbox], "new_leaverequestid", LeaveRequest, required: true);
        RequireString(byName[LeaveOutbox], "new_operationid", 36, required: true);
        RequireChoice(byName[LeaveOutbox], "new_target", required: true);
        RequireChoice(byName[LeaveOutbox], "new_eventkind", required: true,
            100000000, 100000001, 100000002, 100000003, 100000004, 100000005);
        RequireInteger(byName[LeaveOutbox], "new_payloadversion", required: true);
        RequireString(byName[LeaveOutbox], "new_payload", 4000, required: false, memo: true);
        RequireChoice(byName[LeaveOutbox], "new_status", required: true);
        RequireString(byName[LeaveOutbox], "new_claimid", 36, required: false);
        RequireDateTime(byName[LeaveOutbox], "new_claimuntil", DateTimeBehavior.UserLocal, required: false);
        RequireInteger(byName[LeaveOutbox], "new_attemptcount", required: true);
        RequireString(byName[LeaveOutbox], "new_safeerrorcode", 64, required: false);
        RequireMergedOutbox(byName[LeaveOutbox].Attributes);
        RequireDeliveryKey(byName[LeaveOutbox]);

        RequireLookup(byName[LeaveAttachment], "new_tenantid", Account, required: true);
        RequireLookup(byName[LeaveAttachment], "new_leaverequestid", LeaveRequest, required: true);
        RequireLookup(byName[LeaveAttachment], "new_ownercontactid", Contact, required: true);
        RequireString(byName[LeaveAttachment], "new_attachmentid", 36, required: true);
        RequireString(byName[LeaveAttachment], "new_storagekey", 200, required: true);;
        RequireInteger(byName[LeaveAttachment], "new_bytelength", required: true);
        RequireString(byName[LeaveAttachment], "new_contenthash", 64, required: true);
        RequireChoice(byName[LeaveAttachment], "new_status", required: true);
        RequireDateTime(byName[LeaveAttachment], "new_closedon", DateTimeBehavior.UserLocal, required: false);
        RequireString(byName[LeaveAttachment], "new_claimid", 36, required: false);
        RequireDateTime(byName[LeaveAttachment], "new_claimuntil", DateTimeBehavior.UserLocal, required: false);
        RequireDateTime(byName[LeaveAttachment], "new_deletedon", DateTimeBehavior.UserLocal, required: false);
        RequireKey(byName[LeaveAttachment], "new_ak_leaveattachment_id", "new_attachmentid");

        RequireLookup(byName[LeaveScopeFence], "new_tenantid", Account, required: true);
        RequireString(byName[LeaveScopeFence], "new_scopekey", 160, required: true);
        RequireString(byName[LeaveScopeFence], "new_touchtoken", 36, required: true);
        RequireDeliveryKey(byName[LeaveScopeFence]);

        var relationshipParents = new Dictionary<string, EntityMetadata>(StringComparer.Ordinal);
        foreach (var parentName in RequiredRelationships.Select(relationship => relationship.Parent).Distinct(StringComparer.Ordinal))
            relationshipParents.Add(parentName, byName.TryGetValue(parentName, out var parent)
                ? parent
                : ReadRelationshipEntity(service, parentName));

        foreach (var requirement in RequiredRelationships)
            RequireLookupRelationship(byName[requirement.Child], relationshipParents[requirement.Parent],
                requirement.Attribute, requirement.Delete);
    }

    /// <summary>
    /// CR-A-016 允許舊列沒有投遞資料，但發布結構須同時支援兩條獨立投遞路徑。
    /// 逐欄先拒絕重名，再驗證選填與稽核，避免同名異型欄被符合條件的另一欄掩蓋。
    /// 只讀取本次 SDK 回傳的陣列，不保留中繼資料或另行連線。
    /// </summary>
    internal static void RequireMergedOutbox(AttributeMetadata[]? fields)
    {
        if (fields is null)
            throw new LeavePersistenceContractException();

        RequireField("new_blockedeventid", 36);
        RequireField("new_blockedpayload", 4000, memo: true);
        RequireField("new_blockeddeliverystate", 16);
        RequireField("new_blockedleaseid", 36);
        RequireField("new_blockedleaseuntil");
        RequireField("new_blockedretryon");
        RequireField("new_calendareventid", 36);
        RequireField("new_calendarpayload", 4000, memo: true);
        RequireField("new_calendardeliverystate", 16);
        RequireField("new_calendarleaseid", 36);
        RequireField("new_calendarleaseuntil");
        RequireField("new_calendarretryon");

        void RequireField(string name, int? length = null, bool memo = false)
        {
            AttributeMetadata? match = null;
            foreach (var field in fields)
            {
                if (field?.LogicalName != name)
                    continue;
                if (match is not null)
                    throw new LeavePersistenceContractException();
                match = field;
            }

            if (match is null || match.IsAuditEnabled?.Value != true || !IsRequired(match, required: false))
                throw new LeavePersistenceContractException();

            var valid = match switch
            {
                StringAttributeMetadata text => !memo && length.HasValue && text.MaxLength == length,
                MemoAttributeMetadata note => memo && note.MaxLength == length,
                DateTimeAttributeMetadata time => !length.HasValue && time.Format == DateTimeFormat.DateAndTime &&
                    time.DateTimeBehavior?.Value == DateTimeBehavior.UserLocal,
                _ => false
            };
            if (!valid)
                throw new LeavePersistenceContractException();
        }
    }

    /// <summary>正 Int64 版次使用 19 位固定補零字串，與 Dataverse RowVersion 分別核對。</summary>
    internal static string FormatVersion(long value)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
        return value.ToString("D19", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>只讀 canonical 正 Int64 版次，拒絕零值、符號、空白及非 19 位值。</summary>
    internal static bool TryReadVersion(string? value, out long version)
    {
        version = 0;
        return value is { Length: 19 } && value.All(character => character is >= '0' and <= '9') &&
            long.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out version) &&
            version > 0 && string.Equals(value, FormatVersion(version), StringComparison.Ordinal);
    }

    private static EntityMetadata ReadEntity(IOrganizationService service, string name)
    {
        var filters = EntityFilters.Entity | EntityFilters.Attributes;
        if (RequiredRelationships.Any(relationship => relationship.Parent == name || relationship.Child == name))
            filters |= EntityFilters.Relationships;

        if (service.Execute(new RetrieveEntityRequest
            {
                LogicalName = name,
                EntityFilters = filters,
                RetrieveAsIfPublished = false
            }) is not RetrieveEntityResponse { EntityMetadata: { } metadata } || metadata.LogicalName != name)
            throw new LeavePersistenceContractException();
        return metadata;
    }

    /// <summary>只取外部既有目標實體的參照端關聯，中繼資料仍由當次固定組織 lease 擁有。</summary>
    private static EntityMetadata ReadRelationshipEntity(IOrganizationService service, string name)
    {
        if (service.Execute(new RetrieveEntityRequest
            {
                LogicalName = name,
                EntityFilters = EntityFilters.Entity | EntityFilters.Relationships,
                RetrieveAsIfPublished = false
            }) is not RetrieveEntityResponse { EntityMetadata: { } metadata } || metadata.LogicalName != name ||
            string.IsNullOrWhiteSpace(metadata.PrimaryIdAttribute))
            throw new LeavePersistenceContractException();
        return metadata;
    }

    private static void RequirePrimary(EntityMetadata metadata, string primaryId, string primaryName,
        OwnershipTypes ownership, bool audit, bool concurrency)
    {
        if (metadata.PrimaryIdAttribute != primaryId || metadata.PrimaryNameAttribute != primaryName ||
            metadata.OwnershipType != ownership || metadata.IsAuditEnabled?.Value != audit ||
            metadata.IsOptimisticConcurrencyEnabled != concurrency)
            throw new LeavePersistenceContractException();
    }

    /// <summary>直接 SDK 取得的鍵欄序即為正式讀寫契約，不得自行排序，也不得接受相同欄位的反向組合。</summary>
    internal static void RequireDeliveryKey(EntityMetadata metadata)
    {
        switch (metadata.LogicalName)
        {
            case LeaveF9Receipt:
                RequireKey(metadata, "new_ak_leavef9receipt_approval", "new_f9approvalid", "new_tenantid");
                break;
            case LeaveOutbox:
                RequireKey(metadata, "new_ak_leaveoutbox_operation", "new_eventkind", "new_operationid", "new_target", "new_tenantid");
                break;
            case LeaveScopeFence:
                RequireKey(metadata, "new_ak_leavescopefence_scope", "new_scopekey", "new_tenantid");
                break;
            default:
                throw new LeavePersistenceContractException();
        }
    }

    private static void RequireKey(EntityMetadata metadata, string keyName, params string[] fields)
    {
        if (metadata.Keys?.Count(key => key?.LogicalName == keyName &&
            key.EntityKeyIndexStatus == EntityKeyIndexStatus.Active &&
            key.KeyAttributes?.SequenceEqual(fields, StringComparer.Ordinal) == true) != 1)
            throw new LeavePersistenceContractException();
    }

    internal static void RequireLookup(EntityMetadata metadata, string name, string target, bool required)
    {
        if (metadata.Attributes?.Count(attribute => attribute?.LogicalName == name &&
            attribute is LookupAttributeMetadata lookup && lookup.Targets is { Length: 1 } targets &&
            string.Equals(targets[0], target, StringComparison.Ordinal) &&
            IsRequired(attribute, required)) != 1)
            throw new LeavePersistenceContractException();
    }

    /// <summary>要求 Lookup 欄與目標端都發布同一筆具識別的關聯，並核對變更單明訂的刪除限制。</summary>
    internal static void RequireLookupRelationship(EntityMetadata referencingEntity, EntityMetadata referencedEntity,
        string referencingAttribute, CascadeType? expectedDelete = null)
    {
        var parentRelationships = referencedEntity.OneToManyRelationships?.Where(relationship =>
            relationship?.ReferencingEntity == referencingEntity.LogicalName &&
            relationship.ReferencingAttribute == referencingAttribute).Take(2).ToArray();
        var childRelationships = referencingEntity.ManyToOneRelationships?.Where(relationship =>
            relationship?.ReferencingEntity == referencingEntity.LogicalName &&
            relationship.ReferencingAttribute == referencingAttribute).Take(2).ToArray();
        if (parentRelationships is not [{ } parentRelationship] ||
            childRelationships is not [{ } childRelationship] ||
            parentRelationship.MetadataId is not { } relationshipId || relationshipId == Guid.Empty ||
            childRelationship.MetadataId != relationshipId ||
            string.IsNullOrWhiteSpace(parentRelationship.SchemaName) ||
            childRelationship.SchemaName != parentRelationship.SchemaName ||
            parentRelationship.ReferencedEntity != referencedEntity.LogicalName ||
            parentRelationship.ReferencedAttribute != referencedEntity.PrimaryIdAttribute ||
            childRelationship.ReferencedEntity != referencedEntity.LogicalName ||
            childRelationship.ReferencedAttribute != referencedEntity.PrimaryIdAttribute ||
            childRelationship.ReferencingEntity != referencingEntity.LogicalName ||
            childRelationship.ReferencingAttribute != referencingAttribute ||
            expectedDelete is { } delete && parentRelationship.CascadeConfiguration?.Delete != delete)
            throw new LeavePersistenceContractException();
    }

    private static void RequireString(EntityMetadata metadata, string name, int length, bool required, bool memo = false)
    {
        if (metadata.Attributes?.Count(attribute => attribute?.LogicalName == name &&
            (memo
                ? attribute is MemoAttributeMetadata note && note.MaxLength == length
                : attribute is StringAttributeMetadata text && text.MaxLength == length) &&
            IsRequired(attribute, required)) != 1)
            throw new LeavePersistenceContractException();
    }

    private static void RequireInteger(EntityMetadata metadata, string name, bool required)
    {
        if (metadata.Attributes?.Count(attribute => attribute?.LogicalName == name &&
            attribute is IntegerAttributeMetadata && IsRequired(attribute, required)) != 1)
            throw new LeavePersistenceContractException();
    }

    /// <summary>核對選項欄型與必要的已發佈數值。新事件使用獨立數值，既有狀態不重解讀。</summary>
    private static void RequireChoice(EntityMetadata metadata, string name, bool required, params int[] expectedValues)
    {
        if (metadata.Attributes?.Count(attribute => attribute?.LogicalName == name &&
            attribute is PicklistAttributeMetadata picklist && IsRequired(attribute, required) &&
            (expectedValues.Length == 0 || expectedValues.All(value =>
                picklist.OptionSet?.Options?.Count(option => option.Value == value) == 1))) != 1)
            throw new LeavePersistenceContractException();
    }

    private static void RequireDateOnly(EntityMetadata metadata, string name, bool required)
    {
        if (metadata.Attributes?.Count(attribute => attribute?.LogicalName == name &&
            attribute is DateTimeAttributeMetadata date && date.Format == DateTimeFormat.DateOnly &&
            date.DateTimeBehavior?.Value == DateTimeBehavior.DateOnly && IsRequired(attribute, required)) != 1)
            throw new LeavePersistenceContractException();
    }

    private static void RequireDateTime(EntityMetadata metadata, string name, DateTimeBehavior behavior, bool required)
    {
        if (metadata.Attributes?.Count(attribute => attribute?.LogicalName == name &&
            attribute is DateTimeAttributeMetadata date && date.DateTimeBehavior?.Value == behavior &&
            IsRequired(attribute, required)) != 1)
            throw new LeavePersistenceContractException();
    }

    private static bool IsRequired(AttributeMetadata attribute, bool required) => required
        ? attribute.RequiredLevel?.Value is AttributeRequiredLevel.ApplicationRequired or AttributeRequiredLevel.SystemRequired
        : attribute.RequiredLevel?.Value == AttributeRequiredLevel.None;
}
