/*
檔案整體說明
目的與定位：G1-7 待審草稿的服務邊界，供 LIFF 註冊送審流程核對原主體及教會。
主要功能與流程：先比對伺服器已解析範圍及已驗證的 LIFF 身分，再由產品配發權威
借固定組織 SDK 租約。送審透過 Core 比對本教會的有界 Contact 候選，再重驗教會產品、營運狀態、配發及
身分以保存待審草稿。已配置 F9／F5 時在同一請求以原作業續辦審核。HTTP 票證提供伺服器核定範圍及作業。
一般註冊由草稿 owner 依原作業保存；ProxyRegistration 使用原邀請資料 owner，在單一交易同時消耗原 Webhook 邀請、建立待審草稿及唯一稽核，之後才沿既有 F9 建案與收件流程續作。
現行教會與 Channel 核對成功後，在同一租約讀回或保存草稿，
或確認先前由 F9 建立的審核事件並以原列版本關聯。若建案回覆遺失，以四欄鍵查證同一事件，
分別回傳授權拒絕、權威查無及已確認的正式識別。
使用邊界與維護：呼叫端擁有 LIFF 核身及教會選擇授權，不能採表單或路由的身分作為
已驗來源。此服務借用既有租約執行器，沒有獨立連線、快取、背景程序或持續資料保留。
身份與草稿命令只用於單次操作。同步 SDK 返回及租約歸還後才交付正式識別。
未知邀請交易依原 InviteId／Webhook OperationId／教會與草稿業務鍵唯讀對帳，授權拒絕回空。合成 SDK 驗證普通草稿順序與代理邀請同交易，實機另依停寫放行。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Approvals;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd.Core.Registration;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;

namespace SpeechMessageProducts.GoodShepherd2.Web.Members;

/// <summary>已確認的正式草稿主鍵，可供後續 F9 建案使用。</summary>
/// <param name="DraftId">正式草稿資料列識別。</param>
internal sealed record RegistrationDraftReceipt(Guid DraftId);

/// <summary>已核對草稿及正式關聯的回執，供呼叫端決定後續發送。</summary>
/// <param name="ApprovalId">已確認關聯的正式審核單識別。</param>
internal sealed record RegistrationApprovalReceipt(Guid ApprovalId);

/// <summary>已授權的單次事件查證，只包含正式識別或權威查無，沒有卡片憑證。</summary>
/// <param name="ApprovalId">已確認關聯的 ID。查無為空，不能據此重試提交未明的建立。</param>
internal sealed record RegistrationApprovalLookup(Guid? ApprovalId);

/// <summary>Invite owner 將原 ProxyRegistration 邀請耗用與草稿建立放進同一資料交易。</summary>
internal interface IProxyRegistrationDraftStore
{
    /// <summary>依原邀請與 Webhook OperationId 原子耗用邀請、建立草稿及稽核；同案重送只讀回原草稿。</summary>
    Guid? SavePending(InviteRedemption redemption, PendingRegistration request, DateTimeOffset now,
        CancellationToken cancellationToken);
}

/// <summary>儲存前失去註冊範圍時回固定拒絕。例外不保存教會、身分或草稿資料。</summary>
internal sealed class RegistrationScopeDeniedException() : Exception("無法確認本次註冊範圍。");

/// <summary>借用產品部署的固定組織、教會配發權威與時間來源，協調已核身的草稿保存與審核關聯。</summary>
internal sealed class RegistrationDraftSubmission(SchedulingOptions deployment, MenuJobChannelAuthority authority, TimeProvider clock,
    RegistrationReviewHandler? reviewHandler = null, IProxyRegistrationDraftStore? proxyStore = null)
{
    /// <summary>借用同一請求內具完整 F9／F5 依賴的轉接。</summary>
    private RegistrationReviewHandler? ReviewHandler { get; } = reviewHandler;

    /// <summary>以原 ProxyRegistration 回執執行一般候選及 F9 續作，但由邀請 owner 同交易保存草稿與邀請耗用。</summary>
    internal Task<Guid> SubmitProxyAsync(InviteRedemption redemption, LiffIdentity identity, string name, string phone,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(redemption);
        ArgumentNullException.ThrowIfNull(identity);
        if (proxyStore is null || ReviewHandler is null)
            throw new RegistrationScopeDeniedException();
        if (redemption.Purpose != InvitePurpose.ProxyRegistration || redemption.TargetContactId.HasValue ||
            redemption.InviteId == Guid.Empty || redemption.OperationId == Guid.Empty ||
            redemption.SourceWebhookEventId is not { Length: >= 1 and <= 128 } ||
            !string.Equals(redemption.LineUserId, identity.UserId, StringComparison.Ordinal))
            throw new RegistrationScopeDeniedException();

        var operation = new ReviewStore(this, redemption.Scope, identity, redemption.LineUserId, redemption);
        return new ProxyRegistrationService(new RegistrationService(operation))
            .SubmitAsync(redemption, name, phone, ct);
    }

    /// <summary>
    /// 在已核身的教會範圍送審，候選讀取及草稿保存各自重驗配發並歸還租約。
    /// 回執是待審草稿主鍵，候選資料只交給同一次 Core 流程。
    /// </summary>
    internal Task<Guid> SubmitAsync(InviteScope verifiedScope, LiffIdentity identity, RegistrationRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(request);
        return new RegistrationService(new ReviewStore(this, verifiedScope, identity, request.LineUserId)).SubmitAsync(request, ct);
    }

    /// <summary>
    /// 比對已驗範圍與身分，再以同一 SDK 租約確認配發及草稿。異組織租約的故障仍由既有診斷接收。
    /// </summary>
    internal RegistrationDraftReceipt? SavePending(InviteScope verifiedScope, LiffIdentity identity, PendingRegistration request,
        CancellationToken ct) =>
        InVerifiedScope(verifiedScope, identity, request, (service, now, token) =>
            new RegistrationDraftReceipt(D365RegistrationDraftStore.SavePending(service, request, now, token)), ct);

    /// <summary>委派邀請 owner 將原用途、Webhook 耗用與待審草稿在同一資料交易保存。</summary>
    internal RegistrationDraftReceipt? SavePendingProxy(InviteRedemption redemption, LiffIdentity identity,
        PendingRegistration request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (proxyStore is null || redemption.Scope != request.Scope || redemption.Scope.ChurchId == Guid.Empty ||
            redemption.Scope.ChannelId == Guid.Empty || redemption.Purpose != InvitePurpose.ProxyRegistration ||
            redemption.OperationId == Guid.Empty || request.OperationId == Guid.Empty ||
            identity.ExpiresAt <= clock.GetUtcNow() ||
            !string.Equals(redemption.LineUserId, identity.UserId, StringComparison.Ordinal) ||
            !string.Equals(request.LineUserId, identity.UserId, StringComparison.Ordinal) ||
            redemption.SourceWebhookEventId is not { Length: >= 1 and <= 128 })
            return null;
        var reviewId = proxyStore.SavePending(redemption, request, clock.GetUtcNow(), ct);
        return reviewId is Guid id && id != Guid.Empty ? new RegistrationDraftReceipt(id) : null;
    }

    /// <summary>同一已核身教會及當前 Channel 才可嘗試取得原草稿的唯一建案資格。</summary>
    internal bool? ReserveApprovalCreate(InviteScope verifiedScope, LiffIdentity identity, PendingRegistration request,
        Guid draftId, CancellationToken ct) =>
        InVerifiedScope(verifiedScope, identity, request, (service, now, token) =>
            new ApprovalCreateReservation(D365RegistrationDraftStore.ReserveApprovalCreate(service, request, draftId, now, token)), ct)
            ?.Allowed;

    /// <summary>當次租約內的保留結果。未授權由外層空值表示。</summary>
    private sealed record ApprovalCreateReservation(bool Allowed);

    /// <summary>
    /// F9 建案返回後以新的租約重驗 LIFF、教會與配發。呼叫端須以已確認的正式草稿產生審核命令，
    /// 配發或身分不符時回空。成功確認關聯才交付 ID，卡片及其明文憑證不進入本服務。
    /// </summary>
    internal RegistrationApprovalReceipt? LinkApproval(InviteScope verifiedScope, LiffIdentity identity,
        PendingRegistration request, ApprovalRequest approvalRequest, Guid approvalId, CancellationToken ct) =>
        InVerifiedScope(verifiedScope, identity, request, (service, now, token) =>
            new RegistrationApprovalReceipt(D365RegistrationDraftStore.LinkApproval(service, request, approvalRequest,
                approvalId, now, token) ?? throw new InvalidOperationException("缺少當次審核關聯確認。")), ct);

    /// <summary>
    /// 重新驗證教會與配發後，依正式原草稿及 F9 事件鍵讀回既有單。外層空值是授權拒絕，
    /// 查無回執仍不表示先前未知的提交已失敗。若找到同事件，可補缺失關聯，不重建或發送卡片。
    /// </summary>
    internal RegistrationApprovalLookup? RecoverApproval(InviteScope verifiedScope, LiffIdentity identity,
        PendingRegistration request, ApprovalRequest approvalRequest, CancellationToken ct) =>
        InVerifiedScope(verifiedScope, identity, request, (service, now, token) =>
            new RegistrationApprovalLookup(D365RegistrationDraftStore.LinkApproval(service, request, approvalRequest,
                null, now, token)), ct);

    /// <summary>在原申請與現行配發仍相符時讀原草稿的唯一候選，只回正式 Contact 識別。</summary>
    internal Guid? ReadSingleReviewCandidateForNotice(LiffIdentity identity, PendingRegistration request, Guid draftId,
        Guid approvalId, CancellationToken ct) =>
        InVerifiedScope(request.Scope, identity, request,
            (service, now, token) => new NoticeCandidate(D365RegistrationDraftStore.ReadSingleReviewCandidateForNotice(
                service, request, draftId, approvalId, now, token)), ct)?.ContactId;

    /// <summary>借用租約後的純值投影。識別只在該次送審處理使用。</summary>
    private sealed record NoticeCandidate(Guid? ContactId);

    /// <summary>把保存及關聯限制在同一個核身與配發邊界，SDK 返回後由租約管理器排空並歸還資源。</summary>
    private T? InVerifiedScope<T>(InviteScope verifiedScope, LiffIdentity identity, PendingRegistration request,
        Func<IOrganizationService, DateTimeOffset, CancellationToken, T> operation, CancellationToken ct)
        where T : class =>
        InVerifiedScope(verifiedScope, identity, request.Scope, request.LineUserId, operation, ct);

    /// <summary>從當次經驗證的來源取得短期 SDK 租約，候選查詢與保存使用一致的組織、身分及配發檢查。</summary>
    private T? InVerifiedScope<T>(InviteScope verifiedScope, LiffIdentity identity, InviteScope requestedScope, string subject,
        Func<IOrganizationService, DateTimeOffset, CancellationToken, T> operation,
        CancellationToken ct)
        where T : class
    {
        ct.ThrowIfCancellationRequested();
        if (verifiedScope.ChurchId == Guid.Empty || verifiedScope.ChannelId == Guid.Empty ||
            requestedScope != verifiedScope || !string.Equals(subject, identity.UserId, StringComparison.Ordinal) ||
            identity.ExpiresAt <= clock.GetUtcNow())
            return null;

        var scope = new JobScope(GoodShepherd2Product.Name, deployment.OrganizationId, verifiedScope.ChurchId);
        return authority.WithCurrentChannel<T>(scope, verifiedScope.ChannelId, (service, _, token) =>
        {
            var now = clock.GetUtcNow();
            if (identity.ExpiresAt <= now)
                return null;
            return operation(service, now, token);
        }, ct, requireRegistration: true);
    }

    /// <summary>
    /// 單次 Core 送審的資料轉接。只在當次操作保存已核身的來源資訊，使用者資料不留在容器或共享快取。
    /// </summary>
    private sealed class ReviewStore(RegistrationDraftSubmission submission, InviteScope verifiedScope, LiffIdentity identity,
        string subject, InviteRedemption? proxyRedemption = null) : IRegistrationReviewStore
    {
        /// <summary>
        /// 查詢本教會有效 Contact 的姓名及手機。沿用匯入的姓名欄條件，電話格式和精確姓名由 Core 比對。
        /// 來源尚有後頁時拒絕送審，避免把部分候選當成完整結果。
        /// </summary>
        public Task<RegistrationCandidateBatch> ReadCandidatesAsync(InviteScope scope, string name, string phone, CancellationToken ct) =>
            Task.FromResult(submission.InVerifiedScope(verifiedScope, identity, scope, subject,
                (service, _, token) => ReadCandidates(service, scope.ChurchId, name, token), ct) ?? throw new RegistrationScopeDeniedException());

        /// <summary>重驗當前配發及已核身的主體後保存待審草稿，回傳原作業及同一個正式範圍。</summary>
        public async Task<RegistrationReviewReceipt> SavePendingAsync(PendingRegistration review, CancellationToken ct)
        {
            var result = (proxyRedemption is null
                ? submission.SavePending(verifiedScope, identity, review, ct)
                : submission.SavePendingProxy(proxyRedemption, identity, review, ct))
                ?? throw new RegistrationScopeDeniedException();
            if (submission.ReviewHandler is { } handler)
                await handler.SubmitAsync(submission, identity, review, result.DraftId, ct).ConfigureAwait(false);
            return new RegistrationReviewReceipt(review.Scope, review.OperationId, result.DraftId);
        }

        /// <summary>將已核對的有限 SDK 投影脫離租約。越界或無效狀態先拒絕，Core 再驗正式主鍵唯一性。</summary>
        private static RegistrationCandidateBatch ReadCandidates(IOrganizationService service, Guid church, string name, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var query = new QueryExpression("contact")
            {
                ColumnSet = new ColumnSet("parentcustomerid", "statecode", "fullname", "mobilephone"),
                PageInfo = new PagingInfo { Count = CandidateMatcher.MaximumRecords, PageNumber = 1 }
            };
            query.Criteria.AddCondition("parentcustomerid", ConditionOperator.Equal, church);
            query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
            query.Criteria.AddCondition("fullname", ConditionOperator.Equal, name);
            query.AddOrder("contactid", OrderType.Ascending);
            var batch = service.RetrieveMultiple(query);
            ct.ThrowIfCancellationRequested();
            if (batch is null || batch.Entities.Count > CandidateMatcher.MaximumRecords)
                throw InvalidScope();
            if (batch.MoreRecords)
                return new RegistrationCandidateBatch([], true);

            var candidates = new List<RegistrationCandidate>(batch.Entities.Count);
            foreach (var row in batch.Entities)
            {
                ct.ThrowIfCancellationRequested();
                if (row is not { LogicalName: "contact" } || row.Id == Guid.Empty ||
                    row.GetAttributeValue<EntityReference>("parentcustomerid") is not { LogicalName: "account" } tenant ||
                    tenant.Id != church || row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 })
                    throw InvalidScope();
                candidates.Add(new RegistrationCandidate(church, row.Id, row.GetAttributeValue<string>("fullname"),
                    row.GetAttributeValue<string>("mobilephone")));
            }
            return new RegistrationCandidateBatch(candidates.AsReadOnly(), false);
        }

        /// <summary>固定錯誤不含查詢姓名、電話或身分。</summary>
        private static InvalidOperationException InvalidScope() => new("無法確認註冊候選或草稿的權威範圍。");
    }
}
