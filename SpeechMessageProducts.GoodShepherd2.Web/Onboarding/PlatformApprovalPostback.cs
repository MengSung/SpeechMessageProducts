/*
 * 檔案整體說明
 * 目的與定位：接續既有 Webhook 中由 Host 固定 T00 分流的 F9 核准或駁回，將有限的決定結果交給平台 F5。
 * 主要流程：等待 F9 驗證權威審核事件及完成產品處理，再核對回傳事件的正式主鍵、平台、案件種類及版本。
 * 只以原已驗 LINE 來源與事件鍵要求回覆，F5 必須再次驗證案件與收件資格。
 * 信任與隔離：本檔不解析外部傳入的平台識別、原因或收件人清單。拒絕、未辦理及範圍不符均無推播。
 * 資源與驗證：F9 與 F5 各自擁有租約及傳輸，依序完整等待。憑證、事件及收件人只存於目前佇列 scope，
 * 不另建工作、重試或記錄。合成測試核對來源、事件範圍及未確認送出時的故障回報。
 */
using LineMessagingProcessor.AspNetCore.Webhooks;
using SpeechMessage.Approvals;
using SpeechMessageProducts.GoodShepherd2.Web.Approvals;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>已驗 T00 事件到 F9 與 F5 的平台轉接，存續於單次 Webhook scope。</summary>
internal sealed class PlatformApprovalPostback(Guid platformId, string channelId, IApprovalTypedEventDispatcher dispatcher,
    IApprovalTypedEventProcessor processor, IPlatformApplicationPush push) : IPlatformApprovalPostback
{
    /// <summary>等待權威決定與回覆，F5 未確認接受時保留原事件識別並交佇列診斷。</summary>
    public async ValueTask HandleAsync(ApprovalDecisionInput input, WebhookEnvelope envelope, string sourceLineUserId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (platformId == Guid.Empty || !WebhookOptions.IsValidChannelId(channelId) ||
            envelope.ChannelId != channelId || !PlatformReviewRecipients.ValidUserId(sourceLineUserId))
            return;

        var result = await dispatcher.DispatchAsync(input, envelope.ChannelId, sourceLineUserId, processor, cancellationToken)
            .ConfigureAwait(false);
        if (result.AuthorizedEvent is not { } approvalEvent || approvalEvent.ApprovalId != input.ApprovalId ||
            approvalEvent.TenantId != platformId || approvalEvent.SubjectId == Guid.Empty ||
            approvalEvent.SubjectEntity != "new_tenantapplication" ||
            approvalEvent.ApproverFeature != GoodShepherd2OnboardingFeatures.Review ||
            !VerificationEventType.TryParseReview(approvalEvent.Type, out _))
            return;

        string? text = result.Status switch
        {
            ApprovalTypedDispatchStatus.Applied or ApprovalTypedDispatchStatus.AlreadyProcessed => "此審核已有決定。",
            ApprovalTypedDispatchStatus.Expired => "此審核已到期。",
            ApprovalTypedDispatchStatus.StaleVersion => "申請內容已更新，請看最新卡片。",
            ApprovalTypedDispatchStatus.ChecklistIncomplete => "請完成三項核驗後再核准。",
            _ => null
        };
        if (text is null) return;

        // 續作完成與重播使用一致的決定文字，避免同一 F5 事件鍵遇到不同訊息內容。
        cancellationToken.ThrowIfCancellationRequested();
        if (!await push.SendAsync(platformId, channelId, approvalEvent.SubjectId, sourceLineUserId, text,
            envelope.CorrelationId, cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("The platform approval response was not confirmed.");
    }
}
