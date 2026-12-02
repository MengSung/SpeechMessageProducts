/*
檔案整體說明
目的與定位：計算核定電子發票存證時限、黃燈與紅燈的轉換。
主要功能與流程：將已驗證的開立時刻轉為臺灣日期，取開立後第三天零時前最後一毫秒，再用注入時鐘算距離。工作服務可把結果交給單次紅燈告警去重。
使用邊界與維護：此計算不讀取個資、連線、Session 或通道，也不排程和發送通知。時區固定為臺灣。時間界線適用核定的兩天存證期限，不因假日展延。用假時鐘核對跨日、週末及 24／6 小時邊界。
*/
namespace SpeechMessage.Invoicing.Domain;

/// <summary>依核定兩日規則得出的存證燈號。</summary>
public enum DepositDeadlineLight
{
    /// <summary>剩餘時間比一天多。</summary>
    Green,
    /// <summary>至多剩一天，大於六小時。</summary>
    Yellow,
    /// <summary>至多剩六小時，包含逾期仍未存證。</summary>
    Red
}

/// <summary>提供與 SQL 毫秒精度一致的臺灣存證截止與燈號計算。</summary>
/// <param name="timeProvider">主機注入的 UTC 時鐘，本類不建立計時器。</param>
public sealed class DepositDeadlineGuard(TimeProvider timeProvider)
{
    /// <summary>全程序只讀的臺灣時區規則；與租戶或目標機器的本地時區無關。</summary>
    private static readonly TimeZoneInfo Taiwan = TimeZoneInfo.FindSystemTimeZoneById("Asia/Taipei");

    /// <summary>開立後第三天零時前的最後一毫秒，等同臺灣時間翌日起算第二日結束。</summary>
    /// <param name="issuedAtUtc">來自同一張發票的可信開立時刻。</param>
    /// <returns>可持久化且在 SQL 毫秒精度下不會進位到隔日的 UTC 時刻。</returns>
    public static DateTimeOffset DueAtUtc(DateTimeOffset issuedAtUtc)
    {
        var localDay = TimeZoneInfo.ConvertTime(issuedAtUtc, Taiwan).Date;
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(localDay.AddDays(3), Taiwan))
            .AddMilliseconds(-1);
    }

    /// <summary>按剩餘時間計算尚未存證的發票燈號，紅燈觸發由儲存與告警端處理。</summary>
    /// <param name="issuedAtUtc">該發票可信開立時刻。</param>
    /// <returns>依 24 小時及 6 小時門檻得到的燈號。</returns>
    public DepositDeadlineLight Evaluate(DateTimeOffset issuedAtUtc)
    {
        var remaining = DueAtUtc(issuedAtUtc) - timeProvider.GetUtcNow();
        if (remaining <= TimeSpan.FromHours(6))
        {
            return DepositDeadlineLight.Red;
        }

        return remaining <= TimeSpan.FromHours(24) ? DepositDeadlineLight.Yellow : DepositDeadlineLight.Green;
    }
}
