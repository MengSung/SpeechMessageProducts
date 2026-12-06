/*
 * 檔案整體說明
 * 目的與定位：落實 G2-5 課程目錄及 C-033 三態，供伺服器的管理和會友報名入口共用。
 * 主要流程：驗證課程正式主鍵、教會、容量、整元費用及 UTC 期間。管理操作只能向前轉移；
 * 提供會友的快照須先核對每列歸屬及唯一主鍵，再依上架狀態和開始含、截止不含的期間發布。
 * 使用邊界與維護：已核身的教會及候選由呼叫端提供。本檔只處理不可變資料，不建立 SDK 連線、
 * 快取、排程或背景狀態，不由課程名稱辨識資料。候選發現錯歸屬或重複鍵時拒絕整份快照。
 * 交易層仍須在保存時重驗期間、容量、資格與報名唯一鍵；合成測試核對轉移與跨教會拒絕。
 */
using System;
using System.Collections.Generic;

namespace SpeechMessageProducts.GoodShepherd.Core.Enrollment;

/// <summary>對應 G2-0 已發布的 new_coursestatus，歷史或未定義值在組裝時拒絕。</summary>
public enum CourseStatus
{
    /// <summary>課程已建立，可由具權管理者設定並上架。</summary>
    Draft = 100000000,

    /// <summary>課程已上架，仍須依期間、名額及權威身分判定報名。</summary>
    Published = 100000001,

    /// <summary>課程已結束，保留原報名紀錄與穩定主鍵。</summary>
    Ended = 100000002
}

/// <summary>課程目錄的正式不可變投影，別名及顯示文字不參與身分或去重。</summary>
/// <param name="Id">課程或開課場次的正式主鍵。</param>
/// <param name="ChurchId">來源已核對的教會主鍵。</param>
/// <param name="Name">要發布的課程名稱。</param>
/// <param name="Capacity">可以保留報名的正整數名額。</param>
/// <param name="FeeTwd">零代表免費，其餘為新台幣整元。</param>
/// <param name="EnrollFromUtc">伺服器已解析的報名開始 UTC，含起點。</param>
/// <param name="EnrollUntilUtc">伺服器已解析的報名截止 UTC，不含終點。</param>
/// <param name="Status">正式課程的已發布三態。</param>
/// <param name="RequiresApproval">成功報名是否須由具權角色另行審核。</param>
public sealed record CourseDefinition(Guid Id, Guid ChurchId, string Name, int Capacity, int FeeTwd,
    DateTimeOffset EnrollFromUtc, DateTimeOffset EnrollUntilUtc, CourseStatus Status, bool RequiresApproval);

/// <summary>管理端轉移及會友端期間判定唯一共用的位置。</summary>
public static class CourseCatalog
{
    /// <summary>完成上架或結束的候選轉移。權威資料層應依原版本條件保存，防止覆寫並行變更。</summary>
    public static CourseDefinition Transition(CourseDefinition current, CourseStatus next)
    {
        Validate(current);
        if ((current.Status, next) is not ((CourseStatus.Draft, CourseStatus.Published) or
            (CourseStatus.Published, CourseStatus.Ended)))
            throw new InvalidOperationException("The course status transition is not permitted.");
        return current with { Status = next };
    }

    /// <summary>是否在正式上架及報名窗口內。名額與資格由報名交易另查。</summary>
    public static bool IsEnrollmentOpen(CourseDefinition course, DateTimeOffset utcNow)
    {
        Validate(course);
        RequireUtc(utcNow);
        return IsOpen(course, utcNow);
    }

    /// <summary>逐列重驗同教會與穩定主鍵，並在所有資料通過後出版唯讀結果。查詢端須先有界分頁。</summary>
    public static IReadOnlyList<CourseDefinition> OpenCourses(Guid churchId,
        IReadOnlyList<CourseDefinition> candidates, DateTimeOffset utcNow)
    {
        if (churchId == Guid.Empty)
            throw new ArgumentException("A verified church is required.", nameof(churchId));
#if NETFRAMEWORK
        if (candidates is null)
            throw new ArgumentNullException(nameof(candidates));
#else
        ArgumentNullException.ThrowIfNull(candidates);
#endif
        RequireUtc(utcNow);

        var seen = new HashSet<Guid>();
        var result = new List<CourseDefinition>();
        foreach (CourseDefinition course in candidates)
        {
            Validate(course);
            if (course.ChurchId != churchId || !seen.Add(course.Id))
                throw new InvalidOperationException("The course catalog contains an inconsistent record.");
            if (IsOpen(course, utcNow))
                result.Add(course);
        }
        return result.AsReadOnly();
    }

    /// <summary>呼叫端已驗時區與模型後，採單一包含起點的報名區間。</summary>
    private static bool IsOpen(CourseDefinition course, DateTimeOffset utcNow) =>
        course.Status == CourseStatus.Published && course.EnrollFromUtc <= utcNow && utcNow < course.EnrollUntilUtc;

    /// <summary>拒絕不完整的正式識別、未定義狀態與無法判定費用或時間的候選。</summary>
    private static void Validate(CourseDefinition course)
    {
#if NETFRAMEWORK
        if (course is null)
            throw new ArgumentNullException(nameof(course));
#else
        ArgumentNullException.ThrowIfNull(course);
#endif
        if (course.Id == Guid.Empty || course.ChurchId == Guid.Empty ||
            string.IsNullOrWhiteSpace(course.Name) || course.Capacity <= 0 ||
            course.FeeTwd is < 0 or > 2_000_000 ||
            course.EnrollFromUtc.Offset != TimeSpan.Zero || course.EnrollUntilUtc.Offset != TimeSpan.Zero ||
            course.EnrollFromUtc >= course.EnrollUntilUtc ||
            course.Status is not (CourseStatus.Draft or CourseStatus.Published or CourseStatus.Ended))
            throw new ArgumentException("The course definition is invalid.", nameof(course));
    }

    /// <summary>只接受後端的 UTC 時間，避免以呼叫端時區改變公開或報名條件。</summary>
    private static void RequireUtc(DateTimeOffset utcNow)
    {
        if (utcNow.Offset != TimeSpan.Zero)
            throw new ArgumentException("Use an authoritative UTC clock.", nameof(utcNow));
    }
}
