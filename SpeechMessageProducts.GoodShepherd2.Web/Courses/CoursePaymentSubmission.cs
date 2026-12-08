/*
 * 檔案整體說明
 * 目的與定位：送出 G2-5 已保存的原課程收費單，確保兩個主機同時開始時只有持久保留勝者可呼叫 F10。
 * 主要功能與流程：以已驗會友查原報名與截止時間，從未送出才可原子保留為 Unknown，再送相同商戶單號。
 * 回覆失聯或缺安全導向時保留原單。付款回跳使用獨立課程 route，驗證 F10 callback 線索後只查已保存的同商戶單，
 * 再由 CoursePaymentService 分類；缺幣別成功保持未知，未知原單不建立新單或提示重付。
 * 使用邊界與維護：組合根只在 goodshepherd20 測試組織、付款資料端、F10 與明確 HTTPS 沙箱來源均存在時註冊。
 * 只使用固定 JesusTest profile 與部署驗證過的付款頁主機、同站受控回跳。
 * 憑證與 client 由 F10 擁有。此 scoped 類別等候資料端及銀行返回，無背景重送、重用 token 或保存 URL。
 * 網路與內部逾時維持未知；正常呼叫端取消傳遞。合成案例驗證競爭、取消、錯導向及同單重播。
 */
using SpeechMessage.Localization;
using SpeechMessage.Payments.Abstractions;
using SpeechMessage.Payments.DependencyInjection;
using SpeechMessage.Payments.Models;
using System.Diagnostics;
using System.Net;
using System.Text;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SpeechMessageProducts.GoodShepherd.Core.Enrollment;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using ToolUtilityNameSpace.Diagnostics;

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
            Callbacks = new PaymentCallbacks { ReturnUrl = CoursePaymentCallbackHosting.ReturnEndpoint }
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

/// <summary>課程付款回跳只負責把 F10 已驗簽結果交回同原單查詢分類，不接受瀏覽器結果作為付款權威。</summary>
internal static class CoursePaymentCallbackHosting
{
    /// <summary>固定的課程原單回跳路徑；本路徑不匿名改寫課程或收費資料。</summary>
    internal const string ReturnEndpoint = "/api/QPayCard/CourseReturnUrl";

    /// <summary>僅在固定 goodshepherd20 沙箱 profile 和共用查單額度完整時註冊回跳處理服務。</summary>
    internal static void Add(WebApplicationBuilder builder)
    {
        if (!Guid.TryParseExact(builder.Configuration["Channels:OrganizationId"], "D", out var organization) ||
            organization != D365TenantApplicationAccountLookup.TestOrganizationId)
            return;

        var section = builder.Configuration.GetSection("GoodShepherd2:Onboarding:CardReturn");
        var profile = section["Profile"];
        if (!builder.Services.Any(item => item.ServiceType == typeof(IPaymentGateway)))
            builder.Services.AddSpeechMessagePayments(builder.Configuration.GetSection("Payment"));

        var checkoutOriginText = section["CheckoutOrigin"];
        if (!string.Equals(profile, "JesusTest", StringComparison.Ordinal)) return;
        if (builder.Services.Any(item => item.ServiceType == typeof(ICoursePaymentStore)) &&
            builder.Services.Any(item => item.ServiceType == typeof(IPaymentGateway)) &&
            builder.Services.Any(item => item.ServiceType == typeof(IChurchClock)) &&
            TryGetCheckoutOrigin(checkoutOriginText, out var checkoutOrigin))
            builder.Services.TryAddScoped(provider => new CoursePaymentSubmission(
                provider.GetRequiredService<ICoursePaymentStore>(), provider.GetRequiredService<IPaymentGateway>(),
                provider.GetRequiredService<IChurchClock>(), checkoutOrigin));

        if (!builder.Services.Any(item => item.ServiceType == typeof(IActivationBankQueryCapacity)) ||
            !builder.Services.Any(item => item.ServiceType == typeof(ICoursePaymentStore)) ||
            string.IsNullOrWhiteSpace(profile) || profile.Length > 64 ||
            profile.Any(character => !(char.IsAsciiLetterOrDigit(character) || character is '-' or '_')))
            return;

        if (builder.Services.Any(item => item.ServiceType == typeof(IPaymentMerchantOrderQueryGateway)))
            builder.Services.TryAddScoped<ICourseOriginalPaymentQuery>(provider => new CourseOriginalPaymentQuery(
                provider.GetRequiredService<IPaymentMerchantOrderQueryGateway>(), profile));
        if (builder.Services.Any(item => item.ServiceType == typeof(ICourseOriginalPaymentQuery)))
            builder.Services.TryAddSingleton(provider => new CoursePaymentCallbackHandler(profile,
                provider.GetRequiredService<IActivationBankQueryCapacity>()));
    }

    /// <summary>只接受部署明確提供的 HTTPS 沙箱來源，不以回呼或付款服務回應推導信任主機。</summary>
    private static bool TryGetCheckoutOrigin(string? value, out Uri origin)
    {
        origin = null!;
        if (value is not { Length: > 0 and <= 512 } || value.Any(char.IsControl) ||
            !Uri.TryCreate(value, UriKind.Absolute, out var parsed) ||
            parsed is not { Scheme: "https", IsDefaultPort: true, HostNameType: UriHostNameType.Dns,
                PathAndQuery: "/", UserInfo.Length: 0, Fragment.Length: 0 })
            return false;

        origin = parsed;
        return true;
    }
}

/// <summary>用 F10 的唯讀 §8.4 原商戶單能力建立課程付款證據，不把 §8.5 投影預設幣別當作證明。</summary>
internal sealed class CourseOriginalPaymentQuery(IPaymentMerchantOrderQueryGateway gateway, string profile)
    : ICourseOriginalPaymentQuery
{
    /// <summary>以同一商戶單及伺服器保存金額查詢；只有完整驗簽、金額與明示幣別一致才可確認成功。</summary>
    public async Task<CoursePaymentEvidence?> ReadAsync(string order, int amountTwd, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!IsOrderNumber(order) || amountTwd is < 1 or > 2_000_000 || string.IsNullOrWhiteSpace(profile))
            throw new ArgumentException("The saved course order is invalid.", nameof(order));
        var result = await gateway.QueryByMerchantOrderAsync(new PaymentMerchantOrderQueryRequest(
            profile, order, "C", new Money(amountTwd, "TWD")), ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (result.Verified && result.ProviderStatus == "1C400")
            return new(order, amountTwd, "TWD", true, CoursePaymentOutcome.Confirmed, false,
                result.ProviderStatus, result.Error.Code, result.Error.Message);

        if (result.Diagnostics is { } diagnostics)
            return new(order, amountTwd, null, true, CoursePaymentOutcome.Unknown, false,
                diagnostics.ProviderStatus, diagnostics.ProviderCode, diagnostics.ProviderMessage);

        return null;
    }

    /// <summary>訂單號必須是伺服器產生的規範化 GUID N，不以外部回應補造。</summary>
    private static bool IsOrderNumber(string value) => value is { Length: 32 } &&
        Guid.TryParseExact(value, "N", out var id) && id != Guid.Empty && value == id.ToString("N");
}

/*
檔案整體說明
目的與定位：G2-5 匿名銀行回跳入口，將 F10 已驗證的 callback token 查詢結果交給課程原收費單分類。
主要流程：受限讀取單一表單、固定 profile 解析 callback、以共享跨程序查單容量和每來源速率閘門執行 §8.5，
再以原商戶單號載入課程報名、查同一原單的權威 §8.4 證據，最後由 CoursePaymentService 條件分類。
使用邊界與維護：回跳不接受教會、Contact、金額或付款狀態作為權威；簽章及商店驗證失敗零寫入，缺幣別保持未知。
回應不透露訂單或失敗原因。來源計數有界且只存 IP 純值一分鐘，共享查詢 permit 與銀行工作同生共滅。
沒有背景重試、跨請求交易資料或付款秘密留存；租約、body、deadline 與 permit 僅由當次 request 擁有並在排空後釋放。
合成 Kestrel 測試必須覆蓋簽章拒絕零寫入、未知原單不建立新單、速率／全站上限、逾時與取消排空。
*/
internal sealed class CoursePaymentCallbackHandler(string profile, IActivationBankQueryCapacity capacity)
{
    private const int MaximumSources = 2048;
    private const int MaximumBodyBytes = 4096;
    private readonly object sourceLock = new();
    private readonly Dictionary<IPAddress, int> sources = new();
    private long windowStarted = Stopwatch.GetTimestamp();

    /// <summary>將課程路由接入既有 Program 管線，並集中設定所有匿名 API 例外契約。</summary>
    internal static void Map(IEndpointRouteBuilder endpoints) =>
        endpoints.MapPost(CoursePaymentCallbackHosting.ReturnEndpoint, (Delegate)((HttpContext context) =>
            context.RequestServices.GetService<CoursePaymentCallbackHandler>() is { } handler
                ? handler.HandleAsync(context)
                : Task.FromResult<IResult>(Results.StatusCode(StatusCodes.Status403Forbidden)))).AllowAnonymous();

    /// <summary>每次回跳先通過來源與共享名額守門，依序完成查詢及分類後才釋放容量。</summary>
    private async Task<IResult> HandleAsync(HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!AllowSource(context.Connection.RemoteIpAddress)) return Fixed(StatusCodes.Status429TooManyRequests);
        if (!context.Request.HasFormContentType || context.Request.ContentLength is > MaximumBodyBytes)
            return Fixed(StatusCodes.Status403Forbidden);
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit &&
            limit.MaxRequestBodySize is null or > MaximumBodyBytes)
            limit.MaxRequestBodySize = MaximumBodyBytes;

        IDisposable? permit;
        try { permit = capacity.TryAcquire(); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            context.RequestServices.GetRequiredService<ExceptionDiagnostics>()
                .Report(exception, "GoodShepherd2.CoursePaymentReturn.Capacity");
            return Fixed(StatusCodes.Status429TooManyRequests);
        }
        if (permit is null) return Fixed(StatusCodes.Status429TooManyRequests);

        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var query = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, deadline.Token);
            return await QueryAndClassifyAsync(context, query.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return Fixed(StatusCodes.Status202Accepted);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            context.RequestServices.GetRequiredService<ExceptionDiagnostics>()
                .Report(exception, "GoodShepherd2.CoursePaymentReturn.Query", context.RequestAborted);
            return Fixed(StatusCodes.Status202Accepted);
        }
        finally
        {
            try { permit.Dispose(); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                context.RequestServices.GetRequiredService<ExceptionDiagnostics>()
                    .Report(exception, "GoodShepherd2.CoursePaymentReturn.CapacityRelease");
            }
        }
    }

    /// <summary>受限讀取 callback，先驗 token 商店提示，再查銀行回傳的原訂單及原商戶交易。</summary>
    private async Task<IResult> QueryAndClassifyAsync(HttpContext context, CancellationToken ct)
    {
        var form = await context.Request.ReadFormAsync(ct).ConfigureAwait(false);
        if (form.Count is < 2 or > 12 || form.Any(pair => pair.Value.Count != 1 || pair.Value[0] is null))
            return Fixed(StatusCodes.Status403Forbidden);

        var callback = await context.RequestServices.GetRequiredService<IPaymentGateway>().ParseCallbackAsync(
            new PaymentCallbackRequest
            {
                ProfileName = profile,
                ProviderHint = PaymentProviderKind.Sinopac,
                HttpMethod = context.Request.Method,
                ContentType = context.Request.ContentType ?? string.Empty,
                Form = form.ToDictionary(pair => pair.Key, pair => pair.Value[0]!, StringComparer.OrdinalIgnoreCase)
            }, ct).ConfigureAwait(false);
        if (callback.Error.HasError || callback.ProviderTransactionId is not { Length: > 0 and <= 256 } token ||
            token.Any(character => char.IsControl(character) || char.IsWhiteSpace(character)))
            return Fixed(StatusCodes.Status403Forbidden);

        var order = await context.RequestServices.GetRequiredService<IPaymentGateway>().QueryPaymentAsync(
            new PaymentQueryRequest { ProfileName = profile, ProviderHint = PaymentProviderKind.Sinopac,
                ProviderOrderRef = token }, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (order.Error.Kind is PaymentErrorKind.NetworkFailure or PaymentErrorKind.ProviderUnavailable)
            return Fixed(StatusCodes.Status202Accepted);
        if (order.Error.HasError || !IsOrderNumber(order.ProductOrderId))
            return Fixed(StatusCodes.Status403Forbidden);

        var store = context.RequestServices.GetRequiredService<ICoursePaymentStore>();
        var original = await store.ReadForOrderAsync(order.ProductOrderId, ct).ConfigureAwait(false);
        if (original is null) return Fixed(StatusCodes.Status202Accepted);
        if (original.Enrollment.OrderNumber != order.ProductOrderId || original.Enrollment.Id == Guid.Empty ||
            original.Enrollment.Member.ChurchId == Guid.Empty || original.Enrollment.Member.ContactId == Guid.Empty ||
            original.Enrollment.FeeId is not { } feeId || feeId == Guid.Empty ||
            original.Enrollment.OrderNumber != feeId.ToString("N") || original.Enrollment.FeeTwd <= 0 ||
            original.DueAtUtc.Offset != TimeSpan.Zero || string.IsNullOrWhiteSpace(original.Version))
            return Fixed(StatusCodes.Status403Forbidden);

        var evidence = await context.RequestServices.GetRequiredService<ICourseOriginalPaymentQuery>()
            .ReadAsync(order.ProductOrderId, original.Enrollment.FeeTwd, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (evidence is not null)
            await new CoursePaymentService(store, context.RequestServices.GetRequiredService<ICourseOriginalPaymentQuery>())
                .ApplyAsync(evidence, ct).ConfigureAwait(false);
        return Fixed(StatusCodes.Status202Accepted);
    }

    /// <summary>來源計數視窗最長一分鐘、來源項目最多 2,048 個；不以轉送標頭擴大信任。</summary>
    private bool AllowSource(IPAddress? remote)
    {
        var address = remote ?? IPAddress.None;
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        lock (sourceLock)
        {
            if (Stopwatch.GetElapsedTime(windowStarted) >= TimeSpan.FromMinutes(1))
            {
                sources.Clear();
                windowStarted = Stopwatch.GetTimestamp();
            }
            var existing = sources.TryGetValue(address, out var count);
            if (count >= 120 || !existing && sources.Count >= MaximumSources) return false;
            sources[address] = count + 1;
            return true;
        }
    }

    /// <summary>只接受由伺服器產生的小寫 GUID N 格式訂單識別。</summary>
    private static bool IsOrderNumber(string? value) => value is { Length: 32 } &&
        Guid.TryParseExact(value, "N", out var id) && id != Guid.Empty && value == id.ToString("N");

    /// <summary>外部回應不暴露銀行、原單或解析失敗細節。</summary>
    private static IResult Fixed(int statusCode) => Results.Text("付款結果正在確認。", "text/plain", Encoding.UTF8, statusCode);
}
