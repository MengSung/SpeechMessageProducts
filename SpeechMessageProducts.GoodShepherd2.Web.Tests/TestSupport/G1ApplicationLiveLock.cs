/*
 * 檔案整體說明
 * 目的與定位：供線 A 的 D365 與 LINE 實機案例核對 各工作包的專用資源鎖。
 * 主要流程：固定讀取 lanes/gs2 下帶本輪識別的 D365 鎖，LINE 保持舊用途。驗證鎖檔路徑、內容大小及計畫 02 §5.1 的工作包、時間與用途。
 * 使用邊界與維護：持鎖程序負責建立和刪除，案例只借用唯讀把手。聯合鎖由呼叫端
 * 依 D365、LINE 順序取得並反序釋放，驗證失敗時立即關閉本次把手。
 */
using System.Globalization;
using System.Text;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;

/// <summary>借用線 A 的實機鎖，驗證鎖用途和工作包再操作測試資源。</summary>
internal static class G1ApplicationLiveLock
{
    /// <summary>只接受案例宣告的完整 WP。共用入口選中子包時，必須使用子包全名核對檔案，不做前綴放行。</summary>
    internal static string ResolvePackage(string? selected, string package, string? alternate) =>
        !string.IsNullOrWhiteSpace(selected) && (selected == package || selected == alternate) ? selected :
            throw new InvalidDataException("The selected LiveGS2 work package is not declared by this test.");

    /// <summary>只借用安全入口建立的共用鎖。舊鎖與新鎖不可並存，避免兩個程序分別以為已取得寫入權。</summary>
    internal static FileStream OpenD365(string workPackage, string? alternate = null)
    {
        var selected = ResolvePackage(Environment.GetEnvironmentVariable("GS2_D365_READBACK"), workPackage, alternate);
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        var shared = Path.Combine(root, "lanes", "gs2");
        foreach (var old in new[] { Path.Combine(root, "locks", "test-env-d365.lock"),
            Path.Combine(root, "locks", "test-env.lock"), Path.Combine(shared, "test-env.lock") })
        {
            T01WebhookProbe.RequireOrdinaryPath(old);
            if (Path.Exists(old)) throw new InvalidDataException("Conflicting environment lock.");
        }
        return Borrow(Path.Combine(shared, "test-env-d365.lock"), selected, true);
    }

    /// <summary>LINE 沿用既有專用鎖，不能以 D365 啟動器識別替代 LINE 授權。</summary>
    internal static FileStream Open(string path, string workPackage = "G1-1") =>
        Path.GetFileName(path) == "test-env-line.lock" ? Borrow(path, workPackage, false) :
            throw new InvalidDataException("Expected LINE lock.");

    /// <summary>供固定路徑入口與合成測試共用。成功時交由呼叫端持有至清理完畢，不刪除啟動器建立的鎖。</summary>
    internal static FileStream Borrow(string path, string workPackage, bool d365)
    {
        T01WebhookProbe.RequireOrdinaryPath(path);
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (stream.Length is < 1 or > 1024) throw new InvalidDataException("Live lock has invalid length.");
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true), false, leaveOpen: true);
            string[] parts = reader.ReadToEnd().Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 5 || parts[0] != "lane=A" || parts[1] != "wp=" + workPackage ||
                !parts[2].StartsWith("start=", StringComparison.Ordinal) || !MatchesPurpose(parts[4], d365) ||
                !DateTime.TryParseExact(parts[2][6..] + " " + parts[3], "yyyy-MM-dd HH:mm",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                throw new InvalidDataException("The live lock must match this operation.");
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>共用 D365 入口逐次產生非空 N 格式識別，拒絕無識別舊鎖及多餘欄位。</summary>
    private static bool MatchesPurpose(string value, bool d365)
    {
        const string prefix = "purpose=LiveGS2-";
        return d365 ? value.StartsWith(prefix, StringComparison.Ordinal) && value.Length == prefix.Length + 32 &&
            Guid.TryParseExact(value.AsSpan(prefix.Length), "N", out var id) && id != Guid.Empty :
            value == "purpose=LiveGS2";
    }
}
