/*
檔案整體說明
目的與定位：提供 G1-0a 及後續線別可共用的真實 Web Host 測試 fixture，走產品 `Program.BuildApplication` 完整管線。
主要流程：每案建立獨立 Development WebApplicationBuilder、單案 temp content root、合成設定來源與可選的案內設定覆寫、127.0.0.1 動態埠，
覆寫合成官方 LIFF token verifier、固定假時鐘、假推播 gateway、記憶體 selection 與 A/B 教會 SDK projection；產品 actor resolver
使用單案 HttpClientHandler，所有回應合成且不連 LINE。端點由 Program/F6/lane 真實註冊並由 Kestrel 處理。
信任與隔離：fixture 清除 builder 預設組態來源，不讀機器環境或 User Secrets。假 LIFF identity 仍經正式 verifier
解析流程與 server-owned resolver 對應 A/B tenant，caller 不得提供租戶或角色；教會 fixture 只存在當案記憶體。
資源與失敗：fixture 是每個測試唯一 owner；初始化失敗亦會 Stop／Dispose 部分建立的 Host。DisposeAsync 先 Stop Host、
再 Dispose WebApplication、驗證動態 listener 已關閉、釋放合成 verifier client，最後刪除自己建立的 temp root。
不擁有未觀察背景 task；計時器使用固定 TimeProvider。驗證由 Web.Tests 的 CompositionTests 執行，離線測試不代表 LiveGS2。
*/
using System.Net;
using System.Net.Sockets;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using LineMessagingProcessor.Core.Gateway;
using LineMessagingProcessor.AspNetCore.Webhooks;
using LineMessagingProcessor.AspNetCore.Webhooks.Queue;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Localization;
using SpeechMessage.Hosting.Observability;
using SpeechMessageProducts.GoodShepherd2.Web;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Channels;
using Moq;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;

/// <summary>單一案例擁有的 Kestrel 與 Program pipeline fixture，不能共用至另一個測試或保留使用者狀態。</summary>
public sealed class GoodShepherd2TestHost : IAsyncLifetime, IDisposable
{
    /// <summary>本次唯一擁有的教會 A seed，不與其他 fixture 共用。</summary>
    public static readonly Guid ChurchA = Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa");

    /// <summary>本次唯一擁有的教會 B seed，與 A 有不同穩定資料列識別。</summary>
    public static readonly Guid ChurchB = Guid.Parse("bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb");

    private readonly string contentRoot = Path.Combine(Path.GetTempPath(), "gs2-test-host-" + Guid.NewGuid().ToString("N"));
    private readonly OwnedVerificationHandler verificationHandler = new();
    private readonly Action<IServiceCollection>? configureServices;
    private readonly IReadOnlyDictionary<string, string?> configurationOverrides;
    private readonly HttpClient verificationClient;
    private WebApplication? application;
    private HttpClient? client;
    private Uri? baseAddress;
    private bool disposed;
    private bool hostStopped;
    private bool portReleased;
    private int pushCalls;
    private int leaseAcquires;
    private int leaseReleases;
    private bool applicationStarted;

    /// <summary>建立本 fixture 唯一的 verifier transport owner；不允許網路回退。</summary>
    public GoodShepherd2TestHost() : this(null, null) { }

    /// <summary>建立可注入啟動衝突的獨立 Host，供測試證明 hosted lifecycle 驗證先於工作啟動。</summary>
    /// <param name="configureServices">只作用於此 Host 的合成服務覆寫。</param>
    internal GoodShepherd2TestHost(Action<IServiceCollection>? configureServices)
        : this(configureServices, null) { }

    /// <summary>建立可使用單案合成設定的獨立 Host；覆寫僅加入本 fixture 的 in-memory provider。</summary>
    /// <param name="configureServices">只作用於此 Host 的合成服務覆寫。</param>
    /// <param name="configurationOverrides">此案例專屬且已複製的合成設定值，不讀取 User Secrets 或機器環境。</param>
    internal GoodShepherd2TestHost(Action<IServiceCollection>? configureServices,
        IReadOnlyDictionary<string, string?>? configurationOverrides)
    {
        this.configureServices = configureServices;
        this.configurationOverrides = configurationOverrides is null
            ? new Dictionary<string, string?>(StringComparer.Ordinal)
            : new Dictionary<string, string?>(configurationOverrides, StringComparer.Ordinal);
        verificationClient = new HttpClient(verificationHandler, disposeHandler: true);
    }

    /// <summary>啟動真實產品管線；來源組態僅含合成資料，不載入 machine environment 或 User Secrets。</summary>
    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(contentRoot);
        try
        {
            var repository = FindRepositoryRoot();
            var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions
            {
                Args = [],
                EnvironmentName = Environments.Development,
                ApplicationName = typeof(Program).Assembly.FullName,
                ContentRootPath = contentRoot,
                WebRootPath = Path.Combine(repository.FullName, "SpeechMessageProducts.GoodShepherd2.Web", "wwwroot")
            });
            builder.WebHost.UseKestrel();
            builder.WebHost.UseSetting(WebHostDefaults.PreventHostingStartupKey, "true");
            builder.Configuration.AddInMemoryCollection(Configuration(configurationOverrides));
            builder.Services.AddLogging();
            builder.WebHost.UseUrls("http://127.0.0.1:0");

            // 各測試 Host 自己的暫存金鑰環不會讀寫機器或其他 Host 的金鑰。
            builder.Services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
            builder.Services.AddSingleton<TimeProvider>(new FixedTimeProvider());
            builder.Services.AddSingleton<ICurrentTenantSelectionStore, MemoryTenantSelectionStore>();
            builder.Services.AddSingleton(new LiffIdTokenVerifier(verificationClient, new ChurchClock()));
            builder.Services.AddSingleton<ILinePushGateway>(new SyntheticPushGateway(() => Interlocked.Increment(ref pushCalls)));
            builder.Services.AddSingleton<ILiffRoleResolver, EmptyRoleResolver>();
            builder.Services.AddSingleton(CreateConnectionManager());
            configureServices?.Invoke(builder.Services);

            application = Program.BuildApplication(builder);
            await application.StartAsync().ConfigureAwait(false);
            applicationStarted = true;
            var addresses = application.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()?.Addresses;
            var address = Assert.Single(addresses ?? []);
            var uri = new Uri(address, UriKind.Absolute);
            Assert.True(IPAddress.TryParse(uri.Host.Trim('[', ']'), out var listeningAddress) &&
                IPAddress.IsLoopback(listeningAddress), $"Kestrel bound a non-loopback address: {uri.Host}.");
            baseAddress = uri;
            client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false }, disposeHandler: true)
            { BaseAddress = uri, Timeout = TimeSpan.FromSeconds(5) };
        }
        catch
        {
            try { await DisposeAsync().ConfigureAwait(false); }
            catch (Exception) { }
            throw;
        }
    }

    /// <summary>清理本 fixture 的唯一 Host 及 loopback listener，不影響其他測試程序或工作樹資源。</summary>
    public async Task DisposeAsync()
    {
        if (disposed) return;
        disposed = true;
        try
        {
            if (application is not null)
            {
                try
                {
                    await application.StopAsync().ConfigureAwait(false);
                    hostStopped = application.Services.GetRequiredService<IHostApplicationLifetime>()
                        .ApplicationStopped.IsCancellationRequested;
                }
                finally { await application.DisposeAsync().ConfigureAwait(false); }
            }
        }
        finally
        {
            try
            {
                client?.Dispose();
                verificationClient.Dispose();
                if (baseAddress is not null)
                {
                    AssertPortReleased(baseAddress);
                    portReleased = true;
                }
            }
            finally
            {
                if (Directory.Exists(contentRoot)) Directory.Delete(contentRoot, recursive: true);
            }
        }
    }

    /// <summary>xUnit 同步 Dispose 相容入口；實際所有資源清理仍使用同一 async owner。</summary>
    public void Dispose() => DisposeAsync().GetAwaiter().GetResult();

    /// <summary>取得本次 Host 唯一根位址；Host 未啟動或已清理時拒絕使用。</summary>
    public Uri BaseAddress => baseAddress ?? throw new InvalidOperationException("Test host is not running.");

    /// <summary>本 fixture 唯一 temp root，成功 Dispose 後不存在。</summary>
    public string ContentRootPath => contentRoot;

    /// <summary>Host StopAsync 已完成且 ApplicationStopped 已觸發。</summary>
    public bool HostStopped => hostStopped;

    /// <summary>StartAsync 全部成功返回；失敗的組合 Host 不會被誤標成已啟動。</summary>
    public bool HostApplicationStarted => applicationStarted;

    /// <summary>Kestrel listener 已關閉且原 loopback port 可重新綁定。</summary>
    public bool PortReleased => portReleased;

    /// <summary>本 Host 合成 manager 的 SDK 租約仍在途數。</summary>
    public int ActiveLeases => Volatile.Read(ref leaseAcquires) - Volatile.Read(ref leaseReleases);

    /// <summary>本 Host 合成 manager 已建立的租約總數。</summary>
    public int LeaseAcquires => Volatile.Read(ref leaseAcquires);

    /// <summary>本 Host 合成 manager 已歸還的租約總數。</summary>
    public int LeaseReleases => Volatile.Read(ref leaseReleases);

    /// <summary>合成 gateway 被呼叫次數；未知事件驗收必須保持零。</summary>
    public int PushCalls => Volatile.Read(ref pushCalls);

    /// <summary>當前 Host 的真正 bounded queue，測試只借用，不處置 Host 擁有的服務。</summary>
    public IWebhookEventQueue Queue => application?.Services.GetRequiredService<IWebhookEventQueue>() ??
        throw new InvalidOperationException("Test host is not running.");

    /// <summary>Host 擁有的固定四項計數，可用來核對 queue 與 SDK 租約回到基線。</summary>
    public HostingMeters Meters => application?.Services.GetRequiredService<HostingMeters>() ??
        throw new InvalidOperationException("Test host is not running.");

    /// <summary>本 fixture 專屬的真實 Program DI 容器；測試只解析服務，不自行處置 Host-owned 服務。</summary>
    public IServiceProvider Services => application?.Services ??
        throw new InvalidOperationException("Test host is not running.");

    /// <summary>真實 Program/F6 endpoint routing 發布的唯讀端點快照。</summary>
    public IReadOnlyCollection<Endpoint> Endpoints => application is { } app
        ? ((IEndpointRouteBuilder)app).DataSources.Concat(app.Services.GetServices<EndpointDataSource>())
            .SelectMany(source => source.Endpoints).Distinct().ToArray()
        : throw new InvalidOperationException("Test host is not running.");

    /// <summary>建立單次 request-owned GET；Bearer 僅供測試且不寫入共用 DefaultRequestHeaders。</summary>
    /// <param name="path">固定產品測試路徑，不含使用者提供的 tenant 權限。</param>
    /// <param name="bearer">是否帶合成 LIFF ID Token。</param>
    /// <param name="token">本次合成 token，預設只用固定測試值。</param>
    /// <returns>由呼叫端 Dispose 的 HTTP response。</returns>
    public async Task<HttpResponseMessage> GetAsync(string path, bool bearer = false, string token = "synthetic-token-a")
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
        if (bearer) request.Headers.Authorization = new("Bearer", token);
        return await (client ?? throw new InvalidOperationException("Test host client is unavailable."))
            .SendAsync(request).ConfigureAwait(false);
    }

    /// <summary>以本 Host 專屬 HttpClient 送出一次合成請求；呼叫端擁有並須 Dispose 回應。</summary>
    /// <param name="request">呼叫端建立的單次請求；本方法不保留本文、標頭或其他 request state。</param>
    /// <returns>由呼叫端擁有的回應；fixture Dispose 時唯一 HttpClient handler 亦會釋放。</returns>
    public Task<HttpResponseMessage> SendAsync(HttpRequestMessage request) =>
        (client ?? throw new InvalidOperationException("Test host client is unavailable.")).SendAsync(request);

    /// <summary>測試用固定組態，只有公開識別與合成連線值；不包含任何可用外部憑證。</summary>
    private static Dictionary<string, string?> Configuration(IReadOnlyDictionary<string, string?> overrides)
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["CrmConnection:ServerUrl"] = "https://goodshepherd20.example/XRMServices/2011/Organization.svc",
            ["CrmConnection:Username"] = "synthetic-service",
            ["CrmConnection:Password"] = "synthetic-password",
            ["urls"] = "http://127.0.0.1:0",
            ["GoodShepherd2:AllowedDevelopmentOrganizations:0"] = "goodshepherd20",
            ["ExceptionNotifications:WriteExceptionLog"] = "false",
            ["ExceptionNotifications:SendLine"] = "false",
            ["ConnectionStrings:Platform"] = "Server=unopened.example;Database=synthetic;Integrated Security=true;Encrypt=true",
            ["Liff:LoginChannelId"] = "2012805991",
            ["Liff:MessagingChannelKey"] = "2012804957",
            ["Liff:LiffId"] = "synthetic-liff-id",
            ["ThreeProducts:Line:SpeechMessageLogin:ChannelId"] = "2012805181",
            ["ThreeProducts:Line:SpeechMessageLogin:LiffId"] = "synthetic-speechmessage-liff-id",
            ["GoodShepherd2:Onboarding:ConsentVersion"] = "v1",
            ["GoodShepherd2:DevEnrollment:Enabled"] = "true"
        };
        foreach (var entry in overrides) values[entry.Key] = entry.Value;
        return values;
    }

    /// <summary>以 SDK mock 回傳合成 joined-row，保留真實 F6 resolver 的 scope、欄位型別與租約清理路徑。</summary>
    private IDataverseConnectionManager CreateConnectionManager()
    {
        var contactA = CreateContact(ChurchA, "synthetic-a", "合成甲教會");
        var contactB = CreateContact(ChurchB, "synthetic-b", "合成乙教會");
        var organization = new Mock<IOrganizationService>(MockBehavior.Strict);
        organization.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>())).Returns((QueryBase query) =>
        {
            var expression = Assert.IsType<QueryExpression>(query);
            var lineUserId = Assert.Single(expression.Criteria.Conditions).Values.Single();
            return lineUserId switch
            {
                "synthetic-a" => new EntityCollection([contactA]),
                "synthetic-b" => new EntityCollection([contactB]),
                _ => throw new InvalidOperationException("Synthetic LIFF identity is unknown.")
            };
        });

        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(() =>
        {
            Interlocked.Increment(ref leaseAcquires);
            var lease = new Mock<IClientLease>(MockBehavior.Strict);
            lease.SetupGet(value => value.Service).Returns(organization.Object);
            lease.Setup(value => value.MarkFaulted());
            lease.Setup(value => value.Dispose()).Callback(() => Interlocked.Increment(ref leaseReleases));
            return lease.Object;
        });
        return manager.Object;
    }

    /// <summary>建立欄位完整、穩定 ID 唯一的合成 Contact→Account→slot→Channel projection。</summary>
    private static Entity CreateContact(Guid tenantId, string userId, string tenantName)
    {
        var slotId = Guid.NewGuid();
        var channelId = Guid.NewGuid();
        var contact = new Entity("contact", tenantId == ChurchA
            ? Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-000000000001")
            : Guid.Parse("bbbbbbbb-bbbb-4bbb-8bbb-000000000001"))
        {
            ["new_lineid"] = userId,
            ["parentcustomerid"] = new EntityReference("account", tenantId)
        };
        void Add(string alias, string entity, string attribute, object value) =>
            contact[alias + "." + attribute] = new AliasedValue(entity, attribute, value);
        Add("tenant", "account", "accountid", tenantId);
        Add("tenant", "account", "name", tenantName);
        Add("tenant", "account", "new_istenant", new OptionSetValue(100000001));
        Add("tenant", "account", "new_channelslot", new EntityReference("new_channelslot", slotId));
        Add("slot", "new_channelslot", "new_channelslotid", slotId);
        Add("slot", "new_channelslot", "new_tenant", new EntityReference("account", tenantId));
        Add("slot", "new_channelslot", "new_channel", new EntityReference("new_linechannel", channelId));
        Add("channel", "new_linechannel", "new_linechannelid", channelId);
        Add("channel", "new_linechannel", "new_product", "GoodShepherd2");
        Add("channel", "new_linechannel", "new_channelid", "2012804957");
        return contact;
    }

    /// <summary>從本測試組件位置向上找同一方案根，僅用於設定固定 WebRoot。</summary>
    private static DirectoryInfo FindRepositoryRoot()
    {
        for (var current = new DirectoryInfo(AppContext.BaseDirectory); current is not null; current = current.Parent)
            if (File.Exists(Path.Combine(current.FullName, "SpeechMessageProducts.sln"))) return current;
        throw new DirectoryNotFoundException("The test solution root was not found.");
    }

    /// <summary>確認由本 Host 綁定的暫時 TCP port 已釋放，重複 Dispose 不保留 listener handle。</summary>
    private static void AssertPortReleased(Uri address)
    {
        using var listener = new TcpListener(IPAddress.Loopback, address.Port);
        listener.Start();
        listener.Stop();
    }

    /// <summary>只回傳合成 LIFF 官方 verify claims 的 handler；請求 body 不記錄、不送往網路。</summary>
    private sealed class OwnedVerificationHandler : HttpMessageHandler
    {
        /// <summary>將合成 sub 映射到當次登入者，SpeechMessageOa 與教會 token 使用互斥 audience。</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var form = await request.Content!.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var fields = form.Split('&', StringSplitOptions.RemoveEmptyEntries);
            var token = fields.Single(part => part.StartsWith("id_token=", StringComparison.Ordinal))["id_token=".Length..];
            var subject = fields
                .Any(part => part == "id_token=synthetic-token-b" || part == "id_token=synthetic-apply-token-b")
                ? "synthetic-b" : "synthetic-a";
            var audience = token switch
            {
                "synthetic-speechmessage-token" or "synthetic-apply-token-a" or "synthetic-apply-token-b" => "2012805181",
                "synthetic-token-a" or "synthetic-token-b" or "synthetic-church-token" => "2012805991",
                _ => throw new InvalidOperationException("Unexpected synthetic LIFF token.")
            };
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new
                { aud = audience, sub = subject, exp = 1893456000L }), Encoding.UTF8, "application/json")
            };
        }
    }

    /// <summary>避免本 fixture 連任何平台資料庫；A/B selection 由每個 Host 擁有的測試 DI 實例提供。</summary>
    private sealed class MemoryTenantSelectionStore : ICurrentTenantSelectionStore
    {
        /// <summary>無有效 selection 時回 null，沒有跨 Host/static dictionary。</summary>
        public Task<Guid?> GetAsync(string product, string channelKey, string lineUserId, CancellationToken cancellationToken)
        { cancellationToken.ThrowIfCancellationRequested(); return Task.FromResult<Guid?>(null); }

        /// <summary>測試沒有切換流程；若被呼叫則明確拒絕避免假裝有持久化。</summary>
        public Task SetAsync(string product, string channelKey, string lineUserId, Guid contactId, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Unexpected tenant selection write in composition test host.");
    }

    /// <summary>F8 尚未在 G1-0a 接入；真實產品預設來源仍回空角色，不假造管理員權限。</summary>
    private sealed class EmptyRoleResolver : ILiffRoleResolver
    {
        /// <summary>以當次合成租戶資料返回不可變空角色集合。</summary>
        public Task<IReadOnlyCollection<string>> ResolveRolesAsync(Guid contactId, Guid tenantId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyCollection<string>>(Array.Empty<string>());
        }
    }

    /// <summary>固定測試時鐘；不開 Timer，避免 Host 關閉時殘留計時器。</summary>
    private sealed class FixedTimeProvider : TimeProvider
    {
        /// <summary>固定 UTC instant，測試不依賴機器時區或牆上時鐘。</summary>
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 3, 0, 0, 0, TimeSpan.Zero);
    }

    /// <summary>本測試沒有推播行為；任何誤路由的 push 都確定失敗。</summary>
    private sealed class SyntheticPushGateway(Action recordCall) : ILinePushGateway
    {
        /// <summary>禁止測試 Host 意外產生外部副作用。</summary>
        public Task<LinePushGatewayResult> SendAsync(PushScope scope, IReadOnlyList<string> recipientUserIds,
            IReadOnlyList<Line.Messaging.ISendMessage> messages, MessageCategory category,
            string correlationId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            recordCall();
            throw new InvalidOperationException("Unexpected push from composition test host.");
        }
    }

}
