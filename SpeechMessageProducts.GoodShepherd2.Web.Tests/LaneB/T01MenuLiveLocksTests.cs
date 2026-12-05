/*
檔案整體說明
目的與定位：驗證 G1-4 的 T01 實機前置會確認三把測試資源鎖的歸屬，並保持檔案把手到驗收工作排空。
主要功能與流程：以單案暫存資料夾建立計畫 02 §5.1 格式的合成鎖。驗證正確工作包可借用三把，
驗收中不能以寫入開啟鎖檔，釋放後可重新開啟。注入遺失、錯工作包及無效時間，
確認第三把鎖驗證失敗仍能獨占開啟前兩把；外部建立的鎖檔會一直保留。
使用邊界與維護：測試持有本案暫存目錄及合成檔案，讀寫檔案均在斷言後釋放，再清理本案目錄。
不開啟實際鎖目錄、供應商連線、憑證或測試站。結果僅驗證本機檔案與租約契約。
*/
using System.Text;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.LaneB;

/// <summary>驗證測試窗口鎖的歸屬與順序，並保護失敗與重複關閉的把手清理。</summary>
public sealed class T01MenuLiveLocksTests
{
    /// <summary>三把鎖必須全程保護，驗收端關閉只歸還把手，讓外部持鎖者決定何時移除鎖檔。</summary>
    [Fact]
    public void Hold_ProtectsAllThreeFilesUntilDisposed()
    {
        using var root = new LockDirectory();
        using var lease = T01MenuLiveLocks.HoldFromDirectory(root.Path);
        Assert.All(root.Files, path => Assert.Throws<IOException>(() => OpenExclusive(path)));
        lease.Dispose();
        lease.Dispose();
        Assert.All(root.Files, path => OpenExclusive(path));
    }

    /// <summary>第三把鎖驗證失敗時前兩把都能立即重新獨占開啟，錯誤欄位也不能以別包紀錄放行。</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("lane=A wp=G1-4 start=2026-12-05 02:10 purpose=LiveGS2")]
    [InlineData("lane=B wp=G1-6 start=2026-12-05 02:10 purpose=LiveGS2")]
    [InlineData("lane=B wp=G1-4 start=2026-02-31 02:10 purpose=LiveGS2")]
    [InlineData("lane=B wp=G1-4 start=2026-12-05 02:10 purpose=LiveGS2 wp=G1-4")]
    public void Hold_ReturnsHandlesWhenThirdLockFails(string? wrongOwner)
    {
        using var root = new LockDirectory();
        var line = root.Files[2];
        if (wrongOwner is null)
            File.Delete(line);
        else
            File.WriteAllText(line, wrongOwner, Encoding.UTF8);

        Assert.Throws<InvalidDataException>(() => T01MenuLiveLocks.HoldFromDirectory(root.Path));
        OpenExclusive(root.Files[0]);
        OpenExclusive(root.Files[1]);
        Assert.Equal(wrongOwner is not null, File.Exists(line));
    }

    /// <summary>試開既存檔案，不覆寫也不刪除。返回前關閉檢查把手。</summary>
    private static void OpenExclusive(string path)
    {
        using var handle = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    /// <summary>本案專用合成鎖目錄，僅有核定三種資源檔，無共用測試資料。</summary>
    private sealed class LockDirectory : IDisposable
    {
        /// <summary>建立合成鎖，內容只包含固定範例日期與工單標記。</summary>
        internal LockDirectory()
        {
            Path = Directory.CreateTempSubdirectory("gs2-t01-locks-").FullName;
            Files = ["test-env-d365.lock", "test-env-sql.lock", "test-env-line.lock"];
            for (var index = 0; index < Files.Length; index++)
            {
                Files[index] = System.IO.Path.Combine(Path, Files[index]);
                File.WriteAllText(Files[index], "lane=B wp=G1-4 start=2026-12-05 02:10 purpose=LiveGS2\r\n");
            }
        }

        /// <summary>此案例的輸入資料夾，與機器鎖路徑隔離。</summary>
        internal string Path { get; }
        /// <summary>三種合成鎖的完整檔名，供檢查有無檔案把手殘留。</summary>
        internal string[] Files { get; }
        /// <summary>測試工作排空後只清理本案專用目錄。</summary>
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
