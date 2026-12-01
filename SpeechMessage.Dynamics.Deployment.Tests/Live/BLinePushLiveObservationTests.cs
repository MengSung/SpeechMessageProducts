/*
檔案整體說明
目的與定位：F7／F9 LINE HTTP證據擷取的離線守門；不建立任何真實傳輸或載入外部憑證。
主要功能與流程：由真HttpClient送給觀察器，再由合成terminal handler回傳受控HTTP結果，覆蓋固定網址、沒有回應及多值header。
故障注入與斷言：截斷、重複request-id及第二次嘗試不可冒充一次確定接受；越界網址零傳輸。故障仍保留原Object並使觀察狀態無200。
使用邊界與維護：每個案唯一HttpClient擁有handler，所有request／response由using確定釋放；不讀取或保存HTTP body、userId或認證。離線觀察測試不構成實機。
*/
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>固定HTTP接縫的結果不含任何原始請求狀態，測試可重現真正失敗或歧義。</summary>
public sealed class BLinePushLiveObservationTests
{
    private const string Push = "https://api.line.me/v2/bot/message/push";

    /// <summary>固定路徑單次成功才能發布單一安全request-id；重送記次但不保存歷史。</summary>
    [Fact]
    public async Task Push_TracksSingleResponseAndDoesNotMaskRetries()
    {
        var inner = new Synthetic((_, _) => Task.FromResult(Reply("a-valid-id")));
        var observation = new BLinePushLiveObservation(inner);
        using var client = new HttpClient(observation);
        using var first = await client.PostAsync(Push, null);
        Assert.Equal(1, observation.Snapshot.Attempts);
        Assert.Equal(200, observation.Snapshot.Status);
        Assert.Equal("a-valid-id", Assert.Single(observation.Snapshot.RequestIds));
        using var second = await client.PostAsync(Push, null);
        Assert.Equal(2, observation.Snapshot.Attempts);
        Assert.Equal(2, inner.Sent);
    }

    /// <summary>多值、含空格或超長的外部header不能選第一個回報，且不保存惡意原文。</summary>
    [Theory]
    [InlineData(true, "a")]
    [InlineData(false, "unsafe id")]
    [InlineData(false, "")]
    public async Task InvalidHeader_IsNotPublished(bool multiple, string value)
    {
        var inner = new Synthetic((_, _) => Task.FromResult(Reply(multiple ? [value, "other"] : [value])));
        var observation = new BLinePushLiveObservation(inner);
        using var client = new HttpClient(observation);
        using var response = await client.PostAsync(Push, null);
        Assert.Empty(observation.Snapshot.RequestIds);
        Assert.Equal(1, observation.Snapshot.Attempts);
    }

    /// <summary>只允許精確HTTPS推播端點；錯host、method、query或其他LINE路徑不交給傳輸。</summary>
    [Theory]
    [InlineData("POST", "https://example.invalid/v2/bot/message/push")]
    [InlineData("GET", Push)]
    [InlineData("POST", Push + "?x=1")]
    [InlineData("POST", "http://api.line.me/v2/bot/message/push")]
    [InlineData("POST", "https://api.line.me/v2/bot/message/multicast")]
    public async Task WrongDestination_NoTransmission(string method, string url)
    {
        var inner = new Synthetic((_, _) => Task.FromResult(Reply("a")));
        var observation = new BLinePushLiveObservation(inner);
        using var client = new HttpClient(observation);
        using var request = new HttpRequestMessage(new HttpMethod(method), url);
        await Assert.ThrowsAsync<InvalidDataException>(() => client.SendAsync(request));
        Assert.Equal(0, inner.Sent);
        Assert.Equal(0, observation.Snapshot.Attempts);
    }

    /// <summary>傳輸故障不抹掉原例外；本輪嘗試只增加計數，不留下可冒用的舊200。</summary>
    [Fact]
    public async Task TransportFailure_ClearsPreviousProof()
    {
        var failure = new InvalidOperationException("synthetic");
        int calls = 0;
        var inner = new Synthetic((_, _) => ++calls == 1 ? Task.FromResult(Reply("first")) : Task.FromException<HttpResponseMessage>(failure));
        var observation = new BLinePushLiveObservation(inner);
        using var client = new HttpClient(observation);
        using var first = await client.PostAsync(Push, null);
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => client.PostAsync(Push, null)));
        Assert.Equal(2, observation.Snapshot.Attempts);
        Assert.Equal(0, observation.Snapshot.Status);
        Assert.Empty(observation.Snapshot.RequestIds);
    }

    /// <summary>測試交接憑證逐次比對，401刷新後若出現不同候選也不允許送到真正傳輸。</summary>
    [Theory]
    [InlineData(null, null, false)]
    [InlineData("Basic", "synthetic-approved", false)]
    [InlineData("Bearer", "synthetic-other", false)]
    [InlineData("Bearer", "synthetic-approved", true)]
    public async Task ApprovedTestBearer_OnlyExactMatchReachesTransport(string? scheme, string? value, bool allowed)
    {
        var inner = new Synthetic((_, _) => Task.FromResult(Reply("a")));
        var observation = new BLinePushLiveObservation(inner, "synthetic-approved");
        using var client = new HttpClient(observation);
        using var request = new HttpRequestMessage(HttpMethod.Post, Push);
        if (scheme is not null) request.Headers.Authorization = new AuthenticationHeaderValue(scheme, value);
        if (allowed) { using var response = await client.SendAsync(request); }
        else await Assert.ThrowsAsync<InvalidDataException>(() => client.SendAsync(request));
        Assert.Equal(allowed ? 1 : 0, inner.Sent);
        Assert.Equal(allowed ? 1 : 0, observation.Snapshot.Attempts);
    }

    /// <summary>單案合成回應，不建立真正網路；HttpClient呼叫端仍唯一擁有回應物件。</summary>
    private static HttpResponseMessage Reply(params string[] requestIds)
    {
        var result = new HttpResponseMessage(HttpStatusCode.OK);
        _ = result.Headers.TryAddWithoutValidation("x-line-request-id", requestIds);
        return result;
    }

    /// <summary>最內層純合成HTTP；只保留發送計數及測試委派，從不保留請求、回應或token。</summary>
    private sealed class Synthetic(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        /// <summary>本案實際走到terminal handler的計數，沒有遵循外部回應重送。</summary>
        internal int Sent { get; private set; }

        /// <summary>直接代理測試同步結果，不另開背景流程。</summary>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        { Sent++; return send(request, cancellationToken); }
    }
}
