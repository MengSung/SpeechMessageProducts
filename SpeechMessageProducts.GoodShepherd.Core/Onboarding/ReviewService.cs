/*
 * 檔案整體說明
 * 目的與定位：實作 G1-2 開通案件的純 Core 審核流程，將 F8 營運授權、完整核驗門檻、案件版本 CAS 與 account 冪等配發依序組合。
 * 主要功能與流程：先由 OperatorRoster 即時確認固定平台範圍的審核角色，再查案件身分與版本，最後以 IReviewStore 原子保存核驗、審核者、UTC 時間、決定及結案 guard。核驗按鈕由 VerificationService 處理。首次決定須讀回相同審核人、UTC 時間、目標狀態、理由、原清單及核驗稽核，並確認資料列版本確已更新。中斷後只接受相符的原決定，供冪等配發或駁回後續流程使用。
 * 信任與隔離：ApplicationId、product、版本與 reviewer Contact 都是待驗證識別；平台 account、產品及 F8 feature 固定於組合根。Core 不接受 postback Actor 的授權結果，也不把申請內容放入公開結果或診斷。
 * 資源與失敗：store 與 provisioner 每個方法只借用本次呼叫的依賴並接收 caller cancellation；service 不保存案件、Actor、token、timer 或背景工作。CAS 衝突後重新讀回分類；SDK、配發及清理故障保留原例外，重試仍沿用 application ID。
 * 驗證方式：ReviewServiceTests 以原子記憶體 fake store、可控 F8 roster 與 application-ID 唯一的 provisioning fake 驗證拒絕、重送及併發。此結果不代表 Dataverse RowVersion、alternate key 或 LINE 實機驗收。
 */
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.Onboarding;

/// <summary>開通案件的唯一決定；外部輸入不允許未宣告的整數或狀態值。</summary>
public enum ReviewDecision
{
    /// <summary>核驗完整後核准並確保以申請 ID 冪等建立教會 account。</summary>
    Approve,
    /// <summary>以核定原因駁回並關閉該案件的 open guard。</summary>
    Reject
}

/// <summary>ReviewService 向呼叫端回報的有限結果，不攜帶申請欄位、申請人或錯誤本文。</summary>
public enum ReviewResultKind
{
    /// <summary>唯讀前置檢查通過；尚未寫入，也尚未消耗 F9 一次性憑證。</summary>
    Ready,
    /// <summary>本次 CAS 勝出，決定已保存。</summary>
    Applied,
    /// <summary>案件已有終態。只有回傳配發主鍵或確認原駁回時，才能接續相符的冪等後續動作。</summary>
    AlreadyProcessed,
    /// <summary>案件不存在或不屬於此產品。</summary>
    NotFound,
    /// <summary>F8 營運角色在本次檢查中未授權。</summary>
    Forbidden,
    /// <summary>按鈕保存的審核內容版本已過期，或案件在條件寫入前已改變。</summary>
    StaleVersion,
    /// <summary>核准時三項資格核驗並未全部完成。</summary>
    ChecklistIncomplete,
    /// <summary>案件狀態或決定輸入不符合固定流程。</summary>
    Invalid
}

/// <summary>由已驗 postback 轉成的單次決定候選；版本及原因仍須由 Core／store 驗證。</summary>
/// <param name="ApplicationId">申請資料列的正式主鍵。</param>
/// <param name="ExpectedReviewVersion">權威審核記錄保存的建卡內容版本，不能改用點擊時的案件版本。</param>
/// <param name="Decision">核准或駁回。</param>
/// <param name="RejectionReason">核定原因索引解析後的固定文字，核准時必須為 null。</param>
public sealed record ReviewCommand(Guid ApplicationId, int ExpectedReviewVersion, ReviewDecision Decision,
    string? RejectionReason);

/// <summary>服務端已驗簽的核驗命令，來源事件由 LINE Webhook 提供。</summary>
/// <param name="ApplicationId">權威申請的正式 GUID。</param>
/// <param name="ExpectedReviewVersion">建卡時案件內容版本。</param>
/// <param name="Item">封閉的三項 GS-D14 項目代碼。</param>
/// <param name="Verified">由服務端簽章覆蓋的明確目標。</param>
/// <param name="WebhookEventId">固定 T00 已驗 Webhook 的事件 ID。</param>
/// <param name="ExpectedItemRevision">伺服器簽章所綁定的單項核驗版次。案件重新讀回或 CAS 重試都必須保留此值。</param>
public sealed record VerificationCommand(Guid ApplicationId, int ExpectedReviewVersion, VerificationItem Item,
    bool Verified, string WebhookEventId, int ExpectedItemRevision);

/// <summary>核驗按鈕更新的封閉結果，不攜帶案件內容或核驗者個資。</summary>
public enum VerificationResultKind
{
    /// <summary>本次資料列 CAS 勝出並保存一項旗標及其稽核資料。</summary>
    Applied,
    /// <summary>同一事件或相同目標已套用，重送不更新稽核。</summary>
    AlreadyProcessed,
    /// <summary>本次營運者未通過 F8 平台角色授權。</summary>
    Forbidden,
    /// <summary>案件不存在或不屬於固定產品。</summary>
    NotFound,
    /// <summary>建卡內容版本或核驗項目序號已過期。</summary>
    StaleVersion,
    /// <summary>輸入無效或有限 CAS 重試仍無法發布完整清單。</summary>
    Invalid
}

/// <summary>核驗服務結果純值。</summary>
/// <param name="Kind">封閉結果種類。</param>
/// <param name="ApplicationId">當次案件正式主鍵。</param>
public sealed record VerificationResult(VerificationResultKind Kind, Guid ApplicationId);

/// <summary>一項核驗的完整不可變 CAS 候選；結果只由 Core 從權威清單計算。</summary>
/// <param name="ApplicationId">申請正式主鍵。</param>
/// <param name="ExpectedVersion">Dataverse 資料列 RowVersion。</param>
/// <param name="ExpectedReviewVersion">核驗卡所綁定的申請內容版本。</param>
/// <param name="Item">固定的核驗項目代碼。</param>
/// <param name="ExpectedItemRevision">該項目卡片建立時的序號。</param>
/// <param name="Checklist">由目前權威快照只反轉目標項目的 detached 清單。</param>
public sealed record VerificationMutation(Guid ApplicationId, string ExpectedVersion, int ExpectedReviewVersion,
    VerificationItem Item, int ExpectedItemRevision, VerificationChecklist Checklist);

/// <summary>保存案件 RowVersion CAS 所需的完整單次核驗及審核快照。</summary>
/// <param name="ApplicationId">目標申請正式主鍵。</param>
/// <param name="ExpectedVersion">必須與資料庫目前 RowVersion 完全相符。</param>
/// <param name="ExpectedStatus">讀取候選時的狀態，避免在狀態改變後套用核驗。</param>
/// <param name="TargetStatus">本次唯一決定的新狀態。</param>
/// <param name="Checklist">要和決定同一 CAS 寫入的三項核驗結果。</param>
/// <param name="ReviewerContactId">經 F8 核准的營運審核人 Contact 主鍵。</param>
/// <param name="ReviewedAtUtc">服務端 UTC 時間。</param>
/// <param name="RejectionReason">駁回時保存的固定原因，核准時為 null。</param>
public sealed record ReviewMutation(Guid ApplicationId, string ExpectedVersion, ApplicationStatus ExpectedStatus,
    ApplicationStatus TargetStatus, VerificationChecklist Checklist, Guid ReviewerContactId,
    DateTimeOffset ReviewedAtUtc, string? RejectionReason);

/// <summary>審核結果純值；Account ID 僅供已授權的伺服器後續通知流程使用。</summary>
/// <param name="Kind">固定結果分類。</param>
/// <param name="ApplicationId">當次操作的案件正式主鍵。</param>
/// <param name="TenantAccountId">核准案件冪等配發或讀回的 Account 主鍵，其他結果為 null。</param>
public sealed record ReviewResult(ReviewResultKind Kind, Guid ApplicationId, Guid? TenantAccountId = null)
{
    /// <summary>只有已保存的駁回與本次命令相符才為 true，供已驗 F9 呼叫端接續冪等通知。</summary>
    public bool RejectionConfirmed { get; internal init; }
}

/// <summary>以 product 和正式 application ID 查詢，並以 RowVersion 條件更新案件的持久化 port。</summary>
public interface IReviewStore
{
    /// <summary>在 Host 固定組織中讀取一筆 detached 申請；零筆回 null，多筆或資料型別錯誤必須 fail closed。</summary>
    Task<TenantApplication?> FindByIdAsync(string product, Guid applicationId, CancellationToken cancellationToken);

    /// <summary>以 application ID、產品、預期狀態與 RowVersion 原子寫回核驗及審核資料。</summary>
    /// <returns>true 表示資料庫 CAS 已提交；false 表示版本或狀態已改變。</returns>
    Task<bool> TryUpdateReviewAsync(ReviewMutation mutation, CancellationToken cancellationToken);

    /// <summary>以資料列 RowVersion 原子保存核驗旗標及審核人資料，不改變申請內容版本。</summary>
    Task<bool> TryUpdateVerificationAsync(VerificationMutation mutation, CancellationToken cancellationToken);
}

/// <summary>透過資料庫 application ID 唯一鍵確保核准案件對應唯一教會 account。</summary>
public interface ITenantProvisioning
{
    /// <summary>以完整權威申請建立或精確讀回待啟用 account；同一申請重試必須回相同 ID。</summary>
    Task<Guid> EnsureTenantAsync(TenantApplication application, CancellationToken cancellationToken);
}

/// <summary>執行單筆 G1-2 決定；此型別無跨請求可變狀態，唯一性由 review store 與 account alternate key 保證。</summary>
public sealed class ReviewService
{
    private readonly IReviewStore store;
    private readonly IReviewOperatorRoster roster;
    private readonly ITenantProvisioning provisioning;
    private readonly IOnboardingClock clock;
    private readonly string product;
    private sealed record DecisionAssessment(ReviewResult Result, TenantApplication? Application);

    /// <summary>建立依賴；所有持久化、F8 及配發邊界由 Host 注入固定 owner。</summary>
    public ReviewService(IReviewStore store, IReviewOperatorRoster roster, ITenantProvisioning provisioning,
        IOnboardingClock clock, string product)
    {
#if NETFRAMEWORK
        if (store is null) throw new ArgumentNullException(nameof(store));
        if (roster is null) throw new ArgumentNullException(nameof(roster));
        if (provisioning is null) throw new ArgumentNullException(nameof(provisioning));
        if (clock is null) throw new ArgumentNullException(nameof(clock));
#else
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(roster);
        ArgumentNullException.ThrowIfNull(provisioning);
        ArgumentNullException.ThrowIfNull(clock);
#endif
        if (string.IsNullOrWhiteSpace(product) || product.Length > 32) throw new ArgumentException("Product is invalid.", nameof(product));
        this.store = store;
        this.roster = roster;
        this.provisioning = provisioning;
        this.clock = clock;
        this.product = product;
    }

    /// <summary>F9 決定前的唯讀預檢；拒絕時保留一次性 token 與案件狀態。</summary>
    public async Task<ReviewResult> ValidateAsync(ReviewCommand command, Guid reviewerContactId,
        CancellationToken cancellationToken)
    {
        DecisionAssessment assessment = await AssessAsync(command, reviewerContactId, cancellationToken).ConfigureAwait(false);
        return assessment.Result;
    }

    /// <summary>每次重驗 F8；核准只採用 store 讀回的權威 checklist，核驗、決定與 audit 同一 CAS。</summary>
    public async Task<ReviewResult> DecideAsync(ReviewCommand command, Guid reviewerContactId,
        CancellationToken cancellationToken)
    {
        DecisionAssessment assessment = await AssessAsync(command, reviewerContactId, cancellationToken).ConfigureAwait(false);
        if (assessment.Application is not { } application) return assessment.Result;
        if (assessment.Result.Kind == ReviewResultKind.AlreadyProcessed)
            return await ContinueProcessedReviewAsync(assessment, application, command, reviewerContactId, cancellationToken)
                .ConfigureAwait(false);
        if (assessment.Result.Kind != ReviewResultKind.Ready) return assessment.Result;

        ApplicationStatus targetStatus = command.Decision == ReviewDecision.Approve
            ? ApplicationStatus.Approved
            : ApplicationStatus.Rejected;
        string? rejectionReason = targetStatus == ApplicationStatus.Rejected ? command.RejectionReason : null;

        cancellationToken.ThrowIfCancellationRequested();
        DateTime reviewedUtc = clock.UtcNow;
        if (reviewedUtc.Kind != DateTimeKind.Utc) throw new InvalidOperationException("Review clock must return UTC.");
        reviewedUtc = new DateTime(reviewedUtc.Ticks - reviewedUtc.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
        var mutation = new ReviewMutation(application.Id, application.Version!, application.Status, targetStatus,
            application.VerificationChecklist, reviewerContactId, new DateTimeOffset(reviewedUtc), rejectionReason);
        if (!await store.TryUpdateReviewAsync(mutation, cancellationToken).ConfigureAwait(false))
        {
            DecisionAssessment changed = await AssessAsync(command, reviewerContactId, cancellationToken).ConfigureAwait(false);
            if (changed.Result.Kind == ReviewResultKind.AlreadyProcessed && changed.Application is { } processed)
                return await ContinueProcessedReviewAsync(changed, processed, command, reviewerContactId, cancellationToken)
                    .ConfigureAwait(false);
            if (changed.Result.Kind != ReviewResultKind.Ready) return changed.Result;
            return Result(ReviewResultKind.StaleVersion, command.ApplicationId);
        }

        TenantApplication? committed = await store.FindByIdAsync(product, command.ApplicationId, cancellationToken)
            .ConfigureAwait(false);
        if (committed is null || committed.Product != product || committed.Id != command.ApplicationId ||
            committed.Status != targetStatus || committed.ReviewVersion != command.ExpectedReviewVersion ||
            string.IsNullOrWhiteSpace(committed.Version) || committed.Version == application.Version ||
            committed.ReviewerContactId != mutation.ReviewerContactId || committed.ReviewedAtUtc != mutation.ReviewedAtUtc ||
            !string.Equals(committed.RejectionReason, rejectionReason, StringComparison.Ordinal) ||
            !MatchesCommittedChecklist(mutation.Checklist, committed.VerificationChecklist))
            throw new InvalidOperationException("Review store did not publish its committed decision.");

        if (targetStatus == ApplicationStatus.Rejected)
            return Result(ReviewResultKind.Applied, command.ApplicationId) with { RejectionConfirmed = true };
        if (!HasApprovalAudit(committed))
            throw new InvalidOperationException("Review store did not publish its committed approval audit.");

        Guid tenantAccountId = await provisioning.EnsureTenantAsync(committed, cancellationToken).ConfigureAwait(false);
        if (tenantAccountId == Guid.Empty) throw new InvalidOperationException("Tenant provisioning returned an empty identity.");
        return new ReviewResult(ReviewResultKind.Applied, command.ApplicationId, tenantAccountId);
    }

    /// <summary>集中驗證 F8、案件身分、建卡內容版本、狀態、權威核驗清單與駁回原因。資料列版本由決定流程用於 CAS。</summary>
    private async Task<DecisionAssessment> AssessAsync(ReviewCommand command, Guid reviewerContactId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
#if NETFRAMEWORK
        if (command is null) throw new ArgumentNullException(nameof(command));
#else
        ArgumentNullException.ThrowIfNull(command);
#endif
#if NETFRAMEWORK
        if (command.ApplicationId == Guid.Empty || reviewerContactId == Guid.Empty ||
            command.ExpectedReviewVersion <= 0 ||
            !Enum.IsDefined(typeof(ReviewDecision), command.Decision))
#else
        if (command.ApplicationId == Guid.Empty || reviewerContactId == Guid.Empty ||
            command.ExpectedReviewVersion <= 0 ||
            !Enum.IsDefined(command.Decision))
#endif
            return Assessment(ReviewResultKind.Invalid, command.ApplicationId);
        if (!await roster.IsOperatorAsync(reviewerContactId, cancellationToken).ConfigureAwait(false))
            return Assessment(ReviewResultKind.Forbidden, command.ApplicationId);

        TenantApplication? application = await store.FindByIdAsync(product, command.ApplicationId, cancellationToken)
            .ConfigureAwait(false);
        if (application is null || application.Product != product || application.Id != command.ApplicationId)
            return Assessment(ReviewResultKind.NotFound, command.ApplicationId);
        if (application.ReviewVersion is null)
            return Assessment(ReviewResultKind.Invalid, command.ApplicationId, application);
        if (application.ReviewVersion != command.ExpectedReviewVersion)
            return Assessment(ReviewResultKind.StaleVersion, command.ApplicationId, application);
        if (application.Status == ApplicationStatus.Approved)
            return Assessment(HasApprovalAudit(application) ? ReviewResultKind.AlreadyProcessed : ReviewResultKind.Invalid,
                command.ApplicationId, application);
        if (application.Status == ApplicationStatus.Rejected)
            return Assessment(HasRejectionAudit(application) ? ReviewResultKind.AlreadyProcessed : ReviewResultKind.Invalid,
                command.ApplicationId, application);
        if (application.Status is ApplicationStatus.Withdrawn or ApplicationStatus.Activated)
            return Assessment(ReviewResultKind.AlreadyProcessed, command.ApplicationId, application);
        if (application.Status is not (ApplicationStatus.Submitted or ApplicationStatus.UnderReview) || application.Version is null)
            return Assessment(ReviewResultKind.Invalid, command.ApplicationId, application);
        if (command.Decision == ReviewDecision.Approve)
        {
            if (!application.VerificationChecklist.IsComplete)
                return Assessment(ReviewResultKind.ChecklistIncomplete, command.ApplicationId, application);
            if (command.RejectionReason is not null)
                return Assessment(ReviewResultKind.Invalid, command.ApplicationId, application);
        }
        else if (!ValidRejectionReason(command.RejectionReason))
            return Assessment(ReviewResultKind.Invalid, command.ApplicationId, application);
        return Assessment(ReviewResultKind.Ready, command.ApplicationId, application);
    }

    /// <summary>建立不含申請欄位的預檢結果，僅保留當次操作的 detached application snapshot。</summary>
    private static DecisionAssessment Assessment(ReviewResultKind kind, Guid applicationId,
        TenantApplication? application = null) => new(Result(kind, applicationId), application);

    /// <summary>只在原審核人與決定相符時回傳已保存的駁回確認或續作配發。其他終態維持一般已處理結果。</summary>
    private async Task<ReviewResult> ContinueProcessedReviewAsync(DecisionAssessment assessment,
        TenantApplication application, ReviewCommand command, Guid reviewerContactId, CancellationToken cancellationToken)
    {
        if (application.ReviewerContactId == reviewerContactId && application.Status == ApplicationStatus.Rejected &&
            command.Decision == ReviewDecision.Reject &&
            string.Equals(application.RejectionReason, command.RejectionReason, StringComparison.Ordinal))
            return assessment.Result with { RejectionConfirmed = true };

        if (application.Status != ApplicationStatus.Approved || application.ReviewerContactId != reviewerContactId ||
            command.Decision != ReviewDecision.Approve || command.RejectionReason is not null)
            return assessment.Result;

        Guid tenantAccountId = await provisioning.EnsureTenantAsync(application, cancellationToken).ConfigureAwait(false);
        if (tenantAccountId == Guid.Empty) throw new InvalidOperationException("Tenant provisioning returned an empty identity.");
        return new ReviewResult(ReviewResultKind.AlreadyProcessed, application.Id, tenantAccountId);
    }

    /// <summary>只有含完整審核 audit 且權威 checklist 全完成的 Approved 列可恢復租戶配發。</summary>
    private static bool HasApprovalAudit(TenantApplication application) =>
        application.ReviewerContactId.HasValue && application.ReviewedAtUtc.HasValue &&
        application.VerificationChecklist.IsComplete && application.RejectionReason is null;

    /// <summary>決定可沿用歷史缺欄，但不得改動任一核驗旗標或刪換該項稽核。依值核對重建的資料列。</summary>
    private static bool MatchesCommittedChecklist(VerificationChecklist expected, VerificationChecklist actual) =>
        expected.IdentityAndNameVerified == actual.IdentityAndNameVerified &&
        expected.PublicPhoneCallbackVerified == actual.PublicPhoneCallbackVerified &&
        expected.AuthorizedRepresentativeDeclared == actual.AuthorizedRepresentativeDeclared &&
        MatchesVerificationAudit(expected.IdentityAudit, actual.IdentityAudit) &&
        MatchesVerificationAudit(expected.CallbackAudit, actual.CallbackAudit) &&
        MatchesVerificationAudit(expected.RepresentativeAudit, actual.RepresentativeAudit);

    /// <summary>核驗稽核只在目前決定內比較。所有識別及時間都須相符，差異只以固定錯誤指出。</summary>
    private static bool MatchesVerificationAudit(VerificationAudit? expected, VerificationAudit? actual) =>
        expected is null ? actual is null
            : actual is not null && expected.Revision == actual.Revision &&
                expected.RecordedAtUtc == actual.RecordedAtUtc &&
                string.Equals(expected.EventId, actual.EventId, StringComparison.Ordinal) &&
                string.Equals(expected.OperatorLineUserId, actual.OperatorLineUserId, StringComparison.Ordinal);

    /// <summary>只有含營運審核者、UTC 時間與固定原因的 Rejected 列可回報已處理。</summary>
    private static bool HasRejectionAudit(TenantApplication application) =>
        application.ReviewerContactId.HasValue && application.ReviewedAtUtc.HasValue &&
        ValidRejectionReason(application.RejectionReason);

    /// <summary>駁回原因必須是有界、非空且沒有控制字元的伺服器核定選項。</summary>
    private static bool ValidRejectionReason(string? reason) => reason is { Length: <= 20 } &&
        !string.IsNullOrWhiteSpace(reason) && !reason.Any(char.IsControl);

    /// <summary>建立不含案件欄位的固定結果。</summary>
    private static ReviewResult Result(ReviewResultKind kind, Guid applicationId) => new(kind, applicationId);
}
