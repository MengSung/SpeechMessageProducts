/*
 * 檔案整體說明
 * 目的與定位：把 F10 永豐商戶單號唯讀查詢結果轉換成 G1-3 的付款證據。
 * 主要流程：帶入已保存的原單、整元金額及幣別，交由 F10 驗證原單關聯。§8.4 沒有幣別欄位，因此查詢狀態 1C400 仍為未知，不能由本地 TWD 報價升級為成功；取消狀態可作為無付款終態。試用只在 CX-002 原訂單提交已保留時查單。匿名回跳仍須依原單關聯及有明示幣別的證據分類，逾時與幣別缺席保留未知。
 * 使用邊界與維護：固定產品組合傳入核定商店名稱，瀏覽器無法指定查詢範圍。驗證未完成或供應商回覆無法認定時維持未知。
 * 信用卡回跳先核對簽章查詢的原商戶單；即使 §8.5 沒有幣別而無 PaidAmount，仍只查同一伺服器原單。
 * §8.4 目前也沒有幣別欄，故不能交付成功付款證據，必須保持 Unknown。
 * 資源與驗證：本類別不持有憑證、請求內容、連線或快取。等待借入的 F10 並傳遞呼叫端取消；合成測試核對來源關聯、原單查詢和有限分類。
 */
using SpeechMessage.Localization;
using SpeechMessage.Payments.Abstractions;
using SpeechMessage.Payments.Models;
using SpeechMessageProducts.GoodShepherd.Core.Activation;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>查詢已保存的信用卡原單，只把 F10 確認的關聯及銀行狀態交給啟用服務。</summary>
internal sealed class ActivationOriginalOrderQuery(IPaymentMerchantOrderQueryGateway gateway, string profileName)
{
    /// <summary>
    /// 核對固定商店已驗簽的信用卡回跳查詢結果。金額或交易身分不符直接拒絕。
    /// §8.5 沒有 PaidAmount 時仍只沿相同原單查詢；只有原單查詢明示幣別、原額與已請款狀態相符才交付款證據。
    /// </summary>
    internal async Task<(bool Accepted, ActivationIntent? Intent, ActivationPaymentEvidence? Payment)> ValidateReturnAsync(
        IActivationIntentStore store, PaymentStatusResult bankStatus, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string order = bankStatus.ProductOrderId;
        if (bankStatus.Error.HasError || !Guid.TryParseExact(order, "N", out Guid orderId) ||
            orderId == Guid.Empty || order != orderId.ToString("N"))
            return (false, null, null);
        if (bankStatus.Status != PaymentStatus.Succeeded)
            return (true, null, null);

        var intent = await store.FindByOrderAsync(order, ct).ConfigureAwait(false);
        if (intent is null || intent.Id != orderId || intent.TenantId == Guid.Empty || intent.OrderNumber != order ||
            bankStatus.PaidAmount is { } reported &&
                (intent.Amount != reported.Amount || !string.Equals(intent.Currency, reported.Currency, StringComparison.Ordinal)))
            return (false, null, null);
        if (intent.Status is not (ActivationPaymentStatus.Unknown or ActivationPaymentStatus.Succeeded))
            return (true, null, null);

        // §8.5 投影的 Money.Currency 可能是預設值；不用該欄補幣別。
        var (evidence, invalidSignature) = await VerifyOriginalOrderAsync(intent, ct).ConfigureAwait(false);
        if (invalidSignature)
            return (false, null, null);
        return evidence.Status == ActivationPaymentStatus.Succeeded && evidence.Authenticated
            ? (true, intent, evidence with { IsOriginalOrderQuery = true })
            : (true, null, null);
    }

    /// <summary>只查原商戶訂單。試用需有已保留提交的權威階段，資料未齊或關聯證據不足時維持未知。</summary>
    internal async Task<ActivationPaymentEvidence> ReadAsync(ActivationIntent intent, CancellationToken ct) =>
        (await VerifyOriginalOrderAsync(intent, ct).ConfigureAwait(false)).Evidence;

    /// <summary>
    /// 原單查詢的驗簽錯誤維持付款未知，但另交付拒絕訊號給匿名回跳。
    /// 簽章有效而缺幣別及查詢逾時仍維持未知。只有已驗原單且欠幣別時保留 F10 的安全診斷，匿名回跳仍不取得付款證據。
    /// </summary>
    private async Task<(ActivationPaymentEvidence Evidence, bool InvalidSignature)> VerifyOriginalOrderAsync(
        ActivationIntent intent, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(intent);
        ct.ThrowIfCancellationRequested();
        if (intent.Status is not (ActivationPaymentStatus.Unknown or ActivationPaymentStatus.Succeeded) ||
            intent.Currency != ActivationService.Currency || !ActivationService.IsValidAmount(intent.Amount) ||
            intent.Id == Guid.Empty || intent.TenantId == Guid.Empty ||
            !string.Equals(intent.OrderNumber, intent.Id.ToString("N"), StringComparison.Ordinal) ||
            intent.Method is not (ActivationPaymentMethod.TrialCardBinding or ActivationPaymentMethod.DirectPayment) ||
            string.IsNullOrWhiteSpace(profileName))
            throw new InvalidOperationException("The saved payment intent cannot be queried.");

        if (intent.Method == ActivationPaymentMethod.TrialCardBinding && intent.TrialStage != TrialSubmissionStage.OrderReserved)
            return (new(false, null, null, null, ActivationPaymentStatus.Unknown, false), false);

        var result = await gateway.QueryByMerchantOrderAsync(new PaymentMerchantOrderQueryRequest(
            profileName, intent.OrderNumber, "C", new Money(intent.Amount, intent.Currency)), ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (!result.Verified && result.Error is { Kind: PaymentErrorKind.SerializationFailure, Code: "OrderQuery:UnverifiedCorrelation" } &&
            result.Diagnostics is { } diagnostics)
        {
            // 權威簽章及原單已驗，僅幣別缺證。保留診斷，Currency 留空使所有付款終態守門均拒絕。
            return (new(true, intent.OrderNumber, intent.Amount, null, ActivationPaymentStatus.Unknown, false,
                diagnostics.ProviderStatus, diagnostics.ProviderCode, diagnostics.ProviderMessage), false);
        }
        if (!result.Verified || result.Error.HasError)
            return (new(false, null, null, null, ActivationPaymentStatus.Unknown, false),
                result.Error.Kind == PaymentErrorKind.SignatureInvalid);

        var status = result.ProviderStatus switch
        {
            "1C351" => ActivationPaymentStatus.Cancelled,
            "1C400" when string.Equals(result.VerifiedCurrency, intent.Currency, StringComparison.Ordinal) =>
                ActivationPaymentStatus.Succeeded,
            _ => ActivationPaymentStatus.Unknown
        };
        return (new(true, intent.OrderNumber, intent.Amount, result.VerifiedCurrency, status, false,
            ProviderStatus: result.ProviderStatus), false);
    }
}
