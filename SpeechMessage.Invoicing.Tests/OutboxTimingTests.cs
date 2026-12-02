/*
檔案整體說明
目的與定位：以伺服器時鐘驗證電子發票送件重試與臺灣存證期限，不使用平台或資料庫。
主要功能與流程：以確切的截止毫秒、週末及假日測試兩種燈號。驗證六段退避和次數、總時間及實際存證期限的停止邊界。
使用邊界與維護：每個測試獨有的假時鐘只回傳 UTC，不建立計時器、SQL 或通道。純值斷言不保存賣方資料，也不產生告警；告警的發布與去重由 LocalDB 測試驗證。
*/
using FluentAssertions;
using Xunit;
using SpeechMessage.Invoicing.Domain;

namespace SpeechMessage.Invoicing.Tests;

/// <summary>驗證排程與臺灣日期換算的固定邊界。</summary>
public sealed class OutboxTimingTests
{
    /// <summary>退避符合指定序列，六次後維持三十分鐘。</summary>
    [Fact]
    public void Backoff_Schedule_Is_1_2_4_8_16_30Minutes()
    {
        var start = new DateTimeOffset(2026, 12, 24, 5, 0, 0, TimeSpan.Zero);
        var clock = new DeadlineClock(start);
        var expected = new[] { 1, 2, 4, 8, 16, 30, 30 };
        for (var i = 0; i < expected.Length; i++)
        {
            var now = clock.GetUtcNow();
            var next = RetryPolicy.NextAttemptUtc(i + 1, start, now, start.AddDays(2));
            next.Should().Be(now.AddMinutes(expected[i]));
            clock.Now = next!.Value;
        }
    }

    /// <summary>候選等於總時間或存證期限就停止，次數耗盡也不得再排程。</summary>
    [Fact]
    public void Backoff_AtAttemptTimeOrDepositLimit_Stops()
    {
        var start = new DateTimeOffset(2026, 12, 24, 5, 0, 0, TimeSpan.Zero);
        RetryPolicy.NextAttemptUtc(RetryPolicy.MaximumAttempts, start, start, null).Should().BeNull();
        var lastMinute = start.Add(RetryPolicy.MaximumElapsed).AddMinutes(-1);
        RetryPolicy.NextAttemptUtc(1, start, lastMinute, null).Should().BeNull();
        RetryPolicy.NextAttemptUtc(1, start, start, start.AddMinutes(1)).Should().BeNull();
        RetryPolicy.NextAttemptUtc(1, start, start, start.AddMinutes(1).AddMilliseconds(1))
            .Should().Be(start.AddMinutes(1));
    }

    /// <summary>臺灣 12 月 24 日開立的票在週六結束前到期，中間的假日不延長。</summary>
    [Fact]
    public void Deadline_TaipeiHolidayAndWeekend_DoNotExtend()
    {
        var issued = new DateTimeOffset(2026, 12, 23, 16, 0, 0, TimeSpan.Zero);
        var due = new DateTimeOffset(2026, 12, 26, 15, 59, 59, 999, TimeSpan.Zero);
        DepositDeadlineGuard.DueAtUtc(issued).Should().Be(due);
        var clock = new DeadlineClock(due.AddHours(-24).AddMilliseconds(-1));
        var guard = new DepositDeadlineGuard(clock);
        guard.Evaluate(issued).Should().Be(DepositDeadlineLight.Green);
        clock.Now = due.AddHours(-24);
        guard.Evaluate(issued).Should().Be(DepositDeadlineLight.Yellow);
        clock.Now = due.AddHours(-6).AddMilliseconds(-1);
        guard.Evaluate(issued).Should().Be(DepositDeadlineLight.Yellow);
        clock.Now = due.AddHours(-6);
        guard.Evaluate(issued).Should().Be(DepositDeadlineLight.Red);
        clock.Now = due.AddMilliseconds(1);
        guard.Evaluate(issued).Should().Be(DepositDeadlineLight.Red);
    }

    /// <summary>由測試獨有的可變時刻供應 UTC，沒有背景資源需要釋放。</summary>
    private sealed class DeadlineClock(DateTimeOffset now) : TimeProvider
    {
        /// <summary>單一測試控制的目前時間，不與其他測試共用。</summary>
        public DateTimeOffset Now { get; set; } = now;

        /// <summary>回傳目前測試時刻，沒有等待或資料存取。</summary>
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
