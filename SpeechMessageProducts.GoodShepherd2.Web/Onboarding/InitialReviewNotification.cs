/*
 * 檔案整體說明
 * 目的與定位：把已成立申請的首張營運審核卡交付既有 F5，提供送件流程接續審核的產品操作。
 * 主要流程：讀回固定產品的待審案件、取得完整有效營運名單，再依當時權威內容建立 F9 及核驗按鈕。
 * 成卡後重讀正式案件與資料列版本，內容、狀態或核驗資料變動即停止發送；F5 再驗同案的全部營運人員。
 * 信任與隔離：平台、T00 及營運名單來源由 Host 固定。呼叫者只提交已成立的案件 ID 及內容版本，
 * 不可傳入卡片、收件者或憑證。發送鍵取自案件及內容版次，未知結果保留同鍵，交既有 F5 對帳。
 * 資源與驗證：所有查詢與發送依序 await，SDK、簽章器與 HTTP 仍由原 owner 管理。
 * 不保留卡片憑證、即時名單或背景工作。合成測試驗證正確案件可送，成卡後版本有異動則零發送。
 */
using LineMessagingProcessor.AspNetCore.Webhooks;
using SpeechMessage.Approvals;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>串接正式案件、營運名單、F9 建卡與 F5。送件與同一表單重送使用相同的可恢復路徑。</summary>
internal sealed class InitialReviewNotification(IReviewStore cases, IPlatformApprovalCardService approvals,
    VerificationPostbackSigner signer, PlatformApplicationPush push, Func<CancellationToken, Task<IReadOnlyList<string>>> listOperators,
    Guid platformId, string channelId)
{
    /// <summary>保留此類通知的伺服器事件前綴，供既有 F5 主機辨識必須全員重驗 F8 的初次審核卡。</summary>
    internal const string OperationPrefix = "onboarding-review:";

    private static readonly IReadOnlyList<string> RejectionReasons = Array.AsReadOnly(
        new[] { "資格資料不符", "無法確認公開電話", "無法確認代表人" });

    /// <summary>先以原表單與已驗身分讀回本案，再送同案同版首張卡。已結案或 F9 到期時保留既有送件結果。</summary>
    internal async Task SendForSubmissionAsync(ITenantApplicationStore applications, ApplyResult result, string applicantId,
        CancellationToken ct)
    {
        var application = await applications.FindByCorrelationIdAsync(GoodShepherd2Product.Name, result.CorrelationId, ct)
            .ConfigureAwait(false);
        if (application is null || application.Id == Guid.Empty || application.Product != GoodShepherd2Product.Name ||
            application.CorrelationId != result.CorrelationId || application.CaseNumber != result.CaseNumber ||
            !string.Equals(application.ApplicantLineUserId, applicantId, StringComparison.Ordinal))
            throw new InvalidOperationException("The committed application could not be verified for its review notification.");
        if (application.Status is not (ApplicationStatus.Submitted or ApplicationStatus.UnderReview)) return;
        if (application.ReviewVersion is not > 0)
            throw new InvalidOperationException("The committed application has no review version.");
        try
        {
            if (!await SendAsync(application.Id, application.ReviewVersion.Value, RejectionReasons, TimeSpan.FromHours(48), ct)
                .ConfigureAwait(false))
                throw new InvalidOperationException("The initial review notification was not confirmed.");
        }
        catch (ApprovalEventAlreadyExistsException)
        {
            // 已決定或逾期的既有 F9 不重開，原送件仍有效；不把此狀態回報為新的送件失敗。
        }
    }

    /// <summary>只有等到 F5 確認接受才回成功。建卡或查詢中斷時向呼叫端保留原失敗供恢復。</summary>
    internal async Task<bool> SendAsync(Guid applicationId, int reviewVersion, IReadOnlyList<string> rejectionReasons,
        TimeSpan validFor, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (platformId == Guid.Empty || applicationId == Guid.Empty || reviewVersion <= 0 ||
            !WebhookOptions.IsValidChannelId(channelId))
            return false;

        var application = await cases.FindByIdAsync(GoodShepherd2Product.Name, applicationId, ct).ConfigureAwait(false);
        if (application is null || application.Id != applicationId || application.Product != GoodShepherd2Product.Name ||
            application.ReviewVersion != reviewVersion || string.IsNullOrWhiteSpace(application.Version) ||
            application.Status is not (ApplicationStatus.Submitted or ApplicationStatus.UnderReview))
            return false;

        var operators = await listOperators(ct).ConfigureAwait(false);
        if (operators.Count == 0) return false;

        var card = await ReviewFlexBuilder.CreateInitialAsync(application, platformId, rejectionReasons, validFor, signer,
            approvals.CreateOrRecoverAsync, ct).ConfigureAwait(false);
        var current = await cases.FindByIdAsync(GoodShepherd2Product.Name, applicationId, ct).ConfigureAwait(false);
        if (current is null || current.Id != application.Id || current.Product != application.Product ||
            current.Status != application.Status || current.ReviewVersion != reviewVersion ||
            current.Version != application.Version)
            return false;

        string operation = FormattableString.Invariant($"{OperationPrefix}{reviewVersion}");
        return await push.SendMessagesAsync(platformId, channelId, applicationId, operators, [card], operation, ct)
            .ConfigureAwait(false);
    }
}
