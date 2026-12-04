/*
 * 檔案整體說明
 * 目的與定位：接續已由 F9 驗證且已提交的開通駁回，先以固定 T00 發送婉拒，再替當案申請人指派 A0。
 * 主要流程：依正式案件、內容版次、原審核人及理由讀回已駁回列，從權威案件取唯一收件人。
 * 使用案件及版次產生固定發送鍵。F5 必須確認接受，才再次讀回相同資料列並接續同一 A0 指派。
 * 信任與隔離：平台帳戶及 T00 由 Host 指定。產品轉接契約只交付當次資料，實際發送仍須由 F5 核對權威範圍及完整名單。
 * 資源與失敗：每個依賴由 Host 或呼叫 scope 擁有，所有操作在當次呼叫內依序等待。取消、讀回異常、
 * 推播未確認或宮格指派失敗均中止。續作沿用原發送鍵及固定宮格目標，由 F5 防止重送。
 * 本檔沒有資源所有權、跨事件狀態或背景工作。合成測試注入指派中斷、發送未知及收件人變動。
 */
using LineMessagingProcessor.RichMenus;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>供平台開通通知委派 F5 的產品入口。傳入的案件及收件人必須再次核對權威範圍。</summary>
internal interface IPlatformApplicationPush
{
    /// <summary>以正式案件核對收件人是該案申請人或通過 F8 的營運者。只有 F5 已確認接受才回 true，未知結果沿原紀錄對帳。</summary>
    Task<bool> SendAsync(Guid platformId, string channelId, Guid applicationId, string recipientId,
        string text, string operationKey, CancellationToken ct);
}

/// <summary>完成已確認駁回的通知與 A0 回復。只攜帶當次操作資料，傳輸與租約由注入依賴管理。</summary>
internal sealed class ReviewRejectionFollowUp(IReviewStore store, IPlatformApplicationPush push,
    ILineRichMenuAssignmentWorkflow menus, Guid platformId, string channelId)
{
    /// <summary>固定的駁回業務事件前綴。F5 依此把收件範圍限於當案申請人，並沿用既有發送鍵。</summary>
    internal const string OperationPrefix = "onboarding-rejected:";

    /// <summary>以已驗 F9 原決定讀回權威收件人。確認發送後重新核對相同資料列才指派 A0。</summary>
    internal async Task CompleteAsync(ReviewCommand command, Guid reviewerId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (platformId == Guid.Empty || !LineMessagingProcessor.AspNetCore.Webhooks.WebhookOptions.IsValidChannelId(channelId) ||
            command.Decision != ReviewDecision.Reject)
            throw new InvalidOperationException("The platform rejection follow-up is not configured for this decision.");

        var application = await ReadRejectionAsync(command, reviewerId, ct).ConfigureAwait(false);
        string operationKey = FormattableString.Invariant($"{OperationPrefix}{application.Id:N}:{command.ExpectedReviewVersion}");
        string text = $"您的開通申請未通過。原因：{application.RejectionReason}";
        ct.ThrowIfCancellationRequested();
        if (!await push.SendAsync(platformId, channelId, application.Id, application.ApplicantLineUserId, text, operationKey, ct)
            .ConfigureAwait(false))
            throw new InvalidOperationException("The platform rejection notification was not confirmed.");

        var current = await ReadRejectionAsync(command, reviewerId, ct).ConfigureAwait(false);
        if (current.Version != application.Version || current.ApplicantLineUserId != application.ApplicantLineUserId)
            throw new InvalidOperationException("The rejection changed before menu assignment.");
        ct.ThrowIfCancellationRequested();
        await menus.AssignOrThrowAsync(current.ApplicantLineUserId, "A0", ct).ConfigureAwait(false);
    }

    /// <summary>只回傳同案、同版、原審核人及理由相符的已提交列，且收件人須為正規 LINE ID。</summary>
    private async Task<TenantApplication> ReadRejectionAsync(ReviewCommand command, Guid reviewerId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var row = await store.FindByIdAsync(GoodShepherd2Product.Name, command.ApplicationId, ct).ConfigureAwait(false);
        if (row is null || row.Product != GoodShepherd2Product.Name || row.Id != command.ApplicationId ||
            row.Status != ApplicationStatus.Rejected || row.ReviewVersion != command.ExpectedReviewVersion ||
            string.IsNullOrWhiteSpace(row.Version) || row.ReviewerContactId != reviewerId || !row.ReviewedAtUtc.HasValue ||
            string.IsNullOrWhiteSpace(row.RejectionReason) ||
            !string.Equals(row.RejectionReason, command.RejectionReason, StringComparison.Ordinal) ||
            !PlatformReviewRecipients.ValidUserId(row.ApplicantLineUserId))
            throw new InvalidOperationException("The saved rejection could not be verified for this follow-up.");
        return row;
    }
}
