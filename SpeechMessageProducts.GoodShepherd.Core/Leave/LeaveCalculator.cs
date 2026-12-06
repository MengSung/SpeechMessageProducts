/*
 * 檔案整體說明
 *
 * 目的與定位：GoodShepherd 2.0 差勤的純計算入口；以權威年度覆蓋、教會設定及同工班表取得每日扣假分鐘。
 * 主要功能與流程：先驗證教會本地日期、分鐘及涵蓋範圍，再依全國、教會、個人三層班段計算請假區間交集。
 * 教會禁休日及颱風停班均不會被個人調班覆寫；午休等不在班段內的時間不扣。
 * 使用邊界與維護：班表快照複製來源集合，單案有界。核心不查詢、不保存使用者資料或連線，不使用主機時區。
 * 失敗與驗證：未覆蓋、班段重疊、超過每日八小時或觸及禁休日，拒絕整份候選；雙框架以合成來源驗證。
 */
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;

namespace SpeechMessageProducts.GoodShepherd.Core.Leave;

/// <summary>權威國曆相對預設週班表的例外，省略日期表示沿用週班表且仍須有版本覆蓋。</summary>
public enum LeaveNationalDay
{
    /// <summary>全國放假，預設無應出勤時數。</summary>
    Holiday = 1,

    /// <summary>全國補班，教會明確選用時才套用補班班段。</summary>
    MakeUpWorkDay = 2
}

/// <summary>教會牆上時間的單日班段，開始含在內且結束不含在內。</summary>
/// <param name="Start">分鐘對齊，最早零時。</param>
/// <param name="End">分鐘對齊，最晚次日零時，不跨日。</param>
public readonly record struct LeaveWorkPeriod(TimeSpan Start, TimeSpan End);

/// <summary>權威資料的日期覆蓋候選，由日曆建構器複製班段；關閉可用空班段表示。</summary>
/// <param name="Periods">當日全部班段，取代下層班段。</param>
/// <param name="IsBlackout">教會仍出勤但禁止一般請假，個人覆蓋不會解除。</param>
/// <param name="IsTyphoonClosed">教會手動登記停班，個人覆蓋不會恢復扣假。</param>
public readonly record struct LeaveDayOverride(IReadOnlyList<LeaveWorkPeriod> Periods, bool IsBlackout = false, bool IsTyphoonClosed = false);

/// <summary>一次計算的逐日分鐘，唯一身分是本次區間當地日期；請假單另配置持久化明細主鍵。</summary>
/// <param name="LocalDate">教會牆上日期的午夜，不套用 OS 時區。</param>
/// <param name="Minutes">精確扣除分鐘，保留零分鐘的請假日期供明細交代。</param>
public readonly record struct LeaveDayCharge(DateTime LocalDate, int Minutes)
{
    /// <summary>供顯示的時數；餘額及比較仍以整數分鐘為權威。</summary>
    public decimal Hours => Minutes / 60m;
}

/// <summary>單案逐日計算用的分離快照，建立後不接受來源集合回寫。</summary>
public sealed class LeaveCalendarSnapshot
{
    private const int MaximumCoverageDays = 732;
    private readonly Dictionary<DayOfWeek, IReadOnlyList<LeaveWorkPeriod>> ordinaryWeek = new();
    private readonly Dictionary<DateTime, LeaveNationalDay> nationalDays = new();
    private readonly Dictionary<DateTime, LeaveDayOverride> churchDays;
    private readonly Dictionary<DateTime, LeaveDayOverride> employeeDays;
    private readonly ReadOnlyCollection<LeaveWorkPeriod> makeUpPeriods;
    private readonly bool followsNationalMakeUp;

    /// <summary>複製有界的適用年度、班段及日例外；資料提供者須驗證組織及國曆版本，僅宣告已完整涵蓋的起訖日。</summary>
    public LeaveCalendarSnapshot(DateTime coveredFrom, DateTime coveredThrough,
        IReadOnlyDictionary<DayOfWeek, IReadOnlyList<LeaveWorkPeriod>> ordinaryWeek,
        IReadOnlyDictionary<DateTime, LeaveNationalDay> nationalDays,
        IReadOnlyDictionary<DateTime, LeaveDayOverride> churchDays,
        IReadOnlyDictionary<DateTime, LeaveDayOverride> employeeDays,
        bool followsNationalMakeUp, IReadOnlyList<LeaveWorkPeriod> makeUpPeriods)
    {
        if (!LeaveCalculator.IsLocalDate(coveredFrom) || !LeaveCalculator.IsLocalDate(coveredThrough) ||
            coveredThrough < coveredFrom || (coveredThrough - coveredFrom).Days >= MaximumCoverageDays)
            throw new ArgumentException("Invalid calendar coverage.");
        if (ordinaryWeek is null || ordinaryWeek.Count > 7 || nationalDays is null || nationalDays.Count > MaximumCoverageDays)
            throw new ArgumentException("Invalid calendar layers.");

        CoveredFrom = coveredFrom;
        CoveredThrough = coveredThrough;
        this.followsNationalMakeUp = followsNationalMakeUp;
        this.makeUpPeriods = CopyPeriods(makeUpPeriods);
        if (followsNationalMakeUp && this.makeUpPeriods.Count == 0)
            throw new ArgumentException("The opted-in make-up schedule is empty.", nameof(makeUpPeriods));

        foreach (var entry in ordinaryWeek)
        {
            if (entry.Key is < DayOfWeek.Sunday or > DayOfWeek.Saturday)
                throw new ArgumentException("Invalid weekly calendar day.", nameof(ordinaryWeek));
            this.ordinaryWeek.Add(entry.Key, CopyPeriods(entry.Value));
        }
        foreach (var entry in nationalDays)
        {
            if (!Covers(entry.Key) || entry.Value is not (LeaveNationalDay.Holiday or LeaveNationalDay.MakeUpWorkDay))
                throw new ArgumentException("Invalid national calendar entry.", nameof(nationalDays));
            this.nationalDays.Add(entry.Key, entry.Value);
        }

        this.churchDays = CopyOverrides(churchDays, isChurch: true);
        this.employeeDays = CopyOverrides(employeeDays, isChurch: false);
    }

    /// <summary>快照有完整權威覆蓋的第一個教會日曆日。</summary>
    public DateTime CoveredFrom { get; }

    /// <summary>快照有完整權威覆蓋的最後一個教會日曆日。</summary>
    public DateTime CoveredThrough { get; }

    /// <summary>只接受範圍內的教會日期；缺失的年度覆蓋不得被當作普通平日。</summary>
    internal bool Covers(DateTime localDate) =>
        LeaveCalculator.IsLocalDate(localDate) && localDate >= CoveredFrom && localDate <= CoveredThrough;

    /// <summary>合併三層班段，颱風關閉優先，教會禁休日獨立保留供扣時檢查。</summary>
    internal LeaveDayOverride SelectDay(DateTime localDate)
    {
        var hasChurchDay = churchDays.TryGetValue(localDate, out var churchDay);
        if (hasChurchDay && churchDay.IsTyphoonClosed)
            return new LeaveDayOverride(Array.Empty<LeaveWorkPeriod>(), IsTyphoonClosed: true);

        if (employeeDays.TryGetValue(localDate, out var employeeDay))
            return new LeaveDayOverride(employeeDay.Periods, hasChurchDay && churchDay.IsBlackout);

        if (hasChurchDay)
            return churchDay;

        if (nationalDays.TryGetValue(localDate, out var nationalDay))
        {
            if (nationalDay == LeaveNationalDay.Holiday)
                return new LeaveDayOverride(Array.Empty<LeaveWorkPeriod>());
            if (followsNationalMakeUp)
                return new LeaveDayOverride(makeUpPeriods);
        }

        ordinaryWeek.TryGetValue(localDate.DayOfWeek, out var ordinaryDay);
        return new LeaveDayOverride(ordinaryDay ?? Array.Empty<LeaveWorkPeriod>());
    }

    /// <summary>以有界字典複製覆蓋資料；個人層只擁有班段，不能變更教會停班及禁休日標記。</summary>
    private Dictionary<DateTime, LeaveDayOverride> CopyOverrides(IReadOnlyDictionary<DateTime, LeaveDayOverride> source, bool isChurch)
    {
        if (source is null || source.Count > MaximumCoverageDays)
            throw new ArgumentException("Invalid date overrides.", nameof(source));

        var copy = new Dictionary<DateTime, LeaveDayOverride>(source.Count);
        foreach (var entry in source)
        {
            if (!Covers(entry.Key) || !isChurch && (entry.Value.IsTyphoonClosed || entry.Value.IsBlackout))
                throw new ArgumentException("Invalid override calendar scope.", nameof(source));

            copy.Add(entry.Key, new LeaveDayOverride(CopyPeriods(entry.Value.Periods),
                entry.Value.IsBlackout, entry.Value.IsTyphoonClosed));
        }
        return copy;
    }

    /// <summary>拒絕重疊、無序、非整分鐘、跨日或超過八小時的班段，複本只與本案快照同存。</summary>
    private static ReadOnlyCollection<LeaveWorkPeriod> CopyPeriods(IReadOnlyList<LeaveWorkPeriod> source)
    {
        if (source is null || source.Count > 16)
            throw new ArgumentException("Invalid daily periods.", nameof(source));

        var copy = new LeaveWorkPeriod[source.Count];
        var previousEnd = TimeSpan.Zero;
        var duration = TimeSpan.Zero;
        for (var index = 0; index < copy.Length; index++)
        {
            var period = source[index];
            if (period.Start < previousEnd || period.End <= period.Start || period.End > TimeSpan.FromDays(1) ||
                period.Start.Ticks % TimeSpan.TicksPerMinute != 0 || period.End.Ticks % TimeSpan.TicksPerMinute != 0)
                throw new ArgumentException("Invalid daily period boundaries.", nameof(source));
            duration += period.End - period.Start;
            previousEnd = period.End;
            copy[index] = period;
        }
        if (duration > TimeSpan.FromHours(8))
            throw new ArgumentException("The daily schedule exceeds eight hours.", nameof(source));
        return Array.AsReadOnly(copy);
    }
}

/// <summary>以整分鐘計算半開請假區間與三層班段的交集，無讀寫或跨案狀態。</summary>
public sealed class LeaveCalculator
{
    /// <summary>單案最多涵蓋 366 個曆日，限制輸出與權威交易的工作量。</summary>
    public const int MaximumRequestDays = 366;

    /// <summary>先驗證起訖及整段覆蓋，再按日期發布唯讀結果；任一禁休日衝突拒絕整案。</summary>
    [SuppressMessage("Performance", "CA1822", Justification = "注入的請假計算規則使用固定快照；保留產品服務的可組合介面。")]
    public IReadOnlyList<LeaveDayCharge> Calculate(DateTime startsAtLocal, DateTime endsAtLocal, LeaveCalendarSnapshot calendar)
    {
#if NET10_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(calendar);
#else
        if (calendar is null) throw new ArgumentNullException(nameof(calendar));
#endif
        ValidateInterval(startsAtLocal, endsAtLocal);

        var firstDay = startsAtLocal.Date;
        var lastDay = endsAtLocal.AddTicks(-1).Date;
        if (!calendar.Covers(firstDay) || !calendar.Covers(lastDay))
            throw new LeaveRuleException(LeaveRuleFailure.CalendarUnavailable);

        var days = new LeaveDayCharge[(lastDay - firstDay).Days + 1];
        for (var index = 0; index < days.Length; index++)
        {
            var day = firstDay.AddDays(index);
            var schedule = calendar.SelectDay(day);
            var intervalStart = index == 0 ? startsAtLocal.TimeOfDay : TimeSpan.Zero;
            var intervalEnd = day == endsAtLocal.Date ? endsAtLocal.TimeOfDay : TimeSpan.FromDays(1);
            var ticks = CalculateOverlap(schedule.Periods, intervalStart, intervalEnd);
            if (ticks > 0 && schedule.IsBlackout)
                throw new LeaveRuleException(LeaveRuleFailure.Blackout);

            days[index] = new LeaveDayCharge(day, (int)(ticks / TimeSpan.TicksPerMinute));
        }
        return Array.AsReadOnly(days);
    }

    /// <summary>針對教會牆上時間檢查型別、分鐘精度及日期數上限，不使用主機時區轉換。</summary>
    internal static void ValidateInterval(DateTime start, DateTime end)
    {
        if (start.Kind != DateTimeKind.Unspecified || end.Kind != DateTimeKind.Unspecified ||
            start.Ticks % TimeSpan.TicksPerMinute != 0 || end.Ticks % TimeSpan.TicksPerMinute != 0 ||
            start >= end || (end.AddTicks(-1).Date - start.Date).Days >= MaximumRequestDays)
            throw new LeaveRuleException(LeaveRuleFailure.InvalidInput);
    }

    /// <summary>資料邊界只接受沒有時區也沒有鐘點的教會日期。</summary>
    internal static bool IsLocalDate(DateTime value) => value.Kind == DateTimeKind.Unspecified && value.TimeOfDay == TimeSpan.Zero;

    /// <summary>班段經驗證已互斥，直接加總正交集並保留全部精度，不對每段作捨入。</summary>
    private static long CalculateOverlap(IReadOnlyList<LeaveWorkPeriod> periods, TimeSpan start, TimeSpan end)
    {
        long ticks = 0;
        foreach (var period in periods)
        {
            var first = Math.Max(period.Start.Ticks, start.Ticks);
            var last = Math.Min(period.End.Ticks, end.Ticks);
            if (last > first)
                ticks += last - first;
        }
        return ticks;
    }
}
