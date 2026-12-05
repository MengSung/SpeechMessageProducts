/*
 * 檔案整體說明
 * 目的與定位：將 G1-3 付款意圖接上 F10 共用訂單查找與付款後流程，不自行解析 HTTP 或驗簽。
 * 主要流程：唯讀查找固定產品的伺服器訂單，核對金額與幣別，交付單次查找快照。付款後重驗原意圖，才交回呼處理器確認及啟用。
 * 信任與隔離：付款設定名稱由 Host 提供，回呼資料只接收 F10 已驗證的查單結果。產品快照不持有供應商憑證、HTTP 本文、連線或可變租戶狀態。已確認付款仍重送啟用流程，以處理付款確認後中斷。
 * 資源與驗證：所有資料限當次請求，依序等候查詢及寫回，由各依賴管理租約與取消。本檔無快取、背景工作或額外連線。合成測試核對查找後換教會不得寫入、付款確認重送及名額讀回。
 */
using System.Collections.ObjectModel;
using SpeechMessage.Payments.Models;
using SpeechMessage.Payments.Workflows;
using SpeechMessage.Payments.Workflows.Callbacks;
using SpeechMessageProducts.GoodShepherd.Core.Activation;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>固定好牧人付款設定的 F10 掛勾，付款後沿用已驗證的原意圖，保留啟用中斷後的重送能力。</summary>
internal sealed class ActivationPaymentWorkflowHooks(string profileName, IActivationIntentStore store,
    ActivationCallbackHandler callback) : IPaymentCallbackOrderLookup, IPaymentRecordUpdater
{
    private const string IntentKey = "GoodShepherd2.ActivationIntent";

    /// <summary>以已驗訂單號查找同一筆成功或已提交意圖。拒絕錯單、空身分、金額差異及未提交付款。</summary>
    public async Task<PaymentCallbackOrder?> FindAsync(PaymentStatusResult status, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (status.Error.HasError || status.Status != PaymentStatus.Succeeded ||
            status.PaidAmount is not { Amount: > 0, Currency: "TWD" } amount ||
            status.ProductOrderId is not { Length: > 0 and <= 100 } orderNumber || string.IsNullOrWhiteSpace(orderNumber))
            return null;

        var intent = await store.FindByOrderAsync(orderNumber, cancellationToken).ConfigureAwait(false);
        if (intent is null) return null;
        if (intent.Id == Guid.Empty || intent.TenantId == Guid.Empty ||
            intent.OrderNumber != orderNumber || intent.Amount != amount.Amount || intent.Currency != amount.Currency ||
            intent.Method is not (ActivationPaymentMethod.TrialCardBinding or ActivationPaymentMethod.DirectPayment) ||
            intent.Status is not (ActivationPaymentStatus.Unknown or ActivationPaymentStatus.Succeeded) ||
            string.IsNullOrWhiteSpace(profileName))
            throw new InvalidOperationException("The activation payment did not match the saved intent.");

        // 付款成功只表示入帳已確認。回呼重送仍須有機會完成原名額、試用排程或宮格作業。
        return new PaymentCallbackOrder
        {
            ProfileName = profileName,
            Currency = intent.Currency,
            OrderNumbers = Array.AsReadOnly(new[] { intent.OrderNumber }),
            AlreadySettled = false,
            Items = new ReadOnlyDictionary<string, object?>(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                [IntentKey] = intent
            })
        };
    }

    /// <summary>只接續共用回呼確認成功的付款，並以查找時的教會及正式意圖主鍵限制付款 CAS。</summary>
    public async Task UpdateAsync(PaymentPostPaymentContext context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var payment = context.Payment;
        var intent = context.GetRequiredItem<ActivationIntent>(IntentKey);
        if (payment.Status != PaymentStatus.Succeeded || payment.PaidAmount is not { Amount: > 0, Currency: "TWD" } amount ||
            intent.OrderNumber != payment.ProductOrderId || intent.Amount != amount.Amount || intent.Currency != amount.Currency)
            throw new InvalidOperationException("The confirmed payment did not match the activation order.");

        var evidence = new ActivationPaymentEvidence(true, payment.ProductOrderId, amount.Amount, amount.Currency,
            ActivationPaymentStatus.Succeeded, false);
        if (await callback.HandleConfirmedAsync(evidence, cancellationToken, intent).ConfigureAwait(false) is null)
            throw new InvalidOperationException("The confirmed activation payment could not be applied.");
    }
}
