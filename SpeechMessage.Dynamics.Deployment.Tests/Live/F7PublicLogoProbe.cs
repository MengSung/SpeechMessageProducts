/*
檔案整體說明
目的與定位：F7實機獨立驗證已發布的測試PNG，不能以只驗檔名或HTTP成功替代真圖片證據。
主要功能與流程：固定HTTPS來源及精確租戶路徑，讀取已發布簽章限定大小內的PNG並比對SHA、格式及640方形尺寸。
使用邊界與維護：呼叫端唯一擁有不帶Cookie／轉址或授權的HttpClient。探測不含原始上傳憑證或其他租戶，回應、串流與影像均於本次結束關閉；離線測試不當成VM執行結果。
*/
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;
using SpeechMessage.Assets;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>單次公開資產驗證，不儲存圖片或修改D365。</summary>
internal static class F7PublicLogoProbe
{
    private const string Prefix = "https://gs2-test.speechmessage.com.tw/assets/GoodShepherd2/";
    private const int MaximumBytes = 300 * 1024;

    /// <summary>正式入口使用自己的單次client，不帶Cookie、授權、轉址、解壓或共享連線狀態。</summary>
    internal static HttpClient CreateClient() => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, Credentials = null, AutomaticDecompression = DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(5), MaxConnectionsPerServer = 1, MaxResponseHeadersLength = 16
    }) { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>只在真實body符合發布範圍、PNG、方形、容量和SHA時返回。</summary>
    internal static async Task VerifyAsync(HttpClient client, PublicAsset asset, Guid tenant, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(asset);
        _ = RequirePublishedPath(asset, tenant);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
        CancellationToken token = operation.Token;
        using var request = new HttpRequestMessage(HttpMethod.Get, asset.Url);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentType?.MediaType != "image/png" ||
            response.Content.Headers.ContentEncoding.Count != 0 ||
            response.Content.Headers.ContentLength is <= 0 or > MaximumBytes ||
            response.RequestMessage?.RequestUri is Uri final && final != asset.Url) throw Rejected();

        await using var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        var bytes = new byte[MaximumBytes + 1];
        int used = 0;
        while (used < bytes.Length)
        {
            int read = await source.ReadAsync(bytes.AsMemory(used), token).ConfigureAwait(false);
            if (read == 0) break;
            used += read;
        }
        if (used is < 8 or > MaximumBytes || response.Content.Headers.ContentLength is long expected && expected != used ||
            Convert.ToHexStringLower(SHA256.HashData(bytes.AsSpan(0, used))) != asset.Sha256) throw Rejected();

        // 畫素配置前先核PNG及尺寸，不解壓任意格式或額外影格；驗證器不使用程序共用畫素池。
        var configuration = new Configuration(new PngConfigurationModule())
        {
            MaxDegreeOfParallelism = 1,
            MemoryAllocator = MemoryAllocator.Create(new MemoryAllocatorOptions { MaximumPoolSizeMegabytes = 0, AllocationLimitMegabytes = 8 })
        };
        try
        {
            using var input = new MemoryStream(bytes, 0, used, writable: false);
            var options = new DecoderOptions { Configuration = configuration, MaxFrames = 1, SkipMetadata = true };
            var info = await Image.IdentifyAsync(options, input, token).ConfigureAwait(false);
            if (info.Width != 640 || info.Height != 640 || info.Metadata.DecodedImageFormat != PngFormat.Instance) throw Rejected();
            input.Position = 0;
            using var image = await Image.LoadAsync<Rgba32>(options, input, token).ConfigureAwait(false);
            if (image.Width != 640 || image.Height != 640 || image.Frames.Count != 1) throw Rejected();
        }
        catch (Exception failure) when (failure is UnknownImageFormatException or InvalidImageContentException)
        { throw new InvalidDataException("F7 public logo is not a complete PNG.", failure); }
        finally { configuration.MemoryAllocator.ReleaseRetainedResources(); }
    }

    /// <summary>取出已限制可攜檔名，供VM精確發佈、驗證與清理；只接受核定網址、正式租戶及小寫完整SHA。</summary>
    internal static string RequirePublishedPath(PublicAsset asset, Guid tenant)
    {
        if (tenant == Guid.Empty || asset.Sha256 is not { Length: 64 } sha || !LowerHex(sha.AsSpan()) ||
            !asset.Url.IsAbsoluteUri) throw Rejected();
        string prefix = Prefix + tenant.ToString("N") + "/";
        string url = asset.Url.OriginalString;
        if (url.Length != prefix.Length + 37 || !url.StartsWith(prefix, StringComparison.Ordinal)) throw Rejected();
        ReadOnlySpan<char> name = url.AsSpan(prefix.Length);
        if (!name[..16].SequenceEqual(sha.AsSpan(0, 16)) || name[16] != '-' || !LowerHex(name.Slice(17, 16)) ||
            !name[33..].SequenceEqual(".png")) throw Rejected();
        return name.ToString();
    }

    /// <summary>固定ASCII小寫十六進位，不讓編碼、穿越、query或fragment進入發佈位置。</summary>
    private static bool LowerHex(ReadOnlySpan<char> value)
    {
        foreach (char c in value) if (!char.IsAsciiHexDigitLower(c)) return false;
        return true;
    }

    /// <summary>錯誤不附外部回應、路徑、租戶或內容。</summary>
    private static InvalidDataException Rejected() => new("F7 public logo evidence was not confirmed.");
}
