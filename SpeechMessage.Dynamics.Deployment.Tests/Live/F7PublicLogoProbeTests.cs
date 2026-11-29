/*
檔案整體說明
目的與定位：F7 真實公開 PNG 讀取協定的離線驗證，不連測試站或其他網域。
主要功能與流程：使用ImageSharp產生固定方形合成PNG，由真HttpClient及合成transport送給被測驗證器，核對像素尺寸、PNG種類、內容SHA及固定公開路徑。
故障注入與斷言：轉址、不同網域、錯租戶、假PNG、超量、錯雜湊、錯尺寸與伺服器錯誤全部拒絕；公開網址本身不能取代租戶隔離。
使用邊界與維護：單案唯一HttpClient擁有transport，影像與記憶體串流由using確定釋放；只有合成資料，不使用認證、檔案或背景工作。離線結果不是實機網站驗收。
*/
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SpeechMessage.Assets;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>HTTPS信任邊界及像素、媒體類型、內容雜湊三者都須符合。</summary>
public sealed class F7PublicLogoProbeTests
{
    /// <summary>取得與發布證據完全一致的實際640方形PNG，非只檢查副檔名或狀態碼。</summary>
    [Fact]
    public async Task PublicLogo_ValidPngAndHash_Confirms()
    {
        var tenant = Guid.NewGuid();
        var bytes = Png(640, 640);
        var asset = Asset(tenant, bytes);
        var transport = new Synthetic(HttpStatusCode.OK, "image/png", bytes);
        using var client = new HttpClient(transport);
        await F7PublicLogoProbe.VerifyAsync(client, asset, tenant, default);
        Assert.Equal(1, transport.Calls);
    }

    /// <summary>只接受核定host及租戶，query、重新導向或錯路徑不能沿用已發布證據。</summary>
    [Theory]
    [InlineData("host")]
    [InlineData("query")]
    [InlineData("tenant")]
    [InlineData("port")]
    public async Task WrongUrl_StopsBeforeTransport(string fault)
    {
        var tenant = Guid.NewGuid();
        var bytes = Png(640, 640);
        var asset = Asset(tenant, bytes);
        asset = asset with { Url = fault switch
        {
            "host" => new UriBuilder(asset.Url) { Host = "example.invalid" }.Uri,
            "query" => new UriBuilder(asset.Url) { Query = "x=1" }.Uri,
            "port" => new UriBuilder(asset.Url) { Port = 444 }.Uri,
            _ => Asset(Guid.NewGuid(), bytes).Url
        } };
        var transport = new Synthetic(HttpStatusCode.OK, "image/png", bytes);
        using var client = new HttpClient(transport);
        await Assert.ThrowsAsync<InvalidDataException>(() => F7PublicLogoProbe.VerifyAsync(client, asset, tenant, default));
        Assert.Equal(0, transport.Calls);
    }

    /// <summary>實體回應必須以200和真PNG符合完整約束；錯尺寸或超量不能靠正確擬態MIME通過。</summary>
    [Theory]
    [InlineData("status")]
    [InlineData("redirect")]
    [InlineData("mime")]
    [InlineData("hash")]
    [InlineData("size")]
    [InlineData("fake")]
    [InlineData("oversized")]
    [InlineData("oversized-unknown-length")]
    public async Task BadResponse_IsNotProofForLive(string fault)
    {
        var tenant = Guid.NewGuid();
        byte[] bytes = fault switch
        {
            "size" => Png(1, 640), "fake" => [1, 2, 3], "oversized" or "oversized-unknown-length" => new byte[300 * 1024 + 1],
            _ => Png(640, 640)
        };
        var asset = Asset(tenant, fault == "hash" ? Png(1, 1) : bytes);
        var status = fault == "redirect" ? HttpStatusCode.Redirect : fault == "status" ? HttpStatusCode.NotFound : HttpStatusCode.OK;
        var transport = new Synthetic(status, fault == "mime" ? "text/plain" : "image/png", bytes, fault == "oversized-unknown-length");
        using var client = new HttpClient(transport);
        await Assert.ThrowsAsync<InvalidDataException>(() => F7PublicLogoProbe.VerifyAsync(client, asset, tenant, default));
        Assert.Equal(1, transport.Calls);
    }

    /// <summary>合成來源僅用已投影的發布SHA與固定路徑格式，不借入真身份。</summary>
    private static PublicAsset Asset(Guid tenant, byte[] bytes)
    {
        string sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        return new(new Uri($"https://gs2-test.speechmessage.com.tw/assets/GoodShepherd2/{tenant:N}/{sha[..16]}-0123456789abcdef.png"), sha);
    }

    /// <summary>單案產生確定大小的完整PNG；像素與緩衝均用using確定釋放。</summary>
    private static byte[] Png(int width, int height)
    {
        using var picture = new Image<Rgba32>(width, height);
        using var output = new MemoryStream();
        picture.SaveAsPng(output);
        return output.ToArray();
    }

    /// <summary>單案的最後合成HTTP回應；不連網、不掩蓋URI或HTTP方法。</summary>
    private sealed class Synthetic(HttpStatusCode status, string mime, byte[] bytes, bool unknownLength = false) : HttpMessageHandler
    {
        /// <summary>確切了解是否跨過本次呼叫端安全邊界。</summary>
        internal int Calls { get; private set; }
        /// <summary>返回本案確定回應，回應body、stream與headers由外層唯一owner釋放。</summary>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Null(request.Headers.Authorization);
            HttpContent content = unknownLength ? new StreamContent(new NonSeekable(bytes)) : new ByteArrayContent(bytes);
            content.Headers.ContentType = new MediaTypeHeaderValue(mime);
            return Task.FromResult(new HttpResponseMessage(status) { Content = content });
        }
    }

    /// <summary>合成無長度接縫：讀取端須有自己的byte上限，不能依賴ContentLength。</summary>
    private sealed class NonSeekable(byte[] bytes) : MemoryStream(bytes, writable: false)
    {
        /// <summary>確保StreamContent不從buffer推算長度，模擬合法無長度回應。</summary>
        public override bool CanSeek => false;
    }
}
