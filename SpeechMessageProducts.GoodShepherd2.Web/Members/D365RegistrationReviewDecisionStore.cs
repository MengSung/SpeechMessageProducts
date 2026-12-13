/*
檔案整體說明
目的與定位：G1-7 固定 goodshepherd20 的會友註冊決定 owner，實作原 F9 卡與管理中心續辦的同案交易。
主要功能與流程：每次操作先驗固定產品／組織與教會級 F8 Update，再於固定組織及當前 Channel 的短期 D365 租約中重驗操作者、角色、原 F9、憑證（原卡路徑）、草稿、明選版次及 Contact。全部候選欄鍵必須符合目前已發布 metadata gate，之後才以單一 ExecuteTransactionRequest 提交 F9 CAS、Contact 綁定或建立、audit Create 及草稿終態／原續作 intent。交易確認或同原案讀回後，核准會友依原 OperationId 排入 F4 一般會友宮格工作；排程失敗向 Webhook 上層傳遞，讓原事件重送沿同鍵恢復。
使用邊界與維護：任何 metadata 欄鍵、已發布 option、RowVersion、Active key 或來源不符時，在 ExecuteTransaction 前拒絕。SDK 僅由 MenuJobChannelAuthority 借用並於 callback 完成後歸還；F4 只在租約歸還後呼叫。F4 提交用獨立 30 秒取消來源，避免 D365 已提交後由晚到的 Webhook 取消遺失工作；逾時將失敗交上層以原 F9／OperationId 重試。此類別不保存使用者、卡片憑證、個資或連線，不重送不明 D365 交易。已送交易若回覆遺失，只用原審核識別及原作業鍵開新租約唯讀對帳，不再次提交。正式結構仍由線 C 管理，本候選不建立或發布 D365 結構。
驗證方式：合成 SDK／DI 測試驗固定組織註冊、transaction request 的 CAS 與四個原子成員；LiveGS2 唯讀案例共用正式交易的結構檢查，交易另依授權清冊驗收，不把離線結果當成已發布結構讀回。
*/
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Access;
using SpeechMessage.Approvals;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd2.Web.Daily.Seed;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Members;

/// <summary>只處理原 F9 會友註冊用途的固定交易 owner，所有 D365 操作只在一次教會／Channel 租約內完成。</summary>
/// <param name="access">Host 擁有的 F8 權限來源，回應前與交易租約內都會重驗。</param>
/// <param name="authority">Host 擁有的固定組織及當前 Channel 租約 owner。</param>
/// <param name="deployment">不可由請求覆寫的產品與 D365 組織設定。</param>
/// <param name="clock">Host 持有的 UTC 時鐘。</param>
/// <param name="menuSets">Host 擁有的 F4 宮格工作入口；缺少可用持久排程時核准結果不回報完整。</param>
internal sealed class D365RegistrationReviewDecisionStore(IAccessPolicy access,
    MenuJobChannelAuthority authority, SchedulingOptions deployment, TimeProvider clock,
    IMenuSetService? menuSets = null)
    : IRegistrationReviewDecisionStore
{
    private const int ApprovalPending = 100000000;
    private const int ApprovalApproved = 100000001;
    private const int ApprovalRejected = 100000002;
    private const int DraftPendingReview = 100000001;
    private const int DraftRejected = 100000002;
    private const int DraftApproved = 100000003;

    private readonly IAccessPolicy access = access ?? throw new ArgumentNullException(nameof(access));
    private readonly MenuJobChannelAuthority authority = authority ?? throw new ArgumentNullException(nameof(authority));
    private readonly SchedulingOptions deployment = deployment is not null &&
        deployment.Product == GoodShepherd2Product.Name && deployment.OrganizationId == VerseSeedImporter.TestOrganizationId
            ? deployment
            : throw new InvalidOperationException("註冊決定 owner 僅允許固定 goodshepherd20 測試部署。");
    private readonly TimeProvider clock = clock ?? throw new ArgumentNullException(nameof(clock));
    private readonly IMenuSetService? menuSets = menuSets;

    /// <summary>接收原卡路徑的 verified Actor 與卡片 token，token 只在本次 hash 比對期間存在。</summary>
    public Task<RegistrationManualDecisionResult?> ConfirmOriginalCardAsync(Actor actor, ApprovalDecisionInput input,
        string channel, string subject, string eventId, CancellationToken ct) =>
        DecideAsync(actor, input.ApprovalId, input.Decision, input, channel, subject, eventId,
            selectionVersion: null, ct);

    /// <summary>沿管理中心既有 F6／F8 保護，續辦原案中同一審核人保存的明選。</summary>
    public async Task<RegistrationManualDecisionResult> ResumeAsync(Actor actor, Guid approvalId,
        long selectionVersion, ApprovalDecision decision, CancellationToken ct)
    {
        var result = await DecideAsync(actor, approvalId, decision, null, null, null, null, selectionVersion, ct).ConfigureAwait(false);
        return result ?? RegistrationManualDecisionResult.Forbidden;
    }

    /// <summary>以同一固定 owner 驗證範圍與明選，再在原 F9、Contact、audit 及草稿的單一交易中決定。</summary>
    private async Task<RegistrationManualDecisionResult?> DecideAsync(Actor actor, Guid approvalId,
        ApprovalDecision decision, ApprovalDecisionInput? input, string? messagingChannel, string? subject,
        string? eventId, long? selectionVersion, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (actor is null || actor.Product != GoodShepherd2Product.Name || actor.TenantId == Guid.Empty ||
            actor.ContactId == Guid.Empty || approvalId == Guid.Empty || !Enum.IsDefined(decision) ||
            input is not null && input.ApprovalId != approvalId || selectionVersion is <= 0 ||
            input is not null && (eventId is not { Length: >= 1 and <= 128 } || eventId.Any(char.IsControl)))
            return RegistrationManualDecisionResult.Forbidden;
        if (decision == ApprovalDecision.Approve && (menuSets is null or UnconfiguredMenuSetService))
            return RegistrationManualDecisionResult.Forbidden;
        var scope = new JobScope(GoodShepherd2Product.Name, deployment.OrganizationId, actor.TenantId);
        var channel = authority.ResolveCurrent(scope, ct);
        if (channel is null || messagingChannel is not null &&
            !string.Equals(channel.Value.MessagingKey, messagingChannel, StringComparison.Ordinal))
            return RegistrationManualDecisionResult.Forbidden;
        var currentChannel = channel.Value;
        var classification = authority.WithCurrentChannel(scope, currentChannel.Id, (service, current, token) =>
        {
            if (current != currentChannel)
                return null;
            var row = ReadApproval(service, approvalId, token);
            if (row is null || row.GetAttributeValue<EntityReference>("new_tenantid") is not
                { LogicalName: "account", Id: var owner } || owner != actor.TenantId)
                return new ApprovalClassification(false, false);
            return new ApprovalClassification(true,
                row.GetAttributeValue<string>("new_type") == RegistrationReviewHandler.ApprovalType);
        }, ct);
        if (classification is null || !classification.Exists)
            return RegistrationManualDecisionResult.Forbidden;
        if (!classification.IsRegistrationReview)
            return null;
        if (!await CanReviewAsync(actor, ct).ConfigureAwait(false))
            return RegistrationManualDecisionResult.Forbidden;

        bool transactionStarted = false;
        Guid committedOperationId = Guid.Empty;
        Guid? committedContactId = null;
        RegistrationManualDecisionResult finalResult;
        try
        {
            var result = authority.WithCurrentChannel(scope, currentChannel.Id, (service, current, token) =>
            {
                if (current != currentChannel || !CanReviewInCurrentTenant(service, actor, token))
                    return null;
                VerifyPublishedCapabilities(service, token);
                var approval = ReadApproval(service, approvalId, token);
                if (approval is null)
                    return null;
                if (approval.GetAttributeValue<string>("new_type") != RegistrationReviewHandler.ApprovalType)
                    return new DecisionResult(null);
                if (!ApprovalMatches(approval, actor, approvalId, clock.GetUtcNow()))
                    return null;
                if (input is not null && (!string.Equals(current.MessagingKey, messagingChannel, StringComparison.Ordinal) ||
                    !string.Equals(subject, ReadDraftLineUser(service, approval, actor.TenantId, current.Id, clock.GetUtcNow(), token), StringComparison.Ordinal) ||
                    !VerifyCardToken(approval, input.Token)))
                    return null;
                var persistedStatus = approval.GetAttributeValue<OptionSetValue>("new_status")?.Value;
                if (persistedStatus is ApprovalApproved or ApprovalRejected)
                {
                    var original = ReadCompletedDecisionIntent(service, approval, actor, decision, token);
                    return original is { } completed
                        ? new DecisionResult(RegistrationManualDecisionResult.Recovered,
                            completed.OperationId, completed.ContactId)
                        : null;
                }
                if (persistedStatus != ApprovalPending)
                    return null;
                long chosenVersion = selectionVersion ?? D365RegistrationDraftStore.ReadCurrentSelectionVersion(service,
                    new InviteScope(actor.TenantId, current.Id), approvalId, actor.ContactId, clock.GetUtcNow(), token) ?? 0;
                var selection = D365RegistrationDraftStore.ReadDecisionDraft(service,
                    new InviteScope(actor.TenantId, current.Id), approvalId, actor.ContactId,
                    chosenVersion,
                    clock.GetUtcNow(), token);
                if (selection is null || selection.Selection.SelectionVersion <= 0)
                    return null;
                if (input is not null && input.Decision != decision)
                    return null;
                committedOperationId = selection.Selection.OperationId;
                committedContactId = decision == ApprovalDecision.Approve
                    ? selection.Selection.ContactId ?? Guid.NewGuid()
                    : selection.Selection.ContactId;
                if (decision == ApprovalDecision.Reject)
                {
                    if (!ValidRejectReason(approval, input?.ReasonIndex, out var reason))
                        return null;
                    return new DecisionResult(Commit(service, actor, approval, selection, committedContactId, decision, reason,
                        eventId, () => transactionStarted = true, token), committedOperationId, committedContactId);
                }
                if (input?.ReasonIndex.HasValue == true)
                    return null;
                return new DecisionResult(Commit(service, actor, approval, selection, committedContactId, decision, null,
                    eventId, () => transactionStarted = true, token), committedOperationId, committedContactId);
            }, ct);
            if (result is null)
                return RegistrationManualDecisionResult.Forbidden;
            if (result.Value is null)
                return null;
            committedOperationId = result.OperationId;
            committedContactId = result.ContactId;
            if (result.Value == RegistrationManualDecisionResult.ReconciliationRequired && transactionStarted)
                finalResult = await Reconcile(scope, currentChannel.Id, actor, approvalId, committedOperationId,
                    committedContactId, decision).ConfigureAwait(false);
            else
                finalResult = result.Value.Value;
        }
        catch (OperationCanceledException) when (!transactionStarted)
        {
            throw;
        }
        catch when (transactionStarted)
        {
            // 執行結果不明時，不以新交易重送；以原審核 ID 和原草稿 operation key 唯讀對帳。
            finalResult = await Reconcile(scope, currentChannel.Id, actor, approvalId, committedOperationId,
                committedContactId, decision).ConfigureAwait(false);
        }

        if (decision == ApprovalDecision.Approve &&
            finalResult is RegistrationManualDecisionResult.Applied or RegistrationManualDecisionResult.Recovered)
            await ScheduleApprovedMenuIntentAsync(menuSets ?? throw new InvalidOperationException(
                "會友註冊核准後缺少持久 F4 宮格工作入口。"), currentChannel.Id, actor.TenantId,
                committedContactId, committedOperationId, decision).ConfigureAwait(false);
        return finalResult;
    }

    /// <summary>以核准決定的原作業鍵將正式 Contact 排入既有 F4 宮格工作，拒絕決定不排工作。</summary>
    internal static async Task<Guid?> ScheduleApprovedMenuIntentAsync(IMenuSetService menuSets, Guid channelId,
        Guid churchId, Guid? contactId, Guid operationId, ApprovalDecision decision)
    {
        ArgumentNullException.ThrowIfNull(menuSets);
        if (decision == ApprovalDecision.Reject)
            return null;
        if (decision != ApprovalDecision.Approve || channelId == Guid.Empty || churchId == Guid.Empty ||
            contactId is not Guid contact || contact == Guid.Empty || operationId == Guid.Empty)
            throw new InvalidOperationException("會友註冊 F4 宮格意圖缺少核准後的正式範圍或原作業鍵。");

        var request = new MenuSetMemberSwitchRequest(channelId, churchId, contact, operationId, MenuRole.Member);
        using var scheduleTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        Guid scheduledOperation = await menuSets.SwitchMemberMenuAsync(request, scheduleTimeout.Token).ConfigureAwait(false);
        if (scheduledOperation != operationId)
            throw new InvalidOperationException("F4 宮格工作未沿用原會友註冊作業鍵。");
        return scheduledOperation;
    }

    /// <summary>以當次 F8 教會級 Update 和租約內的有效角色列交叉確認管理員權限。</summary>
    private async Task<bool> CanReviewAsync(Actor actor, CancellationToken ct) =>
        await access.AuthorizeAsync(actor, RegistrationReviewHandler.Feature, AccessOperation.Update,
            new DataScope(actor.TenantId, null, null), ct).ConfigureAwait(false) is
            { Allowed: true, Scope: ScopeLevel.Tenant };

    /// <summary>租約內再次確認 Contact、教會級 Update 角色及權限，避免只依交易前的 F8 快照。</summary>
    private static bool CanReviewInCurrentTenant(IOrganizationService service, Actor actor, CancellationToken ct)
    {
        D365TenantSettingsStore.VerifyActor(service, actor);
        ct.ThrowIfCancellationRequested();
        var query = new QueryExpression("contact")
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("contactid", "parentcustomerid", "statecode")
        };
        query.Criteria.AddCondition("contactid", ConditionOperator.Equal, actor.ContactId);
        query.Criteria.AddCondition("parentcustomerid", ConditionOperator.Equal, actor.TenantId);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        var assignment = query.AddLink("new_roleassignment", "contactid", "new_contactid", JoinOperator.Inner);
        assignment.LinkCriteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        var role = assignment.AddLink("new_role", "new_roleid", "new_roleid", JoinOperator.Inner);
        role.LinkCriteria.AddCondition("new_tenantid", ConditionOperator.Equal, actor.TenantId);
        role.LinkCriteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        var permission = role.AddLink("new_rolepermission", "new_roleid", "new_roleid", JoinOperator.Inner);
        permission.LinkCriteria.AddCondition("new_feature", ConditionOperator.Equal, RegistrationReviewHandler.Feature);
        permission.LinkCriteria.AddCondition("new_operation", ConditionOperator.Equal, 100000000 + (int)AccessOperation.Update);
        permission.LinkCriteria.AddCondition("new_scope", ConditionOperator.Equal, 100000000 + (int)ScopeLevel.Tenant);
        permission.LinkCriteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        ct.ThrowIfCancellationRequested();
        var result = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        return result is { MoreRecords: false } && result.Entities.Count is > 0 and <= 2 &&
            result.Entities.All(row => row is { LogicalName: "contact", Id: var id } && id == actor.ContactId &&
                row.GetAttributeValue<EntityReference>("parentcustomerid") is { LogicalName: "account", Id: var tenant } &&
                tenant == actor.TenantId && row.GetAttributeValue<OptionSetValue>("statecode") is { Value: 0 });
    }

    /// <summary>只讀並驗證原 F9 的固定正式 ID；完整資料只在同次租約存續。</summary>
    private static Entity? ReadApproval(IOrganizationService service, Guid approvalId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var row = service.Retrieve("new_approval", approvalId, new ColumnSet("new_tenantid", "new_type",
            "new_subjectentity", "new_subjectid", "new_approverfeature", "new_status", "new_tokenhash",
            "new_expiresat", "new_rejectreasons", "new_decidedby", "new_decidedat", "new_rejectreason",
            "statecode", "versionnumber"));
        ct.ThrowIfCancellationRequested();
        return row is { LogicalName: "new_approval", Id: var id } && id == approvalId ? row : null;
    }

    /// <summary>核對原 F9 種類、subject、租戶、當次操作者、Channel 與待審狀態。</summary>
    private static bool ApprovalMatches(Entity approval, Actor actor, Guid approvalId, DateTimeOffset now)
    {
        if (approval.Id != approvalId || approval.RowVersion is not { Length: > 0 } ||
            approval.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account", Id: var tenant } ||
            tenant != actor.TenantId || approval.GetAttributeValue<string>("new_type") != RegistrationReviewHandler.ApprovalType ||
            approval.GetAttributeValue<string>("new_subjectentity") != "new_memberdraft" ||
            !Guid.TryParseExact(approval.GetAttributeValue<string>("new_subjectid"), "N", out var draftId) || draftId == Guid.Empty ||
            approval.GetAttributeValue<string>("new_approverfeature") != RegistrationReviewHandler.Feature ||
            approval.GetAttributeValue<OptionSetValue>("new_status") is not
                { Value: ApprovalPending or ApprovalApproved or ApprovalRejected } status ||
            approval.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
            approval.GetAttributeValue<DateTime?>("new_expiresat") is not { Kind: DateTimeKind.Utc } expiry ||
            status.Value == ApprovalPending && expiry <= now.UtcDateTime)
            return false;
        return true;
    }

    /// <summary>以常數時間比較原 F9 所存 SHA-256 摘要，輸入憑證不進診斷或持久資料。</summary>
    private static bool VerifyCardToken(Entity approval, string token)
    {
        if (token is not { Length: 64 } || token.Any(character => !Uri.IsHexDigit(character)) ||
            approval.GetAttributeValue<string>("new_tokenhash") is not { Length: 64 } expected)
            return false;
        byte[] supplied;
        byte[] actual;
        byte[] expectedBytes;
        try
        {
            supplied = Convert.FromHexString(token);
            expectedBytes = Convert.FromHexString(expected);
            actual = SHA256.HashData(supplied);
        }
        catch (FormatException)
        {
            return false;
        }
        try { return CryptographicOperations.FixedTimeEquals(actual, expectedBytes); }
        finally
        {
            CryptographicOperations.ZeroMemory(supplied);
            CryptographicOperations.ZeroMemory(actual);
            CryptographicOperations.ZeroMemory(expectedBytes);
        }
    }

    /// <summary>拒絕原因只能由原 F9 保存清單以索引取得，不能接受客戶端自訂文字。</summary>
    private static bool ValidRejectReason(Entity approval, int? index, out string? reason)
    {
        reason = null;
        if (approval.GetAttributeValue<string>("new_rejectreasons") is not { Length: <= 4000 } json)
            return false;
        string[] reasons;
        try { reasons = JsonSerializer.Deserialize<string[]>(json) ?? []; }
        catch (JsonException) { return false; }
        if (reasons.Length == 0)
            return index is null;
        if (index is not int selected || selected < 0 || selected >= reasons.Length ||
            reasons.Any(item => item is not { Length: >= 1 and <= 20 } || item.Any(char.IsControl)))
            return false;
        reason = reasons[selected];
        return true;
    }

    /// <summary>於本次租約逐項檢查候選依賴的已發布欄位、Active key、並行與終態選項。</summary>
    internal static void VerifyPublishedCapabilities(IOrganizationService service, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (service.Execute(new WhoAmIRequest()) is not WhoAmIResponse who ||
            who.OrganizationId != VerseSeedImporter.TestOrganizationId)
            throw new InvalidOperationException("註冊決定交易的 D365 組織不符固定測試組織。");
        VerifyEntity(service, "new_approval", ["new_tenantid", "new_type", "new_subjectentity", "new_subjectid",
            "new_approverfeature", "new_status", "new_tokenhash", "new_expiresat", "new_decidedby", "new_decidedat"],
            "new_ak_approval_event", ["new_subjectentity", "new_subjectid", "new_tenantid", "new_type"], true, ct);
        VerifyEntity(service, "new_memberdraft", ["new_tenantid", "new_approvalid", "new_lineuserid", "new_payload",
            "new_expireson", "new_draftstatus"], "new_ak_memberdraft", ["new_lineuserid", "new_tenantid"], true, ct);
        VerifyEntity(service, "new_auditentry", ["new_name", "new_entity", "new_recordid", "new_eventid",
            "new_correlationid", "new_field", "new_before", "new_after", "new_actorcontactid", "new_tenantid", "new_at"],
            "new_ak_auditevent", ["new_eventid", "new_tenantid"], false, ct);
        VerifyEntity(service, "contact", ["parentcustomerid", "firstname", "lastname", "mobilephone", "new_lineid"],
            null, [], true, ct);
        VerifyChoiceValues(service, "new_memberdraft", "new_draftstatus", [DraftApproved, DraftRejected], ct);
    }

    /// <summary>已發布 metadata 不齊或 Active key 欄序不符時拒絕交易，沒有本機欄位假設可放行。</summary>
    private static void VerifyEntity(IOrganizationService service, string name, string[] columns, string? keyName,
        string[] keyColumns, bool concurrency, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var response = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = name,
            EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
            RetrieveAsIfPublished = false
        }) as RetrieveEntityResponse;
        ct.ThrowIfCancellationRequested();
        var metadata = response?.EntityMetadata;
        if (metadata is null || metadata.LogicalName != name || concurrency && metadata.IsOptimisticConcurrencyEnabled != true ||
            columns.Any(column => metadata.Attributes?.Count(attribute => attribute.LogicalName == column) != 1))
            throw new InvalidOperationException("會友註冊決定所需已發布 metadata 未齊，交易已拒絕。");
        if (keyName is null)
            return;
        if (!HasExpectedActiveKey(metadata, keyName, keyColumns))
            throw new InvalidOperationException($"會友註冊決定所需 Active key {keyName} 未確認，交易已拒絕。");
    }

    /// <summary>以最新已發布 metadata 的精確欄序確認唯一 Active key，避免候選計畫覆蓋實際鍵形狀。</summary>
    internal static bool HasExpectedActiveKey(EntityMetadata metadata, string keyName, string[] keyColumns)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentException.ThrowIfNullOrWhiteSpace(keyName);
        ArgumentNullException.ThrowIfNull(keyColumns);
        var keys = metadata.Keys?.Where(key => key?.LogicalName == keyName).ToArray() ?? [];
        return keys.Length == 1 && keys[0].EntityKeyIndexStatus == EntityKeyIndexStatus.Active &&
            keys[0].KeyAttributes is { } actual && actual.SequenceEqual(keyColumns, StringComparer.Ordinal);
    }

    /// <summary>草稿終態選項必須已存在於已發布 Picklist，缺值不得靜默寫入。</summary>
    private static void VerifyChoiceValues(IOrganizationService service, string entityName, string fieldName,
        int[] expectedValues, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var metadata = (service.Execute(new RetrieveAttributeRequest
        {
            EntityLogicalName = entityName,
            LogicalName = fieldName,
            RetrieveAsIfPublished = false
        }) as RetrieveAttributeResponse)?.AttributeMetadata;
        if (metadata is not PicklistAttributeMetadata { OptionSet.Options: { } options } ||
            expectedValues.Any(value => options.Count(option => option?.Value == value) != 1))
            throw new InvalidOperationException("註冊草稿終態尚未在已發布選項中確認，交易已拒絕。");
    }

    /// <summary>在單一 transaction 中 CAS F9 與草稿，建立唯一 audit，並依明選建立或更新正式 Contact 綁定。</summary>
    private RegistrationManualDecisionResult Commit(IOrganizationService service, Actor actor, Entity approval,
        RegistrationDecisionDraft draft, Guid? contactId, ApprovalDecision decision, string? reason, string? eventId, Action transactionStarting,
        CancellationToken ct)
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(clock.GetUtcNow().ToUnixTimeSeconds());
        var transaction = PrepareDecisionTransaction(service, actor, approval, draft, contactId, decision, reason,
            eventId, now, ct);
        ct.ThrowIfCancellationRequested();
        transactionStarting();
        if (service.Execute(transaction) is not ExecuteTransactionResponse)
            return RegistrationManualDecisionResult.ReconciliationRequired;
        return RegistrationManualDecisionResult.Applied;
    }

    /// <summary>
    /// 組成固定 F9 決定交易，讓測試可逐項檢查同一 ExecuteTransactionRequest 的 CAS、Contact、稽核與草稿意圖。
    /// 此方法只建立 request，不執行 SDK 呼叫，輸入快照由呼叫端持有且不會保存到跨請求狀態。
    /// </summary>
    internal static ExecuteTransactionRequest PrepareDecisionTransaction(IOrganizationService service, Actor actor,
        Entity approval, RegistrationDecisionDraft draft, Guid? contactId, ApprovalDecision decision, string? reason,
        string? eventId, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(approval);
        ArgumentNullException.ThrowIfNull(draft);
        ct.ThrowIfCancellationRequested();
        var selection = draft.Selection;
        var requests = new OrganizationRequestCollection();

        if (decision == ApprovalDecision.Approve)
        {
            if (contactId is not Guid targetContact)
                throw new InvalidOperationException("核准決定缺少正式會友識別。");
            var contactWrite = PrepareContactWrite(service, actor.TenantId, draft, targetContact, ct);
            requests.Add(contactWrite);
        }

        var status = decision == ApprovalDecision.Approve ? ApprovalApproved : ApprovalRejected;
        var approvalPatch = new Entity("new_approval", approval.Id)
        {
            RowVersion = approval.RowVersion,
            ["new_status"] = new OptionSetValue(status),
            ["new_decidedby"] = new EntityReference("contact", actor.ContactId),
            ["new_decidedat"] = now.UtcDateTime
        };
        if (reason is not null)
            approvalPatch["new_rejectreason"] = reason;
        requests.Add(new UpdateRequest { Target = approvalPatch, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches });
        requests.Add(D365RegistrationDraftStore.PrepareDecisionDraftUpdate(draft, actor.ContactId, contactId, decision, now));
        requests.Add(new CreateRequest { Target = new Entity("new_auditentry", Guid.NewGuid())
        {
            ["new_name"] = "會友註冊審核決定",
            ["new_entity"] = "new_memberdraft",
            ["new_recordid"] = draft.Selection.DraftId.ToString("D"),
            ["new_eventid"] = draft.Selection.OperationId.ToString("D"),
            ["new_correlationid"] = eventId ?? draft.Selection.OperationId.ToString("D"),
            ["new_field"] = "registrationdecision",
            ["new_before"] = null,
            ["new_after"] = JsonSerializer.Serialize(new { decision = decision.ToString(), contactId, selection.SelectionVersion }),
            ["new_actorcontactid"] = new EntityReference("contact", actor.ContactId),
            ["new_tenantid"] = new EntityReference("account", actor.TenantId),
            ["new_at"] = now.UtcDateTime
        }});
        if (requests.Count is < 3 or > 4 || requests.OfType<CreateRequest>().Count(request => request.Target.LogicalName == "new_auditentry") != 1 ||
            requests.OfType<UpdateRequest>().Count(request => request.Target.LogicalName == "new_approval") != 1 ||
            requests.OfType<UpdateRequest>().Count(request => request.Target.LogicalName == "new_memberdraft") != 1 ||
            requests.OfType<UpdateRequest>().Any(request => request.ConcurrencyBehavior != ConcurrencyBehavior.IfRowVersionMatches))
            throw new InvalidOperationException("會友註冊決定交易形狀不完整。");
        return new ExecuteTransactionRequest { Requests = requests, ReturnResponses = false };
    }

    /// <summary>交易結果不明或已完成重送時，只讀同一原案／作業鍵；不建立第二筆 Contact、audit 或 F9 決定。</summary>
    private async Task<RegistrationManualDecisionResult> Reconcile(JobScope scope, Guid expectedChannel, Actor actor,
        Guid approvalId, Guid operationId, Guid? contactId, ApprovalDecision decision)
    {
        if (approvalId == Guid.Empty || operationId == Guid.Empty)
            return RegistrationManualDecisionResult.ReconciliationRequired;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            if (await access.AuthorizeAsync(actor, RegistrationReviewHandler.Feature, AccessOperation.Update,
                    new DataScope(actor.TenantId, null, null), timeout.Token).ConfigureAwait(false) is not
                { Allowed: true, Scope: ScopeLevel.Tenant })
                return RegistrationManualDecisionResult.ReconciliationRequired;
            var confirmed = authority.WithCurrentChannel(scope, expectedChannel,
                (service, current, ct) => new ReconciliationResult(current.Id == expectedChannel &&
                    CanReviewInCurrentTenant(service, actor, ct) && ReadCommittedDecision(service, actor,
                        approvalId, operationId, contactId, decision, ct)), timeout.Token);
            return confirmed is { Confirmed: true }
                ? RegistrationManualDecisionResult.Recovered
                : RegistrationManualDecisionResult.ReconciliationRequired;
        }
        catch
        {
            return RegistrationManualDecisionResult.ReconciliationRequired;
        }
    }

    /// <summary>F9、原草稿 intent、唯一 audit 與核准後 Contact 必須全部讀回為同一個已提交決定。</summary>
    internal static bool ReadCommittedDecision(IOrganizationService service, Actor actor, Guid approvalId,
        Guid operationId, Guid? contactId, ApprovalDecision decision, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var approval = service.Retrieve("new_approval", approvalId,
            new ColumnSet("new_tenantid", "new_subjectentity", "new_subjectid", "new_status", "new_decidedby", "statecode"));
        if (approval is not { LogicalName: "new_approval", Id: var actualApproval } || actualApproval != approvalId ||
            approval.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account", Id: var owner } ||
            owner != actor.TenantId || approval.GetAttributeValue<string>("new_subjectentity") != "new_memberdraft" ||
            !Guid.TryParseExact(approval.GetAttributeValue<string>("new_subjectid"), "N", out var draftId) || draftId == Guid.Empty ||
            approval.GetAttributeValue<OptionSetValue>("new_status") is not { Value: var actualStatus } ||
            actualStatus != (decision == ApprovalDecision.Approve ? ApprovalApproved : ApprovalRejected) ||
            approval.GetAttributeValue<EntityReference>("new_decidedby") is not { LogicalName: "contact", Id: var reviewer } ||
            reviewer != actor.ContactId || approval.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 })
            return false;

        ct.ThrowIfCancellationRequested();
        var draft = service.Retrieve("new_memberdraft", draftId,
            new ColumnSet("new_tenantid", "new_approvalid", "new_lineuserid", "new_payload", "new_draftstatus", "statecode"));
        if (draft is not { LogicalName: "new_memberdraft", Id: var actualDraft } || actualDraft != draftId ||
            draft.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account", Id: var draftOwner } ||
            draftOwner != actor.TenantId || draft.GetAttributeValue<EntityReference>("new_approvalid") is not
                { LogicalName: "new_approval", Id: var linkedApproval } || linkedApproval != approvalId ||
            draft.GetAttributeValue<OptionSetValue>("new_draftstatus") is not { Value: var draftStatus } ||
            draftStatus != (decision == ApprovalDecision.Approve ? DraftApproved : DraftRejected) ||
            draft.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
            draft.GetAttributeValue<string>("new_payload") is not { Length: > 0 and <= 4000 } payload)
            return false;
        try
        {
            using var document = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 8 });
            var intent = document.RootElement.GetProperty("DecisionIntent");
            if (intent.GetProperty("OperationId").GetGuid() != operationId ||
                intent.GetProperty("ReviewerId").GetGuid() != actor.ContactId ||
                intent.GetProperty("Outcome").GetString() != (decision == ApprovalDecision.Approve ? "approved" : "rejected") ||
                (intent.GetProperty("ContactId").ValueKind == JsonValueKind.Null ? null : intent.GetProperty("ContactId").GetGuid()) != contactId)
                return false;
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return false;
        }

        ct.ThrowIfCancellationRequested();
        var auditQuery = new QueryExpression("new_auditentry")
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_tenantid", "new_eventid", "new_correlationid", "new_entity",
                "new_recordid", "new_field", "new_after", "new_actorcontactid")
        };
        auditQuery.Criteria.AddCondition("new_eventid", ConditionOperator.Equal, operationId.ToString("D"));
        auditQuery.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, actor.TenantId);
        var audits = service.RetrieveMultiple(auditQuery);
        if (audits is not { MoreRecords: false } || audits.Entities.Count != 1 || audits.Entities[0] is not { LogicalName: "new_auditentry" } audit ||
            audit.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account", Id: var auditOwner } ||
            auditOwner != actor.TenantId || audit.GetAttributeValue<string>("new_eventid") != operationId.ToString("D") ||
            audit.GetAttributeValue<string>("new_correlationid") is not { Length: > 0 } ||
            audit.GetAttributeValue<string>("new_entity") != "new_memberdraft" ||
            audit.GetAttributeValue<string>("new_recordid") != draftId.ToString("D") ||
            audit.GetAttributeValue<string>("new_field") != "registrationdecision" ||
            audit.GetAttributeValue<EntityReference>("new_actorcontactid") is not { LogicalName: "contact", Id: var auditActor } ||
            auditActor != actor.ContactId)
            return false;
        try
        {
            using var auditDocument = JsonDocument.Parse(audit.GetAttributeValue<string>("new_after") ?? string.Empty,
                new JsonDocumentOptions { MaxDepth = 4 });
            if (auditDocument.RootElement.GetProperty("decision").GetString() != decision.ToString() ||
                auditDocument.RootElement.GetProperty("selectionVersion").GetInt64() <= 0 ||
                (auditDocument.RootElement.GetProperty("contactId").ValueKind == JsonValueKind.Null
                    ? null : auditDocument.RootElement.GetProperty("contactId").GetGuid()) != contactId)
                return false;
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return false;
        }

        if (decision == ApprovalDecision.Reject)
            return true;
        if (contactId is not Guid expectedContact || expectedContact == Guid.Empty)
            return false;
        ct.ThrowIfCancellationRequested();
        var contact = service.Retrieve("contact", expectedContact, new ColumnSet("parentcustomerid", "new_lineid", "statecode"));
        return contact is { LogicalName: "contact", Id: var actualContact } && actualContact == expectedContact &&
            contact.GetAttributeValue<EntityReference>("parentcustomerid") is { LogicalName: "account", Id: var contactOwner } &&
            contactOwner == actor.TenantId && contact.GetAttributeValue<OptionSetValue>("statecode") is { Value: 0 } &&
            draft.GetAttributeValue<string>("new_lineuserid") is { } subject &&
            contact.GetAttributeValue<string>("new_lineid") == subject;
    }

    /// <summary>已明選 Contact 只能空綁或仍綁同一 LINE 主體，不能以審核改綁他人。</summary>
    private static OrganizationRequest PrepareContactWrite(IOrganizationService service, Guid church,
        RegistrationDecisionDraft draft, Guid contactId, CancellationToken ct)
    {
        var query = new QueryExpression("contact") { TopCount = 2, ColumnSet = new ColumnSet("contactid", "parentcustomerid",
            "statecode", "new_lineid", "versionnumber") };
        query.Criteria.AddCondition("new_lineid", ConditionOperator.Equal, draft.LineUserId);
        var existingLine = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (existingLine is not { MoreRecords: false } || existingLine.Entities.Count > 1 ||
            existingLine.Entities.Any(row => row.Id != contactId))
            throw new InvalidOperationException("LINE 主體已綁定或存在重複 Contact，決定交易已拒絕。");

        if (draft.Selection.ContactId is Guid selected)
        {
            var contact = service.Retrieve("contact", selected, new ColumnSet("parentcustomerid", "statecode", "new_lineid", "versionnumber"));
            if (contact is not { LogicalName: "contact", Id: var actual } || actual != selected ||
                contact.GetAttributeValue<EntityReference>("parentcustomerid") is not { LogicalName: "account", Id: var owner } || owner != church ||
                contact.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
                contact.GetAttributeValue<string>("new_lineid") is { Length: > 0 } existing && existing != draft.LineUserId ||
                contact.RowVersion is not { Length: > 0 } version)
                throw new InvalidOperationException("明選 Contact 已改變，決定交易已拒絕。");
            var patch = new Entity("contact", selected) { RowVersion = version, ["new_lineid"] = draft.LineUserId };
            return new UpdateRequest { Target = patch, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches };
        }

        var person = new Entity("contact", contactId)
        {
            ["parentcustomerid"] = new EntityReference("account", church),
            ["lastname"] = draft.Name,
            ["mobilephone"] = draft.Phone,
            ["new_lineid"] = draft.LineUserId
        };
        return new CreateRequest { Target = person };
    }

    /// <summary>同一原案重送時，只在 F9 終態、草稿 intent、audit 及 Contact 綁定全部一致時回原結果。</summary>
    internal static bool ReadCompletedIntent(IOrganizationService service, Entity approval, Actor actor,
        ApprovalDecision requestedDecision, CancellationToken ct) =>
        ReadCompletedDecisionIntent(service, approval, actor, requestedDecision, ct) is not null;

    /// <summary>驗證完整原 F9 決定後保留短命 operation／Contact 純值，供同鍵 F4 恢復使用。</summary>
    private static CompletedDecisionIntent? ReadCompletedDecisionIntent(IOrganizationService service, Entity approval,
        Actor actor, ApprovalDecision requestedDecision, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!Guid.TryParseExact(approval.GetAttributeValue<string>("new_subjectid"), "N", out var draftId) || draftId == Guid.Empty)
            return null;
        var draft = service.Retrieve("new_memberdraft", draftId,
            new ColumnSet("new_tenantid", "new_approvalid", "new_lineuserid", "new_payload", "new_draftstatus", "statecode"));
        if (draft is not { LogicalName: "new_memberdraft", Id: var actualDraft } || actualDraft != draftId ||
            draft.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account", Id: var tenant } ||
            tenant != actor.TenantId || draft.GetAttributeValue<EntityReference>("new_approvalid") is not
                { LogicalName: "new_approval", Id: var linked } || linked != approval.Id ||
            draft.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
            draft.GetAttributeValue<OptionSetValue>("new_draftstatus") is not { Value: var status } ||
            status != (requestedDecision == ApprovalDecision.Approve ? DraftApproved : DraftRejected) ||
            draft.GetAttributeValue<string>("new_payload") is not { Length: > 0 and <= 4000 } payload)
            return null;
        try
        {
            using var document = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 8 });
            var root = document.RootElement;
            var intent = root.GetProperty("DecisionIntent");
            var operationId = intent.GetProperty("OperationId").GetGuid();
            Guid? intendedContact = intent.GetProperty("ContactId").ValueKind == JsonValueKind.Null
                ? null : intent.GetProperty("ContactId").GetGuid();
            if (operationId == Guid.Empty || intent.GetProperty("ReviewerId").GetGuid() != actor.ContactId ||
                intent.GetProperty("Outcome").GetString() != (requestedDecision == ApprovalDecision.Approve ? "approved" : "rejected"))
                return null;
            return ReadCommittedDecision(service, actor, approval.Id, operationId, intendedContact, requestedDecision, ct)
                ? new CompletedDecisionIntent(operationId, intendedContact)
                : null;
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>同次租約讀原草稿主體，確認原卡來源對應原申請 LINE 身分。</summary>
    internal static string? ReadDraftLineUser(IOrganizationService service, Entity approval, Guid church,
        Guid channel, DateTimeOffset now, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!Guid.TryParseExact(approval.GetAttributeValue<string>("new_subjectid"), "N", out var draftId))
            return null;
        var query = new QueryExpression("new_memberdraft") { TopCount = 2, ColumnSet = new ColumnSet("new_tenantid",
            "new_approvalid", "new_lineuserid", "new_payload", "new_draftstatus", "new_expireson", "statecode") };
        query.Criteria.AddCondition("new_memberdraftid", ConditionOperator.Equal, draftId);
        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is not { MoreRecords: false } || rows.Entities.Count != 1 || rows.Entities[0] is not { LogicalName: "new_memberdraft" } draft ||
            draft.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account", Id: var owner } || owner != church ||
            draft.GetAttributeValue<EntityReference>("new_approvalid") is not { LogicalName: "new_approval", Id: var linked } || linked != approval.Id ||
            draft.GetAttributeValue<OptionSetValue>("new_draftstatus") is not { Value: var draftStatus } ||
            draftStatus is not (DraftPendingReview or DraftApproved or DraftRejected) ||
            draft.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
            draft.GetAttributeValue<DateTime?>("new_expireson") is not { Kind: DateTimeKind.Utc } expires ||
            draftStatus == DraftPendingReview && expires <= now.UtcDateTime ||
            draft.GetAttributeValue<string>("new_payload") is not { } json)
            return null;
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
            if (document.RootElement.GetProperty("ChannelId").GetGuid() != channel)
                return null;
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
        return draft.GetAttributeValue<string>("new_lineuserid");
    }

    /// <summary>以 class record 包裝 lease callback 的 enum 結果。</summary>
    private sealed record DecisionResult(RegistrationManualDecisionResult? Value, Guid OperationId = default,
        Guid? ContactId = null);
    private sealed record CompletedDecisionIntent(Guid OperationId, Guid? ContactId);

    /// <summary>以 class record 包裝唯讀對帳布林結果，符合租約 callback 的純物件契約。</summary>
    private sealed record ReconciliationResult(bool Confirmed);

    /// <summary>唯讀分類原案用途，避免本處理器攔截其他 F9 專用流程。</summary>
    private sealed record ApprovalClassification(bool Exists, bool IsRegistrationReview);
}
