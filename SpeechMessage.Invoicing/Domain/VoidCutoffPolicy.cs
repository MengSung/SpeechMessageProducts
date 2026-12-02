/*
檔案整體說明
目的與定位：定義賣方通道可設定的作廢期限，以及只修正資料時的同一期限制。
主要功能與流程：依原開立所屬雙月期，取得下一期第一個月的設定日期與臺灣時間，與注入時鐘比較。預設為第 7 日 23:59:59，供核定離線規則及 E0 後確認。
使用邊界與維護：設定僅由可信組合根提供，適用同賣方與同通道。本類只借用時鐘，不建計時器或保留發票。測試包含截止當下、跨期及截止之後。
*/
namespace SpeechMessage.Invoicing.Domain;

/// <summary>以伺服器已驗證的當前賣方通道設定判斷作廢期限。</summary>
public sealed class VoidCutoffPolicy
{
    private readonly TimeProvider clock;
    private readonly int day;
    private readonly TimeOnly localTime;

    /// <summary>建立作廢規則；設定日期限制在每個月份都有的日數。</summary>
    /// <param name="clock">同部署的可信時鐘。</param>
    /// <param name="day">次期首月的截止日，缺省為 7 日。</param>
    /// <param name="localTime">臺灣截止時間，缺省為 23:59:59。</param>
    public VoidCutoffPolicy(TimeProvider clock, int day = 7, TimeOnly? localTime = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(day, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(day, 28);
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        this.day = day;
        this.localTime = localTime ?? new TimeOnly(23, 59, 59);
    }

    /// <summary>以同一張發票的開立期別取得作廢截止 UTC。</summary>
    public DateTimeOffset Deadline(DateTimeOffset issuedAt)
    {
        var nextPeriod = PeriodRules.PeriodEnd(issuedAt).AddDays(1);
        var cutoff = nextPeriod.AddDays(day - 1).ToDateTime(localTime, DateTimeKind.Unspecified);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(cutoff, PeriodRules.Taiwan));
    }

    /// <summary>發票確曾開立且目前仍在截止之內才能安排作廢或同日重傳。</summary>
    public bool Allows(DateTimeOffset issuedAt)
    {
        var now = clock.GetUtcNow();
        return now >= issuedAt && now <= Deadline(issuedAt);
    }
}
