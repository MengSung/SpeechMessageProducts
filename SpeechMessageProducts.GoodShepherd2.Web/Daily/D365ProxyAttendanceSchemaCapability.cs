/*
檔案整體說明
目的與定位：G2-1 小組代登同交易稽核的 CR-B-014 已發布結構檢查，供寫入器使用。
主要功能與流程：借用呼叫端已驗證 goodshepherd20 的服務，先核對稽核表及原操作唯一鍵，再分別讀取
Account、Contact、List 的父關聯。任何欄鍵、逐欄稽核或級聯設定偏差均拋出固定例外，阻止進入資料交易。
使用邊界與維護：投影只在本次同步呼叫存活，跨請求與跨教會均重新取得。呼叫端負責租約、逾時、
故障淘汰及同步讀取結束後的釋放，另須於交易時驗證原操作者、角色、F8、會友與小組授權。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;

namespace SpeechMessageProducts.GoodShepherd2.Web.Daily;

/// <summary>依代登稽核暫定契約檢查 Published 投影，避免將已失去原事件唯一性或稽核能力的結構交給寫入器。</summary>
internal static class D365ProxyAttendanceSchemaCapability
{
    private const string Table = "new_gs2proxyattendanceaudit";
    private const string OperationKey = "new_ak_gs2proxyattendanceaudit_operation";

    /// <summary>在同一組織租約內核對四張實體，兩個會友 Lookup 共用一次 Contact 讀取並各自確認級聯規則。</summary>
    /// <param name="service">呼叫端完成組織身分核對的短期服務，負責本次所有讀取。</param>
    /// <param name="ct">每次同步 SDK 呼叫前後檢查，取消時捨棄結果並將控制交還租約擁有者。</param>
    /// <exception cref="InvalidOperationException">已發布表、欄位、鍵或父關聯缺失、重複或異於暫定契約。</exception>
    internal static void Verify(IOrganizationService service, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(service);
        var table = ReadPublished(service, Table, EntityFilters.Attributes, ct);
        if (table.PrimaryIdAttribute != Table + "id" ||
            Field(table, Table + "id").AttributeType != AttributeTypeCode.Uniqueidentifier ||
            table.PrimaryNameAttribute != "new_name" ||
            Field(table, "versionnumber") is not BigIntAttributeMetadata ||
            table.OwnershipType != OwnershipTypes.UserOwned ||
            table.IsAuditEnabled?.Value != true || table.IsOptimisticConcurrencyEnabled != true)
            throw new InvalidOperationException("代登稽核表主欄、擁有權、稽核或版本契約不符。");

        var keys = table.Keys?.Where(key => key?.LogicalName == OperationKey).Take(2).ToArray();
        if (keys is not [{ EntityKeyIndexStatus: EntityKeyIndexStatus.Active, KeyAttributes: ["new_operationid"] }])
            throw new InvalidOperationException("代登稽核缺少全組織有效的原操作單欄唯一鍵。");

        RequireString(table, "new_name", 100);
        RequireString(table, "new_operationid", 36);
        RequireString(table, "new_channelid", 32);
        RequireString(table, "new_weekkey", 8);
        RequireLookup(table, "new_tenantid", "account");
        RequireLookup(table, "new_contactid", "contact");
        RequireLookup(table, "new_leadercontactid", "contact");
        RequireLookup(table, "new_groupid", "list");

        var account = ReadPublished(service, "account", EntityFilters.Relationships, ct);
        RequireRelationship(account, "new_tenantid", CascadeType.Cascade);
        var contact = ReadPublished(service, "contact", EntityFilters.Relationships, ct);
        RequireRelationship(contact, "new_contactid", CascadeType.Cascade);
        RequireRelationship(contact, "new_leadercontactid", CascadeType.Cascade);
        var group = ReadPublished(service, "list", EntityFilters.Relationships, ct);
        RequireRelationship(group, "new_groupid", CascadeType.NoCascade);
    }

    /// <summary>限定已發布投影與指定邏輯名稱，拒絕錯表結果。同步讀取期間由租約持續持有服務，避免取消時提前歸還。</summary>
    private static EntityMetadata ReadPublished(IOrganizationService service, string name, EntityFilters filter,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var response = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = name,
            EntityFilters = EntityFilters.Entity | filter,
            RetrieveAsIfPublished = false
        }) as RetrieveEntityResponse;
        ct.ThrowIfCancellationRequested();
        if (response?.EntityMetadata is not { } metadata || metadata.LogicalName != name)
            throw new InvalidOperationException("代登稽核已發布實體投影無效。");
        return metadata;
    }

    /// <summary>只接受唯一同名欄位，最多取兩筆即可判斷投影歧義，系統欄位與業務欄位共用此檢查。</summary>
    private static AttributeMetadata Field(EntityMetadata table, string name)
    {
        var fields = table.Attributes?.Where(field => field?.LogicalName == name).Take(2).ToArray();
        return fields is [var field] ? field : throw new InvalidOperationException($"代登稽核欄位 {name} 缺失或重複。");
    }

    /// <summary>逐欄確認必要業務資料可稽核，包含由部署工具獨立啟用稽核的查閱欄位。</summary>
    private static AttributeMetadata RequiredField(EntityMetadata table, string name)
    {
        var field = Field(table, name);
        if (field.IsAuditEnabled?.Value != true || field.RequiredLevel?.Value is not
            (AttributeRequiredLevel.ApplicationRequired or AttributeRequiredLevel.SystemRequired))
            throw new InvalidOperationException($"代登稽核欄位 {name} 必填或稽核設定不符。");
        return field;
    }

    /// <summary>核對儲存型別與確切容量，原操作 GUID、週鍵等實際字串格式由交易擁有者驗證。</summary>
    private static void RequireString(EntityMetadata table, string name, int length)
    {
        if (RequiredField(table, name) is not StringAttributeMetadata text || text.MaxLength != length)
            throw new InvalidOperationException($"代登稽核欄位 {name} 文字型別或長度不符。");
    }

    /// <summary>每個查閱欄僅允許一種指定目標，避免多型參照造成身分與小組範圍歧義。</summary>
    private static void RequireLookup(EntityMetadata table, string name, string target)
    {
        if (RequiredField(table, name) is not LookupAttributeMetadata { Targets: [var actual] } || actual != target)
            throw new InvalidOperationException($"代登稽核欄位 {name} 查閱目標不符。");
    }

    /// <summary>逐條限制父列刪除，依父實體區分合併行為，避免小組遭級聯重定位或兩條會友關聯混用。</summary>
    private static void RequireRelationship(EntityMetadata parent, string name, CascadeType merge)
    {
        var matches = parent.OneToManyRelationships?.Where(relation =>
            relation?.ReferencingEntity == Table && relation.ReferencingAttribute == name).Take(2).ToArray();
        if (matches is not [var relationship] || relationship.ReferencedEntity != parent.LogicalName ||
            relationship.CascadeConfiguration?.Delete != CascadeType.Restrict ||
            relationship.CascadeConfiguration.Merge != merge)
            throw new InvalidOperationException($"代登稽核欄位 {name} 父關聯或級聯設定不符。");
    }
}
