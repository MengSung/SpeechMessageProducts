/*
檔案整體說明
目的與定位：提供 G1-1 的受保護申請 correlation 查詢與送件 endpoints，固定掛在 GoodShepherd2 Web Host 與線 A composition root。
主要功能與流程：Add 在主機建置期間拒絕教會與 SpeechMessage Login Channel ID 重複，再註冊 server-owned clock/ID generators/ApplyService/D365 store；Map 發布 GET existing 與 POST apply。每筆 request 先驗證 bearer ID Token 對 server-configured SpeechMessage Login Channel，從官方回應 sub 傳入 Core；本文以 4 KiB 上限及嚴格 JSON 欄位檢查，結果只投影 outcome、correlation、本人案件號或衝突末四碼。配置平台發卡後，只有 POST 初次建立或同本人原表單重送才續送首張卡。
信任與隔離：教會與 SpeechMessage 的 audience 必須是不同 LINE Login Channel，否則拒絕建立 Host；申請及後續啟用入口共用同一驗證方法。從已驗證 Login Channel 與 sub 建立 Data Protection 目的，封裝伺服器產生的 correlation GUID。查詢從受保護標頭恢復同一填寫；送件在讀 D365 前拒絕無效或帳號不符的憑據。期限為 24 小時；憑據不含可直接使用的身分與權限。API 回應不含 TenantApplication、Contact、教會欄位或 SDK 結果。
資源與失敗：ID Token verifier 由 scoped HttpClientFactory owner 持有，endpoint 不處置借入 verifier；讀取的 ArrayPool buffer 在 finally 零化後歸還。D365 store 每操作短命 lease 並確定 Dispose。無效 token 與明確 ApplicationValidationException 回固定 401/400；資料層及其他服務故障保留原 Exception 交 Program 共用 diagnostics，避免同名 ArgumentException 被偽裝成使用者輸入錯誤。caller cancellation 原樣傳遞。
驗證方式：ApplyEndpointTests 以真實 Program.BuildApplication/Kestrel、合成官方驗證回應及 Host-local atomic store 驗證 A/B 身分隔離、同 correlation 重送、並行 duplicate guard、無同意拒絕及匿名 401。離線結果不代表 D365 替代鍵 readback 或 LINE 實機驗收。
*/
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LineMessagingProcessor.AspNetCore.Webhooks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Startup;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>G1-1 API 的固定 DI 與 route 接線；不建立子容器或保存任何申請人狀態。</summary>
internal static class ApplyEndpoints
{
    private const int MaximumBodyBytes = 4096;
    private const string SpeechMessageLoginChannelIdKey = "ThreeProducts:Line:SpeechMessageLogin:ChannelId";
    private const string ConsentVersionKey = "GoodShepherd2:Onboarding:ConsentVersion";
    private const string CorrelationHeader = "X-Application-Correlation";
    private const int MaximumCorrelationLength = 256;

    /// <summary>在受信任 Program builder 註冊預設 D365 store 與無狀態 Core service；測試可先注入 Host-local fake。</summary>
    public static void Add(WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var churchLoginChannelId = builder.Configuration["Liff:LoginChannelId"];
        var speechMessageLoginChannelId = builder.Configuration[SpeechMessageLoginChannelIdKey];
        if (!string.IsNullOrEmpty(churchLoginChannelId) && !string.IsNullOrEmpty(speechMessageLoginChannelId) &&
            string.Equals(churchLoginChannelId, speechMessageLoginChannelId, StringComparison.Ordinal))
            throw new InvalidOperationException("Church and SpeechMessage Login Channel audiences must be distinct.");

        var services = builder.Services;
        services.AddDataProtection();
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.TryAddSingleton<IOnboardingClock, HostOnboardingClock>();
        services.TryAddSingleton<ICorrelationIdGenerator, RandomCorrelationIdGenerator>();
        services.TryAddSingleton<ICaseNumberGenerator, CaseNumberGenerator>();
        services.TryAddSingleton<ITenantApplicationStore, D365TenantApplicationStore>();
        services.TryAddSingleton(provider => new ApplyService(
            provider.GetRequiredService<ITenantApplicationStore>(),
            provider.GetRequiredService<IOnboardingClock>(),
            provider.GetRequiredService<ICorrelationIdGenerator>(),
            provider.GetRequiredService<ICaseNumberGenerator>(),
            GoodShepherd2Product.Name,
            builder.Configuration[ConsentVersionKey] ?? "v1"));
    }

    /// <summary>映射具明確 HTTP 動詞的 API route；登入政策由 endpoint 內 official ID Token 驗證 enforce。</summary>
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapGet("/api/onboarding/apply/existing", FindExistingAsync);
        endpoints.MapPost("/api/onboarding/apply", SubmitAsync);
    }

    /// <summary>為已驗證的申請人簽發或恢復表單識別；其他帳號的憑據視同新表單且不查資料庫。</summary>
    private static async Task<IResult> FindExistingAsync(HttpContext context, IConfiguration configuration,
        LiffIdTokenVerifier verifier, ApplyService applyService, IDataProtectionProvider protection)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        var identityResult = await VerifyApplicantAsync(context, configuration, verifier).ConfigureAwait(false);
        if (identityResult.Result is not null) return identityResult.Result;

        try
        {
            var protector = CreateCorrelationProtector(protection, identityResult);
            var values = context.Request.Headers[CorrelationHeader];
            var credential = values.Count == 1 ? values[0] : null;
            if (!TryReadCorrelation(protector, credential, out var correlationId))
                return ProjectNoExistingApplication(protector.Protect(
                    applyService.IssueCorrelationId().ToString("D"), TimeSpan.FromHours(24)));

            var result = await applyService.FindExistingAsync(identityResult.Identity!.UserId,
                correlationId, context.RequestAborted).ConfigureAwait(false);
            return Project(result, credential!);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            context.RequestServices.GetRequiredService<ExceptionDiagnostics>()
                .Report(exception, "GoodShepherd2.Onboarding.Apply.Existing", context.RequestAborted);
            throw;
        }
    }

    /// <summary>先驗官方 ID Token，再嚴格讀有限 body，避免未驗證呼叫者觸發 D365 查詢或收到申請資訊。</summary>
    private static async Task<IResult> SubmitAsync(HttpContext context, IConfiguration configuration,
        LiffIdTokenVerifier verifier, ApplyService applyService, IDataProtectionProvider protection)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        var identityResult = await VerifyApplicantAsync(context, configuration, verifier).ConfigureAwait(false);
        if (identityResult.Result is not null) return identityResult.Result;

        SubmissionRequest? request;
        try { request = await ReadSubmissionAsync(context.Request, context.RequestAborted).ConfigureAwait(false); }
        catch (JsonException) { return Results.StatusCode(StatusCodes.Status400BadRequest); }
        catch (InvalidDataException) { return Results.StatusCode(StatusCodes.Status400BadRequest); }
        if (request is null)
            return Results.StatusCode(StatusCodes.Status400BadRequest);

        try
        {
            var protector = CreateCorrelationProtector(protection, identityResult);
            if (!TryReadCorrelation(protector, request.Correlation, out var correlationId))
                return Results.StatusCode(StatusCodes.Status400BadRequest);

            var submission = new ApplicationSubmission(request.OrganizationName!, request.OrganizationAddress!,
                request.EstimatedMemberCount, request.TaxId, request.RegistrationNumber,
                request.ContactName!, request.ContactPhone!, request.ContactEmail, request.ConsentAccepted);
            string applicantId = identityResult.Identity!.UserId;
            var result = await applyService.ApplyAsync(applicantId, correlationId, submission, context.RequestAborted)
                .ConfigureAwait(false);
            if ((result.Outcome is ApplyOutcome.Created or ApplyOutcome.AlreadySubmitted) &&
                context.RequestServices.GetService<InitialReviewNotification>() is { } notification)
            {
                await notification.SendForSubmissionAsync(context.RequestServices.GetRequiredService<ITenantApplicationStore>(),
                    result, applicantId, context.RequestAborted).ConfigureAwait(false);
            }
            return Project(result, request.Correlation);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { throw; }
        catch (ApplicationValidationException)
        {
            return Results.StatusCode(StatusCodes.Status400BadRequest);
        }
        catch (Exception exception)
        {
            context.RequestServices.GetRequiredService<ExceptionDiagnostics>()
                .Report(exception, "GoodShepherd2.Onboarding.Apply.Submit", context.RequestAborted);
            throw;
        }
    }

    /// <summary>以部署中的 SpeechMessage Login Channel 驗證每筆 ID Token；不存在時拒絕服務而不改用其他 Channel。</summary>
    internal static async Task<ApplicantIdentityResult> VerifyApplicantAsync(HttpContext context,
        IConfiguration configuration, LiffIdTokenVerifier verifier)
    {
        var authorization = context.Request.Headers.Authorization;
        if (authorization.Count != 1 || authorization[0] is not { } header ||
            !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return new(null, Results.Unauthorized());
        var token = header[7..];
        if (token.Length is 0 or > 16384 || token.Any(character => character <= ' ' || character > '~' || character == ','))
            return new(null, Results.Unauthorized());
        var loginChannelId = configuration[SpeechMessageLoginChannelIdKey];
        if (!IsChannelId(loginChannelId)) return new(null, Results.StatusCode(StatusCodes.Status503ServiceUnavailable));
        try
        {
            var identity = await verifier.VerifyAsync(token, loginChannelId!, context.RequestAborted).ConfigureAwait(false);
            return new(identity, null, loginChannelId);
        }
        catch (LiffVerificationException exception) when (!exception.IsServiceFailure)
        {
            return new(null, Results.Unauthorized());
        }
        catch (LiffVerificationException exception)
        {
            ExceptionDispatchInfo.Capture(exception.InnerException ?? exception).Throw();
            throw;
        }
    }

    /// <summary>以固定公開欄位白名單建立 Core 輸入；多餘、重複或型別不符欄位不進入送件服務。</summary>
    private static async Task<SubmissionRequest?> ReadSubmissionAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        if (!System.Net.Http.Headers.MediaTypeHeaderValue.TryParse(request.ContentType, out var contentType) ||
            !string.Equals(contentType.MediaType, "application/json", StringComparison.OrdinalIgnoreCase) ||
            request.ContentLength > MaximumBodyBytes) return null;

        var buffer = ArrayPool<byte>.Shared.Rent(MaximumBodyBytes + 1);
        try
        {
            var length = 0;
            while (length < MaximumBodyBytes + 1)
            {
                var read = await request.Body.ReadAsync(buffer.AsMemory(length, MaximumBodyBytes + 1 - length),
                    cancellationToken).ConfigureAwait(false);
                if (read == 0) break;
                length += read;
            }
            if (length > MaximumBodyBytes) return null;
            using var document = JsonDocument.Parse(buffer.AsMemory(0, length),
                new JsonDocumentOptions { MaxDepth = 4, AllowDuplicateProperties = false });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            var requestValues = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var property in root.EnumerateObject())
            {
                if (!SubmissionProperties.Contains(property.Name) || !requestValues.TryAdd(property.Name, property.Value))
                    return null;
            }
            if (!RequiredSubmissionProperties.All(requestValues.ContainsKey) || requestValues.Count > SubmissionProperties.Count ||
                !TryString(requestValues, "correlationId", out var correlation) ||
                !TryString(requestValues, "organizationName", out var organizationName) ||
                !TryString(requestValues, "organizationAddress", out var organizationAddress) ||
                requestValues["estimatedMemberCount"].ValueKind != JsonValueKind.Number ||
                !requestValues["estimatedMemberCount"].TryGetInt32(out var estimatedMemberCount) ||
                !TryOptionalString(requestValues, "taxId", out var taxId) ||
                !TryOptionalString(requestValues, "registrationNumber", out var registrationNumber) ||
                !TryString(requestValues, "contactName", out var contactName) ||
                !TryString(requestValues, "contactPhone", out var contactPhone) ||
                !TryOptionalString(requestValues, "contactEmail", out var contactEmail) ||
                requestValues["consentAccepted"].ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return null;

            return new SubmissionRequest(correlation, organizationName, organizationAddress,
                estimatedMemberCount, taxId, registrationNumber, contactName, contactPhone,
                contactEmail, requestValues["consentAccepted"].GetBoolean());
        }
        finally
        {
            CryptographicOperations.ZeroMemory(buffer.AsSpan(0, MaximumBodyBytes + 1));
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>確認必填字串確為 JSON string，不接受數字、陣列或自動字串化。</summary>
    private static bool TryString(Dictionary<string, JsonElement> values, string name, out string value)
    {
        value = string.Empty;
        if (!values.TryGetValue(name, out var element) || element.ValueKind != JsonValueKind.String ||
            element.GetString() is not { } text) return false;
        value = text;
        return true;
    }

    /// <summary>選填字串只接受 null 或 JSON string，保留 Core service 執行欄位長度與格式驗證。</summary>
    private static bool TryOptionalString(Dictionary<string, JsonElement> values, string name, out string? value)
    {
        value = null;
        if (!values.TryGetValue(name, out var element)) return false;
        if (element.ValueKind == JsonValueKind.Null) return true;
        if (element.ValueKind != JsonValueKind.String) return false;
        value = element.GetString();
        return true;
    }

    /// <summary>有限結果投影不序列化 null 案件欄位，避免其他申請人的案件資訊存在於 JSON shape。</summary>
    private static IResult Project(ApplyResult result, string credential)
    {
        var payload = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["outcome"] = result.Outcome.ToString(),
            ["correlationId"] = credential
        };
        if (result.CaseNumber is not null) payload["caseNumber"] = result.CaseNumber;
        if (result.MaskedCaseSuffix is not null) payload["maskedCaseSuffix"] = result.MaskedCaseSuffix;
        return Results.Json(payload);
    }

    /// <summary>建立沒有本人既有案件的最小回應；不包含任何案件資料或前一位申請人的 correlation。</summary>
    private static IResult ProjectNoExistingApplication(string credential) => Results.Json(
        new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["outcome"] = ApplyOutcome.NoExistingApplication.ToString(),
            ["correlationId"] = credential
        });

    /// <summary>每次驗證後用產品、用途版本、Channel 與 sub 隔離保護範圍，僅借用 Host 持有的金鑰環。</summary>
    private static ITimeLimitedDataProtector CreateCorrelationProtector(IDataProtectionProvider provider,
        ApplicantIdentityResult identity) => provider.CreateProtector("GoodShepherd2.Onboarding.Correlation.v1",
            identity.LoginChannelId!, identity.Identity!.UserId).ToTimeLimitedDataProtector();

    /// <summary>拒絕非產品簽發或過期資料；只將驗證後的 GUID 交給 Core，從不儲存憑據原文。</summary>
    private static bool TryReadCorrelation(ITimeLimitedDataProtector protector, string? credential, out Guid correlation)
    {
        correlation = Guid.Empty;
        if (credential is not { Length: >= 1 and <= MaximumCorrelationLength } ||
            credential.Any(character => character is not (>= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_')))
            return false;
        try
        {
            return Guid.TryParseExact(protector.Unprotect(credential), "D", out correlation) && correlation != Guid.Empty;
        }
        catch (CryptographicException) { return false; }
    }

    /// <summary>Channel ID 僅接受有界 ASCII 數字，讀自受信任部署設定而不是 request。</summary>
    private static bool IsChannelId(string? value) => value is { Length: >= 1 and <= 20 } &&
        value.All(character => character is >= '0' and <= '9');

    private static readonly HashSet<string> SubmissionProperties = new(StringComparer.Ordinal)
    {
        "correlationId", "organizationName", "organizationAddress", "estimatedMemberCount",
        "taxId", "registrationNumber", "contactName", "contactPhone", "contactEmail",
        "consentAccepted", "applicantLineUserId"
    };
    private static readonly string[] RequiredSubmissionProperties =
    [
        "correlationId", "organizationName", "organizationAddress", "estimatedMemberCount",
        "taxId", "registrationNumber", "contactName", "contactPhone", "contactEmail", "consentAccepted"
    ];

    /// <summary>一次 parsing 成功的 detached HTTP 候選，不含 ID Token、sub、租戶或 SDK 物件。</summary>
    private sealed record SubmissionRequest(string Correlation, string? OrganizationName,
        string? OrganizationAddress, int EstimatedMemberCount, string? TaxId, string? RegistrationNumber,
        string? ContactName, string? ContactPhone, string? ContactEmail, bool ConsentAccepted);

    /// <summary>同時回傳驗證身分或已完成的有限拒絕 response，呼叫端不得保留至其他 request。</summary>
    internal sealed record ApplicantIdentityResult(LiffIdentity? Identity, IResult? Result, string? LoginChannelId = null);

    /// <summary>借用 Host TimeProvider，回傳服務端 UTC，不自行建立 timer 或保存 request 值。</summary>
    private sealed class HostOnboardingClock(TimeProvider timeProvider) : IOnboardingClock
    {
        /// <summary>讀取目前 UTC instant；Core 再拒絕非 UTC Kind。</summary>
        public DateTime UtcNow => timeProvider.GetUtcNow().UtcDateTime;
    }

    /// <summary>由伺服器密碼學 GUID API 建立每次表單 correlation，不保留或快取呼叫者資料。</summary>
    private sealed class RandomCorrelationIdGenerator : ICorrelationIdGenerator
    {
        /// <summary>回傳新的隨機 GUID。</summary>
        public Guid Create() => Guid.NewGuid();
    }

    /// <summary>以 UTC 時間及不可預測隨機尾碼建立有界案件號，不含組織名或個人識別值。</summary>
    private sealed class CaseNumberGenerator : ICaseNumberGenerator
    {
        /// <summary>產生格式固定且 invariant 的正式案件編號。</summary>
        public string Create(DateTime utcNow)
        {
            Span<char> identifier = stackalloc char[32];
            if (!Guid.NewGuid().TryFormat(identifier, out var written, "N") || written != identifier.Length)
                throw new InvalidOperationException("Case number generation failed.");
            return "GS2-" + utcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + "-" + new string(identifier[..8]);
        }
    }
}
