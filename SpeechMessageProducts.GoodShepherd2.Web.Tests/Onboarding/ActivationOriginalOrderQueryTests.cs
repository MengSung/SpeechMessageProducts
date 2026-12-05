/*
 * 檔案整體說明
 * 目的與定位：驗證 G1-3 查詢轉接只採用 F10 已驗簽且關聯完整的原單狀態。
 * 主要流程：以嚴格替身檢查固定商店、原單號、整元金額、幣別及取消權杖，再投影可能的銀行結果。
 * 使用邊界與維護：每個案例獨佔當次意圖與假 F10，不連線、不建新單、不操作測試環境。
 * 失敗與驗證：注入未驗簽、缺關聯、尚未請款、未知碼及本身無效的意圖，確認安全結果及零多餘查詢。測試等候所有工作，沒有自有連線或需要排空的資源。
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
    /// <summary>只有完整證據加已核對的狀態可確認交易。試用授權與直接付款請款依原啟用方式區分。</summary>
    [Theory]
    [InlineData(true, "1C300", ActivationPaymentMethod.TrialCardBinding, ActivationPaymentStatus.Succeeded)]
    [InlineData(true, "1C300", ActivationPaymentMethod.DirectPayment, ActivationPaymentStatus.Unknown)]
    [InlineData(true, "1C400", ActivationPaymentMethod.DirectPayment, ActivationPaymentStatus.Succeeded)]
    [InlineData(true, "1C351", ActivationPaymentMethod.TrialCardBinding, ActivationPaymentStatus.Cancelled)]
    [InlineData(true, "1C900", ActivationPaymentMethod.DirectPayment, ActivationPaymentStatus.Unknown)]
    [InlineData(true, null, ActivationPaymentMethod.DirectPayment, ActivationPaymentStatus.Unknown)]
    [InlineData(false, "1C400", ActivationPaymentMethod.DirectPayment, ActivationPaymentStatus.Unknown)]
    public async Task OriginalOrder_OnlyUsesVerifiedProviderOutcome(bool verified, string? code, ActivationPaymentMethod method,
        ActivationPaymentStatus status)
    {
        using var cts = new CancellationTokenSource();
        var intent = CreateIntent(method);
        var gateway = new Mock<IPaymentMerchantOrderQueryGateway>(MockBehavior.Strict);
        gateway.Setup(f10 => f10.QueryByMerchantOrderAsync(It.Is<PaymentMerchantOrderQueryRequest>(r =>
                r.ProfileName == "test-onboarding" && r.MerchantOrderNumber == intent.OrderNumber &&
                r.PaymentType == "C" && r.ExpectedAmount.Amount == intent.Amount && r.ExpectedAmount.Currency == "TWD"), cts.Token))
            .ReturnsAsync(new PaymentMerchantOrderQueryResult(verified, code, PaymentError.None));

        var evidence = await new ActivationOriginalOrderQuery(gateway.Object, "test-onboarding").ReadAsync(intent, cts.Token);

        Assert.Equal(status, evidence.Status);
        Assert.Equal(verified, evidence.Authenticated);
        Assert.False(evidence.KnownRejection);
        Assert.Equal(verified ? intent.OrderNumber : null, evidence.OrderNumber);
        Assert.Equal(verified ? code : null, evidence.ProviderStatus);
        Assert.Single(gateway.Invocations);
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
