/*
檔案整體說明
目的與定位：保護 G1-1 開通申請 API 的真實 ASP.NET Core/Kestrel 身分、冪等、遮罩及資料隔離契約。
主要功能與流程：每個案例用 GoodShepherd2TestHost 建立 Program.BuildApplication 完整管線，以互斥教會／SpeechMessageOa audience 的合成 LINE 驗證回應將 token 對應到不同 sub，申請資料寫入該 Host 獨有的原子 fake store。
故障注入與決定性斷言：相同教會與 SpeechMessage Login Channel ID 令 Program.BuildApplication 失敗；匿名 GET/POST 回 401；教會 audience token 不能進入 SpeechMessageOa API；本文偽造 applicantLineUserId 不影響伺服器驗證 sub；同 correlation 重送只回本人案件；另一 sub 不能讀出案件號或內容且必須取得新 correlation；相同 guard 並行只能一件 Created，其餘僅得案件末四碼；未同意回 400 且不寫入；資料層注入 ArgumentException 仍回通用 500，不得偽裝成輸入 400 或洩漏錯誤內容。
資源與隔離：每案獨立 Kestrel loopback 埠、DI、組態、fake store 與 SDK transport；`await using` 關閉 Host、釋放埠和背景 worker。Fake store 以鎖模擬單一資料庫原子唯一鍵語意，不宣稱 D365 實測或正式索引鍵已讀回。測試不連 LINE、D365、SQL 或金流。
*/
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Line.Messaging;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SpeechMessage.Approvals;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>驗證申請 API 在真實產品管線中的 caller authentication 與跨 sub 資料隔離。</summary>
[Collection("F2Host")]
public sealed class ApplyEndpointTests
{
    private const string ApplicantA = "synthetic-apply-token-a";
    private const string ApplicantB = "synthetic-apply-token-b";
    private const string TaxId = "12345678";

    /// <summary>同一 Provider audience 不能同時代表教會與 SpeechMessage；組態衝突須在 Host 接收請求前拒絕。</summary>
    [Fact]
    public async Task ApplyEndpoint_SharedLoginChannelAudience_RejectsHostStartup()
    {
        await using var host = new GoodShepherd2TestHost(null, new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Liff:LoginChannelId"] = "2012805181",
            ["ThreeProducts:Line:SpeechMessageLogin:ChannelId"] = "2012805181",
            ["ThreeProducts:Line:SpeechMessageLogin:LiffId"] = "synthetic-speechmessage-liff-id"
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() => host.InitializeAsync());

        Assert.False(host.HostApplicationStarted);
    }

    /// <summary>匿名申請與案件查詢都必須先提供有效 SpeechMessage Login Channel 身分。</summary>
    [Fact]
    public async Task ApplyEndpoints_AnonymousRequests_AreUnauthorized()
    {
        await using var host = CreateHost(out _);
        await host.InitializeAsync();

        using var existing = await host.GetAsync("/api/onboarding/apply/existing");
        using var submit = await host.SendAsync(CreateSubmissionRequest("00000000-0000-4000-8000-000000000001", consent: true));

        Assert.Equal(HttpStatusCode.Unauthorized, existing.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, submit.StatusCode);
    }

    /// <summary>教會 Login audience token 不可通過 SpeechMessageOa 申請 API，且拒絕時不建立任何案件。</summary>
    [Fact]
    public async Task ApplyEndpoint_ChurchToken_CannotAuthenticateSpeechMessageOaApplication()
    {
        await using var host = CreateHost(out var store);
        await host.InitializeAsync();

        using var response = await ExistingAsync(host, "synthetic-church-token", null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(store.Applications);
        Assert.Equal(0, store.WriteCalls);
    }

    /// <summary>教會 Login audience token 在申請寫入前即遭拒絕，不能建立案件或消耗 correlation。</summary>
    [Fact]
    public async Task ApplyEndpoint_ChurchToken_CannotSubmitSpeechMessageOaApplication()
    {
        await using var host = CreateHost(out var store);
        await host.InitializeAsync();
        using var request = CreateSubmissionRequest(Guid.NewGuid().ToString("D"));
        request.Headers.Authorization = new("Bearer", "synthetic-church-token");

        using var response = await host.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(store.Applications);
        Assert.Equal(0, store.WriteCalls);
    }

    /// <summary>同一申請人的 correlation retry 回本人案件；body 偽造 sub 不能改寫伺服器驗證身分。</summary>
    [Fact]
    public async Task ApplyForm_Resubmit_SameCorrelation_Idempotent()
    {
        await using var host = CreateHost(out var store);
        await host.InitializeAsync();
        var correlationId = await IssueCorrelationAsync(host, ApplicantA);

        using var first = await PostAsync(host, ApplicantA, correlationId);
        using var retry = await PostAsync(host, ApplicantA, correlationId);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        using var firstResult = JsonDocument.Parse(await first.Content.ReadAsStringAsync());
        using var retryResult = JsonDocument.Parse(await retry.Content.ReadAsStringAsync());
        Assert.Equal("Created", firstResult.RootElement.GetProperty("outcome").GetString());
        Assert.Equal("AlreadySubmitted", retryResult.RootElement.GetProperty("outcome").GetString());
        Assert.Equal(firstResult.RootElement.GetProperty("caseNumber").GetString(),
            retryResult.RootElement.GetProperty("caseNumber").GetString());
        Assert.Single(store.Applications);
        Assert.Equal("synthetic-a", Assert.Single(store.Applications).ApplicantLineUserId);
        Assert.Equal("台北市中正區測試路 1 號", Assert.Single(store.Applications).OrganizationAddress);
        Assert.Equal(120, Assert.Single(store.Applications).EstimatedMemberCount);
    }

    /// <summary>首張卡傳輸逾時後，正式送件入口只允許原申請人用同表單續送，不建立第二個案件或新的 F5 鍵。</summary>
    [Fact]
    public async Task ApplyForm_ReviewPushInterrupted_ReplaysOriginalCaseAndEvent()
    {
        var applications = new AtomicMemoryTenantApplicationStore();
        var cases = new Mock<IReviewStore>(MockBehavior.Strict);
        cases.Setup(store => store.FindByIdAsync("GoodShepherd2", It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, Guid id, CancellationToken _) => applications.Applications.SingleOrDefault(row => row.Id == id));

        var f9 = new Mock<IPlatformApprovalCardService>(MockBehavior.Strict);
        ApprovalCard? saved = null;
        f9.Setup(service => service.CreateOrRecoverAsync(It.IsAny<ApprovalRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ApprovalRequest request, CancellationToken _) =>
            {
                Assert.Equal(Assert.Single(applications.Applications).Id, request.SubjectId);
                Assert.Equal("tenantapplication_v1", request.Type);
                return saved ??= ReviewFlexBuilderTests.CreateApprovalCard(request);
            });
        var push = new Mock<ILinePushGateway>(MockBehavior.Strict);
        Guid platformId = Guid.NewGuid();
        const string channel = "1234";
        const string operatorId = "U22222222222222222222222222222222";
        int attempts = 0;
        string? originalPostback = null;
        push.Setup(service => service.SendAsync(It.IsAny<PushScope>(), It.IsAny<IReadOnlyList<string>>(),
                It.IsAny<IReadOnlyList<ISendMessage>>(), MessageCategory.Transactional, "onboarding-review:1",
                It.IsAny<CancellationToken>()))
            .Returns((PushScope scope, IReadOnlyList<string> users, IReadOnlyList<ISendMessage> messages,
                MessageCategory _, string _, CancellationToken _) =>
            {
                Assert.Equal(platformId, scope.TenantId);
                Assert.Equal(channel, scope.ChannelKey);
                Assert.Equal(Assert.Single(applications.Applications).Id, scope.PlatformApplicationId);
                Assert.Equal(operatorId, Assert.Single(users));
                var body = Assert.IsType<BubbleContainer>(Assert.IsType<FlexMessage>(Assert.Single(messages)).Contents);
                string postback = Assert.IsType<PostbackTemplateAction>(
                    Assert.IsType<ButtonComponent>(body.Footer.Contents[3]).Action).Data;
                if (Interlocked.Increment(ref attempts) == 1)
                {
                    originalPostback = postback;
                    throw new TimeoutException("synthetic review transport");
                }
                Assert.Equal(originalPostback, postback);
                return Task.FromResult((LinePushGatewayResult)typeof(LinePushGatewayResult)
                    .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single()
                    .Invoke([1, false, PushRejectedReason.None, Array.Empty<SendBatchSummary>()]));
            });

        using var signer = new VerificationPostbackSigner(RandomNumberGenerator.GetBytes(32));
        await using var host = new GoodShepherd2TestHost(services =>
        {
            services.AddSingleton<ITenantApplicationStore>(applications);
            services.AddScoped(_ => new InitialReviewNotification(cases.Object, f9.Object, signer,
                new PlatformApplicationPush(push.Object), _ => Task.FromResult<IReadOnlyList<string>>([operatorId]), platformId, channel));
        }, new Dictionary<string, string?>
        {
            ["ThreeProducts:Line:SpeechMessageLogin:ChannelId"] = "2012805181"
        });
        await host.InitializeAsync();

        string correlation = await IssueCorrelationAsync(host, ApplicantA);
        using var first = await PostAsync(host, ApplicantA, correlation);
        using var foreign = await PostAsync(host, ApplicantB, correlation);
        using var existing = await ExistingAsync(host, ApplicantA, correlation);
        Assert.Equal(HttpStatusCode.InternalServerError, first.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.OK, existing.StatusCode);
        Assert.Equal(1, attempts);
        Assert.Single(applications.Applications);

        using var retry = await PostAsync(host, ApplicantA, correlation);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        using var response = JsonDocument.Parse(await retry.Content.ReadAsStringAsync());
        Assert.Equal("AlreadySubmitted", response.RootElement.GetProperty("outcome").GetString());
        Assert.Equal(1, applications.WriteCalls);
        Assert.Equal(2, attempts);
    }

    /// <summary>本文夾帶另一位申請人 ID 時，儲存的申請人仍取自經官方核驗的 ID Token。</summary>
    [Fact]
    public async Task ApplyForm_UserIdFromIdTokenNotBody()
    {
        await using var host = CreateHost(out var store);
        await host.InitializeAsync();
        var correlation = await IssueCorrelationAsync(host, ApplicantA);

        using var response = await PostAsync(host, ApplicantA, correlation, includeForgedApplicant: true);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("synthetic-a", Assert.Single(store.Applications).ApplicantLineUserId);
    }

    /// <summary>另一 sub 查相同 correlation 時只能取得泛化空結果，不得讀取案件號、姓名或聯絡資料。</summary>
    [Fact]
    public async Task ApplyForm_TwoApplicants_CannotSeeEachOther()
    {
        await using var host = CreateHost(out _);
        await host.InitializeAsync();
        var correlationId = await IssueCorrelationAsync(host, ApplicantA);
        using var created = await PostAsync(host, ApplicantA, correlationId);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);

        using var response = await ExistingAsync(host, ApplicantB, correlationId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        using var result = JsonDocument.Parse(body);
        Assert.Equal("NoExistingApplication", result.RootElement.GetProperty("outcome").GetString());
        Assert.False(result.RootElement.TryGetProperty("caseNumber", out _));
        Assert.False(result.RootElement.TryGetProperty("maskedCaseSuffix", out _));
        Assert.DoesNotContain("申請人甲", body, StringComparison.Ordinal);
        Assert.DoesNotContain("0912345678", body, StringComparison.Ordinal);
    }

    /// <summary>不同 LIFF sub 沿用另一人的 session correlation 時，只回空結果並輪替成新值。</summary>
    [Fact]
    public async Task Apply_OtherApplicantCorrelation_IsRotatedWithoutDisclosingCase()
    {
        await using var host = CreateHost(out _);
        await host.InitializeAsync();
        var applicantCorrelation = await IssueCorrelationAsync(host, ApplicantA);

        using var response = await ExistingAsync(host, ApplicantB, applicantCorrelation);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        using var result = JsonDocument.Parse(body);
        Assert.Equal("NoExistingApplication", result.RootElement.GetProperty("outcome").GetString());
        Assert.NotEqual(applicantCorrelation, result.RootElement.GetProperty("correlationId").GetString());
        Assert.False(result.RootElement.TryGetProperty("caseNumber", out _));
        Assert.False(result.RootElement.TryGetProperty("maskedCaseSuffix", out _));
        Assert.DoesNotContain("申請人甲", body, StringComparison.Ordinal);
        Assert.DoesNotContain("0912345678", body, StringComparison.Ordinal);
    }

    /// <summary>跨登入取得的表單識別與未由伺服器簽發的 UUID 均無法送件，原申請人仍可沿用初次簽發值。</summary>
    [Fact]
    public async Task ApplyForm_OnlyIssuerIdentityCanSubmitCorrelation()
    {
        await using var host = CreateHost(out var store);
        await host.InitializeAsync();
        var correlation = await IssueCorrelationAsync(host, ApplicantA);

        using var other = await PostAsync(host, ApplicantB, correlation);
        using var unissued = await PostAsync(host, ApplicantA, Guid.NewGuid().ToString("D"));
        Assert.Equal(HttpStatusCode.BadRequest, other.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, unissued.StatusCode);
        Assert.Equal(0, store.WriteCalls);

        using var own = await PostAsync(host, ApplicantA, correlation);
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        Assert.Equal("synthetic-a", Assert.Single(store.Applications).ApplicantLineUserId);
    }

    /// <summary>不同 correlation 的相同統編並行送件只原子建立一列； loser 僅收到四碼遮罩。</summary>
    [Fact]
    public async Task ApplyForm_ConcurrentSameTaxId_OneOpenCase()
    {
        await using var host = CreateHost(out var store);
        await host.InitializeAsync();
        var correlationA = await IssueCorrelationAsync(host, ApplicantA);
        var correlationB = await IssueCorrelationAsync(host, ApplicantB);

        var responses = await Task.WhenAll(
            PostAsync(host, ApplicantA, correlationA),
            PostAsync(host, ApplicantB, correlationB));
        using var responseA = responses[0];
        using var responseB = responses[1];
        Assert.Equal(HttpStatusCode.OK, responseA.StatusCode);
        Assert.Equal(HttpStatusCode.OK, responseB.StatusCode);
        using var resultA = JsonDocument.Parse(await responseA.Content.ReadAsStringAsync());
        using var resultB = JsonDocument.Parse(await responseB.Content.ReadAsStringAsync());
        var results = new[] { resultA.RootElement, resultB.RootElement };

        Assert.Single(results.Where(result => result.GetProperty("outcome").GetString() == "Created"));
        var duplicate = Assert.Single(results.Where(result => result.GetProperty("outcome").GetString() == "ExistingOpenApplication"));
        Assert.False(duplicate.TryGetProperty("caseNumber", out _));
        Assert.Matches("^[A-Za-z0-9]{4}$", duplicate.GetProperty("maskedCaseSuffix").GetString()!);
        Assert.Single(store.Applications);
    }

    /// <summary>未同意在查詢或新增前拒絕，避免同意欄位之外洩漏案件存在資訊。</summary>
    [Fact]
    public async Task ApplyForm_WithoutConsent_Rejected()
    {
        await using var host = CreateHost(out var store);
        await host.InitializeAsync();
        var correlationId = await IssueCorrelationAsync(host, ApplicantA);

        using var response = await PostAsync(host, ApplicantA, correlationId, consent: false);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(store.Applications);
        Assert.Equal(0, store.WriteCalls);
    }

    /// <summary>資料層意外拋出 ArgumentException 仍進入共用 exception diagnostics，不可偽裝成輸入錯誤。</summary>
    [Fact]
    public async Task Apply_StoreArgumentException_IsReportedAsServerFailure()
    {
        var store = new AtomicMemoryTenantApplicationStore(new ArgumentException("synthetic-store-failure"));
        await using var host = new GoodShepherd2TestHost(services =>
        {
            services.AddSingleton<ITenantApplicationStore>(store);
        }, new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["ThreeProducts:Line:SpeechMessageLogin:ChannelId"] = "2012805181",
            ["ThreeProducts:Line:SpeechMessageLogin:LiffId"] = "synthetic-speechmessage-liff-id",
            ["GoodShepherd2:Onboarding:ConsentVersion"] = "v1"
        });
        await host.InitializeAsync();
        var correlationId = await IssueCorrelationAsync(host, ApplicantA);

        using var response = await PostAsync(host, ApplicantA, correlationId);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.DoesNotContain("synthetic-store-failure", body, StringComparison.Ordinal);
        Assert.Empty(store.Applications);
        Assert.Equal(1, store.WriteCalls);
    }

    /// <summary>建立本案例專屬 fake store 與假 SpeechMessageOa token 設定，不連任何外部服務。</summary>
    private static GoodShepherd2TestHost CreateHost(out AtomicMemoryTenantApplicationStore store)
    {
        var ownedStore = new AtomicMemoryTenantApplicationStore();
        store = ownedStore;
        return new GoodShepherd2TestHost(services =>
        {
            services.AddSingleton<ITenantApplicationStore>(ownedStore);
        }, new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["ThreeProducts:Line:SpeechMessageLogin:ChannelId"] = "2012805181",
            ["ThreeProducts:Line:SpeechMessageLogin:LiffId"] = "synthetic-speechmessage-liff-id",
            ["GoodShepherd2:Onboarding:ConsentVersion"] = "v1"
        });
    }

    /// <summary>從已驗證 LIFF 身分取得伺服器 correlation；每次 response/request 本文由 using 管理。</summary>
    private static async Task<string> IssueCorrelationAsync(GoodShepherd2TestHost host, string token)
    {
        using var response = await ExistingAsync(host, token, null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("correlationId").GetString()!;
    }

    /// <summary>建立只由測試指定 Bearer 的 request-owned GET，不改 HttpClient 共用 header。</summary>
    private static async Task<HttpResponseMessage> ExistingAsync(GoodShepherd2TestHost host, string token, string? correlationId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/onboarding/apply/existing");
        if (correlationId is not null) request.Headers.Add("X-Application-Correlation", correlationId);
        request.Headers.Authorization = new("Bearer", token);
        return await host.SendAsync(request);
    }

    /// <summary>建立有限 JSON 申請內容；本文故意可注入偽造 sub 驗證 server identity 邊界。</summary>
    private static HttpRequestMessage CreateSubmissionRequest(string correlationId, bool consent = true,
        bool includeForgedApplicant = false)
    {
        var payload = new Dictionary<string, object?>
        {
            ["correlationId"] = correlationId,
            ["organizationName"] = "恩典教會",
            ["organizationAddress"] = "台北市中正區測試路 1 號",
            ["estimatedMemberCount"] = 120,
            ["taxId"] = TaxId,
            ["registrationNumber"] = null,
            ["contactName"] = "申請人甲",
            ["contactPhone"] = "0912345678",
            ["contactEmail"] = "apply@example.test",
            ["consentAccepted"] = consent
        };
        if (includeForgedApplicant) payload["applicantLineUserId"] = "attacker-controlled-sub";
        return new HttpRequestMessage(HttpMethod.Post, "/api/onboarding/apply")
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };
    }

    /// <summary>以獨立 HttpRequestMessage 和 Bearer 送一次申請，呼叫者負責 dispose response。</summary>
    private static async Task<HttpResponseMessage> PostAsync(GoodShepherd2TestHost host, string token,
        string correlationId, bool consent = true, bool includeForgedApplicant = false)
    {
        using var request = CreateSubmissionRequest(correlationId, consent, includeForgedApplicant);
        request.Headers.Authorization = new("Bearer", token);
        return await host.SendAsync(request);
    }

    /// <summary>合成資料庫唯一鍵的 host-local store；鎖只模擬 DB 原子 Create，不替代正式 alternate keys。</summary>
    private sealed class AtomicMemoryTenantApplicationStore : ITenantApplicationStore
    {
        private readonly Exception? createFailure;
        private readonly object gate = new();
        private readonly List<TenantApplication> applications = new();
        private int writeCalls;

        /// <summary>建立案例專屬 fake store；可注入一次固定的資料層建立失敗。</summary>
        public AtomicMemoryTenantApplicationStore(Exception? createFailure = null) => this.createFailure = createFailure;

        /// <summary>取唯讀 copy，避免斷言呼叫端持有 store 內部 mutable list。</summary>
        public IReadOnlyList<TenantApplication> Applications
        {
            get { lock (gate) return applications.ToArray(); }
        }

        /// <summary>建立 fake DB row 的次數。</summary>
        public int WriteCalls => Volatile.Read(ref writeCalls);

        /// <summary>依 product/correlation 精確讀本人候選；回 immutable model copy。</summary>
        public Task<TenantApplication?> FindByCorrelationIdAsync(string product, Guid correlationId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (gate)
                return Task.FromResult(applications.SingleOrDefault(application => application.Product == product &&
                    application.CorrelationId == correlationId));
        }

        /// <summary>依 product/open guard 查未結案案例，不用顯示文字或姓名作比較。</summary>
        public Task<TenantApplication?> FindOpenByGuardAsync(string product, OpenGuard openGuard,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (gate)
                return Task.FromResult(applications.SingleOrDefault(application => application.Product == product &&
                    application.OpenGuard.Equals(openGuard) && !OpenGuard.IsClosed(application.Status)));
        }

        /// <summary>在唯一鎖區原子裁定兩個 fake alternate keys，僅供離線 HTTP 測試。</summary>
        public Task<ApplicationStoreCreateResult> CreateIfAbsentAsync(TenantApplication application,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Interlocked.Increment(ref writeCalls);
            if (createFailure is not null) throw createFailure;
            lock (gate)
            {
                var correlation = applications.SingleOrDefault(existing => existing.Product == application.Product &&
                    existing.CorrelationId == application.CorrelationId);
                if (correlation is not null)
                    return Task.FromResult(ApplicationStoreCreateResult.CorrelationConflict(correlation));
                var openGuard = applications.SingleOrDefault(existing => existing.Product == application.Product &&
                    existing.OpenGuard.Equals(application.OpenGuard) && !OpenGuard.IsClosed(existing.Status));
                if (openGuard is not null)
                    return Task.FromResult(ApplicationStoreCreateResult.OpenGuardConflict(openGuard));
                // 真 D365 的正式讀回帶資料列版本。合成存放層亦只替已提交的候選附上版本。
                var committed = new TenantApplication(application.Id, application.Product, application.CorrelationId,
                    application.CaseNumber, application.OrganizationName, application.OrganizationAddress,
                    application.EstimatedMemberCount, application.TaxId, application.RegistrationNumber,
                    application.ContactName, application.ContactPhone, application.ContactEmail, application.ApplicantLineUserId,
                    application.Status, application.VerificationChecklist, application.Consent, application.OpenGuard,
                    "1", reviewVersion: application.ReviewVersion);
                applications.Add(committed);
                return Task.FromResult(ApplicationStoreCreateResult.Created(committed));
            }
        }
    }
}
