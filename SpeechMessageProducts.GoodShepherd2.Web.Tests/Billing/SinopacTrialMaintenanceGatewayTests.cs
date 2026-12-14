/*
 * 檔案整體說明
 * 驗證缺幣別不得以報價補值，已請款、取消或外幣回覆與拒絕矛盾時不得轉成失敗。
 *
 * 目的與定位：本檔屬於 GoodShepherd2 Web.Tests/Billing，驗證 G4-2 永豐原訂單維護 gateway 的測試環境隔離、原單讀回與未知結果契約。
 * 主要功能與流程：P／C 維護操作只使用固定 JesusTest profile；付款結果只在同一原商戶單查詢
 * 明示幣別、金額、商店與狀態都通過核對後才發布。未設定或設定不符時，兩個嚴格替身都不得呼叫。
 * 使用邊界與維護：測試使用 MockBehavior.Strict 的 IPaymentGateway 與
 * IPaymentMerchantOrderQueryGateway，並以記憶體組態與假時鐘建立獨立 gateway；不讀 User Secrets、
 * 不連外部網路、不呼叫永豐，也不建立或修改任何資料列。
 * 驗證與清理：Mock 沒有背景工作或連線資源；每個案例核對維護呼叫至多一次、原單查詢只帶
 * claim 的原訂單與預期金額、未驗證查詢不產生證據，以及缺設定／過期租約在銀行 gateway 前拒絕。
 */
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Moq;
using SpeechMessage.Localization;
using SpeechMessage.Payments.Abstractions;
using SpeechMessage.Payments.Configuration;
using SpeechMessage.Payments.Models;
using SpeechMessageProducts.GoodShepherd.Core.Lifecycle;
using SpeechMessageProducts.GoodShepherd2.Web.Billing;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Billing;

/// <summary>驗證原單維護對外呼叫只使用固定沙箱 profile，並且不將未知結果升級成終態。</summary>
public sealed class SinopacTrialMaintenanceGatewayTests
{
    private static readonly Guid OrganizationId = Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916");
    private static readonly Guid PaymentProfileId = Guid.Parse("4a840a53-0f65-4a95-8a1c-98a1b563e605");
    private static readonly Guid TenantId = Guid.Parse("7c6c66aa-1765-4bce-8b30-a1384bc5f8e7");
    private static readonly Guid TrialId = Guid.Parse("a221b65d-77dd-47de-94c3-471572083a2c");
    private static readonly Guid SlotId = Guid.Parse("bc4f59e2-e13d-4ca0-bf6b-6aefccdb10f1");
    private static readonly Guid ChannelId = Guid.Parse("e4ea8b20-fca6-46aa-8a02-586777ef55d7");
    private static readonly Guid ClaimId = Guid.Parse("0979d72a-d1ea-41e3-bdec-936f8b7cef5a");
    private static readonly Guid OperationId = Guid.Parse("083e9074-fb49-41cf-9127-16ece91a2ca1");
    private const string OrderNumber = "GS2TRIAL-SYNTHETIC-0001";
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 2, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// 保護請款 P 的結果判定：即使 OrderMaintain 回成功，也必須查同一商戶原單，且只有完整驗證
    /// 明示 TWD 金額及已請款狀態才建立證據。PaymentStatusResult 的相容 Currency 預設值不參與斷言。
    /// </summary>
    [Fact]
    public async Task SubmitCapture_RequiresVerifiedOriginalOrderAndExplicitCurrency()
    {
        var payments = new Mock<IPaymentGateway>(MockBehavior.Strict);
        var originalOrders = new Mock<IPaymentMerchantOrderQueryGateway>(MockBehavior.Strict);
        using var source = new CancellationTokenSource();
        var cancellationToken = source.Token;
        OrderMaintenanceRequest? maintenance = null;
        PaymentMerchantOrderQueryRequest? query = null;
        payments.Setup(gateway => gateway.CaptureNowAsync(It.IsAny<OrderMaintenanceRequest>(), cancellationToken))
            .Callback<OrderMaintenanceRequest, CancellationToken>((request, _) => maintenance = request)
            .ReturnsAsync(new PaymentStatusResult
            {
                Status = PaymentStatus.Succeeded,
                ProductOrderId = OrderNumber
            });
        originalOrders.Setup(gateway => gateway.QueryByMerchantOrderAsync(
                It.IsAny<PaymentMerchantOrderQueryRequest>(), cancellationToken))
            .Callback<PaymentMerchantOrderQueryRequest, CancellationToken>((request, _) => query = request)
            .ReturnsAsync(new PaymentMerchantOrderQueryResult(true, "1C400", PaymentError.None)
            {
                VerifiedCurrency = "TWD"
            });
        var sut = CreateGateway(payments, originalOrders);

        var evidence = await sut.SubmitAsync(CreateClaim(TrialMaintenanceAction.Capture), cancellationToken);

        Assert.NotNull(evidence);
        Assert.True(evidence.Authenticated);
        Assert.Equal(TrialMaintenanceAction.Capture, evidence.Action);
        Assert.Equal(OrderNumber, evidence.OrderNumber);
        Assert.Equal(100m, evidence.Amount);
        Assert.Equal("TWD", evidence.Currency);
        Assert.Equal(TrialBankState.Captured, evidence.State);
        Assert.Equal(PaymentProfileId, evidence.PaymentProfileId);
        Assert.Equal("JesusTest", maintenance!.ProfileName);
        Assert.Equal(OrderNumber, maintenance.OrderNo);
        Assert.Equal("JesusTest", query!.ProfileName);
        Assert.Equal(OrderNumber, query.MerchantOrderNumber);
        Assert.Equal("C", query.PaymentType);
        Assert.Equal(new Money(100m, "TWD"), query.ExpectedAmount);
        payments.Verify(gateway => gateway.CaptureNowAsync(It.IsAny<OrderMaintenanceRequest>(), cancellationToken), Times.Once);
        originalOrders.Verify(gateway => gateway.QueryByMerchantOrderAsync(It.IsAny<PaymentMerchantOrderQueryRequest>(), cancellationToken), Times.Once);
        payments.VerifyNoOtherCalls();
        originalOrders.VerifyNoOtherCalls();
    }

    /// <summary>缺少已驗原單的明示幣別或關聯時維持 Unknown，不取用付款結果的舊相容 Currency 欄位。</summary>
    [Fact]
    public async Task SubmitCapture_UnverifiedOriginalOrderReturnsNoEvidence()
    {
        var payments = new Mock<IPaymentGateway>(MockBehavior.Strict);
        var originalOrders = new Mock<IPaymentMerchantOrderQueryGateway>(MockBehavior.Strict);
        payments.Setup(gateway => gateway.CaptureNowAsync(It.IsAny<OrderMaintenanceRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaymentStatusResult { Status = PaymentStatus.Succeeded, ProductOrderId = OrderNumber });
        originalOrders.Setup(gateway => gateway.QueryByMerchantOrderAsync(
                It.IsAny<PaymentMerchantOrderQueryRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaymentMerchantOrderQueryResult(false, null,
                new PaymentError { Kind = PaymentErrorKind.SerializationFailure, Code = "OrderQuery:UnverifiedCorrelation" }));
        var sut = CreateGateway(payments, originalOrders);

        var evidence = await sut.SubmitAsync(CreateClaim(TrialMaintenanceAction.Capture), CancellationToken.None);

        Assert.Null(evidence);
        payments.Verify(gateway => gateway.CaptureNowAsync(It.IsAny<OrderMaintenanceRequest>(), It.IsAny<CancellationToken>()), Times.Once);
        originalOrders.Verify(gateway => gateway.QueryByMerchantOrderAsync(It.IsAny<PaymentMerchantOrderQueryRequest>(), It.IsAny<CancellationToken>()), Times.Once);
        payments.VerifyNoOtherCalls();
        originalOrders.VerifyNoOtherCalls();
    }

    /// <summary>已驗原單金額及狀態但缺幣別時，請款仍為未知，不得把候選案的 TWD 設定當成銀行證據。</summary>
    [Fact]
    public async Task SubmitCapture_MissingCurrencyKeepsOutcomeUnknown()
    {
        var payments = new Mock<IPaymentGateway>(MockBehavior.Strict);
        var originalOrders = new Mock<IPaymentMerchantOrderQueryGateway>(MockBehavior.Strict);
        payments.Setup(gateway => gateway.CaptureNowAsync(It.IsAny<OrderMaintenanceRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaymentStatusResult { Status = PaymentStatus.Succeeded, ProductOrderId = OrderNumber });
        originalOrders.Setup(gateway => gateway.QueryByMerchantOrderAsync(
                It.IsAny<PaymentMerchantOrderQueryRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaymentMerchantOrderQueryResult(true, "1C400", PaymentError.None));
        var sut = CreateGateway(payments, originalOrders);

        var evidence = await sut.SubmitAsync(CreateClaim(TrialMaintenanceAction.Capture), CancellationToken.None);

        Assert.NotNull(evidence);
        Assert.Equal(TrialBankState.Unknown, evidence.State);
        payments.Verify(gateway => gateway.CaptureNowAsync(It.IsAny<OrderMaintenanceRequest>(), It.IsAny<CancellationToken>()), Times.Once);
        originalOrders.Verify(gateway => gateway.QueryByMerchantOrderAsync(It.IsAny<PaymentMerchantOrderQueryRequest>(), It.IsAny<CancellationToken>()), Times.Once);
        payments.VerifyNoOtherCalls();
        originalOrders.VerifyNoOtherCalls();
    }

    /// <summary>驗證 C 只送一次，並依同一原單查詢讀回明確取消狀態；替身逾時或未知不會重送 C。</summary>
    [Theory]
    [InlineData("TWD", TrialBankState.Cancelled)]
    [InlineData(null, TrialBankState.Unknown)]
    [InlineData("USD", TrialBankState.Unknown)]
    public async Task SubmitCancel_UsesOneMaintenanceRequestAndReadsOriginalOrder(string? currency, TrialBankState expected)
    {
        var payments = new Mock<IPaymentGateway>(MockBehavior.Strict);
        var originalOrders = new Mock<IPaymentMerchantOrderQueryGateway>(MockBehavior.Strict);
        using var source = new CancellationTokenSource();
        var cancellationToken = source.Token;
        payments.Setup(gateway => gateway.CancelAuthorizationAsync(It.IsAny<OrderMaintenanceRequest>(), cancellationToken))
            .ReturnsAsync(new PaymentStatusResult { Status = PaymentStatus.Unknown, ProductOrderId = OrderNumber });
        originalOrders.Setup(gateway => gateway.QueryByMerchantOrderAsync(
                It.IsAny<PaymentMerchantOrderQueryRequest>(), cancellationToken))
            .ReturnsAsync(new PaymentMerchantOrderQueryResult(true, "1C351", PaymentError.None) { VerifiedCurrency = currency });
        var sut = CreateGateway(payments, originalOrders);

        var evidence = await sut.SubmitAsync(CreateClaim(TrialMaintenanceAction.Cancel), cancellationToken);

        Assert.NotNull(evidence);
        Assert.True(evidence.Authenticated);
        Assert.Equal(TrialMaintenanceAction.Cancel, evidence.Action);
        Assert.Equal(expected, evidence.State);
        Assert.Equal(currency, evidence.Currency);
        Assert.Equal(100m, evidence.Amount);
        payments.Verify(gateway => gateway.CancelAuthorizationAsync(
            It.Is<OrderMaintenanceRequest>(request => request.ProfileName == "JesusTest" && request.OrderNo == OrderNumber),
            cancellationToken), Times.Once);
        originalOrders.Verify(gateway => gateway.QueryByMerchantOrderAsync(
            It.Is<PaymentMerchantOrderQueryRequest>(request => request.MerchantOrderNumber == OrderNumber),
            cancellationToken), Times.Once);
        payments.VerifyNoOtherCalls();
        originalOrders.VerifyNoOtherCalls();
    }

    /// <summary>未知 P 不建立第二次維護操作；同一原單 Verified 的讀回可以恢復其已請款結果。</summary>
    [Fact]
    public async Task SubmitCapture_UnknownMaintenanceRecoversFromSameOriginalOrderWithoutResubmission()
    {
        var payments = new Mock<IPaymentGateway>(MockBehavior.Strict);
        var originalOrders = new Mock<IPaymentMerchantOrderQueryGateway>(MockBehavior.Strict);
        payments.Setup(gateway => gateway.CaptureNowAsync(It.IsAny<OrderMaintenanceRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaymentStatusResult { Status = PaymentStatus.Unknown, ProductOrderId = OrderNumber });
        originalOrders.Setup(gateway => gateway.QueryByMerchantOrderAsync(
                It.IsAny<PaymentMerchantOrderQueryRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaymentMerchantOrderQueryResult(true, "1C400", PaymentError.None)
            {
                VerifiedCurrency = "TWD"
            });
        var sut = CreateGateway(payments, originalOrders);

        var evidence = await sut.SubmitAsync(CreateClaim(TrialMaintenanceAction.Capture), CancellationToken.None);

        Assert.NotNull(evidence);
        Assert.Equal(TrialBankState.Captured, evidence.State);
        payments.Verify(gateway => gateway.CaptureNowAsync(It.IsAny<OrderMaintenanceRequest>(), It.IsAny<CancellationToken>()), Times.Once);
        originalOrders.Verify(gateway => gateway.QueryByMerchantOrderAsync(It.IsAny<PaymentMerchantOrderQueryRequest>(), It.IsAny<CancellationToken>()), Times.Once);
        payments.VerifyNoOtherCalls();
        originalOrders.VerifyNoOtherCalls();
    }

    /// <summary>非 caller 的維護逾時視為未知，只查同一原單；不得把 timeout 當拒絕或再次送出 P。</summary>
    [Fact]
    public async Task SubmitCapture_TransportTimeoutQueriesOriginalWithoutResubmitting()
    {
        var payments = new Mock<IPaymentGateway>(MockBehavior.Strict);
        var originalOrders = new Mock<IPaymentMerchantOrderQueryGateway>(MockBehavior.Strict);
        payments.Setup(gateway => gateway.CaptureNowAsync(It.IsAny<OrderMaintenanceRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TaskCanceledException("synthetic provider timeout"));
        originalOrders.Setup(gateway => gateway.QueryByMerchantOrderAsync(
                It.Is<PaymentMerchantOrderQueryRequest>(request => request.MerchantOrderNumber == OrderNumber),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaymentMerchantOrderQueryResult(true, "1C400", PaymentError.None)
            {
                VerifiedCurrency = "TWD"
            });
        var sut = CreateGateway(payments, originalOrders);

        var evidence = await sut.SubmitAsync(CreateClaim(TrialMaintenanceAction.Capture), CancellationToken.None);

        Assert.NotNull(evidence);
        Assert.Equal(TrialBankState.Captured, evidence.State);
        payments.Verify(gateway => gateway.CaptureNowAsync(It.IsAny<OrderMaintenanceRequest>(), It.IsAny<CancellationToken>()), Times.Once);
        originalOrders.Verify(gateway => gateway.QueryByMerchantOrderAsync(It.IsAny<PaymentMerchantOrderQueryRequest>(), It.IsAny<CancellationToken>()), Times.Once);
        payments.VerifyNoOtherCalls();
        originalOrders.VerifyNoOtherCalls();
    }

    /// <summary>已知拒絕需固定永豐代碼及同原單完整讀回，任意失敗文字或未驗原單不得成為 Rejected。</summary>
    [Theory]
    [InlineData("1C300", null, true)]
    [InlineData("1C300", "USD", false)]
    [InlineData("1C400", null, false)]
    [InlineData("1C351", null, false)]
    public async Task SubmitKnownRejection_RequiresKnownCodeAndVerifiedOriginalOrder(string status, string? currency, bool rejected)
    {
        var payments = new Mock<IPaymentGateway>(MockBehavior.Strict);
        var originalOrders = new Mock<IPaymentMerchantOrderQueryGateway>(MockBehavior.Strict);
        payments.Setup(gateway => gateway.CaptureNowAsync(It.IsAny<OrderMaintenanceRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaymentStatusResult
            {
                Status = PaymentStatus.Failed,
                ProductOrderId = OrderNumber,
                Error = new PaymentError { Kind = PaymentErrorKind.ProviderRejected, Code = "E0602", Message = "E0602" }
            });
        originalOrders.Setup(gateway => gateway.QueryByMerchantOrderAsync(
                It.IsAny<PaymentMerchantOrderQueryRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaymentMerchantOrderQueryResult(true, status, PaymentError.None) { VerifiedCurrency = currency });
        var sut = CreateGateway(payments, originalOrders);

        var evidence = await sut.SubmitAsync(CreateClaim(TrialMaintenanceAction.Capture), CancellationToken.None);

        Assert.NotNull(evidence);
        Assert.True(evidence.Authenticated);
        Assert.Equal(rejected, evidence.KnownRejection);
        Assert.Equal(rejected ? TrialBankState.ExplicitlyRejected : TrialBankState.Unknown, evidence.State);
        Assert.Equal(rejected ? "E0602" : null, evidence.ProviderCode);
        Assert.Equal(currency, evidence.Currency);
        payments.Verify(gateway => gateway.CaptureNowAsync(It.IsAny<OrderMaintenanceRequest>(), It.IsAny<CancellationToken>()), Times.Once);
        originalOrders.Verify(gateway => gateway.QueryByMerchantOrderAsync(It.IsAny<PaymentMerchantOrderQueryRequest>(), It.IsAny<CancellationToken>()), Times.Once);
        payments.VerifyNoOtherCalls();
        originalOrders.VerifyNoOtherCalls();
    }

    /// <summary>沒有公開的 profile ID 對應時 fail closed，P 與原單查詢都不會收到請求。</summary>
    [Fact]
    public async Task MissingProfileIdConfiguration_ReturnsUnknownWithoutBankCalls()
    {
        var payments = new Mock<IPaymentGateway>(MockBehavior.Strict);
        var originalOrders = new Mock<IPaymentMerchantOrderQueryGateway>(MockBehavior.Strict);
        var sut = CreateGateway(payments, originalOrders, includeProfileId: false);

        var submit = await sut.SubmitAsync(CreateClaim(TrialMaintenanceAction.Capture), CancellationToken.None);
        var query = await sut.QueryAsync(CreateClaim(TrialMaintenanceAction.Capture), CancellationToken.None);

        Assert.Null(submit);
        Assert.Null(query);
        payments.VerifyNoOtherCalls();
        originalOrders.VerifyNoOtherCalls();
    }

    /// <summary>拒絕正式環境 profile 與非沙箱 endpoint，即使 profile 名稱仍叫 JesusTest 也不得發出 I/O。</summary>
    [Theory]
    [InlineData("Production", "https://sandbox.sinopac.com/QPay.WebAPI/api")]
    [InlineData("Sandbox", "https://api.sinopac.com/QPay.WebAPI/api")]
    public async Task ProductionProfileOrEndpoint_ReturnsUnknownWithoutBankCalls(string environment, string endpoint)
    {
        var payments = new Mock<IPaymentGateway>(MockBehavior.Strict);
        var originalOrders = new Mock<IPaymentMerchantOrderQueryGateway>(MockBehavior.Strict);
        var sut = CreateGateway(payments, originalOrders, environment: environment, endpoint: endpoint);

        var evidence = await sut.SubmitAsync(CreateClaim(TrialMaintenanceAction.Capture), CancellationToken.None);

        Assert.Null(evidence);
        payments.VerifyNoOtherCalls();
        originalOrders.VerifyNoOtherCalls();
    }

    /// <summary>server profile ID 不符原 claim 時，在任何銀行呼叫前拒絕並保持資料列原樣。</summary>
    [Fact]
    public async Task ClaimWithOtherProfileId_ReturnsUnknownWithoutBankCalls()
    {
        var payments = new Mock<IPaymentGateway>(MockBehavior.Strict);
        var originalOrders = new Mock<IPaymentMerchantOrderQueryGateway>(MockBehavior.Strict);
        var claim = CreateClaim(TrialMaintenanceAction.Capture) with
        {
            Trial = CreateClaim(TrialMaintenanceAction.Capture).Trial with
            {
                PaymentProfileId = Guid.NewGuid()
            }
        };
        var sut = CreateGateway(payments, originalOrders);

        var evidence = await sut.SubmitAsync(claim, CancellationToken.None);

        Assert.Null(evidence);
        payments.VerifyNoOtherCalls();
        originalOrders.VerifyNoOtherCalls();
    }

    /// <summary>Submit 只接受仍在有效 UTC lease 內的首次操作權，過期權杖不得執行 P／C。</summary>
    [Fact]
    public async Task ExpiredSubmitLease_ReturnsUnknownWithoutBankCalls()
    {
        var payments = new Mock<IPaymentGateway>(MockBehavior.Strict);
        var originalOrders = new Mock<IPaymentMerchantOrderQueryGateway>(MockBehavior.Strict);
        var claim = CreateClaim(TrialMaintenanceAction.Capture) with { LeaseExpiresAtUtc = Now };
        var sut = CreateGateway(payments, originalOrders);

        var evidence = await sut.SubmitAsync(claim, CancellationToken.None);

        Assert.Null(evidence);
        payments.VerifyNoOtherCalls();
        originalOrders.VerifyNoOtherCalls();
    }

    /// <summary>已到期持久 claim 的唯讀恢復仍只查原商戶單，不送 P／C；提交 owner 另由權威 Fencing 判定。</summary>
    [Fact]
    public async Task QueryExpiredClaim_UsesOnlyOriginalOrderReadback()
    {
        var payments = new Mock<IPaymentGateway>(MockBehavior.Strict);
        var originalOrders = new Mock<IPaymentMerchantOrderQueryGateway>(MockBehavior.Strict);
        var claim = CreateClaim(TrialMaintenanceAction.Capture) with { LeaseExpiresAtUtc = Now };
        originalOrders.Setup(gateway => gateway.QueryByMerchantOrderAsync(
                It.Is<PaymentMerchantOrderQueryRequest>(request => request.MerchantOrderNumber == OrderNumber),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaymentMerchantOrderQueryResult(true, "1C300", PaymentError.None));
        var sut = CreateGateway(payments, originalOrders);

        var evidence = await sut.QueryAsync(claim, CancellationToken.None);

        Assert.NotNull(evidence);
        Assert.Equal(TrialBankState.Unknown, evidence.State);
        Assert.Equal(OrderNumber, evidence.OrderNumber);
        originalOrders.Verify(gateway => gateway.QueryByMerchantOrderAsync(It.IsAny<PaymentMerchantOrderQueryRequest>(), It.IsAny<CancellationToken>()), Times.Once);
        payments.VerifyNoOtherCalls();
        originalOrders.VerifyNoOtherCalls();
    }

    /// <summary>只要 caller 明確取消就原樣傳遞，不轉成未知、不再查銀行。</summary>
    [Fact]
    public async Task PreCanceledSubmit_ThrowsBeforeBankCalls()
    {
        var payments = new Mock<IPaymentGateway>(MockBehavior.Strict);
        var originalOrders = new Mock<IPaymentMerchantOrderQueryGateway>(MockBehavior.Strict);
        var sut = CreateGateway(payments, originalOrders);
        using var source = new CancellationTokenSource();
        source.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            sut.SubmitAsync(CreateClaim(TrialMaintenanceAction.Capture), source.Token));

        payments.VerifyNoOtherCalls();
        originalOrders.VerifyNoOtherCalls();
    }

    /// <summary>建構固定 JesusTest／Sinopac Sandbox 測試組態；設定缺少 profile ID 時只用於零呼叫案例。</summary>
    private static SinopacTrialMaintenanceGateway CreateGateway(
        Mock<IPaymentGateway> payments,
        Mock<IPaymentMerchantOrderQueryGateway> originalOrders,
        bool includeProfileId = true,
        string environment = "Sandbox",
        string endpoint = "https://sandbox.sinopac.com/QPay.WebAPI/api")
    {
        var values = new Dictionary<string, string?>
        {
            ["Channels:OrganizationId"] = OrganizationId.ToString("D"),
            ["Payment:Profiles:JesusTest:Provider"] = "Sinopac",
            ["Payment:Profiles:JesusTest:Environment"] = environment,
            ["Payment:Profiles:JesusTest:Credentials:ShopNo"] = "synthetic-shop",
            ["Payment:Profiles:JesusTest:Endpoints:ApiBaseUrl"] = endpoint
        };
        if (includeProfileId)
            values["GoodShepherd2:TrialMaintenance:PaymentProfileId"] = PaymentProfileId.ToString("D");
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        return new SinopacTrialMaintenanceGateway(payments.Object, originalOrders.Object, configuration,
            new FixedTimeProvider(Now));
    }

    /// <summary>建立已具完整 server-owned claim 欄位的合成原單，避免以缺欄測試繞過 gateway 前置。</summary>
    private static TrialMaintenanceClaim CreateClaim(TrialMaintenanceAction action)
    {
        var scope = new LifecycleScope(OrganizationId, TenantId);
        var trial = new TrialLifecycleSnapshot(scope, TrialId, SlotId, ChannelId, OrderNumber, 100m, "TWD",
            Now.AddDays(-1), null, "version-1", TrialLifecycleState.MaintenancePending)
        {
            Generation = 1,
            PaymentProfileId = PaymentProfileId
        };
        return new TrialMaintenanceClaim(trial, ClaimId, action)
        {
            OperationId = OperationId,
            Generation = 1,
            Fence = 1,
            LeaseExpiresAtUtc = Now.AddMinutes(5)
        };
    }

    /// <summary>固定 UTC 時鐘由測試案例擁有，不註冊 timer、不啟動背景工作，也不讀主機時間。</summary>
    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
