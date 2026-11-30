/*
檔案整體說明
目的與定位：F2 測試環境專屬的公開就緒及 LINE T01 Webhook 設定／測試入口，與一般離線回歸以 Live3P、WP=F2 分開。
主要功能與流程：以固定測試站與官方 LINE API 取得就緒、核對 T01 權杖歸屬、保存寫前基準，依核定狀態設定或測試 Webhook 並讀回。T01 交接只從指定 User Secrets 讀取；不改用產品 Channel。
使用邊界與維護：變更前必須持有屬於線 B／F2 的 D365、LINE 資源鎖；本案以唯讀 handle 持有至本輪結束，外部 owner 反序釋放。本案擁有自己的有界 HttpClient、設定快照及兩分鐘取消期限，無 Cookie、無轉址、無推播，不保存秘密。只回傳固定訊息與收據指紋。無 Live3P 結果時不得寫成實機已驗。
*/
using System.Net;
using System.Globalization;
using System.Text;
using Microsoft.Extensions.Configuration;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests;

/// <summary>僅供已準備且持鎖的 F2 測試環境使用；不以跳過、替身或零案例冒稱實機成功。</summary>
[Trait("Category", "Live3P")]
[Trait("WP", "F2")]
public sealed class LiveSmokeTests(ITestOutputHelper output)
{
    /// <summary>固定測試站必須以有效 TLS 回傳存活及真實 D365 ready；不跟隨轉址或略過憑證。</summary>
    [Fact]
    public async Task Live_TestSite_LiveAndReadyReturn200()
    {
        using var client = Client();
        foreach (var path in new[] { "health/live", "health/ready" })
        {
            using var response = await client.GetAsync(new Uri("https://gs2-test.speechmessage.com.tw/" + path));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }

    /// <summary>以固定鎖、User Secrets 和一次性 client 執行 T01；保留證據並在所有出口釋放本輪借用的 handle。</summary>
    [Fact]
    public async Task Live_T01_SetWebhookAndTest_Succeeds()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        var locks = Path.Combine(root, "locks");
        try
        {
            var legacy = Path.Combine(locks, "test-env.lock");
            T01WebhookProbe.RequireOrdinaryPath(legacy);
            if (File.Exists(legacy) || Directory.Exists(legacy))
                throw new InvalidDataException();

            using var d365 = OpenOwnedLock(locks, "test-env-d365.lock");
            using var line = OpenOwnedLock(locks, "test-env-line.lock");
            var configuration = new ConfigurationBuilder()
                .AddUserSecrets("SpeechMessage.ThreeProducts.Handoff", reloadOnChange: false).Build();
            using var owner = (IDisposable)configuration;
            if (string.IsNullOrWhiteSpace(configuration["ThreeProducts:Line:T01:ChannelSecret"]))
                throw new InvalidDataException();

            using var client = Client();
            using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var evidence = Path.Combine(root, "evidence", "F2-T01-webhook");
            var hash = await T01WebhookProbe.RunAsync(client, configuration["ThreeProducts:Line:T01:ChannelId"],
                configuration["ThreeProducts:Line:T01:ChannelAccessToken"], evidence,
                static ct => Task.Delay(TimeSpan.FromSeconds(4), ct), deadline.Token);
            output.WriteLine("F2 T01 webhook verified. Final SHA-256: " + hash);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or FormatException)
        {
            throw new InvalidOperationException("F2 T01 lock or handoff was rejected (" + exception.GetType().Name + ").");
        }
    }

    /// <summary>
    /// 檢查固定資源鎖的擁有線、工作包及 ISO 時間。開啟唯讀 share，避免自己的持鎖程序執行期間鎖被替換。
    /// 呼叫端由 D365 至 LINE 開啟並倒序 Dispose；本案例不建立或移除鎖。
    /// </summary>
    private static FileStream OpenOwnedLock(string locks, string name)
    {
        var path = Path.Combine(locks, name);
        T01WebhookProbe.RequireOrdinaryPath(path);
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (stream.Length is < 1 or > 1024)
                throw new InvalidDataException();
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true), false, 1024, leaveOpen: true);
            var parts = reader.ReadToEnd().TrimStart('\uFEFF').Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 3 || parts[0] != "lane=B" || parts[1] != "wp=F2" ||
                !parts[2].StartsWith("start=", StringComparison.Ordinal) ||
                !DateTimeOffset.TryParseExact(parts[2][6..], "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                throw new InvalidDataException();
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>每案建立無使用者狀態的唯一傳輸 owner，限制整個回應緩衝與操作時間；呼叫端 using 釋放。</summary>
    /// <returns>不含部署 token 的短生命週期 client，Authorization 只能放單次 request。</returns>
    private static HttpClient Client() => new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false
    })
    {
        Timeout = TimeSpan.FromSeconds(10),
        MaxResponseContentBufferSize = 64 * 1024
    };
}
