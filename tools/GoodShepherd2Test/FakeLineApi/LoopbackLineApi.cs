/*
檔案整體說明
目的與定位：G5-1 壓力測試的本機假 LINE API，編譯進既有 Web 測試專案。提供固定
push、宮格建立與刪除路徑，讓產品實際 SDK 序列化與 HTTP 資源釋放可在離線驗證。
主要功能與流程：只綁 127.0.0.1 動態埠。轉接傳輸只接受 api.line.me 的三個核定
形狀，轉送同一次請求到本案 listener。拒絕轉址、Cookie、Proxy、任意 URL 和外部認證。
使用邊界與維護：最多 20 筆成功推播摘要和 128 張合成宮格；當次內容上限 8 KiB。
回應只保留合成事件事實，取消不記成成功。測試 owner 先開啟 barrier、等待產品工作，
再停止／釋放 Host 及傳輸，原埠須可重新綁定。無日誌本文、真 LINE 識別或背景 worker。
*/
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Stress.Support;

/// <summary>合成 provider 收到的最小證據，只由單案 owner 使用。</summary>
/// <param name="Recipient">固定樣本中的合成收件識別。</param>
/// <param name="Sender">產品自已驗租戶取得的合成品牌。</param>
/// <param name="Text">固定測試標記，不代表私人訊息。</param>
/// <param name="RetryKey">產品同批重送使用的穩定 UUID。</param>
internal sealed record StressPushReceipt(string Recipient, string Sender, string Text, Guid RetryKey);

/// <summary>單案唯一的 fake LINE listener。無任何啟動真實 LINE 的設定選項。</summary>
internal sealed class LoopbackLineApi : IAsyncDisposable
{
    /// <summary>測試專用 Channel 的無效合成憑證，任何解析都不使用真實 LINE 值。</summary>
    internal const string Credential = "g5-local-transport";
    private const string Push = "/v2/bot/message/push";
    private const string Menu = "/v2/bot/richmenu";
    private const int Workers = 20;
    private readonly ConcurrentDictionary<Guid, StressPushReceipt> notices = new();
    private readonly object menuGate = new();
    private readonly HashSet<string> menus = new(StringComparer.Ordinal);
    private readonly TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private WebApplication? app;
    private Uri? address;
    private int pushes;
    private int peak;
    private int menuCreates;
    private int menuDeletes;
    private int disposed;

    /// <summary>等待已通過 Kestrel、進入傳輸的 20 筆原始請求。</summary>
    internal Task AllPushesEntered => entered.Task;
    /// <summary>目前尚未完成的 HTTP push 數，須在停止前回到零。</summary>
    internal int ActivePushes => Volatile.Read(ref pushes);
    /// <summary>壓力期間真正一起停在同一 HTTP provider 的最大工作數。</summary>
    internal int PeakPushes => Volatile.Read(ref peak);
    /// <summary>已確認、去除 request 資源的合成摘要；只有這次實驗能讀取。</summary>
    internal IReadOnlyList<StressPushReceipt> Notices => notices.Values.ToArray();
    /// <summary>依 fake provider 資源實際 ID 計算宮格數，清理後必須歸零。</summary>
    internal int ActiveMenus { get { lock (menuGate) return menus.Count; } }
    /// <summary>假 API 已實際接受的建立數，區分被產品配額拒絕的呼叫。</summary>
    internal int MenuCreates => Volatile.Read(ref menuCreates);
    /// <summary>假 API 已實際接受的刪除數，只有已擁有的合成資源能刪除。</summary>
    internal int MenuDeletes => Volatile.Read(ref menuDeletes);
    /// <summary>停止後重新綁同一個動態埠成功的証據。</summary>
    internal bool PortReleased { get; private set; }

    /// <summary>建立沒有預設 secrets 或外部組態的最小 Kestrel owner，任何啟動失敗會確實釋放。</summary>
    internal static async Task<LoopbackLineApi> StartAsync()
    {
        var result = new LoopbackLineApi();
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Development, ApplicationName = typeof(LoopbackLineApi).Assembly.FullName, Args = []
        });
        builder.Logging.ClearProviders();
        builder.Services.AddRouting();
        builder.WebHost.UseKestrel(options => options.Limits.MaxRequestBodySize = 8192)
            .UseSetting(WebHostDefaults.PreventHostingStartupKey, "true")
            .UseUrls("http://127.0.0.1:0");
        try
        {
            var host = builder.Build();
            result.app = host;
            host.MapPost(Push, (Delegate)result.PushAsync);
            host.MapPost(Menu, (Delegate)result.CreateMenu);
            host.MapDelete(Menu + "/{menuId}", result.DeleteMenu);
            using var startup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await host.StartAsync(startup.Token).ConfigureAwait(false);
            var selected = host.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses.Single();
            if (!Uri.TryCreate(selected, UriKind.Absolute, out var uri) || uri.Host != "127.0.0.1")
                throw new InvalidOperationException("The synthetic LINE host must bind exactly to loopback.");
            result.address = uri;
            return result;
        }
        catch
        {
            await result.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>建立由測試 HttpClient 擁有的單向轉送，不允許任何通往真實網域的請求。</summary>
    internal HttpMessageHandler CreateTransport() => new LoopbackTransport(
        address ?? throw new InvalidOperationException("Synthetic LINE was not initialized."));

    /// <summary>解除本案唯一工作屏障。正常完成、取消、清理都可安全重入。</summary>
    internal void ReleasePushes() => released.TrySetResult();

    /// <summary>讀實際 LINE SDK 組好的最小 JSON；收件與品牌都正確才返回合成接受結果。</summary>
    private async Task<IResult> PushAsync(HttpContext context)
    {
        if (!Authorized(context) ||
            !Guid.TryParseExact(context.Request.Headers["X-Line-Retry-Key"].ToString(), "D", out var retryKey) || retryKey == Guid.Empty)
            return Results.BadRequest();

        using var body = await JsonDocument.ParseAsync(context.Request.Body,
            new JsonDocumentOptions { MaxDepth = 8 }, context.RequestAborted).ConfigureAwait(false);
        var root = body.RootElement;
        var target = root.GetProperty("to").GetString();
        var message = root.GetProperty("messages").EnumerateArray().Single();
        var sender = message.GetProperty("sender").GetProperty("name").GetString();
        var text = message.GetProperty("text").GetString();
        if (target is not { Length: 33 } || sender is not { Length: <= 16 } || text is not { Length: <= 12 })
            return Results.BadRequest();

        var active = Interlocked.Increment(ref pushes);
        try
        {
            int observed;
            while (active > (observed = Volatile.Read(ref peak)) &&
                   Interlocked.CompareExchange(ref peak, active, observed) != observed) { }
            if (active > Workers) return Results.StatusCode(StatusCodes.Status429TooManyRequests);
            if (active == Workers) entered.TrySetResult();
            await released.Task.WaitAsync(context.RequestAborted).ConfigureAwait(false);
            context.RequestAborted.ThrowIfCancellationRequested();
            if (notices.Count >= Workers || !notices.TryAdd(retryKey, new(target, sender, text, retryKey)))
                return Results.Conflict();
            context.Response.Headers["X-Line-Request-Id"] = retryKey.ToString("D");
            return Results.Json(new { });
        }
        finally { Interlocked.Decrement(ref pushes); }
    }

    /// <summary>建立固定形狀的合成宮格 ID，試驗只使用單一 Channel 與有界記錄。</summary>
    private IResult CreateMenu(HttpContext context)
    {
        if (!Authorized(context)) return Results.StatusCode(StatusCodes.Status403Forbidden);
        lock (menuGate)
        {
            if (menus.Count >= 128) return Results.StatusCode(StatusCodes.Status429TooManyRequests);
            var index = Interlocked.Increment(ref menuCreates);
            var id = "richmenu-" + index.ToString("x32", CultureInfo.InvariantCulture);
            if (!menus.Add(id)) return Results.Conflict();
            return Results.Json(new { richMenuId = id });
        }
    }

    /// <summary>只有本案已知的正式樣本宮格可刪除，外來識別不辦任何清理。</summary>
    private IResult DeleteMenu(string menuId, HttpContext context)
    {
        if (!Authorized(context)) return Results.StatusCode(StatusCodes.Status403Forbidden);
        lock (menuGate)
        {
            if (!menus.Remove(menuId)) return Results.NotFound();
            Interlocked.Increment(ref menuDeletes);
            return Results.Json(new { });
        }
    }

    /// <summary>驗證固定測試權杖，未受信任 Header 和 Cookie 不會成為測試身分。</summary>
    private static bool Authorized(HttpContext context) =>
        context.Request.Headers.Authorization.ToString() == "Bearer " + Credential &&
        !context.Request.Headers.ContainsKey("Cookie");

    /// <summary>只停止自己擁有的 Host；原 loopback listener 可重綁後才報完工。</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        ReleasePushes();
        try
        {
            if (app is not null)
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                try { await app.StopAsync(deadline.Token).ConfigureAwait(false); }
                finally { await app.DisposeAsync().ConfigureAwait(false); }
            }
        }
        finally
        {
            app = null;
            notices.Clear();
            lock (menuGate) menus.Clear();
            if (address is not null)
            {
                using var listener = new TcpListener(IPAddress.Loopback, address.Port);
                listener.Start();
                listener.Stop();
                PortReleased = true;
            }
        }
    }

    /// <summary>嚴格重寫既有已知產品 URI，使用不可重新導向且不用系統 Proxy 的 HttpMessageInvoker。</summary>
    private sealed class LoopbackTransport(Uri address) : HttpMessageHandler
    {
        private readonly HttpMessageInvoker transport = new(new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseProxy = false, UseCookies = false, MaxConnectionsPerServer = 32,
            ConnectTimeout = TimeSpan.FromSeconds(5)
        });

        /// <summary>在 HTTP 界線改送單一 loopback port；不複製原本文或持有委派結果。</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var original = request.RequestUri;
            if (original is null || original.Scheme != "https" || original.IdnHost != "api.line.me" ||
                original.Port != 443 || original.UserInfo.Length != 0 || original.Query.Length != 0 ||
                original.Fragment.Length != 0 ||
                !(request.Method == HttpMethod.Post && original.AbsolutePath is Push or Menu ||
                    request.Method == HttpMethod.Delete && original.AbsolutePath.StartsWith(Menu + "/richmenu-", StringComparison.Ordinal)
                    && original.AbsolutePath.AsSpan(Menu.Length + 1).IndexOf('/') < 0))
                throw new InvalidOperationException("Synthetic transport only accepts the fixed LINE SDK paths.");
            request.RequestUri = new Uri(address, original.AbsolutePath);
            try { return await transport.SendAsync(request, cancellationToken).ConfigureAwait(false); }
            finally { request.RequestUri = original; }
        }

        /// <summary>由測試 HttpClient 關閉唯一傳輸代管與 socket pool。</summary>
        protected override void Dispose(bool disposing)
        {
            if (disposing) transport.Dispose();
            base.Dispose(disposing);
        }
    }
}
