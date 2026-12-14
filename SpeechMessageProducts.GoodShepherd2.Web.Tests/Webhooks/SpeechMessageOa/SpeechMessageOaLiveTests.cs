/*
 * 檔案整體說明
D365 協作鎖由安全入口建立及回收，本案例僅唯讀借用線 A 當包的把手。
 * 目的與定位：以 LINE 官方測試指令驗收 G1-1 音訊科技測試 OA 的 Webhook。
 * 主要流程：借用線 A 的測試環境鎖，從核定的 User Secrets 讀取 T00 設定。共用探測先查測試站與 LINE 權杖歸屬，再驗固定網址。
 * 使用邊界與維護：T00 必須是使用者交接的測試頻道，拒絕已知教會頻道。僅向固定測試站及 LINE 官方 API 發送請求。
 * 資源與驗證：持鎖至回應已讀回、傳輸與組態已處置。測試輸出僅記最終證據雜湊；有界等待且不對未知 PUT 重送。
 */
using Microsoft.Extensions.Configuration;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Webhooks.SpeechMessageOa;

/// <summary>明確選取 G1-1 且持鎖才使用真正 T00 測試頻道。</summary>
[Trait("Category", "LiveGS2")]
[Trait("WP", "G1-1")]
public sealed class SpeechMessageOaLiveTests(ITestOutputHelper output)
{
    /// <summary>核對交接頻道並執行 LINE Test Endpoint，確認 LINE 讀回與測試站回應一致。</summary>
    [Fact]
    public async Task SpeechMessageOaWebhook_EndpointVerify()
    {
        string common = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        string locks = Path.Combine(common, "locks");
        using var d365Lock = G1ApplicationLiveLock.OpenD365("G1-1");
        using var lineLock = G1ApplicationLiveLock.Open(Path.Combine(locks, "test-env-line.lock"));
        var handoff = new ConfigurationBuilder().AddUserSecrets("SpeechMessage.ThreeProducts.Handoff", reloadOnChange: false).Build();
        using var configurationOwner = (IDisposable)handoff;
        string? channel = handoff["ThreeProducts:Line:T00:ChannelId"];
        if (string.IsNullOrWhiteSpace(channel) ||
            channel == handoff["ThreeProducts:Line:T01:ChannelId"] ||
            channel == handoff["ThreeProducts:Line:T02:ChannelId"] ||
            string.IsNullOrWhiteSpace(handoff["ThreeProducts:Line:T00:ChannelSecret"]))
            throw new InvalidOperationException("G1-1 T00 test handoff is incomplete or overlaps a church channel.");

        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = TimeSpan.FromSeconds(10),
            MaxResponseContentBufferSize = 64 * 1024
        };
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        string evidence = Path.Combine(common, "evidence", "gs2", "G1-1", "T00-webhook");
        string hash = await T01WebhookProbe.RunSpeechMessageOaAsync(client, channel,
            handoff["ThreeProducts:Line:T00:ChannelAccessToken"], evidence,
            static ct => Task.Delay(TimeSpan.FromSeconds(4), ct), deadline.Token);
        output.WriteLine("G1-1 SpeechMessage T00 webhook verified. Final SHA-256: " + hash);
    }
}
