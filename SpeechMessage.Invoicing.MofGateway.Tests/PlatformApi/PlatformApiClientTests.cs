/*
 * 檔案整體說明
 * 目的與定位：封住 E8 送件、回覆關聯、超時與資料遮罩的離線驗收契約。
 * 主要功能與流程：沿用正式註冊的命名客戶端規則，換成單一合成處理器攔截請求；驗證所有表單欄位、
 * 拒絕正式主機，注入錯配摘要、重複欄位及超大回覆並確認未知結果和告警。不連線任何平台。
 * 使用邊界與維護：個別測試擁有 DI、告警與唯一暫存目錄；先釋放告警，再釋放工廠，最後清除目錄。
 * 合成處理器只在一次呼叫取樣，並由根測試容器確定性釋放；不保留個資或測試平台秘密。
 */
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SpeechMessage.Invoicing.Models;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;

namespace SpeechMessage.Invoicing.MofGateway.PlatformApi;

/// <summary>以可判斷的合成回覆驗證命名 HTTP 工廠與請求生命週期。</summary>
public sealed class PlatformApiClientTests
{
    private const string SyntheticApp = "synthetic-offline-app";
    private const string SyntheticKey = "synthetic-offline-key";
    private const string Serial = "0000000001";
    private static readonly Uri OfflineEndpoint = new("https://query.example.invalid/test");

    /// <summary>四種 action 的 POST 逐欄比較，驗證只有兩種統編查詢送序號和簽名。</summary>
    [Theory]
    [InlineData("bcv", "barCode", "isExist", false, true)]
    [InlineData("preserveCodeCheck", "pCode", "isExist", false, true)]
    [InlineData("qryBanUnitTp", "ban", "banUnitTpStatus", true, false)]
    [InlineData("qryRecvRout", "ban", "recvRoutStatus", true, true)]
    public async Task HttpForm_UsesExactFieldsAndCorrelatesResult(
        string action, string inputKey, string statusKey, bool requiresSignature, bool withTxId)
    {
        var input = requiresSignature ? "00000000" : "合成測試 + %";
        await using var scope = new QueryFixture(async (request, cancellation) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal(OfflineEndpoint, request.RequestUri);
            Assert.Equal("application/x-www-form-urlencoded", request.Content!.Headers.ContentType!.MediaType);
            var form = ParseForm(await request.Content.ReadAsStringAsync(cancellation));
            Assert.Equal(action, form["action"]);
            Assert.Equal("1.0", form["version"]);
            Assert.Equal(SyntheticApp, form["appId"]);
            Assert.Equal(input, form[inputKey]);
            Assert.Equal(withTxId, form.ContainsKey("TxID"));
            if (withTxId)
            {
                Assert.True(Guid.TryParseExact(form["TxID"], "N", out _));
            }

            if (requiresSignature)
            {
                Assert.Equal(Serial, form["serial"]);
                Assert.Equal("1796180460", form["timeStamp"]);
                var signature = form["signature"];
                form.Remove("signature");
                var material = string.Join('&', form.OrderBy(x => x.Key, StringComparer.Ordinal)
                    .Select(x => x.Key + "=" + x.Value));
                Assert.Equal(IndependentMac(material), signature);
            }

            Assert.Equal(4 + (withTxId ? 1 : 0) + (requiresSignature ? 2 : 0), form.Count);
            return JsonReply(new Dictionary<string, string>
            {
                [requiresSignature ? "version" : "v"] = "1.0",
                ["code"] = "200",
                ["msg"] = "合成回覆",
                [statusKey] = "Y",
                [requiresSignature ? "hashSerial" : "TxID"] = requiresSignature ? IndependentMac(Serial) : form["TxID"],
            });
        });

        var result = await CallAsync(scope.Client, action, input);
        Assert.Equal(PlatformQueryStatus.Positive, result.Status);
        Assert.Equal("200", result.KnownCode);
        Assert.Equal(requiresSignature ? 1 : 0, scope.Allocations);
        Assert.Equal(1, scope.Calls);
    }


    /// <summary>結束主機容器時立即釋放命名 HTTP 傳輸，避免連線池等到工廠背景清理。</summary>
    [Fact]
    public async Task NamedTransport_HostDisposalReleasesHandler()
    {
        using var handler = new MockHandler((_, _) =>
            throw new InvalidOperationException("本案例只驗證生命週期，不應發出請求。"));
        var services = new ServiceCollection();
        services.AddLogging();
        PlatformApiRegistration.ConfigureTransport(services, () => handler);

        await using (var provider = services.BuildServiceProvider())
        {
            using var client = provider.GetRequiredService<IHttpClientFactory>()
                .CreateClient(PlatformApiClient.ClientName);
            Assert.Equal(0, handler.DisposeCount);
        }

        Assert.Equal(1, handler.DisposeCount);
    }

    /// <summary>讓有效形狀帶錯誤摘要、短摘要或不同序號；這些回覆必須是未知並寫一筆告警。</summary>
    [Theory]
    [InlineData("different-serial")]
    [InlineData("short-mac")]
    [InlineData("missing")]
    public async Task HashSerial_Mismatch_IsUnknownAndAlerts(string fault)
    {
        var hash = fault switch
        {
            "different-serial" => IndependentMac("0000000002"),
            "short-mac" => Convert.ToBase64String(new byte[20]),
            _ => "",
        };
        await using var scope = new QueryFixture((_, _) => Task.FromResult(JsonReply(new
        {
            version = "1.0",
            code = "200",
            msg = "合成回覆",
            banUnitTpStatus = "N",
            hashSerial = hash,
        })));

        var result = await scope.Client.QueryBusinessTypeAsync("00000000");
        Assert.Equal(default, result);
        Assert.Contains("Invoicing.PlatformApi.BusinessType", Assert.Single(scope.LogLines()), StringComparison.Ordinal);
    }

    /// <summary>正式主機即便大小寫或 FQDN 尾點變化仍拒絕；不接受未設定或非 HTTPS 的輸入。</summary>
    [Theory]
    [InlineData("https://www-vc.einvoice.nat.gov.tw/BIZAPIVAN/biz")]
    [InlineData("https://EINVOICE.NAT.GOV.TW./")]
    [InlineData("http://query.example.invalid/")]
    [InlineData("https://user@query.example.invalid/")]
    [InlineData(null)]
    public void ProductionHost_RefusedOutsideProduction(string? address)
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            PlatformApiClient.ValidateTestEndpoint(address is null ? null : new Uri(address)));

        Assert.Contains("已核定的 HTTPS 測試網址", error.Message, StringComparison.Ordinal);
        using var productionHandler = PlatformApiClient.CreateHandler();
        Assert.False(productionHandler.AllowAutoRedirect);
        Assert.False(productionHandler.UseCookies);
        Assert.Equal(0, productionHandler.MaxResponseDrainSize);
    }

    /// <summary>將合成秘密與載具值放入真實 HTTP 例外，驗證共用入口的診斷保留型別但不保留原文。</summary>
    [Fact]
    public async Task PlatformApi_NoSecretsInLogs()
    {
        var carrier = "/" + new string('T', 7);
        await using var scope = new QueryFixture((_, _) =>
            throw new HttpRequestException(string.Join(' ', SyntheticApp, SyntheticKey, carrier)));

        Assert.Equal(default, await scope.Client.CheckMobileBarcodeAsync(carrier));
        var message = Assert.Single(scope.LogLines());
        Assert.Contains(nameof(HttpRequestException), message, StringComparison.Ordinal);
        Assert.DoesNotContain(SyntheticApp, message, StringComparison.Ordinal);
        Assert.DoesNotContain(SyntheticKey, message, StringComparison.Ordinal);
        Assert.DoesNotContain(carrier, message, StringComparison.Ordinal);
    }


    /// <summary>平台可能在 msg 回聲秘密。關聯有效時仍只採用列舉結論及固定規格碼。</summary>
    [Theory]
    [InlineData("200", "Y", PlatformQueryStatus.Positive, false)]
    [InlineData("200", "N", PlatformQueryStatus.Negative, false)]
    [InlineData("611", "N", PlatformQueryStatus.InvalidInput, false)]
    [InlineData("500", "N", PlatformQueryStatus.Unknown, true)]
    [InlineData("997", "N", PlatformQueryStatus.ConfigurationError, true)]
    public async Task ResponseDiagnostics_DiscardEchoedInputAndCredentials(
        string code, string isExist, PlatformQueryStatus expected, bool hasIncident)
    {
        var carrier = "/" + new string('Q', 7);
        await using var scope = new QueryFixture(async (request, cancellationToken) =>
        {
            var form = ParseForm(await request.Content!.ReadAsStringAsync(cancellationToken));
            return JsonReply(new
            {
                v = "1.0",
                code,
                msg = string.Join(' ', carrier, SyntheticApp, SyntheticKey),
                isExist,
                TxID = form["TxID"],
            });
        });

        var result = await scope.Client.CheckMobileBarcodeAsync(carrier);
        Assert.Equal(expected, result.Status);
        Assert.Equal(code, result.KnownCode);
        if (hasIncident)
        {
            var message = Assert.Single(scope.LogLines());
            Assert.DoesNotContain(carrier, message, StringComparison.Ordinal);
            Assert.DoesNotContain(SyntheticApp, message, StringComparison.Ordinal);
            Assert.DoesNotContain(SyntheticKey, message, StringComparison.Ordinal);
        }
        else
        {
            Assert.Empty(scope.LogLines());
        }
    }

    /// <summary>未知 Content-Length 的惡意串流只可讀上限加一位元組，回覆與本文均由查詢釋放。</summary>
    [Fact]
    public async Task ChunkedBody_StopsAtBoundAndDisposesContent()
    {
        using var body = new ControlledBody(block: false);
        await using var scope = new QueryFixture((_, _) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) }));

        Assert.Equal(default, await scope.Client.CheckDonationCodeAsync("test"));
        Assert.Equal(16 * 1024 + 1, body.BytesRead);
        Assert.True(body.Disposed);
        Assert.Single(scope.LogLines());
    }

    /// <summary>回覆已收到標頭時取消，等待中的本文讀取歸零且回覆釋放。正常取消不告警。</summary>
    [Fact]
    public async Task ChunkedBody_CallerCancellationDrainsAndDisposesContent()
    {
        using var body = new ControlledBody(block: true);
        await using var scope = new QueryFixture((_, _) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) }));
        using var caller = new CancellationTokenSource();
        var pending = scope.Client.CheckDonationCodeAsync("test", caller.Token);
        await body.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        caller.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.True(body.Disposed);
        Assert.Equal(0, body.ActiveReads);
        Assert.Empty(scope.LogLines());
    }

    /// <summary>注入未做重導的 302、重複的 JSON 欄位與超長內容；三種均只送一次且須告警。</summary>
    [Theory]
    [InlineData("redirect")]
    [InlineData("duplicate")]
    [InlineData("oversized")]
    public async Task UncertainHttpReply_IsUnknownAndOnlySendsOnce(string fault)
    {
        await using var scope = new QueryFixture((_, _) =>
        {
            return Task.FromResult(fault switch
            {
                "redirect" => new HttpResponseMessage(HttpStatusCode.Redirect),
                "duplicate" => MakeReply("""{"v":"1.0","code":"200","code":"611"}"""),
                _ => MakeReply(new string('X', 17 * 1024)),
            });
        });

        Assert.Equal(default, await scope.Client.CheckDonationCodeAsync("test"));
        Assert.Equal(1, scope.Calls);
        Assert.Single(scope.LogLines());
    }

    /// <summary>以等待取消的假網路注入超時或呼叫端取消；離開前必須結束假請求並按故障類別告警。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancellationOrTimeout_DrainsRequestAndClassifies(bool callerCancels)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = 0;
        await using var scope = new QueryFixture(async (_, cancellation) =>
        {
            Interlocked.Increment(ref active);
            try
            {
                started.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellation);
                throw new InvalidOperationException("合成請求只允許取消完成。");
            }
            finally
            {
                Interlocked.Decrement(ref active);
            }
        }, callerCancels ? TimeSpan.FromSeconds(5) : TimeSpan.FromMilliseconds(200));
        using var caller = new CancellationTokenSource();
        var request = scope.Client.CheckMobileBarcodeAsync("test", caller.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        if (callerCancels)
        {
            caller.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
            Assert.Empty(scope.LogLines());
        }
        else
        {
            Assert.Equal(default, await request);
            Assert.Single(scope.LogLines());
        }

        Assert.Equal(0, Volatile.Read(ref active));
    }

    /// <summary>交錯兩個呼叫端並故意反轉回覆次序，確認無共用 TxID、暫存結果或跨呼叫的資料。</summary>
    [Fact]
    public async Task ConcurrentQueries_OutOfOrderRepliesRetainOwnCorrelation()
    {
        var registered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string? firstId = null;
        string? secondId = null;
        await using var scope = new QueryFixture(async (request, cancellation) =>
        {
            var form = ParseForm(await request.Content!.ReadAsStringAsync(cancellation));
            var first = form["pCode"] == "synthetic-a";
            if (first)
            {
                firstId = form["TxID"];
                registered.TrySetResult();
                await release.Task.WaitAsync(cancellation);
            }
            else
            {
                secondId = form["TxID"];
            }

            return JsonReply(new { v = "1.0", code = "200", msg = "合成", isExist = first ? "Y" : "N", TxID = form["TxID"] });
        });

        var firstPending = scope.Client.CheckDonationCodeAsync("synthetic-a");
        await registered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            Assert.Equal(PlatformQueryStatus.Negative,
                (await scope.Client.CheckDonationCodeAsync("synthetic-b")).Status);
        }
        finally
        {
            release.TrySetResult();
        }

        Assert.Equal(PlatformQueryStatus.Positive, (await firstPending).Status);
        Assert.NotEqual(firstId, secondId);
        Assert.Equal(2, scope.Calls);
        Assert.Empty(scope.LogLines());
    }

    /// <summary>使用伺服器已核對的完整範圍綁定同一設定。其他賣方、產品、租戶或正式環境均不得借用 AppID。</summary>
    [Fact]
    public async Task CoreQuery_OnlyUsesCredentialsForConfiguredSeller()
    {
        await using var fixture = new QueryFixture(async (request, cancellationToken) =>
        {
            var fields = ParseForm(await request.Content!.ReadAsStringAsync(cancellationToken));
            Assert.Equal(SyntheticApp, fields["appId"]);
            return JsonReply(new { v = "1.0", code = "200", msg = "合成", isExist = "N", TxID = fields["TxID"] });
        });
        var scope = new SellerScope(Guid.NewGuid(), "SyntheticProduct", SellerKind.Tenant, Guid.NewGuid());
        var profile = new SellerProfile(scope, "00000000", "測試賣方", "synthetic-channel",
            IssueMode.Managed, InvoicingEnvironment.Test, 0, false);
        var gateway = new SellerBoundPlatformQueries(fixture.Client, scope);
        SellerProfile[] mismatches =
        [
            profile with { Scope = scope with { SellerId = Guid.NewGuid() } },
            profile with { Scope = scope with { Product = "UnrelatedSyntheticProduct" } },
            profile with { Scope = scope with { TenantId = Guid.NewGuid() } },
            profile with { Scope = scope with { Kind = SellerKind.Platform, TenantId = null } },
            profile with { Environment = InvoicingEnvironment.Production },
        ];
        var results = await Task.WhenAll(mismatches.Select(candidate => gateway.LookupMobileBarcodeAsync(
            candidate, "合成查詢", CancellationToken.None)));
        Assert.All(results, result => Assert.Equal(PlatformVerification.Unknown, result.Verification));
        Assert.Equal(0, fixture.Calls);
        Assert.Equal(0, fixture.Allocations);

        var authorized = await gateway.LookupMobileBarcodeAsync(profile, "合成查詢", CancellationToken.None);
        Assert.Equal(PlatformVerification.DoesNotExist, authorized.Verification);
        Assert.Equal("200", authorized.Code);
        Assert.Equal(1, fixture.Calls);
    }

    /// <summary>從合成表單逆向讀取需驗證欄位；重複鍵由字典建立器拒絕。</summary>
    private static Dictionary<string, string> ParseForm(string body) =>
        body.Split('&').Select(field => field.Split('=', 2)).ToDictionary(
            parts => WebUtility.UrlDecode(parts[0]), parts => WebUtility.UrlDecode(parts[1]), StringComparer.Ordinal);

    /// <summary>用測試自有實作驗證簽名格式及構造合成回覆關聯，不借用產品協定方法。</summary>
    private static string IndependentMac(string material) =>
        Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes(SyntheticKey), Encoding.UTF8.GetBytes(material)));

    /// <summary>用測試資料物件產生離線回覆，不接觸平台 JSON 樣本中的帳號。</summary>
    private static HttpResponseMessage JsonReply<T>(T value) => MakeReply(JsonSerializer.Serialize(value));

    /// <summary>單一假網路回覆由產品透過 using 接管內容。</summary>
    private static HttpResponseMessage MakeReply(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };

    /// <summary>把四種離線案例映射到可供消費端使用的公開查詢入口。</summary>
    private static Task<PlatformQueryResult> CallAsync(PlatformApiClient client, string action, string input) => action switch
    {
        "bcv" => client.CheckMobileBarcodeAsync(input),
        "preserveCodeCheck" => client.CheckDonationCodeAsync(input),
        "qryBanUnitTp" => client.QueryBusinessTypeAsync(input),
        "qryRecvRout" => client.QueryReceiveRouteAsync(input),
        _ => throw new ArgumentOutOfRangeException(nameof(action)),
    };

    /// <summary>每個離線案例的唯一 owner；釋放次序確保告警已排空才刪除唯一目錄。</summary>
    private sealed class QueryFixture : IAsyncDisposable, IPlatformApiSerialStore
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "ei-platform-api-" + Guid.NewGuid().ToString("N"));
        private readonly ExceptionDiagnostics _diagnostics;
        private readonly ServiceProvider _provider;
        private readonly MockHandler _handler;

        /// <summary>在記憶體切換到合成交換，並借用本測試固定時鐘與序號。</summary>
        internal QueryFixture(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> callback,
            TimeSpan? timeout = null)
        {
            _diagnostics = new ExceptionDiagnostics(_directory, outputOptions:
                new ExceptionOutputOptions(writeExceptionLog: true, sendLine: false));
            _handler = new MockHandler(callback);
            var services = new ServiceCollection();
            services.AddLogging();
            PlatformApiRegistration.ConfigureTransport(services, () => _handler);
            _provider = services.BuildServiceProvider();
            Client = new PlatformApiClient(_provider.GetRequiredService<IHttpClientFactory>(), this, _diagnostics,
                new FixedClock(), OfflineEndpoint, SyntheticApp, SyntheticKey, 60, timeout ?? TimeSpan.FromSeconds(5));
        }

        /// <summary>借用案例的假交換及共享測試告警 owner，僅可在案例生命週期內呼叫。</summary>
        internal PlatformApiClient Client { get; }

        /// <summary>透過假交換外層計數，供故障後確認只有一次送出。</summary>
        internal int Calls => _handler.Calls;

        /// <summary>單次固定序號存放器被呼叫的次數；無持久狀態。</summary>
        internal int Allocations { get; private set; }

        /// <summary>確認查詢綁定合成應用並傳入取消權限，不模擬 SQL 的原子保證。</summary>
        public Task<string> NextAsync(string appId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.Equal(SyntheticApp, appId);
            ++Allocations;
            return Task.FromResult(Serial);
        }

        /// <summary>讀回個別案例的告警，不收集外部系統資訊。</summary>
        internal string[] LogLines()
        {
            var path = Path.Combine(_directory, "Exception.log");
            return File.Exists(path) ? File.ReadAllLines(path) : [];
        }

        /// <summary>先結束告警，再結束容器擁有的傳輸，最後清除該案例建立的暫存資料。</summary>
        public async ValueTask DisposeAsync()
        {
            await _diagnostics.DisposeAsync();
            await _provider.DisposeAsync();
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
    }

    /// <summary>把本案例的請求交給受控回呼，不持有任何網路連線。</summary>
    private sealed class MockHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> callback)
        : HttpMessageHandler
    {
        /// <summary>記數只隸屬此測試的處理器，不以 static 累積。</summary>
        private int _calls;

        internal int Calls => Volatile.Read(ref _calls);


        /// <summary>記錄測試容器是否已釋放借用的合成傳輸。</summary>
        internal int DisposeCount { get; private set; }

        /// <summary>累計被 owner 處置的次數，測試會確認根容器先於工廠背景清理處置。</summary>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                ++DisposeCount;
            }

            base.Dispose(disposing);
        }

        /// <summary>把 caller 或內部 timeout 的取消流向合成網路，讓清理測試直接觀察。</summary>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            return callback(request, cancellationToken);
        }
    }


    /// <summary>無長度的合成 HTTP 本文，可填滿任何讀取請求或等待取消。回覆是釋放 owner。</summary>
    private sealed class ControlledBody(bool block) : Stream
    {
        /// <summary>讓測試於實際進入本文讀取後才觸發取消，排除時序猜測。</summary>
        internal TaskCompletionSource ReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>只累計此串流供應的字元位元組，確認超限時未繼續讀取。</summary>
        internal int BytesRead { get; private set; }

        /// <summary>供測試確認取消排空後沒有進行中的讀取。</summary>
        internal int ActiveReads { get; private set; }

        /// <summary>回覆釋放後觀察到的清理旗標。</summary>
        internal bool Disposed { get; private set; }

        /// <summary>模擬只有非同步讀取能力的回覆串流。</summary>
        public override bool CanRead => true;
        /// <summary>測試無法預告 Content-Length，不能由串流位置推得長度。</summary>
        public override bool CanSeek => false;
        /// <summary>回覆由平台供應，只允許讀取。</summary>
        public override bool CanWrite => false;
        /// <summary>固定拒絕查詢大小，讓產品實際驗證讀取上限。</summary>
        public override long Length => throw new NotSupportedException();
        /// <summary>不提供可被重複使用的游標。</summary>
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        /// <summary>注入有界讀取或真實 token 取消；結束時清除操作狀態。</summary>
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ++ActiveReads;
            try
            {
                ReadStarted.TrySetResult();
                if (block)
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                }

                buffer.Span.Fill((byte)'X');
                BytesRead += buffer.Length;
                return buffer.Length;
            }
            finally
            {
                --ActiveReads;
            }
        }

        /// <summary>標記回覆 owner 的釋放，不持有其他共享資源。</summary>
        protected override void Dispose(bool disposing)
        {
            Disposed |= disposing;
            base.Dispose(disposing);
        }

        /// <summary>串流不支援寫入或 flush。</summary>
        public override void Flush() => throw new NotSupportedException();
        /// <summary>要求受測程式使用可取消的非同步讀取。</summary>
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        /// <summary>非可搜尋串流一律拒絕移動。</summary>
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        /// <summary>模擬本文不支援變更長度。</summary>
        public override void SetLength(long value) => throw new NotSupportedException();
        /// <summary>模擬本文不支援寫入。</summary>
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>只替換簽名的 UTC 取樣，繼承一般計時器以測試真實取消傳遞。</summary>
    private sealed class FixedClock : TimeProvider
    {
        /// <summary>傳回可預測但與執行時間無關的固定 UTC 時刻。</summary>
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeSeconds(1796180400);
    }
}
