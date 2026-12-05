/*
 * 檔案整體說明
 * 目的與定位：處理 CX-004／005／011 的好牧人 2.0 匿名信用卡回跳。只有固定的測試商店可呼叫 F10 唯讀查詢。
 * 主要流程：以伺服器連線位址扣取來源額度，驗證小型表單後以全站查詢額度與單次期限執行 §8.5。瀏覽器資料僅作查詢線索。
 * 信任與隔離：不接受轉送標頭自報來源。單一 Host 共享純計數，至多保留 2,048 個來源；在下一個計數視窗的首個呼叫或 Host 停止時釋放。表單及 PayToken 只留在當次請求。
 * 失敗與生命週期：超限立即拒絕且無等待佇列。借入查詢排空後歸還跨程序額度，意外退出後保留標記，並確實處置期限與合併取消。銀行簽章或關聯不足時拒絕。§8.5 的金額投影不作幣別證據。缺權威幣別時保持零付款或名額寫入。試用綁卡須通過 F10 原 BindNo 驗證，使用同一個資源上限。Kestrel 合成案例驗收本文、限額、逾時與固定回應。
 */
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Net.Http.Headers;
using SpeechMessage.Payments.Abstractions;
using SpeechMessage.Payments.DependencyInjection;
using SpeechMessage.Payments.Models;
using SpeechMessageProducts.GoodShepherd.Core.Activation;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>以 Host 擁有的有限來源計數及同站跨程序查詢名額保護銀行回跳，保留無權威幣別的未知結果。</summary>
internal sealed class ActivationCardReturn(string profile, string shop, int requestsPerMinute, IActivationBankQueryCapacity capacity,
    TimeSpan queryTimeout)
{
    /// <summary>C-045 核定的唯一匿名付款回跳路徑。</summary>
    internal const string Route = "/api/QPayCard/QPayReturnUrl";

    private const string Section = "GoodShepherd2:Onboarding:CardReturn";
    private const string SandboxApi = "https://sandbox.sinopac.com/QPay.WebAPI/api";
    private const int MaximumSources = 2048;
    private const int MaximumBodyBytes = 4096;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly IActivationBankQueryCapacity queryCapacity = capacity;
    private readonly object sourceLock = new();
    private readonly Dictionary<IPAddress, int> sources = new();
    private long windowStarted = Stopwatch.GetTimestamp();

    /// <summary>只有固定永豐沙箱與部署確認的共享額度齊備才登錄。離線 Host 可明確注入替身，部署缺設定時固定拒絕。</summary>
    internal static void Add(WebApplicationBuilder builder)
    {
        var settings = builder.Configuration.GetSection(Section);
        var profile = settings["Profile"];
        if (string.IsNullOrWhiteSpace(profile)) return;
        var localCapacity = builder.Services.Any(descriptor => descriptor.ServiceType == typeof(IActivationBankQueryCapacity));
        if (!localCapacity && !string.Equals(settings["SharedQueryCapacityReady"], "true", StringComparison.Ordinal))
            return;
        if (profile.Length > 64 || profile.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_')))
            throw new InvalidOperationException("The activation callback profile name is invalid.");

        var merchant = builder.Configuration.GetSection("Payment:Profiles:" + profile);
        var shop = merchant["Credentials:ShopNo"];
        if (!string.Equals(merchant["Provider"], "Sinopac", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(merchant["Environment"], "Sandbox", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(merchant["Endpoints:ApiBaseUrl"]?.TrimEnd('/'), SandboxApi, StringComparison.Ordinal) ||
            !IsCallbackValue(shop, 64))
            throw new InvalidOperationException("Activation callback requires the fixed Sinopac sandbox.");

        var requests = ReadLimit(settings, "RequestsPerMinute", 120);
        var concurrent = ReadLimit(settings, "ConcurrentQueries", 32);
        var timeout = ReadLimit(settings, "TimeoutMilliseconds", 15000);
        if (!builder.Services.Any(descriptor => descriptor.ServiceType == typeof(IPaymentGateway)))
            builder.Services.AddSpeechMessagePayments(builder.Configuration.GetSection("Payment"));
        builder.Services.TryAddSingleton<IActivationBankQueryCapacity>(_ => new ActivationBankQueryCapacity(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "SpeechMessage", "limits", "GoodShepherd2Test", "card-query"), concurrent));
        builder.Services.AddSingleton(services => new ActivationCardReturn(profile, shop!, requests,
            services.GetRequiredService<IActivationBankQueryCapacity>(), TimeSpan.FromMilliseconds(timeout)));
        AddTrialBinding(builder, settings["TrialReturnUrl"], profile);
        ActivationPaymentHosting.Add(builder, profile);
    }

    /// <summary>綁卡僅在已核定測試組織與測試站回跳明確設定時登錄。資料庫仍在每次操作重驗組織和教會。</summary>
    private static void AddTrialBinding(WebApplicationBuilder builder, string? returnUrl, string profile)
    {
        if (string.IsNullOrEmpty(returnUrl)) return;
        var options = builder.Configuration.GetSection("GoodShepherd2:Onboarding:Activation");
        if (!string.Equals(returnUrl, ActivationPaymentHosting.ReturnEndpoint, StringComparison.Ordinal) ||
            !Guid.TryParseExact(builder.Configuration["Channels:OrganizationId"], "D", out var organizationId) ||
            organizationId != D365TenantApplicationAccountLookup.TestOrganizationId ||
            !bool.TryParse(options["RequireCardBinding"], out var required) || !required ||
            !int.TryParse(options["TrialDays"], NumberStyles.None, CultureInfo.InvariantCulture, out var trialDays) ||
            trialDays is < 1 or > 30 ||
            !Uri.TryCreate(options["CheckoutOrigin"], UriKind.Absolute, out var checkoutOrigin) ||
            checkoutOrigin is not { Scheme: "https", IsDefaultPort: true, HostNameType: UriHostNameType.Dns,
                PathAndQuery: "/", UserInfo.Length: 0, Fragment.Length: 0 })
            throw new InvalidOperationException("Activation trial requires complete test deployment settings.");

        builder.Services.TryAddScoped<D365ActivationIntentStore>();
        builder.Services.TryAddScoped<IActivationIntentStore>(services => services.GetRequiredService<D365ActivationIntentStore>());
        builder.Services.TryAddScoped<IActivationTrialStageStore>(services => services.GetRequiredService<D365ActivationIntentStore>());
        builder.Services.TryAddScoped(services => new ActivationTrialSubmission(
            services.GetRequiredService<IActivationTrialStageStore>(), services.GetRequiredService<IPaymentGateway>(),
            profile, new Uri(returnUrl, UriKind.Absolute), checkoutOrigin, trialDays));
    }

    /// <summary>只映射信用卡 POST。原訂單不足以確認付款時維持未知，已驗原綁卡可接續其試用提交階段。</summary>
    internal static void Map(IEndpointRouteBuilder endpoints) =>
        endpoints.MapPost(Route, (Delegate)HandleAsync).AllowAnonymous();

    /// <summary>匿名拒絕、逾時與通過初步查證均使用固定文字及禁止快取。未驗證的回跳不改產品資料。</summary>
    private static async Task<IResult> HandleAsync(HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        var handler = context.RequestServices.GetService<ActivationCardReturn>();
        if (handler is null) return Respond(StatusCodes.Status403Forbidden);
        if (!handler.AllowSource(context.Connection.RemoteIpAddress)) return Respond(StatusCodes.Status429TooManyRequests);

        var ct = context.RequestAborted;
        string? hint = await handler.ReadHintAsync(context.Request, ct).ConfigureAwait(false);
        if (hint is null) return Respond(StatusCodes.Status403Forbidden);
        IDisposable? permit;
        try
        {
            permit = handler.queryCapacity.TryAcquire();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            context.RequestServices.GetRequiredService<ExceptionDiagnostics>()
                .Report(exception, "GoodShepherd2.ActivationCardReturn.Capacity");
            return Respond(StatusCodes.Status429TooManyRequests);
        }
        if (permit is null) return Respond(StatusCodes.Status429TooManyRequests);
        try
        {
            return Respond(await handler.QueryAsync(context, hint, ct).ConfigureAwait(false));
        }
        finally
        {
            try { permit.Dispose(); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                context.RequestServices.GetRequiredService<ExceptionDiagnostics>()
                    .Report(exception, "GoodShepherd2.ActivationCardReturn.CapacityRelease");
            }
        }
    }

    /// <summary>在單一短鎖內更新有界來源清冊。來源缺失使用同一固定桶，避免被當作不限額。</summary>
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

            var existing = sources.TryGetValue(address, out int used);
            if (used >= requestsPerMinute || (!existing && sources.Count >= MaximumSources)) return false;
            sources[address] = used + 1;
            return true;
        }
    }

    /// <summary>使用固定商店向 F10 借用已驗簽的查詢。網路不確定保留未知，無簽章或不相符回應直接拒絕。</summary>
    private async Task<int> QueryAsync(HttpContext context, string hint, CancellationToken ct)
    {
        using var deadline = new CancellationTokenSource(queryTimeout);
        using var query = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
        try
        {
            // 回跳 QueryString 只是程序分流與原單查找提示，不能替代同商店／原綁卡的銀行驗證。
            if (context.Request.Query.TryGetValue(ActivationTrialSubmission.OrderHint, out var originalOrders))
            {
                if (originalOrders.Count != 1 || originalOrders[0] is not { Length: 32 } order ||
                    context.RequestServices.GetService<ActivationTrialSubmission>() is not { } trial)
                    return StatusCodes.Status403Forbidden;
                var accepted = await trial.ConfirmBindingAsync(order, hint, query.Token).ConfigureAwait(false);
                query.Token.ThrowIfCancellationRequested();
                return accepted ? StatusCodes.Status202Accepted : StatusCodes.Status403Forbidden;
            }

            var result = await context.RequestServices.GetRequiredService<IPaymentGateway>().QueryPaymentAsync(
                new PaymentQueryRequest
                {
                    ProfileName = profile,
                    ProviderHint = PaymentProviderKind.Sinopac,
                    ProviderOrderRef = hint
                }, query.Token).ConfigureAwait(false);
            query.Token.ThrowIfCancellationRequested();
            if (result.Error.Kind is PaymentErrorKind.NetworkFailure or PaymentErrorKind.ProviderUnavailable)
                return StatusCodes.Status202Accepted;
            if (result.Error.HasError || result.ProviderData.GetValueOrDefault("shop_no") != shop ||
                result.ProviderData.GetValueOrDefault("pay_type") != "C" || !IsCallbackValue(result.ProductOrderId, 100))
                return StatusCodes.Status403Forbidden;

            // 此處 §8.5 只證明簽章及固定商店，原單查詢另驗金額與幣別。
            if (context.RequestServices.GetService<ActivationOriginalOrderQuery>() is { } originals &&
                context.RequestServices.GetService<IActivationIntentStore>() is { } store &&
                context.RequestServices.GetService<ActivationCallbackHandler>() is { } activation)
            {
                var validation = await originals.ValidateReturnAsync(store, result, query.Token).ConfigureAwait(false);
                query.Token.ThrowIfCancellationRequested();
                if (!validation.Accepted) return StatusCodes.Status403Forbidden;
                if (validation.Payment is { } evidence && validation.Intent is { } intent)
                    await activation.HandleConfirmedAsync(evidence, query.Token, intent).ConfigureAwait(false);
            }
            return StatusCodes.Status202Accepted;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            return StatusCodes.Status202Accepted;
        }
        catch (Exception exception) when (exception is not OperationCanceledException && !ct.IsCancellationRequested)
        {
            // 銀行相依可能在逾時後才結束。當次錯誤交統一診斷，對外只回固定文字。
            context.RequestServices.GetRequiredService<ExceptionDiagnostics>()
                .Report(exception, "GoodShepherd2.ActivationCardReturn.Query", ct);
            return StatusCodes.Status202Accepted;
        }
    }

    /// <summary>用有界 request-local 緩衝讀取唯一 ShopNo／PayToken。長度、媒體類型或欄位歧義均拒絕。</summary>
    private async Task<string?> ReadHintAsync(HttpRequest request, CancellationToken ct)
    {
        if (request.ContentLength is > MaximumBodyBytes ||
            !MediaTypeHeaderValue.TryParse(request.ContentType, out var mediaType) ||
            !string.Equals(mediaType.MediaType.Value, "application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase))
            return null;

        var bytes = new byte[MaximumBodyBytes + 1];
        try
        {
            int count = 0;
            while (count < bytes.Length)
            {
                int read = await request.Body.ReadAsync(bytes.AsMemory(count), ct).ConfigureAwait(false);
                if (read == 0) break;
                count += read;
            }
            if (count > MaximumBodyBytes) return null;

            var fields = QueryHelpers.ParseQuery(StrictUtf8.GetString(bytes, 0, count));
            if (!fields.TryGetValue("ShopNo", out var shops) || shops.Count != 1 || shops[0] != shop ||
                !fields.TryGetValue("PayToken", out var tokens) || tokens.Count != 1 || !IsCallbackValue(tokens[0], 256))
                return null;
            return tokens[0];
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
        finally
        {
            Array.Clear(bytes);
        }
    }

    /// <summary>只接受無空白、無控制字元且長度有限的銀行識別。</summary>
    private static bool IsCallbackValue(string? value, int maximum) =>
        value is { Length: > 0 } && value.Length <= maximum && !value.Any(c => char.IsControl(c) || char.IsWhiteSpace(c));

    /// <summary>啟動時要求明確的正整數限制，並限制可配置的最大資源容量。</summary>
    private static int ReadLimit(IConfigurationSection settings, string key, int maximum) =>
        int.TryParse(settings[key], NumberStyles.None, CultureInfo.InvariantCulture, out int limit) && limit >= 1 && limit <= maximum
            ? limit : throw new InvalidOperationException("An activation callback resource limit is invalid.");

    /// <summary>各結果皆回同一個不可區分商店、交易或查詢錯誤的公開文字。</summary>
    private static IResult Respond(int statusCode) =>
        Results.Text("付款結果正在確認。", "text/plain", Encoding.UTF8, statusCode);
}
