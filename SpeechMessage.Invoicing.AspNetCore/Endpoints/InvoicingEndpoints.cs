/*
檔案整體說明
目的與定位：提供電子發票共通層 E6 的最小 ASP.NET Core 後台 API，將主機驗證、賣方解析與核心查詢服務串接。
主要功能與流程：每個路由先透過 host-owned IInvoicingCallerScope 取得驗證身分，再由 ISellerResolver 解析唯一賣方；僅在成功解析後才取用 query、timeline、pending、health 或 buyer-preference service。回應採白名單 DTO，例外轉成無本文 500 並將真實 Exception 傳給共用診斷入口。偏好參照只可由 host-owned IInvoicingBuyerReferenceProvider 從已驗證 principal 派生，絕不接受 body、query string 或任意 header 的參照作授權。
使用邊界與維護：端點不保存 HttpContext、Session、身分、秘密、SQL 連線或可變跨請求狀態；賣方授權只由主機提供，無 caller 或無 seller 一律 401 且不呼叫資料服務。買方個資只在輸入與核心持久化流程短暫使用，偏好回應只含遮罩值；任何 DTO 都不得加入 credential、AppId、API key 或完整買方資料。使用 DefaultHttpContext 測試路由以避免新增套件，確認未授權零資料呼叫、成功／錯誤 DTO 不洩漏金絲雀及取消／資源責任。
*/
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Models;
using SpeechMessage.Invoicing.Services;
using SpeechMessage.Invoicing.Sellers;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessage.Invoicing.AspNetCore.Endpoints;

/// <summary>由產品 Host 根據已驗證 principal 產生買受人穩定 opaque 參照的邊界。</summary>
/// <remarks>實作不得讀取 request body、query、可任意指定的 header 或 SellerId 來代表使用者身分。</remarks>
public interface IInvoicingBuyerReferenceProvider
{
    /// <summary>依 host 驗證的 caller 和 principal 導出當前買受人的定位參照；缺少穩定主體時回空值。</summary>
    /// <param name="context">當前 HTTP 呼叫；僅此方法可讀取 host 驗證的 principal。</param>
    /// <param name="caller">由 IInvoicingCallerScope 取得的已驗證 caller。</param>
    /// <param name="cancellationToken">取消主體參照解析。</param>
    /// <returns>不可逆且有界的 opaque 參照，或無法證明時的空值。</returns>
    ValueTask<string?> GetVerifiedBuyerReferenceAsync(HttpContext context, InvoicingCaller caller,
        CancellationToken cancellationToken);
}

/// <summary>不含買方敏感資料的發票清單回應。</summary>
/// <param name="Items">已驗證唯一穩定 ID 並投影的發票列。</param>
/// <param name="TotalCount">符合授權賣方範圍的總數。</param>
/// <param name="NextBeforeCreatedAtUtc">下一頁 keyset 時間。</param>
/// <param name="NextBeforeInvoiceId">下一頁 keyset 發票 ID。</param>
public sealed record InvoiceListResponse(IReadOnlyList<InvoiceListItem> Items, int TotalCount,
    DateTimeOffset? NextBeforeCreatedAtUtc, Guid? NextBeforeInvoiceId);

/// <summary>只返回持久化時間軸證據，不補造缺少的流程事件。</summary>
/// <param name="InvoiceId">同賣方的持久發票 ID。</param>
/// <param name="HasEvidence">是否存在至少一筆持久事件。</param>
/// <param name="Events">依時間及證據鍵穩定排序的事件。</param>
public sealed record InvoiceTimelineResponse(Guid InvoiceId, bool HasEvidence,
    IReadOnlyList<InvoiceTimelineEvidence> Events);

/// <summary>不含買方或秘密值的待處理清單回應。</summary>
/// <param name="Items">穩定 row ID 的固定類別待辦列。</param>
/// <param name="TotalCount">符合完整賣方範圍的待辦數。</param>
/// <param name="NextBeforeOccurredAtUtc">下一頁 keyset 時間。</param>
/// <param name="NextBeforeWorkItemId">下一頁 keyset 排序 ID。</param>
/// <param name="NextBeforeKind">下一頁 keyset 分類。</param>
/// <param name="NextBeforeStableRowId">下一頁 keyset 持久 row ID。</param>
public sealed record PendingWorkResponse(IReadOnlyList<PendingWorkItem> Items, int TotalCount,
    DateTimeOffset? NextBeforeOccurredAtUtc, Guid? NextBeforeWorkItemId,
    PendingWorkKind? NextBeforeKind, Guid? NextBeforeStableRowId);

/// <summary>明確授權並映射電子發票清單、時間軸、健康及待處理路由。</summary>
public static class InvoicingEndpoints
{
    /// <summary>在 /invoicing 下建立最小 API；未解析賣方前任何 handler 都不取用資料服務。</summary>
    /// <param name="endpoints">由 ASP.NET Host 擁有的路由註冊器。</param>
    /// <returns>方便組合根繼續註冊的路由建構器。</returns>
    public static RouteGroupBuilder MapInvoicingEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var group = endpoints.MapGroup("/invoicing");
        group.MapGet("/invoices", (Delegate)ListInvoicesAsync);
        group.MapGet("/invoices/{invoiceId:guid}/timeline", (Delegate)GetTimelineAsync);
        group.MapGet("/health", (Delegate)GetHealthAsync);
        group.MapGet("/pending", (Delegate)ListPendingAsync);
        group.MapGet("/buyer-preference", (Delegate)GetBuyerPreferenceAsync);
        group.MapPut("/buyer-preference", (Delegate)SaveBuyerPreferenceAsync);
        return group;
    }

    /// <summary>先驗證 caller 與賣方，再以 keyset 參數讀取同賣方頁面。</summary>
    private static async Task<IResult> ListInvoicesAsync(HttpContext context, int pageSize = 50,
        DateTimeOffset? beforeCreatedAtUtc = null, Guid? beforeInvoiceId = null)
    {
        try
        {
            var authorized = await ResolveAsync(context).ConfigureAwait(false);
            if (authorized is null) return Results.StatusCode(StatusCodes.Status401Unauthorized);
            var service = context.RequestServices.GetRequiredService<InvoiceQueryService>();
            var page = await service.ListAsync(authorized.Profile.Scope,
                new InvoiceQuery(beforeCreatedAtUtc, beforeInvoiceId, pageSize), context.RequestAborted)
                .ConfigureAwait(false);
            return Results.Ok(new InvoiceListResponse(page.Items, page.TotalCount,
                page.NextBeforeCreatedAtUtc, page.NextBeforeInvoiceId));
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception failure)
        {
            return ReportFailure(failure, "Invoicing.Api.ListInvoices");
        }
    }

    /// <summary>只回傳同賣方已持久化事件；沒有可讀取證據時仍不暴露其他賣方是否存在。</summary>
    private static async Task<IResult> GetTimelineAsync(HttpContext context, Guid invoiceId)
    {
        try
        {
            var authorized = await ResolveAsync(context).ConfigureAwait(false);
            if (authorized is null) return Results.StatusCode(StatusCodes.Status401Unauthorized);
            var service = context.RequestServices.GetRequiredService<InvoiceTimelineService>();
            var timeline = await service.GetAsync(authorized.Profile.Scope, invoiceId, context.RequestAborted)
                .ConfigureAwait(false);
            return Results.Ok(new InvoiceTimelineResponse(timeline.InvoiceId, timeline.HasEvidence, timeline.Events));
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception failure)
        {
            return ReportFailure(failure, "Invoicing.Api.GetTimeline");
        }
    }

    /// <summary>依目前已驗證賣方取得安全健康摘要。</summary>
    private static async Task<IResult> GetHealthAsync(HttpContext context)
    {
        try
        {
            var authorized = await ResolveAsync(context).ConfigureAwait(false);
            if (authorized is null) return Results.StatusCode(StatusCodes.Status401Unauthorized);
            var service = context.RequestServices.GetRequiredService<InvoicingHealthService>();
            return Results.Ok(await service.GetAsync(authorized.Profile.Scope, context.RequestAborted).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception failure)
        {
            return ReportFailure(failure, "Invoicing.Api.GetHealth");
        }
    }

    /// <summary>依完整賣方範圍及持久排序鍵分頁讀取待處理工作。</summary>
    private static async Task<IResult> ListPendingAsync(HttpContext context, int pageSize = 50,
        DateTimeOffset? beforeOccurredAtUtc = null, Guid? beforeWorkItemId = null,
        PendingWorkKind? beforeKind = null, Guid? beforeStableRowId = null)
    {
        try
        {
            var authorized = await ResolveAsync(context).ConfigureAwait(false);
            if (authorized is null) return Results.StatusCode(StatusCodes.Status401Unauthorized);
            var service = context.RequestServices.GetRequiredService<PendingWorkService>();
            var page = await service.ListAsync(authorized.Profile.Scope,
                new PendingWorkQuery(beforeOccurredAtUtc, beforeWorkItemId, beforeKind,
                    beforeStableRowId, pageSize), context.RequestAborted).ConfigureAwait(false);
            return Results.Ok(new PendingWorkResponse(page.Items, page.TotalCount,
                page.NextBeforeOccurredAtUtc, page.NextBeforeWorkItemId, page.NextBeforeKind,
                page.NextBeforeStableRowId));
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception failure)
        {
            return ReportFailure(failure, "Invoicing.Api.ListPending");
        }
    }

    /// <summary>以 Host 驗證主體映射的 opaque 參照讀取偏好；請求不得指定買方 ID 或 HMAC key。</summary>
    private static async Task<IResult> GetBuyerPreferenceAsync(HttpContext context)
    {
        try
        {
            var authorized = await ResolveAsync(context).ConfigureAwait(false);
            if (authorized is null) return Results.StatusCode(StatusCodes.Status401Unauthorized);
            var references = context.RequestServices.GetRequiredService<IInvoicingBuyerReferenceProvider>();
            var reference = await references.GetVerifiedBuyerReferenceAsync(context, authorized.Caller,
                context.RequestAborted).ConfigureAwait(false);
            if (string.IsNullOrEmpty(reference)) return Results.StatusCode(StatusCodes.Status401Unauthorized);
            var service = context.RequestServices.GetRequiredService<BuyerPreferenceService>();
            var preference = await service.FindAsync(authorized.Profile, reference, context.RequestAborted)
                .ConfigureAwait(false);
            return preference is null ? Results.NoContent() : Results.Ok(ToBuyerPreferenceResponse(preference));
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception failure)
        {
            return ReportFailure(failure, "Invoicing.Api.GetBuyerPreference");
        }
    }

    /// <summary>只由已驗證 Host principal 尋找偏好；JSON payload 不允許填入 buyer reference。</summary>
    private static async Task<IResult> SaveBuyerPreferenceAsync(HttpContext context)
    {
        try
        {
            var authorized = await ResolveAsync(context).ConfigureAwait(false);
            if (authorized is null) return Results.StatusCode(StatusCodes.Status401Unauthorized);
            var references = context.RequestServices.GetRequiredService<IInvoicingBuyerReferenceProvider>();
            var reference = await references.GetVerifiedBuyerReferenceAsync(context, authorized.Caller,
                context.RequestAborted).ConfigureAwait(false);
            if (string.IsNullOrEmpty(reference)) return Results.StatusCode(StatusCodes.Status401Unauthorized);
            var service = context.RequestServices.GetRequiredService<BuyerPreferenceService>();
            if (!context.Request.HasJsonContentType()) return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
            var request = await context.Request.ReadFromJsonAsync<BuyerPreferenceRequest>(context.RequestAborted)
                .ConfigureAwait(false);
            if (request is null) return Results.BadRequest();
            var preference = await service.SaveAsync(authorized.Profile, reference,
                new BuyerPreferenceDraft(request.Choice, request.CarrierCode, request.TaxId, request.Email),
                context.RequestAborted).ConfigureAwait(false);
            return Results.Ok(ToBuyerPreferenceResponse(preference));
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (JsonException)
        {
            return Results.BadRequest();
        }
        catch (BuyerPreferenceRejectedException)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["preference"] = ["買受人資料未通過平台明確驗證。"]
            });
        }
        catch (Exception failure)
        {
            return ReportFailure(failure, "Invoicing.Api.SaveBuyerPreference");
        }
    }

    /// <summary>以 host caller 與 resolver 建立當次 scope；缺少範圍或無法證明的賣方回 null，真正例外交給外層共用診斷，不觸碰資料 service。</summary>
    private static async ValueTask<AuthorizedCaller?> ResolveAsync(HttpContext context)
    {
        var callers = context.RequestServices.GetRequiredService<IInvoicingCallerScope>();
        var caller = await callers.GetVerifiedCallerAsync(context.RequestAborted).ConfigureAwait(false);
        if (caller is null) return null;
        var resolver = context.RequestServices.GetRequiredService<ISellerResolver>();
        var profile = await resolver.ResolveAsync(caller, context.RequestAborted).ConfigureAwait(false);
        return profile is null || profile.Scope.SellerId == Guid.Empty ||
            profile.Scope.Product != caller.Product || profile.Scope.Kind != caller.Kind ||
            profile.Scope.TenantId != caller.TenantId
            ? null
            : new AuthorizedCaller(caller, profile);
    }

    /// <summary>清除偏好模型中的個資，只以既有標準遮罩回傳。</summary>
    private static BuyerPreferenceResponse ToBuyerPreferenceResponse(BuyerPreference preference) =>
        new(preference.Choice, SellerDiagnostics.MaskCarrier(preference.CarrierCode),
            MaskTaxId(preference.TaxId), SellerDiagnostics.MaskEmail(preference.Email),
            preference.VerificationState, preference.UpdatedAtUtc);

    /// <summary>統編不包含既有共用遮罩工具，後台僅保留末兩碼。</summary>
    private static string MaskTaxId(string? value) => value is { Length: > 2 }
        ? new string('*', value.Length - 2) + value[^2..]
        : "***";

    /// <summary>將失敗交給共用例外 owner，HTTP 不回傳例外本文、原始輸入或可被主機覆寫的 ProblemDetails。</summary>
    private static IResult ReportFailure(Exception failure, string operation)
    {
        ExceptionReporting.Report(failure, operation, CancellationToken.None);
        return Results.StatusCode(StatusCodes.Status500InternalServerError);
    }

    private sealed record AuthorizedCaller(InvoicingCaller Caller, SellerProfile Profile);
}

/// <summary>買受人偏好更新請求，不接受 user ID、seller ID、buyer reference 或任何秘密參數。</summary>
/// <param name="Choice">偏好的交付方式。</param>
/// <param name="CarrierCode">只在本次授權處理中使用的載具／捐贈碼。</param>
/// <param name="TaxId">買受人統編，永不原樣回傳。</param>
/// <param name="Email">電子郵件，永不原樣回傳。</param>
public sealed record BuyerPreferenceRequest(CarrierChoice Choice, string? CarrierCode,
    string? TaxId, string? Email);

/// <summary>不含完整載具、統編、信箱、HMAC key 或賣方 credential 的偏好回應。</summary>
/// <param name="Choice">偏好的交付方式。</param>
/// <param name="MaskedCarrier">共用診斷規則遮罩後的載具。</param>
/// <param name="MaskedTaxId">只顯示末兩碼的統編。</param>
/// <param name="MaskedEmail">只顯示遮罩及安全網域的信箱。</param>
/// <param name="VerificationState">已驗證或待送出前再驗證狀態。</param>
/// <param name="UpdatedAtUtc">由伺服器 UTC 時鐘保存的更新時間。</param>
public sealed record BuyerPreferenceResponse(CarrierChoice Choice, string MaskedCarrier,
    string MaskedTaxId, string MaskedEmail, BuyerPreferenceVerificationState VerificationState,
    DateTimeOffset UpdatedAtUtc);
