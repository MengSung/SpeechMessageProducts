/*
檔案整體說明
目的與定位：G5-4 就緒來源白名單的定向離線檢查，確認直接位址是唯一核對依據。
主要功能與流程：合成部署配置涵蓋本機維運探測、IPv4 映射 IPv6、異來源、空位址、無設定及錯誤清單。
使用邊界與維護：測試只使用記憶體組態及標準文件範例 IP，沒有請求、Socket、租約、監控外發或長存狀態。
單測確認拒絕組態與比較契約，實際 IIS peer、代理路徑、Retry-After 與外部監控由該站的彩排才驗收。
*/
using System.Net;
using Microsoft.Extensions.Configuration;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Health;

/// <summary>保護核定直接來源及失效預設，所有位址皆為測試純值。</summary>
public sealed class ReadySourcePolicyTests
{
    /// <summary>已核定原位址及其等價映射通過。未設定、未列入、不同 host 與空值拒絕。</summary>
    [Fact]
    public void Ready_OnlyApprovedSources()
    {
        var policy = Configure("127.0.0.1", "::1", "192.0.2.8");
        Assert.True(policy.Allows(IPAddress.Loopback));
        Assert.True(policy.Allows(IPAddress.IPv6Loopback));
        Assert.True(policy.Allows(IPAddress.Parse("::ffff:192.0.2.8")));
        Assert.False(policy.Allows(IPAddress.Parse("127.0.0.2")));
        Assert.False(policy.Allows(IPAddress.Parse("192.0.2.80")));
        Assert.False(policy.Allows(null));
        Assert.False(Configure().Allows(IPAddress.Loopback));
    }

    /// <summary>不接受通配、網段、名稱、替代表記及映射後的重複配置。</summary>
    [Theory]
    [InlineData("")]
    [InlineData("0.0.0.0")]
    [InlineData("::")]
    [InlineData("::ffff:0.0.0.0")]
    [InlineData("127.1")]
    [InlineData("localhost")]
    [InlineData("127.0.0.0/8")]
    [InlineData("fe80::5%10")]
    [InlineData("::ffff:127.0.0.1")]
    public void Ready_InvalidConfiguredAddressFailsStartup(string address)
    {
        Assert.Throws<InvalidOperationException>(() => Configure("127.0.0.1", address));
    }

    /// <summary>只使用本次有限的測試純值，轉成部署相同的階層設定鍵。</summary>
    private static ReadySourcePolicy Configure(params string[] addresses)
    {
        var data = addresses.Select((address, index) =>
            new KeyValuePair<string, string?>($"ReadyMonitoring:AllowedSources:{index}", address));
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(data).Build();
        return new ReadySourcePolicy(configuration);
    }
}
