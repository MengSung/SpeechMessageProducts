/*
 * 檔案整體說明
 *
 * 目的與定位：驗證 G4-1 正式核心回呼的兩個入場閘門及有明確幣別的入帳條件。
 * 主要功能與流程：同教會合成帳款與已查驗供應商證據送進正式服務，觀察交易替身的告警、狀態及事件。
 * 失敗與驗證：注入查無原單、金額或幣別不符及幣別缺漏，驗證不入帳、不通知開發票與查詢指引。
 * 使用邊界與維護：假時鐘、租戶及交易由個別測試擁有，沒有真實金流、連線、個資、憑證或排程。
 */
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Billing;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Billing;

/// <summary>保護付款可能已入銀行時的零重扣、零錯誤入帳契約。</summary>
public sealed class BillingCallbackGateTests
{
    /// <summary>已查驗銀行成功但找不到原訂單時，只留追查及告警意圖。</summary>
    [Fact]
    public async Task Callback_PaidButOrderMissing_AlertedAndTraceable()
    {
        var authority = new BillingTestAuthority();
        var service = new ChargeService(authority, authority.Clock);
        var evidence = PaidEvidence("original-order", 100, "TWD");

        Assert.Equal(BillingPaymentStatus.OrderMissing, await service.ApplyCallbackAsync(authority.Scope, evidence));
        var incident = Assert.Single(authority.Alerts);
        Assert.Equal(authority.Scope.TenantId, incident.TenantId);
        Assert.Equal("original-order", incident.OrderNo);
        Assert.Equal(BillingPaymentStatus.OrderMissing, incident.Status);
        Assert.Empty(authority.Payments);
        Assert.Empty(authority.InvoiceEvents);
    }

    /// <summary>已驗付款與本期應收精確比較，任一不符均拒絕入帳，僅保留原單待釐清。</summary>
    [Theory]
    [InlineData(101, "TWD")]
    [InlineData(100, "USD")]
    public async Task Callback_AmountOrCurrencyMismatch_Rejected(int amount, string currency)
    {
        var authority = new BillingTestAuthority();
        authority.AddOrder("original-order", new Money(100, "TWD"));
        var service = new ChargeService(authority, authority.Clock);
        var evidence = PaidEvidence("original-order", amount, currency);

        Assert.Equal(BillingPaymentStatus.RejectedForMismatch, await service.ApplyCallbackAsync(authority.Scope, evidence));
        Assert.Equal("original-order", Assert.Single(authority.Alerts).OrderNo);
        Assert.Empty(authority.Payments);
        Assert.Empty(authority.InvoiceEvents);
    }

    /// <summary>傳統回呼漏傳幣別時必須留在未知，不能按商店與帳款幣別推定 TWD。</summary>
    [Fact]
    public async Task Callback_MissingCurrency_IsUnknownWithoutPosting()
    {
        var authority = new BillingTestAuthority();
        authority.AddOrder("original-order", new Money(100, "TWD"));
        var service = new ChargeService(authority, authority.Clock);

        Assert.Equal(BillingPaymentStatus.Unknown, await service.ApplyCallbackAsync(authority.Scope, PaidEvidence("original-order", 100, null)));
        Assert.Equal(0, authority.IncidentCount);
        Assert.Empty(authority.Attempts);
        Assert.Empty(authority.Payments);
        Assert.Empty(authority.InvoiceEvents);
    }

    /// <summary>只允許原單驗簽、關聯、已知碼與金額同時通過的明確拒絕省略幣別。重播只保留一筆診斷且不排程扣款。</summary>
    [Theory]
    [InlineData(true, true, "R01", 100, null, BillingPaymentStatus.KnownRejected)]
    [InlineData(false, true, "R01", 100, null, BillingPaymentStatus.Unknown)]
    [InlineData(true, false, "R01", 100, null, BillingPaymentStatus.Unknown)]
    [InlineData(true, true, null, 100, null, BillingPaymentStatus.Unknown)]
    [InlineData(true, true, "R01", 101, null, BillingPaymentStatus.Unknown)]
    [InlineData(true, true, "R01", 100, "USD", BillingPaymentStatus.Unknown)]
    public async Task Callback_RejectionRequiresVerifiedOrder(bool signature, bool correlated, string? code,
        int amount, string? currency, BillingPaymentStatus expected)
    {
        var authority = new BillingTestAuthority();
        authority.AddOrder("original-order", new Money(100, "TWD"));
        var service = new ChargeService(authority, authority.Clock);
        var evidence = new BillingProviderEvidence("original-order", BillingProviderOutcome.KnownRejected,
            signature, correlated, amount, currency, "F", code, "合成拒絕");
        Assert.Equal(expected, await service.ApplyCallbackAsync(authority.Scope, evidence));
        Assert.Equal(expected, await service.ApplyCallbackAsync(authority.Scope, evidence));
        if (expected == BillingPaymentStatus.KnownRejected)
            Assert.Equal(1, authority.IncidentCount);
        Assert.Empty(authority.Payments);
        Assert.Empty(authority.InvoiceEvents);
        Assert.Empty(authority.Attempts);
    }

    /// <summary>建立固定合成銀行結果，測試個別將資料欄位置空或替換，便於辨識規則差異。</summary>
    internal static BillingProviderEvidence PaidEvidence(string orderNo, decimal amount, string? currency) =>
        new(orderNo, BillingProviderOutcome.Paid, SignatureVerified: true, CorrelationVerified: true,
            amount, currency, "S", "S0000", "合成已請款");
}
