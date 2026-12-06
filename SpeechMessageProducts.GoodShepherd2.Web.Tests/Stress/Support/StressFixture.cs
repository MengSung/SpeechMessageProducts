/*
檔案整體說明
目的與定位：G5-1 唯一離線壓力 owner，將產品 Program/F6/queue、F5 gateway、F11 計數
與真正 SDK HTTP 接到測試專用的資料、憑證、排程配額、單 Channel 假 LINE。
主要功能與流程：清空環境組態後用固定合成資料啟動產品，核對開通驗證和日常頁票證
的拒絕邊界。同一回合提供 G1-3／G2-1 核心服務及 G2-5 真實報名端點的合成權威資料端。
不中途替換產品 handler；推播先借入觀測 SDK，再跑正式 claim／CAS。
使用邊界與維護：每案有兩個 loopback 網路 owner、受限 in-memory 夾具、deadline 和
獨立 temp 目錄。先釋放 HTTP 隔離閘並等待所有呼叫，然後停止產品、關閉傳輸及假 LINE，
確認 listener 可重綁和庫內資源清空。完全不連接 D365、SQL、LINE、金流或測試站。
*/
using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Line.Messaging;
using LineMessagingProcessor.AspNetCore.Webhooks;
using LineMessagingProcessor.Core;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SpeechMessage.Hosting.Observability;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Enrollment;
using SpeechMessageProducts.GoodShepherd2.Web.Courses;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using SpeechMessageProducts.GoodShepherd2.Web.Observability;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Stress.Support;

/// <summary>只保留工作包與守門的 HTTP 狀態，避免離線探測輸出端點回應內容。</summary>
/// <param name="WorkPackage">待接入的原工作包。</param>
/// <param name="Status">真實產品本機 HTTP 狀態。</param>
internal sealed record StressPendingFlow(string WorkPackage, HttpStatusCode Status);

/// <summary>同 Channel 兩個 UTC 時段的宮格合成證據，取自實際到達假 API 的操作與被擋操作。</summary>
internal sealed record StressMenuHour(int Creates, int Deletes, int DeferredCreates, int DeferredDeletes,
    int NextHourCreates, int NextHourDeletes);

/// <summary>本案唯一各種資源擁有者，以獨立合成資料啟動正式產品入口。</summary>
internal sealed class StressFixture : IAsyncDisposable
{
    /// <summary>測試數字鍵長度與正式契約相符，使用非真實 Channel 的固定值。</summary>
    internal const string ChannelKey = "1000000001";
    private const string LoginChannel = "1000000002";
    private readonly StressDataverse data = new();
    private readonly GoodShepherd2TestHost product;
    private readonly HttpClient signer;
    private HttpClient? line;
    private GoodShepherd2LinePushGateway? gateway;
    private readonly HttpClient productHttp;
    private int disposed;

    /// <summary>本案擁有的課程、會員和報名純值資料端，只有 G2-5 端點會使用。</summary>
    internal StressCourseStore Courses { get; }

    /// <summary>測試專屬並且永遠只指向本案 Kestrel 的假送訊端點。</summary>
    internal LoopbackLineApi FakeLine { get; }
    /// <summary>本次產品 Host 的真 queue，不由測試直接 Dispose。</summary>
    internal IWebhookEventQueue Queue => product.Queue;
    /// <summary>本次產品 Host 的真 F11 觀測指標。</summary>
    internal HostingMeters Meters => product.Meters;
    /// <summary>真業務服務用同一批合成教會、組織和 Channel 建立此次回合。</summary>
    internal StressBusinessRound CreateBusinessRound() => new(data.Organization, Churches);

    /// <summary>各有不同 formal ID、品牌與綁定的二十個合成教會。</summary>
    internal IReadOnlyList<StressChurch> Churches => data.Churches;
    /// <summary>合成資料層已創建的租約數。</summary>
    internal int LeaseAcquires => data.Acquires;
    /// <summary>合成資料層實際歸還的租約數。</summary>
    internal int LeaseReleases => data.Releases;
    /// <summary>記憶體資料端在本次作用域持有的 send record 數。</summary>
    internal int RecordCount => data.RecordCount;
    /// <summary>取消後只有已標示不確定且待對帳的列可保留。</summary>
    internal int UncertainRecords => data.Uncertain;
    /// <summary>原 Kestrel 動態埠已證明可重綁。</summary>
    internal bool ProductPortReleased => product.PortReleased;

    /// <summary>套用測試依賴的唯一位置。產品真 F6 resolver 仍由 Program 建立並在 request scope 釋放。</summary>
    private StressFixture(LoopbackLineApi fakeLine)
    {
        FakeLine = fakeLine;
        Courses = new StressCourseStore(data.ChannelId, data.Churches, DateTimeOffset.UtcNow);
        signer = new HttpClient(new SyntheticTokenVerification(data.Churches));
        product = new GoodShepherd2TestHost(services =>
        {
            services.AddSingleton(new LiffIdTokenVerifier(signer, new ChurchClock()));
            services.AddSingleton<ICourseEnrollmentStore>(Courses);
            services.AddSingleton<ICourseScopeResolver>(Courses);
            services.AddSingleton<IDataverseConnectionManager>(provider => new ObservedDataverseConnectionManager(
                data.Manager, provider.GetRequiredService<HostingMeters>(), provider.GetRequiredService<ExceptionDiagnostics>()));
        }, new Dictionary<string, string?>
        {
            ["Liff:LoginChannelId"] = LoginChannel,
            ["Liff:MessagingChannelKey"] = ChannelKey
        });
        productHttp = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, UseProxy = false, MaxConnectionsPerServer = 24,
            ConnectTimeout = TimeSpan.FromSeconds(5)
        }) { Timeout = TimeSpan.FromSeconds(15) };
    }

    /// <summary>所有 gateway 外借依賴以同一次啟動擁有，部分初始化亦沿相同排空順序釋放。</summary>
    internal static async Task<StressFixture> StartAsync()
    {
        var fakeLine = await LoopbackLineApi.StartAsync().ConfigureAwait(false);
        StressFixture? fixture = null;
        try
        {
            fixture = new StressFixture(fakeLine);
            await fixture.product.InitializeAsync().ConfigureAwait(false);
            fixture.productHttp.BaseAddress = fixture.product.BaseAddress;
            fixture.line = new HttpClient(new PushBatchTrackingHandler(fixture.Meters, fakeLine.CreateTransport()))
            { Timeout = TimeSpan.FromSeconds(15) };
            var credential = new Mock<ILineCredentialExecutor>(MockBehavior.Strict);
            credential.Setup(item => item.ExecuteAsync(It.IsAny<string>(),
                It.IsAny<Func<LineChannelCredential, CancellationToken, Task<LinePushResult>>>(), It.IsAny<CancellationToken>()))
                .Returns<string, Func<LineChannelCredential, CancellationToken, Task<LinePushResult>>, CancellationToken>((channel, send, ct) =>
                {
                    if (channel != ChannelKey) throw new InvalidOperationException("Unknown synthetic Channel.");
                    return send(new LineChannelCredential(LoopbackLineApi.Credential), ct);
                });
            fixture.gateway = new(fixture.data.Organization, fixture.product.Services.GetRequiredService<IDataverseConnectionManager>(),
                credential.Object, new LinePushClient(fixture.line), fixture.product.Services.GetRequiredService<ExceptionDiagnostics>());
            return fixture;
        }
        catch
        {
            if (fixture is not null) await fixture.DisposeAsync().ConfigureAwait(false);
            else await fakeLine.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>呼叫固定產品本機路徑，只將 token 寫在目的請求，避免 DefaultRequestHeaders 共用。</summary>
    internal Task<HttpResponseMessage> GetAsync(string path, StressChurch church, CancellationToken ct) =>
        SendProductAsync(HttpMethod.Get, path, church, ct);

    /// <summary>以個別請求的合成教會登入送到 G2-5 真實 POST，回應所有權交給本案呼叫者。</summary>
    internal Task<HttpResponseMessage> EnrollAsync(StressChurch church, Guid course, CancellationToken ct) =>
        SendProductAsync(HttpMethod.Post, $"/api/courses/{course:D}/enroll", church, ct);

    /// <summary>唯一出站目的為本案產品 Kestrel，不將 bearer token 留在 HttpClient 或跨請求共享欄位。</summary>
    private async Task<HttpResponseMessage> SendProductAsync(HttpMethod method, string path, StressChurch church,
        CancellationToken ct)
    {
        if (path.Length == 0 || path[0] != '/' || path.StartsWith("//", StringComparison.Ordinal) || path.Contains('\\', StringComparison.Ordinal))
            throw new InvalidOperationException("Only fixed local product routes can be tested.");
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        request.Headers.Authorization = new("Bearer", church.LiffToken);
        return await productHttp.SendAsync(request, ct).ConfigureAwait(false);
    }

    /// <summary>使用所有教會相同的業務事件字串測完整租戶分區，caller 品牌提示故意與權威值不同。</summary>
    internal Task<LinePushGatewayResult> SendAsync(StressChurch church, string recipient, string operation,
        CancellationToken ct) => gateway!.SendAsync(new PushScope(GoodShepherd2Product.Name, ChannelKey,
            church.ChurchId, "foreign-brand-hint", null), [recipient], [new TextMessage(church.Marker)],
            MessageCategory.Operational, operation, ct);

    /// <summary>以可控期限等待正在執行的資源歸零，逾時保留原始取消例外。</summary>
    internal async Task WaitForDrainAsync(CancellationToken ct)
    {
        while (QueueOrTransportActive())
            await Task.Delay(20, ct).ConfigureAwait(false);
    }

    /// <summary>抽樣的確為現存 owner；沒有只以 Task 完成推論內部佇列已排空。</summary>
    private bool QueueOrTransportActive() => Meters.GetSnapshot() != new HostingMeterSnapshot(0, 0, 0, 0) ||
        FakeLine.ActivePushes != 0;

    /// <summary>壓力工作以真產品 quota 轉接與 SDK 到假 LINE；持久計數端採可控本機小時替身。</summary>
    internal async Task<StressMenuHour> RunMenuHourAsync(CancellationToken ct)
    {
        var budget = new SyntheticMenuBudget(data.ChannelId);
        var admission = new MenuBuildRateBudget(budget);
        var sdk = new LineMessagingClient(line!, LoopbackLineApi.Credential);
        var worker = Churches.Select((church, index) => Enumerable.Range(0, 6).Select(attempt =>
            CreateMenuAsync(admission, sdk, church, index * 6 + attempt, ct))).SelectMany(batch => batch).ToArray();
        var created = await Task.WhenAll(worker).ConfigureAwait(false);
        var menus = created.OfType<string>().ToArray();
        var deferredCreates = created.Length - menus.Length;
        var deletes = await Task.WhenAll(menus.Select(id => DeleteMenuAsync(admission, sdk, id, ct))).ConfigureAwait(false);
        var deletesDeferred = await Task.WhenAll(Churches.Select(_ => admission.TryAcquireDeleteAsync(data.ChannelId, ct))).ConfigureAwait(false);
        var before = new StressMenuHour(FakeLine.MenuCreates, FakeLine.MenuDeletes, deferredCreates,
            deletesDeferred.Count(allowed => !allowed), 0, 0);

        budget.AdvanceUtcHour();
        var nextId = await CreateMenuAsync(admission, sdk, Churches[0], 121, ct).ConfigureAwait(false);
        if (nextId is null || !await DeleteMenuAsync(admission, sdk, nextId, ct).ConfigureAwait(false))
            throw new InvalidOperationException("Synthetic next UTC hour did not admit a fresh operation.");
        return before with { NextHourCreates = FakeLine.MenuCreates - before.Creates, NextHourDeletes = FakeLine.MenuDeletes - before.Deletes };
    }

    /// <summary>在真正 SDK 呼叫前等候產品配額，未取得額度時完全沒有 HTTP。</summary>
    private async Task<string?> CreateMenuAsync(MenuBuildRateBudget admission, LineMessagingClient sdk,
        StressChurch church, int attempt, CancellationToken ct)
    {
        if (!await admission.TryAcquireCreateAsync(data.ChannelId, ct).ConfigureAwait(false)) return null;
        ct.ThrowIfCancellationRequested();
        return await sdk.CreateRichMenuAsync(new RichMenu
        {
            Name = FormattableString.Invariant($"{church.Marker}-{attempt}"), ChatBarText = "測試宮格", Size = new ImagemapSize(2500, 843),
            Areas = []
        }).ConfigureAwait(false);
    }

    /// <summary>刪除僅可使用此次 provider 回發的合成 ID，限制未取得時從不呼叫任意路徑。</summary>
    private async Task<bool> DeleteMenuAsync(MenuBuildRateBudget admission, LineMessagingClient sdk, string menuId, CancellationToken ct)
    {
        if (!await admission.TryAcquireDeleteAsync(data.ChannelId, ct).ConfigureAwait(false)) return false;
        ct.ThrowIfCancellationRequested();
        await sdk.DeleteRichMenuAsync(menuId).ConfigureAwait(false);
        return true;
    }

    /// <summary>日常靜態頁可載入，缺當頁票時業務入口必須拒絕；合成身分亦不能取得未授權開通案件。</summary>
    internal async Task<IReadOnlyList<StressPendingFlow>> ProbeUnavailableFlowsAsync(CancellationToken ct)
    {
        var all = await Task.WhenAll(Churches.Select(async church =>
        {
            using var activation = await GetAsync("/api/onboarding/activate/00000000-0000-4000-8000-000000000001", church, ct)
                .ConfigureAwait(false);
            Assert.Equal(HttpStatusCode.Unauthorized, activation.StatusCode);
            Assert.Empty(await activation.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));

            // 已整合的靜態頁本身沒有授權語意，以需要當頁票證的正式 API 驗證資料守門。
            using var page = await GetAsync("/liff/daily/index.html", church, ct).ConfigureAwait(false);
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
            using var directory = await GetAsync("/api/gs2/daily/proxy-directory", church, ct).ConfigureAwait(false);
            Assert.Equal(HttpStatusCode.PreconditionRequired, directory.StatusCode);
            Assert.True(directory.Headers.CacheControl?.NoStore);
            Assert.Empty(await directory.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));

            return new StressPendingFlow[]
            {
                new("G1-3", activation.StatusCode),
                new("G2-1", directory.StatusCode)
            };
        })).ConfigureAwait(false);
        return all.SelectMany(rows => rows).ToArray();
    }

    /// <summary>關閉順序先排空實際 gateway，再 Dispose 客戶端、Host、假 provider 及資料。</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        FakeLine.ReleasePushes();
        try
        {
            if (gateway is not null) await gateway.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            try
            {
                productHttp.Dispose();
                line?.Dispose();
                await product.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                signer.Dispose();
                try { await FakeLine.DisposeAsync().ConfigureAwait(false); }
                finally
                {
                    try { Courses.Clear(); }
                    finally { data.Clear(); }
                }
            }
        }
    }

    /// <summary>共用 F6 verifier 的最低外部替身，只有此案的合成 token 能換取有效測試主體。</summary>
    private sealed class SyntheticTokenVerification(IReadOnlyList<StressChurch> churches) : HttpMessageHandler
    {
        /// <summary>不進行網路；只驗官方 verifier 生成的表單中具名合成 ID token 和部署 audience。</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var form = await request.Content!.ReadAsStringAsync(ct).ConfigureAwait(false);
            var token = form.Split('&').Single(field => field.StartsWith("id_token=", StringComparison.Ordinal))["id_token=".Length..];
            var church = churches.SingleOrDefault(row => row.LiffToken == token);
            return church is null
                ? new HttpResponseMessage(HttpStatusCode.BadRequest)
                : new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(JsonSerializer.Serialize(new { aud = LoginChannel, sub = church.LineId, exp = 1893456000L }),
                        Encoding.UTF8, "application/json")
                };
        }
    }

    /// <summary>模擬 F4 共用下層原子小時預算。只接受一個 Channel、兩種操作與兩個 UTC 小時。</summary>
    private sealed class SyntheticMenuBudget(Guid channel) : IChannelRateBudget
    {
        private readonly ConcurrentDictionary<(int Hour, string Operation), int> counter = new();
        private int hour;
        /// <summary>測試明確跨小時，不建立時計、背景排程或睡眠。</summary>
        internal void AdvanceUtcHour() => Interlocked.Increment(ref hour);
        /// <summary>只模擬真 F4 外部的原子資源 owner；SQL 多程序語意另以實機或既有隔離測試驗證。</summary>
        public Task<bool> TryAcquireAsync(string product, string channelKey, string operation, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var utcHour = Volatile.Read(ref hour);
            if (product != GoodShepherd2Product.Name || channelKey != channel.ToString("N") ||
                operation is not ("richmenu-create" or "richmenu-delete") || utcHour is < 0 or > 1)
                throw new InvalidOperationException("Unexpected synthetic quota scope.");
            var current = counter.AddOrUpdate((utcHour, operation), 1, (_, existing) => checked(existing + 1));
            return Task.FromResult(current <= 100);
        }
    }
}
