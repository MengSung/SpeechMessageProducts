/*
 * 檔案整體說明
 * 目的與定位：讓好牧人開通審核的 F9 查詢依賴固定的平台 account 與 T00，而非教會的名額。
 * 主要功能與流程：先確認固定平台及有效的 T00 數字頻道設定，再以正式案件 ID 讀取同產品的權威案件版本，核對已驗來源 Channel，僅在平台帳戶內解析唯一啟用的審核人 Contact。F9 另執行即時 F8 授權；只有已確認的同案補件會提供舊卡結果。帳戶核對也供 C-029 獨立核驗事件使用。
 * 使用邊界與維護：平台帳戶與 T00 只能由 Host 組裝提供。來源使用已驗簽的 Webhook，Contact 與案件資料不快取或發布給外部。每個查詢重驗實際返回的正式身分與範圍。
 * 資源與驗證：同步 SDK 由 F9 操作借出，返回後由該操作釋放。前後尊重取消，資料重複與真正 SDK 故障原樣交 F9 診斷與租約管理。離線測試使用合成 SDK，驗證跨範圍拒絕、舊版本拒絕及來源解析。
 */
using LineMessagingProcessor.AspNetCore.Webhooks;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Access;
using SpeechMessage.Approvals;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>限制 F9 一般開通審核的案件、平台及來源 Channel，權限則由即時 F8 決定。</summary>
internal sealed class PlatformApprovalScopePolicy(Guid platformAccountId, string platformChannelId) : IApprovalTypedScopePolicy
{
    private const string Account = "account";
    private const string Application = "new_tenantapplication";
    private const string Contact = "contact";

    /// <summary>依部署指定的非空 account 分流。即使 T00 設定無效，仍辨識平台帳戶，避免退回教會授權。</summary>
    public bool IsPlatformTenant(Guid tenantId) => platformAccountId != Guid.Empty && tenantId == platformAccountId;

    /// <summary>平台作業還須具備有效 T00 頻道，缺少時在查詢或憑證處理前拒絕。</summary>
    private bool IsConfiguredPlatformTenant(Guid tenantId) =>
        IsPlatformTenant(tenantId) && WebhookOptions.IsValidChannelId(platformChannelId);

    /// <summary>建立卡片前驗證固定用途與目前案件版本，確認案件仍待審。</summary>
    public Task<bool> ValidatePlatformCreateAsync(IOrganizationService service, ApprovalRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsConfiguredPlatformTenant(request.TenantId) || request.ApproverFeature != GoodShepherd2OnboardingFeatures.Review ||
            !VerificationEventType.TryParseReview(request.Type, out int version))
            return Task.FromResult(false);
        Entity? row = ReadCase(service, request.SubjectEntity, request.SubjectId, cancellationToken);
        return Task.FromResult(row is not null && HasVersion(row, version) &&
            row.GetAttributeValue<OptionSetValue>("new_appstatus")?.Value is 100000001 or 100000002 &&
            IsActiveTestPlatform(service, platformAccountId, cancellationToken));
    }

    /// <summary>只在固定 T00 與平台 account 之內解析唯一有效 Contact。案件內容版本由決定步驟重驗。</summary>
    public Task<Actor?> ResolvePlatformActorAsync(IOrganizationService service, Guid tenantId, string approvalType, string subjectEntity,
        Guid subjectId, string verifiedChannelKey, string verifiedSourceLineUserId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsConfiguredPlatformTenant(tenantId) ||
            !string.Equals(verifiedChannelKey, platformChannelId, StringComparison.Ordinal) ||
            !VerificationEventType.TryParseReview(approvalType, out _) ||
            ReadCase(service, subjectEntity, subjectId, cancellationToken) is null ||
            !IsActiveTestPlatform(service, platformAccountId, cancellationToken)) return Task.FromResult<Actor?>(null);

        var query = new QueryExpression(Contact) { TopCount = 2, ColumnSet = new ColumnSet("statecode", "parentcustomerid", "new_lineid") };
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        query.Criteria.AddCondition("parentcustomerid", ConditionOperator.Equal, platformAccountId);
        query.Criteria.AddCondition("new_lineid", ConditionOperator.Equal, verifiedSourceLineUserId);
        Entity? row = ReadUnique(service, query, cancellationToken);
        Actor? actor = IsPlatformContact(row) && row!.GetAttributeValue<string>("new_lineid") == verifiedSourceLineUserId
            ? new Actor(row.Id, platformAccountId, GoodShepherd2Product.Name) : null;
        return Task.FromResult(actor);
    }

    /// <summary>消耗操作憑證前重新核對案件版本、平台與 Contact，防止轉移或撤銷後繼續處理。</summary>
    public async Task<bool> ValidatePlatformDecisionAsync(IOrganizationService service, Guid tenantId, string approvalType,
        string subjectEntity, Guid subjectId, Actor actor, CancellationToken cancellationToken) =>
        await ValidateTypedPlatformDecisionAsync(service, tenantId, approvalType, subjectEntity, subjectId, actor,
            cancellationToken).ConfigureAwait(false) == ApprovalTypedDispatchStatus.Ready;

    /// <summary>完整核對平台及審核人後，再區分同案內容已更新。缺版本或來源資格不符時不公開舊卡分類。</summary>
    public Task<ApprovalTypedDispatchStatus> ValidateTypedPlatformDecisionAsync(IOrganizationService service, Guid tenantId,
        string approvalType, string subjectEntity, Guid subjectId, Actor actor, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsConfiguredPlatformTenant(tenantId) || actor.TenantId != tenantId ||
            actor.Product != GoodShepherd2Product.Name || actor.ContactId == Guid.Empty ||
            !VerificationEventType.TryParseReview(approvalType, out int version))
            return Task.FromResult(ApprovalTypedDispatchStatus.Forbidden);
        Entity? row = ReadCase(service, subjectEntity, subjectId, cancellationToken);
        if (row is null || !row.Attributes.TryGetValue("new_reviewversion", out object? value) ||
            value is not int publishedVersion || publishedVersion < version ||
            !IsActiveTestPlatform(service, platformAccountId, cancellationToken))
            return Task.FromResult(ApprovalTypedDispatchStatus.Forbidden);

        Entity contact = service.Retrieve(Contact, actor.ContactId, new ColumnSet("statecode", "parentcustomerid"));
        cancellationToken.ThrowIfCancellationRequested();
        if (contact.Id != actor.ContactId || !IsPlatformContact(contact))
            return Task.FromResult(ApprovalTypedDispatchStatus.Forbidden);
        return Task.FromResult(publishedVersion == version
            ? ApprovalTypedDispatchStatus.Ready : ApprovalTypedDispatchStatus.StaleVersion);
    }

    /// <summary>以本產品及正式案件 ID 查詢，並核對 SDK 實際回傳的完整身分。</summary>
    private static Entity? ReadCase(IOrganizationService service, string subjectEntity, Guid subjectId, CancellationToken ct)
    {
        if (subjectEntity != Application || subjectId == Guid.Empty) return null;
        var query = new QueryExpression(Application) { TopCount = 2, ColumnSet = new ColumnSet("statecode", "new_product", "new_reviewversion", "new_appstatus") };
        query.Criteria.AddCondition("new_tenantapplicationid", ConditionOperator.Equal, subjectId);
        query.Criteria.AddCondition("new_product", ConditionOperator.Equal, GoodShepherd2Product.Name);
        Entity? row = ReadUnique(service, query, ct);
        return row is not null && row.Id == subjectId && IsActive(row) &&
            row.GetAttributeValue<string>("new_product") == GoodShepherd2Product.Name ? row : null;
    }

    /// <summary>只接納唯一且身分完整的候選，多筆或分頁結果按資料故障處理。</summary>
    private static Entity? ReadUnique(IOrganizationService service, QueryExpression query, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        EntityCollection rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is null || rows.MoreRecords || rows.Entities.Count > 1)
            throw new InvalidOperationException("Ambiguous platform approval data.");
        Entity? row = rows.Entities.SingleOrDefault();
        if (row is not null && (row.Id == Guid.Empty || row.LogicalName != query.EntityName))
            throw new InvalidOperationException("Invalid platform approval identity.");
        return row;
    }

    /// <summary>從呼叫端借用的 SDK 即時核對正式 account、啟用狀態和測試標記，供平台審核及核驗共用。</summary>
    internal static bool IsActiveTestPlatform(IOrganizationService service, Guid platformAccountId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Entity row = service.Retrieve(Account, platformAccountId, new ColumnSet("statecode", "new_istenant", "new_istesttenant"));
        ct.ThrowIfCancellationRequested();
        return row is not null && row.Id == platformAccountId && row.LogicalName == Account && IsActive(row) &&
            row.GetAttributeValue<OptionSetValue>("new_istenant")?.Value == 100000001 &&
            row.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value == 100000001;
    }

    /// <summary>審核 Contact 必須屬於固定平台且仍啟用。</summary>
    private bool IsPlatformContact(Entity? row) => row?.LogicalName == Contact && IsActive(row) &&
        row.GetAttributeValue<EntityReference>("parentcustomerid") is { LogicalName: Account } parent && parent.Id == platformAccountId;

    /// <summary>只接受 D365 正式啟用選項。</summary>
    private static bool IsActive(Entity row) => row.GetAttributeValue<OptionSetValue>("statecode")?.Value == 0;

    /// <summary>從 SDK 欄位讀回整數並比對建卡版本，缺欄不沿用目前資料。</summary>
    private static bool HasVersion(Entity row, int version) =>
        row.Attributes.TryGetValue("new_reviewversion", out object? value) && value is int authoritative && authoritative == version;
}
