/*
檔案整體說明
目的與定位：實作 G2-3 關懷預警的純核心。供 F4 handler 依原定排程瞬間取得台北週鍵，並判斷單人照顧候選。
主要功能與流程：沿用 G2-1 週界及聚會分類，比對完整十二週的權威分類後才評估連續缺席、頻率下降與新朋友未回訪。
已確認未舉行及未上傳是不同狀態。前兩類只針對十二週內至少六次已確認出席者，未核定的門檻由呼叫端明確提供。
使用邊界與維護：F4 介接層先授權正式組織、教會、Contact 及小組，再將出席正證與已發布回報、
會期及歸屬資料組好為單人快照；不能將簽到查無資料直接投影為缺席。快照形狀、範圍或分類相互矛盾時，
整次拒絕且向呼叫端保留例外，未回傳任何候選。輸入由呼叫端保證在同步評估期間不受修改，核心只保留
有界的操作區域資料至方法結束。沒有背景工作、I/O、快取、跨呼叫狀態或需排空的資源；來源查詢取消、
逾時、告警、後續原子建立及存活期間由介接層和權威資料的擁有者處理。雙目標離線測試覆蓋週界、欄位、規則與隔離。
*/
#nullable enable
using System;
using System.Collections.Generic;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;

namespace SpeechMessageProducts.GoodShepherd.Core.CareTasks;

/// <summary>單人、單一聚會序列的正式範圍；比較每列識別只能驗證資料一致性，呼叫端仍須完成授權。</summary>
/// <param name="Scope">伺服器已核對的組織及教會。</param>
/// <param name="ContactId">該教會已驗證的正式會友或新朋友。</param>
/// <param name="Meeting">同一序列的固定聚會類型。</param>
/// <param name="GroupId">小組聚會的正式 Group ID；教會層級聚會須為空。</param>
public readonly record struct CareDetectionSubject(AttendanceScope Scope, Guid ContactId, AttendanceMeeting Meeting, Guid? GroupId);

/// <summary>呼叫端在原定排程瞬間對單一會期的權威分類；僅確定缺席可以作為負面證據。</summary>
public enum CareAttendanceState
{
    /// <summary>回報未上傳、未確認，或無法確認有無應出席之會期。</summary>
    Unknown = 0,
    /// <summary>經正式出席紀錄或已核准的回報確認當事人確實出席。</summary>
    Present = 1,
    /// <summary>經已完成並發布的回報確認此人屬應出席範圍，且確實未出席。</summary>
    Absent = 2,
    /// <summary>經權威會期確認，截至排程點無此人應出席且已屆期的聚會，例如聚會停辦。</summary>
    NotScheduled = 3
}

/// <summary>依正式聚會序列與 G2-1 週鍵識別的一週分類，每人每聚會每週至多一筆。</summary>
/// <param name="Subject">上游在業務用途授權後用該列來源資料核對的確切範圍。</param>
/// <param name="LocalSunday">台北星期日午夜識別，CLR Kind 必須為 Unspecified。</param>
/// <param name="State">獨立於有無簽到列、由出席與回報權威合成的分類。</param>
public readonly record struct CareAttendanceWeek(CareDetectionSubject Subject, DateTime LocalSunday, CareAttendanceState State);

/// <summary>
/// 單次評估的完整分類快照。可用 <see cref="IAttendanceQuery"/> 取得出席正證，仍須結合已發布的
/// 回報與會期才能提供缺席分類；查詢故障須直接交回排程層，不可補成零筆或可評估快照。
/// </summary>
/// <param name="Subject">快照在來源端核對的正式範圍。</param>
/// <param name="TriggerWeek">與 F4 原定瞬間計算結果一致的 G2-1 台北週鍵。</param>
/// <param name="Weeks">從 TriggerWeek 到前十一週，依新到舊恰好十二筆。呼叫端負責保持穩定直到同步評估返回。</param>
/// <param name="FirstVisitWeek">權威來源證實是新朋友時，提供同一序列首次確認出席週；其餘情形為空。</param>
public sealed record CareDetectionSnapshot(CareDetectionSubject Subject, DateTime TriggerWeek,
    IReadOnlyList<CareAttendanceWeek> Weeks, DateTime? FirstVisitWeek);

/// <summary>尚無核定數值的條件由伺服器設定明確提供，每次依同一個政策值比較整個快照。</summary>
/// <param name="RecentWeeks">從觸發週向前的最近窗口大小。</param>
/// <param name="BaselineWeeks">緊接最近窗口之前的基線窗口大小，兩窗總長不得超過十二週。</param>
/// <param name="MinimumFrequencyDropPercentagePoints">下降的最低百分點，開區間下界為零，上界一百。</param>
/// <param name="NewVisitorFollowUpWeeks">自確認初訪起至少經過多少日曆週才評估，一至十一週。</param>
public readonly record struct CareDetectionPolicy(int RecentWeeks, int BaselineWeeks, decimal MinimumFrequencyDropPercentagePoints,
    int NewVisitorFollowUpWeeks);

/// <summary>單人、單聚會、單週的候選原因旗標。任務介接端須分別使用其業務原因碼及原子唯一鍵。</summary>
[Flags]
public enum CareDetectionReason
{
    /// <summary>所有規則皆未得到足夠的正式證據。</summary>
    None = 0,
    /// <summary>常態出席者最近三次應出席聚會皆已確認缺席。</summary>
    ConsecutiveAbsences = 1,
    /// <summary>常態出席者的兩個完整窗口達到已配置的頻率下降門檻。</summary>
    FrequencyDecline = 2,
    /// <summary>已確認的新朋友到達觀察門檻，且在可驗證區間內確定沒有回訪。</summary>
    NewVisitorDidNotReturn = 4
}

/// <summary>把原定排程與完整權威快照轉成有限的候選原因，不執行資料讀寫或通知。</summary>
public static class CareDetectionJob
{
    private const string TimeZone = "Asia/Taipei";
    private const int HistoryWeeks = 12;
    private const int RegularAttendanceCount = 6;
    private const int ConsecutiveAbsenceCount = 3;
    private static readonly TimeSpan ScheduledTime = TimeSpan.FromHours(6);

    /// <summary>
    /// 只有原定瞬間是台北週一 06:00，才沿用 G2-1 週界取得該次最接近的週日鍵。
    /// F4 延遲執行或重試時仍傳原本的瞬間，避免排程漂移而切換觀察期間。
    /// </summary>
    /// <param name="clock">呼叫端借入的共用教會時鐘，只使用明確時區轉換。</param>
    /// <param name="scheduledForUtc">F4 排程資料持有的原定瞬間，可由任何 offset 表示同一 UTC 瞬間。</param>
    /// <returns>該次觸發週鍵；日期或時間不合頻率時為空。</returns>
    public static DateTime? GetTriggerWeek(IChurchClock clock, DateTimeOffset scheduledForUtc)
    {
#if NETFRAMEWORK
        if (clock is null) throw new ArgumentNullException(nameof(clock));
#else
        ArgumentNullException.ThrowIfNull(clock);
#endif
        var localTime = clock.ToChurchTime(scheduledForUtc.UtcDateTime, TimeZone);
        if (localTime.DayOfWeek != DayOfWeek.Monday || localTime.TimeOfDay != ScheduledTime)
            return null;
        return CheckInService.LocalSunday(clock, scheduledForUtc);
    }

    /// <summary>先驗證十二週快照且不保留來源集合，全部相符後再對單一正式範圍計算原因。</summary>
    /// <param name="subject">呼叫端獨立驗證的預期正式人員及聚會系列。</param>
    /// <param name="triggerWeek">用原定週一瞬間求得的預期台北週鍵。</param>
    /// <param name="snapshot">同一原定截止點的十二週分類快照，任何一列錯範圍、錯週或缺失都拒絕。</param>
    /// <param name="policy">由已驗伺服器設定帶入的頻率比較及新朋友觀察條件。</param>
    /// <returns>可獨立交給 F4 handler 消費的有限原因旗標。</returns>
    /// <exception cref="ArgumentException">預期的範圍、週鍵或設定無效。</exception>
    /// <exception cref="InvalidOperationException">來源快照缺漏、跨範圍或權威分類相互矛盾。</exception>
    public static CareDetectionReason Evaluate(CareDetectionSubject subject, DateTime triggerWeek,
        CareDetectionSnapshot snapshot, CareDetectionPolicy policy)
    {
        subject.Scope.Validate();
        if (subject.ContactId == Guid.Empty || subject.GroupId == Guid.Empty ||
            !(subject.Meeting is AttendanceMeeting.Sunday or AttendanceMeeting.PrayerMeeting && subject.GroupId is null ||
              subject.Meeting == AttendanceMeeting.SmallGroup && subject.GroupId.HasValue))
            throw new ArgumentException("關懷評估的人員或聚會範圍無效。", nameof(subject));
        CheckInService.ValidateWeek(triggerWeek);
        if (triggerWeek.Ticks < TimeSpan.FromDays(7 * (HistoryWeeks - 1)).Ticks)
            throw new ArgumentOutOfRangeException(nameof(triggerWeek), "觸發週無法回推完整觀察期間。");
        ValidatePolicy(policy);

#if NETFRAMEWORK
        if (snapshot is null) throw new ArgumentNullException(nameof(snapshot));
#else
        ArgumentNullException.ThrowIfNull(snapshot);
#endif
        if (snapshot.Subject != subject || snapshot.TriggerWeek != triggerWeek ||
            snapshot.TriggerWeek.Kind != DateTimeKind.Unspecified || snapshot.Weeks is null ||
            snapshot.Weeks.Count != HistoryWeeks)
            throw new InvalidOperationException("關懷來源快照的範圍、觸發週或週數不符。");

        var states = new CareAttendanceState[HistoryWeeks];
        var presentCount = 0;
        for (var i = 0; i < states.Length; i++)
        {
            var row = snapshot.Weeks[i];
            if (row.Subject != subject || row.LocalSunday != triggerWeek.AddDays(-7 * i) ||
                row.LocalSunday.Kind != DateTimeKind.Unspecified ||
                row.State is < CareAttendanceState.Unknown or > CareAttendanceState.NotScheduled)
                throw new InvalidOperationException("關懷來源含重複、錯序、跨範圍或分類不明的週列。");

            states[i] = row.State;
            if (row.State == CareAttendanceState.Present) presentCount++;
        }

        var reason = EvaluateNewVisitor(states, triggerWeek, snapshot.FirstVisitWeek, policy.NewVisitorFollowUpWeeks);
        if (presentCount < RegularAttendanceCount)
            return reason;
        if (HasConsecutiveAbsences(states))
            reason |= CareDetectionReason.ConsecutiveAbsences;
        if (HasFrequencyDecline(states, policy))
            reason |= CareDetectionReason.FrequencyDecline;
        return reason;
    }

    private static void ValidatePolicy(CareDetectionPolicy policy)
    {
        if (policy.RecentWeeks is < 1 or >= HistoryWeeks || policy.BaselineWeeks is < 1 or >= HistoryWeeks ||
            policy.RecentWeeks + policy.BaselineWeeks > HistoryWeeks ||
            policy.MinimumFrequencyDropPercentagePoints is <= 0 or > 100 ||
            policy.NewVisitorFollowUpWeeks is < 1 or >= HistoryWeeks)
            throw new ArgumentException("關懷偵測的窗口或門檻設定無效。", nameof(policy));
    }

    private static bool HasConsecutiveAbsences(CareAttendanceState[] states)
    {
        var count = 0;
        foreach (var state in states)
        {
            if (state == CareAttendanceState.NotScheduled) continue;
            if (state != CareAttendanceState.Absent) return false;
            if (++count == ConsecutiveAbsenceCount) return true;
        }

        return false;
    }

    private static bool HasFrequencyDecline(CareAttendanceState[] states, CareDetectionPolicy policy)
    {
        if (!TryCountObservedMeetings(states, 0, policy.RecentWeeks, out var recentPresent, out var recentTotal) ||
            !TryCountObservedMeetings(states, policy.RecentWeeks, policy.BaselineWeeks, out var baselinePresent, out var baselineTotal))
            return false;

        // 已確認停辦不列入分母；交叉相乘保留不同有效週數的精確百分點，不在門檻前捨入。
        var difference = (baselinePresent * recentTotal - recentPresent * baselineTotal) * 100m;
        return difference >= policy.MinimumFrequencyDropPercentagePoints * baselineTotal * recentTotal;
    }

    private static bool TryCountObservedMeetings(CareAttendanceState[] states, int start, int weeks, out int present, out int total)
    {
        present = 0;
        total = 0;
        for (var i = start; i < start + weeks; i++)
        {
            if (states[i] == CareAttendanceState.Unknown) return false;
            if (states[i] == CareAttendanceState.NotScheduled) continue;
            total++;
            if (states[i] == CareAttendanceState.Present) present++;
        }

        return total > 0;
    }

    private static CareDetectionReason EvaluateNewVisitor(CareAttendanceState[] states, DateTime triggerWeek,
        DateTime? firstVisitWeek, int followUpWeeks)
    {
        if (firstVisitWeek is not DateTime firstVisit)
            return CareDetectionReason.None;
        if (firstVisit.Kind != DateTimeKind.Unspecified || firstVisit > triggerWeek ||
            firstVisit.TimeOfDay != TimeSpan.Zero || firstVisit.DayOfWeek != DayOfWeek.Sunday)
            throw new InvalidOperationException("關懷來源快照的初訪週無效。");

        var weeksSinceVisit = (triggerWeek - firstVisit).Days / 7;
        if (weeksSinceVisit >= states.Length)
            return CareDetectionReason.None;

        if (states[weeksSinceVisit] != CareAttendanceState.Present)
            throw new InvalidOperationException("關懷來源快照的初訪週與出席分類不一致。");
        for (var i = weeksSinceVisit + 1; i < states.Length; i++)
        {
            if (states[i] == CareAttendanceState.Present)
                throw new InvalidOperationException("關懷來源快照在初訪之前含已確認出席。");
        }

        if (weeksSinceVisit < followUpWeeks)
            return CareDetectionReason.None;

        var hasConfirmedAbsence = false;
        for (var i = 0; i < weeksSinceVisit; i++)
        {
            if (states[i] is CareAttendanceState.Present or CareAttendanceState.Unknown)
                return CareDetectionReason.None;
            hasConfirmedAbsence |= states[i] == CareAttendanceState.Absent;
        }

        return hasConfirmedAbsence ? CareDetectionReason.NewVisitorDidNotReturn : CareDetectionReason.None;
    }
}
