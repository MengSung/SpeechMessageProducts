/*
 * 檔案整體說明
 * 目的與定位：將 G2-6 的單次持久付款保留轉為 F10 信用卡建單，永遠使用原商戶單號。
 * 主要流程：固定 JesusTest profile 與本站回跳，僅銀行提供的安全同源頁面可交瀏覽器。
 * 使用邊界與維護：服務由 Host 明確注入，不能以瀏覽器參數選商店、金額、回跳或銀行 URL。
 * 每次連結呼叫端取消並限制十秒，傳輸 owner 由 F10 管理；本服務等待傳輸排空並 Dispose CTS。
 * 未知或缺頁不改付款終態，也不重送建單。正式依賴未交接時不註冊；離線以合成閘道確認原單與導向。
 */
using SpeechMessage.Localization;
using SpeechMessage.Payments.Abstractions;
using SpeechMessage.Payments.Models;
using SpeechMessageProducts.GoodShepherd.Core.OfferingPayments;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

namespace SpeechMessageProducts.GoodShepherd2.Web.Offering;

/// <summary>由宿主注入固定沙箱銀行閘道，只有從權威資料端取得的首次保留可執行。</summary>
internal sealed class OfferingCheckout(IPaymentGateway gateway)
{
    /// <summary>從已保留的原單呼叫一次 F10，不將建立回覆視為入帳證據。</summary>
    internal async Task<Uri?> StartAsync(OfferingCardOrder order, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (order.MerchantProfile != OfferingEndpoints.Profile || order.State != OfferingCardState.Unknown)
            throw new InvalidOperationException("Offering payment must use its reserved sandbox order.");

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(10));
        var request = new PaymentCreateRequest
        {
            ProfileName = OfferingEndpoints.Profile,
            ProviderHint = PaymentProviderKind.Sinopac,
            ProductOrderId = order.OrderNumber,
            Total = new Money(order.Amount, "TWD"),
            Description = "好牧人 2.0 奉獻",
            PaymentMethod = "CreditCard",
            Callbacks = new PaymentCallbacks { ReturnUrl = ActivationPaymentHosting.ReturnEndpoint }
        };
        var result = await gateway.CreatePaymentAsync(request, budget.Token).ConfigureAwait(false);
        budget.Token.ThrowIfCancellationRequested();
        if (result.Error.HasError || result.Status != PaymentStatus.Pending || result.ProductOrderId != order.OrderNumber ||
            result.PaymentPageUrl is not { Length: > 0 and <= 2048 } url || url.Any(char.IsControl) ||
            !Uri.TryCreate(url, UriKind.Absolute, out var target) ||
            target is not { Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0, Fragment.Length: 0 } ||
            target.AbsolutePath == "/" || !string.Equals(target.IdnHost, "sandbox.sinopac.com", StringComparison.Ordinal))
            return null;
        return target;
    }
}
