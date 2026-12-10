/*
檔案整體說明

目的與定位：本檔屬 SpeechMessage.Dynamics.Deployment.Tests，保護 PowerPlatform.Dataverse.Client 的 On-Premises WSDL 與 WS-Trust 傳輸契約。
主要功能與流程：使用本機 TcpListener 直接送出不完整的 WSDL 本文；以 HttpListener 注入成功文件、33 份匯入鏈及 HTTP 500 畸形 XML，並以 TcpListener 接受 WS-Trust request 後以 RST 關閉 socket，確保伺服端未送出任何 HTTP status line。測試經 ToolUtility 既有專案相依載入 client assembly，反射建立內部 Authenticator／RequestSecurityToken，再斷言期限、協定錯誤與傳輸錯誤分類。
使用邊界與維護：各案例建立自己的隨機 loopback listener、合成文件與 request handler，只綁定 IPAddress.Loopback；不連 D365、SQL、Channel、金流或其他外部 API，也不讀取帳號或秘密。WSDL 有期限載入最多接受 32 份文件，總期限包含 response stream 反序列化。傳輸故障案例必須斷言 WebException.Response 為 null，不能只依賴 server abort 的推測。
資源與隔離：每個 listener 只由案例持有，DisposeAsync 停止接收並等待 handler drain；HttpListener 每個已接受的 context 都在 finally 關閉 response，慢速本文案例在收到逾時後關閉 socket 並等待載入工作結束，TCP reset fixture 在接受後立即關閉 client socket 並於 DisposeAsync 停止 listener；反射建立的 Authenticator 其 SHA1 在 finally Dispose。測試案例不共用可變狀態、憑證或連線。
失敗處理與驗證：慢速本文以獨立測試集合執行，避免其他合成部署測試的執行緒集區負載干擾故障注入；客戶端須以 TimeoutException 結束，成功及舊 overload 均能解析，超過 32 份須拒絕，無 response 保留 WebException，畸形 HTTP error 保留 XML parse failure。所有案例均為離線合成證據，不代表實機連線驗收。
*/
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using PowerPlatform.Dataverse.Client.Wsdl;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests;

/// <summary>
/// 以本機合成 HTTP 端點保護 WSDL 與 WS-Trust 傳輸的期限、協定及資源生命週期契約。
/// </summary>
[Collection("Deployment transport deadlines")]
public sealed class ConnectionTransportTests
{
    private const string EmptyWsdl = "<?xml version=\"1.0\"?><definitions xmlns=\"http://schemas.xmlsoap.org/wsdl/\" />";

    /// <summary>
    /// 慢速逐段送出的 WSDL 本文不得越過單一總期限，且逾時後 server handler 與 client response 均可結束。
    /// </summary>
    [Fact]
    public async Task WsdlLoader_AbortsSlowResponseStreamAtOverallDeadline()
    {
        var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        using var testLimit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var url = $"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}/";
        var load = Task.Factory.StartNew(() => WsdlLoader.Load(url, TimeSpan.FromSeconds(2)).ToList(),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        try
        {
            using var peer = await server.AcceptTcpClientAsync(testLimit.Token);
            using var stream = peer.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            while (await reader.ReadLineAsync(testLimit.Token) is { Length: > 0 })
            {
                // 讀完 request headers 才回應，避免未讀輸入影響後續 socket 關閉狀態。
            }

            // 直接送出固定長度回應與一個本文位元組，讓伺服端的 HTTP 緩衝不影響故障注入。
            await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 100\r\nContent-Type: text/xml\r\n\r\n<"u8.ToArray(),
                testLimit.Token);
            // 未完成的 Content-Length 讓接收端必須等下一個本文區塊；以同一載入工作直接斷言整體期限。
            await Task.Delay(TimeSpan.FromMilliseconds(150), testLimit.Token);
            Assert.False(load.IsCompleted, "讀取尚未完整的回應本文時，期限到期前不得提前完成。");
            await Assert.ThrowsAsync<TimeoutException>(async () => await load.WaitAsync(testLimit.Token));
        }
        finally
        {
            server.Stop();
            // 正常驗證或前置失敗後都回收同一載入工作，避免跨案例保留 client。
            await Task.WhenAny(load, Task.Delay(TimeSpan.FromSeconds(5)));
            _ = load.Exception;
        }
    }

    /// <summary>
    /// 成功回應仍可完整反序列化，且原有無 timeout overload 保留既有使用方式。
    /// </summary>
    [Fact]
    public async Task WsdlLoader_ReadsSuccessfulDocumentAndKeepsLegacyOverload()
    {
        await using var server = new LoopbackServer(async context =>
        {
            var bytes = Encoding.UTF8.GetBytes(EmptyWsdl);
            context.Response.ContentType = "text/xml";
            context.Response.ContentLength64 = bytes.Length;
            await context.Response.OutputStream.WriteAsync(bytes);
            context.Response.Close();
        });

        Assert.Single(WsdlLoader.Load(server.Url, TimeSpan.FromSeconds(2)));
        Assert.Single(WsdlLoader.Load(server.Url));
    }

    /// <summary>
    /// 匯入鏈在第 33 份文件前拒絕，避免遠端 WSDL 以遞迴匯入無界消耗連線及記憶體。
    /// </summary>
    [Fact]
    public async Task WsdlLoader_RejectsImportChainAboveThirtyTwoDocuments()
    {
        await using var server = new LoopbackServer(async context =>
        {
            var index = int.Parse(context.Request.Url!.AbsolutePath.Trim('/'), CultureInfo.InvariantCulture);
            var nextIndex = (index + 1).ToString(CultureInfo.InvariantCulture);
            var body = index < 32
                ? $"<definitions xmlns=\"http://schemas.xmlsoap.org/wsdl/\"><import location=\"{context.Request.Url!.GetLeftPart(UriPartial.Authority)}/{nextIndex}\" /></definitions>"
                : EmptyWsdl;
            var bytes = Encoding.UTF8.GetBytes(body);
            context.Response.ContentType = "text/xml";
            context.Response.ContentLength64 = bytes.Length;
            await context.Response.OutputStream.WriteAsync(bytes);
            context.Response.Close();
        });

        var firstUrl = server.Url + "0";
        Assert.Throws<InvalidDataException>(() => WsdlLoader.Load(firstUrl, TimeSpan.FromSeconds(5)).ToList());
    }

    /// <summary>
    /// TCP server 接受 request 後以 RST 關閉 socket 且不送 HTTP status line，必須保留 Response 為 null 的原始 WebException。
    /// </summary>
    [Fact]
    public async Task WsTrustRequest_PreservesTransportFailureWithoutHttpResponse()
    {
        await using var server = new LoopbackResetServer();

        var exception = await InvokeWsTrustRequestAsync(server.Url);
        await server.WaitForResetAsync();

        var transportFailure = Assert.IsAssignableFrom<WebException>(exception);
        Assert.Null(transportFailure.Response);
    }

    /// <summary>
    /// HTTP 錯誤本文不是 XML SOAP 時必須保留解析拒絕，不能包裝成可重試的 WebException。
    /// </summary>
    [Fact]
    public async Task WsTrustRequest_RejectsMalformedHttpErrorAsProtocolFailure()
    {
        await using var server = new LoopbackServer(async context =>
        {
            var bytes = Encoding.UTF8.GetBytes("not-soap-xml");
            context.Response.StatusCode = 500;
            context.Response.ContentLength64 = bytes.Length;
            await context.Response.OutputStream.WriteAsync(bytes);
            context.Response.Close();
        });

        var exception = await InvokeWsTrustRequestAsync(server.Url);

        Assert.IsType<XmlException>(exception);
        Assert.IsNotType<WebException>(exception);
    }

    /// <summary>
    /// 透過既有 client assembly 的內部 request 型別執行合成 WS-Trust HTTP 呼叫，並釋放測試獨占的簽章雜湊。
    /// </summary>
    /// <param name="url">本案例 loopback listener 的根網址。</param>
    /// <returns>Execute 反射呼叫所包裝的原始失敗例外。</returns>
    private static async Task<Exception> InvokeWsTrustRequestAsync(string url)
    {
        var assembly = typeof(WsdlLoader).Assembly;
        var authenticatorType = assembly.GetType("PowerPlatform.Dataverse.Client.ADAuthHelpers.Authenticator", throwOnError: true)!;
        var requestType = assembly.GetType("PowerPlatform.Dataverse.Client.ADAuthHelpers.RequestSecurityToken", throwOnError: true)!;
        var authenticator = Activator.CreateInstance(authenticatorType, nonPublic: true)!;
        var request = Activator.CreateInstance(requestType, new object[] { Array.Empty<byte>() })!;
        var execute = requestType.GetMethod("Execute", BindingFlags.Instance | BindingFlags.Public, null,
            new[] { typeof(string), authenticatorType, typeof(TimeSpan) }, null)!;

        try
        {
            return await Task.Run(() =>
            {
                try
                {
                    execute.Invoke(request, new[] { url, authenticator, TimeSpan.FromSeconds(2) });
                    throw new Xunit.Sdk.XunitException("預期 WS-Trust 呼叫失敗。");
                }
                catch (TargetInvocationException exception) when (exception.InnerException != null)
                {
                    return exception.InnerException;
                }
            });
        }
        finally
        {
            var hashField = authenticatorType.GetField("_hash", BindingFlags.Instance | BindingFlags.NonPublic);
            (hashField?.GetValue(authenticator) as IDisposable)?.Dispose();
        }
    }

    /// <summary>
    /// 擁有單一測試案例的 loopback listener 與有限 handler 迴圈；DisposeAsync 停止接收並等待目前輸出工作結束。
    /// </summary>
    private sealed class LoopbackServer : IAsyncDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly Task _handlerTask;
        private readonly Func<HttpListenerContext, Task> _handler;

        /// <summary>
        /// 綁定可用的隨機本機埠並啟動合成 HTTP handler，不會監聽外部網路介面。
        /// </summary>
        /// <param name="handler">目前案例唯一擁有的 request 處理邏輯。</param>
        public LoopbackServer(Func<HttpListenerContext, Task> handler)
        {
            _handler = handler;
            var portListener = new TcpListener(System.Net.IPAddress.Loopback, 0);
            portListener.Start();
            var port = ((IPEndPoint)portListener.LocalEndpoint).Port;
            portListener.Stop();
            Url = $"http://127.0.0.1:{port}/";
            _listener.Prefixes.Add(Url);
            _listener.Start();
            _handlerTask = ServeOnceAsync();
        }

        /// <summary>取得本案例 listener 的 loopback 根網址。</summary>
        public string Url { get; }

        /// <summary>
        /// 關閉 listener 並等待接收迴圈 drain，確保測試結束時沒有仍持有 response stream 的背景工作。
        /// </summary>
        public async ValueTask DisposeAsync()
        {
            _listener.Stop();
            _listener.Close();
            try
            {
                await _handlerTask.WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (HttpListenerException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }

        /// <summary>
        /// 逐一處理本測試預期的 loopback request，直到 DisposeAsync 停止 listener。
        /// </summary>
        private async Task ServeOnceAsync()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext context;
                try
                {
                    context = await _listener.GetContextAsync();
                }
                catch (HttpListenerException) when (!_listener.IsListening)
                {
                    return;
                }

                try
                {
                    await _handler(context);
                }
                finally
                {
                    // 無論 handler 成功或拋錯，每個已接受 context 的 response 都由此 fixture 收尾。
                    try
                    {
                        context.Response.Close();
                    }
                    catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException or IOException)
                    {
                    }
                }
            }
        }
    }

    /// <summary>
    /// 以 TCP 層接收一筆連線後直接送 RST 關閉，提供不可能含 HTTP response 的傳輸故障注入。
    /// </summary>
    private sealed class LoopbackResetServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly Task _acceptAndCloseTask;

        /// <summary>
        /// 將暫用 listener 固定綁定 loopback 隨機埠，並立即啟動單次 accept-and-reset owner。
        /// </summary>
        public LoopbackResetServer()
        {
            _listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
            _listener.Start();
            var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            Url = $"http://127.0.0.1:{port}/";
            _acceptAndCloseTask = AcceptAndCloseAsync();
        }

        /// <summary>取得只供目前測試使用的 loopback HTTP URL。</summary>
        public string Url { get; }

        /// <summary>
        /// 等待 accept owner 已接收並關閉 client socket，讓測試能證明故障確由無 HTTP response 的 RST 注入造成。
        /// </summary>
        public async Task WaitForResetAsync() => await _acceptAndCloseTask.WaitAsync(TimeSpan.FromSeconds(5));

        /// <summary>
        /// 停止 listener 並等待已接收連線完成關閉，避免測試結束後留有 socket 或 accept task。
        /// </summary>
        public async ValueTask DisposeAsync()
        {
            _listener.Stop();
            try
            {
                await _acceptAndCloseTask.WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (SocketException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }

        /// <summary>
        /// 接受唯一連線後啟用零秒 linger，使 socket 以 reset 關閉並且不可能建立 HTTP response。
        /// </summary>
        private async Task AcceptAndCloseAsync()
        {
            using var client = await _listener.AcceptTcpClientAsync();
            client.Client.LingerState = new LingerOption(true, 0);
        }
    }
}

/// <summary>
/// 將有主機時限的 loopback 傳輸案例與同專案高併發的合成部署案例隔離；
/// 狀態仍由個別案例擁有，本集合不保存共用資源。
/// </summary>
[CollectionDefinition("Deployment transport deadlines", DisableParallelization = true)]
public sealed class DeploymentTransportDeadlineGroup
{
}
