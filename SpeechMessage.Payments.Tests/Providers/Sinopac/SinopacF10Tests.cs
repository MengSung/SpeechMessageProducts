/*
 * 檔案整體說明
 *
 * 目的與定位：驗證 F10 永豐綁卡、訂單維護、定期定額與 callback 查詢線索契約。
 * 所有請求、profile、付款識別與秘密樣式資料均為合成值；測試只使用記憶體 HttpMessageHandler，
 * 不讀取 User Secrets、不連線永豐或任何正式金流。
 *
 * 主要功能與流程：
 * PaymentGateway_DelayedCaptureInvalidExpBillingDaysReturnsRequestInvalidBeforeNetwork 與
 * PaymentGateway_RecurringInvalidExpBillingDaysReturnsRequestInvalidBeforeNetwork 驗證無效延後請款天數
 * 在一般／定期 Gateway 呼叫都回標準 RequestInvalid，且不觸發 HTTP；
 * CardBind_Golden_RequestSignedCorrectly 固定核對 CardBindCreate 的三個本文欄位、API 名稱、簽章及 AES 密文；
 * 綁卡拒絕案例以合成銀行回應區分已驗簽拒絕、簽章錯誤與跨商店回應，且不發布拒絕原文或付款頁；
 * OrderMaintain_Cancel_MapsCommandC 與 OrderMaintain_Capture_MapsCommandP 保護取消授權／立即請款指令；
 * Recurring_Create_MapsPayTypeSubRegular 與 Recurring_Stop_MapsCommandE 驗證定期定額建立及中止欄位；
 * CardBind_QueryReturnsOpaqueEnvelopeAndBindTokenNeverLeavesEncryptedBoundary 驗證查詢所得綁卡 token
 * 以 profile 綁定、具驗證標記的密文傳遞，只有建立銀行請求時才在 provider 內短暫解密；
 * CardBind_ProtectedTokenTamperingRejectedBeforeNetwork 與 CardBind_ProtectedTokenCannotCrossProfile
 * 注入密文篡改及跨 profile 重用，確認都在銀行 I/O 前拒絕；Sinopac_HttpEndpointRejectedBeforeNetwork
 * 確認 HTTP endpoint 在傳輸前 fail closed；
 * Logs_NoCardNumberOrBindToken 驗證 Payment core 對外 diagnostics 邊界不保留完整卡號或原始綁卡 token；
 * Recurring_Query_MissingDeductedCharge_FailsClosed 與 Recurring_Query_OutOfRangeDeductedPeriod_FailsClosed
 * 驗證 RegularQuery 的 DeductNum 與連續子單集合完整性；
 * Recurring_Query_OversizedChunkedResponseFailsClosedAndStopsReading 與
 * Recurring_Query_ResponseBodyTimeoutReturnsFailureAndDisposesStream 驗證未知長度的回應本文受位元組上限限制、
 * headers-only 傳輸不先行緩衝、本文讀取仍有總逾時且取消／失敗後 response stream 確實釋放；
 * Callback_Duplicate_NotDoubleRecorded 與 Callback_CaptureBeforeAuthNotice_IdempotentFinalState
 * 確認重送及亂序 callback 仍只是查詢線索，不由 provider parser 直接宣告已付款。
 * OrderPayQuery_WithoutCurrency_DoesNotPublishPaidAmount 以合成 §8.5 回應證明無幣別欄時即使有金額也不輸出 TWD Money。
 *
 * 使用邊界與維護：
 * 每個案例以 using 釋放自己建立的 HttpClient，連帶釋放 handler；HTTP response 由 provider 的 using 釋放，
 * 因而 StreamContent 也會 Dispose 其唯一擁有的測試 stream。假傳輸只在單一案例生命週期保存合成簽章、
 * 密文向量及本文欄名等斷言所需的投影，不保留 nonce、解密本文或明文 token；
 * 加解密結果只在單次 SendAsync 呼叫中使用，不寫入 log 或跨測試共享狀態。
 * callback 測試不模擬資料庫或跨程序冪等；最終入帳須由產品持久層以資料庫唯一鍵與原子操作保護。
 */
using System.Net;
using FluentAssertions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SpeechMessage.Payments.Diagnostics;
using SpeechMessage.Localization;
using SpeechMessage.Payments.Abstractions;
using SpeechMessage.Payments.Configuration;
using SpeechMessage.Payments.Gateway;
using SpeechMessage.Payments.Models;
using SpeechMessage.Payments.Providers.Sinopac;
using Xunit;

namespace SpeechMessage.Payments.Tests.Providers.Sinopac;

/// <summary>
/// 驗證 F10 永豐核心操作的 request、response 與隔離契約。
/// 合成 HTTP handler 不連外，profile 由每個測試單獨建立。
/// </summary>
public sealed class SinopacF10Tests
{
    private const string SyntheticNonce = "NONCE-F10-CARD-BIND";
    private const string SyntheticBindNo = "F10-BIND-001";
    private const string SyntheticPayToken = "F10-PAY-TOKEN-001";
    private const string SyntheticBindToken = "F10-BIND-TOKEN-ONLY";

    /// <summary>
    /// 保護 V2.6 CardBindCreate 的三欄本文、實際外層服務名、簽章及加密本文。
    /// 預期值由獨立 Node.js crypto 向量計算，不呼叫 provider signer 或 mapper 產生 expected。
    /// </summary>
    [Fact]
    public async Task CardBind_Golden_RequestSignedCorrectly()
    {
        var profile = CreateSyntheticProfile();
        var handler = new F10ProtocolHandler(profile);
        using var client = new HttpClient(handler);
        var provider = new SinopacPaymentProvider(client);

        var result = await ((IPaymentCardBinding)provider).CreateCardBindAsync(
            profile,
            new CardBindRequest
            {
                ProfileName = profile.Name,
                BindNo = SyntheticBindNo,
                ReturnUrl = "https://merchant.example.test/payment/bind-return"
            },
            CancellationToken.None);

        result.Status.Should().Be(PaymentStatus.Pending);
        result.BindNo.Should().Be(SyntheticBindNo);
        result.PaymentPageUrl.Should().Be("https://sandbox.sinopac.test/card-bind");
        handler.CapturedApiService.Should().Be("CardBindCreate");
        handler.CapturedCardBindFields.Should().BeEquivalentTo("ShopNo", "BindNo", "ReturnURL");
        handler.CapturedSignature.Should()
            .Be("6E27637A2E30A070B656E736DBF2A0665597035559AB1D1592E4CE2D3E628CCA");
        handler.CapturedEncryptedMessage.Should().Be(
            "CC25C012EEAC8F21A7A06464621D996275C9FC25AF9CF710C5D8DE3F96AA07839E1E97FBB4DBB1ED339F9DD35C869A9C64137032FE4AE0401427A897CF04B4C1F6780E87C6F3ABB32D174F956E7AB33511DF3B34A31EFE9F8F5C212BA86CF45F2B9A105E80C91C0F550ED1F45769EF6432BB1345886B3825592674D6B5DCFB8C");
    }

    /// <summary>§8.5 合成原單狀態回覆沒有幣別；即使金額文字存在，provider 也不得把它包成 TWD Money。</summary>
    [Fact]
    public async Task OrderPayQuery_WithoutCurrency_DoesNotPublishPaidAmount()
    {
        var profile = CreateSyntheticProfile();
        var handler = new F10ProtocolHandler(profile);
        using var client = new HttpClient(handler);
        var provider = new SinopacPaymentProvider(client);

        var result = await provider.QueryPaymentAsync(profile, new PaymentQueryRequest
        {
            ProfileName = profile.Name,
            ProductOrderId = "SYNTHETIC-BIND-ORDER",
            ProviderOrderRef = SyntheticPayToken
        }, CancellationToken.None);

        Assert.Null(result.PaidAmount);
        Assert.Equal("SYNTHETIC-BIND-ORDER", result.ProductOrderId);
        Assert.Equal("OrderPayQuery", handler.CapturedApiService);
        Assert.Equal(2, handler.RequestCount);
    }

    /// <summary>
    /// 注入帶有合成敏感文字的 E0000 拒絕。只有驗簽成功且商店相符時才承認銀行拒絕；
    /// 不論失敗在哪一層，都不能發布付款頁或銀行原始說明。每個案例自行釋放合成傳輸。
    /// </summary>
    [Theory]
    [InlineData("E0000 - ", false, false, PaymentErrorKind.ProviderRejected, "CardBindProviderRejected:E0000")]
    [InlineData("E0000X ", false, false, PaymentErrorKind.ProviderRejected, "CardBindProviderRejected")]
    [InlineData("E0000 - ", true, false, PaymentErrorKind.SignatureInvalid, "SignatureInvalid")]
    [InlineData("E0000 - ", false, true, PaymentErrorKind.SignatureInvalid, "CardBindResponseMismatch")]
    public async Task CardBind_RejectedResponseDoesNotExposeDescription(
        string descriptionPrefix,
        bool invalidSignature,
        bool mismatchShop,
        PaymentErrorKind expectedKind,
        string expectedCode)
    {
        var profile = CreateSyntheticProfile();
        var handler = new F10ProtocolHandler(profile)
        {
            CardBindRejectionDescription = descriptionPrefix + "SYNTHETIC-PRIVATE-DESCRIPTION",
            UseInvalidResponseSignature = invalidSignature,
            ReturnedShopNo = mismatchShop ? "SYNTHETIC-OTHER-SHOP" : null
        };
        using var client = new HttpClient(handler);
        var provider = new SinopacPaymentProvider(client);

        var result = await ((IPaymentCardBinding)provider).CreateCardBindAsync(
            profile,
            new CardBindRequest
            {
                ProfileName = profile.Name,
                BindNo = SyntheticBindNo,
                ReturnUrl = "https://merchant.example.test/payment/bind-return"
            },
            CancellationToken.None);

        result.Status.Should().Be(PaymentStatus.Failed);
        result.PaymentPageUrl.Should().BeNullOrEmpty();
        result.Error.Kind.Should().Be(expectedKind);
        result.Error.Code.Should().Be(expectedCode);
        JsonConvert.SerializeObject(result).Should().NotContain("SYNTHETIC-PRIVATE-DESCRIPTION");
        handler.RequestCount.Should().Be(2);
    }

    /// <summary>
    /// 保護取消授權只送 OrderMaintain Command=C，回應成功後才發布 Cancelled。
    /// 合成 handler 擷取解密後的命令，不發送真實金流請求。
    /// </summary>
    [Fact]
    public async Task OrderMaintain_Cancel_MapsCommandC()
    {
        var profile = CreateSyntheticProfile();
        var handler = new F10ProtocolHandler(profile);
        using var client = new HttpClient(handler);
        var provider = new SinopacPaymentProvider(client);

        var result = await ((IPaymentOrderMaintenance)provider).CancelAuthorizationAsync(
            profile,
            new OrderMaintenanceRequest
            {
                ProfileName = profile.Name,
                OrderNo = "SYNTHETIC-CAPTURE-001"
            },
            CancellationToken.None);

        result.Status.Should().Be(PaymentStatus.Cancelled);
        result.Error.Kind.Should().Be(PaymentErrorKind.None);
        handler.CapturedApiService.Should().Be("OrderMaintain");
        handler.CapturedCommand.Should().Be("C");
    }

    /// <summary>
    /// 保護立即請款只送 OrderMaintain Command=P，銀行回應成功時才發布 Succeeded。
    /// 測試資料為合成訂單，所有 HTTP 都由本案例的 handler 回應。
    /// </summary>
    [Fact]
    public async Task OrderMaintain_Capture_MapsCommandP()
    {
        var profile = CreateSyntheticProfile();
        var handler = new F10ProtocolHandler(profile);
        using var client = new HttpClient(handler);
        var provider = new SinopacPaymentProvider(client);

        var result = await ((IPaymentOrderMaintenance)provider).CaptureNowAsync(
            profile,
            new OrderMaintenanceRequest
            {
                ProfileName = profile.Name,
                OrderNo = "SYNTHETIC-CAPTURE-002"
            },
            CancellationToken.None);

        result.Status.Should().Be(PaymentStatus.Succeeded);
        result.Error.Kind.Should().Be(PaymentErrorKind.None);
        handler.CapturedApiService.Should().Be("OrderMaintain");
        handler.CapturedCommand.Should().Be("P");
    }

    /// <summary>
    /// 維護一旦送出，不可將逾時、連線失敗、無法驗簽、缺欄及未知拒絕碼當成可重送的失敗。
    /// 用合成傳輸故障與已簽章的銀行回應做正負控制；固定原訂單、只出站一次、未知結果先查原單。
    /// </summary>
    [Theory]
    [InlineData("timeout", PaymentStatus.Unknown)]
    [InlineData("network", PaymentStatus.Unknown)]
    [InlineData("bad-signature", PaymentStatus.Unknown)]
    [InlineData("missing-command", PaymentStatus.Unknown)]
    [InlineData("wrong-order", PaymentStatus.Unknown)]
    [InlineData("unknown-rejection", PaymentStatus.Unknown)]
    [InlineData("known-rejection", PaymentStatus.Failed)]
    [InlineData("known-order-rejection", PaymentStatus.Failed)]
    [InlineData("missing-date-rejection", PaymentStatus.Unknown)]
    [InlineData("missing-description", PaymentStatus.Unknown)]
    [InlineData("missing-transaction", PaymentStatus.Unknown)]
    public async Task OrderMaintain_UncertainOutcomePreservesOriginalOrderAndRequiresQuery(string scenario, PaymentStatus expected)
    {
        var profile = CreateSyntheticProfile();
        var handler = new F10ProtocolHandler(profile) { MaintainScenario = scenario,
            UseInvalidResponseSignature = scenario == "bad-signature" };
        using var client = new HttpClient(handler);
        var provider = new SinopacPaymentProvider(client);
        const string order = "SYNTHETIC-MAINTAIN-001";

        var result = await provider.CaptureNowAsync(profile,
            new OrderMaintenanceRequest { ProfileName = profile.Name, OrderNo = order }, CancellationToken.None);

        result.Status.Should().Be(expected);
        result.ProductOrderId.Should().Be(order);
        result.ProviderTransactionId.Should().BeEmpty();
        handler.RequestCount.Should().Be(2, "只能取一次 Nonce 並送一次維護，不自動重送或查詢");
        if (expected == PaymentStatus.Unknown)
            result.Error.Message.Should().Contain("先查詢原訂單");
        else
        {
            result.Error.Kind.Should().Be(PaymentErrorKind.ProviderRejected);
            result.Diagnostics.Should().Contain("description", scenario == "known-order-rejection"
                ? "E0300 synthetic rejection" : "E0602 synthetic rejection");
        }
        if (scenario is "bad-signature" or "wrong-order")
            result.Diagnostics.Should().NotContainKey("description");
    }

    /// <summary>
    /// 保護一般付款 Gateway 對無效 ExpBillingDays 回傳標準 RequestInvalid，而非向呼叫端拋出 mapper 例外。
    /// 注入 0、31 與非數字值；斷言三例均不建立 HTTP request，合成 handler 不連接銀行。
    /// </summary>
    [Theory]
    [InlineData("0")]
    [InlineData("31")]
    [InlineData("invalid")]
    public async Task PaymentGateway_DelayedCaptureInvalidExpBillingDaysReturnsRequestInvalidBeforeNetwork(
        string expBillingDays)
    {
        var profile = CreateSyntheticProfile();
        var handler = new F10ProtocolHandler(profile);
        using var client = new HttpClient(handler);
        var provider = new SinopacPaymentProvider(client);
        var gateway = new PaymentGateway(new SyntheticF10ProfileResolver(profile), new[] { provider });

        var result = await gateway.CreatePaymentAsync(
            new PaymentCreateRequest
            {
                ProfileName = profile.Name,
                ProductOrderId = "SYNTHETIC-EXP-BILLING-INVALID-001",
                Total = new Money(1200m, "TWD"),
                PaymentMethod = "C",
                Metadata = new Dictionary<string, string>
                {
                    ["ExpBillingDays"] = expBillingDays
                }
            },
            CancellationToken.None);

        result.Status.Should().Be(PaymentStatus.Failed);
        result.Error.Kind.Should().Be(PaymentErrorKind.RequestInvalid);
        result.Error.Message.Should().Be("ExpBillingDaysInvalid");
        handler.RequestCount.Should().Be(0);
    }

    /// <summary>
    /// 保護定期 Gateway 對無效 ExpBillingDays 同樣回標準輸入錯誤，且不發出 Nonce／Order HTTP request。
    /// 合成週期欄位有效、僅天數非法，藉此確認 recurring delegate 不會遺漏一般付款的錯誤正規化。
    /// </summary>
    [Theory]
    [InlineData("0")]
    [InlineData("31")]
    public async Task PaymentGateway_RecurringInvalidExpBillingDaysReturnsRequestInvalidBeforeNetwork(
        string expBillingDays)
    {
        var profile = CreateSyntheticProfile();
        var handler = new F10ProtocolHandler(profile);
        using var client = new HttpClient(handler);
        var provider = new SinopacPaymentProvider(client);
        var gateway = new PaymentGateway(new SyntheticF10ProfileResolver(profile), new[] { provider });

        var result = await gateway.CreateRecurringAsync(
            new PaymentCreateRequest
            {
                ProfileName = profile.Name,
                ProductOrderId = "SYNTHETIC-REGULAR-EXP-BILLING-INVALID-001",
                Total = new Money(1200m, "TWD"),
                PaymentMethod = "C",
                Metadata = new Dictionary<string, string>
                {
                    ["DeductTotalNum"] = "12",
                    ["PeriodType"] = "M",
                    ["DeductFreq"] = "1",
                    ["ExpBillingDays"] = expBillingDays
                }
            },
            CancellationToken.None);

        result.Status.Should().Be(PaymentStatus.Failed);
        result.Error.Kind.Should().Be(PaymentErrorKind.RequestInvalid);
        result.Error.Message.Should().Be("ExpBillingDaysInvalid");
        result.Charges.Should().BeEmpty();
        handler.RequestCount.Should().Be(0);
    }

    /// <summary>
    /// 保護定期定額建立 payload 的 PayTypeSub、扣款期數與頻率欄位。
    /// 斷言讀取真實 provider 送出的解密本文，不只確認測試替身被呼叫。
    /// </summary>
    [Fact]
    public async Task Recurring_Create_MapsPayTypeSubRegular()
    {
        var profile = CreateSyntheticProfile();
        var handler = new F10ProtocolHandler(profile);
        using var client = new HttpClient(handler);
        var provider = new SinopacPaymentProvider(client);

        var result = await ((IPaymentRecurring)provider).CreateRecurringAsync(
            profile,
            new PaymentCreateRequest
            {
                ProfileName = profile.Name,
                ProductOrderId = "SYNTHETIC-REGULAR-MASTER-001",
                Total = new Money(1200m, "TWD"),
                PaymentMethod = "C",
                PaymentMethodSubType = "REGULAR",
                Callbacks = new PaymentCallbacks
                {
                    ReturnUrl = "https://merchant.example.test/payment/return",
                    BackendUrl = "https://merchant.example.test/payment/backend"
                },
                Metadata = new Dictionary<string, string>
                {
                    ["DeductTotalNum"] = "12",
                    ["PeriodType"] = "M",
                    ["DeductFreq"] = "1"
                }
            },
            CancellationToken.None);

        result.Status.Should().Be(PaymentStatus.Pending);
        handler.CapturedApiService.Should().Be("OrderCreate");
        handler.CapturedPayTypeSub.Should().Be("REGULAR");
        handler.CapturedDeductTotalNum.Should().Be(12);
        handler.CapturedPeriodType.Should().Be("M");
        handler.CapturedDeductFreq.Should().Be(1);
    }

    /// <summary>
    /// 保護定期定額中止只送 OrderMaintain Command=E，並核對成功回應只表示該次維護操作成功。
    /// 所有輸入及回應都由合成 handler 提供，不連接銀行或建立跨請求狀態。
    /// </summary>
    [Fact]
    public async Task Recurring_Stop_MapsCommandE()
    {
        var profile = CreateSyntheticProfile();
        var handler = new F10ProtocolHandler(profile);
        using var client = new HttpClient(handler);
        var provider = new SinopacPaymentProvider(client);

        var result = await ((IPaymentRecurring)provider).StopRecurringAsync(
            profile,
            new OrderMaintenanceRequest
            {
                ProfileName = profile.Name,
                OrderNo = "SYNTHETIC-REGULAR-MASTER-001"
            },
            CancellationToken.None);

        result.Status.Should().Be(PaymentStatus.Cancelled);
        result.Error.Kind.Should().Be(PaymentErrorKind.None);
        handler.CapturedApiService.Should().Be("OrderMaintain");
        handler.CapturedCommand.Should().Be("E");
    }

    /// <summary>
    /// 保護查詢 CardBindOut 後只將 profile 綁定的 authenticated ciphertext 交給呼叫端；
    /// 重用時 provider 驗證 profile、商店與 BindNo，短暫解密後才送入加密 OrderCreate。
    /// 決定性斷言確認 token 不出現在回傳結果或外層 HTTP JSON。
    /// </summary>
    [Fact]
    public async Task CardBind_QueryReturnsOpaqueEnvelopeAndBindTokenNeverLeavesEncryptedBoundary()
    {
        var profile = CreateSyntheticProfile();
        var handler = new F10ProtocolHandler(profile);
        using var client = new HttpClient(handler);
        var provider = new SinopacPaymentProvider(client);

        var binding = (IPaymentCardBinding)provider;
        var bindResult = await binding.QueryCardBindAsync(
            profile,
            new CardBindQueryRequest
            {
                ProfileName = profile.Name,
                PayToken = SyntheticPayToken,
                ExpectedBindNo = SyntheticBindNo
            },
            CancellationToken.None);

        bindResult.Status.Should().Be(PaymentStatus.Succeeded);
        bindResult.ProtectedBindToken.Should().NotBeNullOrWhiteSpace();
        bindResult.ProtectedBindToken.Should().NotContain(SyntheticBindToken);
        bindResult.ProtectedBindToken.Should().NotContain("\"Message\"");

        var paymentResult = await provider.CreatePaymentAsync(
            profile,
            new PaymentCreateRequest
            {
                ProductOrderId = "SYNTHETIC-BOUND-PAYMENT-001",
                Total = new Money(1200m, "TWD"),
                PaymentMethod = "C",
                Callbacks = new PaymentCallbacks
                {
                    ReturnUrl = "https://merchant.example.test/payment/return",
                    BackendUrl = "https://merchant.example.test/payment/backend"
                },
                Metadata = new Dictionary<string, string>
                {
                    ["BindNo"] = SyntheticBindNo,
                    ["ProtectedBindToken"] = bindResult.ProtectedBindToken,
                    ["AutoBilling"] = "N",
                    ["ExpBillingDays"] = "1",
                    ["CardNumber"] = "4111111111111111"
                }
            },
            CancellationToken.None);

        paymentResult.Status.Should().Be(PaymentStatus.Pending);
        handler.CapturedApiService.Should().Be("OrderCreate");
        handler.OrderCreateContainedBindToken.Should().BeTrue();
        handler.OrderCreateOuterJsonContainedBindToken.Should().BeFalse();
        var publicResult = JsonConvert.SerializeObject(paymentResult);
        publicResult.Should().NotContain(SyntheticBindToken);
        publicResult.Should().NotContain("4111111111111111");
    }

    /// <summary>
    /// 保護產品層保存的 BindToken 密文不可被竄改；先完成一次合成查詢，再破壞封裝尾端，
    /// 確認付款操作在送出任何 Nonce／Order 請求前失敗。測試 handler 只保存請求數。
    /// </summary>
    [Fact]
    public async Task CardBind_ProtectedTokenTamperingRejectedBeforeNetwork()
    {
        var profile = CreateSyntheticProfile();
        var handler = new F10ProtocolHandler(profile);
        using var client = new HttpClient(handler);
        var provider = new SinopacPaymentProvider(client);
        var binding = (IPaymentCardBinding)provider;

        var bindResult = await binding.QueryCardBindAsync(
            profile,
            new CardBindQueryRequest
            {
                ProfileName = profile.Name,
                PayToken = SyntheticPayToken,
                ExpectedBindNo = SyntheticBindNo
            },
            CancellationToken.None);

        var protectedToken = bindResult.ProtectedBindToken;
        protectedToken.Should().NotBeNullOrWhiteSpace();
        protectedToken = protectedToken[..^1] + (protectedToken[^1] == 'A' ? "B" : "A");

        var result = await provider.CreatePaymentAsync(
            profile,
            CreateBoundPaymentRequest(protectedToken),
            CancellationToken.None);

        result.Status.Should().Be(PaymentStatus.Failed);
        result.Error.Kind.Should().Be(PaymentErrorKind.SerializationFailure);
        handler.RequestCount.Should().Be(2);
    }

    /// <summary>
    /// 保護 profile A 的密文不能搬到 profile B 使用；profile 名稱、商店及金鑰皆屬封裝關聯範圍，
    /// 且跨 profile 拒絕必須發生在 profile B 的首次 Nonce 請求之前。
    /// </summary>
    [Fact]
    public async Task CardBind_ProtectedTokenCannotCrossProfile()
    {
        var profileA = CreateSyntheticProfile();
        var handlerA = new F10ProtocolHandler(profileA);
        using var clientA = new HttpClient(handlerA);
        var providerA = new SinopacPaymentProvider(clientA);

        var bindResult = await ((IPaymentCardBinding)providerA).QueryCardBindAsync(
            profileA,
            new CardBindQueryRequest
            {
                ProfileName = profileA.Name,
                PayToken = SyntheticPayToken,
                ExpectedBindNo = SyntheticBindNo
            },
            CancellationToken.None);

        var profileB = CreateSyntheticProfile();
        profileB.Name = "SyntheticOtherF10";
        profileB.Credentials["ShopNo"] = "SYNTHETIC-SHOP-002";
        var handlerB = new F10ProtocolHandler(profileB);
        using var clientB = new HttpClient(handlerB);
        var providerB = new SinopacPaymentProvider(clientB);

        var result = await providerB.CreatePaymentAsync(
            profileB,
            CreateBoundPaymentRequest(bindResult.ProtectedBindToken),
            CancellationToken.None);

        result.Status.Should().Be(PaymentStatus.Failed);
        result.Error.Kind.Should().Be(PaymentErrorKind.SerializationFailure);
        handlerA.RequestCount.Should().Be(2);
        handlerB.RequestCount.Should().Be(0);
    }

    /// <summary>
    /// 使用真 provider 與合成已驗簽的永豐建單回應，保護無 OTP 直接授權回到待查詢而不是拒絕或付款成功；
    /// 另注入無綁卡、錯簽章、錯商店、錯單、錯方式、錯金額或非成功代碼，確保無頁面例外不被濫用。
    /// </summary>
    [Theory]
    [InlineData("direct", PaymentStatus.Pending, PaymentErrorKind.None)]
    [InlineData("hosted", PaymentStatus.Unknown, PaymentErrorKind.Unexpected)]
    [InlineData("bad-signature", PaymentStatus.Unknown, PaymentErrorKind.SignatureInvalid)]
    [InlineData("wrong-shop", PaymentStatus.Unknown, PaymentErrorKind.Unexpected)]
    [InlineData("wrong-order", PaymentStatus.Unknown, PaymentErrorKind.Unexpected)]
    [InlineData("wrong-method", PaymentStatus.Unknown, PaymentErrorKind.Unexpected)]
    [InlineData("wrong-amount", PaymentStatus.Unknown, PaymentErrorKind.Unexpected)]
    [InlineData("wrong-status", PaymentStatus.Unknown, PaymentErrorKind.Unexpected)]
    [InlineData("wrong-code", PaymentStatus.Unknown, PaymentErrorKind.Unexpected)]
    [InlineData("documented-rejection", PaymentStatus.Failed, PaymentErrorKind.ProviderRejected)]
    [InlineData("timeout", PaymentStatus.Unknown, PaymentErrorKind.NetworkFailure)]
    public async Task BoundCard_NoPage_DirectResponseStillRequiresQuery(
        string scenario, PaymentStatus status, PaymentErrorKind error)
    {
        var profile = CreateSyntheticProfile();
        var handler = new F10ProtocolHandler(profile) { DirectCreateScenario = scenario };
        using var client = new HttpClient(handler);
        var provider = new SinopacPaymentProvider(client);
        var bindToken = scenario == "hosted" ? string.Empty :
            SinopacBindTokenProtector.Protect(profile, profile.Credentials["ShopNo"], SyntheticBindNo, SyntheticBindToken);
        var result = await provider.CreatePaymentAsync(profile, CreateBoundPaymentRequest(bindToken), CancellationToken.None);

        result.Status.Should().Be(status);
        result.Error.Kind.Should().Be(error);
        result.PaymentPageUrl.Should().BeEmpty();
        result.ProductOrderId.Should().Be("SYNTHETIC-BOUND-PAYMENT-001");
        if (scenario is "hosted" or "documented-rejection")
        {
            result.Diagnostics["order_no"].Should().Be("SYNTHETIC-BOUND-PAYMENT-001");
            result.Diagnostics["status"].Should().Be(scenario == "hosted" ? "S" : "F");
            result.Diagnostics["description"].Should().Be(scenario == "hosted"
                ? "S0000 – 處理成功" : "E0602 – 收款方式未啟用");
        }
        if (scenario is "bad-signature" or "wrong-shop" or "wrong-order")
            result.Diagnostics.Should().BeEmpty();
        handler.RequestCount.Should().Be(2, "one nonce and one create, with no autonomous retry or query");
    }

    /// <summary>
    /// 保護金流憑證或綁卡 token 不得送往未加密 HTTP endpoint。
    /// 假傳輸的請求數為決定性斷言，證明 URI 驗證在任何網路 I/O 前完成。
    /// </summary>
    [Fact]
    public async Task Sinopac_HttpEndpointRejectedBeforeNetwork()
    {
        var profile = CreateSyntheticProfile();
        profile.Endpoints["ApiBaseUrl"] = "http://sandbox.sinopac.test/QPay/";
        var handler = new F10ProtocolHandler(profile);
        using var client = new HttpClient(handler);
        var provider = new SinopacPaymentProvider(client);

        var result = await ((IPaymentCardBinding)provider).CreateCardBindAsync(
            profile,
            new CardBindRequest
            {
                ProfileName = profile.Name,
                BindNo = SyntheticBindNo,
                ReturnUrl = "https://merchant.example.test/payment/bind-return"
            },
            CancellationToken.None);

        result.Status.Should().Be(PaymentStatus.Failed);
        result.Error.Kind.Should().Be(PaymentErrorKind.ConfigurationInvalid);
        handler.RequestCount.Should().Be(0);
    }

    /// <summary>
    /// 保護 OrderPayQuery 的 CardBindOut 只能用於預期商店與 BindNo；
    /// 以有效外層簽章注入 scope／correlation 衝突，確認不能發布可重用的 protected token。
    /// </summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task CardBind_QueryRejectsMismatchedShopOrBindNo(
        bool mismatchShop,
        bool mismatchBindNo)
    {
        var profile = CreateSyntheticProfile();
        var handler = new F10ProtocolHandler(profile)
        {
            ReturnedShopNo = mismatchShop ? "SYNTHETIC-OTHER-SHOP" : null,
            ReturnedBindNo = mismatchBindNo ? "SYNTHETIC-OTHER-BIND" : null
        };
        using var client = new HttpClient(handler);
        var provider = new SinopacPaymentProvider(client);

        var result = await ((IPaymentCardBinding)provider).QueryCardBindAsync(
            profile,
            new CardBindQueryRequest
            {
                ProfileName = profile.Name,
                PayToken = SyntheticPayToken,
                ExpectedBindNo = SyntheticBindNo
            },
            CancellationToken.None);

        result.Status.Should().Be(PaymentStatus.Failed);
        result.ProtectedBindToken.Should().BeEmpty();
        result.Error.HasError.Should().BeTrue();
        handler.RequestCount.Should().Be(2);
    }

    /// <summary>
    /// 建立綁卡 token 已由 profile-bound authenticated envelope 保護的合成付款請求；
    /// 每個測試各自持有 DTO，避免透過共用集合保留另一個案例的秘密。
    /// </summary>
    private static PaymentCreateRequest CreateBoundPaymentRequest(string protectedBindToken)
    {
        return new PaymentCreateRequest
        {
            ProductOrderId = "SYNTHETIC-BOUND-PAYMENT-001",
            Total = new Money(1200m, "TWD"),
            PaymentMethod = "C",
            Callbacks = new PaymentCallbacks
            {
                ReturnUrl = "https://merchant.example.test/payment/return",
                BackendUrl = "https://merchant.example.test/payment/backend"
            },
            Metadata = new Dictionary<string, string>
            {
                ["BindNo"] = SyntheticBindNo,
                ["ProtectedBindToken"] = protectedBindToken,
                ["AutoBilling"] = "N",
                ["ExpBillingDays"] = "1"
            }
        };
    }

    /// <summary>
    /// 保護 RegularQuery 子單在相同狀態與日期時仍以各自穩定 OrderNo 保留為獨立資料列。
    /// 回傳集合是本次操作建立的唯讀副本，不保存於 provider 或跨查詢共用。
    /// </summary>
    [Fact]
    public async Task Recurring_Query_PreservesDistinctStableChargeOrders()
    {
        var profile = CreateSyntheticProfile();
        var handler = new F10ProtocolHandler(profile);
        handler.UseDuplicateRecurringOrderNo = false;
        using var client = new HttpClient(handler);
        var provider = new SinopacPaymentProvider(client);

        var result = await ((IPaymentRecurring)provider).QueryRecurringAsync(
            profile,
            new RecurringQueryRequest
            {
                ProfileName = profile.Name,
                MasterOrderNo = "SYNTHETIC-REGULAR-MASTER-001"
            },
            CancellationToken.None);

        result.Status.Should().Be(PaymentStatus.Pending);
        result.Charges.Should().HaveCount(2);
        result.Charges.Select(charge => charge.OrderNo)
            .Should().Equal("SYNTHETIC-REGULAR-001", "SYNTHETIC-REGULAR-002");
        result.Charges.Select(charge => charge.DeductStatus)
            .Should().OnlyContain(status => status == "00");
        var mutableView = result.Charges as IList<RecurringChargeResult>;
        mutableView.Should().NotBeNull();
        Assert.Throws<NotSupportedException>(() => mutableView!.Add(new RecurringChargeResult()));
    }

    /// <summary>
    /// 保護 RegularQuery 的 DeductNum 已扣款期數不得以缺少子單的部分集合發布。
    /// 合成回應回報兩個已扣款期數但只提供一列；結果必須整份拒絕且不回傳任何候選列。
    /// </summary>
    [Fact]
    public async Task Recurring_Query_MissingDeductedCharge_FailsClosed()
    {
        var profile = CreateSyntheticProfile();
        var handler = new F10ProtocolHandler(profile)
        {
            UseMissingRecurringCharge = true
        };
        using var client = new HttpClient(handler);
        var provider = new SinopacPaymentProvider(client);

        var result = await ((IPaymentRecurring)provider).QueryRecurringAsync(
            profile,
            new RecurringQueryRequest
            {
                ProfileName = profile.Name,
                MasterOrderNo = "SYNTHETIC-REGULAR-MASTER-001"
            },
            CancellationToken.None);

        result.Status.Should().Be(PaymentStatus.Failed);
        result.Error.Kind.Should().Be(PaymentErrorKind.SignatureInvalid);
        result.Error.Code.Should().Be("RegularQueryResponseMismatch");
        result.Charges.Should().BeEmpty();
        handler.RequestCount.Should().Be(2);
    }

    /// <summary>
    /// 保護已回報扣款期數中的子單期數必須位於 1..DeductNum 完整範圍。
    /// 合成回應數量與 DeductNum 相同但使用 1、3 期；必須拒絕缺少第 2 期且超出已扣款期數的集合。
    /// </summary>
    [Fact]
    public async Task Recurring_Query_OutOfRangeDeductedPeriod_FailsClosed()
    {
        var profile = CreateSyntheticProfile();
        var handler = new F10ProtocolHandler(profile)
        {
            UseGappedRecurringPeriods = true
        };
        using var client = new HttpClient(handler);
        var provider = new SinopacPaymentProvider(client);

        var result = await ((IPaymentRecurring)provider).QueryRecurringAsync(
            profile,
            new RecurringQueryRequest
            {
                ProfileName = profile.Name,
                MasterOrderNo = "SYNTHETIC-REGULAR-MASTER-001"
            },
            CancellationToken.None);

        result.Status.Should().Be(PaymentStatus.Failed);
        result.Error.Kind.Should().Be(PaymentErrorKind.SerializationFailure);
        result.Error.Code.Should().Be("RegularQueryIdentityConflict");
        result.Charges.Should().BeEmpty();
        handler.RequestCount.Should().Be(2);
    }

    /// <summary>
    /// 保護同一 RegularQuery 消費集合內不得有重複穩定訂單 ID；
    /// 遇到衝突時整份 candidate fail closed，不發布其中任一筆。
    /// </summary>
    [Fact]
    public async Task Recurring_Query_DuplicateStableOrderIdentity_FailsClosed()
    {
        var profile = CreateSyntheticProfile();
        var handler = new F10ProtocolHandler(profile)
        {
            UseDuplicateRecurringOrderNo = true
        };
        using var client = new HttpClient(handler);
        var provider = new SinopacPaymentProvider(client);

        var result = await ((IPaymentRecurring)provider).QueryRecurringAsync(
            profile,
            new RecurringQueryRequest
            {
                ProfileName = profile.Name,
                MasterOrderNo = "SYNTHETIC-REGULAR-MASTER-001"
            },
            CancellationToken.None);

        result.Status.Should().Be(PaymentStatus.Failed);
        result.Error.Kind.Should().Be(PaymentErrorKind.SerializationFailure);
        result.Charges.Should().BeEmpty();
    }

    /// <summary>
    /// 保護定期查詢的本地集合上限；超過 1,000 筆時整份候選集合拒絕發布，避免無界配置與部分快照。
    /// </summary>
    [Fact]
    public async Task Recurring_Query_OverMaximumChargeCountFailsClosed()
    {
        var profile = CreateSyntheticProfile();
        var handler = new F10ProtocolHandler(profile)
        {
            UseTooManyRecurringCharges = true
        };
        using var client = new HttpClient(handler);
        var provider = new SinopacPaymentProvider(client);

        var result = await ((IPaymentRecurring)provider).QueryRecurringAsync(
            profile,
            new RecurringQueryRequest
            {
                ProfileName = profile.Name,
                MasterOrderNo = "SYNTHETIC-REGULAR-MASTER-001"
            },
            CancellationToken.None);

        result.Status.Should().Be(PaymentStatus.Failed);
        result.Error.Code.Should().Be("RegularQueryResponseMismatch");
        result.Charges.Should().BeEmpty();
    }

    /// <summary>
    /// 保護未知 Content-Length／chunked 回應不能繞過固定本文上限；只允許讀到上限加一個偵測位元組，
    /// 隨後必須拒絕發布並由 response owner 釋放 stream，避免任意回應造成無界緩衝。
    /// </summary>
    [Fact]
    public async Task Recurring_Query_OversizedChunkedResponseFailsClosedAndStopsReading()
    {
        var profile = CreateSyntheticProfile();
        var stream = new GeneratedResponseStream(SinopacPaymentProvider.MaximumResponseBodyBytes + 4096);
        var handler = new SyntheticResponseHandler(stream);
        using var client = new HttpClient(handler);
        var provider = new SinopacPaymentProvider(client);

        var result = await ((IPaymentRecurring)provider).QueryRecurringAsync(
            profile,
            new RecurringQueryRequest
            {
                ProfileName = profile.Name,
                MasterOrderNo = "SYNTHETIC-REGULAR-MASTER-001"
            },
            CancellationToken.None);

        result.Status.Should().Be(PaymentStatus.Failed);
        result.Error.Kind.Should().Be(PaymentErrorKind.SerializationFailure);
        result.Error.Code.Should().Be("Nonce:ResponseTooLarge");
        result.Charges.Should().BeEmpty();
        handler.RequestCount.Should().Be(1);
        stream.BytesRead.Should().Be(SinopacPaymentProvider.MaximumResponseBodyBytes + 1);
        stream.IsDisposed.Should().BeTrue();
    }

    /// <summary>
    /// 保護 ResponseHeadersRead 後的本文傳輸仍受 HttpClient.Timeout 等效總逾時約束；
    /// 注入永不完成的合成 stream，確認逾時會回傳失敗且 response Dispose 釋放 stream。
    /// </summary>
    [Fact]
    public async Task Recurring_Query_ResponseBodyTimeoutReturnsFailureAndDisposesStream()
    {
        var profile = CreateSyntheticProfile();
        var stream = new GeneratedResponseStream(0, blockReads: true);
        var handler = new SyntheticResponseHandler(stream);
        using var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromMilliseconds(300)
        };
        var provider = new SinopacPaymentProvider(client);

        var result = await ((IPaymentRecurring)provider).QueryRecurringAsync(
            profile,
            new RecurringQueryRequest
            {
                ProfileName = profile.Name,
                MasterOrderNo = "SYNTHETIC-REGULAR-MASTER-001"
            },
            CancellationToken.None);

        result.Status.Should().Be(PaymentStatus.Failed);
        result.Error.Kind.Should().Be(PaymentErrorKind.NetworkFailure);
        result.Error.Code.Should().Be("Nonce:Timeout");
        handler.RequestCount.Should().Be(1);
        stream.IsDisposed.Should().BeTrue();
    }

    /// <summary>
    /// 規格名稱沿用 F10 的 log 驗收；Payments core 沒有直接 logger，故以實際 diagnostics sanitizer 邊界作決定性證據。
    /// 這不是 host 的 Exception.log sink capture，報告仍會明列該實機／宿主整合邊界。
    /// </summary>
    [Fact]
    public void Logs_NoCardNumberOrBindToken()
    {
        var sanitized = PaymentDiagnosticsSanitizer.Sanitize(
            new Dictionary<string, string>
            {
                ["card_number"] = "4111111111111111",
                ["bind_token"] = SyntheticBindToken,
                ["order_no"] = "SYNTHETIC-ORDER-001"
            });

        sanitized["card_number"].Should().NotBe("4111111111111111");
        sanitized["bind_token"].Should().NotBe(SyntheticBindToken);
        sanitized["order_no"].Should().Be("SYNTHETIC-ORDER-001");
    }

    /// <summary>
    /// 保護 callback 重送不會由 provider parser 直接發布成功或付款金額。
    /// parser 無跨請求狀態；測試只證明重送仍是同一查詢線索，不代替資料庫入帳冪等測試。
    /// </summary>
    [Fact]
    public async Task Callback_Duplicate_NotDoubleRecorded()
    {
        var profile = CreateSyntheticProfile();
        using var client = new HttpClient(new NeverCalledHandler());
        var provider = new SinopacPaymentProvider(client);
        var request = CreateCallback("CaptureOut");

        var first = await provider.ParseCallbackAsync(profile, request, CancellationToken.None);
        var duplicate = await provider.ParseCallbackAsync(profile, request, CancellationToken.None);

        first.Status.Should().Be(PaymentStatus.Pending);
        duplicate.Status.Should().Be(PaymentStatus.Pending);
        first.PaidAmount.Should().BeNull();
        duplicate.PaidAmount.Should().BeNull();
        first.ProviderTransactionId.Should().Be(SyntheticPayToken);
        duplicate.ProviderTransactionId.Should().Be(SyntheticPayToken);
        first.Acknowledgement.Should().Be(PaymentCallbackAcknowledgement.None);
        duplicate.Acknowledgement.Should().Be(PaymentCallbackAcknowledgement.None);
    }

    /// <summary>
    /// 保護請款通知先於授權通知時，兩個 callback 都不被當成付款結果；
    /// 最終狀態必須由銀行查詢及產品持久層原子冪等更新決定。
    /// </summary>
    [Fact]
    public async Task Callback_CaptureBeforeAuthNotice_IdempotentFinalState()
    {
        var profile = CreateSyntheticProfile();
        using var client = new HttpClient(new NeverCalledHandler());
        var provider = new SinopacPaymentProvider(client);

        var captureNotice = await provider.ParseCallbackAsync(
            profile,
            CreateCallback("CaptureOut"),
            CancellationToken.None);
        var authNotice = await provider.ParseCallbackAsync(
            profile,
            CreateCallback("PayOut"),
            CancellationToken.None);

        captureNotice.Status.Should().Be(PaymentStatus.Pending);
        authNotice.Status.Should().Be(PaymentStatus.Pending);
        captureNotice.ProviderTransactionId.Should().Be(authNotice.ProviderTransactionId);
        captureNotice.PaidAmount.Should().BeNull();
        authNotice.PaidAmount.Should().BeNull();
    }

    /// <summary>
    /// 建立含固定合成 ShopNo、AES key fragments、X-KeyID 與 sandbox 測試 URI 的 profile。
    /// 這些值不是 User Secrets，也不能用於真實商店或正式金流。
    /// </summary>
    private static PaymentMerchantProfile CreateSyntheticProfile()
    {
        return new PaymentMerchantProfile
        {
            Name = "SyntheticF10",
            Provider = PaymentProviderKind.Sinopac,
            Credentials = new Dictionary<string, string>
            {
                ["ShopNo"] = "SYNTHETIC-SHOP-001",
                ["A1"] = "0011223344556677",
                ["A2"] = "8899AABBCCDDEEFF",
                ["B1"] = "1021324354657687",
                ["B2"] = "98A9BACBDCEDFE0F",
                ["XKeyId"] = "SYNTHETIC-XKEY"
            },
            Endpoints = new Dictionary<string, string>
            {
                ["ApiBaseUrl"] = "https://sandbox.sinopac.test/QPay/"
            }
        };
    }

    /// <summary>
    /// 建立只服務本案例的 synthetic profile resolver；它不讀 User Secrets，且以複本回傳名稱解析結果。
    /// resolver 的唯一 profile 只含合成憑證，生命週期不超出目前 Gateway 測試。
    /// </summary>
    private sealed class SyntheticF10ProfileResolver : IPaymentProfileResolver
    {
        private readonly PaymentMerchantProfile _profile;

        /// <summary>以目前測試獨有的合成 profile 建立 resolver。</summary>
        public SyntheticF10ProfileResolver(PaymentMerchantProfile profile)
        {
            _profile = profile;
        }

        /// <summary>依指定名稱回傳該案例的 profile 複本，不查詢外部設定或共享目錄。</summary>
        public PaymentMerchantProfile Resolve(string? profileName)
        {
            return _profile with
            {
                Name = string.IsNullOrWhiteSpace(profileName) ? _profile.Name : profileName
            };
        }
    }

    /// <summary>
    /// 建立最小 callback 欄位投影；事件類型只是合成輸入，付款狀態仍不得由 callback 直接發布。
    /// </summary>
    private static PaymentCallbackRequest CreateCallback(string apiType)
    {
        return new PaymentCallbackRequest
        {
            ProfileName = "SyntheticF10",
            ProviderHint = PaymentProviderKind.Sinopac,
            Form = new Dictionary<string, string>
            {
                ["ShopNo"] = "SYNTHETIC-SHOP-001",
                ["PayToken"] = SyntheticPayToken,
                ["APType"] = apiType
            }
        };
    }

    /// <summary>
    /// 永不回應網路的 handler，供純 callback parser 測試使用；若解析路徑誤發 HTTP，測試立即失敗。
    /// </summary>
    private sealed class NeverCalledHandler : HttpMessageHandler
    {
        /// <summary>以測試失敗拒絕任何網路傳輸，證明 callback parser 是同步無狀態解析。</summary>
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            throw new InvalidOperationException("Callback parsing must not issue HTTP requests.");
        }
    }

    /// <summary>
    /// 為本文大小與逾時測試提供單案例 response stream；handler 與 HttpClient 不共用此可變狀態。
    /// 其唯一 Dispose owner 是包裝它的 StreamContent，並由 provider Dispose response 觸發。
    /// </summary>
    private sealed class GeneratedResponseStream : Stream
    {
        private readonly bool _blockReads;
        private int _remainingBytes;

        /// <summary>建立不配置整份本文的合成串流，並選擇立即產生位元組或等待取消。</summary>
        /// <param name="length">可產生的合成本文長度。</param>
        /// <param name="blockReads">為 true 時，非同步讀取只會在取消後結束。</param>
        public GeneratedResponseStream(int length, bool blockReads = false)
        {
            _remainingBytes = length;
            _blockReads = blockReads;
        }

        /// <summary>取得讀取量，以確定性驗證消費者在上限加一個位元組時停止。</summary>
        public int BytesRead { get; private set; }

        /// <summary>取得 stream 是否已由 response／content 的 owner 確定釋放。</summary>
        public bool IsDisposed { get; private set; }

        /// <inheritdoc />
        public override bool CanRead => !IsDisposed;

        /// <inheritdoc />
        public override bool CanSeek => false;

        /// <inheritdoc />
        public override bool CanWrite => false;

        /// <inheritdoc />
        public override long Length => throw new NotSupportedException();

        /// <inheritdoc />
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        /// <inheritdoc />
        public override void Flush()
        {
        }

        /// <inheritdoc />
        public override int Read(byte[] buffer, int offset, int count)
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            var read = Math.Min(count, _remainingBytes);
            Array.Fill(buffer, (byte)'x', offset, read);
            _remainingBytes -= read;
            BytesRead += read;
            return read;
        }

        /// <inheritdoc />
        public override int Read(Span<byte> buffer)
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            var read = Math.Min(buffer.Length, _remainingBytes);
            buffer[..read].Fill((byte)'x');
            _remainingBytes -= read;
            BytesRead += read;
            return read;
        }

        /// <inheritdoc />
        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            if (_blockReads)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            return Read(buffer.Span);
        }

        /// <inheritdoc />
        public override async Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken)
        {
            return await ReadAsync(buffer.AsMemory(offset, count), cancellationToken);
        }

        /// <inheritdoc />
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        /// <inheritdoc />
        public override void SetLength(long value) => throw new NotSupportedException();

        /// <inheritdoc />
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        /// <inheritdoc />
        protected override void Dispose(bool disposing)
        {
            IsDisposed = true;
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// 只對本測試的假請求回傳指定 stream；不記錄 request URI、標頭或本文。
    /// response content 對 stream 的唯一 owner，測試只查詢計數而不延長跨案例資源生命週期。
    /// </summary>
    private sealed class SyntheticResponseHandler : HttpMessageHandler
    {
        private readonly Stream _responseStream;
        private int _requestCount;

        /// <summary>建立持有單一 response stream 的合成 HTTP handler。</summary>
        /// <param name="responseStream">本案例專屬、由 response content 負責釋放的串流。</param>
        public SyntheticResponseHandler(Stream responseStream)
        {
            _responseStream = responseStream;
        }

        /// <summary>取得送入假傳輸的請求數，不保留請求或任何付款識別。</summary>
        public int RequestCount => Volatile.Read(ref _requestCount);

        /// <inheritdoc />
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Interlocked.Increment(ref _requestCount);
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(_responseStream)
            };
            response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            return Task.FromResult(response);
        }
    }

    /// <summary>
    /// 對單一案例提供兩階段 QPay 回應：Nonce 與簽章加密的成功結果。
    /// Handler 只保存測試觀察所需的服務名、命令、排程數值與布林值，不保留 token 本文。
    /// </summary>
    private sealed class F10ProtocolHandler : HttpMessageHandler
    {
        private static readonly JsonSerializerSettings SerializerSettings = new()
        {
            NullValueHandling = NullValueHandling.Ignore,
            DefaultValueHandling = DefaultValueHandling.Ignore
        };

        private readonly PaymentMerchantProfile _profile;
        private int _requestCount;

        /// <summary>建立綁定本測試 profile 的合成傳輸 owner，避免不同案例共用商店狀態。</summary>
        public F10ProtocolHandler(PaymentMerchantProfile profile)
        {
            _profile = profile;
        }

        /// <summary>是否注入 1、3 期但 DeductNum=2 的缺口與超界扣款資料。</summary>
        public bool UseGappedRecurringPeriods { get; set; }

        /// <summary>是否刻意讓扣款子單缺列，以驗證 DeductNum 不符時不得發布部分集合。</summary>
        public bool UseMissingRecurringCharge { get; set; }

        /// <summary>是否刻意讓兩筆扣款子單具有相同 OrderNo，以注入穩定 ID 衝突。</summary>
        public bool UseDuplicateRecurringOrderNo { get; set; }

        /// <summary>是否注入超過本地 1,000 筆上限的定期扣款候選。</summary>
        public bool UseTooManyRecurringCharges { get; set; }

        /// <summary>取得本案例目前送入合成傳輸的請求數，不保留 request 或其本文。</summary>
        public int RequestCount => Volatile.Read(ref _requestCount);

        /// <summary>可選擇以有效簽章回傳錯誤商店代號，供 provider-side scope 驗證測試使用。</summary>
        public string? ReturnedShopNo { get; set; }

        /// <summary>可選擇以有效簽章回傳錯誤綁卡編號，供 provider-side correlation 驗證測試使用。</summary>
        public string? ReturnedBindNo { get; set; }

        /// <summary>只對本次合成建單回無頁面形狀並注入指定失效，不使用真商店或金鑰。</summary>
        public string? DirectCreateScenario { get; set; }

        /// <summary>非 null 時以指定的合成說明注入已簽章的綁卡拒絕，不提供付款頁。</summary>
        public string? CardBindRejectionDescription { get; set; }

        /// <summary>僅本案例持有的合成維護回應或傳輸故障選擇，不觸網。</summary>
        public string? MaintainScenario { get; set; }

        /// <summary>故意破壞本案例的回應簽章，以證明拒絕分類不會繞過驗簽。</summary>
        public bool UseInvalidResponseSignature { get; set; }

        /// <summary>只保存綁卡本文鍵名，不保留解密後的值。</summary>
        public string[] CapturedCardBindFields { get; private set; } = [];

        /// <summary>最近一筆訂單封包所使用的 APIService；不保存完整外層本文。</summary>
        public string CapturedApiService { get; private set; } = string.Empty;

        /// <summary>最近一筆封包的簽章，用於固定 golden 向量比對。</summary>
        public string CapturedSignature { get; private set; } = string.Empty;

        /// <summary>最近一筆封包的密文本文，用於固定 golden 向量比對。</summary>
        public string CapturedEncryptedMessage { get; private set; } = string.Empty;

        /// <summary>最近一筆解密 request 的訂單維護命令；不保留原始 JSON。</summary>
        public string CapturedCommand { get; private set; } = string.Empty;

        /// <summary>最近一筆建立付款 request 的 PayTypeSub。</summary>
        public string CapturedPayTypeSub { get; private set; } = string.Empty;

        /// <summary>最近一筆建立付款 request 的定期扣款總期數。</summary>
        public int? CapturedDeductTotalNum { get; private set; }

        /// <summary>最近一筆建立付款 request 的定期扣款週期類型。</summary>
        public string CapturedPeriodType { get; private set; } = string.Empty;

        /// <summary>最近一筆建立付款 request 的定期扣款頻率。</summary>
        public int? CapturedDeductFreq { get; private set; }

        /// <summary>解密 request 時是否看見預期綁卡 token；不保留該 token 字串。</summary>
        public bool OrderCreateContainedBindToken { get; private set; }

        /// <summary>傳送中的外層 JSON 是否意外含明文綁卡 token。</summary>
        public bool OrderCreateOuterJsonContainedBindToken { get; private set; }

        /// <summary>
        /// 回覆固定 Nonce，解密並只投影必要欄位，再回傳簽章與 AES 加密的合成 response。
        /// Request、response 及每次 HTTP message 的實際 Dispose owner 是 HttpClient／provider 呼叫端。
        /// </summary>
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Interlocked.Increment(ref _requestCount);
            if (request.RequestUri!.AbsolutePath.EndsWith("/Nonce", StringComparison.Ordinal))
            {
                return JsonResponse("{\"Nonce\":\"" + SyntheticNonce + "\"}");
            }

            var wireJson = await request.Content!.ReadAsStringAsync(cancellationToken);
            var envelope = JsonConvert.DeserializeObject<SinopacWebApiMessage>(wireJson)
                ?? throw new InvalidOperationException("Synthetic request envelope was empty.");
            CapturedApiService = envelope.APIService;
            CapturedSignature = envelope.Sign;
            CapturedEncryptedMessage = envelope.Message;
            if (envelope.APIService == "OrderCreate" && DirectCreateScenario == "timeout")
                throw new TaskCanceledException("Synthetic order timeout after sending.");

            if (envelope.APIService == "OrderMaintain" && MaintainScenario == "timeout")
                throw new TaskCanceledException("Synthetic maintenance timeout.");
            if (envelope.APIService == "OrderMaintain" && MaintainScenario == "network")
                throw new HttpRequestException("Synthetic maintenance transport failure.");

            var aesKey = SinopacCrypto.BuildAesKey(_profile);
            var requestJson = SinopacCrypto.Decrypt(aesKey, envelope.Message, envelope.Nonce);
            var requestObject = JObject.Parse(requestJson);
            CapturedCommand = (string?)requestObject["Command"] ?? string.Empty;

            if (string.Equals(envelope.APIService, "CardBindCreate", StringComparison.Ordinal))
            {
                CapturedCardBindFields = requestObject.Properties().Select(field => field.Name).ToArray();
            }

            if (string.Equals(envelope.APIService, "OrderCreate", StringComparison.Ordinal))
            {
                var cardParam = requestObject["CardParam"];
                CapturedPayTypeSub = (string?)cardParam?["PayTypeSub"] ?? string.Empty;
                CapturedDeductTotalNum = (int?)cardParam?["DeductTotalNum"];
                CapturedPeriodType = (string?)cardParam?["PeriodType"] ?? string.Empty;
                CapturedDeductFreq = (int?)cardParam?["DeductFreq"];
                OrderCreateContainedBindToken =
                    string.Equals((string?)cardParam?["BindToken"], SyntheticBindToken, StringComparison.Ordinal);
                OrderCreateOuterJsonContainedBindToken = wireJson.Contains(
                    SyntheticBindToken,
                    StringComparison.Ordinal);
            }

            var response = BuildResponse(envelope.APIService, requestObject);
            var responseJson = JsonConvert.SerializeObject(response, SerializerSettings);
            var responseEnvelope = new SinopacWebApiMessage
            {
                Version = "1.0.0",
                ShopNo = envelope.ShopNo,
                APIService = envelope.APIService,
                Nonce = envelope.Nonce,
                Message = SinopacCrypto.Encrypt(aesKey, responseJson, envelope.Nonce),
                Sign = UseInvalidResponseSignature || (envelope.APIService == "OrderCreate" && DirectCreateScenario == "bad-signature")
                    ? new string('0', 64)
                    : SinopacSigner.GenerateSign(response, aesKey, envelope.Nonce)
            };
            return JsonResponse(JsonConvert.SerializeObject(responseEnvelope, SerializerSettings));
        }

        /// <summary>依 APIService 建立與 V2.6 欄位相符的合成 response，不向外部系統送出請求。</summary>
        private object BuildResponse(string apiService, JObject request)
        {
            return apiService switch
            {
                "CardBindCreate" => new
                {
                    ShopNo = ReturnedShopNo ?? _profile.Credentials["ShopNo"],
                    BindNo = (string?)request["BindNo"] ?? string.Empty,
                    CardBindURL = CardBindRejectionDescription is null
                        ? "https://sandbox.sinopac.test/card-bind"
                        : string.Empty,
                    Status = CardBindRejectionDescription is null ? "S" : "F",
                    Description = CardBindRejectionDescription ?? string.Empty
                },
                "OrderMaintain" => new SinopacOrderMaintainResponse
                {
                    OrderNo = MaintainScenario == "wrong-order" ? "SYNTHETIC-OTHER" : (string?)request["OrderNo"] ?? string.Empty,
                    ShopNo = _profile.Credentials["ShopNo"],
                    TSNo = MaintainScenario == "missing-transaction" ? string.Empty : "SYNTHETIC-TSNO-001",
                    Command = MaintainScenario == "missing-command" ? string.Empty : (string?)request["Command"] ?? string.Empty,
                    Date = MaintainScenario == "missing-date-rejection" ? string.Empty : "202611260200",
                    Status = MaintainScenario?.EndsWith("-rejection", StringComparison.Ordinal) == true ? "F" : "S",
                    Description = MaintainScenario switch
                    {
                        "known-rejection" or "bad-signature" or "wrong-order" or "missing-date-rejection" => "E0602 synthetic rejection",
                        "known-order-rejection" => "E0300 synthetic rejection",
                        "missing-description" => string.Empty,
                        "unknown-rejection" => "E9999 synthetic rejection",
                        _ => "S0000"
                    }
                },
                "OrderPayQuery" => new
                {
                    ShopNo = ReturnedShopNo ?? _profile.Credentials["ShopNo"],
                    PayToken = SyntheticPayToken,
                    Date = "202611260200",
                    Status = "S",
                    Description = string.Empty,
                    TSResultContent = new
                    {
                        APType = "CardBindOut",
                        TSNo = "SYNTHETIC-TSNO-BIND",
                        OrderNo = "SYNTHETIC-BIND-ORDER",
                        ShopNo = ReturnedShopNo ?? _profile.Credentials["ShopNo"],
                        PayType = "C",
                        Amount = "100",
                        Status = "S",
                        Description = string.Empty,
                        BindNo = ReturnedBindNo ?? SyntheticBindNo,
                        BindToken = SyntheticBindToken,
                        LeftCCNo = "411111",
                        RightCCNo = "1111"
                    }
                },
                "RegularQuery" => BuildRecurringResponse(),
                "OrderCreate" when DirectCreateScenario is not null => new SinopacOrderCreateResponse
                {
                    OrderNo = DirectCreateScenario == "wrong-order" ? "SYNTHETIC-OTHER-ORDER" : (string?)request["OrderNo"] ?? "",
                    ShopNo = DirectCreateScenario == "wrong-shop" ? "SYNTHETIC-OTHER-SHOP" : _profile.Credentials["ShopNo"],
                    TSNo = "SYNTHETIC-TSNO-CREATE",
                    PayType = DirectCreateScenario == "wrong-method" ? "A" : (string?)request["PayType"] ?? "",
                    Amount = ((int?)request["Amount"] ?? 0) + (DirectCreateScenario == "wrong-amount" ? 1 : 0),
                    Status = DirectCreateScenario is "wrong-status" or "documented-rejection" ? "F" : "S",
                    Description = DirectCreateScenario switch
                    {
                        "wrong-code" => "S00000",
                        "documented-rejection" => "E0602 – 收款方式未啟用",
                        _ => "S0000 – 處理成功"
                    }
                },
                "OrderCreate" => new
                {
                    OrderNo = (string?)request["OrderNo"] ?? string.Empty,
                    ShopNo = _profile.Credentials["ShopNo"],
                    TSNo = "SYNTHETIC-TSNO-CREATE",
                    PayType = (string?)request["PayType"] ?? string.Empty,
                    Amount = (int?)request["Amount"] ?? 0,
                    Status = "S",
                    Description = string.Empty,
                    CardParam = new
                    {
                        CardPayURL = "https://sandbox.sinopac.test/payment"
                    }
                },
                _ => throw new InvalidOperationException("Unexpected synthetic APIService.")
            };
        }

        /// <summary>建立合成主單及扣款子單，並可注入缺列、期數缺口或重複 OrderNo 衝突。</summary>
        private object BuildRecurringResponse()
        {
            IEnumerable<int> chargeNumbers = UseTooManyRecurringCharges
                ? Enumerable.Range(1, 1001)
                : UseGappedRecurringPeriods
                    ? new[] { 1, 3 }
                    : Enumerable.Range(1, UseMissingRecurringCharge ? 1 : 2);
            return new
            {
                ShopNo = _profile.Credentials["ShopNo"],
                Date = "202611260200",
                Status = "S",
                Description = "S0000",
                Order = new
                {
                    MasterOrderNo = "SYNTHETIC-REGULAR-MASTER-001",
                    OrderTime = "202611250900",
                    DeductTotalNum = 12,
                    Amount = 120000,
                    ExpectDeductDate = "20261225",
                    FreqNum = 1,
                    FreqType = "M",
                    DeductNum = 2,
                    RegularStatus = "01",
                    StopDeductTime = string.Empty,
                    Remarks = string.Empty,
                    Info = chargeNumbers
                        .Select(number => new
                        {
                            RegularNum = number,
                            OrderNo = number == 2 && UseDuplicateRecurringOrderNo
                                ? "SYNTHETIC-REGULAR-001"
                                : $"SYNTHETIC-REGULAR-{number:000}",
                            DeductTime = number == 1
                                ? "202611250900"
                                : "202612250900",
                            DeductStatus = "00"
                        })
                        .ToArray()
                }
            };
        }

        /// <summary>建立 JSON HTTP response；呼叫端透過 HttpClient 釋放 request 與 response。</summary>
        private static HttpResponseMessage JsonResponse(string content)
        {
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(content, System.Text.Encoding.UTF8, "application/json")
            };
        }
    }
}
