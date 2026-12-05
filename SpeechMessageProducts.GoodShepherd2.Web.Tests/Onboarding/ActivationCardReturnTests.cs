/*
 * 檔案整體說明
 * 目的與定位：使用真實 GoodShepherd2 Kestrel Host 驗證 CX-004／005 的匿名信用卡回跳。
 * 主要功能與流程：每案注入合成 F10，向固定匿名 POST 送同商店的測試表單，核對固定查詢設定、HTTP 狀態及通用本文。
 * 使用邊界與維護：嚴格替身只允許查詢，不連外，也不讀外部商店憑證。各 Host 持有獨立的設定及計數，
 * 測試集合依既有真實主機契約序列化程序級診斷 owner。輸入只用合成回跳提示，測試結束後不保存提示或銀行資料。
 * 失敗處理與驗證：注入無效簽章、錯商店、錯交易類型、缺幣別與查詢逾時，斷言超限無額外查詢、重送零產品資料操作。
 * 查詢競爭案例先確認第一筆進入替身，等待取消及 HTTP 回應後再驗證額度可重用。每個案例等候自己的工作，
 * 依序釋放回應、請求及 Host，離線結果不當作銀行沙箱回執。
 */
using System.Globalization;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SpeechMessage.Payments.Abstractions;
using SpeechMessage.Payments.Models;
using SpeechMessageProducts.GoodShepherd.Core.Activation;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>保護回跳的資源限額、隔離與無幣別時的未知狀態。</summary>
[Collection("F2Host")]
public sealed class ActivationCardReturnTests
{
    private const string Route = "/api/QPayCard/QPayReturnUrl";
    private const string GenericBody = "付款結果正在確認。";

    /// <summary>Legacy F10 投影中的 TWD 不能認定入帳。簽章無效時拒絕，兩種回應都只回固定文字。</summary>
    [Theory]
    [InlineData(PaymentErrorKind.None, HttpStatusCode.Accepted)]
    [InlineData(PaymentErrorKind.SignatureInvalid, HttpStatusCode.Forbidden)]
    [InlineData(PaymentErrorKind.SerializationFailure, HttpStatusCode.Forbidden)]
    public async Task CardReturn_UsesFixedSandboxAndSafeOutcome(PaymentErrorKind kind, HttpStatusCode expected)
    {
        var gateway = new Mock<IPaymentGateway>(MockBehavior.Strict);
        gateway.Setup(service => service.QueryPaymentAsync(It.Is<PaymentQueryRequest>(query =>
                query.ProfileName == "gs2-test" && query.ProviderHint == PaymentProviderKind.Sinopac &&
                query.ProviderOrderRef == "synthetic-token" && query.ProductOrderId == string.Empty),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaymentStatusResult { Status = PaymentStatus.Succeeded, ProductOrderId = "synthetic-order",
                PaidAmount = new SpeechMessage.Localization.Money(1, "TWD"), Error = new PaymentError { Kind = kind },
                ProviderData = new Dictionary<string, string> { ["shop_no"] = "synthetic-shop", ["pay_type"] = "C" } });
        await using var host = CreateHost(gateway.Object);
        await host.InitializeAsync();
        using var request = Request();
        using var response = await host.SendAsync(request);
        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(GenericBody, await response.Content.ReadAsStringAsync());
        Assert.Single(gateway.Invocations);
    }

    /// <summary>偽造轉送標頭不能換取新來源額度。超限與錯商店都不查銀行。</summary>
    [Fact]
    public async Task CardReturn_SourceLimitDoesNotTrustForwardedHeaders()
    {
        var gateway = new Mock<IPaymentGateway>(MockBehavior.Strict);
        gateway.Setup(service => service.QueryPaymentAsync(It.IsAny<PaymentQueryRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Unconfirmed());
        await using var host = CreateHost(gateway.Object, requestsPerMinute: 2);
        await host.InitializeAsync();
        using var wrong = Request("foreign-shop");
        using var wrongResponse = await host.SendAsync(wrong);
        Assert.Equal(HttpStatusCode.Forbidden, wrongResponse.StatusCode);
        Assert.Empty(gateway.Invocations);
        using var first = Request();
        using var accepted = await host.SendAsync(first);
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        using var limited = Request();
        limited.Headers.TryAddWithoutValidation("X-Forwarded-For", "192.0.2.10");
        using var response = await host.SendAsync(limited);
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal(GenericBody, await response.Content.ReadAsStringAsync());
        Assert.Single(gateway.Invocations);
    }

    /// <summary>同時查詢額度滿時立即拒絕。逾時取消銀行工作並完成歸還，下一次查詢可取得原額度。</summary>
    [Fact]
    public async Task CardReturn_GlobalLimitRejectsAndDeadlineReleasesQueryPermit()
    {
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        var gateway = new Mock<IPaymentGateway>(MockBehavior.Strict);
        gateway.Setup(service => service.QueryPaymentAsync(It.IsAny<PaymentQueryRequest>(), It.IsAny<CancellationToken>()))
            .Returns(async (PaymentQueryRequest _, CancellationToken token) =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    entered.SetResult(true);
                    await Task.Delay(Timeout.InfiniteTimeSpan, token);
                }
                return Unconfirmed();
            });
        await using var host = CreateHost(gateway.Object, concurrentQueries: 1, timeoutMilliseconds: 1500);
        await host.InitializeAsync();
        using var first = Request();
        var inflight = host.SendAsync(first);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            using var next = Request();
            using var limited = await host.SendAsync(next);
            Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
            Assert.Equal(1, Volatile.Read(ref calls));
        }
        finally
        {
            using var timedOut = await inflight;
            Assert.Equal(HttpStatusCode.Accepted, timedOut.StatusCode);
            Assert.Equal(GenericBody, await timedOut.Content.ReadAsStringAsync());
        }
        using var recovery = Request();
        using var response = await host.SendAsync(recovery);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal(2, Volatile.Read(ref calls));
    }

    /// <summary>已驗簽的非信用卡結果無法確認付款，同一回跳重送仍只查詢且無產品資料操作。</summary>
    [Theory]
    [InlineData("C", "synthetic-order", HttpStatusCode.Accepted)]
    [InlineData("BindCard", "synthetic-order", HttpStatusCode.Forbidden)]
    [InlineData("C", "", HttpStatusCode.Forbidden)]
    public async Task CardReturn_ReplayAndWrongTransactionNeverUseProductStore(string paymentType, string order,
        HttpStatusCode expected)
    {
        var gateway = new Mock<IPaymentGateway>(MockBehavior.Strict);
        gateway.Setup(service => service.QueryPaymentAsync(It.IsAny<PaymentQueryRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaymentStatusResult { Status = PaymentStatus.Succeeded, ProductOrderId = order,
                PaidAmount = new SpeechMessage.Localization.Money(1, "TWD"),
                ProviderData = new Dictionary<string, string> { ["shop_no"] = "synthetic-shop", ["pay_type"] = paymentType } });
        var store = new Mock<IActivationIntentStore>(MockBehavior.Strict);
        await using var host = CreateHost(gateway.Object, store: store.Object);
        await host.InitializeAsync();
        for (int attempt = 0; attempt < 2; attempt++)
        {
            using var request = Request();
            using var response = await host.SendAsync(request);
            Assert.Equal(expected, response.StatusCode);
            Assert.Equal(GenericBody, await response.Content.ReadAsStringAsync());
        }
        Assert.Equal(2, gateway.Invocations.Count);
        Assert.Empty(store.Invocations);
    }

    /// <summary>缺少明確部署設定時拒絕回跳，且沒有銀行服務可以被呼叫。</summary>
    [Fact]
    public async Task CardReturn_UnconfiguredFailsClosed()
    {
        await using var host = new GoodShepherd2TestHost();
        await host.InitializeAsync();
        using var request = Request();
        using var response = await host.SendAsync(request);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(GenericBody, await response.Content.ReadAsStringAsync());
    }

    /// <summary>原單提示只能選擇綁卡查證。無效銀行簽章固定拒絕，來源超限不查銀行、不讀取或寫入資料。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CardReturn_TrialHint_VerifiesBindingAndUsesSameLimit(bool verified)
    {
        var id = Guid.NewGuid();
        var intent = new ActivationIntent(id, Guid.NewGuid(), id.ToString("N"), 1m, "TWD",
            ActivationPaymentStatus.Unknown, "5", ActivationPaymentMethod.TrialCardBinding)
            { TrialStage = TrialSubmissionStage.BindingReserved };
        var trialStore = new CallbackTrialStore(intent, verified);
        var gateway = new Mock<IPaymentGateway>(MockBehavior.Strict);
        gateway.Setup(service => service.QueryCardBindAsync(It.Is<CardBindQueryRequest>(input =>
            input.ProfileName == "gs2-test" && input.ExpectedBindNo == intent.OrderNumber && input.PayToken == "synthetic-token"),
            It.Is<CancellationToken>(ct => ct.CanBeCanceled)))
            .ReturnsAsync(verified
                ? new CardBindQueryResult { Status = PaymentStatus.Succeeded, BindNo = intent.OrderNumber, ProtectedBindToken = "synthetic-bound" }
                : new CardBindQueryResult { Error = new PaymentError { Kind = PaymentErrorKind.SignatureInvalid } });
        if (verified)
            gateway.Setup(bank => bank.CreatePaymentAsync(It.Is<PaymentCreateRequest>(r =>
                    r.ProductOrderId == intent.OrderNumber && r.Metadata["ProtectedBindToken"] == "synthetic-bound"),
                It.Is<CancellationToken>(ct => ct.CanBeCanceled)))
                .ReturnsAsync(new PaymentCreateResult
                {
                    ProductOrderId = intent.OrderNumber,
                    Error = new PaymentError { Kind = PaymentErrorKind.Unexpected, Code = "OrderOutcomeUnknown" },
                    Diagnostics = new Dictionary<string, string>
                    {
                        ["order_no"] = intent.OrderNumber, ["status"] = "S",
                        ["description"] = "synthetic-bound"
                    }
                });
        var service = new ActivationTrialSubmission(trialStore, gateway.Object, "gs2-test",
            new Uri("https://gs2-test.speechmessage.com.tw" + Route), new Uri("https://sandbox.sinopac.com/"), 30);
        await using var host = CreateHost(gateway.Object, requestsPerMinute: 1, trialService: service);
        await host.InitializeAsync();
        using var first = Request(order: intent.OrderNumber);
        using var rejected = await host.SendAsync(first);
        using var second = Request(order: intent.OrderNumber);
        using var limited = await host.SendAsync(second);

        Assert.Equal(verified ? HttpStatusCode.Accepted : HttpStatusCode.Forbidden, rejected.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal(GenericBody, await rejected.Content.ReadAsStringAsync());
        Assert.Equal(GenericBody, await limited.Content.ReadAsStringAsync());
        gateway.Verify(g => g.QueryCardBindAsync(It.IsAny<CardBindQueryRequest>(), It.IsAny<CancellationToken>()), Times.Once);
        gateway.Verify(g => g.CreatePaymentAsync(It.IsAny<PaymentCreateRequest>(), It.IsAny<CancellationToken>()),
            verified ? Times.Once() : Times.Never());
        Assert.Equal(1, trialStore.Reads);
        Assert.Equal(verified ? 2 : 0, trialStore.Writes);
        Assert.Equal(verified ? "S" : null, trialStore.Diagnostic?.ProviderStatus);
        Assert.Equal(ActivationPaymentStatus.Unknown, trialStore.Current.Status);
    }

    /// <summary>只交付當次原意圖，模擬依條件推進。簽章拒絕的案例執行任何寫入都直接失敗。</summary>
    private sealed class CallbackTrialStore(ActivationIntent intent, bool verified) : IActivationTrialStageStore
    {
        /// <summary>當次 Host 的唯讀呼叫次數，逐一等待兩個請求後查看。</summary>
        internal int Reads { get; private set; }

        /// <summary>驗證成功的階段寫入次數；匿名超限與驗簽拒絕均不得增加。</summary>
        internal int Writes { get; private set; }

        /// <summary>只讀取當次合成的最新版本，以便斷言綁卡成功不等同付款成功。</summary>
        internal ActivationIntent Current { get; private set; } = intent;

        /// <summary>只保留已驗原單的非秘密診斷，用以核對持久欄位及遮蔽。</summary>
        internal ActivationPaymentEvidence? Diagnostic { get; private set; }

        /// <summary>銀行經核驗才接收診斷，確認前仍維持未知，試用密文及付款頁不得傳入。</summary>
        public Task<ActivationIntent?> TryRecordAsync(ActivationIntent expected, ActivationPaymentStatus status,
            ActivationPaymentEvidence? evidence, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.True(verified);
            Assert.Equal(Current, expected);
            Assert.Equal(ActivationPaymentStatus.Unknown, status);
            Assert.Equal(TrialSubmissionStage.OrderReserved, Current.TrialStage);
            Assert.Null(evidence?.ProviderMessage);
            Assert.Null(evidence?.CheckoutUrl);
            Diagnostic = evidence;
            return Task.FromResult<ActivationIntent?>(Current);
        }

        /// <summary>匿名回跳不得建立意圖。</summary>
        public Task<ActivationIntent> GetOrCreateAsync(Guid tenantId, decimal amount, string currency,
            ActivationPaymentMethod method, CancellationToken ct) => throw new InvalidOperationException("Unexpected create.");

        /// <summary>以當次合成主鍵查找原資料；不持有 SDK 或外部連線。</summary>
        public Task<ActivationIntent?> FindByOrderAsync(string order, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Reads++;
            return Task.FromResult<ActivationIntent?>(order == Current.OrderNumber ? Current : null);
        }

        /// <summary>只允許銀行證據相符的案例依期待的版本順序寫入。</summary>
        public Task<ActivationIntent?> TryAdvanceTrialStageAsync(ActivationIntent expected, TrialSubmissionStage stage,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.True(verified);
            Assert.Equal(Current, expected);
            Assert.Equal(Writes == 0 ? TrialSubmissionStage.BindingConfirmed : TrialSubmissionStage.OrderReserved, stage);
            Writes++;
            Current = expected with { Version = Guid.NewGuid().ToString("N"), TrialStage = stage };
            return Task.FromResult<ActivationIntent?>(Current);
        }
    }

    /// <summary>使用有有效銀行回覆形狀、但缺權威幣別的合成結果。</summary>
    private static PaymentStatusResult Unconfirmed() => new()
    {
        Status = PaymentStatus.Succeeded, ProductOrderId = "synthetic-order",
        ProviderData = new Dictionary<string, string> { ["shop_no"] = "synthetic-shop", ["pay_type"] = "C" }
    };

    /// <summary>測試一組固定、不含真實憑證的 Sandbox profile。替身覆寫只在這個 Kestrel Host 有效。</summary>
    private static GoodShepherd2TestHost CreateHost(IPaymentGateway gateway,
        int requestsPerMinute = 8, int concurrentQueries = 8, int timeoutMilliseconds = 5000,
        IActivationIntentStore? store = null, ActivationTrialSubmission? trialService = null) =>
        new(services =>
        {
            services.AddSingleton(gateway);
            if (store is not null) services.AddSingleton(store);
            if (trialService is not null) services.AddSingleton(trialService);
        }, new Dictionary<string, string?>
        {
            ["GoodShepherd2:Onboarding:CardReturn:Profile"] = "gs2-test",
            ["GoodShepherd2:Onboarding:CardReturn:RequestsPerMinute"] = requestsPerMinute.ToString(CultureInfo.InvariantCulture),
            ["GoodShepherd2:Onboarding:CardReturn:ConcurrentQueries"] = concurrentQueries.ToString(CultureInfo.InvariantCulture),
            ["GoodShepherd2:Onboarding:CardReturn:TimeoutMilliseconds"] = timeoutMilliseconds.ToString(CultureInfo.InvariantCulture),
            ["Payment:Profiles:gs2-test:Provider"] = "Sinopac",
            ["Payment:Profiles:gs2-test:Environment"] = "Sandbox",
            ["Payment:Profiles:gs2-test:Credentials:ShopNo"] = "synthetic-shop",
            ["Payment:Profiles:gs2-test:Endpoints:ApiBaseUrl"] = "https://sandbox.sinopac.com/QPay.WebAPI/api/"
        });

    /// <summary>合成瀏覽器回跳，只提交測試表單並由呼叫端 Dispose。</summary>
    private static HttpRequestMessage Request(string shop = "synthetic-shop", string? order = null) =>
        new(HttpMethod.Post, order is null ? Route : Route + "?" + ActivationTrialSubmission.OrderHint + "=" + order)
    {
        Content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["ShopNo"] = shop,
            ["PayToken"] = "synthetic-token"
        })
    };
}
