/*
 * 檔案整體說明
 * 目的與定位：驗證 G1-3 查詢轉接只採用 F10 已驗簽且關聯完整的原單狀態。
 * 主要流程：以嚴格替身檢查固定商店、原單號、整元金額、幣別及取消權杖，再投影可能的銀行結果。
 * 使用邊界與維護：每個案例獨佔當次意圖與假 F10，不連線、不建新單、不操作測試環境。
 * 失敗與驗證：注入第二次銀行查詢驗簽失敗、缺幣別與逾時並區分拒絕或未知，另驗未驗簽、缺關聯、尚未請款、未知碼及本身無效的意圖，確認安全結果及零多餘查詢。另將真實產品查單轉接接到付款服務，遇銀行缺幣別時驗證受權查詢只保存同單診斷，改選方案及手動查單皆保留原單、零建立、零啟用交付。測試等候所有工作，沒有自有連線或需要排空的資源。
 */
using Moq;
using SpeechMessage.Payments.Abstractions;
using SpeechMessage.Payments.Models;
using SpeechMessageProducts.GoodShepherd.Core.Activation;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>保護產品查原單與 F10 驗證的邊界，確認待處理或不明結果不會被當成明確拒絕。</summary>
public sealed class ActivationOriginalOrderQueryTests
{
    /// <summary>直接付款及已保留提交的試用只有完整證據及相符狀態才可確認交易。尚未請款與未核驗幣別仍未知。</summary>
    [Theory]
    [InlineData(true, "1C300", ActivationPaymentMethod.DirectPayment, ActivationPaymentStatus.Unknown)]
    [InlineData(true, "1C400", ActivationPaymentMethod.DirectPayment, ActivationPaymentStatus.Succeeded)]
    [InlineData(true, "1C351", ActivationPaymentMethod.DirectPayment, ActivationPaymentStatus.Cancelled)]
    [InlineData(true, "1C900", ActivationPaymentMethod.DirectPayment, ActivationPaymentStatus.Unknown)]
    [InlineData(true, null, ActivationPaymentMethod.DirectPayment, ActivationPaymentStatus.Unknown)]
    [InlineData(false, "1C400", ActivationPaymentMethod.DirectPayment, ActivationPaymentStatus.Unknown)]
    [InlineData(true, "1C300", ActivationPaymentMethod.TrialCardBinding, ActivationPaymentStatus.Unknown)]
    [InlineData(true, "1C400", ActivationPaymentMethod.TrialCardBinding, ActivationPaymentStatus.Succeeded)]
    [InlineData(false, "1C400", ActivationPaymentMethod.TrialCardBinding, ActivationPaymentStatus.Unknown)]
    public async Task OriginalOrder_OnlyUsesVerifiedProviderOutcome(bool verified, string? code, ActivationPaymentMethod method,
        ActivationPaymentStatus status)
    {
        using var cts = new CancellationTokenSource();
        var intent = CreateIntent(method) with { TrialStage = method == ActivationPaymentMethod.TrialCardBinding ? TrialSubmissionStage.OrderReserved : null };
        var gateway = new Mock<IPaymentMerchantOrderQueryGateway>(MockBehavior.Strict);
        gateway.Setup(f10 => f10.QueryByMerchantOrderAsync(It.Is<PaymentMerchantOrderQueryRequest>(r =>
                r.ProfileName == "test-onboarding" && r.MerchantOrderNumber == intent.OrderNumber &&
                r.PaymentType == "C" && r.ExpectedAmount.Amount == intent.Amount && r.ExpectedAmount.Currency == "TWD"), cts.Token))
            .ReturnsAsync(new PaymentMerchantOrderQueryResult(verified, code, PaymentError.None)
            {
                VerifiedCurrency = verified && code == "1C400" ? "TWD" : null
            });

        var evidence = await new ActivationOriginalOrderQuery(gateway.Object, "test-onboarding").ReadAsync(intent, cts.Token);

        Assert.Equal(status, evidence.Status);
        Assert.Equal(verified, evidence.Authenticated);
        Assert.False(evidence.KnownRejection);
        Assert.Equal(verified ? intent.OrderNumber : null, evidence.OrderNumber);
        Assert.Equal(verified ? code : null, evidence.ProviderStatus);
        Assert.Single(gateway.Invocations);
    }

    /// <summary>模擬 §8.4 僅回原單關聯與狀態、沒有幣別欄位；已請款碼不得以本地 TWD 報價冒充幣別證據。</summary>
    [Fact]
    public async Task OriginalOrder_SandboxSuccessWithoutCurrency_RemainsUnknown()
    {
        var intent = CreateIntent(ActivationPaymentMethod.DirectPayment);
        var gateway = new Mock<IPaymentMerchantOrderQueryGateway>(MockBehavior.Strict);
        gateway.Setup(f10 => f10.QueryByMerchantOrderAsync(It.IsAny<PaymentMerchantOrderQueryRequest>(), CancellationToken.None))
            .ReturnsAsync(new PaymentMerchantOrderQueryResult(true, "1C400", PaymentError.None));

        var evidence = await new ActivationOriginalOrderQuery(gateway.Object, "test-onboarding")
            .ReadAsync(intent, CancellationToken.None);

        Assert.Equal(ActivationPaymentStatus.Unknown, evidence.Status);
        Assert.True(evidence.Authenticated);
        Assert.Equal(intent.OrderNumber, evidence.OrderNumber);
        Assert.Null(evidence.Currency);
        Assert.Equal("1C400", evidence.ProviderStatus);
        Assert.Single(gateway.Invocations);
    }

    /// <summary>即使查詢回傳其他已驗幣別，也不得將它當成原單要求的 TWD 付款成功。</summary>
    [Fact]
    public async Task OriginalOrder_SandboxSuccessWithMismatchedCurrency_RemainsUnknown()
    {
        var intent = CreateIntent(ActivationPaymentMethod.DirectPayment);
        var gateway = new Mock<IPaymentMerchantOrderQueryGateway>(MockBehavior.Strict);
        gateway.Setup(f10 => f10.QueryByMerchantOrderAsync(It.IsAny<PaymentMerchantOrderQueryRequest>(), CancellationToken.None))
            .ReturnsAsync(new PaymentMerchantOrderQueryResult(true, "1C400", PaymentError.None)
            {
                VerifiedCurrency = "USD"
            });

        var evidence = await new ActivationOriginalOrderQuery(gateway.Object, "test-onboarding")
            .ReadAsync(intent, CancellationToken.None);

        Assert.Equal(ActivationPaymentStatus.Unknown, evidence.Status);
        Assert.Equal("USD", evidence.Currency);
        Assert.Equal("1C400", evidence.ProviderStatus);
        Assert.Single(gateway.Invocations);
    }

    /// <summary>模擬已驗證原單的取消狀態；取消不表示已付款，且分類不需要把本地幣別當銀行回覆。</summary>
    [Fact]
    public async Task OriginalOrder_SandboxCancelWithoutCurrency_RemainsCancelled()
    {
        var intent = CreateIntent(ActivationPaymentMethod.DirectPayment);
        var gateway = new Mock<IPaymentMerchantOrderQueryGateway>(MockBehavior.Strict);
        gateway.Setup(f10 => f10.QueryByMerchantOrderAsync(It.IsAny<PaymentMerchantOrderQueryRequest>(), CancellationToken.None))
            .ReturnsAsync(new PaymentMerchantOrderQueryResult(true, "1C351", PaymentError.None));

        var evidence = await new ActivationOriginalOrderQuery(gateway.Object, "test-onboarding")
            .ReadAsync(intent, CancellationToken.None);

        Assert.Equal(ActivationPaymentStatus.Cancelled, evidence.Status);
        Assert.True(evidence.Authenticated);
        Assert.Equal(intent.OrderNumber, evidence.OrderNumber);
        Assert.Null(evidence.Currency);
        Assert.Single(gateway.Invocations);
    }

    /// <summary>CX-002 未有原訂單提交保留時，維持未知、零原訂單查詢。已確認綁卡仍不能證明訂單已提交。</summary>
    [Theory]
    [InlineData(null)]
    [InlineData(TrialSubmissionStage.NotSubmitted)]
    [InlineData(TrialSubmissionStage.BindingReserved)]
    [InlineData(TrialSubmissionStage.BindingConfirmed)]
    public async Task OriginalOrder_TrialWithoutOrderReservationRemainsUnknown(TrialSubmissionStage? stage)
    {
        var intent = CreateIntent(ActivationPaymentMethod.TrialCardBinding) with { TrialStage = stage };
        var gateway = new Mock<IPaymentMerchantOrderQueryGateway>(MockBehavior.Strict);
        var evidence = await new ActivationOriginalOrderQuery(gateway.Object, "test-onboarding")
            .ReadAsync(intent, CancellationToken.None);

        Assert.Equal(ActivationPaymentStatus.Unknown, evidence.Status);
        Assert.False(evidence.Authenticated);
        Assert.Null(evidence.OrderNumber);
        Assert.Empty(gateway.Invocations);
    }

    /// <summary>相符狀態若同時帶有查證故障，不能交付已驗付款或可寫入的銀行狀態。</summary>
    [Fact]
    public async Task OriginalOrder_QueryErrorKeepsOutcomeUnknown()
    {
        var intent = CreateIntent(ActivationPaymentMethod.DirectPayment);
        var gateway = new Mock<IPaymentMerchantOrderQueryGateway>(MockBehavior.Strict);
        gateway.Setup(f10 => f10.QueryByMerchantOrderAsync(It.IsAny<PaymentMerchantOrderQueryRequest>(), CancellationToken.None))
            .ReturnsAsync(new PaymentMerchantOrderQueryResult(true, "1C400",
                new PaymentError { Kind = PaymentErrorKind.SignatureInvalid }));

        var evidence = await new ActivationOriginalOrderQuery(gateway.Object, "test-onboarding")
            .ReadAsync(intent, CancellationToken.None);

        Assert.Equal(ActivationPaymentStatus.Unknown, evidence.Status);
        Assert.False(evidence.Authenticated);
        Assert.False(evidence.KnownRejection);
        Assert.Null(evidence.OrderNumber);
        Assert.Null(evidence.ProviderStatus);
        Assert.Single(gateway.Invocations);
    }

    /// <summary>
    /// 模擬銀行回覆缺明示幣別，使 F10 查證失敗。改選不同方案後再手動查詢，
    /// 兩次依原意圖留存查詢嘗試，沒有重新建單、改寫付款方式或交付成功意圖。
    /// </summary>
    [Fact]
    public async Task OriginalOrder_UnverifiedCurrencyCannotRestartOrConfirmPayment()
    {
        var original = CreateIntent(ActivationPaymentMethod.DirectPayment);
        var afterRetry = original with { Version = "8" };
        var afterCheck = afterRetry with { Version = "9" };
        using var cts = new CancellationTokenSource();
        var ct = cts.Token;
        var f10 = new Mock<IPaymentMerchantOrderQueryGateway>(MockBehavior.Strict);
        var request = new PaymentMerchantOrderQueryRequest("test-onboarding", original.OrderNumber, "C",
            new SpeechMessage.Localization.Money(original.Amount, original.Currency));
        f10.Setup(gateway => gateway.QueryByMerchantOrderAsync(request, ct)).ReturnsAsync(
            new PaymentMerchantOrderQueryResult(false, null, new PaymentError
            {
                Kind = PaymentErrorKind.SerializationFailure,
                Code = "OrderQuery:UnverifiedCorrelation"
            })
            {
                Diagnostics = new PaymentMerchantOrderDiagnostics("1C400", "S", "原訂單查詢完成")
            });
        var query = new ActivationOriginalOrderQuery(f10.Object, "test-onboarding");
        var paymentGateway = new Mock<IActivationPaymentGateway>(MockBehavior.Strict);
        paymentGateway.Setup(gateway => gateway.QueryAsync(original, ct)).Returns(() => query.ReadAsync(original, ct));
        paymentGateway.Setup(gateway => gateway.QueryAsync(afterRetry, ct)).Returns(() => query.ReadAsync(afterRetry, ct));
        var store = new Mock<IActivationIntentStore>(MockBehavior.Strict);
        store.Setup(item => item.GetOrCreateAsync(original.TenantId, 20m, "TWD", ActivationPaymentMethod.TrialCardBinding, ct))
            .ReturnsAsync(original);
        store.Setup(item => item.FindByTenantAsync(original.TenantId, ct)).ReturnsAsync(afterRetry);
        var unknownQuery = new ActivationPaymentEvidence(true, original.OrderNumber, original.Amount, null,
            ActivationPaymentStatus.Unknown, false, "1C400", "S", "原訂單查詢完成")
        {
            IsOriginalOrderQuery = true
        };
        store.Setup(item => item.TryRecordAsync(original, ActivationPaymentStatus.Unknown, unknownQuery, ct))
            .ReturnsAsync(afterRetry);
        store.Setup(item => item.TryRecordAsync(afterRetry, ActivationPaymentStatus.Unknown, unknownQuery, ct))
            .ReturnsAsync(afterCheck);
        var service = new ActivationService(store.Object, paymentGateway.Object);

        var retry = await service.ProcessAndReadConfirmationAsync(original.TenantId, 20m, "TWD",
            ActivationPaymentMethod.TrialCardBinding, ct);
        var check = await service.CheckExistingAsync(original.TenantId, ct);

        var unresolved = new ActivationPaymentResolution(ActivationPaymentStatus.Unknown);
        Assert.Equal(unresolved, retry);
        Assert.Equal(unresolved, check);
        paymentGateway.Verify(gateway => gateway.CreateAsync(It.IsAny<ActivationIntent>(), It.IsAny<CancellationToken>()),
            Times.Never);
        f10.Verify(gateway => gateway.QueryByMerchantOrderAsync(request, ct), Times.Exactly(2));
        store.Verify(item => item.TryRecordAsync(original, ActivationPaymentStatus.Unknown, unknownQuery, ct), Times.Once);
        store.Verify(item => item.TryRecordAsync(afterRetry, ActivationPaymentStatus.Unknown, unknownQuery, ct), Times.Once);
    }

    /// <summary>信用卡回跳須比對原單並用權威查詢另驗幣別，缺證據可保持未知，錯金額則不再查銀行。</summary>
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    public async Task CardReturn_OnlyFullOriginalEvidenceCanBeApplied(bool correctAmount, bool verifiedCurrency, bool shouldApply)
    {
        var original = CreateIntent(ActivationPaymentMethod.DirectPayment);
        var f10 = new Mock<IPaymentMerchantOrderQueryGateway>(MockBehavior.Strict);
        var store = new Mock<IActivationIntentStore>(MockBehavior.Strict);
        store.Setup(s => s.FindByOrderAsync(original.OrderNumber, CancellationToken.None)).ReturnsAsync(original);
        if (correctAmount)
            f10.Setup(q => q.QueryByMerchantOrderAsync(It.Is<PaymentMerchantOrderQueryRequest>(r =>
                    r.ProfileName == "test-onboarding" && r.MerchantOrderNumber == original.OrderNumber &&
                    r.ExpectedAmount.Amount == original.Amount && r.ExpectedAmount.Currency == "TWD"),
                CancellationToken.None)).ReturnsAsync(new PaymentMerchantOrderQueryResult(verifiedCurrency,
                verifiedCurrency ? "1C400" : null, verifiedCurrency ? PaymentError.None :
                    new PaymentError { Kind = PaymentErrorKind.SerializationFailure, Code = "OrderQuery:UnverifiedCorrelation" })
            {
                VerifiedCurrency = verifiedCurrency ? "TWD" : null,
                Diagnostics = verifiedCurrency ? null : new PaymentMerchantOrderDiagnostics("1C400", "S", "原訂單查詢完成")
            });

        var returnStatus = new PaymentStatusResult
        {
            Status = PaymentStatus.Succeeded, ProductOrderId = original.OrderNumber,
            PaidAmount = new SpeechMessage.Localization.Money(correctAmount ? original.Amount : original.Amount + 1, "TWD")
        };
        var query = new ActivationOriginalOrderQuery(f10.Object, "test-onboarding");
        var checkedOrder = await query.ValidateReturnAsync(store.Object, returnStatus, CancellationToken.None);
        Assert.Equal(correctAmount, checkedOrder.Accepted);
        Assert.Equal(shouldApply, checkedOrder.Payment is not null);
        Assert.Equal(shouldApply ? original : null, checkedOrder.Intent);
        if (shouldApply)
            Assert.Equal(ActivationPaymentStatus.Succeeded, checkedOrder.Payment!.Status);
        Assert.Equal(correctAmount ? 1 : 0, f10.Invocations.Count);
        Assert.Single(store.Invocations);
    }

    /// <summary>§8.5 已驗簽成功但無幣別時仍查同一伺服器原單；§8.4 無幣別證據不得產生入帳資料。</summary>
    [Fact]
    public async Task CardReturn_SandboxSuccessWithoutCurrencyQueriesOriginalAndRemainsUnknown()
    {
        var original = CreateIntent(ActivationPaymentMethod.DirectPayment);
        var store = new Mock<IActivationIntentStore>(MockBehavior.Strict);
        store.Setup(item => item.FindByOrderAsync(original.OrderNumber, CancellationToken.None)).ReturnsAsync(original);
        var gateway = new Mock<IPaymentMerchantOrderQueryGateway>(MockBehavior.Strict);
        gateway.Setup(item => item.QueryByMerchantOrderAsync(It.Is<PaymentMerchantOrderQueryRequest>(request =>
                request.MerchantOrderNumber == original.OrderNumber && request.ExpectedAmount.Amount == original.Amount &&
                request.ExpectedAmount.Currency == original.Currency), CancellationToken.None))
            .ReturnsAsync(new PaymentMerchantOrderQueryResult(true, "1C400", PaymentError.None));

        var result = await new ActivationOriginalOrderQuery(gateway.Object, "test-onboarding")
            .ValidateReturnAsync(store.Object, new PaymentStatusResult
            {
                Status = PaymentStatus.Succeeded,
                ProductOrderId = original.OrderNumber,
                PaidAmount = null
            }, CancellationToken.None);

        Assert.True(result.Accepted);
        Assert.Null(result.Intent);
        Assert.Null(result.Payment);
        store.Verify(item => item.FindByOrderAsync(original.OrderNumber, CancellationToken.None), Times.Once);
        gateway.Verify(item => item.QueryByMerchantOrderAsync(It.IsAny<PaymentMerchantOrderQueryRequest>(),
            CancellationToken.None), Times.Once);
    }

    /// <summary>
    /// §8.5 已通過後，模擬 §8.4 驗簽失敗、缺幣別或逾時。
    /// 只有驗簽失敗要求回跳拒絕，三案均不交付付款或呼叫任何 writer。
    /// </summary>
    [Theory]
    [InlineData(PaymentErrorKind.SignatureInvalid, false)]
    [InlineData(PaymentErrorKind.SerializationFailure, true)]
    [InlineData(PaymentErrorKind.NetworkFailure, true)]
    public async Task CardReturn_OriginalQuerySignatureFailureRejectsWithoutPayment(PaymentErrorKind error, bool accepted)
    {
        var original = CreateIntent(ActivationPaymentMethod.DirectPayment);
        var gateway = new Mock<IPaymentMerchantOrderQueryGateway>(MockBehavior.Strict);
        gateway.Setup(f10 => f10.QueryByMerchantOrderAsync(It.IsAny<PaymentMerchantOrderQueryRequest>(), CancellationToken.None))
            .ReturnsAsync(new PaymentMerchantOrderQueryResult(false, null, new PaymentError { Kind = error }));
        var store = new Mock<IActivationIntentStore>(MockBehavior.Strict);
        store.Setup(item => item.FindByOrderAsync(original.OrderNumber, CancellationToken.None)).ReturnsAsync(original);
        var bankStatus = new PaymentStatusResult
        {
            Status = PaymentStatus.Succeeded,
            ProductOrderId = original.OrderNumber,
            PaidAmount = new SpeechMessage.Localization.Money(original.Amount, "TWD")
        };
        var query = new ActivationOriginalOrderQuery(gateway.Object, "test-onboarding");

        var result = await query.ValidateReturnAsync(store.Object, bankStatus, CancellationToken.None);

        Assert.Equal(accepted, result.Accepted);
        Assert.Null(result.Intent);
        Assert.Null(result.Payment);
        store.Verify(item => item.FindByOrderAsync(original.OrderNumber, CancellationToken.None), Times.Once);
        store.VerifyNoOtherCalls();
        Assert.Single(gateway.Invocations);
    }

    /// <summary>意圖識別或金額失效時拒絕傳輸，既有的呼叫端取消也不出網。</summary>
    [Fact]
    public async Task OriginalOrder_InvalidScopeAndCancellationNeverReachF10()
    {
        using var cts = new CancellationTokenSource();
        var intent = CreateIntent(ActivationPaymentMethod.DirectPayment);
        var gateway = new Mock<IPaymentMerchantOrderQueryGateway>(MockBehavior.Strict);
        var query = new ActivationOriginalOrderQuery(gateway.Object, "test-onboarding");

        await Assert.ThrowsAsync<InvalidOperationException>(() => query.ReadAsync(intent with { Amount = 1.01m }, cts.Token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => query.ReadAsync(intent with { OrderNumber = Guid.NewGuid().ToString("N") }, cts.Token));
        cts.Cancel();
        var cancelled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => query.ReadAsync(intent, cts.Token));
        Assert.Equal(cts.Token, cancelled.CancellationToken);
        gateway.VerifyNoOtherCalls();
    }

    /// <summary>產生不接觸遠端且符合資料層格式的合成原單。</summary>
    private static ActivationIntent CreateIntent(ActivationPaymentMethod method)
    {
        Guid id = Guid.NewGuid();
        return new ActivationIntent(id, Guid.NewGuid(), id.ToString("N"), 1m, "TWD", ActivationPaymentStatus.Unknown, "7", method);
    }
}
