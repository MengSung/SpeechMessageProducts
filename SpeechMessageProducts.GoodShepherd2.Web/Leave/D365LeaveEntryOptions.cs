/*
 * 檔案整體說明
 * 目的與定位：G3-4 唯讀表單選項 adapter，僅在固定 goodshepherd20 測試組織驗證同工與其明確設定的代理人。
 * 主要流程：每次操作獨占一個排程 CRM lease，核對 Published metadata、WhoAmI、測試教會產品旗標、本人 StaffProfile、Contact 教會歸屬，
 * 再最多投影本人設定的一位同教會在職代理人。回應不包含 D365 Entity、租約、連線或可變集合。
 * 使用邊界與不變條件：假別表沒有可讀回的教會確認狀態，GS-D8 v1 仍為待確認，因此 Types 固定回空集合；不讀取或啟用假別，
 * 不把範本視為生效規則，也不列舉其他同工。只有 applicant StaffProfile 的明確 new_deputycontactid 可作代理人來源。
 * 隔離與資源生命週期：tenant/contact 必須由已驗證的 F6 scope 提供。每次查詢均限該 Account，並重驗 Contact.parentcustomerid；
 * 同步 SDK 操作於 lease helper 內完成，取消或故障先標記 lease fault，再確定歸還。沒有快取、背景工作或跨請求主體狀態。
 * 失敗處理與驗證：metadata、索引、測試組織旗標、員工 Choice、Lookup、列主鍵或歸屬不符時 fail closed；離線 SDK 測試驗證租約、
 * 精確查詢條件、跨教會拒絕與空假別結果。成功只代表唯讀選項投影，不代表請假交易、F9／F4／F5 outbox、附件授權或 LiveGS2 完成。
 */
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd.Core.Leave;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Leave;

/// <summary>只讀解析目前同工及其已設定代理人，不推定教會尚未確認的假別。</summary>
internal sealed class D365LeaveEntryOptions(IDataverseConnectionManager manager) : ILeaveEntryOptions
{
    private const string Account = "account";
    private const string Contact = "contact";
    private const string StaffProfile = "new_staffprofile";
    private const string TenantField = "new_tenantid";
    private const string ContactField = "new_contactid";
    private const string DeputyField = "new_deputycontactid";
    private const string EmployeeField = "new_isemployee";
    private const int TestTenant = 100000001;
    private const int Employee = 100000001;

    /// <summary>依固定測試教會與本人的正式識別驗證同工資料，並只回傳其單一明確代理人。</summary>
    /// <param name="scope">由 F6 驗證器解析的當次教會與 Contact，不接受 HTTP 傳入識別值。</param>
    /// <param name="ct">呼叫端取消權杖；同步 SDK 返回前不釋放租約。</param>
    /// <returns>本人仍為有效同工時回傳 request-owned 選項；沒有可驗同工時回傳 null。</returns>
    public Task<LeaveEntryOptions?> ReadAsync(LeaveActorScope scope, CancellationToken ct)
    {
        if (scope.TenantId == Guid.Empty || scope.ContactId == Guid.Empty)
            throw new ArgumentException("A verified leave actor scope is required.", nameof(scope));

        var options = GoodShepherd2SchedulingCrmLease.Execute(manager,
            D365TenantApplicationAccountLookup.TestOrganizationId,
            service => ReadWithinTenant(service, scope, ct), ct);
        return Task.FromResult(options);
    }

    /// <summary>先核對教會及本人，再只解析 StaffProfile 明確指向的代理人。</summary>
    private static LeaveEntryOptions? ReadWithinTenant(IOrganizationService service, LeaveActorScope scope,
        CancellationToken ct)
    {
        RequirePublishedShape(service, Account, AccountMetadata);
        RequirePublishedShape(service, StaffProfile, StaffMetadata);
        RequirePublishedShape(service, Contact, ContactMetadata);
        ct.ThrowIfCancellationRequested();

        var tenant = service.Retrieve(Account, scope.TenantId,
            new ColumnSet("new_product", "new_istesttenant", "statecode"));
        if (tenant.LogicalName != Account || tenant.Id != scope.TenantId ||
            tenant.GetAttributeValue<string>("new_product") != GoodShepherd2Product.Name ||
            tenant.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value != TestTenant ||
            tenant.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0)
            return null;
        ct.ThrowIfCancellationRequested();

        var applicant = ReadActiveEmployee(service, scope.TenantId, scope.ContactId, ct);
        if (applicant is null)
            return null;

        var deputies = new List<LeaveDeputyOption>(capacity: 1);
        var deputyReference = applicant.GetAttributeValue<EntityReference>(DeputyField);
        if (deputyReference is not null)
        {
            if (deputyReference.LogicalName != Contact || deputyReference.Id == Guid.Empty ||
                deputyReference.Id == scope.ContactId)
                throw new InvalidOperationException("The configured leave deputy is invalid.");

            var deputy = ReadActiveEmployee(service, scope.TenantId, deputyReference.Id, ct);
            if (deputy is null)
                throw new InvalidOperationException("The configured leave deputy is outside the active test church scope.");

            var contact = ReadContact(service, scope.TenantId, deputyReference.Id, ct);
            deputies.Add(new LeaveDeputyOption(contact.Id,
                RequireDisplayName(contact.GetAttributeValue<string>("fullname"))));
        }

        // Published new_leavetype has no confirmed/effective state. GS-D8 v1 is explicitly provisional, so this
        // adapter must not turn stored template rows into selectable leave policy without a separate readback.
        return new LeaveEntryOptions(scope.TenantId, scope.ContactId, Array.Empty<LeaveTypeOption>(), deputies.AsReadOnly());
    }

    /// <summary>讀取至多兩筆指定教會與 Contact 的啟用 StaffProfile，藉數量檢查拒絕違反唯一鍵的異常資料。</summary>
    private static Entity? ReadActiveEmployee(IOrganizationService service, Guid tenantId, Guid contactId,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var query = new QueryExpression(StaffProfile)
        {
            ColumnSet = new ColumnSet(TenantField, ContactField, DeputyField, EmployeeField, "statecode"),
            TopCount = 2
        };
        query.Criteria.AddCondition(TenantField, ConditionOperator.Equal, tenantId);
        query.Criteria.AddCondition(ContactField, ConditionOperator.Equal, contactId);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        var rows = service.RetrieveMultiple(query).Entities;
        ct.ThrowIfCancellationRequested();
        if (rows.Count == 0)
            return null;
        if (rows.Count != 1)
            throw new InvalidOperationException("The leave staff profile key returned duplicate active rows.");

        var row = rows[0];
        if (row.LogicalName != StaffProfile || row.Id == Guid.Empty ||
            row.GetAttributeValue<EntityReference>(TenantField) is not { LogicalName: Account } tenant || tenant.Id != tenantId ||
            row.GetAttributeValue<EntityReference>(ContactField) is not { LogicalName: Contact } contact || contact.Id != contactId ||
            row.GetAttributeValue<OptionSetValue>(EmployeeField)?.Value != Employee ||
            row.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0)
            return null;

        _ = ReadContact(service, tenantId, contactId, ct);
        return row;
    }

    /// <summary>每次以正式 Contact 主鍵重驗啟用狀態及同一父 Account，不沿用代理人或本人快取。</summary>
    private static Entity ReadContact(IOrganizationService service, Guid tenantId, Guid contactId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var row = service.Retrieve(Contact, contactId, new ColumnSet("parentcustomerid", "statecode", "fullname"));
        ct.ThrowIfCancellationRequested();
        if (row.LogicalName != Contact || row.Id != contactId ||
            row.GetAttributeValue<EntityReference>("parentcustomerid") is not { LogicalName: Account } parent ||
            parent.Id != tenantId || row.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0)
            throw new InvalidOperationException("The leave Contact is outside the active church scope.");
        return row;
    }

    /// <summary>限制姓名顯示值長度並拒絕控制字元，避免資料列內容影響後續 HTML 或 JSON 使用。</summary>
    private static string RequireDisplayName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 120 || value.Any(char.IsControl))
            throw new InvalidOperationException("The configured leave deputy display name is invalid.");
        return value;
    }

    /// <summary>以 RetrieveAsIfPublished=false 核對唯一業務鍵與此唯讀轉接器所使用的精確欄位型別。</summary>
    private static void RequirePublishedShape(IOrganizationService service, string logicalName,
        Func<EntityMetadata, bool> shape)
    {
        var response = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = logicalName,
            EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
            RetrieveAsIfPublished = false
        }) as RetrieveEntityResponse;
        if (response?.EntityMetadata is not { } metadata || !shape(metadata))
            throw new InvalidOperationException($"The published leave option schema is incomplete for '{logicalName}'.");
    }

    /// <summary>Account 欄位 gate 確認固定產品及測試標記的已發布型別。</summary>
    private static bool AccountMetadata(EntityMetadata metadata) =>
        metadata.LogicalName == Account &&
        HasString(metadata, "new_product", 64) &&
        HasChoice(metadata, "new_istesttenant", TestTenant) &&
        HasChoice(metadata, "statecode", 0);

    /// <summary>StaffProfile gate 保護隔離 Lookup、員工 Choice、單一代理與 Active 替代鍵。</summary>
    private static bool StaffMetadata(EntityMetadata metadata) =>
        metadata.LogicalName == StaffProfile && metadata.OwnershipType == OwnershipTypes.UserOwned &&
        metadata.IsAuditEnabled?.Value == true && metadata.IsOptimisticConcurrencyEnabled == true &&
        metadata.PrimaryIdAttribute == "new_staffprofileid" && metadata.PrimaryNameAttribute == "new_name" &&
        HasLookup(metadata, TenantField, Account, required: true) &&
        HasLookup(metadata, ContactField, Contact, required: true) &&
        HasLookup(metadata, DeputyField, Contact, required: false) &&
        HasChoice(metadata, EmployeeField, 100000000, Employee) &&
        HasChoice(metadata, "statecode", 0, 1) &&
        metadata.Keys?.Count(key => key.LogicalName == "new_ak_staffprofile") == 1 &&
        metadata.Keys.Any(key => key.LogicalName == "new_ak_staffprofile" &&
            key.EntityKeyIndexStatus == EntityKeyIndexStatus.Active &&
            key.KeyAttributes is [ContactField, TenantField]);

    /// <summary>Contact gate confirms the standard parent Account relation and active state used for tenant isolation.</summary>
    private static bool ContactMetadata(EntityMetadata metadata) =>
        metadata.LogicalName == Contact &&
        HasLookupTarget(metadata, "parentcustomerid", Account, required: false) &&
        HasChoice(metadata, "statecode", 0, 1) &&
        HasString(metadata, "fullname", 120);

    /// <summary>精確檢查字串欄位型別與長度，不接受未發布欄、較短欄或其他型別。</summary>
    private static bool HasString(EntityMetadata entity, string name, int maxLength) =>
        entity.Attributes?.OfType<StringAttributeMetadata>().SingleOrDefault(attribute => attribute.LogicalName == name)
            is { MaxLength: var length } && length >= maxLength;

    /// <summary>精確檢查唯一 Lookup target 及 RequiredLevel，避免跨實體或錯誤關聯。</summary>
    private static bool HasLookup(EntityMetadata entity, string name, string target, bool required) =>
        entity.Attributes?.OfType<LookupAttributeMetadata>().SingleOrDefault(attribute => attribute.LogicalName == name)
            is { Targets: { Length: 1 } targets, RequiredLevel: { Value: var level } } &&
        targets[0] == target && level == (required ? AttributeRequiredLevel.ApplicationRequired : AttributeRequiredLevel.None);

    /// <summary>接受標準 Contact 多目標 parentcustomerid，但要求其支援 Account 並保持選填。</summary>
    private static bool HasLookupTarget(EntityMetadata entity, string name, string target, bool required) =>
        entity.Attributes?.OfType<LookupAttributeMetadata>().SingleOrDefault(attribute => attribute.LogicalName == name)
            is { Targets: { Length: > 0 } targets, RequiredLevel: { Value: var level } } &&
        targets.Contains(target, StringComparer.Ordinal) &&
        level == (required ? AttributeRequiredLevel.ApplicationRequired : AttributeRequiredLevel.None);

    /// <summary>確認 Choice 欄位及所需數值都存在；不把未知值或本機 Boolean 映射成員工權限。</summary>
    private static bool HasChoice(EntityMetadata entity, string name, params int[] values)
    {
        var attribute = entity.Attributes?.OfType<EnumAttributeMetadata>()
            .SingleOrDefault(candidate => candidate.LogicalName == name);
        return attribute?.OptionSet?.Options is { } options &&
            values.All(value => options.Any(option => option.Value == value));
    }
}
