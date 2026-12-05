/*
檔案整體說明
目的與定位：本檔是好牧人 2.0 線 B Church QR endpoint 的離線契約測試，保護已驗 LIFF actor 與 Host 固定 Channel 對應教會加好友 QR 的授權邊界及 PNG 資源生命週期。
主要功能與流程：以 DefaultHttpContext、合成 LiffActor、固定 LiffOptions、記錄型 profile provider 與觀察型 QR renderer 直接執行端點處理及 IResult。成功案例刻意附加偽造 churchId、channelKey、url query，斷言 provider 仍只收到 actor.TenantId 和 Host MessagingChannelKey，renderer 只收到 provider 的 LINE URL，並在結果傳輸完成後確認 stream 被關閉。拒絕案例涵蓋無 actor、profile scope 不符及 provider 故障。
測試依賴與故障注入：所有依賴均為本測試建立的合成物件，不建立 Web Host、D365 SDK、LINE client、SQL 連線或外部網路。FakeProfileProvider 可回傳錯誤 scope 或拋出指定故障；FakeQrRenderer 記錄輸入內容及呼叫數，並交付本測試唯一擁有的 TrackingStream。
維護與驗證：檢查 HTTP status、Content-Type、Cache-Control、下載檔名、圖片 bytes、scope 呼叫值、錯誤是否原樣傳遞，以及失敗時 renderer 未執行；成功時由 File IResult 關閉 stream，測試 finally 再冪等確保 response buffer 及 DI provider 釋放。這些離線測試不宣稱 LIFF 簽章驗證、LINE 帳號 URL 正確性或實機驗收已完成。
*/
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.LaneB;

/// <summary>驗證教會加好友 QR 只使用 filter 發布的 actor、Host Channel 與 server-owned profile，並排空圖片 stream。</summary>
public sealed class ChurchQrEndpointTests
{
    private static readonly Guid ChurchId = Guid.Parse("3ac68dd2-1e8b-4b5e-8f0a-829b1dad3f40");
    private static readonly Guid OtherChurchId = Guid.Parse("cb0c8171-6959-4b1e-8724-049a90abca62");
    private const string ChannelKey = "2012804957";
    private const string FriendUrl = "https://line.me/R/ti/p/@goodshepherd-test";

    /// <summary>無共用 filter 發布的 actor 時固定拒絕，且不讀 profile、不配置圖片。</summary>
    [Fact]
    public async Task HandleAsync_WithoutActor_RejectsBeforeProfileOrRendering()
    {
        var profiles = new FakeProfileProvider(new ChurchQrProfile(ChurchId, ChannelKey, FriendUrl));
        var renderer = new FakeQrRenderer();
        var context = CreateContext();
        try
        {
            var result = await ChurchQrEndpoints.HandleAsync(context, CreateOptions(), profiles, renderer);

            Assert.Equal(StatusCodes.Status403Forbidden, await StatusCodeAsync(result));
            Assert.Equal(0, profiles.Calls);
            Assert.Equal(0, renderer.Calls);
            Assert.Equal("no-store", context.Response.Headers.CacheControl);
        }
        finally { await DisposeContextAsync(context); }
    }

    /// <summary>query 偽造 scope 不影響 profile key，成功回傳 PNG 並在回應結束後釋放唯一 stream owner。</summary>
    [Fact]
    public async Task HandleAsync_UsesActorAndHostChannel_IgnoresCallerScope_AndDisposesImage()
    {
        var profiles = new FakeProfileProvider(new ChurchQrProfile(ChurchId, ChannelKey, FriendUrl));
        var renderer = new FakeQrRenderer();
        var context = CreateContext();
        context.Items[LiffAuthenticationFilter.ActorItemKey] = new LiffActor(Guid.NewGuid(), ChurchId, Array.Empty<string>());
        context.Request.QueryString = new QueryString($"?churchId={OtherChurchId:D}&channelKey=caller-channel&url=https%3A%2F%2Fevil.example%2F");

        try
        {
            var result = await ChurchQrEndpoints.HandleAsync(context, CreateOptions(), profiles, renderer);
            await result.ExecuteAsync(context);

            Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
            Assert.Equal("image/png", context.Response.ContentType);
            Assert.Equal("no-store", context.Response.Headers.CacheControl);
            Assert.Contains("church-add-friend-qr.png", context.Response.Headers.ContentDisposition.ToString(), StringComparison.Ordinal);
            Assert.Equal(new byte[] { 137, 80, 78, 71 }, ((MemoryStream)context.Response.Body).ToArray());
            Assert.Equal((ChannelKey, ChurchId), profiles.LastScope);
            Assert.Equal(FriendUrl, renderer.LastContent);
            Assert.True(renderer.LastStream!.IsDisposed);
        }
        finally
        {
            renderer.LastStream?.Dispose();
            await DisposeContextAsync(context);
        }
    }

    /// <summary>profile 回傳另一教會時 fail closed，不能用 renderer 發布跨教會圖片。</summary>
    [Fact]
    public async Task HandleAsync_ProfileScopeMismatch_FailsClosedBeforeRendering()
    {
        var profiles = new FakeProfileProvider(new ChurchQrProfile(OtherChurchId, ChannelKey, FriendUrl));
        var renderer = new FakeQrRenderer();
        var context = CreateAuthenticatedContext();
        try
        {
            var result = await ChurchQrEndpoints.HandleAsync(context, CreateOptions(), profiles, renderer);

            Assert.Equal(StatusCodes.Status404NotFound, await StatusCodeAsync(result));
            Assert.Equal(0, renderer.Calls);
        }
        finally { await DisposeContextAsync(context); }
    }

    /// <summary>provider 故障原樣傳遞至 Host 診斷邊界，且不建立 PNG stream。</summary>
    [Fact]
    public async Task HandleAsync_ProfileProviderFault_PropagatesWithoutRendering()
    {
        var failure = new IOException("synthetic profile store failure");
        var profiles = new FakeProfileProvider(failure);
        var renderer = new FakeQrRenderer();
        var context = CreateAuthenticatedContext();
        try
        {
            var observed = await Assert.ThrowsAsync<IOException>(() =>
                ChurchQrEndpoints.HandleAsync(context, CreateOptions(), profiles, renderer));

            Assert.Same(failure, observed);
            Assert.Equal(0, renderer.Calls);
        }
        finally { await DisposeContextAsync(context); }
    }

    /// <summary>建立只有本測試擁有的 request/response buffer，不開啟真實 listener。</summary>
    private static DefaultHttpContext CreateContext()
    {
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        context.RequestServices = new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();
        return context;
    }

    /// <summary>建立已由共用 filter 放入 actor 的合成 request context。</summary>
    private static DefaultHttpContext CreateAuthenticatedContext()
    {
        var context = CreateContext();
        context.Items[LiffAuthenticationFilter.ActorItemKey] = new LiffActor(Guid.NewGuid(), ChurchId, Array.Empty<string>());
        return context;
    }

    /// <summary>建立固定部署 Channel snapshot；不讀取環境變數或 User Secrets。</summary>
    private static LiffOptions CreateOptions() => new(ChannelKey, ChannelKey, "2012805181-test");

    /// <summary>只取回本測試結果的 status，不啟動 Host 或接觸網路。</summary>
    private static async Task<int> StatusCodeAsync(IResult result)
    {
        var context = CreateContext();
        try
        {
            await result.ExecuteAsync(context);
            return context.Response.StatusCode;
        }
        finally { await DisposeContextAsync(context); }
    }

    /// <summary>釋放本測試唯一建立的 response buffer 與 Host 替身 service provider。</summary>
    private static async Task DisposeContextAsync(DefaultHttpContext context)
    {
        await context.Response.Body.DisposeAsync();
        if (context.RequestServices is IAsyncDisposable asyncOwner)
            await asyncOwner.DisposeAsync();
        else if (context.RequestServices is IDisposable owner)
            owner.Dispose();
    }

    /// <summary>以合成 profile 捕捉 server 傳入 scope，並可選擇注入原始故障。</summary>
    private sealed class FakeProfileProvider : IChurchQrProfileProvider
    {
        private readonly ChurchQrProfile? _profile;
        private readonly Exception? _failure;

        /// <summary>建立固定回傳或固定故障的 provider；不持有 request 身分或可變共享狀態。</summary>
        internal FakeProfileProvider(ChurchQrProfile? profile) => _profile = profile;

        /// <summary>建立 provider fault injection，保留相同 Exception 供身份斷言。</summary>
        internal FakeProfileProvider(Exception failure) => _failure = failure;

        /// <summary>目前測試呼叫次數，用於確認未授權請求沒有讀設定。</summary>
        internal int Calls { get; private set; }

        /// <summary>最後一次 server scope，確定不從 query 取 Church 或 Channel。</summary>
        internal (string ChannelKey, Guid ChurchId) LastScope { get; private set; }

        /// <summary>記錄精確 scope 後回傳合成資料或重拋注入故障。</summary>
        public ChurchQrProfile? Find(string channelKey, Guid churchId)
        {
            Calls++;
            LastScope = (channelKey, churchId);
            if (_failure is not null) throw _failure;
            return _profile;
        }
    }

    /// <summary>記錄 renderer 輸入並移交單一 stream 給 File IResult 的離線替身。</summary>
    private sealed class FakeQrRenderer : IChurchQrRenderer
    {
        /// <summary>本測試 QR renderer 呼叫數。</summary>
        internal int Calls { get; private set; }

        /// <summary>本次唯一被授權的 profile URL。</summary>
        internal string? LastContent { get; private set; }

        /// <summary>成功時移交給 endpoint result 的觀察型 stream。</summary>
        internal TrackingStream? LastStream { get; private set; }

        /// <summary>回傳合成 PNG signature bytes；stream 移交後由 File IResult Dispose。</summary>
        public Task<Stream> RenderAsync(string content, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            LastContent = content;
            LastStream = new TrackingStream([137, 80, 78, 71]);
            return Task.FromResult<Stream>(LastStream);
        }
    }

    /// <summary>以 dispose 標記驗證結果 owner 是否在傳輸後確定釋放 stream。</summary>
    private sealed class TrackingStream(byte[] bytes) : MemoryStream(bytes)
    {
        /// <summary>Dispose 或 DisposeAsync 被呼叫後為 true。</summary>
        internal bool IsDisposed { get; private set; }

        /// <summary>維持 MemoryStream 清理並記錄結果 owner 的釋放動作。</summary>
        protected override void Dispose(bool disposing)
        {
            if (disposing) IsDisposed = true;
            base.Dispose(disposing);
        }

        /// <summary>非同步清理也走同一個標記與底層 MemoryStream owner。</summary>
        public override ValueTask DisposeAsync()
        {
            IsDisposed = true;
            return base.DisposeAsync();
        }
    }
}
