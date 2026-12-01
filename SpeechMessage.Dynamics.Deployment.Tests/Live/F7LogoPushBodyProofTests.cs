/*
檔案整體說明
目的與定位：驗證F7帶Logo推播的最後內容護欄，不連外或讀取任何機密。
主要功能與流程：透過真HttpClient傳入合成JSON，以完全固定HTTPS公開測試圖示，驗證傳輸之前拒絕缺漏、不同租戶的圖示或重複JSON欄位。
使用邊界與維護：每案只有一組HttpClient／request／response及合成終端，using逐個確定釋放；不存在持久層、LINE或D365資料。斷言失敗零送出，不以合成驗收冒充實機。
*/
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>顯示品牌與F5真傳輸要一致，不能只驗資料庫回讀或請求狀態。</summary>
public sealed class F7LogoPushBodyProofTests
{
    private const string Icon = "https://gs2-test.speechmessage.com.tw/assets/GoodShepherd2/10000000000000000000000000000000/0000000000000000-0123456789abcdef.png";

    /// <summary>PNG公開URL必須出現在恰一則實際訊息的單一sender中，所有反例都不讓傳輸執行。</summary>
    [Theory]
    [InlineData("valid", true)]
    [InlineData("missing", false)]
    [InlineData("wrong", false)]
    [InlineData("duplicate", false)]
    [InlineData("two", false)]
    [InlineData("content-type", false)]
    [InlineData("too-large", false)]
    public async Task FrozenJson_RequiresExactlyTheAuthoritativeIcon(string mode, bool allowed)
    {
        var end = new Terminal();
        using var client = new HttpClient(new F7LogoPushBodyProof(end, new Uri(Icon)));
        var body = mode switch
        {
            "missing" => "{\"messages\":[{\"type\":\"text\"}]}",
            "wrong" => "{\"messages\":[{\"sender\":{\"iconUrl\":\"https://example.invalid/x.png\"}}]}",
            "duplicate" => "{\"messages\":[{\"sender\":{\"iconUrl\":\"" + Icon + "\",\"iconUrl\":\"" + Icon + "\"}}]}",
            "two" => "{\"messages\":[{\"sender\":{\"iconUrl\":\"" + Icon + "\"}},{\"sender\":{\"iconUrl\":\"" + Icon + "\"}}]}",
            "too-large" => new string(' ', 4097),
            _ => "{\"messages\":[{\"sender\":{\"iconUrl\":\"" + Icon + "\"}}]}"
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.line.me/v2/bot/message/push")
        {
            Content = new StringContent(body, Encoding.UTF8, mode == "content-type" ? "text/plain" : "application/json")
        };
        if (allowed) { using var response = await client.SendAsync(request); }
        else await Assert.ThrowsAsync<InvalidDataException>(() => client.SendAsync(request));
        Assert.Equal(allowed ? 1 : 0, end.Sent);
    }

    /// <summary>只記錄是否跨過安全邊界；不保留請求、認證、本文或收件人。</summary>
    private sealed class Terminal : HttpMessageHandler
    {
        /// <summary>本案實際執行次數，自有且在測試結束時消失。</summary>
        internal int Sent { get; private set; }
        /// <summary>直接返回合成成功，讓呼叫端唯一有權關閉回應。</summary>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        { Sent++; return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)); }
    }
}
