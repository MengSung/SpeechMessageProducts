/*
檔案整體說明
目的與定位：以離線 HTTP 替身保護 F3 專屬 T02 Webhook 驗收。替身只收集動詞與固定路徑，不存任何請求本文、header 或憑證。
主要功能與流程：注入測試站就緒失敗、遠端 token 身分不符、競爭網址及 LINE 回應失敗；驗證首寫前已確認測試站與 T02，並對配置後讀回及 success=true 作決定性斷言。唯讀診斷只投影網址符合與 active，不送設定或測試事件。
使用邊界與維護：僅使用沒有外部用途的合成字串；不讀機器設定、不借用實機鎖或連外。每案獨占替身、HttpClient 及佇列，用 using 釋放；取消後無剩餘遠端作業或保留的請求資料。
失敗與驗證：所有失敗應停在指定 HTTP 步驟；已是核定網址的正常案例必須略過設定寫入，只做讀回及 LINE 測試。通過只證明離線協議，不代表測試站已就緒。
*/
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>核對安全順序與固定路徑，防止任何異常回應觸發下一個 HTTP 寫入。</summary>
[Trait("Category", "Offline")]
[Trait("WP", "F3")]
public sealed class F3T02WebhookContractTests
{
    private const string TestSite = "https://gs2-test.speechmessage.com.tw";
    private const string Line = "https://api.line.me";
    private const string Endpoint = TestSite + "/webhook/2012804966";
    private const string Canonical = """{"endpoint":"https://gs2-test.speechmessage.com.tw/webhook/2012804966","active":true}""";

    /// <summary>合成就緒、token 歸屬、網址或實際測試 failure 都應停在首個不符合的步驟。</summary>
    [Theory]
    [InlineData("site", 1, "site-ready")]
    [InlineData("wrong-channel", 2, "token-channel")]
    [InlineData("duplicate-identity", 2, "token-channel")]
    [InlineData("unexpected-endpoint", 3, "endpoint-state")]
    [InlineData("inactive", 3, "endpoint-state")]
    [InlineData("test-failed", 4, "test-result")]
    public async Task RejectedResponse_ShouldStopAtFailingStep(string stage, int expectedCalls, string reason)
    {
        using var handler = new ScriptedHandler();
        handler.Add(stage == "site" ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK);
        handler.Add(HttpStatusCode.OK, stage switch
        {
            "wrong-channel" => """{"client_id":"2012804957"}""",
            "duplicate-identity" => """{"client_id":"2012804966","client_id":"2012804966"}""",
            _ => """{"client_id":"2012804966"}"""
        });
        handler.Add(HttpStatusCode.OK, stage switch
        {
            "unexpected-endpoint" => """{"endpoint":"https://gs2-test.speechmessage.com.tw/webhook/2012804957","active":true}""",
            "inactive" => """{"endpoint":"https://gs2-test.speechmessage.com.tw/webhook/2012804966","active":false}""",
            _ => Canonical
        });
        handler.Add(HttpStatusCode.OK, """{"success":false}""");
        using var client = new HttpClient(handler, disposeHandler: false);

        var rejection = await Assert.ThrowsAsync<F3T02WebhookProbe.RejectedException>(() =>
            F3T02WebhookProbe.VerifyAsync(client, "2012804966", "synthetic-t02-token", CancellationToken.None));

        Assert.Equal(reason, rejection.Reason);
        Assert.Equal(expectedCalls, handler.Calls.Count);
        Assert.DoesNotContain(handler.Calls, value => value.StartsWith("PUT ", StringComparison.Ordinal));
    }

    /// <summary>模擬首次設定的快取延遲及已配置的重跑，斷言成功前固定測試地址且前後各有可信配置讀回。</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task ReadyExactChannel_SetsOnlyAbsentEndpointAndVerifies(bool firstSetup, bool delayedReadBack)
    {
        using var handler = new ScriptedHandler();
        handler.Add(HttpStatusCode.OK);
        handler.Add(HttpStatusCode.OK, """{"client_id":"2012804966"}""");
        handler.Add(firstSetup ? HttpStatusCode.NotFound : HttpStatusCode.OK, Canonical);
        if (firstSetup)
        {
            handler.Add(HttpStatusCode.OK);
            if (delayedReadBack) handler.Add(HttpStatusCode.NotFound);
            handler.Add(HttpStatusCode.OK, Canonical);
        }
        handler.Add(HttpStatusCode.OK, """{"success":true}""");
        handler.Add(HttpStatusCode.OK, Canonical);
        using var client = new HttpClient(handler, disposeHandler: false);

        await F3T02WebhookProbe.VerifyAsync(client, "2012804966", "synthetic-t02-token", CancellationToken.None);

        const string settings = Line + "/v2/bot/channel/webhook/endpoint";
        List<string> sequence = ["GET " + TestSite + "/health/ready", "POST " + Line + "/v2/oauth/verify", "GET " + settings];
        if (firstSetup)
        {
            sequence.AddRange(["PUT " + settings, "GET " + settings]);
            if (delayedReadBack) sequence.Add("GET " + settings);
        }
        sequence.Add("POST " + Line + "/v2/bot/channel/webhook/test");
        sequence.Add("GET " + settings);
        Assert.Equal(sequence, handler.Calls);
        Assert.Equal(firstSetup, handler.ConfiguredEndpoint);
        Assert.True(handler.TestedConfiguredEndpoint);
    }

    /// <summary>未核定的設定 ID 不可開始請求，即使合成 token 存在也不存在跨 Channel 後備。</summary>
    [Fact]
    public async Task OtherChannel_RefusesBeforeAnyNetwork()
    {
        using var handler = new ScriptedHandler();
        using var client = new HttpClient(handler, disposeHandler: false);
        var rejection = await Assert.ThrowsAsync<F3T02WebhookProbe.RejectedException>(() =>
            F3T02WebhookProbe.VerifyAsync(client, "1548216924", "synthetic-t02-token", CancellationToken.None));
        Assert.Equal("handoff", rejection.Reason);
        Assert.Empty(handler.Calls);
    }

    /// <summary>模擬完成設定但讀回落在其他網址；不得測試錯誤的遠端配置。</summary>
    [Fact]
    public async Task FirstSetup_ReadBackMismatch_DoesNotSendTestEvent()
    {
        using var handler = new ScriptedHandler();
        handler.Add(HttpStatusCode.OK);
        handler.Add(HttpStatusCode.OK, """{"client_id":"2012804966"}""");
        handler.Add(HttpStatusCode.NotFound);
        handler.Add(HttpStatusCode.OK);
        handler.Add(HttpStatusCode.OK, """{"endpoint":"https://gs2-test.speechmessage.com.tw/webhook/2012804957","active":true}""");
        using var client = new HttpClient(handler, disposeHandler: false);

        var rejection = await Assert.ThrowsAsync<F3T02WebhookProbe.RejectedException>(() =>
            F3T02WebhookProbe.VerifyAsync(client, "2012804966", "synthetic-t02-token", CancellationToken.None));

        Assert.Equal("endpoint-state", rejection.Reason);
        Assert.True(handler.ConfiguredEndpoint);
        Assert.DoesNotContain(handler.Calls, uri => uri.EndsWith("/webhook/test", StringComparison.Ordinal));
    }


    /// <summary>唯讀診斷投影固定網址及 active，不因缺網址、錯址或格式異常送設定或測試事件。</summary>
    [Theory]
    [InlineData("enabled", true, true, true)]
    [InlineData("inactive", true, true, false)]
    [InlineData("wrong-url", true, false, true)]
    [InlineData("duplicate", true, true, null)]
    [InlineData("missing", false, false, null)]
    public async Task ReadOnlyEndpoint_ProjectsStateWithoutMutation(string mode, bool exists, bool exact, bool? active)
    {
        using var handler = new ScriptedHandler();
        handler.Add(HttpStatusCode.OK);
        handler.Add(HttpStatusCode.OK, """{"client_id":"2012804966"}""");
        handler.Add(mode == "missing" ? HttpStatusCode.NotFound : HttpStatusCode.OK, mode switch
        {
            "inactive" => """{"endpoint":"https://gs2-test.speechmessage.com.tw/webhook/2012804966","active":false}""",
            "wrong-url" => """{"endpoint":"https://example.invalid/webhook/other","active":true}""",
            "duplicate" => """{"endpoint":"https://gs2-test.speechmessage.com.tw/webhook/2012804966","active":false,"active":true}""",
            _ => Canonical
        });
        using var client = new HttpClient(handler, disposeHandler: false);
        var result = await F3T02WebhookProbe.ReadOnlyEndpointAsync(client, "2012804966", "synthetic-t02-token", CancellationToken.None);

        Assert.Equal((exists, exact, active), (result.Exists, result.ExactEndpoint, result.Active));
        Assert.Equal(new[] { "GET " + TestSite + "/health/ready", "POST " + Line + "/v2/oauth/verify",
            "GET " + Line + "/v2/bot/channel/webhook/endpoint" }, handler.Calls);
    }

    /// <summary>由遠端核對出不屬於 T02 的權杖時，唯讀診斷也不得查其他 Channel 的 Webhook。</summary>
    [Fact]
    public async Task ReadOnlyEndpoint_WrongTokenStopsBeforeReadingWebhook()
    {
        using var handler = new ScriptedHandler();
        handler.Add(HttpStatusCode.OK);
        handler.Add(HttpStatusCode.OK, """{"client_id":"2012804957"}""");
        using var client = new HttpClient(handler, disposeHandler: false);
        var rejection = await Assert.ThrowsAsync<F3T02WebhookProbe.RejectedException>(() =>
            F3T02WebhookProbe.ReadOnlyEndpointAsync(client, "2012804966", "synthetic-t02-token", CancellationToken.None));
        Assert.Equal("token-channel", rejection.Reason);
        Assert.Equal(2, handler.Calls.Count);
    }

    /// <summary>獨占回應序列，以純值建立回應；傳輸未呼叫外部 HTTP 或保留 request 參照。</summary>
    private sealed class ScriptedHandler : HttpMessageHandler
    {
        private readonly Queue<(HttpStatusCode Status, string Content)> responses = new();

        /// <summary>只保存方法與固定 URL，測試完由單案釋放。</summary>
        internal List<string> Calls { get; } = [];

        /// <summary>PUT JSON 必須包含唯一核定網址。</summary>
        internal bool ConfiguredEndpoint { get; private set; }

        /// <summary>測試事件只能使用固定網址，遠端配置若被其他管理員變更也不能改送其他站點。</summary>
        internal bool TestedConfiguredEndpoint { get; private set; }

        /// <summary>設定單一固定回應；替身底層無資源與背景工作。</summary>
        internal void Add(HttpStatusCode status, string content = "") => responses.Enqueue((status, content));

        /// <summary>核對固定測試站不得傳送認證，並驗證 LINE 不從 token URI 取值。</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var uri = request.RequestUri ?? throw new InvalidOperationException("Missing synthetic URI.");
            Assert.Empty(uri.Query);
            if (uri.Host == "gs2-test.speechmessage.com.tw") Assert.Null(request.Headers.Authorization);
            if (request.Method == HttpMethod.Put)
            {
                using var body = System.Text.Json.JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(cancellationToken));
                ConfiguredEndpoint = body.RootElement.GetProperty("endpoint").GetString() == Endpoint;
            }
            if (uri.AbsolutePath.EndsWith("/webhook/test", StringComparison.Ordinal))
            {
                using var body = System.Text.Json.JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(cancellationToken));
                TestedConfiguredEndpoint = body.RootElement.GetProperty("endpoint").GetString() == Endpoint;
            }
            Calls.Add(request.Method.Method + " " + uri.AbsoluteUri);
            var response = responses.Dequeue();
            return new HttpResponseMessage(response.Status) { Content = new StringContent(response.Content) };
        }
    }
}
