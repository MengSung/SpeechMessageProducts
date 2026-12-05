/*
 * 檔案整體說明
 * 目的與定位：把 F10 永豐商戶單號唯讀查詢結果轉換成 G1-3 的付款證據。
 * 主要流程：帶入已保存意圖的原單、整元金額和固定幣別，交由 F10 驗證。同筆信用卡交易確認取消或已請款時可回報對應結果；試用綁卡另接受已授權未請款。
 * 使用邊界與維護：固定產品組合傳入核定商店名稱，瀏覽器無法指定查詢範圍。驗證未完成或供應商回覆無法認定時維持未知。
 * 資源與驗證：本類別不持有憑證、請求內容、連線或快取。等待借入的 F10 並傳遞呼叫端取消；合成測試核對來源關聯、原單查詢和有限分類。
 */
using SpeechMessage.Localization;
using SpeechMessage.Payments.Abstractions;
using SpeechMessageProducts.GoodShepherd.Core.Activation;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>查詢已保存的信用卡原單，只把 F10 確認的關聯及銀行狀態交給啟用服務。</summary>
internal sealed class ActivationOriginalOrderQuery(IPaymentMerchantOrderQueryGateway gateway, string profileName)
{
    /// <summary>使用原付款意圖查詢一次。缺證據維持未知，並將真正取消留給原單權威結果判定。</summary>
    internal async Task<ActivationPaymentEvidence> ReadAsync(ActivationIntent intent, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(intent);
        ct.ThrowIfCancellationRequested();
        if (intent.Status != ActivationPaymentStatus.Unknown ||
            intent.Currency != ActivationService.Currency || !ActivationService.IsValidAmount(intent.Amount) ||
            intent.Id == Guid.Empty || intent.TenantId == Guid.Empty ||
            !string.Equals(intent.OrderNumber, intent.Id.ToString("N"), StringComparison.Ordinal) ||
            intent.Method is not (ActivationPaymentMethod.TrialCardBinding or ActivationPaymentMethod.DirectPayment) ||
            string.IsNullOrWhiteSpace(profileName))
            throw new InvalidOperationException("The saved payment intent cannot be queried.");

        var result = await gateway.QueryByMerchantOrderAsync(new PaymentMerchantOrderQueryRequest(
            profileName, intent.OrderNumber, "C", new Money(intent.Amount, intent.Currency)), ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (!result.Verified || result.Error.HasError)
            return new(false, null, null, null, ActivationPaymentStatus.Unknown, false);

        var status = result.ProviderStatus switch
        {
            "1C351" => ActivationPaymentStatus.Cancelled,
            "1C400" => ActivationPaymentStatus.Succeeded,
            "1C300" when intent.Method == ActivationPaymentMethod.TrialCardBinding => ActivationPaymentStatus.Succeeded,
            _ => ActivationPaymentStatus.Unknown
        };
        return new(true, intent.OrderNumber, intent.Amount, intent.Currency, status, false,
            ProviderStatus: result.ProviderStatus);
    }
}
