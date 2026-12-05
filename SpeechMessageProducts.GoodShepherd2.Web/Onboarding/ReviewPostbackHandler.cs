/*
 * 檔案整體說明
 * 目的與定位：將 G1-2 的 F9 開通審核記錄轉為產品審核命令，提供消耗憑證前的唯讀預檢及確認 F9 決定後的案件寫入。
 * 主要流程：核對固定平台、F8 身分、案件實體、用途及 C-027 的內容版本，再委派 ReviewService 重讀營運資格及案件。舊版或核驗不完整由產品服務拒絕。駁回原因必須由 F9 的權威資料解析。只對已確認的原駁回等待 F5 與 A0 接續，核准則等帳戶配發確認後指派 3a 並通知。
 * 信任與隔離：只接受 F9 分派器傳入的已驗資料，無 Webhook 或 HTTP 公開入口，不自行解析 LINE 事件、token 或原因索引。重送時傳入同一權威 F9 記錄與其已保存的決定，案件 CAS 與配發冪等由產品服務處理。三項核驗按鈕走獨立的 C-029 路徑。
 * 資源與驗證：所有資料限當次呼叫，不持有 Actor、案件、SDK、背景工作或快取。F9 歸還自有租約後才呼叫產品預檢及續作，並等待結果及傳遞取消。合成測試覆蓋預檢、駁回、舊版本和跨平台拒絕。Host Webhook 註冊與實機需另驗。
 */
using SpeechMessage.Access;
using SpeechMessage.Approvals;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>將固定平台的最終 F9 決定送往好牧人開通審核。</summary>
internal sealed class ReviewPostbackHandler(ReviewService review, Guid platformAccountId,
    ReviewRejectionFollowUp rejectionFollowUp, ReviewApprovalFollowUp? approvalFollowUp = null) : IApprovalTypedEventProcessor
{
    /// <summary>依權威審核列辨識固定平台、案件種類與正式識別，不讀取 Webhook 本文。</summary>
    bool IApprovalTypedEventProcessor.CanHandle(ApprovalTypedEvent approvalEvent) =>
        platformAccountId != Guid.Empty && approvalEvent.TenantId == platformAccountId &&
        approvalEvent.ApprovalId != Guid.Empty && approvalEvent.SubjectId != Guid.Empty &&
        approvalEvent.SubjectEntity == "new_tenantapplication" &&
        approvalEvent.ApproverFeature == GoodShepherd2OnboardingFeatures.Review &&
        VerificationEventType.TryParseReview(approvalEvent.Type, out _);

    /// <summary>將產品唯讀結果轉為 F9 預檢結果，未完整核驗時保留一次性憑證。</summary>
    async Task<ApprovalTypedDispatchStatus> IApprovalTypedEventProcessor.ValidateAsync(ApprovalTypedEvent approvalEvent,
        Actor actor, ApprovalDecision decision, string? resolvedRejectionReason, CancellationToken cancellationToken) =>
        MapResult(await ValidateAsync(approvalEvent, actor, decision, resolvedRejectionReason, cancellationToken)
            .ConfigureAwait(false));

    /// <summary>以 F9 已保存的決定接上產品 CAS 與既有續作，每次等待完成再交還 F9。</summary>
    async Task<ApprovalTypedDispatchStatus> IApprovalTypedEventProcessor.HandleAsync(ApprovalTypedEvent approvalEvent,
        Actor actor, ApprovalDecision decision, string? resolvedRejectionReason, CancellationToken cancellationToken) =>
        MapResult(await ApplyAsync(approvalEvent, actor, decision, resolvedRejectionReason, cancellationToken)
            .ConfigureAwait(false));

    /// <summary>只交付有限狀態，案件主鍵、帳戶及核驗資料都留在產品服務內。</summary>
    private static ApprovalTypedDispatchStatus MapResult(ReviewResult result) => result.Kind switch
    {
        ReviewResultKind.Ready => ApprovalTypedDispatchStatus.Ready,
        ReviewResultKind.Applied => ApprovalTypedDispatchStatus.Applied,
        ReviewResultKind.AlreadyProcessed => ApprovalTypedDispatchStatus.AlreadyProcessed,
        ReviewResultKind.Forbidden => ApprovalTypedDispatchStatus.Forbidden,
        ReviewResultKind.StaleVersion => ApprovalTypedDispatchStatus.StaleVersion,
        ReviewResultKind.ChecklistIncomplete => ApprovalTypedDispatchStatus.ChecklistIncomplete,
        _ => ApprovalTypedDispatchStatus.Invalid
    };

    /// <summary>在 F9 一次性憑證寫入前查核案件及營運資格，沒有案件寫入或配發。</summary>
    internal Task<ReviewResult> ValidateAsync(ApprovalTypedEvent approvalEvent, Actor reviewer, ApprovalDecision decision,
        string? resolvedRejectionReason, CancellationToken ct) =>
        HandleAsync(approvalEvent, reviewer, decision, resolvedRejectionReason, apply: false, ct);

    /// <summary>以已提交的 F9 決定執行產品寫入。重播由 F9 證實原決定，產品重新檢查案件版本及資格。</summary>
    internal Task<ReviewResult> ApplyAsync(ApprovalTypedEvent approvalEvent, Actor reviewer, ApprovalDecision decision,
        string? resolvedRejectionReason, CancellationToken ct) =>
        HandleAsync(approvalEvent, reviewer, decision, resolvedRejectionReason, apply: true, ct);

    /// <summary>預檢與正式寫入共用同一映射，避免第二階段改用目前版本或其他主體。</summary>
    private Task<ReviewResult> HandleAsync(ApprovalTypedEvent approvalEvent, Actor reviewer, ApprovalDecision decision,
        string? resolvedRejectionReason, bool apply, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (platformAccountId == Guid.Empty || approvalEvent.TenantId != platformAccountId ||
            reviewer.TenantId != platformAccountId || reviewer.Product != GoodShepherd2Product.Name || reviewer.ContactId == Guid.Empty)
            return Task.FromResult(new ReviewResult(ReviewResultKind.Forbidden, Guid.Empty));

        if (approvalEvent.ApprovalId == Guid.Empty || approvalEvent.SubjectId == Guid.Empty ||
            approvalEvent.SubjectEntity != "new_tenantapplication" || approvalEvent.ApproverFeature != GoodShepherd2OnboardingFeatures.Review ||
            !VerificationEventType.TryParseReview(approvalEvent.Type, out int reviewVersion))
            return Task.FromResult(new ReviewResult(ReviewResultKind.Invalid, Guid.Empty));

        ReviewDecision? productDecision = decision switch
        {
            ApprovalDecision.Approve when resolvedRejectionReason is null => ReviewDecision.Approve,
            ApprovalDecision.Reject when resolvedRejectionReason is { Length: > 0 and <= 20 } &&
                !string.IsNullOrWhiteSpace(resolvedRejectionReason) && !resolvedRejectionReason.Any(char.IsControl) => ReviewDecision.Reject,
            _ => null
        };
        if (productDecision is null) return Task.FromResult(new ReviewResult(ReviewResultKind.Invalid, Guid.Empty));

        var command = new ReviewCommand(approvalEvent.SubjectId, reviewVersion, productDecision.Value, resolvedRejectionReason);
        return apply ? ApplyDecisionAsync(command, reviewer.ContactId, ct) : review.ValidateAsync(command, reviewer.ContactId, ct);
    }

    /// <summary>先完成產品決定及帳戶配發，再接續相符的核准或駁回。唯讀預檢及不符的重播不執行通知。</summary>
    private async Task<ReviewResult> ApplyDecisionAsync(ReviewCommand command, Guid reviewerId, CancellationToken ct)
    {
        var result = await review.DecideAsync(command, reviewerId, ct).ConfigureAwait(false);
        if (result.RejectionConfirmed)
            await rejectionFollowUp.CompleteAsync(command, reviewerId, ct).ConfigureAwait(false);
        if (approvalFollowUp is not null && result.TenantAccountId is { } tenantId && tenantId != Guid.Empty)
            await approvalFollowUp.CompleteAsync(command, reviewerId, ct).ConfigureAwait(false);
        return result;
    }
}
