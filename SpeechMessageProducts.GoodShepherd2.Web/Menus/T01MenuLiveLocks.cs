/*
檔案整體說明
目的與定位：供 G1-4 與 CX-007 的 T01 入口在接觸外部服務前，驗證並借用線 B 的三把測試資源鎖。
主要功能與流程：依計畫 02 §5.1 順序開啟 D365、SQL、LINE 的既有鎖檔，確認工單、用途及時間格式。
任何路徑連結、舊式單鎖、缺檔、過大或格式不符都拒絕；部分取得時反序釋放。驗收完成後只歸還把手，
外部鎖擁有者保有建立與移除責任。本元件不以鎖檔代替組織及 Channel 授權。
使用邊界與維護：固定 ProgramData 路徑只供實機使用，合成測試注入自己的暫存目錄。每檔至多 1024 bytes，
沒有連線、使用者資料、背景工作或快取。三個唯讀把手由租約唯一持有，驗收工作排空後由呼叫端關閉。
*/
using System.Globalization;
using System.Text;

namespace SpeechMessageProducts.GoodShepherd2.Web.Menus;

/// <summary>依計畫借用既有 G1-4 T01 資源鎖，直到呼叫端完成讀回及清理。</summary>
internal sealed class T01MenuLiveLocks : IDisposable
{
    private const string Prefix = "lane=B wp=G1-4 start=";
    private const string Suffix = " purpose=LiveGS2";
    private FileStream?[]? handles;

    /// <summary>取得流程驗證三個把手後才移交給租約，外部仍擁有實際檔案。</summary>
    private T01MenuLiveLocks(FileStream?[] handles) => this.handles = handles;

    /// <summary>實機只接受本機 ProgramData 所管理的固定測試鎖目錄。</summary>
    internal static T01MenuLiveLocks Hold() => HoldFromDirectory(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage", "locks"));

    /// <summary>順序開啟三把鎖。任何鎖無法安全讀取時，反序歸還其餘把手並保留錯誤。</summary>
    internal static T01MenuLiveLocks HoldFromDirectory(string directory)
    {
        var acquired = new FileStream?[3];
        try
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(directory);
            T01MenuPermissionProbe.RequireOrdinaryPath(directory);
            var legacy = Path.Combine(directory, "test-env.lock");
            T01MenuPermissionProbe.RequireOrdinaryPath(legacy);
            if (File.Exists(legacy) || Directory.Exists(legacy))
                throw Rejected();

            acquired[0] = Open(Path.Combine(directory, "test-env-d365.lock"));
            acquired[1] = Open(Path.Combine(directory, "test-env-sql.lock"));
            acquired[2] = Open(Path.Combine(directory, "test-env-line.lock"));
            return new T01MenuLiveLocks(acquired);
        }
        catch (Exception exception)
        {
            try { Close(acquired); }
            catch (Exception close) { throw new AggregateException(exception, close); }
            if (exception is IOException or UnauthorizedAccessException or DecoderFallbackException)
                throw Rejected();
            throw;
        }
    }

    /// <summary>以唯讀共享模式保護檔案；保留原始把手，避免驗收期間外部覆寫或置換。</summary>
    private static FileStream Open(string path)
    {
        T01MenuPermissionProbe.RequireOrdinaryPath(path);
        var handle = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (handle.Length is < 1 or > 1024)
                throw Rejected();
            var buffer = new byte[handle.Length];
            handle.ReadExactly(buffer);
            var text = new UTF8Encoding(false, true).GetString(buffer);
            if (text.StartsWith('\uFEFF'))
                text = text[1..];
            text = text.TrimEnd('\r', '\n');
            if (text.Length != Prefix.Length + 16 + Suffix.Length ||
                !text.StartsWith(Prefix, StringComparison.Ordinal) ||
                !text.EndsWith(Suffix, StringComparison.Ordinal) ||
                !DateTime.TryParseExact(text.AsSpan(Prefix.Length, 16), "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out _))
                throw Rejected();
            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    /// <summary>固定拒絕原因，避免外部鎖路徑或來源文字進入驗收報告。</summary>
    private static InvalidDataException Rejected() => new("T01 requires the three lane B G1-4 LiveGS2 test locks.");

    /// <summary>在所有出口反序歸還已開啟把手，即使個別關閉異常也繼續關閉其他資源。</summary>
    private static void Close(FileStream?[] opened)
    {
        try { opened[2]?.Dispose(); }
        finally
        {
            try { opened[1]?.Dispose(); }
            finally { opened[0]?.Dispose(); }
        }
    }

    /// <summary>驗收排空後一次移交關閉責任，重複關閉不會碰觸外部鎖檔。</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref handles, null) is { } opened)
            Close(opened);
    }
}
