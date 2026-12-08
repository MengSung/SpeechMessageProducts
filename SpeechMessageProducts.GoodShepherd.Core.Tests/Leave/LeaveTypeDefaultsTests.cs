/*
 * 檔案整體說明
 * 目的與定位：驗證 G3-4 的版本化假別清冊，以及線 C 提供的 GS-D8 暫定範本。
 * 主要功能與流程：用合成 JSON 注入同代碼不同版次及精確重複鍵，並讀取正式內嵌資源，
 * 確認只適用新_isemployee 為是的同工、明確維持暫定，且教會確認前沒有生效法定數值。
 * 使用邊界與維護：正式清冊只標記範本與待教會確認狀態，不能由此推定已核定的法律數值。
 * 測試以本機純值驗證，JSON owner 在解析後立即 Dispose，不開啟連線、測試 Host 或 SDK。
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

    /// <summary>目前由線 C 提供的內嵌清冊須保留 GS-D8 限定對象與暫定狀態，不得假稱已生效。</summary>
    [Fact]
    public void LeaveSeed_EmbeddedGsD8TemplateRemainsProvisionalUntilChurchConfirmation()
    {
        Assert.True(LeaveTypeDefaults.HasEmbeddedSource);
        using var stream = typeof(LeaveTypeDefaults).Assembly.GetManifestResourceStream(
            "SpeechMessageProducts.GoodShepherd.Core.Leave.leave-types.json")
            ?? throw new InvalidOperationException("The GS-D8 provisional template resource is missing.");
        using var source = new MemoryStream();
        stream.CopyTo(source);
        var rows = LeaveTypeDefaults.Parse(source.ToArray());
        Assert.Equal(6, rows.Count);
        Assert.All(rows, row =>
        {
            using var rules = System.Text.Json.JsonDocument.Parse(row.RulesJson);
            var root = rules.RootElement;
            Assert.Equal("provisional", root.GetProperty("status").GetString());
            Assert.True(root.GetProperty("employeeOnly").GetBoolean());
            Assert.Equal("new_isemployee", root.GetProperty("eligibilityField").GetString());
            Assert.True(root.GetProperty("eligibilityValue").GetBoolean());
            Assert.True(root.GetProperty("churchConfirmationRequired").GetBoolean());
            Assert.Equal("pending-church-confirmation", root.GetProperty("entitlementValues").GetString());
        });
    }

    /// <summary>組出單測隔離的來源與原列，不持有任何正式政策資料。</summary>
    private static byte[] Catalog(params string[] rows) => Encoding.UTF8.GetBytes(
        "{\"schemaVersion\":1,\"source\":{\"document\":\"fixture\"},\"rows\":[" + string.Join(",", rows) + "]}");
}
