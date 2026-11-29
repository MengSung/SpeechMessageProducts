/*
檔案整體說明
目的與定位：驗證 F5 正式實機入口在查詢手機好友前，先向固定 LINE 驗證端點確認交接 token 屬於 T01。
主要功能與流程：以合成 HTTP 回應分別回報 T01、其他 Channel、重複欄位與驗證錯誤，檢查送出順序及失敗後零 profile 請求。對獨立唯讀入口另注入錯 Channel、無效手機和空 token，確認零 HTTP。替身也核對 token 只在驗證 form body，好友查詢才放單次 Authorization。
資源與隔離：每案單獨擁有測試傳輸與 HttpClient，所有 HTTP 都在記憶體，沒有機器設定、實機鎖、網路或共用使用者資料。替身在讀取請求前檢查取消，案例依序等待請求完成。路徑順序只存到本案例結束，借出的請求與回應由呼叫端釋放，案例先關閉 client 再釋放傳輸。
驗證邊界：成功須證明 T01 的已驗 token 才進入好友查詢，失敗只核固定分類，不將合成結果寫作 LINE 或 D365 實機通過。
*/
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>透過 F5 執行路徑驗證測試手機查詢的憑證與固定目的地；不需要實際 LINE。</summary>
[Trait("Category", "Offline")]
[Trait("WP", "F5")]
public sealed class F5PushLivePhonePreflightTests
{
    private const string Recipient = "U00000000000000000000000000000000";
    private const string Token = "synthetic-t01-token";
    private const string VerifyPath = "/v2/oauth/verify";
    private const string ProfilePath = "/v2/bot/profile/" + Recipient;

    /// <summary>驗證回錯 Channel、歧義欄位或失敗時，不得向 LINE 查詢手機。</summary>
    [Theory]
    [InlineData(HttpStatusCode.OK, """{"client_id":"2012804966"}""")]
    [InlineData(HttpStatusCode.OK, """{"client_id":"2012804957","client_id":"2012804957"}""")]
    [InlineData(HttpStatusCode.Unauthorized, """{"client_id":"2012804957"}""")]
    public async Task UnverifiedCredential_StopsBeforeProfile(HttpStatusCode status, string proof)
    {
        using var handler = new ScriptedLine(status, proof);
        using var client = new HttpClient(handler, disposeHandler: false);
        var error = await Record.ExceptionAsync(() => F5PushLiveTests.VerifyPhoneAsync(client, Recipient, Token, CancellationToken.None));

        Assert.Equal([VerifyPath], handler.Paths);
        Assert.IsAssignableFrom<System.InvalidOperationException>(error);
    }

    /// <summary>核定 T01 完成身分驗證後，才用同一 token 查詢本次測試手機。</summary>
    [Fact]
    public async Task ApprovedCredential_VerifiesBeforeProfile()
    {
        using var handler = new ScriptedLine(HttpStatusCode.OK, """{"client_id":"2012804957"}""");
        using var client = new HttpClient(handler, disposeHandler: false);

        await F5PushLiveTests.VerifyPhoneAsync(client, Recipient, Token, CancellationToken.None);

        Assert.Equal([VerifyPath, ProfilePath], handler.Paths);
    }

    /// <summary>唯讀入口核定資料完整且 token 與 T01 相符時，才查手機好友。</summary>
    [Fact]
    public async Task IndependentReadback_UsesSameT01AndProfileGates()
    {
        using var handler = new ScriptedLine(HttpStatusCode.OK, """{"client_id":"2012804957"}""");
        using var client = new HttpClient(handler, disposeHandler: false);
        await F5PushLiveTests.VerifyHandoffPhoneAsync(client, "2012804957", Recipient, Token, CancellationToken.None);
        Assert.Equal([VerifyPath, ProfilePath], handler.Paths);
    }

    /// <summary>錯交接 Channel、非正式 LINE userId 或空 token 均須在任何網路前停止。</summary>
    [Theory]
    [InlineData("2012804966", Recipient, Token)]
    [InlineData("2012804957", "U../settings", Token)]
    [InlineData("2012804957", Recipient, " ")]
    public async Task IndependentReadback_BadHandoffHasNoNetwork(string channel, string recipient, string token)
    {
        using var handler = new ScriptedLine(HttpStatusCode.OK, """{"client_id":"2012804957"}""");
        using var client = new HttpClient(handler, disposeHandler: false);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            F5PushLiveTests.VerifyHandoffPhoneAsync(client, channel, recipient, token, CancellationToken.None));
        Assert.Empty(handler.Paths);
    }

    /// <summary>每案各用一個純合成傳輸，只保留路徑，不保留請求或回應物件。</summary>
    private sealed class ScriptedLine(HttpStatusCode status, string proof) : HttpMessageHandler
    {
        /// <summary>本案的路徑順序，用來斷言異常時零後續呼叫。</summary>
        internal List<string> Paths { get; } = [];

        /// <summary>固定 HTTPS 主機且驗證請求不在 URL 或 header 帶 token，profile 不讀回合成資料。</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var uri = Assert.IsType<System.Uri>(request.RequestUri);
            Assert.Equal("https", uri.Scheme);
            Assert.Equal("api.line.me", uri.Host);
            Assert.Empty(uri.Query);
            Paths.Add(uri.AbsolutePath);
            if (uri.AbsolutePath == VerifyPath)
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Null(request.Headers.Authorization);
                Assert.Equal("access_token=" + Token, await request.Content!.ReadAsStringAsync(cancellationToken));
                return new HttpResponseMessage(status) { Content = new StringContent(proof) };
            }

            Assert.Equal(ProfilePath, uri.AbsolutePath);
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Assert.Equal(Token, request.Headers.Authorization?.Parameter);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }
}
