/*
 * 檔案整體說明
 * 目的與定位：執行 G1-2 受權營運者對單一開通案資格核驗項目的設定或取消。
 * 主要功能與流程：依已驗伺服器簽章及平台 Webhook 取得核驗目標、案件版本與事件識別，重查 F8 及權威案件，使用資料列 CAS 保存目標與稽核。有限次重試保留其他項目並行寫入。
 * 使用邊界與維護：固定產品、平台角色與正式案件身分皆由伺服器建立並重驗。使用者識別只留在授權作業與權威稽核。已簽的項目版次與案件保存版次共同保護跨程序重送，無需保留歷史事件集合。
 * 資源與驗證：服務不持有 SDK、背景工作或跨請求可變狀態。借入資料層完整等待寫入及釋放，失敗傳遞原例外。合成測試涵蓋同一事件重送、舊版本、交替設定及並行競爭。
 */
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.Onboarding;

/// <summary>獨立的核驗操作 owner，不需要核准後的教會建立能力。</summary>
public sealed class VerificationService
{
    private readonly IReviewStore store;
    private readonly IReviewOperatorRoster roster;
    private readonly IOnboardingClock clock;
    private readonly string product;

    /// <summary>借用固定產品的案件儲存、平台授權及伺服器時鐘。</summary>
    public VerificationService(IReviewStore store, IReviewOperatorRoster roster, IOnboardingClock clock, string product)
    {
        this.store = store ?? throw new ArgumentNullException(nameof(store));
        this.roster = roster ?? throw new ArgumentNullException(nameof(roster));
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        if (string.IsNullOrWhiteSpace(product) || product.Length > 32)
            throw new ArgumentException("Product is invalid.", nameof(product));
        this.product = product;
    }

    /// <summary>
    /// 依已驗伺服器簽章設定單一核驗項目，重驗 F8 與案件內容版次。
    /// CAS 衝突後在同一內容版次重新判定，並保留其他項目。已保存事件或相同目標無須寫入。
    /// 若目標會改變目前狀態，案件保存的版次必須仍等於該按鈕的單項版次。
    /// </summary>
    public async Task<VerificationResult> SetVerificationAsync(VerificationCommand command, Guid reviewerContactId,
        string operatorLineUserId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
#if NETFRAMEWORK
        if (command is null) throw new ArgumentNullException(nameof(command));
        if (command.ApplicationId == Guid.Empty || reviewerContactId == Guid.Empty || command.ExpectedReviewVersion <= 0 || command.ExpectedItemRevision < 0 ||
            !VerificationAudit.IsValidEvent(command.WebhookEventId) ||
            !Enum.IsDefined(typeof(VerificationItem), command.Item) || !VerificationAudit.IsValidOperator(operatorLineUserId))
#else
        ArgumentNullException.ThrowIfNull(command);
        if (command.ApplicationId == Guid.Empty || reviewerContactId == Guid.Empty || command.ExpectedReviewVersion <= 0 || command.ExpectedItemRevision < 0 ||
            !VerificationAudit.IsValidEvent(command.WebhookEventId) ||
            !Enum.IsDefined(command.Item) || !VerificationAudit.IsValidOperator(operatorLineUserId))
#endif
            return Verification(VerificationResultKind.Invalid, command.ApplicationId);
        if (!await roster.IsOperatorAsync(reviewerContactId, cancellationToken).ConfigureAwait(false))
            return Verification(VerificationResultKind.Forbidden, command.ApplicationId);

        const int maximumAttempts = 3;
        for (int attempt = 0; attempt < maximumAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TenantApplication? application = await store.FindByIdAsync(product, command.ApplicationId, cancellationToken)
                .ConfigureAwait(false);
            if (application is null || application.Product != product || application.Id != command.ApplicationId)
                return Verification(VerificationResultKind.NotFound, command.ApplicationId);
            if (application.ReviewVersion is null || application.ReviewVersion != command.ExpectedReviewVersion)
                return Verification(VerificationResultKind.StaleVersion, command.ApplicationId);
            string? rowVersion = application.Version;
            if (application.Status is not (ApplicationStatus.Submitted or ApplicationStatus.UnderReview) ||
                string.IsNullOrWhiteSpace(rowVersion))
                return Verification(VerificationResultKind.Invalid, command.ApplicationId);

            VerificationChecklist checklist = application.VerificationChecklist;
            VerificationAudit? currentAudit = AuditFor(checklist, command.Item);
            bool eventAlreadyUsed = checklist.IdentityAudit?.EventId == command.WebhookEventId ||
                checklist.CallbackAudit?.EventId == command.WebhookEventId ||
                checklist.RepresentativeAudit?.EventId == command.WebhookEventId;
            if (eventAlreadyUsed)
            {
                if (currentAudit?.EventId == command.WebhookEventId && checklist.IsVerified(command.Item) == command.Verified)
                    return Verification(VerificationResultKind.AlreadyProcessed, command.ApplicationId);
                return Verification(VerificationResultKind.Invalid, command.ApplicationId);
            }
            if (checklist.IsVerified(command.Item) == command.Verified)
                return Verification(VerificationResultKind.AlreadyProcessed, command.ApplicationId);
            int revision = checklist.GetRevision(command.Item);
            if (revision != command.ExpectedItemRevision)
                return Verification(VerificationResultKind.StaleVersion, command.ApplicationId);
            if (revision == int.MaxValue)
                return Verification(VerificationResultKind.Invalid, command.ApplicationId);

            DateTime recordedUtc = clock.UtcNow;
            if (recordedUtc.Kind != DateTimeKind.Utc)
                throw new InvalidOperationException("Verification clock must return UTC.");
            recordedUtc = new DateTime(recordedUtc.Ticks - recordedUtc.Ticks % TimeSpan.TicksPerSecond,
                DateTimeKind.Utc);
            var audit = new VerificationAudit(command.WebhookEventId, revision + 1,
                operatorLineUserId, new DateTimeOffset(recordedUtc));
            var mutation = new VerificationMutation(application.Id, rowVersion!,
                command.ExpectedReviewVersion, command.Item, revision,
                checklist.Set(command.Item, command.Verified, audit));
            if (await store.TryUpdateVerificationAsync(mutation, cancellationToken).ConfigureAwait(false))
                return Verification(VerificationResultKind.Applied, command.ApplicationId);
        }
        return Verification(VerificationResultKind.StaleVersion, command.ApplicationId);
    }

    /// <summary>由封閉核驗項目取得目前稽核記錄；不存在的項目由呼叫端先拒絕。</summary>
    private static VerificationAudit? AuditFor(VerificationChecklist checklist, VerificationItem item) => item switch
    {
        VerificationItem.IdentityAndName => checklist.IdentityAudit,
        VerificationItem.PublicPhoneCallback => checklist.CallbackAudit,
        VerificationItem.AuthorizedRepresentative => checklist.RepresentativeAudit,
        _ => null
    };

    /// <summary>核驗輸出只保留固定狀態與當次案件正式 ID，不包含申請或操作者資料。</summary>
    private static VerificationResult Verification(VerificationResultKind kind, Guid applicationId) =>
        new(kind, applicationId);
}
