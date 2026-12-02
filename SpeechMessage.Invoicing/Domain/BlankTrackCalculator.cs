/*
檔案整體說明
目的與定位：把同賣方同一期已封存字軌的未使用號碼整理成連續區間，供 E0402 的離線輸入。
主要功能與流程：未分配的尾段加上已確認不能使用的跳號，排序後合併相鄰號碼。重複、超過範圍或仍未分配卻被標跳號即拒絕輸出。
使用邊界與維護：輸入由伺服器按賣方及期別取出，純值計算不保存共享狀態或建立通道。最多處理傳入的跳號集合，不逐一列舉未使用尾段；測試覆蓋離散跳號、連續尾段與重複身分。
*/
using System.Collections.Immutable;

namespace SpeechMessage.Invoicing.Domain;

/// <summary>單一字軌內以整數表示的閉區間，格式化交由同賣方的訊息層完成。</summary>
/// <param name="First">區間首號。</param>
/// <param name="Last">區間末號。</param>
public readonly record struct BlankTrackRange(int First, int Last);

/// <summary>將可信字軌快照轉成無重疊、從小到大的未使用區間。</summary>
public static class BlankTrackCalculator
{
    /// <summary>合併有紀錄的跳號與尚未分配的尾段。已耗盡字軌可令 next 等於 end + 1。</summary>
    public static ImmutableArray<BlankTrackRange> Calculate(int begin, int end, int next, IReadOnlyCollection<int> skipped)
    {
        ArgumentNullException.ThrowIfNull(skipped);
        if (begin < 0 || end < begin || end > 99_999_999 || next < begin || next > end + 1)
        {
            throw new ArgumentOutOfRangeException(nameof(next), "The allocated track range is inconsistent.");
        }

        var output = ImmutableArray.CreateBuilder<BlankTrackRange>();
        var previous = -1;
        foreach (var number in skipped.Order())
        {
            if (number < begin || number >= next || number == previous)
            {
                throw new InvalidOperationException("The skipped track numbers are inconsistent.");
            }
            Append(output, new BlankTrackRange(number, number));
            previous = number;
        }
        if (next <= end)
        {
            Append(output, new BlankTrackRange(next, end));
        }
        return output.ToImmutable();
    }

    /// <summary>加入已排序且不重疊的連續區間，只在首尾相鄰時延伸。</summary>
    private static void Append(ImmutableArray<BlankTrackRange>.Builder ranges, BlankTrackRange item)
    {
        if (ranges.Count > 0 && ranges[^1].Last + 1 == item.First)
        {
            ranges[^1] = new BlankTrackRange(ranges[^1].First, item.Last);
        }
        else
        {
            ranges.Add(item);
        }
    }
}
