/*
檔案整體說明
目的與定位：以線 A 專用暫存目錄驗證共用入口的 D365 協作鎖，不連線也不操作 ProgramData。
主要流程：模擬啟動器寫入單次識別，注入錯線、錯包、空識別與非法日期，驗證拒絕後仍可獨占開啟。
使用邊界與維護：測試持有臨時目錄，案例只借用讀取把手，必須先釋放才由模擬啟動器清理。
*/
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;

/// <summary>保護安全入口與案例間的鎖檔格式，避免跨線借用或案例刪除啟動器的鎖。</summary>
public sealed class G1ApplicationLiveLockTests
{
    /// <summary>帳務案例可由整包或自身子包篩選。異子包、缺入口標記及前綴相同皆須拒絕。</summary>
    [Theory]
    [InlineData("G4-1", true)]
    [InlineData("G4-1-D5", true)]
    [InlineData("G4-1-Race", false)]
    [InlineData("G4-1-D50", false)]
    [InlineData(null, false)]
    public void WorkPackageMatchesOnlyDeclaredTraits(string? selected, bool allowed)
    {
        if (allowed)
            Assert.Equal(selected, G1ApplicationLiveLock.ResolvePackage(selected, "G4-1", "G4-1-D5"));
        else
            Assert.Throws<InvalidDataException>(() => G1ApplicationLiveLock.ResolvePackage(selected, "G4-1", "G4-1-D5"));
    }

    /// <summary>有效鎖在借用期間排斥寫入，釋放時保留原始內容供入口核對身分。</summary>
    [Fact]
    public void OwnerRetainsFileUntilCleanup()
    {
        WithLock("lane=A wp=G2-5 start=2026-12-14 08:00 purpose=LiveGS2-" + Guid.NewGuid().ToString("N"), path =>
        {
            using var lease = G1ApplicationLiveLock.Borrow(path, "G2-5", true);
            Assert.Throws<IOException>(() => { using var writer = File.OpenWrite(path); });
        });
    }

    /// <summary>異線、異包、舊用途或無效識別均不可當成本輪憑據，拒絕也須釋放把手。</summary>
    [Theory]
    [InlineData("B", "G2-5", "12", "LiveGS2-123456789abcdef0123456789abcdef0")]
    [InlineData("A", "G2-6", "12", "LiveGS2-123456789abcdef0123456789abcdef0")]
    [InlineData("A", "G2-5", "13", "LiveGS2-123456789abcdef0123456789abcdef0")]
    [InlineData("A", "G2-5", "12", "LiveGS2")]
    [InlineData("A", "G2-5", "12", "LiveGS2-00000000000000000000000000000000")]
    [InlineData("A", "G2-5", "12", "LiveGS2-invalid")]
    public void RejectsForeignOwner(string lane, string package, string month, string purpose) =>
        WithLock($"lane={lane} wp={package} start=2026-{month}-14 08:00 purpose={purpose}", path =>
            Assert.Throws<InvalidDataException>(() => G1ApplicationLiveLock.Borrow(path, "G2-5", true)));

    /// <summary>每案建立隔離檔案，在成功與拒絕後都檢查內容未改、無殘留把手，再清除唯一暫存目錄。</summary>
    private static void WithLock(string contents, Action<string> check)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "test-env-d365.lock");
            File.WriteAllText(path, contents);
            check(path);
            Assert.Equal(contents, File.ReadAllText(path));
            using var exclusive = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        finally { directory.Delete(true); }
    }
}
