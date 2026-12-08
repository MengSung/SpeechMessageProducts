/*
檔案整體說明
目的與定位：驗證 G2-5 的原課程訂單查詢轉接只使用伺服器已保存的訂單、金額及固定付款 profile。
主要流程：以嚴格 Gateway 替身注入完整已驗原單、已驗但缺幣別、以及無法關聯的查詢結果，呼叫實際轉接器。
信任與隔離：測試不連永豐或 D365，不使用 User Secrets；訂單識別只在單次測試案例記憶體中存活。
資源與清理：Moq 替身由每個測試建立，無連線、timer 或背景工作；所有查詢 Task 均等待完成。
決定性斷言：查詢參數固定為同一原商戶單、信用卡 C、已保存金額 TWD；缺幣別只回未知證據，關聯無法驗證不交付證據，錯格式不呼叫 Gateway。
*/
using Moq;
using SpeechMessage.Payments.Abstractions;
using SpeechMessage.Payments.Models;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Enrollment;
using SpeechMessageProducts.GoodShepherd2.Web.Courses;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Courses;

/// <summary>保護課程付款查詢不得建立新單或由缺幣別結果確認付款。</summary>
public sealed class CourseOriginalPaymentQueryTests
{
    private const string Profile = "JesusTest";

    /// <summary>保護 CX-004 幣別契約：即使原單查詢已驗簽且狀態為已請款，回應型別沒有幣別時仍只能交付未知證據。</summary>
    [Fact]
    public async Task VerifiedOriginalOrderWithoutCurrencyField_RemainsUnknown()
    {
        var gateway = new Mock<IPaymentMerchantOrderQueryGateway>(MockBehavior.Strict);
        var order = Guid.NewGuid().ToString("N");
        gateway.Setup(item => item.QueryByMerchantOrderAsync(
                new PaymentMerchantOrderQueryRequest(Profile, order, "C", new Money(125, "TWD")),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaymentMerchantOrderQueryResult(true, "1C400", PaymentError.None));

        var evidence = await new CourseOriginalPaymentQuery(gateway.Object, Profile)
            .ReadAsync(order, 125, CancellationToken.None);

        Assert.Null(evidence!.Currency);
        Assert.True(evidence.Authenticated);
        Assert.Equal(CoursePaymentOutcome.Unknown, evidence.Outcome);
        Assert.False(evidence.KnownRejection);
        gateway.VerifyAll();
    }

    /// <summary>已驗原單缺幣別時保留供應商狀態及受限診斷，但不補預設幣別或終態。</summary>
    [Fact]
    public async Task VerifiedOriginalOrderWithoutCurrency_RemainsUnknown()
    {
        var gateway = new Mock<IPaymentMerchantOrderQueryGateway>(MockBehavior.Strict);
        var order = Guid.NewGuid().ToString("N");
        gateway.Setup(item => item.QueryByMerchantOrderAsync(
                It.IsAny<PaymentMerchantOrderQueryRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaymentMerchantOrderQueryResult(false, null, new PaymentError
            {
                Kind = PaymentErrorKind.SerializationFailure,
                Code = "OrderQuery:UnverifiedCorrelation",
                Message = "原單回應缺少明示幣別。"
            })
            {
                Diagnostics = new PaymentMerchantOrderDiagnostics("1C400", "Q0000", "原單回應缺少明示幣別。")
            });

        var evidence = await new CourseOriginalPaymentQuery(gateway.Object, Profile)
            .ReadAsync(order, 125, CancellationToken.None);

        Assert.Equal(order, evidence!.OrderNumber);
        Assert.Equal(125, evidence.AmountTwd);
        Assert.Null(evidence.Currency);
        Assert.True(evidence.Authenticated);
        Assert.Equal(CoursePaymentOutcome.Unknown, evidence.Outcome);
        Assert.Equal("1C400", evidence.ProviderStatus);
    }

    /// <summary>失去原單驗證時不產生付款證據；格式錯誤訂單在任何 Gateway 呼叫前拒絕。</summary>
    [Fact]
    public async Task UnverifiedOrMalformedOrder_NeverCreatesEvidence()
    {
        var gateway = new Mock<IPaymentMerchantOrderQueryGateway>(MockBehavior.Strict);
        var validOrder = Guid.NewGuid().ToString("N");
        gateway.Setup(item => item.QueryByMerchantOrderAsync(
                It.IsAny<PaymentMerchantOrderQueryRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaymentMerchantOrderQueryResult(false, null,
                new PaymentError { Kind = PaymentErrorKind.NetworkFailure, Code = "NetworkFailure" }));

        var query = new CourseOriginalPaymentQuery(gateway.Object, Profile);
        Assert.Null(await query.ReadAsync(validOrder, 125, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => query.ReadAsync("caller-order", 125, CancellationToken.None));
        gateway.Verify(item => item.QueryByMerchantOrderAsync(
            It.IsAny<PaymentMerchantOrderQueryRequest>(), It.IsAny<CancellationToken>()), Times.Once);
    }
}
