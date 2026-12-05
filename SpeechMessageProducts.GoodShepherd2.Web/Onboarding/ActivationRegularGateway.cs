/*
 * 檔案整體說明
 * 目的與定位：承接 G1-3 的直接 REGULAR 付款與原單查詢，沿用 F10 的永豐 capability。
 * 主要流程：固定測試商店、回跳與核定排程。由上層原子保留付款意圖後，傳原單、整數 TWD 與正式排程
 * 建立付款頁。受理僅允許交付當次頁面。原單查詢由另一路徑驗簽並驗證幣別、金額與交易關聯。
 * 使用邊界與維護：此類別不從瀏覽器接受商店、排程、回跳或付款額度，不宣稱供應商已入帳。
 * 資源與驗證：只借用 Host 的 F10，傳遞呼叫者取消。無自有連線、快取、重試、背景工作或秘密。合成測試
 * 使用一次性意圖及已核定架構的替身，驗證斷線、缺證據、錯原單及無效排程都不能引發第二次建單。
 */
using System.Globalization;
using SpeechMessage.Localization;
using SpeechMessage.Payments.Abstractions;
using SpeechMessage.Payments.Models;
using SpeechMessageProducts.GoodShepherd.Core.Activation;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>由 Host 以已核定方案注入的定期扣款排程，沒有預設週期以免未授權扣款。</summary>
/// <param name="Count">銀行可接受的總期數。</param>
/// <param name="Period">銀行固定週期代碼 D、W、M 或 Y。</param>
/// <param name="Frequency">每隔幾個指定週期扣款。</param>
internal sealed record ActivationRegularTerms(int Count, string Period, int Frequency)
{
    /// <summary>與 F10 收件契約核對範圍，避免取得保留後仍送無效或未核定的交易。</summary>
    internal bool IsValid => Count is >= 2 and <= 999 && Frequency is >= 1 and <= 99 && Period is "D" or "W" or "M" or "Y";
}

/// <summary>已保留的直接付款使用單一銀行建立操作，試用另有自己的分段提交。原查詢對兩種適用意圖均唯讀。</summary>
internal sealed class ActivationRegularGateway(IPaymentGateway bank, ActivationOriginalOrderQuery originals,
    string profile, Uri returnUri, ActivationRegularTerms? terms) : IActivationPaymentGateway
{
    private static readonly ActivationPaymentEvidence Unknown = new(false, null, null, null, ActivationPaymentStatus.Unknown, false);

    /// <summary>僅當 Host 固定的排程齊備時可保留新直接付款，缺排程仍支援既有原單查詢。</summary>
    internal bool CanCreate => terms is { IsValid: true };

    /// <summary>用固定沙箱部署和已保留之直接付款原單建立 REGULAR。無完整受理或付款頁時保持結果未知。</summary>
    public async Task<ActivationPaymentEvidence> CreateAsync(ActivationIntent intent, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(intent);
        ct.ThrowIfCancellationRequested();
        if (terms is not { IsValid: true } || string.IsNullOrWhiteSpace(profile) ||
            returnUri.AbsoluteUri != ActivationPaymentHosting.ReturnEndpoint ||
            intent.Id == Guid.Empty || intent.TenantId == Guid.Empty || string.IsNullOrWhiteSpace(intent.Version) ||
            intent.OrderNumber != intent.Id.ToString("N") || intent.Method != ActivationPaymentMethod.DirectPayment ||
            intent.TrialStage is not null || intent.Status != ActivationPaymentStatus.Unknown ||
            intent.Currency != ActivationService.Currency || !ActivationService.IsValidAmount(intent.Amount))
            throw new InvalidOperationException("The saved regular payment is invalid.");

        var result = await bank.CreateRecurringAsync(new PaymentCreateRequest
        {
            ProfileName = profile,
            ProviderHint = PaymentProviderKind.Sinopac,
            ProductOrderId = intent.OrderNumber,
            Total = new Money(intent.Amount, intent.Currency),
            Description = "好牧人 2.0 直接付款",
            PaymentMethod = "CreditCard",
            PaymentMethodSubType = "REGULAR",
            Callbacks = new PaymentCallbacks { ReturnUrl = returnUri.AbsoluteUri },
            Metadata = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["DeductTotalNum"] = terms.Count.ToString(CultureInfo.InvariantCulture),
                ["PeriodType"] = terms.Period,
                ["DeductFreq"] = terms.Frequency.ToString(CultureInfo.InvariantCulture)
            }
        }, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        // F10 只在已驗簽、關聯相符的受理回覆發布 Pending。頁面不進持久層，入口另重驗銀行來源。
        if (result.Error.HasError || result.Status != PaymentStatus.Pending || result.MasterOrderNo != intent.OrderNumber ||
            result.PaymentPageUrl.Length > 2048 || !Uri.TryCreate(result.PaymentPageUrl, UriKind.Absolute, out var checkout) ||
            checkout.Scheme != Uri.UriSchemeHttps)
            return Unknown;

        return new ActivationPaymentEvidence(true, intent.OrderNumber, intent.Amount, intent.Currency,
            ActivationPaymentStatus.Pending, false) { CheckoutUrl = checkout };
    }

    /// <summary>即使曾收到建頁網址，後續仍只查相同的已保存原單，銀行缺可驗幣別時不回成功或失敗。</summary>
    public Task<ActivationPaymentEvidence> QueryAsync(ActivationIntent intent, CancellationToken ct) =>
        originals.ReadAsync(intent, ct);
}
