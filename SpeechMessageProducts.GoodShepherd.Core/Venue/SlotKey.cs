/*
 * 檔案整體說明
 *
 * 目的與定位：建立 G3-2 資源半小時鎖的固定台北時間鍵，供權威唯一索引、交易候選與建議時段比較使用。
 *
 * 主要功能與流程：將 UTC 瞬間或已驗偏移時間轉為 UTC+08:00 的半小時邊界，再以不變文化產生
 * yyyyMMddHHmm 字串。半開區間使用完整起時而不含結束，呼叫端可以原瞬間比較不同偏移來源。
 *
 * 使用邊界與維護：類型只保存固定值，不能以鍵代替教會及資源權限；權威索引必須合併教會、資源及此鍵。
 * 不整點、不整半點與不可表示範圍拒絕；測試以其他文化及 UTC 來源驗證鍵的可重現性。
 */
using System;
using System.Globalization;

namespace SpeechMessageProducts.GoodShepherd.Core.Venue;

/// <summary>只在同一權威教會與資源內比較的半小時鍵，預設值不能作正式索引。</summary>
public readonly record struct SlotKey
{
    private static readonly TimeSpan TaipeiOffset = TimeSpan.FromHours(8);

    /// <summary>最多 12 次，每次 48 時格加上兩側各 8 格，總計不超過 768 格與其他同案交易資料。</summary>
    public const int MaximumOccurrences = 12;

    private SlotKey(string value)
    {
        Value = value;
    }

    /// <summary>台北當地時間的十二碼鍵，對支援的當前與未來場地日期固定使用 Gregorian 格式。</summary>
    public string Value { get; }

    /// <summary>將已知時間瞬間轉換成台北半小時鍵；秒、小數秒及非半小時對齊皆拒絕。</summary>
    public static SlotKey FromInstant(DateTimeOffset instant)
    {
        if (!TryNormalize(instant, out var taipei))
            throw new ArgumentException("A valid Taipei half-hour boundary is required.", nameof(instant));

        return new SlotKey(taipei.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture));
    }

    /// <summary>保護所有場次、最大前後緩衝及建議窗口，不讓日期運算超出時格可表示範圍。</summary>
    internal static bool IsValidSeries(DateTimeOffset start, DateTimeOffset end, int count) =>
        count is >= 1 and <= MaximumOccurrences && TryNormalize(start, out _) && TryNormalize(end, out _) &&
        end > start && end - start <= TimeSpan.FromHours(24) && TryNormalize(start.AddHours(-4), out _) &&
        TryNormalize(end.AddDays(7 * (count - 1)).AddHours(28), out _);

    /// <summary>檢查可表示範圍及台北半小時格。保留後續緩衝及建議時段可加減的日期範圍。</summary>
    internal static bool TryNormalize(DateTimeOffset instant, out DateTimeOffset taipei)
    {
        var utc = instant.UtcDateTime;
        if (utc.Year is < 1980 or >= 9999 || utc.Ticks % TimeSpan.FromMinutes(30).Ticks != 0)
        {
            taipei = default;
            return false;
        }

        taipei = instant.ToOffset(TaipeiOffset);
        return true;
    }
}
