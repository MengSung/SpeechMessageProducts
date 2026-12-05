/*
 * 檔案整體說明
 * 目的與定位：C-044 核准確定且帳戶已建立後，將當案申請人切換至 T00 3a 並送出固定 LIFF 啟用通知。
 * 主要功能與流程：重讀同案同版的核准狀態及審核稽核，先指派 3a，再重讀案件確認收件人未變，最後以原案件與版次的固定 F5 鍵發送。
 * 使用邊界與維護：Host 固定平台、頻道與 LIFF ID。呼叫者不提供收件人、連結或通知正文。F5 再重驗唯一申請人，連結的案件 GUID 只作啟用端點的查找提示。
 * 資源與失敗：不保存跨事件資料。宮格、SDK 與傳輸資源由借入服務擁有，各步驟等待完成及傳遞取消。未確認結果向原處理器回報，重播沿用同案同版識別。
 * 驗證方式：合成 Kestrel 事件驗證正式核准後的指派與通知順序、有效事件重送及資源歸還。離線證據不代表已發到 LINE。
 */
using LineMessagingProcessor.AspNetCore.Webhooks;
using LineMessagingProcessor.RichMenus;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Webhooks.SpeechMessageOa;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>固定平台核准續作，只由已確認案件與帳戶配發的產品審核處理器呼叫。</summary>
internal sealed class ReviewApprovalFollowUp(IReviewStore store, IPlatformApplicationPush push,
    ILineRichMenuAssignmentWorkflow menus, Guid platformId, string channelId, string? liffId)
{
    /// <summary>讓 F5 限制收件人為當案唯一申請人；原決定重送維持同一業務鍵。</summary>
    internal const string OperationPrefix = "onboarding-approved:";

    /// <summary>只有同案核准且完整權威讀回才能先換宮格再發通知。指派後若案件有異動便停止後續發送。</summary>
    internal async Task CompleteAsync(ReviewCommand command, Guid reviewerId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (platformId == Guid.Empty || !WebhookOptions.IsValidChannelId(channelId) ||
            command.Decision != ReviewDecision.Approve)
            throw new InvalidOperationException("The platform approval follow-up is not configured for this decision.");

        string link = SpeechMessageOaA0RichMenuCatalog.ActivationLink(liffId, command.ApplicationId);
        var application = await ReadApprovalAsync(command, reviewerId, ct).ConfigureAwait(false);
        await menus.AssignOrThrowAsync(application.ApplicantLineUserId,
            SpeechMessageOaA0RichMenuCatalog.ActivationMenu, ct).ConfigureAwait(false);
        var current = await ReadApprovalAsync(command, reviewerId, ct).ConfigureAwait(false);
        if (current.Version != application.Version || current.ApplicantLineUserId != application.ApplicantLineUserId)
            throw new InvalidOperationException("The approval changed before its notification.");

        string operationKey = FormattableString.Invariant($"{OperationPrefix}{current.Id:N}:{command.ExpectedReviewVersion}");
        string message = $"您的好牧人開通申請已核准，請完成啟用。\n{link}";
        if (!await push.SendAsync(platformId, channelId, current.Id, current.ApplicantLineUserId, message, operationKey, ct)
            .ConfigureAwait(false))
            throw new InvalidOperationException("The platform approval notification was not confirmed.");
    }

    /// <summary>只回交相同申請、內容版次、原決定者與完整核驗的正式核准快照。</summary>
    private async Task<TenantApplication> ReadApprovalAsync(ReviewCommand command, Guid reviewerId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var row = await store.FindByIdAsync(GoodShepherd2Product.Name, command.ApplicationId, ct).ConfigureAwait(false);
        if (row is null || row.Product != GoodShepherd2Product.Name || row.Id != command.ApplicationId ||
            row.Status != ApplicationStatus.Approved || row.ReviewVersion != command.ExpectedReviewVersion ||
            string.IsNullOrWhiteSpace(row.Version) || row.ReviewerContactId != reviewerId || !row.ReviewedAtUtc.HasValue ||
            !row.VerificationChecklist.IsComplete || row.RejectionReason is not null ||
            !PlatformReviewRecipients.ValidUserId(row.ApplicantLineUserId))
            throw new InvalidOperationException("The saved approval could not be verified for this follow-up.");
        return row;
    }
}
