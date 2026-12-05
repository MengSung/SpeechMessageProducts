/*
 * 檔案整體說明
 * 目的與定位：提供好牧人 2.0 啟用頁的資格、付款選項及經核准本人發起的付款請求。
 * 主要流程：重用 SpeechMessage LIFF 驗證，核對正式案件、申請人與核准稽核。報價依案件 Lookup 唯讀顯示已有付款及等待名額狀態。試用在核定 Host 委派持久綁卡流程，其他提交委派 Core 保留或查原單；查詢入口只查既有付款，兩者成功後均以原事件申請名額，只依 F3 權威結果回報是否仍在等待。
 * 信任與隔離：路由 ID 只作查找條件，跨申請人、缺案及未核准共用固定回應。付款只接受固定方案識別，金額與教會 ID 均從伺服器取得。首次核驗相符的付款頁只交付當次本人請求，未知重送只回處理中或查單終態。
 * 資源與驗證：查詢與付款完整串接請求取消訊號。帳戶查詢先歸還 SDK 租約，再呼叫啟用服務，任一依賴未裝配時拒絕執行。無身分快取或背景工作。Kestrel 測試在 Host 內注入合成資料與金流，核對未知時不重送建立。
 */
using System.Globalization;
using System.Text.Json.Serialization;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd.Core.Activation;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>以同一授權邊界提供啟用資格、報價及付款提交。</summary>
internal static class ActivationEndpoints
{
    private const string SettingsPath = "GoodShepherd2:Onboarding:Activation";
    private const string WaitingForSlot = "waitingForSlot";

    /// <summary>擷取固定 Host 的付款選項，設定缺漏或超出 C-039 的整數新台幣金額時停用該選項。</summary>
    internal static void Add(WebApplicationBuilder builder)
    {
        var settings = builder.Configuration.GetSection(SettingsPath);
        var trialAmount = ReadAmount(settings["TrialAmountTwd"]);
        TrialQuote? trial = null;
        if (int.TryParse(settings["TrialDays"], NumberStyles.None, CultureInfo.InvariantCulture, out var days) &&
            days is >= 1 and <= 30 && bool.TryParse(settings["RequireCardBinding"], out var requiresBinding) &&
            (!requiresBinding || trialAmount.HasValue))
            trial = new TrialQuote(days, requiresBinding, requiresBinding ? trialAmount : null);
        var direct = ReadAmount(settings["DirectAmountTwd"]);
        Uri.TryCreate(settings["CheckoutOrigin"], UriKind.Absolute, out var checkoutOrigin);
        builder.Services.AddSingleton(new ActivationQuote(ActivationService.Currency, trial,
            direct is { } amount ? new DirectQuote(amount) : null, checkoutOrigin));
        builder.Services.AddScoped<D365TenantApplicationAccountLookup>();
    }

    /// <summary>映射資格、報價與付款提交，均經同一個申請人核身及案件讀回。</summary>
    internal static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/onboarding/activate/{applicationId:guid}", VerifyEligibilityAsync);
        endpoints.MapGet("/api/onboarding/activate/{applicationId:guid}/quote", ReadQuoteAsync);
        endpoints.MapPost("/api/onboarding/activate/{applicationId:guid}/payment/{mode}", SubmitPaymentAsync);
        endpoints.MapPost("/api/onboarding/activate/{applicationId:guid}/payment-status", CheckPaymentAsync);
    }

    /// <summary>已核准本人只取得固定資格確認，保留既有無本文的 204 契約。</summary>
    private static async Task<IResult> VerifyEligibilityAsync(Guid applicationId, HttpContext context,
        IConfiguration configuration, LiffIdTokenVerifier verifier) =>
        await RejectIneligibleAsync(applicationId, context, configuration, verifier).ConfigureAwait(false)
        ?? Results.NoContent();

    /// <summary>重驗本人案件後發布方案及有限付款狀態。報價只讀取權威意圖，從不建單或呼叫銀行。</summary>
    private static async Task<IResult> ReadQuoteAsync(Guid applicationId, HttpContext context,
        IConfiguration configuration, LiffIdTokenVerifier verifier, ActivationQuote quote)
    {
        var rejection = await RejectIneligibleAsync(applicationId, context, configuration, verifier).ConfigureAwait(false);
        if (rejection is not null) return rejection;
        if (context.RequestServices.GetService<IActivationIntentStore>() is not { } store)
            return Results.Json(quote);

        var lookup = context.RequestServices.GetRequiredService<D365TenantApplicationAccountLookup>();
        if (lookup.FindAccountByApplication(applicationId, context.RequestAborted) is not { } account)
            return Results.StatusCode(StatusCodes.Status409Conflict);
        Guid tenantId = account.AccountId;
        var intent = await store.FindByTenantAsync(tenantId, context.RequestAborted).ConfigureAwait(false);
        if (intent is null) return Results.Json(quote);
        if (intent.TenantId != tenantId || intent.Id == Guid.Empty || intent.Currency != quote.Currency ||
            intent.Method is not (ActivationPaymentMethod.TrialCardBinding or ActivationPaymentMethod.DirectPayment) ||
            !Enum.IsDefined(intent.Status) || !ActivationService.IsValidAmount(intent.Amount) ||
            string.IsNullOrWhiteSpace(intent.OrderNumber) || string.IsNullOrWhiteSpace(intent.Version))
            throw new InvalidOperationException("Invalid authoritative activation intent.");

        if (intent.Status == ActivationPaymentStatus.Pending)
            return Results.Json(quote);
        string status = intent.Status == ActivationPaymentStatus.Succeeded && account.WaitingForSlot
            ? WaitingForSlot
            : ToClientStatus(intent.Status);
        return Results.Json(quote with { Trial = null, Direct = null, PaymentStatus = status });
    }

    /// <summary>重驗本人案件及測試教會。瀏覽器只取得有限狀態，以及首次合格回應的銀行付款頁。</summary>
    private static async Task<IResult> SubmitPaymentAsync(Guid applicationId, string mode, HttpContext context,
        IConfiguration configuration, LiffIdTokenVerifier verifier, ActivationQuote quote)
    {
        var rejection = await RejectIneligibleAsync(applicationId, context, configuration, verifier).ConfigureAwait(false);
        if (rejection is not null) return rejection;

        var (method, amount) = mode switch
        {
            "trial" => (ActivationPaymentMethod.TrialCardBinding, quote.Trial?.Amount),
            "direct" => (ActivationPaymentMethod.DirectPayment, quote.Direct?.Amount),
            _ => (default, null)
        };
        if (method == default) return Results.BadRequest();
        if (amount is not { } quotedAmount) return Results.StatusCode(StatusCodes.Status409Conflict);
        if (method == ActivationPaymentMethod.DirectPayment &&
            context.RequestServices.GetService<IActivationPaymentGateway>() is ActivationRegularGateway { CanCreate: false })
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        var trial = method == ActivationPaymentMethod.TrialCardBinding
            ? context.RequestServices.GetService<ActivationTrialSubmission>()
            : null;
        var service = trial is null ? context.RequestServices.GetService<ActivationService>() : null;
        var activation = trial is null ? context.RequestServices.GetService<ActivationCallbackHandler>() : null;
        if (trial is null && (service is null || activation is null))
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        var lookup = context.RequestServices.GetRequiredService<D365TenantApplicationAccountLookup>();
        if (lookup.FindByApplication(applicationId, context.RequestAborted) is not { } tenantId)
            return Results.StatusCode(StatusCodes.Status409Conflict);

        if (trial is not null)
        {
            var checkout = await trial.StartAsync(tenantId, quotedAmount, context.RequestAborted).ConfigureAwait(false);
            return checkout is null
                ? Results.Json(new { status = "processing" }, statusCode: StatusCodes.Status202Accepted)
                : Results.Json(new { status = "checkout", checkoutUrl = checkout.AbsoluteUri });
        }

        var result = await service!.ProcessAndReadConfirmationAsync(
            tenantId, quotedAmount, quote.Currency, method, context.RequestAborted, quote.CheckoutOrigin).ConfigureAwait(false);
        return await CompletePaymentAsync(result, activation!, context.RequestAborted).ConfigureAwait(false);
    }

    /// <summary>重新核對本人與測試教會，只確認已存在的原訂單，沒有建單或付款頁交付。</summary>
    private static async Task<IResult> CheckPaymentAsync(Guid applicationId, HttpContext context,
        IConfiguration configuration, LiffIdTokenVerifier verifier)
    {
        var rejection = await RejectIneligibleAsync(applicationId, context, configuration, verifier).ConfigureAwait(false);
        if (rejection is not null) return rejection;
        if (context.RequestServices.GetService<ActivationService>() is not { } service)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        var activation = context.RequestServices.GetService<ActivationCallbackHandler>();
        var lookup = context.RequestServices.GetRequiredService<D365TenantApplicationAccountLookup>();
        if (lookup.FindByApplication(applicationId, context.RequestAborted) is not { } tenantId)
            return Results.NotFound();
        var result = await service.CheckExistingAsync(tenantId, context.RequestAborted).ConfigureAwait(false);
        return result is { } existing
            ? await CompletePaymentAsync(existing, activation, context.RequestAborted).ConfigureAwait(false)
            : Results.NotFound();
    }

    /// <summary>付款已確認時以同一意圖接續開通，再交付有限狀態。池滿仍保留付款成功與已提交狀態。</summary>
    private static async Task<IResult> CompletePaymentAsync(ActivationPaymentResolution result,
        ActivationCallbackHandler? activation, CancellationToken ct)
    {
        if (result.Confirmed is { } confirmed)
        {
            if (activation is null) return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            var completed = await activation.ResumeConfirmedAsync(confirmed, ct).ConfigureAwait(false);
            if (completed.LifecycleStatus == TenantLifecycleStatus.PendingSlot)
                return Results.Json(new { status = WaitingForSlot });
        }
        if (result.CheckoutUrl is { } checkout)
            return Results.Json(new { status = "checkout", checkoutUrl = checkout.AbsoluteUri });
        return Results.Json(new { status = ToClientStatus(result.Status) },
            statusCode: result.Status is ActivationPaymentStatus.Pending or ActivationPaymentStatus.Unknown
                ? StatusCodes.Status202Accepted : StatusCodes.Status200OK);
    }

    /// <summary>只發布不含銀行明細、教會識別與訂單的有限狀態。</summary>
    private static string ToClientStatus(ActivationPaymentStatus status) => status switch
        {
            ActivationPaymentStatus.Succeeded => "confirmed",
            ActivationPaymentStatus.Failed => "declined",
            ActivationPaymentStatus.Cancelled => "cancelled",
            ActivationPaymentStatus.Pending or ActivationPaymentStatus.Unknown => "processing",
            _ => throw new InvalidOperationException("Invalid activation payment status.")
        };

    /// <summary>先核身，才讀本產品的案件。候選與權威資料不符或案件未核准時回傳同一固定結果。</summary>
    private static async Task<IResult?> RejectIneligibleAsync(Guid applicationId, HttpContext context,
        IConfiguration configuration, LiffIdTokenVerifier verifier)
    {
        context.Response.Headers.CacheControl = "no-store";
        var applicant = await ApplyEndpoints.VerifyApplicantAsync(context, configuration, verifier).ConfigureAwait(false);
        if (applicant.Result is not null) return applicant.Result;
        if (applicant.Identity is not { } identity) return Results.Unauthorized();
        if (applicationId == Guid.Empty) return Results.NotFound();
        if (context.RequestServices.GetService<IReviewStore>() is not { } store)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        TenantApplication? application = await store.FindByIdAsync(GoodShepherd2Product.Name, applicationId,
            context.RequestAborted).ConfigureAwait(false);
        if (application is null || application.Id != applicationId || application.Product != GoodShepherd2Product.Name ||
            !string.Equals(application.ApplicantLineUserId, identity.UserId, StringComparison.Ordinal) ||
            application.Status != ApplicationStatus.Approved || !application.VerificationChecklist.IsComplete ||
            !application.ReviewerContactId.HasValue || !application.ReviewedAtUtc.HasValue)
            return Results.NotFound();

        return null;
    }

    /// <summary>只接受伺服器設定的整數新台幣元。以整數解析拒絕小數及溢位，避免任何捨入後入帳。</summary>
    private static decimal? ReadAmount(string? value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var amount) &&
        ActivationService.IsValidAmount(amount) ? amount : null;

    /// <summary>頁面只讀報價和有限付款狀態。銀行來源限制留於 Host；已有提交時會隱藏付款選項。</summary>
    private sealed record ActivationQuote(string Currency, TrialQuote? Trial, DirectQuote? Direct,
        [property: JsonIgnore] Uri? CheckoutOrigin,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PaymentStatus = null);

    /// <summary>試用期間、綁卡要求及設定的綁卡金額。免綁卡時無金額。</summary>
    private sealed record TrialQuote(int Days, bool RequiresCardBinding, decimal? Amount);

    /// <summary>主機設定的直接付款 TWD 整數金額，供服務端定價及無損對帳。</summary>
    private sealed record DirectQuote(decimal Amount);
}
