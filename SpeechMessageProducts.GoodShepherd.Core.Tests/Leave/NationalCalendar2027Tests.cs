/*
 * 檔案整體說明
 *
 * 目的與定位：驗證內嵌民國 116 年辦公日曆能交給 G3-4 忠實計算，保留一般公務週末與註明假日的差異。
 * 主要功能與流程：將已驗官方年度資源配上合成教會週班，覆蓋全年度並逐日斷言明列假日和一般工作日。
 * 失敗與驗證：用年度外日期驗證拒絕，並以一般週六、春節週六、補假及個人時段覆蓋辨別各層。
 * 使用邊界與維護：沒有教會實際資料、D365 或線上查詢。內嵌資源由正式讀取器處理並關閉，其餘測試值皆屬單案。
 */
using SpeechMessageProducts.GoodShepherd.Core.Leave;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Leave;

/// <summary>用同一組離線案例驗證雙目標嵌入的官方日曆與教會工作日期銜接。</summary>
public sealed class NationalCalendar2027Tests
{
    /// <summary>全年覆蓋 365 個連續日期，只有獨立抄錄的 24 個明列假日改寫合成全週排班。</summary>
    [Fact]
    public void Leave_Official2027Calendar_CoversYearAndPreservesAllNamedHolidays()
    {
        int[] officialHolidays =
        [
            101, 204, 205, 206, 207, 208, 209, 210, 228, 301, 404, 405, 406, 430, 501,
            609, 915, 928, 1010, 1011, 1025, 1224, 1225, 1231
        ];
        var calendar = NationalCalendar2027.CreateSnapshot(EveryDay(), new Dictionary<DateTime, LeaveDayOverride>(),
            new Dictionary<DateTime, LeaveDayOverride>());
        var start = new DateTime(2027, 1, 1);
        var nextYear = new DateTime(2028, 1, 1);

        var result = new LeaveCalculator().Calculate(start, nextYear, calendar);
        Assert.Equal(365, result.Count);
        Assert.Equal(start, calendar.CoveredFrom);
        Assert.Equal(nextYear.AddDays(-1), calendar.CoveredThrough);
        Assert.Equal(officialHolidays, result.Where(item => item.Minutes == 0)
            .Select(item => item.LocalDate.Month * 100 + item.LocalDate.Day));
        Assert.All(result.Where(item => item.Minutes != 0), item => Assert.Equal(180, item.Minutes));
    }

    /// <summary>週六照教會班表，上班仍可依核准員工調班。明列補假落在平日仍停扣，缺下一年拒絕。</summary>
    [Fact]
    public void Leave_Official2027Calendar_SeparatesWeekendAndApprovedOverrides()
    {
        var saturday = new DateTime(2027, 1, 2);
        var compensatingHoliday = new DateTime(2027, 3, 1);
        var calendar = NationalCalendar2027.CreateSnapshot(EveryDay(), new Dictionary<DateTime, LeaveDayOverride>(),
            new Dictionary<DateTime, LeaveDayOverride>
            {
                [saturday] = new([new LeaveWorkPeriod(TimeSpan.FromHours(9), TimeSpan.FromHours(10))])
            });
        var calculator = new LeaveCalculator();

        Assert.Equal(60, Assert.Single(calculator.Calculate(saturday, saturday.AddDays(1), calendar)).Minutes);
        Assert.Equal(0, Assert.Single(calculator.Calculate(compensatingHoliday, compensatingHoliday.AddDays(1), calendar)).Minutes);
        var outside = new DateTime(2028, 1, 1);
        var error = Assert.Throws<LeaveRuleException>(() => calculator.Calculate(outside, outside.AddDays(1), calendar));
        Assert.Equal(LeaveRuleFailure.CalendarUnavailable, error.Failure);
    }

    /// <summary>合成每天有班，讓公務一般週末與真正國定節日的差異可觀察。</summary>
    private static Dictionary<DayOfWeek, IReadOnlyList<LeaveWorkPeriod>> EveryDay()
    {
        IReadOnlyList<LeaveWorkPeriod> periods = [new LeaveWorkPeriod(TimeSpan.FromHours(9), TimeSpan.FromHours(12))];
        return Enumerable.Range(0, 7).ToDictionary(day => (DayOfWeek)day, _ => periods);
    }
}
