/*
 * 檔案整體說明
 * 目的與定位：協調 CX-002 的試用綁卡及原訂單提交，銀行兩段各只有取得持久保留的請求可執行。
 * 主要流程：依本教會原意圖產生固定 BindNo，CAS 保留後建立綁卡頁。回跳的原單提示只供查找，固定
 * 永豐 profile 必須驗證同一 BindNo，才能推進綁卡，且只有取得原訂單保留者可提交 AutoBilling=N。
 * 使用邊界與維護：呼叫方負責核准本人、固定測試 profile 及回跳限額。綁卡查證與建單都不代表付款，
 * 後續付款仍須由原單及經核驗幣別證實。本服務不持有銀行憑證，F10 的密文只從當次查詢傳到當次建單。
 * 資源與驗證：階段寫入先等待儲存歸還租約，再借用 Host 管理的 F10。沒有佇列、背景工作、跨請求
 * 記憶體或重送。任何逾時保留已寫入階段，呼叫端取消原樣傳遞。以受控替身覆蓋逾時、並行、重啟與舊列。
 */
using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using SpeechMessage.Localization;
using SpeechMessage.Payments.Abstractions;
using SpeechMessage.Payments.Models;
using SpeechMessageProducts.GoodShepherd.Core.Activation;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>試用階段儲存的產品接點。資料庫依原意圖及列版本裁決，呼叫端不得用記憶體鎖取代。</summary>
internal interface IActivationTrialStageStore
{
    /// <summary>依已驗教會取得原意圖，只有首次建立可設定試用金額及方式。</summary>
    Task<ActivationIntent> GetOrCreateAsync(Guid tenantId, decimal amount, string currency, ActivationPaymentMethod method,
        CancellationToken ct);

    /// <summary>依本產品原訂單讀既有意圖。所有權不明時拒絕，不建立任何資料。</summary>
    Task<ActivationIntent?> FindByOrderAsync(string order, CancellationToken ct);

    /// <summary>只在快照與列版本一致且可推進時寫入，競爭者不取得送銀行的權限。</summary>
    Task<ActivationIntent?> TryAdvanceTrialStageAsync(ActivationIntent expected, TrialSubmissionStage stage, CancellationToken ct);

    /// <summary>以原快照記錄已核對且不含機密的供應商診斷。保存診斷不表示付款終態。</summary>
    Task<ActivationIntent?> TryRecordAsync(ActivationIntent expected, ActivationPaymentStatus status,
        ActivationPaymentEvidence? evidence, CancellationToken ct);
}

/// <summary>使用原試用意圖、短期 F10 借用及一次性持久保留。瀏覽器只收到首次合格的綁卡頁。</summary>
internal sealed class ActivationTrialSubmission(IActivationTrialStageStore store, IPaymentGateway bank, string profile,
    Uri returnUri, Uri checkoutOrigin, int trialDays)
{
    /// <summary>回跳網址內的原單只供查找。核驗仍使用 F10 和原意圖推導出的 BindNo。</summary>
    internal const string OrderHint = "gs2Order";

    /// <summary>發起核准本人首次試用，僅回傳當次經核驗的銀行綁卡頁。重送不得再送綁卡建立。</summary>
    internal async Task<Uri?> StartAsync(Guid tenantId, decimal amount, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (tenantId == Guid.Empty || !ActivationService.IsValidAmount(amount))
            throw new ArgumentException("The activation trial scope is invalid.");
        RequireSettings();
        var original = await store.GetOrCreateAsync(tenantId, amount, ActivationService.Currency,
            ActivationPaymentMethod.TrialCardBinding, ct).ConfigureAwait(false);
        if (original.TenantId != tenantId || original.Amount != amount || !IsTrial(original) ||
            original.Status != ActivationPaymentStatus.Pending || original.TrialStage != TrialSubmissionStage.NotSubmitted)
            return null;

        var reserved = await AdvanceAsync(original, TrialSubmissionStage.BindingReserved, ct).ConfigureAwait(false);
        if (reserved is null) return null;

        var request = new CardBindRequest
        {
            ProfileName = profile,
            ProviderHint = PaymentProviderKind.Sinopac,
            BindNo = reserved.Id.ToString("N"),
            ReturnUrl = QueryHelpers.AddQueryString(returnUri.AbsoluteUri, OrderHint, reserved.OrderNumber)
        };
        try
        {
            var result = await bank.CreateCardBindAsync(request, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return !result.Error.HasError && result.Status == PaymentStatus.Pending && result.BindNo == request.BindNo &&
                result.PaymentPageUrl.Length <= 2048 && Uri.TryCreate(result.PaymentPageUrl, UriKind.Absolute, out var checkout) &&
                IsSafeHttps(checkout) && checkout.IsWellFormedOriginalString() &&
                string.Equals(checkout.IdnHost, checkoutOrigin.IdnHost, StringComparison.OrdinalIgnoreCase)
                ? checkout : null;
        }
        catch (Exception exception) when (IsUncertain(exception, ct))
        {
            return null;
        }
    }

    /// <summary>
    /// 用限定回跳線索向 F10 查證原綁卡。false 表示缺原關聯或驗證遭拒，外層應回一般 401／403。
    /// true 保留處理中，包含網路未知及已確認綁卡。只有搶到原單保留者可送建單。
    /// </summary>
    internal async Task<bool> ConfirmBindingAsync(string order, string payToken, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!Guid.TryParseExact(order, "N", out var orderId) || order != orderId.ToString("N") ||
            orderId == Guid.Empty || string.IsNullOrEmpty(payToken) || payToken.Length > 256 ||
            payToken.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
            return false;
        RequireSettings();
        var current = await store.FindByOrderAsync(order, ct).ConfigureAwait(false);
        if (current is null || current.OrderNumber != order || !IsTrial(current) ||
            current.TrialStage is not (TrialSubmissionStage.BindingReserved or TrialSubmissionStage.BindingConfirmed or
                TrialSubmissionStage.OrderReserved))
            return false;

        var bindNo = current.Id.ToString("N");
        CardBindQueryResult evidence;
        try
        {
            evidence = await bank.QueryCardBindAsync(new CardBindQueryRequest
            {
                ProfileName = profile,
                ProviderHint = PaymentProviderKind.Sinopac,
                ExpectedBindNo = bindNo,
                PayToken = payToken
            }, ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsUncertain(exception, ct))
        {
            return true;
        }
        ct.ThrowIfCancellationRequested();
        if (evidence.Error.Kind is PaymentErrorKind.NetworkFailure or PaymentErrorKind.ProviderUnavailable)
            return true;
        if (evidence.Error.HasError || evidence.Status != PaymentStatus.Succeeded ||
            evidence.BindNo != bindNo || string.IsNullOrWhiteSpace(evidence.ProtectedBindToken))
            return false;
        if (current.TrialStage == TrialSubmissionStage.OrderReserved || current.Status != ActivationPaymentStatus.Unknown)
            return true;

        if (current.TrialStage == TrialSubmissionStage.BindingReserved)
        {
            var confirmed = await AdvanceAsync(current, TrialSubmissionStage.BindingConfirmed, ct).ConfigureAwait(false);
            if (confirmed is null) return true;
            current = confirmed;
        }
        var reserved = await AdvanceAsync(current, TrialSubmissionStage.OrderReserved, ct).ConfigureAwait(false);
        if (reserved is not null)
            await SubmitOrderAsync(reserved, bindNo, evidence.ProtectedBindToken, ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>先確認新快照仍是同一原意圖與有效的較新版本，才交付該階段的提交權。</summary>
    private async Task<ActivationIntent?> AdvanceAsync(ActivationIntent original, TrialSubmissionStage stage, CancellationToken ct)
    {
        var saved = await store.TryAdvanceTrialStageAsync(original, stage, ct).ConfigureAwait(false);
        if (saved is not null && (!IsTrial(saved) || saved.Version == original.Version ||
            saved != (original with { TrialStage = stage, Version = saved.Version, Status = ActivationPaymentStatus.Unknown })))
            throw new InvalidOperationException("The trial stage write could not be confirmed.");
        ct.ThrowIfCancellationRequested();
        return saved;
    }

    /// <summary>
    /// 以核驗相符且只在本次作業活著的 F10 密文封裝送原單。不持久化、不記錄銀行回覆或封裝。
    /// 建立回覆只保留 F10 驗證與清理後的非秘密診斷，後續依原單權威查證。
    /// </summary>
    private async Task SubmitOrderAsync(ActivationIntent reserved, string bindNo, string protectedBinding, CancellationToken ct)
    {
        var request = new PaymentCreateRequest
        {
            ProfileName = profile,
            ProviderHint = PaymentProviderKind.Sinopac,
            ProductOrderId = reserved.OrderNumber,
            Total = new Money(reserved.Amount, reserved.Currency),
            Description = "好牧人 2.0 試用",
            PaymentMethod = "CreditCard",
            Callbacks = new PaymentCallbacks { ReturnUrl = returnUri.AbsoluteUri },
            Metadata = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["BindNo"] = bindNo,
                ["ProtectedBindToken"] = protectedBinding,
                ["AutoBilling"] = "N",
                ["ExpBillingDays"] = trialDays.ToString(CultureInfo.InvariantCulture)
            }
        };
        PaymentCreateResult result;
        try
        {
            result = await bank.CreatePaymentAsync(request, ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsUncertain(exception, ct))
        {
            // 對銀行是否發生交易沒有權威結果。保留原保留，下一次只允許查原單。
            return;
        }
        ct.ThrowIfCancellationRequested();
        await RecordSubmissionDiagnosticsAsync(reserved, result, protectedBinding, ct).ConfigureAwait(false);
    }

    /// <summary>只保存 F10 驗簽且關聯相符的安全狀態、代碼和說明，不把建單結果當成原交易狀態。</summary>
    private async Task RecordSubmissionDiagnosticsAsync(ActivationIntent intent, PaymentCreateResult result,
        string protectedBinding, CancellationToken ct)
    {
        // F10 只在已驗簽且已核對商店／原單的非待定回覆，才附上 order_no 與清理後的診斷。
        if (result.ProductOrderId != intent.OrderNumber ||
            !(result.Diagnostics.GetValueOrDefault("order_no") == intent.OrderNumber ||
                (result.Status == PaymentStatus.Pending && !result.Error.HasError)))
            return;

        string? state = WithoutBinding(result.Diagnostics.GetValueOrDefault("status"), protectedBinding);
        string? code = WithoutBinding(result.Error.Code, protectedBinding);
        string? message = WithoutBinding(result.Diagnostics.GetValueOrDefault("description"), protectedBinding);
        if (state is null && code is null && message is null) return;
        var evidence = new ActivationPaymentEvidence(true, intent.OrderNumber, null, null,
            ActivationPaymentStatus.Unknown, false, state, code, message);
        await store.TryRecordAsync(intent, ActivationPaymentStatus.Unknown, evidence, ct).ConfigureAwait(false);
    }

    /// <summary>診斷不保留當次短效密文或包含它的片段，其餘欄位再交給 D365 安全診斷過濾。</summary>
    private static string? WithoutBinding(string? value, string protectedBinding) =>
        string.IsNullOrWhiteSpace(value) || value.Contains(protectedBinding, StringComparison.Ordinal) ? null : value;

    /// <summary>資料列必須符合固定本金幣別及原商戶訂單格式。</summary>
    private static bool IsTrial(ActivationIntent row) =>
        row.Id != Guid.Empty && row.TenantId != Guid.Empty && !string.IsNullOrWhiteSpace(row.Version) &&
        row.Method == ActivationPaymentMethod.TrialCardBinding && row.OrderNumber == row.Id.ToString("N") &&
        row.Currency == ActivationService.Currency && ActivationService.IsValidAmount(row.Amount);

    /// <summary>只接受 Host 固定的既有匿名路徑及銀行來源，設定錯誤時不消耗任何意圖保留。</summary>
    private void RequireSettings()
    {
        if (string.IsNullOrWhiteSpace(profile) || trialDays is < 1 or > 30 ||
            !IsSafeHttps(returnUri) || returnUri.AbsolutePath != ActivationCardReturn.Route || returnUri.Query.Length != 0 ||
            !IsSafeHttps(checkoutOrigin) || checkoutOrigin.PathAndQuery != "/")
            throw new InvalidOperationException("The activation trial settings are invalid.");
    }

    /// <summary>拒絕可改寫主機、連接埠或加入額外身分的網址。</summary>
    private static bool IsSafeHttps(Uri uri) => uri is { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true,
        HostNameType: UriHostNameType.Dns, Fragment.Length: 0, UserInfo.Length: 0 };

    /// <summary>只將傳輸、解析與非呼叫端取消判為未知。呼叫者取消及程式契約錯誤保留原語意。</summary>
    private static bool IsUncertain(Exception error, CancellationToken ct) =>
        !ct.IsCancellationRequested &&
        error is TimeoutException or HttpRequestException or IOException or JsonException or OperationCanceledException;
}
