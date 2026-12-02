/*
 * 檔案整體說明
 * 目的與定位：驗證營業人應用 API 1.8 的離線簽名、時間欄位、關聯與代碼分類契約。
 * 主要功能與流程：以 Python 獨立產生的合成向量比對 Base64，注入固定 UTC 時刻檢查時間邊界，
 * 並逐碼傳入合成 JSON，比對成功、明確不存在、輸入錯誤、設定錯誤與未知結果。
 * 使用邊界與維護：解析所需資料由個別測試建立，沒有跨測試快取。故障注入包括重複欄位及錯誤關聯；
 * 任一異常須保守回未知。本檔不建立連線、計時器或背景工作，僅保留該次測試的短生命值。
 */
using System.Text;
using Xunit;

namespace SpeechMessage.Invoicing.MofGateway.PlatformApi;

/// <summary>固定離線請求與回覆的相容行為，案例不需要財政部平台或任何實機設定。</summary>
public sealed class PlatformApiProtocolTests
{
    private const string SyntheticKey = "synthetic-offline-key";

    /// <summary>以獨立向量驗證 ASCII 排序、大寫 TxID 優先、表單原值與 SHA-256 輸出。</summary>
    [Fact]
    public void Signature_SortedAsciiHmacSha256Base64()
    {
        KeyValuePair<string, string>[] fields =
        [
            new("ban", "00000000"),
            new("version", "1.0"),
            new("TxID", "TEST%+"),
            new("action", "qryRecvRout"),
            new("appId", "synthetic-app"),
            new("timeStamp", "1796180460"),
            new("serial", "0000000001"),
        ];

        Assert.Equal("nBpmB6AeFtsnUoRzSulS2zOKU423iTLsnpHIBAdiFG8=", PlatformApiProtocol.Sign(fields, SyntheticKey));
    }

    /// <summary>固定非 UTC 時區的同一時刻，用 Unix 秒驗證最小值、預設值與最大值。</summary>
    [Theory]
    [InlineData(10, "1796180410")]
    [InlineData(60, "1796180460")]
    [InlineData(180, "1796180580")]
    public void Timestamp_Within10To180Seconds(int offset, string expected)
    {
        var time = DateTimeOffset.FromUnixTimeSeconds(1796180400).ToOffset(TimeSpan.FromHours(8));
        Assert.Equal(expected, PlatformApiProtocol.Timestamp(time, offset));
    }

    /// <summary>只有符合單一回覆形狀及關聯的成功狀態可得存在結論；其餘依規格碼分類。</summary>
    [Theory]
    [InlineData("200", "Y", PlatformQueryStatus.Positive)]
    [InlineData("200", "N", PlatformQueryStatus.Negative)]
    [InlineData("200", "?", PlatformQueryStatus.Unknown)]
    [InlineData("500", "N", PlatformQueryStatus.Unknown)]
    [InlineData("611", "N", PlatformQueryStatus.InvalidInput)]
    [InlineData("900", "N", PlatformQueryStatus.Unknown)]
    [InlineData("903", "N", PlatformQueryStatus.InvalidInput)]
    [InlineData("951", "N", PlatformQueryStatus.Unknown)]
    [InlineData("997", "N", PlatformQueryStatus.ConfigurationError)]
    [InlineData("998", "N", PlatformQueryStatus.ConfigurationError)]
    [InlineData("999", "N", PlatformQueryStatus.Unknown)]
    [InlineData("600", "N", PlatformQueryStatus.Unknown)]
    public void ResponseCodes_MappedPerSpec(string code, string exists, PlatformQueryStatus expected)
    {
        var json = $$"""{"v":"1.0","code":"{{code}}","msg":"合成回覆","isExist":"{{exists}}","TxID":"test"}""";
        var result = PlatformApiProtocol.Parse(
            Encoding.UTF8.GetBytes(json), PlatformApiAction.MobileBarcode, "test", SyntheticKey);

        Assert.Equal(expected, result.Status);
    }

    /// <summary>注入錯配、重複或缺失欄位，尤其不得把其中的存在否定誤曝給買受人流程。</summary>
    [Theory]
    [InlineData("""{"v":"1.0","code":"200","msg":"test","isExist":"N","TxID":"other"}""")]
    [InlineData("""{"v":"1.0","code":"200","msg":"test","isExist":"N"}""")]
    [InlineData("""{"v":"1.0","code":200,"msg":"test","isExist":"N","TxID":"test"}""")]
    [InlineData("""{"v":"1.1","code":"200","msg":"test","isExist":"N","TxID":"test"}""")]
    public void ResponseShape_UncertainCorrelation_ReturnsUnknown(string json)
    {
        var result = PlatformApiProtocol.Parse(
            Encoding.UTF8.GetBytes(json), PlatformApiAction.Donation, "test", SyntheticKey);

        Assert.Equal(PlatformQueryStatus.Unknown, result.Status);
    }
}
