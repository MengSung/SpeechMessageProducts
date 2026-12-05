/*
 * 檔案整體說明
 * 目的與定位：CX-011 的 GoodShepherd2Test 單站跨工作程序查單名額。每個名額以同機檔案系統
 * 的原子 CreateNew 表示，涵蓋原有兩段查詢及本程序的取消排空。
 * 主要流程：核對部署持有的容量描述與設定相同，嘗試建立有限數目的固定名稱標記。滿額不排隊。
 * 使用邊界與維護：部署身分須共用本機普通目錄，容量檔於所有工作停止並完成對帳後才可變更。
 * 檔案只含程序編號，無請求、教會或銀行資訊。程序退出時仍保留原標記，無時間推測或自動回收。
 * 只有等待查詢排空的請求 owner 才釋放名額。進程意外停止後，由已核定測試維運確認原工作已終止
 * 才能在站台停用下處置該標記。標記數以固定容量為上限；沒有連線、輪詢、計時器或背景工作。
 */
using System.Globalization;
using System.Text;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>提供一次請求的名額所有權。呼叫端必須在完整銀行查詢工作返回後釋放。</summary>
internal interface IActivationBankQueryCapacity
{
    /// <summary>無法立即取得時回空值。已取得的名額不得先於查詢排空釋放。</summary>
    IDisposable? TryAcquire();
}

/// <summary>固定測試站的跨程序名額，正常排空可重用，意外退出保留僅含程序識別的標記。</summary>
internal sealed class ActivationBankQueryCapacity : IActivationBankQueryCapacity
{
    private readonly string directory;
    private readonly int limit;
    private readonly byte[] expectedCapacity;
    private readonly byte[] owner = Encoding.ASCII.GetBytes(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));

    /// <summary>接收由可信組合根指定的本機路徑。容量描述由部署提供，缺席時不得用 Host-local 容量替代。</summary>
    internal ActivationBankQueryCapacity(string directory, int limit)
    {
        if (limit is < 1 or > 32) throw new ArgumentOutOfRangeException(nameof(limit));
        this.directory = Path.GetFullPath(directory);
        this.limit = limit;
        expectedCapacity = Encoding.ASCII.GetBytes(limit.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>只在容量設定一致時嘗試原子保留。I/O 或權限異常交呼叫端拒絕並診斷，不能發銀行查詢。</summary>
    public IDisposable? TryAcquire()
    {
        var root = new DirectoryInfo(directory);
        string capacityPath = Path.Combine(directory, "capacity");
        if ((root.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory ||
            (File.GetAttributes(capacityPath) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new IOException("The activation query limit directory is invalid.");

        using var settings = new FileStream(capacityPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        Span<byte> actual = stackalloc byte[2];
        if (settings.Length != expectedCapacity.Length ||
            settings.ReadAtLeast(actual[..expectedCapacity.Length], expectedCapacity.Length, false) != expectedCapacity.Length ||
            !actual[..expectedCapacity.Length].SequenceEqual(expectedCapacity))
            throw new IOException("The activation query capacity differs from the shared limit.");

        for (int index = 1; index <= limit; index++)
        {
            string marker = Path.Combine(directory, FormattableString.Invariant($"query-{index}.active"));
            FileStream stream;
            try
            {
                stream = new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 64, FileOptions.WriteThrough);
            }
            catch (IOException) when (File.Exists(marker))
            {
                continue;
            }

            // 寫入失敗也保留標記，避免讓第二個程序誤認可能已交付的名額可用。
            using (stream)
            {
                stream.Write(owner);
                stream.Flush(flushToDisk: true);
            }
            return new HeldPermit(marker);
        }
        return null;
    }

    /// <summary>只釋放本次正常排空的單一名額。Dispose 重入不會再刪除下一個 owner 的標記。</summary>
    private sealed class HeldPermit(string marker) : IDisposable
    {
        private string? owned = marker;

        /// <summary>轉移路徑的唯一釋放權後再刪除標記。I/O 失敗由請求層報告，標記保留供維運查證。</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref owned, null) is { } path) File.Delete(path);
        }
    }
}
