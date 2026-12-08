/*
 * 檔案整體說明
 * 目的與定位：處理 G2-5 一筆既有收費單的查詢及已驗回呼，保持原商戶訂單與報名的唯一關係。
 * 主要流程：已有付款嘗試時只向權威供應方查原單；驗簽、金額、幣別與訂單關聯完整才允許推進。
 * 寫入以權威列版本及當前狀態做一次條件更新，重送讀回原結果，不建立新的付款意圖。
 * 使用邊界與維護：固定商店及組織由 Host 的付款轉接核定，Case 不含卡號、交易 token、私鑰或存取權。
 * 非成功結果把供應商有限狀態、拒絕碼及非秘密原文交給權威資料層與原單狀態同一條件更新，
 * 只有已驗簽、金額及原單關聯相符且屬已知拒絕碼時才能保存拒絕；此拒絕分類不要求幣別。
 * 類別借用資料及金流接點，逐次等候及傳遞呼叫端取消，不保存跨請求狀態、連線或工作。
 * 合成測試注入缺幣別、並行重送及到期，正式轉接需在交易內重驗範圍與付款版本。
 */
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.Enrollment;

/// <summary>已保存的一次付款意圖狀態，未知永遠沿原單核對。</summary>
public enum CoursePaymentStage
{
    /// <summary>尚未開始任何付款傳輸，確認到期可以回補。</summary>
    NotSubmitted,
    /// <summary>可能已送銀行，需先查正式原單。</summary>
    Unknown,
    /// <summary>已驗原單與正式成功證據。</summary>
    Confirmed,
    /// <summary>已驗原單與銀行明確拒絕代碼。</summary>
    Rejected,
    /// <summary>座位與報名已在同交易取消。</summary>
    Cancelled
}

/// <summary>端點完成固定商店與事件驗證後可交付的有限銀行結果。</summary>
public enum CoursePaymentOutcome
{
    /// <summary>缺資料、逾時、解析或任何未證實結果。</summary>
    Unknown,
    /// <summary>已證明與原單相符的成功結果。</summary>
    Confirmed,
    /// <summary>已證明原單交易拒絕，須另核對已知拒絕代碼。</summary>
    Rejected
}

/// <summary>目前報名及其唯一收費單在同一權威資料端的快照。</summary>
/// <param name="Enrollment">該筆原報名的不可變狀態與身分。</param>
/// <param name="Version">會因付款或名額狀態更新的權威列版本。</param>
/// <param name="Stage">正規化付款狀態。</param>
/// <param name="DueAtUtc">已保存的繳費截止 UTC。</param>
/// <param name="RequiresApproval">成功繳費後是否還須課程人工審核。</param>
/// <param name="ProviderStatus">最後已驗原單回覆的有限狀態原文，用於未知結果追查。</param>
/// <param name="ProviderCode">最後已驗原單回覆的有限供應商代碼。</param>
/// <param name="ProviderMessage">最後已驗原單回覆的非秘密說明原文。</param>
public sealed record CoursePaymentSnapshot(CourseEnrollment Enrollment, string Version,
    CoursePaymentStage Stage, DateTimeOffset DueAtUtc, bool RequiresApproval,
    string? ProviderStatus = null, string? ProviderCode = null, string? ProviderMessage = null);

/// <summary>只供伺服器的已驗付款來源交付；不存在幣別時不得補預設。</summary>
/// <param name="OrderNumber">已核實的銀行原商戶訂單號。</param>
/// <param name="AmountTwd">明示的原交易整元金額。</param>
/// <param name="Currency">銀行提供或經正式核定證明的明示幣別，缺時為空。</param>
/// <param name="Authenticated">固定商店且驗簽及交易來源通過才為真。</param>
/// <param name="Outcome">來源宣告的付款結果，產品仍重新檢查欄位。</param>
/// <param name="KnownRejection">供應商已知拒絕碼才為真。</param>
/// <param name="ProviderStatus">非成功或未知狀態的供應商狀態原文，僅由權威持久端按原單留存。</param>
/// <param name="ProviderCode">供應商拒絕碼原文，不含簽章、token 或付款憑證。</param>
/// <param name="ProviderMessage">供應商對拒絕或未知結果的原始非秘密說明。</param>
public sealed record CoursePaymentEvidence(string OrderNumber, int? AmountTwd, string? Currency,
    bool Authenticated, CoursePaymentOutcome Outcome, bool KnownRejection,
    string? ProviderStatus = null, string? ProviderCode = null, string? ProviderMessage = null);

/// <summary>正式報名、收費單與座位異動的權威資料端。</summary>
public interface ICoursePaymentStore
{
    /// <summary>重驗本人的教會、頻道及會友身分後，讀其原報名。</summary>
    Task<CoursePaymentSnapshot?> ReadForMemberAsync(CourseMemberScope member, Guid enrollmentId, CancellationToken ct);

    /// <summary>只在固定產品及組織內以正式原單唯一索引查找，拒絕不完整的學員、課程或收費單關聯。</summary>
    Task<CoursePaymentSnapshot?> ReadForOrderAsync(string order, CancellationToken ct);

    /// <summary>使用原版本及付款狀態做原子更新，回補要求與報名及收費單狀態同交易。衝突回空值，未知保留原錯。</summary>
    Task<CoursePaymentSnapshot?> TryUpdateAsync(CoursePaymentSnapshot expected, CoursePaymentStage stage,
        CourseEnrollmentStatus status, bool returnSeat, CancellationToken ct, CoursePaymentEvidence? evidence = null);
}

/// <summary>只查固定商店的已保存原單。沒有建單、重送或改付款方式的能力。</summary>
public interface ICourseOriginalPaymentQuery
{
    /// <summary>若查證缺欄或逾時則回未知，傳遞正常呼叫端取消。</summary>
    Task<CoursePaymentEvidence?> ReadAsync(string order, int amountTwd, CancellationToken ct);
}

/// <summary>結果未知時續查同一收費單，只寫入權威且完整的終態。</summary>
public sealed class CoursePaymentService(ICoursePaymentStore store, ICourseOriginalPaymentQuery query)
{
    /// <summary>
    /// 只交付本次持久保留成功的原付款意圖。舊單、逾期或競爭失利只回已存在，呼叫端不可送銀行。
    /// 先保存 Unknown 有助處理資料層或銀行回覆遺失，查證完成前仍不得重送原建單。
    /// </summary>
    public static async Task<(bool Found, CoursePaymentSnapshot? Reserved)> TryReserveSubmissionAsync(
        ICoursePaymentStore store, CourseMemberScope member, Guid id, DateTimeOffset now, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var original = await store.ReadForMemberAsync(member, id, ct).ConfigureAwait(false);
        if (original is null) return (false, null);
        RequireOriginal(original);
        if (original.Enrollment.Member != member || original.Enrollment.Id != id || now.Offset != TimeSpan.Zero)
            throw new InvalidOperationException("The course checkout readback is out of scope.");

        if (original.Stage != CoursePaymentStage.NotSubmitted ||
            original.Enrollment.Status != CourseEnrollmentStatus.Unpaid || original.DueAtUtc <= now)
            return (true, null);

        var reservation = await store.TryUpdateAsync(original, CoursePaymentStage.Unknown,
            CourseEnrollmentStatus.Unpaid, returnSeat: false, ct).ConfigureAwait(false);
        if (reservation is null) return (true, null);
        RequireOriginal(reservation);
        if (!SameIntent(original, reservation) || reservation.Version == original.Version ||
            reservation.Stage != CoursePaymentStage.Unknown || reservation.Enrollment.Status != CourseEnrollmentStatus.Unpaid)
            throw new InvalidOperationException("The course checkout reservation is inconsistent.");
        return (true, reservation);
    }

    /// <summary>核對本人身分再問銀行，只查已可能送出的同一商戶訂單。</summary>
    public async Task<CoursePaymentSnapshot?> ReadOriginalAsync(CourseMemberScope member, Guid enrollmentId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var original = await store.ReadForMemberAsync(member, enrollmentId, ct).ConfigureAwait(false);
        if (original is null)
            return null;
        RequireOriginal(original);
        if (original.Enrollment.Member != member || original.Enrollment.Id != enrollmentId)
            throw new InvalidOperationException("The queried enrollment did not match the authorized member.");
        if (original.Stage != CoursePaymentStage.Unknown)
            return original;
        var evidence = await query.ReadAsync(original.Enrollment.OrderNumber!, original.Enrollment.FeeTwd, ct)
            .ConfigureAwait(false);
        return await ConfirmAsync(original, evidence, ct).ConfigureAwait(false);
    }

    /// <summary>只處理已驗簽的原商戶訂單。驗證失敗在資料端讀取前停止。</summary>
    public async Task<CoursePaymentSnapshot?> ApplyAsync(CoursePaymentEvidence evidence, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (evidence is null || !evidence.Authenticated || !IsOriginalKey(evidence.OrderNumber))
            return null;
        var original = await store.ReadForOrderAsync(evidence.OrderNumber, ct).ConfigureAwait(false);
        if (original is null)
            return null;
        RequireOriginal(original);
        if (original.Enrollment.OrderNumber != evidence.OrderNumber)
            throw new InvalidOperationException("The bank lookup returned a different original order.");
        return await ConfirmAsync(original, evidence, ct).ConfigureAwait(false);
    }

    /// <summary>核對原單、明示金額及幣別。確認後再讀同一權威寫入，不由傳輸錯誤推論終態。</summary>
    private async Task<CoursePaymentSnapshot?> ConfirmAsync(CoursePaymentSnapshot original, CoursePaymentEvidence? evidence,
        CancellationToken ct)
    {
        if (original.Stage != CoursePaymentStage.Unknown || evidence is not { Authenticated: true } ||
            evidence.OrderNumber != original.Enrollment.OrderNumber || evidence.AmountTwd != original.Enrollment.FeeTwd)
            return original;
        if (original.Enrollment.Status != CourseEnrollmentStatus.Unpaid)
            throw new InvalidOperationException("Only a pending course payment can be recorded.");

        if (evidence.Outcome == CoursePaymentOutcome.Rejected && evidence.KnownRejection)
            return await UpdateAsync(store, original, CoursePaymentStage.Rejected, CourseEnrollmentStatus.Unpaid, false, ct, evidence)
                .ConfigureAwait(false);
        if (evidence.Currency != "TWD" || evidence.Outcome != CoursePaymentOutcome.Confirmed)
            return SameEvidence(original, evidence) ? original : await UpdateAsync(store, original,
                CoursePaymentStage.Unknown, CourseEnrollmentStatus.Unpaid, false, ct, evidence).ConfigureAwait(false);
        var status = original.RequiresApproval ? CourseEnrollmentStatus.AwaitingApproval : CourseEnrollmentStatus.Enrolled;
        return await UpdateAsync(store, original, CoursePaymentStage.Confirmed, status, false, ct, evidence).ConfigureAwait(false);
    }

    /// <summary>等待資料端單次條件更新，成功回執須保留原身分與資料；衝突只查回原單。</summary>
    internal static async Task<CoursePaymentSnapshot?> UpdateAsync(ICoursePaymentStore store, CoursePaymentSnapshot original,
        CoursePaymentStage stage, CourseEnrollmentStatus status, bool returnSeat, CancellationToken ct,
        CoursePaymentEvidence? evidence = null)
    {
        var updated = await store.TryUpdateAsync(original, stage, status, returnSeat, ct, evidence).ConfigureAwait(false);
        if (updated is not null)
        {
            RequireOriginal(updated);
            if (!SameIntent(original, updated) || updated.Version == original.Version ||
                updated.Stage != stage || updated.Enrollment.Status != status)
                throw new InvalidOperationException("The course payment update did not return its committed record.");
            return updated;
        }

        var winner = await store.ReadForOrderAsync(original.Enrollment.OrderNumber!, ct).ConfigureAwait(false);
        if (winner is null)
            return null;
        RequireOriginal(winner);
        if (!SameIntent(original, winner))
            throw new InvalidOperationException("The course payment conflict returned a different original intent.");
        return winner;
    }

    /// <summary>確認讀回保留正式主鍵、唯一收費單及銀行商戶訂單映射。</summary>
    internal static void RequireOriginal(CoursePaymentSnapshot snapshot)
    {
        var row = snapshot.Enrollment;
        if (row.Id == Guid.Empty || row.CourseId == Guid.Empty || row.Member.ChurchId == Guid.Empty ||
            row.Member.ChannelId == Guid.Empty || row.Member.ContactId == Guid.Empty || !row.FeeId.HasValue ||
            row.FeeId.Value == Guid.Empty || row.FeeTwd <= 0 ||
            row.OrderNumber != row.FeeId.Value.ToString("N") || string.IsNullOrWhiteSpace(snapshot.Version) ||
            snapshot.DueAtUtc.Offset != TimeSpan.Zero)
            throw new InvalidOperationException("The course payment intent is incomplete.");
    }

    /// <summary>只比較可保存於原業務意圖的穩定欄位，忽略狀態及資料列版本。</summary>
    private static bool SameIntent(CoursePaymentSnapshot left, CoursePaymentSnapshot right) =>
        left.Enrollment == (right.Enrollment with { Status = left.Enrollment.Status }) &&
        left.DueAtUtc == right.DueAtUtc && left.RequiresApproval == right.RequiresApproval;

    /// <summary>避免相同未知回執重播造成無意義的列版本遞增，供權威讀回比較受限原文。</summary>
    private static bool SameEvidence(CoursePaymentSnapshot snapshot, CoursePaymentEvidence evidence) =>
        snapshot.ProviderStatus == evidence.ProviderStatus && snapshot.ProviderCode == evidence.ProviderCode &&
        snapshot.ProviderMessage == evidence.ProviderMessage;

    /// <summary>只接受後端生成且序列化為小寫 N 格式的正式訂單編號。</summary>
    private static bool IsOriginalKey(string order) =>
        Guid.TryParseExact(order, "N", out Guid id) && id != Guid.Empty && order == id.ToString("N");
}
