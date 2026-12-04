/*
 * 檔案整體說明
 * 目的與定位：供好牧人開通案的 F5 轉接器檢查平台推播的案件與完整收件人名單。
 * 主要功能與流程：初次發卡從固定測試平台列舉有界的有效 Contact，完成身分與重複檢查才交 F8 驗權，依 LINE ID 穩定排序完整名單。發送前另以目前案件核對申請人及名單內的營運者。駁回通知只允許當案單一申請人。
 * 使用邊界與維護：識別只在當次推播驗證內使用。固定 T00 缺少有效數字頻道時不借 SDK。外教會、遺漏名單、重複列或未授權成員使整批失敗。驗證成功後仍由 F5 持有發送與稽核責任。
 * 資源與驗證：本檔借用固定組織的單次 SDK 租約，只帶正式 Contact 主鍵及必要的 LINE ID 離開讀取階段。先歸還租約再等候 F8 即時授權，
 * 避免同一操作占用兩個租約。查詢失敗時保留原始錯誤或取消，次要清理錯誤交 Host 診斷。歸還單獨失敗即停止發布結果。
 * 呼叫者應在借用發送租約前完成此驗證。合成測試確認案件、教會範圍與租約釋放順序。
 */
using Microsoft.Xrm.Sdk;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using LineMessagingProcessor.AspNetCore.Webhooks;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>由伺服器的業務事件決定平台收件人需要滿足的資格。</summary>
internal enum PlatformRecipientRule
{
    /// <summary>各收件人須為當案申請人或經 F8 核准的營運者。</summary>
    ApplicantOrOperator,
    /// <summary>所有收件人皆須是經 F8 核准的營運者，包括身兼當案申請人的帳號。</summary>
    OperatorsOnly,
    /// <summary>僅限當案申請人一人，營運角色不能替代案件身分。</summary>
    ApplicantOnly
}

/// <summary>檢查同一平台案件的全部收件人，每個人只能是該案申請人或有效的營運審核者。</summary>
internal sealed class PlatformReviewRecipients(Guid platformAccountId, string platformChannelId,
    IDataverseConnectionManager manager, ExceptionDiagnostics diagnostics, Guid? organizationId = null)
{
    private const string CaseEntity = "new_tenantapplication";
    private const int MaxRecipients = 64;

    /// <summary>從 Host 的固定測試平台取得初次發卡人選。拒絕不完整名單，且只在全部查核完成後回傳唯讀結果。</summary>
    internal async Task<IReadOnlyList<string>> ListOperatorsAsync(IReviewOperatorRoster roster, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (platformAccountId == Guid.Empty || !WebhookOptions.IsValidChannelId(platformChannelId))
            return [];

        var candidates = ReadWithLease(service => ReadRosterCandidates(service, ct), ct);
        var operators = new List<string>(candidates.Count);
        foreach (var candidate in candidates)
        {
            ct.ThrowIfCancellationRequested();
            if (await roster.IsOperatorAsync(candidate.Id, ct).ConfigureAwait(false))
                operators.Add(candidate.UserId);
        }
        ct.ThrowIfCancellationRequested();
        operators.Sort(StringComparer.Ordinal);
        return operators.AsReadOnly();
    }

    /// <summary>在短期租約內完整核對固定平台候選，只交付正式主鍵及 LINE ID，不保留 SDK 列。</summary>
    private List<(Guid Id, string UserId)> ReadRosterCandidates(IOrganizationService service, CancellationToken ct)
    {
        if (!PlatformApprovalScopePolicy.IsActiveTestPlatform(service, platformAccountId, ct))
            return [];

        var query = PlatformContactsQuery(MaxRecipients);
        query.Criteria.AddCondition("new_lineid", ConditionOperator.NotNull);
        EntityCollection rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is null || rows.MoreRecords || rows.Entities.Count > MaxRecipients)
            throw new InvalidOperationException("The platform operator candidate list is incomplete.");

        var identities = new HashSet<Guid>();
        var lineIds = new HashSet<string>(StringComparer.Ordinal);
        var candidates = new List<(Guid Id, string UserId)>(rows.Entities.Count);
        foreach (Entity contact in rows.Entities)
        {
            if (!TryReadPlatformContact(contact, out var userId) || !identities.Add(contact.Id) || !lineIds.Add(userId))
                throw new InvalidOperationException("The platform operator candidate list contains inconsistent identities.");
            candidates.Add((contact.Id, userId));
        }
        return candidates;
    }

    /// <summary>只讓固定平台與有效的 T00 數字頻道組合進入驗證，且每次需有正式開通案。</summary>
    internal bool IsPlatformScope(Guid tenantId, string channelId, Guid applicationId) =>
        platformAccountId != Guid.Empty && tenantId == platformAccountId &&
        WebhookOptions.IsValidChannelId(platformChannelId) && string.Equals(platformChannelId, channelId, StringComparison.Ordinal) &&
        applicationId != Guid.Empty;

    /// <summary>確認固定平台仍是啟用的測試帳戶。供 F5 的品牌與測試旗標檢查使用。</summary>
    internal bool IsActiveTestPlatform(Guid tenantId, CancellationToken ct) =>
        tenantId == platformAccountId && tenantId != Guid.Empty &&
        ReadWithLease(service => PlatformApprovalScopePolicy.IsActiveTestPlatform(service, platformAccountId, ct), ct);

    /// <summary>驗證整批名單。讀回租約於 F8 借用另一租約前歸還，取消時停止查核且不核發收件資格。</summary>
    internal async Task<bool> AreAuthorizedAsync(IReviewOperatorRoster roster,
        Guid tenantId, string channelId, Guid applicationId, IReadOnlyList<string> recipients, CancellationToken ct,
        PlatformRecipientRule rule = PlatformRecipientRule.ApplicantOrOperator)
    {
        ct.ThrowIfCancellationRequested();
        if (!IsPlatformScope(tenantId, channelId, applicationId) || recipients.Count is < 1 or > MaxRecipients)
            return false;
        var remaining = new HashSet<string>(StringComparer.Ordinal);
        foreach (string userId in recipients)
            if (!ValidUserId(userId) || !remaining.Add(userId)) return false;

        var contactIds = ReadWithLease(service => ReadOperatorContacts(service, applicationId, remaining, rule, ct), ct);
        ct.ThrowIfCancellationRequested();
        if (contactIds is null) return false;
        foreach (Guid contactId in contactIds)
        {
            ct.ThrowIfCancellationRequested();
            if (!await roster.IsOperatorAsync(contactId, ct).ConfigureAwait(false)) return false;
        }

        ct.ThrowIfCancellationRequested();
        return true;
    }

    /// <summary>借用一次 SDK 核對權威案件與完整名單，只回傳仍須由 F8 驗權的正式 Contact 主鍵。</summary>
    private HashSet<Guid>? ReadOperatorContacts(IOrganizationService service, Guid applicationId,
        HashSet<string> remaining, PlatformRecipientRule rule, CancellationToken ct)
    {
        // 固定設定只識別平台帳戶。即使名單只有本案申請人，也須先確認帳戶仍可用於測試發送。
        if (!PlatformApprovalScopePolicy.IsActiveTestPlatform(service, platformAccountId, ct))
            return null;

        var caseQuery = new QueryExpression(CaseEntity)
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_product", "statecode", "new_applicantlineid")
        };
        caseQuery.Criteria.AddCondition("new_tenantapplicationid", ConditionOperator.Equal, applicationId);
        caseQuery.Criteria.AddCondition("new_product", ConditionOperator.Equal, GoodShepherd2Product.Name);
        EntityCollection cases = service.RetrieveMultiple(caseQuery);
        ct.ThrowIfCancellationRequested();
        if (cases is null || cases.MoreRecords || cases.Entities.Count != 1) return null;
        Entity application = cases.Entities[0];
        if (application.LogicalName != CaseEntity || application.Id != applicationId || !IsActive(application) ||
            application.GetAttributeValue<string>("new_product") != GoodShepherd2Product.Name ||
            application.GetAttributeValue<string>("new_applicantlineid") is not { } applicant || !ValidUserId(applicant))
            return null;

        if (rule == PlatformRecipientRule.ApplicantOnly)
            return remaining.Count == 1 && remaining.Contains(applicant) ? [] : null;
        if (rule == PlatformRecipientRule.ApplicantOrOperator) remaining.Remove(applicant);
        if (remaining.Count == 0) return [];
        var operatorQuery = PlatformContactsQuery(remaining.Count);
        operatorQuery.Criteria.AddCondition("new_lineid", ConditionOperator.In, remaining.Cast<object>().ToArray());
        EntityCollection contacts = service.RetrieveMultiple(operatorQuery);
        ct.ThrowIfCancellationRequested();
        if (contacts is null || contacts.MoreRecords || contacts.Entities.Count != remaining.Count) return null;

        var contactIds = new HashSet<Guid>();
        foreach (Entity contact in contacts.Entities)
        {
            if (!TryReadPlatformContact(contact, out var userId) || !contactIds.Add(contact.Id) || !remaining.Remove(userId))
                return null;
        }
        return contactIds;
    }

    /// <summary>共用固定平台 Contact 小型投影，保留一筆哨兵偵測不完整清單。</summary>
    private QueryExpression PlatformContactsQuery(int maximum)
    {
        var query = new QueryExpression("contact")
        {
            TopCount = maximum + 1,
            ColumnSet = new ColumnSet("new_lineid", "parentcustomerid", "statecode")
        };
        query.Criteria.AddCondition("parentcustomerid", ConditionOperator.Equal, platformAccountId);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        return query;
    }

    /// <summary>重驗 SDK 返回的正式 Contact 身分及啟用平台歸屬，不能只信任查詢條件。</summary>
    private bool TryReadPlatformContact(Entity? contact, out string userId)
    {
        userId = string.Empty;
        if (contact is null || contact.LogicalName != "contact" || contact.Id == Guid.Empty || !IsActive(contact) ||
            contact.GetAttributeValue<EntityReference>("parentcustomerid") is not { LogicalName: "account" } parent ||
            parent.Id != platformAccountId || contact.GetAttributeValue<string>("new_lineid") is not { } lineId ||
            !ValidUserId(lineId)) return false;
        userId = lineId;
        return true;
    }

    /// <summary>在同步讀取階段持有唯一 SDK 租約。先要求淘汰故障連線，再嘗試歸還。次要清理故障交共用告警，保留原始查詢結果或取消。</summary>
    private T ReadWithLease<T>(Func<IOrganizationService, T> read, CancellationToken ct)
    {
        var lease = manager.Acquire(ct);
        Exception? primary = null;
        try
        {
            var service = lease.Service;
            if (organizationId is Guid expected)
            {
                var identity = service.Execute(new WhoAmIRequest()) as WhoAmIResponse;
                ct.ThrowIfCancellationRequested();
                if (expected == Guid.Empty || identity?.OrganizationId != expected)
                    throw new InvalidOperationException("Platform recipient organization boundary mismatch.");
            }
            return read(service);
        }
        catch (Exception exception)
        {
            primary = exception;
            if (exception is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                try { lease.MarkFaulted(); }
                catch (Exception cleanup) { diagnostics.Report(cleanup, "GoodShepherd2.PlatformRecipients.Fault"); }
            }
            throw;
        }
        finally
        {
            try { lease.Dispose(); }
            catch (Exception cleanup) when (primary is not null)
            {
                diagnostics.Report(cleanup, "GoodShepherd2.PlatformRecipients.Release");
            }
        }
    }

    /// <summary>只有正式啟用選項才可參與收件人驗證。</summary>
    private static bool IsActive(Entity entity) => entity.GetAttributeValue<OptionSetValue>("statecode")?.Value == 0;

    /// <summary>檢查 LINE 使用者 ID 的長度與固定 ASCII 形狀，格式有效仍須比對權威名單。</summary>
    internal static bool ValidUserId(string? userId)
    {
        if (userId is not { Length: 33 } || userId[0] != 'U') return false;
        foreach (char character in userId.AsSpan(1))
            if (character is not (>= '0' and <= '9') and not (>= 'a' and <= 'f')) return false;
        return true;
    }
}
