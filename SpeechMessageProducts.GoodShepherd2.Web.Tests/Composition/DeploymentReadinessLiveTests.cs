/*
 * 檔案整體說明
 * 目的與定位：01A G1-0a 具名部署驗收入口。由部署回執先證明當輪版本，本測試核對固定測試站就緒及 LIFF 首頁。
 * 主要流程：借用線 A 本輪 D365 測試鎖，經 HTTPS 先查就緒端點，再查 LIFF 首頁。只允許原站台直接回 200。
 * 使用邊界與維護：固定指向 GoodShepherd2Test 的 HTTPS 對外入口，保留 TLS 憑證驗證，禁止轉址和 Cookie。
 * 不接收呼叫端網址、使用者資料或憑證。可用性回應只證明該站台就緒，不取代部署 SHA 或 D365 回執。
 * 資源與驗證：案例擁有短效 client 與回應，限制總期限及緩衝，按順序完成並釋放；不重試或啟動背景工作。
 * 實機測試獨立標記，離線測試只可驗建置及探索。當部署證據已存在可沿用原回執。
 */
using System.Net;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Composition;

/// <summary>保護好牧人 2.0 測試站台部署後的固定健康與 LIFF 首頁實機契約。</summary>
[Trait("Category", "LiveGS2")]
[Trait("WP", "G1-0a")]
public sealed class DeploymentReadinessLiveTests
{
    /// <summary>只接受線 A 同輪部署的資源鎖及固定測試站點。轉址、TLS 或未就緒故障由 HTTP 或狀態檢查拒絕。</summary>
    [Fact]
    public async Task Deploy_Skeleton_ReadyOk()
    {
        string common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        using var deploymentLock = G1ApplicationLiveLock.Open(
            Path.Combine(common, "SpeechMessage", "locks", "test-env-d365.lock"), "G1-0a");
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            BaseAddress = new Uri("https://gs2-test.speechmessage.com.tw/"),
            Timeout = TimeSpan.FromSeconds(10),
            MaxResponseContentBufferSize = 64 * 1024
        };
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using (var readiness = await client.GetAsync("health/ready", deadline.Token))
            Assert.Equal(HttpStatusCode.OK, readiness.StatusCode);

        using var home = await client.GetAsync("liff/", deadline.Token);
        Assert.Equal(HttpStatusCode.OK, home.StatusCode);
        Assert.Equal("text/html", home.Content.Headers.ContentType?.MediaType);
    }
}
