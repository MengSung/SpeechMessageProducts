/*
檔案整體說明
目的與定位：G4-5 Host 組合及財政部正式端點拒絕的離線驗收。
主要功能與流程：以合成記憶體設定呼叫真正組合方法，逐一注入正式端點的等價 DNS、非 TLS、
URL 帶入本機識別、缺 E0 與無權威擁有者，核對啟動拒絕及停用時沒有服務註冊。
使用邊界與維護：每案獨立 Web builder，清除外部設定載入；不 Build/Start，不連 D365、SQL 或財政部，
不讀使用者秘密，沒有常駐資源。證據限定組合根，不代表任何實機開立或 E0 回執。
*/
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using SpeechMessageProducts.GoodShepherd.Core.InvoiceBridge;
using SpeechMessageProducts.GoodShepherd2.Web.Invoice;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Invoice;

/// <summary>確認正式平台在功能停用時亦不接受，缺測試授權時禁止啟用開立接點。</summary>
public sealed class InvoiceHostingTests
{
    /// <summary>兩個正式主機與 TLS、URL 認證及代理式位置異常均在建立服務前拒絕。</summary>
    [Theory]
    [InlineData("https://www-vc.einvoice.nat.gov.tw")]
    [InlineData("https://EINVOICE.NAT.GOV.TW./")]
    [InlineData("http://test-issuer.invalid/")]
    [InlineData("https://caller@test-issuer.invalid/")]
    [InlineData("https://test-issuer.invalid:9443/")]
    [InlineData("https://test-issuer.invalid/?mode=live")]
    public void Invoice_ProductionEndpoint_Refused(string endpoint)
    {
        var builder = Builder(new Dictionary<string, string?>
        {
            ["Invoicing:GoodShepherd2:Enabled"] = "false",
            ["Invoicing:GoodShepherd2:TestEndpoint"] = endpoint
        });
        Assert.Throws<InvalidOperationException>(() => InvoiceHosting.Add(builder));
        Assert.DoesNotContain(builder.Services, item => item.ServiceType == typeof(InvoiceIssueHandler));
    }

    /// <summary>核定文檔的 E0 與字軌守門不能缺省，跳過空權威服務也不能新開意圖。</summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Invoice_CannotEnableWithoutAllTestOwners(bool e0, bool testNumberRangesOnly)
    {
        var builder = Builder(new Dictionary<string, string?>
        {
            ["Invoicing:GoodShepherd2:Enabled"] = "true",
            ["Invoicing:GoodShepherd2:TestEndpoint"] = "https://test-issuer.invalid/",
            ["Invoicing:GoodShepherd2:E0Verified"] = e0.ToString(),
            ["Invoicing:GoodShepherd2:TestNumberRangesOnly"] = testNumberRangesOnly.ToString()
        });
        Assert.Throws<InvalidOperationException>(() => InvoiceHosting.Add(builder));
        Assert.DoesNotContain(builder.Services, item => item.ServiceType == typeof(InvoiceIssueHandler));
    }

    /// <summary>未啟用的普通測試 Host 沒有會消耗原付款意圖的發票橋。</summary>
    [Fact]
    public void Invoice_DisabledDoesNotCreateInvoiceHandler()
    {
        var builder = Builder([]);
        InvoiceHosting.Add(builder);
        Assert.DoesNotContain(builder.Services, item => item.ServiceType == typeof(InvoiceIssueHandler));
    }

    /// <summary>每案擁有無外部設定的 builder，沒有啟動實際主機或裝載秘密。</summary>
    private static WebApplicationBuilder Builder(Dictionary<string, string?> settings)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(settings);
        return builder;
    }
}
