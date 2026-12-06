/*
 * 檔案整體說明
 * 目的與定位：送出 G2-5 已保存的原課程收費單，確保兩個主機同時開始時只有持久保留勝者可呼叫 F10。
 * 主要功能與流程：以已驗會友查原報名與截止時間，從未送出才可原子保留為 Unknown，再送相同商戶單號。
 * 回覆失聯或缺安全導向時保留原單。後續按同單查詢，已確認的終態不由建單操作改寫。
 * 使用邊界與維護：只使用固定測試 profile 與部署驗證過的付款頁主機、同站受控回跳。
 * 憑證與 client 由 F10 擁有。此 scoped 類別等候資料端及銀行返回，無背景重送、重用 token 或保存 URL。
 * 網路與內部逾時維持未知；正常呼叫端取消傳遞。合成案例驗證競爭、取消、錯導向及同單重播。
 */
using SpeechMessage.Localization;
using SpeechMessage.Payments.Abstractions;
using SpeechMessage.Payments.Models;
using SpeechMessageProducts.GoodShepherd.Core.Enrollment;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

namespace SpeechMessageProducts.GoodShepherd2.Web.Courses;

/// <summary>只有後端持久保留勝者可以送出 F10 原單。</summary>
internal sealed class CoursePaymentSubmission(ICoursePaymentStore store, IPaymentGateway gateway,
    IChurchClock clock, Uri checkoutOrigin)
{
    /// <summary>原報名已核身後只嘗試一次條件保留，空導向代表應查看原單狀態。</summary>
    internal async Task<(bool Found, Uri? Checkout)> StartAsync(CourseMemberScope member, Guid id, CancellationToken ct)
    {
        var (found, reservation) = await CoursePaymentService.TryReserveSubmissionAsync(store, member, id, clock.UtcNow, ct)
            .ConfigureAwait(false);
        if (reservation is null) return (found, null);


        var request = new PaymentCreateRequest
        {
            ProfileName = "JesusTest",
            ProviderHint = PaymentProviderKind.Sinopac,
            ProductOrderId = reservation.Enrollment.OrderNumber!,
            Total = new Money(reservation.Enrollment.FeeTwd, "TWD"),
            Description = "好牧人 2.0 課程報名",
            PaymentMethod = "CreditCard",
            Callbacks = new PaymentCallbacks { ReturnUrl = ActivationPaymentHosting.ReturnEndpoint }
        };
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(10));
        PaymentCreateResult result;
        try
        {
            result = await gateway.CreatePaymentAsync(request, budget.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (!ct.IsCancellationRequested &&
            exception is HttpRequestException or TimeoutException or OperationCanceledException)
        {
            return (true, null);
        }

        ct.ThrowIfCancellationRequested();
        bool canSend = result.Status == PaymentStatus.Pending && !result.Error.HasError &&
            result.ProductOrderId == request.ProductOrderId;
        return (true, canSend ? SafeCheckout(result.PaymentPageUrl) : null);
    }

    /// <summary>只允許部署固定 origin 的 HTTPS 導向，不保留或記錄銀行頁 URL。</summary>
    private Uri? SafeCheckout(string value)
    {
        if (checkoutOrigin is not { Scheme: "https", IsDefaultPort: true, HostNameType: UriHostNameType.Dns,
            PathAndQuery: "/", UserInfo.Length: 0, Fragment.Length: 0 } ||
            value is not { Length: > 0 and <= 2048 } || value.Any(char.IsControl) ||
            !Uri.TryCreate(value, UriKind.Absolute, out var target) ||
            target is not { Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0, Fragment.Length: 0 } ||
            target.AbsolutePath == "/" || !string.Equals(target.IdnHost, checkoutOrigin.IdnHost, StringComparison.OrdinalIgnoreCase))
            return null;
        return target;
    }
}
