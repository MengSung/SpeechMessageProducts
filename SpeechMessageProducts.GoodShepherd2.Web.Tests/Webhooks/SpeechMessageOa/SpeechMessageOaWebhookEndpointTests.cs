/*
檔案整體說明
目的與定位：驗證 G1-1 音訊科技 OA 固定 Webhook 路由透過正式 GoodShepherd2 Program 管線運作，並在 T00 組態缺少時 fail closed。
主要功能與流程：每案以 GoodShepherd2TestHost 建立獨立 Kestrel、合成組態與真實 Program.BuildApplication 管線，向 /webhook/speechmessage 發送 HTTP，確認固定路由方法與缺少設定時的回應。
故障注入與決定性斷言：Host 不提供任何 T00 Channel ID／Secret／Token，POST 必須回 503、非 POST 必須回 405；錯誤 HMAC 回 401 且不得進入 deduplicator 或 bounded queue；有效 HMAC follow 重送兩次只提交一次 claim 並指派一次 A0。
資源與隔離：每個案例獨立擁有 IAsyncLifetime Host、loopback Kestrel port、HttpClient、合成 LIFF verifier 與 A/B 教會資料；測試借用正式 bounded queue，等待保留槽、worker 與 scope 回零後由 Host Stop／Dispose 負責 drain。測試不載入 User Secrets、不讀機器環境、不連 LINE、D365、SQL 或正式環境；結果僅是離線 HTTP 證據。
*/
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Collections.Generic;
using LineMessagingProcessor.AspNetCore.Webhooks;
using LineMessagingProcessor.AspNetCore.Webhooks.Queue;
using LineMessagingProcessor.RichMenus;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Webhooks.SpeechMessageOa;

/// <summary>保護 SpeechMessageOa Webhook 固定入口、fail-closed 組態及不觸及租約的離線 HTTP 契約。</summary>
public sealed class SpeechMessageOaWebhookEndpointTests
{
    /// <summary>缺少 U1 時固定端點回 503，不將文字路徑交給 F3 Channel resolver。</summary>
    [Fact]
    public async Task Post_UnconfiguredSpeechMessageOaChannel_Returns503WithoutExternalLease()
    {
        await using var host = new GoodShepherd2TestHost();
        await host.InitializeAsync();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/webhook/speechmessage")
        {
            Content = new StringContent("{\"events\":[]}")
        };

        using var response = await host.SendAsync(request);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(0, host.LeaseAcquires);
        Assert.Equal(0, host.ActiveLeases);
        Assert.Equal(0, host.PushCalls);
    }

    /// <summary>固定 webhook 只接受 POST，其他方法回 405 與 Allow 標頭且不讀取任何外部服務。</summary>
    [Fact]
    public async Task Get_SpeechMessageOaWebhook_ReturnsMethodNotAllowed()
    {
        await using var host = new GoodShepherd2TestHost();
        await host.InitializeAsync();

        using var response = await host.GetAsync("/webhook/speechmessage", bearer: false);

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        Assert.Equal(0, host.LeaseAcquires);
        Assert.Equal(0, host.ActiveLeases);
    }

    /// <summary>固定 T00 設定存在時仍必須以共用 verifier 驗原始本文；錯誤 HMAC 在 dedup／queue 前回 401。</summary>
    [Fact]
    public async Task SpeechMessageOaWebhook_BadSignature_Rejected()
    {
        const string channelId = "2012805999";
        var deduplicator = new Mock<IWebhookEventDeduplicator>(MockBehavior.Strict);
        var queue = new Mock<IWebhookEventQueue>(MockBehavior.Strict);
        await using var host = new GoodShepherd2TestHost(services =>
        {
            services.AddSingleton<IWebhookEventDeduplicator>(deduplicator.Object);
            services.AddSingleton<IWebhookEventQueue>(queue.Object);
        }, new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["ThreeProducts:Line:T00:ChannelId"] = channelId,
            ["ThreeProducts:Line:T00:ChannelSecret"] = "synthetic-t00-channel-secret",
            ["ThreeProducts:Line:T00:ChannelAccessToken"] = "synthetic-t00-access-token"
        });
        await host.InitializeAsync();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/webhook/speechmessage")
        {
            Content = new StringContent("{\"events\":[]}")
        };
        request.Headers.TryAddWithoutValidation("X-Line-Signature", new string('A', 44));

        using var response = await host.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        deduplicator.VerifyNoOtherCalls();
        queue.VerifyNoOtherCalls();
        Assert.Equal(0, host.LeaseAcquires);
    }

    /// <summary>有效 T00 原始本文先通過共用 HMAC 與 deduplicator，再由 queue scope 將 follow 交給 A0 workflow。</summary>
    [Fact]
    public async Task SpeechMessageOaWebhook_Replay_ProcessedOnce()
    {
        const string channelId = "2012805999";
        const string secret = "synthetic-t00-channel-secret";
        const string userId = "U0123456789ABCDEF0123456789ABCDEF";
        var assignmentCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var assignment = new Mock<ILineRichMenuAssignmentWorkflow>(MockBehavior.Strict);
        assignment.Setup(workflow => workflow.AssignOrThrowAsync(userId, "A0", It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                assignmentCompleted.TrySetResult();
                return Task.CompletedTask;
            });
        var registration = new Registration();
        var registrationCalls = 0;
        var deduplicator = new Mock<IWebhookEventDeduplicator>(MockBehavior.Strict);
        deduplicator.Setup(service => service.TryRegisterAsync(It.IsAny<WebhookEnvelope>(), It.IsAny<CancellationToken>()))
            .Returns((WebhookEnvelope _, CancellationToken _) => Interlocked.Increment(ref registrationCalls) == 1
                ? ValueTask.FromResult<IWebhookEventRegistration?>(registration)
                : ValueTask.FromResult<IWebhookEventRegistration?>(null));

        await using var host = new GoodShepherd2TestHost(services =>
        {
            services.AddSingleton(assignment.Object);
            services.AddSingleton<IWebhookEventDeduplicator>(deduplicator.Object);
        }, new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["ThreeProducts:Line:T00:ChannelId"] = channelId,
            ["ThreeProducts:Line:T00:ChannelSecret"] = secret,
            ["ThreeProducts:Line:T00:ChannelAccessToken"] = "synthetic-t00-access-token"
        });
        await host.InitializeAsync();

        var catalog = host.Services.GetRequiredService<ILineRichMenuCatalog>();
        var definitions = await catalog.GetDefinitionsAsync();
        var a0 = Assert.Single(definitions, menu => menu.IsDefault);
        Assert.Contains(definitions, menu => menu.MenuKey == "3a" && !menu.IsDefault);
        Assert.Equal("A0", a0.MenuKey);
        Assert.True(a0.IsDefault);

        using var request = SignedFollowRequest(channelId, secret, userId);
        using var response = await host.SendAsync(request);
        using var replay = SignedFollowRequest(channelId, secret, userId);
        using var replayResponse = await host.SendAsync(replay);
        await assignmentCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var boundedQueue = Assert.IsType<BoundedWebhookEventQueue>(host.Queue);
        await WaitForQueueIdleAsync(boundedQueue);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, replayResponse.StatusCode);
        Assert.Equal(1, registration.CommitCalls);
        Assert.Equal(1, registration.DisposeCalls);
        assignment.Verify(workflow => workflow.AssignOrThrowAsync(userId, "A0", It.IsAny<CancellationToken>()), Times.Once);
        deduplicator.Verify(service => service.TryRegisterAsync(
            It.Is<WebhookEnvelope>(envelope => envelope.ChannelId == channelId && envelope.Event.GetProperty("type").GetString() == "follow"),
            It.IsAny<CancellationToken>()), Times.Exactly(2));
        Assert.Equal(0, host.LeaseAcquires);
        Assert.Equal(0, host.PushCalls);
        Assert.Equal(0, host.Meters.GetSnapshot().WebhookQueueDepth);
        await host.DisposeAsync();
        Assert.True(host.HostStopped);
        Assert.True(host.PortReleased);
        Assert.Equal(0, boundedQueue.GetSnapshot().Workers);
    }

    /// <summary>兩個事件範圍借用不同狀態容器，避免 T00 個人指派在 Host 中累積申請人資料。</summary>
    [Fact]
    public async Task Resources_SpeechMessageOaMenuState_ReturnToBaseline()
    {
        await using var host = new GoodShepherd2TestHost(null, new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["ThreeProducts:Line:T00:ChannelId"] = "2012805999",
            ["ThreeProducts:Line:T00:ChannelSecret"] = "synthetic-t00-channel-secret",
            ["ThreeProducts:Line:T00:ChannelAccessToken"] = "synthetic-t00-access-token"
        });
        await host.InitializeAsync();
        using var first = host.Services.CreateScope();
        using var second = host.Services.CreateScope();
        var firstStore = first.ServiceProvider.GetRequiredService<IRichMenuStateStore>();
        var secondStore = second.ServiceProvider.GetRequiredService<IRichMenuStateStore>();
        const string userId = "U0123456789ABCDEF0123456789ABCDEF";

        await firstStore.SetAsync(new RichMenuUserState(userId, "A0", null, null, DateTimeOffset.UnixEpoch));

        Assert.NotNull(await firstStore.GetAsync(userId));
        Assert.Null(await secondStore.GetAsync(userId));
    }

    /// <summary>以單次 request-owned bytes 建立正確 LINE HMAC；測試不共用 DefaultRequestHeaders 或保存本文至 queue。</summary>
    private static HttpRequestMessage SignedFollowRequest(string channelId, string secret, string userId)
    {
        var body = Encoding.UTF8.GetBytes(
            "{\"events\":[{\"webhookEventId\":\"speechmessage-event-1\",\"type\":\"follow\",\"source\":{\"type\":\"user\",\"userId\":\"" +
            userId + "\"}}]}");
        var signature = Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body));
        var request = new HttpRequestMessage(HttpMethod.Post, "/webhook/speechmessage")
        {
            Content = new ByteArrayContent(body)
        };
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        request.Headers.TryAddWithoutValidation("X-Line-Signature", signature);
        return request;
    }

    /// <summary>以有界輪詢等待正式 queue 的 retained、handoff、scope 與 worker 全部回到關閉基線。</summary>
    private static async Task WaitForQueueIdleAsync(BoundedWebhookEventQueue queue)
    {
        var timeout = Stopwatch.StartNew();
        while (timeout.Elapsed < TimeSpan.FromSeconds(5))
        {
            var snapshot = queue.GetSnapshot();
            if (snapshot.Retained == 0 && snapshot.Buffered == 0 && snapshot.Active == 0 &&
                snapshot.Handoffs == 0 && snapshot.Scopes == 0)
                return;
            await Task.Delay(TimeSpan.FromMilliseconds(10));
        }
        throw new TimeoutException("The bounded webhook queue did not return to its idle baseline.");
    }

    /// <summary>只代表一次合成 claim；queue 成功時 commit，request 完成後由 receiver 唯一 await Dispose。</summary>
    private sealed class Registration : IWebhookEventRegistration
    {
        /// <summary>本測試 queue 對 claim 執行 CommitAsync 的次數。</summary>
        public int CommitCalls { get; private set; }

        /// <summary>正式 receiver 結束本次 request handoff 時釋放 claim 的次數。</summary>
        public int DisposeCalls { get; private set; }

        /// <summary>記錄合成交接已提交，不保存 envelope 或任何 request 資料。</summary>
        public ValueTask CommitAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CommitCalls++;
            return ValueTask.CompletedTask;
        }

        /// <summary>合成 claim 不擁有連線或 handle，request 結束即完成釋放。</summary>
        public ValueTask DisposeAsync()
        {
            DisposeCalls++;
            return ValueTask.CompletedTask;
        }
    }
}
