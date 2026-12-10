/*
檔案整體說明
目的與定位：G1-7 待審草稿的 Dataverse 資料層，提供後續 F9 接線使用的正式草稿主鍵。
主要功能與流程：確認已發布的教會及 LINE 主體唯一鍵，讀回原作業或建立一筆待審草稿，
於 JSON 保存作業、發起 Channel、正規化資料及候選。保存 UTC 的三十天期限。
所有重讀共用拒絕重複屬性的版本 1 解析規則，以免多個值被當成同一權威欄位。
F9 建案前以草稿列版本保留唯一一次建立資格，建案後再以原草稿與正式事件核對關聯。
回覆遺失時，以已發布 Active 事件鍵讀回至多一筆原審核單。查無與關聯分歧分別處理，
管理清單用同次查詢聯結原 F9 單，驗證雙向關聯及教會後才解讀審核狀態。退回與已過期的原單移出待審。
原單明確核准而草稿仍為審核中時，保留該筆供對帳。無原單或原單超過受理期限也保留待對帳。
換綁提醒只以原草稿持久保存的唯一候選定位原 Contact。明選頁以原 F9、原草稿及正式候選讀回，回應只交所需的人名、電話末碼及列版本。
明選的交易候選保存所選會友或明示新建、審核人與前置草稿版次，保留原作業與 Channel。
待審列候選 builder 只組裝離線資料；ProxyRegistration 由 D365InviteCodeService 在同一邀請耗用交易內 Create 草稿，不能將 builder 的候選當成已提交結果。
同案重送只回原選擇版次。確認決定前重讀所選 Contact 與原案列版本。更新僅能由具即時授權與配發守門的交易擁有者提交。本類不投影卡片憑證。
使用邊界與維護：呼叫端必須在同一已驗組織的短期租約內重驗教會、Channel 和已核身的
主體。本類只借用 SDK，呼叫端等候同步操作返回後歸還租約。本類不持有跨請求資料或背景程序。輸入只供
該次處理及草稿保留使用。資料庫明確拒絕重複鍵時，只以同一業務鍵讀回一次並完整核對原作業。
異範圍、不明提交或無法確認原作業即停止，不覆寫或重送建立。
合成 SDK 測試檢查欄位、期限、原作業回復及審核關聯；本類不建立 F9 審核或賦予會友綁定權限。
*/
using System.Buffers;
using System.Globalization;
using System.ServiceModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Approvals;
using SpeechMessageProducts.GoodShepherd.Core.Registration;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;

namespace SpeechMessageProducts.GoodShepherd2.Web.Members;

/// <summary>授權管理員可見的原草稿摘要，電話只保留最後三碼以輔助辨識同名案件。</summary>
/// <param name="Id">D365 正式草稿主鍵。</param>
/// <param name="Name">當前待審申請的姓名。</param>
/// <param name="PhoneSuffix">電話末三碼，供人工辨識。</param>
/// <param name="ExpiresAt">權威草稿到期 UTC。</param>
/// <param name="NeedsReconciliation">原單缺失、停用、超過受理期限，或已核准而草稿仍未完成時，保留原案供查證。</param>
internal sealed record RegistrationReviewQueueEntry(Guid Id, string Name, string PhoneSuffix,
    DateTimeOffset ExpiresAt, bool NeedsReconciliation)
{
    /// <summary>診斷只輸出型別名稱，不展開姓名、電話或草稿識別。</summary>
    public override string ToString() => nameof(RegistrationReviewQueueEntry);
}

/// <summary>供已授權審核人明選的正式 Contact 候選。資料僅交當次 LIFF 回應。</summary>
internal sealed record RegistrationSelectionCandidate(Guid Id, string Name, string PhoneSuffix)
{
    /// <summary>診斷不包含候選的姓名或電話末碼。</summary>
    public override string ToString() => nameof(RegistrationSelectionCandidate);
}

/// <summary>已核對原 F9 的明選快照。版本保持字串以免跨 JavaScript 時損失精度。</summary>
internal sealed record RegistrationSelectionSnapshot(string DraftVersion, IReadOnlyList<RegistrationSelectionCandidate> Candidates);

/// <summary>
/// 同一次原案讀回的受限明選寫入候選。只供核對審核權限與配發的交易 owner，不能直接回 HTTP。
/// </summary>
internal sealed record RegistrationSelectionWrite(Guid DraftId, Guid OperationId, string ApprovalVersion,
    long SelectionVersion, UpdateRequest? DraftUpdate)
{
    /// <summary>診斷不展開草稿更新的原資料。</summary>
    public override string ToString() => nameof(RegistrationSelectionWrite);
}

/// <summary>
/// 原決定提交前的選擇與列版本。純值只在同案交易生命週期使用，審核授權仍必須由交易擁有者重驗。
/// </summary>
internal sealed record RegistrationDecisionSelection(Guid DraftId, Guid OperationId, string ApprovalVersion,
    string DraftVersion, long SelectionVersion, Guid? ContactId, string? ContactVersion);

/// <summary>固定 G1-7 原案決定交易使用的脫離 SDK 草稿快照。</summary>
internal sealed record RegistrationDecisionDraft(RegistrationDecisionSelection Selection, string LineUserId,
    string Name, string Phone, string Payload, string DraftVersion);

/// <summary>已授權租約內的草稿持久操作，確認正式草稿及其 F9 審核事件的關聯。</summary>
internal static class D365RegistrationDraftStore
{
    private const string EntityName = "new_memberdraft";
    private const string ApprovalEntity = "new_approval";
    private const string ApprovalAlias = "approval";
    private const int ApprovalPending = 100000000;
    private const int ApprovalApproved = 100000001;
    private const int ApprovalRejected = 100000002;
    private const int ApprovalExpired = 100000003;
    private const int PendingStatus = 100000001;
    private const int MaximumPayloadLength = 4000;
    private const int DuplicateKey = unchecked((int)0x80060892);
    private const int LegacyDuplicateKey = unchecked((int)0x80040237);
    private static readonly SearchValues<char> LineUserHex = SearchValues.Create("0123456789abcdef");
    private static readonly JsonSerializerOptions PayloadReadOptions = new() { AllowDuplicateProperties = false };

    /// <summary>
    /// 使用 Active 業務鍵讀回原待審作業或建立候選。只接受同範圍、同資料的原作業，
    /// 保存成功或讀回確認後交付正式草稿 ID。呼叫端擁有已重驗範圍的租約及未知提交復原流程。
    /// </summary>
    internal static Guid SavePending(IOrganizationService service, PendingRegistration request, DateTimeOffset now,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (request is null || request.Scope.ChurchId == Guid.Empty || request.Scope.ChannelId == Guid.Empty ||
            request.OperationId == Guid.Empty || request.LineUserId is not { Length: 33 } ||
            request.Name is not { Length: >= 1 and <= 50 } || request.Phone is not { Length: >= 7 and <= 16 } ||
            request.CandidateContactIds is not { Count: <= CandidateMatcher.MaximumRecords })
            throw new ArgumentException("待審草稿的範圍或內容無效。", nameof(request));

        var candidates = new HashSet<Guid>();
        foreach (var id in request.CandidateContactIds)
            if (id == Guid.Empty || !candidates.Add(id))
                throw InvalidDraft();

        D365TenantSettingsStore.VerifyPublishedKey(service, EntityName, "new_ak_memberdraft", "new_lineuserid",
            requireConcurrency: false);
        ct.ThrowIfCancellationRequested();

        if (ReadExisting(service, request, now.UtcDateTime, ct) is Guid existing)
            return existing;

        var payload = JsonSerializer.Serialize(new DraftPayload(1, request.Scope.ChannelId, request.OperationId,
            request.Name, request.Phone, candidates.Order().ToArray()));
        if (payload.Length > MaximumPayloadLength)
            throw InvalidDraft();

        var row = CreatePendingCandidate(request, now, payload);
        ct.ThrowIfCancellationRequested();
        try
        {
            if (service.Execute(new CreateRequest { Target = row }) is not CreateResponse response || response.id != row.Id)
                throw InvalidDraft();
        }
        catch (FaultException<OrganizationServiceFault> fault) when (fault.Detail?.ErrorCode is DuplicateKey or LegacyDuplicateKey)
        {
            // 只有明確拒重才能以當次租約讀回競爭勝方。傳輸結果未明仍交原 owner 淘汰租約及查證。
            if (ReadExisting(service, request, now.UtcDateTime, ct) is Guid winner)
                return winner;
            throw;
        }
        return row.Id;
    }

    /// <summary>
    /// 讀取同教會已開始的未到期待審草稿。來源結果超限或正式主鍵重複時拒絕整批。
    /// 呼叫端已持有當次 Channel 的權威租約。先比對原發起 Channel，再建立不含完整電話與主體的投影。
    /// </summary>
    internal static IReadOnlyList<RegistrationReviewQueueEntry> ReadReviewQueue(IOrganizationService service,
        InviteScope scope, DateTimeOffset now, CancellationToken ct)
    {
        const int maximum = 128;
        ct.ThrowIfCancellationRequested();
        if (scope.ChurchId == Guid.Empty || scope.ChannelId == Guid.Empty)
            throw InvalidDraft();

        var query = new QueryExpression(EntityName)
        {
            TopCount = maximum + 1,
            ColumnSet = new ColumnSet("new_tenantid", "statecode", "new_draftstatus", "new_expireson", "new_payload", "new_approvalid")
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, scope.ChurchId);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        query.Criteria.AddCondition("new_draftstatus", ConditionOperator.Equal, PendingStatus);
        query.Criteria.AddCondition("new_expireson", ConditionOperator.GreaterThan, now.UtcDateTime);
        query.AddOrder("new_expireson", OrderType.Ascending);
        query.AddOrder("new_memberdraftid", OrderType.Ascending);
        var approval = query.AddLink(ApprovalEntity, "new_approvalid", "new_approvalid", JoinOperator.LeftOuter);
        approval.EntityAlias = ApprovalAlias;
        approval.Columns = new ColumnSet("new_approvalid", "new_tenantid", "new_type", "new_subjectentity",
            "new_subjectid", "new_approverfeature", "statecode", "new_status", "new_expiresat");
        approval.LinkCriteria.AddCondition("new_tenantid", ConditionOperator.Equal, scope.ChurchId);

        var batch = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (batch is null || batch.MoreRecords || batch.Entities.Count > maximum)
            throw InvalidDraft();

        var ids = new HashSet<Guid>();
        var cases = new List<RegistrationReviewQueueEntry>(batch.Entities.Count);
        foreach (var row in batch.Entities)
        {
            ct.ThrowIfCancellationRequested();
            if (row is not { LogicalName: EntityName } || row.Id == Guid.Empty || !ids.Add(row.Id) ||
                row.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account", Id: var tenant } ||
                tenant != scope.ChurchId || row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
                row.GetAttributeValue<OptionSetValue>("new_draftstatus") is not { Value: PendingStatus } ||
                row.GetAttributeValue<DateTime?>("new_expireson") is not { Kind: DateTimeKind.Utc } expiry ||
                expiry <= now.UtcDateTime)
                throw InvalidDraft();

            var payload = ReadPayload(row);
            if (payload.ChannelId != scope.ChannelId)
                continue;
            if (payload.Name is not { Length: >= 1 and <= 50 } || payload.Name.Any(char.IsControl) ||
                payload.Phone is not { Length: >= 7 and <= 16 } ||
                payload.Phone[^3..].Any(digit => !char.IsAsciiDigit(digit)))
                throw InvalidDraft();

            var approvalState = ReadQueueApproval(row, scope.ChurchId, now.UtcDateTime);
            if (approvalState != QueueApprovalState.Finished)
                cases.Add(new RegistrationReviewQueueEntry(row.Id, payload.Name, payload.Phone[^3..], expiry,
                    approvalState == QueueApprovalState.NeedsReconciliation));
        }
        return cases.AsReadOnly();
    }

    /// <summary>只讀管理清單使用的狀態分類，不代表授權或正式決定。</summary>
    private enum QueueApprovalState
    {
        /// <summary>原單無法續辦，留原案供查證。</summary>
        NeedsReconciliation,
        /// <summary>同教會的未到期原單仍在待審。</summary>
        Pending,
        /// <summary>同教會原單已退回或已標記過期，從待審清單排除。</summary>
        Finished
    }

    /// <summary>核對同一原單的正式關聯與唯讀狀態。左聯結沒有回列時保留對帳，錯配的投影拒絕整批。</summary>
    private static QueueApprovalState ReadQueueApproval(Entity draft, Guid church, DateTime now)
    {
        draft.Attributes.TryGetValue("new_approvalid", out var linked);
        var hasApproval = draft.Attributes.Contains(ApprovalAlias + ".new_approvalid");
        if (linked is null && !hasApproval)
            return QueueApprovalState.NeedsReconciliation;
        if (linked is not EntityReference { LogicalName: ApprovalEntity, Id: var approvalId } || approvalId == Guid.Empty)
            throw InvalidDraft();
        if (!hasApproval)
            return QueueApprovalState.NeedsReconciliation;

        if (!Equals(ApprovalValue(draft, "new_approvalid"), approvalId) ||
            ApprovalValue(draft, "new_tenantid") is not EntityReference { LogicalName: "account", Id: var owner } ||
            owner != church || !Equals(ApprovalValue(draft, "new_type"), "memberregistration") ||
            !Equals(ApprovalValue(draft, "new_subjectentity"), EntityName) ||
            !Equals(ApprovalValue(draft, "new_subjectid"), draft.Id.ToString("N")) ||
            !Equals(ApprovalValue(draft, "new_approverfeature"), RegistrationReviewHandler.Feature) ||
            ApprovalValue(draft, "statecode") is not OptionSetValue { Value: 0 or 1 } state ||
            ApprovalValue(draft, "new_status") is not OptionSetValue
                { Value: ApprovalPending or ApprovalApproved or ApprovalRejected or ApprovalExpired } status ||
            ApprovalValue(draft, "new_expiresat") is not DateTime { Kind: DateTimeKind.Utc } expires)
            throw InvalidDraft();

        // 此查詢只取得審核中草稿。F9 核准表示原單已有決定，草稿仍需會友綁定的正式讀回。
        if (status.Value == ApprovalApproved)
            return QueueApprovalState.NeedsReconciliation;
        if (status.Value is ApprovalRejected or ApprovalExpired)
            return QueueApprovalState.Finished;
        return state.Value == 0 && expires > now ? QueueApprovalState.Pending : QueueApprovalState.NeedsReconciliation;
    }

    /// <summary>僅讀預期審核實體及原屬性投影，拒絕錯誤別名或欄位型別。</summary>
    private static object? ApprovalValue(Entity draft, string field) =>
        draft.Attributes.TryGetValue(ApprovalAlias + "." + field, out var value) &&
        value is AliasedValue { EntityLogicalName: ApprovalEntity } evidence &&
        evidence.AttributeLogicalName == field ? evidence.Value : null;

    /// <summary>
    /// 使用原待審草稿的版本保留唯一建案資格。只有取得確認的呼叫可嘗試建立；
    /// 已關聯、已保留和不明提交交由原事件讀回，避免兩個 Host 重新核發憑證。
    /// </summary>
    internal static bool ReserveApprovalCreate(IOrganizationService service, PendingRegistration request, Guid draftId,
        DateTimeOffset now, CancellationToken ct)
    {
        var draft = ReadApprovalDraft(service, draftId, ct);
        var payload = VerifyPayload(draft, request, now.UtcDateTime);
        if (draft.Id != draftId)
            throw InvalidDraft();
        if (draft.Attributes.TryGetValue("new_approvalid", out var linked) && linked is not null)
        {
            if (linked is not EntityReference { LogicalName: ApprovalEntity, Id: var existing } || existing == Guid.Empty)
                throw InvalidDraft();
            return false;
        }
        if (payload.ApprovalCreateReserved)
            return false;

        var reserved = JsonSerializer.Serialize(payload with { ApprovalCreateReserved = true });
        if (reserved.Length > MaximumPayloadLength)
            throw InvalidDraft();

        var patch = new Entity(EntityName, draftId) { RowVersion = RequireVersion(draft), ["new_payload"] = reserved };
        ct.ThrowIfCancellationRequested();
        if (service.Execute(new UpdateRequest { Target = patch, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches })
            is not UpdateResponse)
            throw InvalidDraft();
        return true;
    }

    /// <summary>
    /// 在已驗組織及當前教會配發的 SDK 租約內，讀回原作業及已由 F9 確認的審核事件。
    /// 只更新未關聯的原列版本。若回覆遺失，呼叫端以同一事件重驗，已存在相同關聯即返回。
    /// 不建立或決定審核單，也不賦予推播收件人或會友綁定權限。
    /// </summary>
    internal static Guid? LinkApproval(IOrganizationService service, PendingRegistration request, ApprovalRequest approvalRequest,
        Guid? approvalId, DateTimeOffset now, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (approvalId == Guid.Empty || request.Scope.ChurchId == Guid.Empty || request.Scope.ChannelId == Guid.Empty ||
            request.OperationId == Guid.Empty || approvalRequest.TenantId != request.Scope.ChurchId ||
            approvalRequest.SubjectEntity != EntityName)
            throw InvalidDraft();

        var draft = ReadApprovalDraft(service, approvalRequest.SubjectId, ct);
        if (VerifyExisting(draft, request, now.UtcDateTime) != approvalRequest.SubjectId)
            throw InvalidDraft();
        draft.Attributes.TryGetValue("new_approvalid", out var linked);
        var columns = new ColumnSet("new_tenantid", "new_type", "new_subjectentity", "new_subjectid", "new_approverfeature",
            "new_expiresat", "new_status", "statecode");
        var approval = approvalId is Guid expected
            ? service.Retrieve(ApprovalEntity, expected, columns) ?? throw InvalidDraft()
            : FindApprovalByEvent(service, approvalRequest, columns, ct);
        ct.ThrowIfCancellationRequested();

        if (approval is null)
            return linked is null ? null : throw InvalidDraft();
        if (approval.LogicalName != ApprovalEntity || approval.Id == Guid.Empty ||
            (approvalId.HasValue && approval.Id != approvalId.Value) ||
            approval.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account", Id: var church } ||
            church != approvalRequest.TenantId || approval.GetAttributeValue<string>("new_type") != approvalRequest.Type ||
            approval.GetAttributeValue<string>("new_subjectentity") != EntityName ||
            approval.GetAttributeValue<string>("new_subjectid") != draft.Id.ToString("N") ||
            approval.GetAttributeValue<string>("new_approverfeature") != approvalRequest.ApproverFeature ||
            approval.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
            approval.GetAttributeValue<OptionSetValue>("new_status") is not { Value: 100000000 } ||
            approval.GetAttributeValue<DateTime?>("new_expiresat") is not { Kind: DateTimeKind.Utc } expires || expires <= now.UtcDateTime)
            throw InvalidDraft();

        if (linked is not null)
            return linked is EntityReference { LogicalName: ApprovalEntity, Id: var existing } && existing == approval.Id
                ? existing : throw InvalidDraft();
        var version = RequireVersion(draft);

        // 保留 SDK 衝突或傳輸故障，由原租約完成排空。重送只認原事件，不會覆蓋其他關聯。
        if (service.Execute(new UpdateRequest
        {
            Target = new Entity(EntityName, draft.Id)
            {
                RowVersion = version,
                ["new_approvalid"] = approval.ToEntityReference()
            },
            ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
        }) is not UpdateResponse)
            throw InvalidDraft();
        return approval.Id;
    }

    /// <summary>
    /// 由 F9 主鍵讀固定用途、有效原單與原草稿。只讀原候選且全部仍屬同一教會；
    /// 投影完成後再讀原案列版本，任何漂移都拒絕發出可明選的快照。
    /// </summary>
    internal static RegistrationSelectionSnapshot? ReadSelection(IOrganizationService service, InviteScope scope,
        Guid approvalId, DateTimeOffset now, CancellationToken ct) =>
        ReadSelectionCase(service, scope, approvalId, now, ct)?.Snapshot;

    /// <summary>
    /// 同一次 SDK 借用內讀可明選的原案。保留正式列版本供條件提交，但不把交易前投影當成授權鎖。
    /// </summary>
    private static SelectionCase? ReadSelectionCase(IOrganizationService service, InviteScope scope,
        Guid approvalId, DateTimeOffset now, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (approvalId == Guid.Empty || scope.ChurchId == Guid.Empty || scope.ChannelId == Guid.Empty)
            return null;
        var approval = RetrieveSelectionRow(service, ApprovalEntity, approvalId, ct, "new_tenantid", "new_type",
            "new_subjectentity", "new_subjectid", "new_approverfeature", "new_expiresat", "new_status", "statecode", "versionnumber");
        if (approval is null ||
            !SelectionReference(approval, "new_tenantid", "account", scope.ChurchId) ||
            approval.GetAttributeValue<string>("new_type") != RegistrationReviewHandler.ApprovalType ||
            approval.GetAttributeValue<string>("new_subjectentity") != EntityName ||
            !Guid.TryParseExact(approval.GetAttributeValue<string>("new_subjectid"), "N", out var draftId) || draftId == Guid.Empty ||
            approval.GetAttributeValue<string>("new_approverfeature") != RegistrationReviewHandler.Feature ||
            approval.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
            approval.GetAttributeValue<OptionSetValue>("new_status") is not { Value: ApprovalPending } ||
            approval.GetAttributeValue<DateTime?>("new_expiresat") is not { Kind: DateTimeKind.Utc } approvalExpiry ||
            approvalExpiry <= now.UtcDateTime)
            return null;
        var approvalVersion = RequireVersion(approval);

        var draft = RetrieveSelectionRow(service, EntityName, draftId, ct, "new_tenantid", "new_approvalid",
            "new_expireson", "new_payload", "new_draftstatus", "statecode", "versionnumber");
        if (draft is null || !SelectionReference(draft, "new_tenantid", "account", scope.ChurchId) ||
            !SelectionReference(draft, "new_approvalid", ApprovalEntity, approvalId) ||
            draft.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
            draft.GetAttributeValue<OptionSetValue>("new_draftstatus") is not { Value: PendingStatus } ||
            draft.GetAttributeValue<DateTime?>("new_expireson") is not { Kind: DateTimeKind.Utc } draftExpiry ||
            draftExpiry <= now.UtcDateTime)
            return null;
        var version = RequireVersion(draft);
        var payload = ReadPayload(draft);
        if (payload.ChannelId != scope.ChannelId || payload.CandidateContactIds is not { Length: <= CandidateMatcher.MaximumRecords } ids ||
            ids.Contains(Guid.Empty) || ids.Distinct().Count() != ids.Length)
            return null;

        var candidates = ReadSelectionCandidates(service, scope.ChurchId, ids, ct);
        if (candidates is null || !SelectionVersionsMatch(service, approvalId, draftId, approvalVersion, version, ct))
            return null;
        return new SelectionCase(draftId, approvalVersion, payload, new RegistrationSelectionSnapshot(version, candidates));
    }

    /// <summary>
    /// 以經會友候選及雙向原案核對的草稿列版本準備明選 CAS。選擇建立於前置正式列版本，
    /// 後續更版須重新取得版次。同案、同審核人與同選擇的重送返回原版次且不再更新。
    /// 呼叫端必須在提交交易重驗 F8、審核人綁定及現行配發。此方法只借用 SDK 讀取，不執行寫入。
    /// </summary>
    internal static RegistrationSelectionWrite? PrepareSelectionWrite(IOrganizationService service, InviteScope scope,
        Guid approvalId, Guid reviewerId, long expectedVersion, Guid? contactId, bool createNew, DateTimeOffset now,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (reviewerId == Guid.Empty || expectedVersion <= 0 || contactId == Guid.Empty ||
            createNew == contactId.HasValue ||
            ReadSelectionCase(service, scope, approvalId, now, ct) is not { } original ||
            contactId is Guid selected && !original.Snapshot.Candidates.Any(candidate => candidate.Id == selected))
            return null;

        var selection = new DraftSelection(reviewerId, expectedVersion, contactId, createNew);
        if (original.Payload.Selection == selection)
            return new RegistrationSelectionWrite(original.DraftId, original.Payload.OperationId,
                original.ApprovalVersion, expectedVersion, null);

        var originalVersion = expectedVersion.ToString(CultureInfo.InvariantCulture);
        if (original.Snapshot.DraftVersion != originalVersion ||
            original.Payload.Selection is { Version: var previous } && previous >= expectedVersion)
            return null;

        var json = JsonSerializer.Serialize(original.Payload with { Selection = selection });
        if (json.Length > MaximumPayloadLength)
            throw InvalidDraft();
        var draft = new Entity(EntityName, original.DraftId) { RowVersion = originalVersion, ["new_payload"] = json };
        var update = new UpdateRequest { Target = draft, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches };
        return new RegistrationSelectionWrite(original.DraftId, original.Payload.OperationId,
            original.ApprovalVersion, expectedVersion, update);
    }

    /// <summary>
    /// 為指定審核人讀回同版的選擇與最新可用列版本。選到既有 Contact 時重驗其當前教會與啟用狀態，
    /// 只交正式 ID、RowVersion，避免資料轉籍或競爭寫入後套用舊決定。
    /// 原 F9 憑證、已驗審核權限及同提交守門由決定交易擁有者負責。
    /// </summary>
    internal static RegistrationDecisionSelection? ReadDecisionSelection(IOrganizationService service, InviteScope scope,
        Guid approvalId, Guid reviewerId, long selectionVersion, DateTimeOffset now, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (reviewerId == Guid.Empty || selectionVersion <= 0 ||
            ReadSelectionCase(service, scope, approvalId, now, ct) is not { } original ||
            original.Payload.Selection is not { } selection ||
            selection.ReviewerId != reviewerId || selection.Version != selectionVersion ||
            ulong.Parse(original.Snapshot.DraftVersion, CultureInfo.InvariantCulture) <= (ulong)selectionVersion)
            return null;

        string? contactVersion = null;
        if (selection.ContactId is Guid contactId)
        {
            if (!original.Snapshot.Candidates.Any(candidate => candidate.Id == contactId) ||
                RetrieveSelectionRow(service, "contact", contactId, ct, "parentcustomerid", "statecode", "versionnumber") is not { } contact ||
                !SelectionReference(contact, "parentcustomerid", "account", scope.ChurchId) ||
                contact.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 })
                return null;

            contactVersion = RequireVersion(contact);
            if (!SelectionVersionsMatch(service, approvalId, original.DraftId, original.ApprovalVersion,
                    original.Snapshot.DraftVersion, ct))
                return null;
        }

        return new RegistrationDecisionSelection(original.DraftId, original.Payload.OperationId,
            original.ApprovalVersion, original.Snapshot.DraftVersion, selectionVersion, selection.ContactId, contactVersion);
    }

    /// <summary>同一租約重新讀取原草稿內容，供決定 owner 組裝原子交易。</summary>
    internal static RegistrationDecisionDraft? ReadDecisionDraft(IOrganizationService service, InviteScope scope,
        Guid approvalId, Guid reviewerId, long selectionVersion, DateTimeOffset now, CancellationToken ct)
    {
        var selection = ReadDecisionSelection(service, scope, approvalId, reviewerId, selectionVersion, now, ct);
        if (selection is null)
            return null;
        var row = RetrieveSelectionRow(service, EntityName, selection.DraftId, ct, "new_tenantid", "new_approvalid",
            "new_lineuserid", "new_payload", "new_expireson", "new_draftstatus", "statecode", "versionnumber");
        if (row is null || !SelectionReference(row, "new_tenantid", "account", scope.ChurchId) ||
            !SelectionReference(row, "new_approvalid", ApprovalEntity, approvalId) ||
            row.GetAttributeValue<string>("new_lineuserid") is not { Length: 33 } lineUserId || !ValidLineUser(lineUserId) ||
            row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
            row.GetAttributeValue<OptionSetValue>("new_draftstatus") is not { Value: PendingStatus } ||
            RequireVersion(row) != selection.DraftVersion)
            return null;
        var payload = ReadPayload(row);
        if (payload.OperationId != selection.OperationId || payload.ChannelId != scope.ChannelId)
            return null;
        return new RegistrationDecisionDraft(selection, lineUserId, payload.Name, payload.Phone,
            row.GetAttributeValue<string>("new_payload")!, selection.DraftVersion);
    }

    /// <summary>只為原 F9 卡路徑找回同一草稿中審核人已保存的最新明選版次。</summary>
    internal static long? ReadCurrentSelectionVersion(IOrganizationService service, InviteScope scope,
        Guid approvalId, Guid reviewerId, DateTimeOffset now, CancellationToken ct)
    {
        if (reviewerId == Guid.Empty || ReadSelectionCase(service, scope, approvalId, now, ct) is not { } original ||
            original.Payload.Selection is not { } selection || selection.ReviewerId != reviewerId ||
            selection.Version <= 0 || ulong.Parse(original.Snapshot.DraftVersion, CultureInfo.InvariantCulture) <= (ulong)selection.Version)
            return null;
        return selection.Version;
    }

    /// <summary>把原決定與固定宮格續作意圖寫回既有 payload，並以原列版本產生終態更新。</summary>
    internal static UpdateRequest PrepareDecisionDraftUpdate(RegistrationDecisionDraft draft, Guid reviewerId,
        Guid? contactId, ApprovalDecision decision, DateTimeOffset decidedAt)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (draft.Selection.DraftId == Guid.Empty || draft.Selection.OperationId == Guid.Empty || reviewerId == Guid.Empty ||
            contactId == Guid.Empty || decision == ApprovalDecision.Approve && contactId is null ||
            draft.DraftVersion != draft.Selection.DraftVersion ||
            decision is not (ApprovalDecision.Approve or ApprovalDecision.Reject))
            throw InvalidDraft();
        var parsed = JsonSerializer.Deserialize<DraftPayload>(draft.Payload, PayloadReadOptions) ?? throw InvalidDraft();
        if (parsed.OperationId != draft.Selection.OperationId || parsed.Selection is not { } selection ||
            selection.ReviewerId != reviewerId || selection.Version != draft.Selection.SelectionVersion ||
            selection.ContactId != draft.Selection.ContactId)
            throw InvalidDraft();
        var intent = new RegistrationDecisionIntent(parsed.OperationId, contactId, reviewerId,
            decision == ApprovalDecision.Approve ? "approved" : "rejected", decidedAt.ToUniversalTime());
        var payload = JsonSerializer.Serialize(parsed with { DecisionIntent = intent });
        if (payload.Length > MaximumPayloadLength)
            throw InvalidDraft();
        var patch = new Entity(EntityName, draft.Selection.DraftId)
        {
            RowVersion = draft.DraftVersion,
            ["new_payload"] = payload,
            ["new_draftstatus"] = new OptionSetValue(decision == ApprovalDecision.Approve ? 100000003 : 100000002)
        };
        return new UpdateRequest { Target = patch, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches };
    }

    /// <summary>重新核對雙向原案所使用的兩列，拒絕選擇投影期間的更新或取消。</summary>
    private static bool SelectionVersionsMatch(IOrganizationService service, Guid approvalId, Guid draftId,
        string approvalVersion, string draftVersion, CancellationToken ct) =>
        RetrieveSelectionRow(service, EntityName, draftId, ct, "versionnumber")?.RowVersion == draftVersion &&
        RetrieveSelectionRow(service, ApprovalEntity, approvalId, ct, "versionnumber")?.RowVersion == approvalVersion;

    /// <summary>只取原候選且位於同一教會的有效會友。拒絕截斷、轉籍、重複或名冊範圍變動。</summary>
    private static IReadOnlyList<RegistrationSelectionCandidate>? ReadSelectionCandidates(IOrganizationService service,
        Guid church, Guid[] ids, CancellationToken ct)
    {
        if (ids.Length == 0)
            return Array.Empty<RegistrationSelectionCandidate>();
        var query = new QueryExpression("contact")
        {
            TopCount = ids.Length + 1,
            ColumnSet = new ColumnSet("parentcustomerid", "statecode", "fullname", "mobilephone")
        };
        query.Criteria.AddCondition("parentcustomerid", ConditionOperator.Equal, church);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        query.Criteria.AddCondition("contactid", ConditionOperator.In, ids.Cast<object>().ToArray());
        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is not { MoreRecords: false } || rows.Entities.Count != ids.Length)
            return null;
        var expected = new HashSet<Guid>(ids);
        var mapped = new Dictionary<Guid, RegistrationSelectionCandidate>(ids.Length);
        foreach (var row in rows.Entities)
        {
            if (row is not { LogicalName: "contact" } || !expected.Remove(row.Id) ||
                !SelectionReference(row, "parentcustomerid", "account", church) ||
                row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
                row.GetAttributeValue<string>("fullname") is not { Length: > 0 and <= 160 } name ||
                string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl) ||
                row.GetAttributeValue<string>("mobilephone") is not { Length: >= 3 and <= 50 } phone ||
                !char.IsAsciiDigit(phone[^3]) || !char.IsAsciiDigit(phone[^2]) || !char.IsAsciiDigit(phone[^1]))
                return null;
            mapped.Add(row.Id, new RegistrationSelectionCandidate(row.Id, name, phone[^3..]));
        }
        return Array.AsReadOnly(ids.Select(id => mapped[id]).ToArray());
    }

    /// <summary>只在短租約內按固定表與正式 ID 讀回。只有明確不存在才視為拒絕，其他故障交既有 owner。</summary>
    private static Entity? RetrieveSelectionRow(IOrganizationService service, string table, Guid id, CancellationToken ct,
        params string[] columns)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            var row = service.Retrieve(table, id, new ColumnSet(columns));
            ct.ThrowIfCancellationRequested();
            return row is not null && row.LogicalName == table && row.Id == id ? row : null;
        }
        catch (FaultException<OrganizationServiceFault> fault) when (fault.Detail?.ErrorCode == unchecked((int)0x80040217))
        {
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }

    /// <summary>正式 Lookup 必須同時核對實體與識別。</summary>
    private static bool SelectionReference(Entity row, string column, string table, Guid id) =>
        row.GetAttributeValue<EntityReference>(column) is { } reference && reference.LogicalName == table && reference.Id == id;

    /// <summary>限定由草稿保存的 LINE user ID 形狀作為綁定主體。</summary>
    private static bool ValidLineUser(string value) => value.Length == 33 && value[0] == 'U' &&
        !value.AsSpan(1).ContainsAnyExcept(LineUserHex);

    /// <summary>核對原草稿及簽核關聯後，取已保存的唯一候選。零筆或多筆時由行政同工核對目標。</summary>
    internal static Guid? ReadSingleReviewCandidateForNotice(IOrganizationService service, PendingRegistration request,
        Guid draftId, Guid approvalId, DateTimeOffset now, CancellationToken ct)
    {
        var draft = ReadApprovalDraft(service, draftId, ct);
        var payload = VerifyPayload(draft, request, now.UtcDateTime);
        if (draft.Id != draftId || approvalId == Guid.Empty ||
            draft.GetAttributeValue<EntityReference>("new_approvalid") is not { LogicalName: ApprovalEntity, Id: var linked } ||
            linked != approvalId)
            throw InvalidDraft();
        if (payload.CandidateContactIds is [var candidate])
            return candidate != Guid.Empty ? candidate : throw InvalidDraft();
        return null;
    }

    /// <summary>建案保留與關聯共用同一草稿投影和已發布的並行條件。</summary>
    private static Entity ReadApprovalDraft(IOrganizationService service, Guid draftId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (draftId == Guid.Empty)
            throw InvalidDraft();
        D365TenantSettingsStore.VerifyPublishedKey(service, EntityName, "new_ak_memberdraft", "new_lineuserid",
            requireConcurrency: true);
        ct.ThrowIfCancellationRequested();
        var draft = service.Retrieve(EntityName, draftId,
            new ColumnSet("new_tenantid", "new_lineuserid", "new_payload", "new_draftstatus", "new_expireson",
                "statecode", "new_approvalid", "versionnumber"));
        ct.ThrowIfCancellationRequested();
        return draft ?? throw InvalidDraft();
    }

    /// <summary>確認 D365 列版本可供原子條件更新，缺少版本時停止。</summary>
    private static string RequireVersion(Entity draft) =>
        draft.RowVersion is { Length: >= 1 and <= 20 } version && version[0] != '0' &&
        ulong.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out _) ? version : throw InvalidDraft();

    /// <summary>
    /// F9 憑證或回覆遺失時，固定從同一事件的四欄鍵讀回。只有已發布 Active 鍵及完整零筆可回空，
    /// 既有連結不一致由上層拒絕。此結果不能單獨證明未知的建立未提交。
    /// </summary>
    private static Entity? FindApprovalByEvent(IOrganizationService service, ApprovalRequest request, ColumnSet columns,
        CancellationToken ct)
    {
        var metadata = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = ApprovalEntity,
            EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
            RetrieveAsIfPublished = false
        }) as RetrieveEntityResponse;
        ct.ThrowIfCancellationRequested();
        if (metadata?.EntityMetadata is not { LogicalName: ApprovalEntity } entity ||
            entity.Keys?.Where(key => key?.LogicalName == "new_ak_approval_event").Take(2).ToArray() is not
                [{ EntityKeyIndexStatus: EntityKeyIndexStatus.Active, KeyAttributes: { Length: 4 } attributes }] ||
            !attributes.Order(StringComparer.Ordinal).SequenceEqual(
                ["new_subjectentity", "new_subjectid", "new_tenantid", "new_type"], StringComparer.Ordinal))
            throw InvalidDraft();

        var query = new QueryExpression(ApprovalEntity) { TopCount = 2, ColumnSet = columns };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, request.TenantId);
        query.Criteria.AddCondition("new_type", ConditionOperator.Equal, request.Type);
        query.Criteria.AddCondition("new_subjectentity", ConditionOperator.Equal, request.SubjectEntity);
        query.Criteria.AddCondition("new_subjectid", ConditionOperator.Equal, request.SubjectId.ToString("N"));
        var result = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (result is null || result.MoreRecords || result.Entities.Count > 1)
            throw InvalidDraft();
        return result.Entities.Count == 0 ? null : result.Entities[0] ?? throw InvalidDraft();
    }

    /// <summary>以同一教會與主體業務鍵取得至多一筆，驗證完成才發布既有正式識別。</summary>
    /// <summary>建立尚未寫入的草稿候選，供邀請 owner 與邀請耗用放進同一原子交易。</summary>
    internal static Entity CreatePendingCandidate(PendingRegistration request, DateTimeOffset now, string? prebuiltPayload = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        var payload = prebuiltPayload ?? JsonSerializer.Serialize(new DraftPayload(1, request.Scope.ChannelId,
            request.OperationId, request.Name, request.Phone, request.CandidateContactIds.Order().ToArray()));
        if (payload.Length > MaximumPayloadLength)
            throw InvalidDraft();
        return new Entity(EntityName, Guid.NewGuid())
        {
            ["new_name"] = "會友註冊待審草稿",
            ["new_tenantid"] = new EntityReference("account", request.Scope.ChurchId),
            ["new_lineuserid"] = request.LineUserId,
            ["new_payload"] = payload,
            ["new_draftstatus"] = new OptionSetValue(PendingStatus),
            ["new_expireson"] = now.AddDays(30).UtcDateTime
        };
    }

    /// <summary>依原教會／主體唯一鍵讀回待審草稿並比對原伺服器作業，供同邀請交易恢復使用。</summary>
    internal static Guid? ReadExisting(IOrganizationService service, PendingRegistration request, DateTime now,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var query = new QueryExpression(EntityName)
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_tenantid", "new_lineuserid", "new_payload", "new_draftstatus", "new_expireson",
                "statecode")
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, request.Scope.ChurchId);
        query.Criteria.AddCondition("new_lineuserid", ConditionOperator.Equal, request.LineUserId);
        var result = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (result is null || result.MoreRecords || result.Entities.Count > 1)
            throw InvalidDraft();
        return result.Entities.Count == 0 ? null : VerifyExisting(result.Entities[0], request, now);
    }

    /// <summary>只續辦當前範圍的原草稿。重送時候選資料來源可能已變，保留原本保存的候選。</summary>
    private static Guid VerifyExisting(Entity row, PendingRegistration request, DateTime now)
    {
        _ = VerifyPayload(row, request, now);
        return row.Id;
    }

    /// <summary>比對原身份、原作業和已保存的資料形狀，供建案保留與既有草稿讀回。</summary>
    private static DraftPayload VerifyPayload(Entity row, PendingRegistration request, DateTime now)
    {
        if (row is not { LogicalName: EntityName } || row.Id == Guid.Empty ||
            row.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account", Id: var tenant } ||
            tenant != request.Scope.ChurchId || row.GetAttributeValue<string>("new_lineuserid") != request.LineUserId ||
            row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
            row.GetAttributeValue<OptionSetValue>("new_draftstatus") is not { Value: PendingStatus } ||
            row.GetAttributeValue<DateTime?>("new_expireson") is not { Kind: DateTimeKind.Utc } expiry || expiry <= now)
            throw InvalidDraft();

        var payload = ReadPayload(row);
        if (payload.ChannelId != request.Scope.ChannelId || payload.OperationId != request.OperationId ||
            payload.Name != request.Name || payload.Phone != request.Phone)
            throw InvalidDraft();
        return payload;
    }

    /// <summary>讀取有界且版本已知的持久草稿。任何重複屬性均拒絕，正式 Channel 與原作業不可由後值覆寫。</summary>
    private static DraftPayload ReadPayload(Entity row)
    {
        if (row.GetAttributeValue<string>("new_payload") is not { Length: > 0 and <= MaximumPayloadLength } json)
            throw InvalidDraft();
        DraftPayload? payload;
        try { payload = JsonSerializer.Deserialize<DraftPayload>(json, PayloadReadOptions); }
        catch (JsonException) { throw InvalidDraft(); }
        if (payload is not { Version: 1 } || payload.ChannelId == Guid.Empty || payload.OperationId == Guid.Empty ||
            payload.Selection is { } selection && (selection.ReviewerId == Guid.Empty || selection.Version <= 0 ||
                selection.ContactId == Guid.Empty || selection.CreateNew == selection.ContactId.HasValue))
            throw InvalidDraft();
        return payload;
    }

    /// <summary>固定錯誤不帶出教會、草稿、電話或主體的原始值。</summary>
    private static InvalidOperationException InvalidDraft() => new("無法確認待審草稿與原作業相符。");

    /// <summary>單一草稿欄位的版本化文件，只在既有 D365 草稿權限與保留範圍內保存。</summary>
    private sealed record DraftPayload(int Version, Guid ChannelId, Guid OperationId, string Name, string Phone,
        Guid[] CandidateContactIds,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool ApprovalCreateReserved = false,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DraftSelection? Selection = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RegistrationDecisionIntent? DecisionIntent = null)
    {
        /// <summary>診斷只顯示型別名稱，避免輸出原始草稿內容。</summary>
        public override string ToString() => nameof(DraftPayload);
    }

    /// <summary>同次資料讀回的正式案件及候選，只在草稿更新候選形成前保留，不供外部序列化。</summary>
    private sealed record SelectionCase(Guid DraftId, string ApprovalVersion, DraftPayload Payload,
        RegistrationSelectionSnapshot Snapshot);

    /// <summary>保存在原草稿的明選最小資料。前置版本由草稿權威提供，審核人由 LIFF 驗證。</summary>
    private sealed record DraftSelection(Guid ReviewerId, long Version, Guid? ContactId, bool CreateNew);

    /// <summary>原 F9 決定後的固定續作資料，不含憑證或跨請求狀態。</summary>
    private sealed record RegistrationDecisionIntent(Guid OperationId, Guid? ContactId, Guid ReviewerId,
        string Outcome, DateTimeOffset DecidedAt);
}
