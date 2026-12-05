/*
 * 檔案整體說明
 * 目的與定位：供線 A 的 D365 與 LINE 實機案例核對 G1 工作包的專用資源鎖。
 * 主要流程：驗證鎖檔路徑、內容大小及計畫 02 §5.1 的工作包、時間與用途。
 * 使用邊界與維護：持鎖程序負責建立和刪除，案例只借用唯讀把手。聯合鎖由呼叫端
 * 依 D365、LINE 順序取得並反序釋放，驗證失敗時立即關閉本次把手。
 */
using System.Globalization;
using System.Text;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;

/// <summary>借用線 A 的 G1 實機鎖，驗證鎖用途和工作包再操作測試資源。</summary>
internal static class G1ApplicationLiveLock
{
    /// <summary>只讀線 A 的 G1-1 憑據，成功時由案例持有把手直至測試和清理結束。</summary>
    internal static FileStream Open(string path, string workPackage = "G1-1")
    {
        T01WebhookProbe.RequireOrdinaryPath(path);
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (stream.Length is < 1 or > 1024) throw new InvalidDataException("G1-1 lock has invalid length.");
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true), false, leaveOpen: true);
            string[] parts = reader.ReadToEnd().Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 5 || parts[0] != "lane=A" || parts[1] != "wp=" + workPackage ||
                !parts[2].StartsWith("start=", StringComparison.Ordinal) || parts[4] != "purpose=LiveGS2" ||
                !DateTime.TryParseExact(parts[2][6..] + " " + parts[3], "yyyy-MM-dd HH:mm",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                throw new InvalidDataException("The G1 live lock must match this operation.");
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }
}
