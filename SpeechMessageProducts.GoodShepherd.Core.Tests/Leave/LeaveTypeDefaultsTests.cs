/*
 * 檔案整體說明
 * 目的與定位：驗證 G3-4 的版本化假別清冊在正式教會啟用前已完整確認。
 * 主要功能與流程：用合成 JSON 注入同代碼不同版次及精確重複鍵，
 * 區分可以並存的法規版本與不得靜默覆蓋的相同來源列。
 * 使用邊界與維護：合成資料沒有法定時數或權威假別，與版本控制內的線 C
 * 資源分離。測試以本機純值驗證，JSON owner 在解析後立即 Dispose，
 * 不開啟任何連線、測試 Host 或 SDK。
 */
using System.IO;
using System.Text;
using SpeechMessageProducts.GoodShepherd.Core.Leave;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Leave;

/// <summary>只測線 A 接收核定清冊的有界格式與唯一身份，實際線 C 清冊另驗。</summary>
public sealed class LeaveTypeDefaultsTests
{
    private const string First = """{"code":"fixture","name":"合成名稱","version":1,"effectiveFrom":"2027-02-01","rules":{"minuteUnit":60}}""";
    private const string Second = """{"code":"fixture","name":"同一名稱","version":2,"effectiveFrom":"2027-03-01","rules":{"minuteUnit":60}}""";

    /// <summary>同教會同代碼不同權威版次皆保留，不以名稱或代碼隱藏個別版本。</summary>
    [Fact]
    public void LeaveSeed_PreservesDifferentVersions()
    {
        var rows = LeaveTypeDefaults.Parse(Catalog(First, Second));
        Assert.Equal(2, rows.Count);
        Assert.Equal(1, rows[0].Version);
        Assert.Equal(2, rows[1].Version);
    }

    /// <summary>精確重複原鍵時拒絕整組，沒有可交給交易的部分清冊。</summary>
    [Fact]
    public void LeaveSeed_DuplicateStableKeyFailsClosed() =>
        Assert.Throws<InvalidDataException>(() => LeaveTypeDefaults.Parse(Catalog(First, First)));

    /// <summary>缺清冊或過大時先拒絕，無法產生空預設覆蓋已核定內容。</summary>
    [Fact]
    public void LeaveSeed_BoundedSourceRequired()
    {
        Assert.Throws<InvalidDataException>(() => LeaveTypeDefaults.Parse(Catalog()));
        Assert.Throws<InvalidDataException>(() => LeaveTypeDefaults.Parse(new byte[65_537]));
    }

    /// <summary>未收到線 C 核定清冊時，產品組件不能誤選擇一份本機假資料開始啟用。</summary>
    [Fact]
    public void LeaveSeed_MissingAuthoritativeFileHasNoEmbeddedCandidate()
    {
        Assert.False(LeaveTypeDefaults.HasEmbeddedSource);
    }

    /// <summary>組出單測隔離的來源與原列，不持有任何正式政策資料。</summary>
    private static byte[] Catalog(params string[] rows) => Encoding.UTF8.GetBytes(
        "{\"schemaVersion\":1,\"source\":{\"document\":\"fixture\"},\"rows\":[" + string.Join(",", rows) + "]}");
}
