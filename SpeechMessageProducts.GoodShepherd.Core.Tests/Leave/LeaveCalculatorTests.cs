/*
 * 檔案整體說明
 *
 * 目的與定位：以合成工作日曆驗證 G3-4 的三層日期與時數計算，不使用正式政府資料、租戶資料或本機時間。
 * 主要功能與流程：以固定日期、班段與調移建立快照，交由正式計算器執行，並檢查逐日分鐘、總時數及覆蓋不足時的拒絕。
 * 使用邊界與維護：快速測試完全在方法內配置資料；沒有共享可變班表、連線或資源，測試結束即可回收。
 * 失敗與驗證：用國假、補班、黑名單、跨午夜、缺年度覆蓋及輸入陣列變更故障注入來證明計算邊界。
 */
using System;
using System.Collections.Generic;
using System.Linq;
using SpeechMessageProducts.GoodShepherd.Core.Leave;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Leave;

/// <summary>保護差勤逐日扣時、年度權威來源與完整快照計算。</summary>
public sealed class LeaveCalculatorTests
{
    /// <summary>週末與合成國定假日無時數，週五與次週一只扣實際班段交集，午休不計入。</summary>
    [Fact]
    public void Leave_AcrossWeekend_NotDeducted()
    {
        var calendar = CreateCalendar(national: new Dictionary<DateTime, LeaveNationalDay>
        {
            [Day(12)] = LeaveNationalDay.Holiday
        });

        var result = new LeaveCalculator().Calculate(Day(8).AddHours(17), Day(13).AddHours(10), calendar);

        int[] expectedDayMinutes = [60, 0, 0, 480, 0, 60];
        Assert.Equal(expectedDayMinutes, result.Select(line => line.Minutes));
        Assert.Equal(10m, result.Sum(line => line.Hours));
    }

    /// <summary>教會覆蓋國定假日並由個人調班縮短工時，補班預設關閉且颱風一律關閉。</summary>
    [Fact]
    public void Leave_CalendarLayers_RespectOverrideAndManualClosure()
    {
        var church = new Dictionary<DateTime, LeaveDayOverride>
        {
            [Day(8)] = new(Segments(10, 16)),
            [Day(11)] = new(Array.Empty<LeaveWorkPeriod>(), IsTyphoonClosed: true)
        };
        var employee = new Dictionary<DateTime, LeaveDayOverride>
        {
            [Day(8)] = new(Segments(13, 16)),
            [Day(11)] = new(Segments(9, 17))
        };
        var calendar = CreateCalendar(new Dictionary<DateTime, LeaveNationalDay>
        {
            [Day(8)] = LeaveNationalDay.Holiday,
            [Day(9)] = LeaveNationalDay.MakeUpWorkDay
        }, church, employee);

        employee[Day(8)] = new(Segments(8, 16));
        int[] expectedDayMinutes = [180, 0, 0, 0];
        Assert.Equal(expectedDayMinutes,
            new LeaveCalculator().Calculate(Day(8), Day(12), calendar).Select(line => line.Minutes));
    }

    /// <summary>補班僅限教會明確選用，核定有午休的班段照常扣除；缺少年度覆蓋時不猜測。</summary>
    [Fact]
    public void Leave_MakeUpWorkDay_RequiresChurchOptInAndKnownCoverage()
    {
        var calendar = CreateCalendar(new Dictionary<DateTime, LeaveNationalDay>
        {
            [Day(9)] = LeaveNationalDay.MakeUpWorkDay
        }, followMakeUp: true);
        var calculator = new LeaveCalculator();

        Assert.Equal(480, Assert.Single(calculator.Calculate(Day(9), Day(10), calendar)).Minutes);
        Assert.Throws<LeaveRuleException>(() =>
            calculator.Calculate(new DateTime(2026, 12, 31), Day(2), calendar));
    }

    /// <summary>教會未跟隨公務補班時維持本身的原周班表，以週六固定班保護容易誤判為全體休假的差異。</summary>
    [Fact]
    public void Leave_MakeUpOptOutPreservesOrdinarySaturdaySchedule()
    {
        var saturday = new Dictionary<DayOfWeek, IReadOnlyList<LeaveWorkPeriod>> { [DayOfWeek.Saturday] = Segments(9, 12) };
        var national = new Dictionary<DateTime, LeaveNationalDay> { [Day(9)] = LeaveNationalDay.MakeUpWorkDay };
        var calendar = new LeaveCalendarSnapshot(Day(1), new DateTime(2027, 12, 31), saturday, national,
            new Dictionary<DateTime, LeaveDayOverride>(), new Dictionary<DateTime, LeaveDayOverride>(), false,
            Array.Empty<LeaveWorkPeriod>());

        Assert.Equal(180, Assert.Single(new LeaveCalculator().Calculate(Day(9), Day(10), calendar)).Minutes);
    }

    /// <summary>教會禁休日應拒絕扣假，即使該日個人班表覆蓋原時數。</summary>
    [Fact]
    public void Leave_BlackoutCannotBeReopenedByPersonalCalendar()
    {
        var calendar = CreateCalendar(church: new Dictionary<DateTime, LeaveDayOverride>
        {
            [Day(8)] = new(Segments(9, 17), IsBlackout: true)
        }, employee: new Dictionary<DateTime, LeaveDayOverride>
        {
            [Day(8)] = new(Segments(8, 12))
        });

        var error = Assert.Throws<LeaveRuleException>(() => new LeaveCalculator().Calculate(Day(8), Day(9), calendar));

        Assert.Equal(LeaveRuleFailure.Blackout, error.Failure);
    }

    /// <summary>建立合成逐年覆蓋，清單與日期只用於當次測試及核心複製測試。</summary>
    internal static LeaveCalendarSnapshot CreateCalendar(
        IReadOnlyDictionary<DateTime, LeaveNationalDay>? national = null,
        IReadOnlyDictionary<DateTime, LeaveDayOverride>? church = null,
        IReadOnlyDictionary<DateTime, LeaveDayOverride>? employee = null,
        bool followMakeUp = false)
    {
        LeaveWorkPeriod[] businessHours = [new(TimeSpan.FromHours(9), TimeSpan.FromHours(12)),
            new(TimeSpan.FromHours(13), TimeSpan.FromHours(18))];
        var weekday = Enumerable.Range(1, 5).ToDictionary(day => (DayOfWeek)day,
            _ => (IReadOnlyList<LeaveWorkPeriod>)businessHours);
        return new LeaveCalendarSnapshot(Day(1), new DateTime(2027, 12, 31), weekday,
            national ?? new Dictionary<DateTime, LeaveNationalDay>(), church ?? new Dictionary<DateTime, LeaveDayOverride>(),
            employee ?? new Dictionary<DateTime, LeaveDayOverride>(), followMakeUp, businessHours);
    }

    /// <summary>建立合成曆法使用的教會牆上時間，不套用 OS 時區。</summary>
    internal static DateTime Day(int day) => new(2027, 1, day);

    /// <summary>建立當次測試專用班段資料並交由核心快照複製。</summary>
    private static LeaveWorkPeriod[] Segments(int starts, int ends) =>
        [new LeaveWorkPeriod(TimeSpan.FromHours(starts), TimeSpan.FromHours(ends))];
}
