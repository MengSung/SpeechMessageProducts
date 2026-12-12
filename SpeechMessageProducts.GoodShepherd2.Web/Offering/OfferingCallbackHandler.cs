/*
 * 檔案整體說明
 *
 * 目的與定位：G2-6 奉獻付款證據與匿名銀行回跳的 Web 邊界。產品 handler 只交付由權威 lookup 取得的原單，
 * 不把匿名 request 的教會、金額、Contact 或付款狀態當作資料來源。
 * 主要流程：匿名 endpoint 先以固定 JesusTest 設定解析並驗證 F10 callback，再以 PayToken 查得銀行原商戶單；
 * 權威 lookup 只能按固定商店及原商戶單讀回原奉獻意圖，之後才查同一原單。§8.4／§8.5 的共用結果沒有幣別欄，
 * 因此現行永豐查單保留 Unknown。只有共用查單已驗原單、明示 TWD 且狀態為已請款時，才會呼叫 Core 入帳。
 * 使用邊界與不變條件：只有 goodshepherd20 測試組態、固定 JesusTest profile、既有跨程序 query capacity、
 * callback parser、merchant-order query 及奉獻權威服務都齊備時才註冊處理器與同組態結帳服務。CR-A-010 未發布時資料端 lookup
 * fail closed；此錯誤只回通用 202，不建立訂單、不寫奉獻或收費資料。簽章或商店驗證失敗回 403 且不查原單。
 * 資源與隔離：每個 request 只保存有界表單與付款查詢線索；不記錄 PayToken，不將回呼資料放入 singleton。
 * 每來源計數最多 2,048 個 IP，於 1 分鐘窗重設；全站查詢借用共用 capacity，銀行呼叫有 15 秒上限。
 * 只有請求 owner 在查詢工作排空後釋放 permit，timeout 與 request cancellation linked token 由同一 request Dispose。
 * 驗證方式：合成 callback 測試斷言驗簽失敗零銀行原單查詢、限額與 timeout 確定釋放、缺幣別零入帳，
 * Program.BuildApplication 組合測試確認匿名入口已映射且缺依賴時受控回 401／403。這些測試不代表 CR-A-010 讀回。
 */
using System.Diagnostics;
using System.Net;
using System.Text;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SpeechMessage.Localization;
using SpeechMessage.Payments.Abstractions;
using SpeechMessage.Payments.DependencyInjection;
using SpeechMessage.Payments.Models;
using SpeechMessageProducts.GoodShepherd.Core.OfferingPayments;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using ToolUtilityNameSpace.Diagnostics;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Offering;

/// <summary>依權威已保存原單分類奉獻付款，不接受公開回呼提供的教會或訂單所有權。</summary>
internal sealed class OfferingCallbackHandler(IOfferingAuthorityStore store)
{
    /// <summary>只接受伺服器已核驗的產品付款證據；缺明示幣別時 Core 保留 Unknown。</summary>
    internal Task<OfferingConfirmation> ApplyVerifiedAsync(OfferingPaidEvidence evidence, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        ct.ThrowIfCancellationRequested();
        return evidence.MerchantProfile == OfferingEndpoints.Profile
            ? new OfferingService(store).ConfirmCardAsync(evidence, ct)
            : Task.FromResult(OfferingConfirmation.Unknown);
    }

    /// <summary>只有已驗同一原案、明示 TWD 和已請款結果才交 Core，缺欄保持原單 Unknown。</summary>
    internal Task<OfferingConfirmation> ApplyMerchantOrderQueryAsync(OfferingCardOrder original,
        PaymentMerchantOrderQueryResult query, DateTimeOffset confirmedAt, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(query);
        ct.ThrowIfCancellationRequested();
        if (original.DraftId == Guid.Empty || original.ChurchId == Guid.Empty ||
            original.MerchantProfile != OfferingEndpoints.Profile || original.State != OfferingCardState.Unknown ||
            original.OrderNumber != "GS2O" + original.DraftId.ToString("N") ||
            string.IsNullOrWhiteSpace(original.Version) || confirmedAt == default ||
            !query.Verified || query.Error.HasError || query.VerifiedCurrency != "TWD" ||
            query.ProviderStatus != "1C400")
            return Task.FromResult(OfferingConfirmation.Unknown);

        return ApplyVerifiedAsync(new OfferingPaidEvidence(original.ChurchId, original.MerchantProfile,
            original.OrderNumber, original.Amount, query.VerifiedCurrency, confirmedAt, IsVerifiedPaid: true), ct);
    }

    /// <summary>驗證本產品只接受伺服器依正式原單主鍵產生的奉獻商戶單格式。</summary>
    internal static bool IsCanonicalOrder(string? orderNumber) =>
        orderNumber is { Length: 36 } && orderNumber.StartsWith("GS2O", StringComparison.Ordinal) &&
        Guid.TryParseExact(orderNumber.AsSpan(4), "N", out var id) && id != Guid.Empty &&
        orderNumber == "GS2O" + id.ToString("N");
}

/// <summary>匿名回跳原單 lookup；教會與原意圖只能由資料端按全域商店原單鍵回傳。</summary>
internal interface IOfferingCallbackOrderLookup
{
    /// <summary>以固定 profile 及銀行已驗證的原商戶單查最多一筆奉獻原案；重複或未發布契約必須拒絕。</summary>
    Task<OfferingCardOrder?> FindCallbackOrderAsync(string merchantProfile, string orderNumber,
        CancellationToken cancellationToken);
}

/// <summary>為 JesusTest 奉獻回跳執行受限 callback、原單查詢及全站併發保護。</summary>
internal sealed class OfferingPaymentCallback(string profile, string shop, int requestsPerMinute,
    IActivationBankQueryCapacity capacity, TimeSpan queryTimeout)
{
    /// <summary>奉獻信用卡固定回跳路徑，與啟用及課程原單彼此分流。</summary>
    internal const string Route = "/api/QPayCard/OfferingReturnUrl";

    private const int MaximumSources = 2048;
    private const int MaximumBodyBytes = 4096;
    private readonly object sourceLock = new();
    private readonly Dictionary<IPAddress, int> sources = new();
    private long windowStarted = Stopwatch.GetTimestamp();

    /// <summary>只在固定 goodshepherd20／JesusTest 設定及原查單依賴齊備時建立服務。</summary>
    internal static void Add(IServiceCollection services, IConfiguration configuration)
    {
        if (!Guid.TryParseExact(configuration["Channels:OrganizationId"], "D", out var organizationId) ||
            organizationId != D365TenantApplicationAccountLookup.TestOrganizationId)
            return;

        var settings = configuration.GetSection("GoodShepherd2:Onboarding:CardReturn");
        var profile = settings["Profile"];
        var merchant = configuration.GetSection("Payment:Profiles:JesusTest");
        var shop = merchant["Credentials:ShopNo"];
        if (!string.Equals(profile, OfferingEndpoints.Profile, StringComparison.Ordinal) ||
            !string.Equals(merchant["Provider"], "Sinopac", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(merchant["Environment"], "Sandbox", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(merchant["Endpoints:ApiBaseUrl"]?.TrimEnd('/'),
                "https://sandbox.sinopac.com/QPay.WebAPI/api", StringComparison.Ordinal) ||
            !IsBoundedValue(shop, 64) || !services.Any(item => item.ServiceType == typeof(IActivationBankQueryCapacity)) ||
            !services.Any(item => item.ServiceType == typeof(IDataverseConnectionManager)) ||
            !services.Any(item => item.ServiceType == typeof(IOfferingAuthorityStore)) ||
            !services.Any(item => item.ServiceType == typeof(IOfferingCallbackOrderLookup)))
            return;

        if (!services.Any(item => item.ServiceType == typeof(IPaymentGateway)))
            services.AddSpeechMessagePayments(configuration.GetSection("Payment"));
        if (!services.Any(item => item.ServiceType == typeof(IPaymentMerchantOrderQueryGateway))) return;

        // 結帳與回跳使用同一個固定沙箱組態；缺少可查同單的權威 gateway 時兩者都不註冊。
        services.TryAddScoped<OfferingCheckout>();
        int limit = ReadLimit(settings["RequestsPerMinute"], defaultValue: 120, maximum: 120);
        int timeoutMilliseconds = ReadLimit(settings["TimeoutMilliseconds"], defaultValue: 15000, maximum: 30000);
        services.TryAddScoped<OfferingCallbackHandler>();
        services.TryAddSingleton(serviceProvider => new OfferingPaymentCallback(profile!, shop!, limit,
            serviceProvider.GetRequiredService<IActivationBankQueryCapacity>(),
            TimeSpan.FromMilliseconds(timeoutMilliseconds)));
    }

    /// <summary>無回跳處理器時固定拒絕；匿名 endpoint 不會因缺 service 落入 503。</summary>
    internal static void Map(IEndpointRouteBuilder endpoints) =>
        endpoints.MapPost(Route, (Delegate)((HttpContext context) =>
            context.RequestServices.GetService<OfferingPaymentCallback>() is { } handler
                ? handler.HandleAsync(context)
                : Task.FromResult<IResult>(Fixed(StatusCodes.Status403Forbidden)))).AllowAnonymous();

    /// <summary>來源守門、固定簽章 parser 與共享容量均先於任何奉獻資料讀寫。</summary>
    internal async Task<IResult> HandleAsync(HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!AllowSource(context.Connection.RemoteIpAddress)) return Fixed(StatusCodes.Status429TooManyRequests);
        if (!context.Request.HasFormContentType || !HasBoundedRequestBody(context))
            return Fixed(StatusCodes.Status403Forbidden);

        IDisposable? permit;
        try
        {
            permit = capacity.TryAcquire();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Report(context, exception, "GoodShepherd2.OfferingReturn.Capacity");
            return Fixed(StatusCodes.Status429TooManyRequests);
        }
        if (permit is null) return Fixed(StatusCodes.Status429TooManyRequests);

        try
        {
            using var deadline = new CancellationTokenSource(queryTimeout);
            using var query = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, deadline.Token);
            return await QueryOriginalAsync(context, query.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException exception)
        {
            Report(context, exception, "GoodShepherd2.OfferingReturn.QueryTimeout");
            return Fixed(StatusCodes.Status202Accepted);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Report(context, exception, "GoodShepherd2.OfferingReturn.Query");
            return Fixed(StatusCodes.Status202Accepted);
        }
        finally
        {
            try
            {
                permit.Dispose();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Report(context, exception, "GoodShepherd2.OfferingReturn.CapacityRelease");
            }
        }
    }

    /// <summary>先解析 PayToken 簽章，再查銀行回傳的原訂單，最後僅查該原單的奉獻分類。</summary>
    private async Task<IResult> QueryOriginalAsync(HttpContext context, CancellationToken ct)
    {
        var form = await context.Request.ReadFormAsync(ct).ConfigureAwait(false);
        if (form.Count is < 2 or > 12 || form.Any(pair => pair.Value.Count != 1 || pair.Value[0] is null) ||
            !form.TryGetValue("ShopNo", out var shops) || shops[0] != shop ||
            !form.TryGetValue("PayToken", out var tokens) || !IsBoundedValue(tokens[0], 256))
            return Fixed(StatusCodes.Status403Forbidden);

        var fields = form.ToDictionary(pair => pair.Key, pair => pair.Value[0]!, StringComparer.OrdinalIgnoreCase);
        var gateway = context.RequestServices.GetRequiredService<IPaymentGateway>();
        var callback = await gateway.ParseCallbackAsync(new PaymentCallbackRequest
        {
            ProfileName = profile,
            ProviderHint = PaymentProviderKind.Sinopac,
            HttpMethod = context.Request.Method,
            ContentType = context.Request.ContentType ?? string.Empty,
            Form = fields
        }, ct).ConfigureAwait(false);
        if (callback.Error.HasError || !IsBoundedValue(callback.ProviderTransactionId, 256))
            return Fixed(StatusCodes.Status403Forbidden);

        var payment = await gateway.QueryPaymentAsync(new PaymentQueryRequest
        {
            ProfileName = profile,
            ProviderHint = PaymentProviderKind.Sinopac,
            ProviderOrderRef = callback.ProviderTransactionId
        }, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (payment.Error.Kind is PaymentErrorKind.NetworkFailure or PaymentErrorKind.ProviderUnavailable)
            return Fixed(StatusCodes.Status202Accepted);
        if (payment.Error.HasError || payment.ProviderData.GetValueOrDefault("shop_no") != shop ||
            payment.ProviderData.GetValueOrDefault("pay_type") != "C" ||
            !OfferingCallbackHandler.IsCanonicalOrder(payment.ProductOrderId))
            return Fixed(StatusCodes.Status403Forbidden);

        var lookup = context.RequestServices.GetRequiredService<IOfferingCallbackOrderLookup>();
        var original = await lookup.FindCallbackOrderAsync(profile, payment.ProductOrderId, ct).ConfigureAwait(false);
        if (original is null) return Fixed(StatusCodes.Status202Accepted);
        if (original.DraftId == Guid.Empty || original.ChurchId == Guid.Empty || original.ContactId == Guid.Empty ||
            original.MerchantProfile != profile || original.OrderNumber != payment.ProductOrderId ||
            original.State != OfferingCardState.Unknown || original.Amount <= 0 ||
            string.IsNullOrWhiteSpace(original.Version))
            return Fixed(StatusCodes.Status202Accepted);

        var result = await context.RequestServices.GetRequiredService<IPaymentMerchantOrderQueryGateway>()
            .QueryByMerchantOrderAsync(new PaymentMerchantOrderQueryRequest(profile, original.OrderNumber,
                "C", new Money(original.Amount, "TWD")), ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (!result.Verified)
            return result.Error.Kind is PaymentErrorKind.SignatureInvalid or PaymentErrorKind.CallbackInvalid
                ? Fixed(StatusCodes.Status403Forbidden)
                : Fixed(StatusCodes.Status202Accepted);

        // 永豐 §8.4 沒有幣別欄，現行 gateway 不會產出可入帳的結果。
        var clock = context.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System;
        await context.RequestServices.GetRequiredService<OfferingCallbackHandler>()
            .ApplyMerchantOrderQueryAsync(original, result, clock.GetUtcNow(), ct).ConfigureAwait(false);
        return Fixed(StatusCodes.Status202Accepted);
    }

    /// <summary>同一個 Host 的來源清冊有固定上限及一分鐘窗，不信任 X-Forwarded-For。</summary>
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
            if (count >= requestsPerMinute || (!existing && sources.Count >= MaximumSources)) return false;
            sources[address] = count + 1;
            return true;
        }
    }

    /// <summary>
    /// 在取得查單名額及讀取表單前，證明 request body 受 4 KiB 上限約束。
    /// 可寫的伺服器 feature 由本 handler 收緊至上限；唯讀或不存在時，只接受已知且不超限的 Content-Length，
    /// 因而拒絕無法界定大小的 chunked body，避免 parser 配置無界 request 資料。
    /// </summary>
    private static bool HasBoundedRequestBody(HttpContext context)
    {
        if (context.Request.ContentLength is > MaximumBodyBytes) return false;

        var feature = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (feature?.MaxRequestBodySize is { } configuredLimit && configuredLimit <= MaximumBodyBytes)
            return true;

        if (feature is { IsReadOnly: false })
        {
            feature.MaxRequestBodySize = MaximumBodyBytes;
            return true;
        }

        return context.Request.ContentLength is { } contentLength && contentLength <= MaximumBodyBytes;
    }

    /// <summary>僅診斷固定 operation，不向 log 或 response 傳入銀行表單值。</summary>
    private static void Report(HttpContext context, Exception exception, string operation) =>
        context.RequestServices.GetRequiredService<ExceptionDiagnostics>().Report(exception, operation,
            context.RequestAborted);

    /// <summary>只接受有限 ASCII shop/token，避免控制字元與未受限資料進入付款 parser。</summary>
    private static bool IsBoundedValue(string? value, int maximum) =>
        value is { Length: > 0 } && value.Length <= maximum &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');

    /// <summary>缺省採限額 120 次／分鐘、15 秒 timeout，無效部署值保持 endpoint 關閉。</summary>
    private static int ReadLimit(string? value, int defaultValue, int maximum) =>
        string.IsNullOrEmpty(value) ? defaultValue :
        int.TryParse(value, System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out var parsed) && parsed is >= 1 && parsed <= maximum
                ? parsed : throw new InvalidOperationException("The offering callback limit is invalid.");

    /// <summary>所有結果共用固定文字，回應不洩漏銀行拒絕、教會、商戶號或 callback token。</summary>
    private static IResult Fixed(int statusCode) =>
        Results.Text("付款結果正在確認。", "text/plain", Encoding.UTF8, statusCode);
}
