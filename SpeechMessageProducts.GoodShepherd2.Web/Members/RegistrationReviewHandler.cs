/*
檔案整體說明
目的與定位：G1-7 的 C-049 註冊送審轉接。從已確認的正式草稿交給 F9 建案與 F5 發送。
主要功能與流程：先用固定四欄鍵讀回原事件，再以草稿列版本保留一次建立資格。
F9 確認並關聯後，如原草稿只有一個已綁定候選，先核對現行綁定並向原綁定者發純文字提醒。固定教會及 Channel 下另讀取有界的 F8 候選。逐一用 F9 確認 LINE 綁定
與正式 Contact，重新檢查 F8 教會級 Update。F5 發送使用正式審核 ID 衍生的穩定鍵。
使用邊界與維護：只借用 Host 的固定組織租約、F9、F8 和 F5。名冊完成並歸還 SDK 租約後
才逐筆授權，所有卡片、明文憑證及收件人只在本次作業存續。失敗交既有診斷及原案對帳。
超過收件候選上限、跨界、重複識別或配發改變會停止發送。重送僅確認原案，不重發卡片。會友卡的 LIFF 導引只帶原單正式 ID，原決定按鈕、憑證與 F5 規則維持。
不持有連線、計時器、佇列或跨請求狀態，沒有自行重試送訊或重生憑證的路徑。
*/
using System.Buffers;
using LineMessagingProcessor.Core.Gateway;
using Line.Messaging;
using ToolUtilityNameSpace.Diagnostics;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Access;
using SpeechMessage.Approvals;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Registration;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;

namespace SpeechMessageProducts.GoodShepherd2.Web.Members;

/// <summary>使用單一正式草稿事件協調建案、關聯及即時收件授權。租約和傳輸各由既有服務擁有。</summary>
internal sealed class RegistrationReviewHandler(IApprovalService approvals, IApprovalActorResolver actors, IAccessPolicy access,
    ILinePushGateway gateway, MenuJobChannelAuthority authority, SchedulingOptions deployment, ExceptionDiagnostics diagnostics, LiffOptions? liff = null)
{
    /// <summary>F9 持久事件用途。組合根以此排除通用決定，保存終態須由會友註冊專用交易完成。</summary>
    internal const string ApprovalType = "memberregistration";

    /// <summary>會友註冊審核的固定 F8 功能，授權只接受教會級 Update。</summary>
    internal const string Feature = "memberregistration_review";
    private const int MaximumCandidates = 128;
    private static readonly SearchValues<char> LiffSuffix = SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_-");

    /// <summary>
    /// 每份草稿只能由已確認保留的請求建案。舊案或並行拒重只讀回原關聯，
    /// 未知結果由呼叫端以同一草稿續辦。卡片只在已確認關聯後交給當次發送流程。
    /// </summary>
    internal async Task SubmitAsync(RegistrationDraftSubmission submission, LiffIdentity identity,
        PendingRegistration review, Guid draftId, CancellationToken ct)
    {
        var request = new ApprovalRequest(ApprovalType, review.Scope.ChurchId, "new_memberdraft",
            draftId, "會友註冊待審", [], [], TimeSpan.FromDays(1), Feature);
        var prior = submission.RecoverApproval(review.Scope, identity, review, request, ct) ?? throw InvalidScope();
        if (prior.ApprovalId.HasValue)
            return;
        if (submission.ReserveApprovalCreate(review.Scope, identity, review, draftId, ct) != true)
        {
            _ = submission.RecoverApproval(review.Scope, identity, review, request, ct) ?? throw InvalidScope();
            return;
        }

        ApprovalCard card;
        try
        {
            card = await approvals.CreateAsync(request, ct).ConfigureAwait(false);
        }
        catch (ApprovalEventAlreadyExistsException)
        {
            var original = submission.RecoverApproval(review.Scope, identity, review, request, ct);
            if (original?.ApprovalId is null)
                throw;
            return;
        }

        var link = submission.LinkApproval(review.Scope, identity, review, request, card.ApprovalId, ct);
        if (link?.ApprovalId != card.ApprovalId)
            throw InvalidScope();

        var scope = new JobScope(GoodShepherd2Product.Name, deployment.OrganizationId, review.Scope.ChurchId);
        await NotifyOriginalBindingAsync(submission, identity, review, scope, draftId, card.ApprovalId, ct).ConfigureAwait(false);
        var roster = authority.WithCurrentChannel(scope, review.Scope.ChannelId,
            (service, channel, token) => new RecipientRoster(channel, ReadCandidates(service, review.Scope.ChurchId, token)), ct)
            ?? throw InvalidScope();
        var recipients = await AuthorizeRecipientsAsync(roster.Members, scope, roster.Channel, card.ApprovalId, ct)
            .ConfigureAwait(false);
        if (recipients.Count == 0)
            return;

        if (authority.ResolveCurrent(scope, ct) != roster.Channel)
            throw InvalidScope();
        var pushScope = new PushScope(scope.Product, roster.Channel.MessagingKey, review.Scope.ChurchId, "", null);
        var messages = card.Messages;
        AddSelectionLink(messages, card.ApprovalId, liff);
        var result = await gateway.SendAsync(pushScope, recipients, messages, MessageCategory.Transactional,
            $"member-registration-review:{card.ApprovalId:N}", ct).ConfigureAwait(false);
        if (result.RequiresReconciliation || result.RejectedReason != PushRejectedReason.None ||
            result.AcceptedRecipientCount != recipients.Count)
            throw new InvalidOperationException("註冊審核卡發送需要對帳。");
    }

    /// <summary>只在已驗部署的 LIFF 應用加入明選導引。原卡決定按鈕與憑證只留在原 Flex。</summary>
    internal static void AddSelectionLink(IReadOnlyList<ISendMessage> messages, Guid approvalId, LiffOptions? options)
    {
        if (approvalId == Guid.Empty || options is not { IsConfigured: true, LiffId: { Length: >= 3 and <= 128 } id } ||
            !id.StartsWith(options.LoginChannelId + "-", StringComparison.Ordinal))
            return;

        var suffix = id.AsSpan(options.LoginChannelId.Length + 1);
        if (suffix.IsEmpty || suffix.ContainsAnyExcept(LiffSuffix))
            return;
        if (messages is [FlexMessage { Contents: BubbleContainer { Footer: { } footer } }])
        {
            footer.Contents.Insert(0, new ButtonComponent(new UriTemplateAction("選擇會友",
                $"https://liff.line.me/{id}/admin?review={approvalId:D}")));
        }
    }

    /// <summary>
    /// 以原案唯一候選找回當前同教會綁定，提醒只包含固定文字。真正通知故障交共用診斷，
    /// 原審核單保留，當次仍可通知行政同工。重送沿原案讀回流程，沒有第二次推送。
    /// </summary>
    private async Task NotifyOriginalBindingAsync(RegistrationDraftSubmission submission, LiffIdentity identity,
        PendingRegistration review, JobScope scope, Guid draftId, Guid approvalId, CancellationToken ct)
    {
        try
        {
            if (submission.ReadSingleReviewCandidateForNotice(identity, review, draftId, approvalId, ct) is not Guid contactId)
                return;
            var recipient = authority.WithCurrentChannel(scope, review.Scope.ChannelId, (service, channel, token) =>
                ReadOriginalBinding(service, review.Scope.ChurchId, contactId, review.LineUserId, channel, token), ct);
            if (recipient is null)
                return;

            var actor = await actors.ResolveAsync(approvalId, recipient.Channel.MessagingKey, recipient.LineUserId, ct)
                .ConfigureAwait(false);
            if (actor is null)
                return;
            if (actor.ContactId != contactId || actor.TenantId != scope.TenantId || actor.Product != scope.Product)
                throw InvalidScope();
            if (authority.ResolveCurrent(scope, ct) != recipient.Channel)
                return;

            var pushScope = new PushScope(scope.Product, recipient.Channel.MessagingKey, review.Scope.ChurchId, "", null);
            var notice = new TextMessage("您的會友資料有一筆待審的綁定申請。若您不認得此申請，請聯絡教會行政同工。");
            var result = await gateway.SendAsync(pushScope, [recipient.LineUserId], [notice], MessageCategory.Transactional,
                $"member-binding-review-notice:{approvalId:N}", ct).ConfigureAwait(false);
            if (result.RequiresReconciliation || result.RejectedReason != PushRejectedReason.None ||
                result.AcceptedRecipientCount != 1)
                throw new InvalidOperationException("原綁定提醒發送需要對帳。");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception failure)
        {
            diagnostics.Report(failure, "GoodShepherd2.Registration.OriginalBindingNotice", ct);
        }
    }

    /// <summary>只讀候選正式識別在授權教會的有效綁定，原申請主體自己送審時無換綁提醒。</summary>
    private static OriginalBindingRecipient? ReadOriginalBinding(IOrganizationService service, Guid church, Guid contactId,
        string applicant, MenuJobChannel channel, CancellationToken ct)
    {
        var query = new QueryExpression("contact")
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("parentcustomerid", "statecode", "new_lineid")
        };
        query.Criteria.AddCondition("contactid", ConditionOperator.Equal, contactId);
        query.Criteria.AddCondition("parentcustomerid", ConditionOperator.Equal, church);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is null || rows.MoreRecords || rows.Entities.Count > 1)
            throw InvalidScope();
        if (rows.Entities.Count == 0)
            return null;
        var row = rows.Entities[0];
        if (row is not { LogicalName: "contact" } || row.Id != contactId ||
            row.GetAttributeValue<EntityReference>("parentcustomerid") is not { LogicalName: "account", Id: var owner } ||
            owner != church || row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 })
            throw InvalidScope();
        if (!row.Attributes.TryGetValue("new_lineid", out var binding) || binding is null || Equals(binding, applicant))
            return null;
        if (binding is not string line || !ValidLineUser(line))
            throw InvalidScope();
        return new OriginalBindingRecipient(channel, line);
    }

    /// <summary>當次提醒保留的 Channel 與 LINE 主體，SDK 歸還後短暫交給 F9 重驗。</summary>
    private sealed record OriginalBindingRecipient(MenuJobChannel Channel, string LineUserId)
    {
        /// <summary>避免診斷意外展開 LINE 主體。</summary>
        public override string ToString() => nameof(OriginalBindingRecipient);
    }

    /// <summary>
    /// 對已脫離 SDK 租約的候選，以同教會的 F9 Actor 及 F8 功能重驗。
    /// 權限或綁定已撤回只排除該候選，權威識別前後矛盾時停止整批。
    /// </summary>
    internal async Task<IReadOnlyList<string>> AuthorizeRecipientsAsync(IReadOnlyList<MenuJobMember> candidates,
        JobScope scope, MenuJobChannel channel, Guid approvalId, CancellationToken ct)
    {
        if (scope.Product != GoodShepherd2Product.Name || scope.OrganizationId != deployment.OrganizationId ||
            scope.TenantId is not Guid church || church == Guid.Empty || approvalId == Guid.Empty || candidates.Count > MaximumCandidates)
            throw InvalidScope();

        var recipients = new List<string>(candidates.Count);
        var dataScope = new DataScope(church, null, null);
        foreach (var member in candidates)
        {
            ct.ThrowIfCancellationRequested();
            var actor = await actors.ResolveAsync(approvalId, channel.MessagingKey, member.UserId, ct).ConfigureAwait(false);
            if (actor is null)
                continue;
            if (actor.ContactId != member.ContactId || actor.TenantId != church || actor.Product != scope.Product)
                throw InvalidScope();
            var decision = await access.AuthorizeAsync(actor, Feature, AccessOperation.Update, dataScope, ct).ConfigureAwait(false);
            if (decision is { Allowed: true, Scope: ScopeLevel.Tenant })
                recipients.Add(member.UserId);
        }
        return recipients.AsReadOnly();
    }

    /// <summary>
    /// 只讀與有效教會級功能權限相連的 Contact 正式識別及 LINE 綁定。關聯投影只以同一正式 Contact 去重，
    /// 完整結果仍須檢查重複正式 ID、重複 LINE 綁定及教會範圍。
    /// </summary>
    internal static IReadOnlyList<MenuJobMember> ReadCandidates(IOrganizationService service, Guid church, CancellationToken ct)
    {
        var query = new QueryExpression("contact")
        {
            TopCount = MaximumCandidates + 1,
            Distinct = true,
            ColumnSet = new ColumnSet("contactid", "parentcustomerid", "statecode", "new_lineid")
        };
        query.Criteria.AddCondition("parentcustomerid", ConditionOperator.Equal, church);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        query.Criteria.AddCondition("new_lineid", ConditionOperator.NotNull);
        query.AddOrder("contactid", OrderType.Ascending);
        var assignment = query.AddLink("new_roleassignment", "contactid", "new_contactid", JoinOperator.Inner);
        assignment.LinkCriteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        var role = assignment.AddLink("new_role", "new_roleid", "new_roleid", JoinOperator.Inner);
        role.LinkCriteria.AddCondition("new_tenantid", ConditionOperator.Equal, church);
        role.LinkCriteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        var permission = role.AddLink("new_rolepermission", "new_roleid", "new_roleid", JoinOperator.Inner);
        permission.LinkCriteria.AddCondition("new_feature", ConditionOperator.Equal, Feature);
        permission.LinkCriteria.AddCondition("new_operation", ConditionOperator.Equal, 100000000 + (int)AccessOperation.Update);
        permission.LinkCriteria.AddCondition("new_scope", ConditionOperator.Equal, 100000000 + (int)ScopeLevel.Tenant);
        permission.LinkCriteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is null || rows.MoreRecords || rows.Entities.Count > MaximumCandidates)
            throw InvalidScope();

        var contactIds = new HashSet<Guid>();
        var lineIds = new HashSet<string>(StringComparer.Ordinal);
        var members = new List<MenuJobMember>(rows.Entities.Count);
        foreach (var row in rows.Entities)
        {
            if (row is not { LogicalName: "contact" } || !row.Attributes.TryGetValue("contactid", out var identity) || identity is not Guid id ||
                id == Guid.Empty || (row.Id != Guid.Empty && row.Id != id) || !contactIds.Add(id) ||
                row.GetAttributeValue<EntityReference>("parentcustomerid") is not { LogicalName: "account", Id: var owner } ||
                owner != church || row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
                row.GetAttributeValue<string>("new_lineid") is not { } line || !ValidLineUser(line) || !lineIds.Add(line))
                throw InvalidScope();
            members.Add(new MenuJobMember(id, line));
        }
        return members.AsReadOnly();
    }

    /// <summary>判斷 canonical LINE 主體格式，尚須以 F9 及 F5 驗證目前歸屬。</summary>
    private static bool ValidLineUser(string value) =>
        value is { Length: 33 } && value[0] == 'U' &&
        value.Skip(1).All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');

    /// <summary>同輪候選的純值投影，傳出後已歸還原 SDK 租約。</summary>
    private sealed record RecipientRoster(MenuJobChannel Channel, IReadOnlyList<MenuJobMember> Members);

    /// <summary>固定拒絕原因不含草稿內容、憑證、收件人或跨教會資訊。</summary>
    private static InvalidOperationException InvalidScope() => new("無法確認註冊審核的原作業或收件範圍。");
}
