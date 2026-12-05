/*
 * 檔案整體說明
 * 目的與定位：CX-009 管理員邀請的公開原圖與預覽驗收。實機入口只讀部署者交付的兩個 T01 取圖位置。
 * 主要流程：逐張以有界 PNG 解碼及獨立 QR 讀取確認唯一可掃描結果，並與同一已核定的 LINE 加好友網址精確比較。
 * 使用邊界與維護：兩個 HTTPS 取圖位置及加好友網址由同一 T01 測試交接提供。單案短效 client 禁止轉址、Cookie 和憑證。
 * 只讀固定交接，無 D365 或 LINE API 寫入、不發布圖片、不讀邀請碼或金鑰。
 * 資源與驗證：每張圖片的 stream、像素與解碼器由當次作業擁有，完成或失敗立即釋放。呼叫端擁有輸入位元組。
 * 一般測試合成 PNG，注入錯 QR、非圖片、尺寸不符及不合規映射，也以 HTTP 替身測轉址、超限與取消釋放。
 * 實機兩張都以有界 GET 和有效 TLS 直接取得，再驗內容。
 */
using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.PixelFormats;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using Xunit;
using Xunit.Abstractions;
using ZXing;
using ZXing.Common;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>證明原圖及預覽各自可掃描為同一核定網址。使用合成媒體，無實機網路請求。</summary>
public sealed class AdminInviteQrAssetReadbackTests(ITestOutputHelper output)
{
    private const string Friend = "https://line.me/R/ti/p/%40synthetic-t01";
    private const string Other = "https://lin.ee/synthetic-other";

    /// <summary>以真 PNG 包含核定、異頻道、含查詢參數、空白及非 PNG 輸入，任一圖不符即拒絕。</summary>
    [Theory]
    [InlineData("matching", true)]
    [InlineData("wrong-original", false)]
    [InlineData("wrong-preview", false)]
    [InlineData("wrong-case", false)]
    [InlineData("missing-preview", false)]
    [InlineData("plain-image", false)]
    [InlineData("oversized-preview", false)]
    [InlineData("malformed", false)]
    [InlineData("unapproved-url", false)]
    [InlineData("animated-preview", false)]
    [InlineData("truncated-preview", false)]
    [InlineData("preview-over-byte-limit", false)]
    public void AdminInvite_PublicQrContent_RequiresBothExactApprovedFriendCodes(string scenario, bool expected)
    {
        byte[] original = Png(scenario == "wrong-original" ? Other : Friend);
        byte[] preview = scenario switch
        {
            "wrong-preview" => Png(Other),
            "wrong-case" => Png(Friend.ToUpperInvariant()),
            "missing-preview" => [],
            "plain-image" => Png(null),
            "oversized-preview" => Png(Friend, 1025),
            "malformed" => [137, 80, 78, 71, 13, 10, 26, 10],
            "animated-preview" => Png(Friend, animated: true),
            "truncated-preview" => Png(Friend)[..^1],
            "preview-over-byte-limit" => new byte[1024 * 1024 + 1],
            _ => Png(Friend, 128)
        };
        string mapping = scenario == "unapproved-url" ? Friend + "?synthetic=invalid" : Friend;
        Assert.Equal(expected, AdminInviteQrAssetReadback.MatchesPair(original, preview, mapping));
    }

    /// <summary>
    /// 以單案 HTTP 替身注入轉址、非 PNG 與超限。只接受有界的直接回覆，所有出口都釋放 HTTP 內容。
    /// </summary>
    [Theory]
    [InlineData(HttpStatusCode.OK, "IMAGE/PNG", false, 8, true)]
    [InlineData(HttpStatusCode.Found, "image/png", true, 8, false)]
    [InlineData(HttpStatusCode.OK, "text/html", false, 8, false)]
    [InlineData(HttpStatusCode.OK, "image/png", true, 9, false)]
    [InlineData(HttpStatusCode.OK, "image/png", false, 9, false)]
    public async Task AdminInvite_PublicQrTransport_BoundsBodyAndDisposesContent(
        HttpStatusCode status, string mediaType, bool knownLength, int size, bool accepted)
    {
        var url = new Uri("https://qr.synthetic.test/t01/preview.png");
        using var content = new ProbeContent(mediaType, size, knownLength);
        using var client = new HttpClient(new MediaTransport(url, status, content));

        if (accepted)
            Assert.Equal(size, (await ReadPngAsync(client, url, 8, CancellationToken.None)).Length);
        else if (status != HttpStatusCode.OK || mediaType == "text/html")
            await Assert.ThrowsAsync<InvalidOperationException>(() => ReadPngAsync(client, url, 8, CancellationToken.None));
        else
            await Assert.ThrowsAsync<HttpRequestException>(() => ReadPngAsync(client, url, 8, CancellationToken.None));

        Assert.Equal(accepted || status == HttpStatusCode.OK && mediaType == "image/png" && !knownLength,
            content.Started.Task.IsCompletedSuccessfully);
        Assert.True(content.Disposed);
    }

    /// <summary>
    /// 標頭已完成但本文阻塞。停止同輪期限後，讀取取消並釋放內容，沒有保留串流或未等待工作。
    /// </summary>
    [Fact]
    public async Task AdminInvite_PublicQrTransport_CancellationReleasesBodyAfterHeaders()
    {
        var url = new Uri("https://qr.synthetic.test/t01/preview.png");
        using var content = new ProbeContent("image/png", 1, knownLength: false, blockBody: true);
        using var client = new HttpClient(new MediaTransport(url, HttpStatusCode.OK, content));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        Task<byte[]> pending = ReadPngAsync(client, url, 8, deadline.Token);
        await content.Started.Task.WaitAsync(deadline.Token);
        await deadline.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.True(content.Disposed);
    }

    /// <summary>提供單案的直接 HTTP 回應。實際讀回負責釋放回應與本文，替身不持有任意外部傳輸。</summary>
    private sealed class MediaTransport(Uri url, HttpStatusCode status, ProbeContent content) : HttpMessageHandler
    {
        /// <summary>只接受一次指定 HTTPS GET，不允許 Cookie 或 Authorization。</summary>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.Equal(url, request.RequestUri);
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.False(request.Headers.Contains("Cookie"));
            Assert.Null(request.Headers.Authorization);
            var response = new HttpResponseMessage(status) { Content = content };
            if (status == HttpStatusCode.Found)
                response.Headers.Location = new Uri("https://other.synthetic.test/t01/preview.png");
            return Task.FromResult(response);
        }
    }

    /// <summary>可記錄已開始、取消與釋放的本案 HTTP 本文。資料上限由真實 HttpContent 緩衝器施行。</summary>
    private sealed class ProbeContent : HttpContent
    {
        private readonly byte[] bytes;
        private readonly bool knownLength;
        private readonly bool blockBody;

        /// <summary>建立合成長度及媒體型別。區域位元組只供當次讀回使用。</summary>
        internal ProbeContent(string mediaType, int length, bool knownLength, bool blockBody = false)
        {
            bytes = new byte[length];
            this.knownLength = knownLength;
            this.blockBody = blockBody;
            Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(mediaType);
        }

        /// <summary>本文開始寫入緩衝後完成，供測試確定取消時點。</summary>
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>回應已釋放本文，避免測試只驗 HTTP 結果而遺漏最後釋放。</summary>
        internal bool Disposed { get; private set; }

        /// <summary>舊多載委派給同一個有限寫入。受控阻塞只使用具有效期限的新版呼叫。</summary>
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        /// <summary>以真實緩衝器注入超限或等待取消，無額外背景程序。</summary>
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            return blockBody ? Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken)
                : stream.WriteAsync(bytes, cancellationToken).AsTask();
        }

        /// <summary>必要時刻意省略長度，驗證串流也受讀取預算。</summary>
        protected override bool TryComputeLength(out long length)
        {
            length = bytes.Length;
            return knownLength;
        }

        /// <summary>記錄本文由回應部件釋放，並照常清除基底緩衝。</summary>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
                Disposed = true;
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// 01A G1-5 測試素材就緒後，借用線 A 同輪 D365 與 LINE 鎖，以 TLS 匿名讀取原圖和預覽。
    /// 固定交接缺件、轉址、錯媒體、大小超限或 QR 解碼不符，皆不得列為本輪實機通過。
    /// </summary>
    [Fact]
    [Trait("Category", "LiveGS2")]
    [Trait("WP", "G1-5")]
    public async Task AdminInvite_PublicT01Qr_OriginalAndPreviewMatch()
    {
        const string prefix = "GS2_G1_5_T01_QR_";
        Uri originalUrl = RequireMediaUrl(prefix + "ORIGINAL_URL");
        Uri previewUrl = RequireMediaUrl(prefix + "PREVIEW_URL");
        string? friend = Environment.GetEnvironmentVariable(prefix + "FRIEND_URL");
        if (!AdminInviteQrAssetReadback.IsOfficialFriendUrl(friend))
            throw new InvalidOperationException("The approved T01 friend URL is missing or invalid.");

        string root = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        string locks = Path.Combine(root, "SpeechMessage", "locks");
        using var d365Lock = G1ApplicationLiveLock.Open(Path.Combine(locks, "test-env-d365.lock"), "G1-5");
        using var lineLock = G1ApplicationLiveLock.Open(Path.Combine(locks, "test-env-line.lock"), "G1-5");
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = TimeSpan.FromSeconds(10),
            MaxResponseContentBufferSize = AdminInviteQrAssetReadback.OriginalByteLimit
        };
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            byte[] original = await ReadPngAsync(client, originalUrl, AdminInviteQrAssetReadback.OriginalByteLimit, deadline.Token);
            byte[] preview = await ReadPngAsync(client, previewUrl, AdminInviteQrAssetReadback.PreviewByteLimit, deadline.Token);
            Assert.True(AdminInviteQrAssetReadback.MatchesPair(original, preview, friend!),
                "Both T01 PNG files must encode the exact approved friend URL.");
            output.WriteLine("T01 original PNG SHA-256: " + Convert.ToHexString(SHA256.HashData(original)));
            output.WriteLine("T01 preview PNG SHA-256: " + Convert.ToHexString(SHA256.HashData(preview)));
        }
        catch (HttpRequestException)
        {
            // HTTP 傳輸例外可能含交接網址，實機輸出只保存固定故障階段。
            throw new InvalidOperationException("The public T01 PNG download failed.");
        }
    }

    /// <summary>只從部署者的 T01 實機交接取原圖與預覽，拒絕具認證欄或特殊通訊埠的網址。</summary>
    private static Uri RequireMediaUrl(string key) =>
        Environment.GetEnvironmentVariable(key) is { Length: > 0 and <= 1000 } value &&
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.IsWellFormedOriginalString() &&
        uri is { Scheme: "https", IsDefaultPort: true, HostNameType: UriHostNameType.Dns,
            UserInfo.Length: 0, Query.Length: 0, Fragment.Length: 0 }
            ? uri
            : throw new InvalidOperationException("The approved T01 media handoff is missing or invalid.");

    /// <summary>先核對狀態及媒體型別，再以各自預算緩衝 PNG。無內容長度時也會在讀取過程內拒絕超限。</summary>
    private static async Task<byte[]> ReadPngAsync(HttpClient client, Uri uri, int byteLimit, CancellationToken ct)
    {
        using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode != HttpStatusCode.OK ||
            !string.Equals(response.Content.Headers.ContentType?.MediaType, "image/png", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The T01 host must serve a direct PNG response.");

        await response.Content.LoadIntoBufferAsync(byteLimit, ct);
        return await response.Content.ReadAsByteArrayAsync(ct);
    }

    /// <summary>測試擁有當次 QR 矩陣、影像與輸出 stream。空本文時產生可辨識但無 QR 的白圖。</summary>
    private static byte[] Png(string? content, int size = 256, bool animated = false)
    {
        using var output = new MemoryStream();
        if (content is null)
        {
            using var empty = new Image<L8>(size, size, new L8(255));
            empty.SaveAsPng(output);
            return output.ToArray();
        }

        var writer = new BarcodeWriterPixelData
        {
            Format = BarcodeFormat.QR_CODE,
            Options = new EncodingOptions { Width = size, Height = size, Margin = 4 }
        };
        var pixels = writer.Write(content);
        using var image = Image.LoadPixelData<Bgra32>(pixels.Pixels, pixels.Width, pixels.Height);
        if (animated)
            image.Frames.AddFrame(image.Frames.RootFrame);
        image.SaveAsPng(output);
        byte[] encoded = output.ToArray();
        if (animated)
            Assert.True(encoded.AsSpan().IndexOf("acTL"u8) >= 0);
        return encoded;
    }
}

/// <summary>供受控資產讀回使用的純內容查核。已發布網址及 T01 頻道身分由呼叫端核對。</summary>
internal static class AdminInviteQrAssetReadback
{
    internal const int OriginalByteLimit = 10 * 1024 * 1024;
    internal const int PreviewByteLimit = 1024 * 1024;
    private const int MaxDimension = 1024;

    /// <summary>驗證兩張圖各含一個與核定網址完全相同的 QR。原圖有效但預覽不符時仍拒絕。</summary>
    internal static bool MatchesPair(byte[] original, byte[] preview, string approvedFriendUrl) =>
        IsOfficialFriendUrl(approvedFriendUrl) &&
        Matches(original, OriginalByteLimit, approvedFriendUrl) &&
        Matches(preview, PreviewByteLimit, approvedFriendUrl);

    /// <summary>沿線 B 官方加好友網址形狀並限制標準 TLS 埠。精確本文比對使用交接所保留的原始字串。</summary>
    internal static bool IsOfficialFriendUrl(string? value) =>
        ChurchQrEndpoints.IsFriendAddUrl(value) &&
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.IsDefaultPort;

    /// <summary>
    /// 以 PNG 區塊長度搜尋動畫控制。ImageSharp 略過中繼資料時可能只解 APNG 首幀，
    /// 因此展開像素前拒絕動畫區塊、截斷或 IEND 後額外資料。區塊內文由 PNG 解碼器驗證。
    /// </summary>
    private static bool IsStaticPng(ReadOnlySpan<byte> bytes)
    {
        if (!bytes.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
            return false;

        var chunks = bytes[8..];
        while (chunks.Length >= 12)
        {
            uint length = BinaryPrimitives.ReadUInt32BigEndian(chunks);
            if (length > chunks.Length - 12)
                return false;

            var type = chunks.Slice(4, 4);
            if (type.SequenceEqual("acTL"u8) || type.SequenceEqual("fcTL"u8) || type.SequenceEqual("fdAT"u8))
                return false;
            if (type.SequenceEqual("IEND"u8))
                return length == 0 && chunks.Length == 12;

            chunks = chunks[((int)length + 12)..];
        }

        return false;
    }

    /// <summary>先限輸入、格式與尺寸，才配置像素。非 PNG、動畫、解析錯誤及不唯一的 QR 均不通過。</summary>
    private static bool Matches(byte[] encoded, int byteLimit, string expected)
    {
        if (encoded.Length > byteLimit || !IsStaticPng(encoded))
            return false;

        using var input = new MemoryStream(encoded, writable: false);
        var options = new DecoderOptions { MaxFrames = 2, SkipMetadata = true };
        try
        {
            var info = Image.Identify(options, input);
            if (info.Metadata.DecodedImageFormat is not PngFormat ||
                info.Width is < 1 or > MaxDimension || info.Height is < 1 or > MaxDimension)
                return false;

            input.Position = 0;
            using var image = Image.Load<Rgba32>(options, input);
            if (image.Frames.Count != 1)
                return false;

            var pixels = new byte[image.Width * image.Height];
            image.ProcessPixelRows(rows =>
            {
                for (int y = 0; y < image.Height; y++)
                {
                    var row = rows.GetRowSpan(y);
                    for (int x = 0; x < row.Length; x++)
                    {
                        var pixel = row[x];
                        int intensity = (299 * pixel.R + 587 * pixel.G + 114 * pixel.B) / 1000;
                        // 透明像素依白色取圖背景合成，避免透明區藏有掃描時不可見的碼。
                        pixels[y * image.Width + x] = (byte)((intensity * pixel.A + 255 * (255 - pixel.A)) / 255);
                    }
                }
            });
            var reader = new BarcodeReaderGeneric
            {
                Options = new DecodingOptions { PossibleFormats = [BarcodeFormat.QR_CODE] }
            };
            return reader.DecodeMultiple(pixels, image.Width, image.Height, RGBLuminanceSource.BitmapFormat.Gray8) is
                [{ BarcodeFormat: BarcodeFormat.QR_CODE, Text: var payload }] &&
                string.Equals(payload, expected, StringComparison.Ordinal);
        }
        catch (ImageFormatException)
        {
            return false;
        }
    }
}
