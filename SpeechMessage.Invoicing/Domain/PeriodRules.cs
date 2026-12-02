/*
檔案整體說明
目的與定位：依 MIG 4.1 的 YearMonth 值計算臺灣營業時區的雙月期別，供發票與可用字軌核對。
主要功能與流程：將可信時間換算成臺灣日期，歸入下一個或當前雙數月，以民國年三碼及月份兩碼輸出。濾除無法用此五碼格式表示的日期。
使用邊界與維護：純值規則不持有資料庫、時間資源、賣方或秘密；以年界、月底及 UTC 跨日測試驗證。
*/
using System.Globalization;

namespace SpeechMessage.Invoicing.Domain;

/// <summary>以臺灣營業日期歸類發票期別，供同一筆取號與期末處理使用。</summary>
public static class PeriodRules
{
    /// <summary>以明確的營業時區換算 UTC，不依賴執行主機的地區。</summary>
    internal static TimeZoneInfo Taiwan { get; } = TimeZoneInfo.FindSystemTimeZoneById("Asia/Taipei");

    /// <summary>取可信開立時刻所屬期別，結果固定為三碼民國年與雙數月。</summary>
    /// <param name="issuedAt">發票開立時刻，接受任意正確的 UTC 位移。</param>
    /// <returns>例如民國 115 年 1 至 2 月為 11502。</returns>
    public static string YearMonth(DateTimeOffset issuedAt)
    {
        var lastDay = PeriodEnd(issuedAt);
        var rocYear = lastDay.Year - 1911;
        if (rocYear is < 1 or > 999)
        {
            throw new ArgumentOutOfRangeException(nameof(issuedAt), "The invoice date is outside the MIG period range.");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{rocYear:D3}{lastDay.Month:D2}");
    }

    /// <summary>計算當期最後一個臺灣日曆日，呼叫端可安全以此日計算次期截止。</summary>
    internal static DateOnly PeriodEnd(DateTimeOffset timestamp)
    {
        var local = TimeZoneInfo.ConvertTime(timestamp, Taiwan);
        var finalMonth = (local.Month + 1) / 2 * 2;
        return new DateOnly(local.Year, finalMonth, DateTime.DaysInMonth(local.Year, finalMonth));
    }
}
