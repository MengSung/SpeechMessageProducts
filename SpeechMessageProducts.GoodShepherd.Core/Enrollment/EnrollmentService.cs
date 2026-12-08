/*
 * 檔案整體說明
 * 目的與定位：協調 G2-5 會友由宮格或 Flex 進入的共同報名邏輯。
 * 主要流程：依已核驗的教會、頻道與 Contact 讀取原報名及權威課程快照，原報名優先重用。
 * 初次報名只在上架期間且有席位時建立；付費課程的收費單及固定商戶單號與報名由資料層一併提交。
 * 使用邊界與維護：本檔不解析瀏覽器資料或核發身分，不持有連線、快取及背景狀態。
 * 呼叫最多三次條件提交，每次等待完成並傳遞取消。儲存端須重驗同一教會、名額、開放期間及唯一鍵，
 * 未知的寫入不能視為未提交。測試以合成快照和版本守門確認競爭下只保留一席。
 */
using System;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessageProducts.GoodShepherd.Core.Rules;

namespace SpeechMessageProducts.GoodShepherd.Core.Enrollment;

/// <summary>已核身的報名會友。三個識別均由 Host 驗證，網址或表單值不可用來建立此範圍。</summary>
/// <param name="ChurchId">已核對的教會 account 主鍵。</param>
/// <param name="ChannelId">目前教會使用的正式 Channel 主鍵。</param>
/// <param name="ContactId">目前教會已綁定的正式會友主鍵。</param>
public sealed record CourseMemberScope(Guid ChurchId, Guid ChannelId, Guid ContactId);

/// <summary>記錄原報名及可重用的收費單識別。後端不可把訂單識別當作授權。</summary>
/// <param name="Id">正式報名主鍵。</param>
/// <param name="Member">報名時確立的教會、頻道與 Contact。</param>
/// <param name="CourseId">原課程或場次主鍵。</param>
/// <param name="Status">保留座位時的報名狀態。</param>
/// <param name="FeeTwd">原報名意圖的整元費用。</param>
/// <param name="FeeId">付費報名唯一的正式收費單；免費時為空。</param>
/// <param name="OrderNumber">已保存的唯一商戶訂單編號；免費時為空。</param>
public sealed record CourseEnrollment(Guid Id, CourseMemberScope Member, Guid CourseId,
    CourseEnrollmentStatus Status, int FeeTwd, Guid? FeeId, string? OrderNumber);

/// <summary>課程開通與付款結果分開。只有資料層保存的明確付款證據才能推進付費報名。</summary>
public enum CourseEnrollmentStatus
{
    /// <summary>未確認付款，仍保留名額。</summary>
    Unpaid,
    /// <summary>付款已經權威確認。</summary>
    Paid,
    /// <summary>已完成登記，等待專人審核。</summary>
    AwaitingApproval,
    /// <summary>已完成報名，佔用一席。</summary>
    Enrolled,
    /// <summary>取消後保留原記錄並釋放這一席。</summary>
    Cancelled
}

/// <summary>權威讀回的課程、版本、席位數及同一會友原報名。</summary>
/// <param name="Course">正式課程的選項及費用。</param>
/// <param name="Version">名額或課程狀態變動即更新的權威版本。</param>
/// <param name="Occupied">已保留且未回補的席次。</param>
/// <param name="Existing">同一教會、課程、Contact 的原報名。</param>
public sealed record CourseEnrollmentSnapshot(CourseDefinition Course, string Version, int Occupied, CourseEnrollment? Existing);

/// <summary>可安全交給同教會本人頁面的有限報名結果。</summary>
public enum EnrollmentOutcome
{
    /// <summary>本人的原報名已保存，可接續目前持久狀態。</summary>
    Enrolled,
    /// <summary>同教會且仍開放，但已無可用席次。</summary>
    CapacityReached,
    /// <summary>找不到符合組織或開放條件的課程。</summary>
    Unavailable,

    /// <summary>付費課程的權威回收機制未啟用，沒有建立新報名或新收費單。</summary>
    PaymentUnavailable
}

/// <summary>報名的穩定結果或可對本人顯示的業務訊息。</summary>
/// <param name="Outcome">報名結果的有限分類。</param>
/// <param name="Enrollment">僅同一已核定會友可取得的原報名。</param>
/// <param name="Reason">固定業務訊息，沒有其他教會或會友資料。</param>
public sealed record EnrollmentResult(EnrollmentOutcome Outcome, CourseEnrollment? Enrollment, string? Reason);

/// <summary>課程報名權威資料端。實作須由 Host 綁固定產品與組織，並等待完畢才歸還資源。</summary>
public interface ICourseEnrollmentStore
{
    /// <summary>依已核身會員讀取正式課程、名額版本及同 Contact＋課程的原報名。</summary>
    Task<CourseEnrollmentSnapshot?> ReadAsync(CourseMemberScope member, Guid courseId, CancellationToken ct);

    /// <summary>
    /// 在同交易重驗教會、Contact、名額版本、合法 UTC 期間及唯一鍵後新增報名、座位及選用收費單。
    /// 明確版本衝突回空值，結果未知傳遞原故障，後續以原唯一鍵查回。已保存的原列不得覆寫。
    /// </summary>
    Task<CourseEnrollment?> TryCreateAsync(CourseEnrollmentSnapshot snapshot, CourseEnrollment candidate,
        DateTimeOffset utcNow, CancellationToken ct);
}

/// <summary>兩個入口共用的報名服務。只消費正式身分及權威資料端的快照，不保存跨請求狀態。</summary>
public sealed class EnrollmentService(ICourseEnrollmentStore store)
{
    /// <summary>先查原報名，再依課程狀態和名額嘗試建立。重送與並行結果沿資料庫權威版本查回。付費新案必須已有到期回收能力。</summary>
    public async Task<EnrollmentResult> EnrollAsync(CourseMemberScope member, Guid courseId,
        DateTimeOffset utcNow, CancellationToken ct, bool canScheduleUnpaidExpiry = true)
    {
        ct.ThrowIfCancellationRequested();
        if (member is null || member.ChurchId == Guid.Empty || member.ChannelId == Guid.Empty ||
            member.ContactId == Guid.Empty || courseId == Guid.Empty || utcNow.Offset != TimeSpan.Zero)
            throw new ArgumentException("A verified course member and UTC time are required.", nameof(member));

        for (int attempt = 0; attempt < 3; attempt++)
        {
            var snapshot = await store.ReadAsync(member, courseId, ct).ConfigureAwait(false);
            if (snapshot is null)
                return Unavailable();
            if (snapshot.Course.Id != courseId || snapshot.Course.ChurchId != member.ChurchId ||
                snapshot.Occupied < 0 || string.IsNullOrWhiteSpace(snapshot.Version))
                throw new InvalidOperationException("The saved enrollment scope is inconsistent.");

            if (snapshot.Existing is { } original)
                return ConfirmReadback(original, member, courseId);
            if (!CourseCatalog.IsEnrollmentOpen(snapshot.Course, utcNow))
                return Unavailable();
            if (snapshot.Occupied >= snapshot.Course.Capacity)
                return new(EnrollmentOutcome.CapacityReached, null, "課程名額已滿。");

            if (snapshot.Course.FeeTwd > 0 && !canScheduleUnpaidExpiry)
                return new(EnrollmentOutcome.PaymentUnavailable, null, null);

            var candidate = CreateEnrollment(member, snapshot.Course);
            var committed = await store.TryCreateAsync(snapshot, candidate, utcNow, ct).ConfigureAwait(false);
            if (committed is not null)
            {
                if (committed != candidate)
                    throw new InvalidOperationException("The enrollment transaction returned a different record.");
                return ConfirmReadback(committed, member, courseId);
            }
        }

        throw new InvalidOperationException("The enrollment is busy. Read the original enrollment before retrying.");
    }

    /// <summary>以已核驗教會、Contact 及課程主鍵產生穩定正式列 ID，讓跨程序重送服從資料庫主鍵唯一性。</summary>
    private static CourseEnrollment CreateEnrollment(CourseMemberScope member, CourseDefinition course)
    {
        var enrollmentId = DeterministicGuid.Create("GoodShepherd.G2-5.Enrollment.v1",
            member.ChurchId, member.ContactId, course.Id);
        Guid? feeId = course.FeeTwd > 0
            ? DeterministicGuid.Create("GoodShepherd.G2-5.Fee.v1", member.ChurchId, member.ContactId, course.Id)
            : null;
        var status = feeId.HasValue ? CourseEnrollmentStatus.Unpaid :
            course.RequiresApproval ? CourseEnrollmentStatus.AwaitingApproval : CourseEnrollmentStatus.Enrolled;
        return new(enrollmentId, member, course.Id, status, course.FeeTwd, feeId, feeId?.ToString("N"));
    }

    /// <summary>保守驗證既有或新寫入列的正式身分及費用關聯，才能向原會友發布。</summary>
    private static EnrollmentResult ConfirmReadback(CourseEnrollment result, CourseMemberScope member, Guid courseId)
    {
        if (result.Id == Guid.Empty || result.Member != member || result.CourseId != courseId ||
            result.FeeTwd is < 0 or > 2_000_000 ||
            (result.FeeTwd == 0 ? result.FeeId.HasValue || result.OrderNumber is not null :
                result.FeeId is null || result.FeeId == Guid.Empty || result.OrderNumber != result.FeeId.Value.ToString("N")))
            throw new InvalidOperationException("The enrollment readback did not match the verified scope.");
        return new(EnrollmentOutcome.Enrolled, result, null);
    }

    /// <summary>課程不存在、已關閉或非本教會時一律使用同一固定訊息。</summary>
    private static EnrollmentResult Unavailable() =>
        new(EnrollmentOutcome.Unavailable, null, "目前無法報名此課程。");
}
