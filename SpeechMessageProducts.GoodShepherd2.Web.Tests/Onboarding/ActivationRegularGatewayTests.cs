/*
 * 檔案整體說明
 * 目的與定位：保護 G1-3 直接 REGULAR 付款的出站契約及原單查回，不連銀行。
 * 主要流程：嚴格 F10 替身檢查唯一原單、信用卡、整數 TWD、伺服器週期及取消權杖。
 * 使用邊界與維護：CX-012 的 JesusTest 排程只載入當次合成 Host 組態。替身不讀 User Secrets、沒有連線或背景 owner，操作完整等待。
 * 失敗與驗證：注入意圖或銀行主單不符、假成功和無效排程；只有相符受理可交付頁，驗簽但缺幣別的第一期也不得入帳。兩期只驗設定與原單查回，不開立或維護真實訂單。
 */
using Microsoft.Extensions.Configuration;
using Moq;
using SpeechMessage.Payments.Abstractions;
using SpeechMessage.Payments.Models;
using SpeechMessageProducts.GoodShepherd.Core.Activation;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>合成銀行斷言產品直接付款沿用已保留之原單及用戶無法更動的部署合約。</summary>
public sealed class ActivationRegularGatewayTests
{
    private const string Profile = "JesusTest";
    private static readonly Uri ReturnUri = new("https://gs2-test.speechmessage.com.tw/api/QPayCard/QPayReturnUrl");

    /// <summary>只有驗證相符的 REGULAR 已受理回覆可提供付款頁，錯主單或銀行假成功均保留未知。</summary>
    [Theory]
    [InlineData(true, PaymentStatus.Pending, true)]
    [InlineData(false, PaymentStatus.Pending, false)]
    [InlineData(true, PaymentStatus.Succeeded, false)]
    public async Task Create_UsesOriginalOrderAndValidatedRecurringTerms(bool sameOrder, PaymentStatus status, bool hasCheckout)
    {
        using var cts = new CancellationTokenSource();
        var original = Intent();
        var bank = new Mock<IPaymentGateway>(MockBehavior.Strict);
        var query = new Mock<IPaymentMerchantOrderQueryGateway>(MockBehavior.Strict);
        bank.Setup(x => x.CreateRecurringAsync(It.Is<PaymentCreateRequest>(r =>
            r.ProfileName == Profile && r.ProviderHint == PaymentProviderKind.Sinopac &&
            r.ProductOrderId == original.OrderNumber && r.Total.Amount == original.Amount &&
            r.Total.Currency == "TWD" && r.PaymentMethod == "CreditCard" && r.PaymentMethodSubType == "REGULAR" &&
            r.Callbacks.ReturnUrl == ReturnUri.AbsoluteUri && r.Metadata["DeductTotalNum"] == "2" &&
            r.Metadata["DeductFreq"] == "1" && r.Metadata["PeriodType"] == "M"), cts.Token))
            .ReturnsAsync(new RecurringResult
            {
                MasterOrderNo = sameOrder ? original.OrderNumber : Guid.NewGuid().ToString("N"), Status = status,
                PaymentPageUrl = "https://sandbox.sinopac.test/pay"
            });
        var subject = new ActivationRegularGateway(bank.Object, new ActivationOriginalOrderQuery(query.Object, Profile),
            Profile, ReturnUri, ReadJesusTestTerms());

        var result = await subject.CreateAsync(original, cts.Token);

        Assert.Equal(hasCheckout ? ActivationPaymentStatus.Pending : ActivationPaymentStatus.Unknown, result.Status);
        Assert.Equal(hasCheckout, result.CheckoutUrl is not null);
        Assert.Equal(hasCheckout, result.Authenticated);
        Assert.False(result.KnownRejection);
        Assert.Single(bank.Invocations);
        query.VerifyNoOtherCalls();
    }

    /// <summary>缺核定排程範圍或原意圖不是已保留的直接付款，須在任何銀行建立動作前拒絕。</summary>
    [Fact]
    public async Task Create_InvalidTermsOrTrialStage_DoNotCallBank()
    {
        var bank = new Mock<IPaymentGateway>(MockBehavior.Strict);
        var query = new Mock<IPaymentMerchantOrderQueryGateway>(MockBehavior.Strict);
        var originalQuery = new ActivationOriginalOrderQuery(query.Object, Profile);
        var noSchedule = new ActivationRegularGateway(bank.Object, originalQuery, Profile, ReturnUri,
            new ActivationRegularTerms(0, "M", 1));
        var staged = new ActivationRegularGateway(bank.Object, originalQuery, Profile, ReturnUri,
            new ActivationRegularTerms(12, "M", 1));
        await Assert.ThrowsAsync<InvalidOperationException>(() => noSchedule.CreateAsync(Intent(), CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => staged.CreateAsync(
            Intent() with { Method = ActivationPaymentMethod.TrialCardBinding }, CancellationToken.None));
        bank.VerifyNoOtherCalls();
        query.VerifyNoOtherCalls();
    }

    /// <summary>即使沙箱報已請款，REGULAR 第一期缺幣別仍須沿用原單且保持未知，建單與後續扣款操作皆零呼叫。</summary>
    [Fact]
    public async Task Query_UnverifiedCurrencyDoesNotCallBankCreate()
    {
        var bank = new Mock<IPaymentGateway>(MockBehavior.Strict);
        var f10 = new Mock<IPaymentMerchantOrderQueryGateway>(MockBehavior.Strict);
        var original = Intent();
        f10.Setup(x => x.QueryByMerchantOrderAsync(It.Is<PaymentMerchantOrderQueryRequest>(r =>
            r.MerchantOrderNumber == original.OrderNumber && r.ProfileName == Profile &&
            r.ExpectedAmount.Amount == original.Amount && r.ExpectedAmount.Currency == original.Currency), CancellationToken.None))
            .ReturnsAsync(new PaymentMerchantOrderQueryResult(false, "1C400",
                new PaymentError { Kind = PaymentErrorKind.SerializationFailure }));
        var subject = new ActivationRegularGateway(bank.Object, new ActivationOriginalOrderQuery(f10.Object, Profile),
            Profile, ReturnUri, ReadJesusTestTerms());
        var evidence = await subject.QueryAsync(original, CancellationToken.None);
        Assert.Equal(ActivationPaymentStatus.Unknown, evidence.Status);
        Assert.False(evidence.Authenticated);
        Assert.False(evidence.KnownRejection);
        Assert.Null(evidence.CheckoutUrl);
        Assert.Single(f10.Invocations);
        bank.VerifyNoOtherCalls();
    }

    /// <summary>缺全部排程可讀取已存在的原單。只填一部分或填入錯範圍，Host 啟動即拒絕。</summary>
    [Fact]
    public void Terms_RejectsPartialScheduleWithoutInventingDefaults()
    {
        using var config = (ConfigurationRoot)new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>()).Build();
        Assert.Null(ActivationPaymentHosting.ReadTerms(config.GetSection("Regular")));
        config["Regular:Count"] = "12";
        Assert.Throws<InvalidOperationException>(() => ActivationPaymentHosting.ReadTerms(config.GetSection("Regular")));
        config["Regular:Frequency"] = "1";
        config["Regular:Period"] = "W";
        Assert.Equal(new ActivationRegularTerms(12, "W", 1),
            ActivationPaymentHosting.ReadTerms(config.GetSection("Regular")));
        config["Regular:Period"] = "invalid";
        Assert.Throws<InvalidOperationException>(() => ActivationPaymentHosting.ReadTerms(config.GetSection("Regular")));
    }

    /// <summary>以服務端測試方案組態載入 CX-012 的最小月期數。組態只在解析期間存活，沒有機密或外部來源。</summary>
    private static ActivationRegularTerms ReadJesusTestTerms()
    {
        const string section = "GoodShepherd2:Onboarding:Activation:Regular";
        using var config = (ConfigurationRoot)new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                [section + ":Count"] = "2",
                [section + ":Period"] = "M",
                [section + ":Frequency"] = "1"
            }).Build();
        return Assert.IsType<ActivationRegularTerms>(ActivationPaymentHosting.ReadTerms(config.GetSection(section)));
    }


    /// <summary>建立合成且含正式原單格式的已保留快照，無使用者資料。</summary>
    private static ActivationIntent Intent()
    {
        var id = Guid.NewGuid();
        return new(id, Guid.NewGuid(), id.ToString("N"), 499m, "TWD",
            ActivationPaymentStatus.Unknown, "2", ActivationPaymentMethod.DirectPayment);
    }
}
