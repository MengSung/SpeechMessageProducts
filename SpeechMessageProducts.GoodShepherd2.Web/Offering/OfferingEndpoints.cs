/*
 * 檔案整體說明
 * 目的與定位：好牧人 2.0 G2-6 的會友奉獻入口。使用 F6 已驗身分，固定產品與沙箱付款接點。
 * 主要功能與流程：文章表單只交類別、金額、短備註及選用已結清的前筆原案。Core 判斷相同操作的原單。
 * 使用邊界與維護：教會、會友、付款設定與銀行 URL 不由瀏覽器決定。返回的主鍵只供本人原案查讀。未裝權威服務停止於 HTTP 邊界。
 * 錯誤與資源：有界 JSON 由共用讀取器清理緩衝，Host 借出的資料與金流只存在本次 scope；等待回應或取消才離開。
 * 禁止快取及任何背景重送，只有明確可送出的原單才會交給 F10。測試用合成依賴驗同租戶、重送、未知與付款導向。
 */
using SpeechMessage.Access;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd.Core.OfferingPayments;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;

namespace SpeechMessageProducts.GoodShepherd2.Web.Offering;

/// <summary>映射 LINE 核身後的奉獻及財務 API，所有讀寫用當次已核驗的教會。</summary>
internal static class OfferingEndpoints
{
    /// <summary>原收費單的單人核銷要求當前教會級財務更新權限。</summary>
    internal const string ReconciliationFeature = "offerings.reconcile";

    /// <summary>年度合計需要當前教會級讀取權限；明細另由權威資料端重驗財務資格。</summary>
    internal const string StatisticsFeature = "offerings.statistics";

    /// <summary>現金代登需要當前教會級財務建立權限與權威代登草稿。</summary>
    internal const string CashFeature = "offerings.cash";

    /// <summary>只讀固定沙箱設定的名稱，供尚未核定真實部署的替身驗證原業務意圖。</summary>
    internal const string Profile = "JesusTest";

    /// <summary>單一入口先建立 no-store，再通過 F6，外部回跳仍在已核定的原路由。</summary>
    internal static void Map(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/offerings")
            .AddEndpointFilter(static (invocation, next) =>
            {
                invocation.HttpContext.Response.Headers.CacheControl = "no-store";
                return next(invocation);
            })
            .AddEndpointFilter<LiffAuthenticationFilter>();
        group.MapGet("/categories", (Delegate)ReadCategoriesAsync);
        group.MapPost("/card", (Delegate)PrepareAsync);
        group.MapGet("/card/current", (Delegate)ReadCurrentAsync);
        group.MapGet("/card/{id:guid}", (Delegate)ReadAsync);
        group.MapPost("/card/{id:guid}/checkout", (Delegate)StartAsync);
        group.MapPost("/cash/{id:guid}", (Delegate)ReconcileEndpoints.RecordCashAsync);
        group.MapPost("/fees/{id:guid}/reconcile", (Delegate)ReconcileEndpoints.ReconcileAsync);
        group.MapGet("/receipts/{year:int}", (Delegate)ReceiptEndpoints.ReadAsync);
    }

    /// <summary>從 F6 伺服器驗證的身分產生一次操作的範圍。</summary>
    internal static OfferingActor? ReadActor(HttpContext context) =>
        context.Items[LiffAuthenticationFilter.ActorItemKey] is LiffActor actor &&
        actor.TenantId != Guid.Empty && actor.ContactId != Guid.Empty
            ? new OfferingActor(actor.TenantId, actor.ContactId) : null;

    /// <summary>權威資料端尚未接入時拒絕業務處理，且回應沒有私有診斷。</summary>
    internal static IResult Unavailable() => Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

    /// <summary>每個敏感操作基於本次伺服器身分重新要求教會級範圍，不使用頁面宣稱的角色。</summary>
    internal static async Task<bool> HasTenantAccessAsync(HttpContext context, OfferingActor actor, string feature,
        AccessOperation operation)
    {
        var policy = context.RequestServices.GetService<IAccessPolicy>();
        if (policy is null) return false;
        var decision = await policy.AuthorizeAsync(new Actor(actor.ContactId, actor.ChurchId, GoodShepherd2Product.Name),
            feature, operation, new DataScope(actor.ChurchId, null, null), context.RequestAborted).ConfigureAwait(false);
        return decision is { Allowed: true, Scope: ScopeLevel.Tenant };
    }

    /// <summary>只發布已驗當前教會有效類別，完全核對正式 ID 後才發布完整清單。</summary>
    private static async Task<IResult> ReadCategoriesAsync(HttpContext context)
    {
        if (ReadActor(context) is not { } actor) return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (context.RequestServices.GetService<IOfferingCategories>() is not { } source) return Unavailable();
        var rows = await source.ReadAsync(actor, context.RequestAborted).ConfigureAwait(false);
        if (rows.Count > 200) throw new InvalidOperationException("Offering category scope exceeds its limit.");
        var seen = new HashSet<Guid>();
        foreach (var row in rows)
            if (row.ChurchId != actor.ChurchId || row.Id == Guid.Empty || !seen.Add(row.Id) ||
                row.Name is not { Length: > 0 and <= 120 } || string.IsNullOrWhiteSpace(row.Name))
                throw new InvalidOperationException("Invalid offering category snapshot.");
        return Results.Ok(rows.Select(row => new { row.Id, row.Name }).ToArray());
    }

    /// <summary>建立或讀回權威原單，既有 Unknown 時只回本人原案狀態。</summary>
    private static async Task<IResult> PrepareAsync(HttpContext context)
    {
        if (ReadActor(context) is not { } actor) return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (context.RequestServices.GetService<IOfferingAuthorityStore>() is not { } store ||
            context.RequestServices.GetService<OfferingCheckout>() is null) return Unavailable();
        var (body, rejection) = await SettingsEndpoints.ReadEditAsync<OfferingPrepareInput>(context, 1024).ConfigureAwait(false);
        if (rejection is not null) return rejection;
        if (body is null || body.CategoryId == Guid.Empty || body.Amount is < 1m or > 2000000m ||
            decimal.Truncate(body.Amount) != body.Amount || body.Note?.Length > 120 ||
            body.PreviousSettledDraftId == Guid.Empty)
            return Results.BadRequest();

        try
        {
            var order = await new OfferingService(store)
                .PrepareCardAsync(actor, body.CategoryId, body.Amount, body.Note, Profile, context.RequestAborted,
                    body.PreviousSettledDraftId).ConfigureAwait(false);
            return Present(order, mayStart: true);
        }
        catch (UnauthorizedAccessException) { return Results.StatusCode(StatusCodes.Status403Forbidden); }
        catch (OfferingIntentConflictException) { return Results.Conflict(); }
        catch (ArgumentException) { return Results.BadRequest(); }
    }

    /// <summary>重開畫面時先從權威取得同一會友的最新原案，沒有資料端時不可顯示奉獻表單。</summary>
    private static async Task<IResult> ReadCurrentAsync(HttpContext context)
    {
        if (ReadActor(context) is not { } actor) return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (context.RequestServices.GetService<IOfferingCurrentDraft>() is not { } drafts ||
            context.RequestServices.GetService<IOfferingAuthorityStore>() is not { } store ||
            !context.RequestServices.GetRequiredService<IServiceProviderIsService>().IsService(typeof(OfferingCheckout)))
            return Unavailable();
        var ct = context.RequestAborted;
        var id = await drafts.FindAsync(actor, ct).ConfigureAwait(false);
        if (id is null) return Results.NotFound();
        var order = await new OfferingService(store).ReadCardAsync(actor, id.Value, ct).ConfigureAwait(false);
        return order is null ? Unavailable() : Present(order, mayStart: true);
    }

    /// <summary>只讀原案正規化狀態，不回傳付款序號、原始診斷或個人明細。</summary>
    private static async Task<IResult> ReadAsync(Guid id, HttpContext context)
    {
        if (ReadActor(context) is not { } actor) return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (id == Guid.Empty) return Results.NotFound();
        if (context.RequestServices.GetService<IOfferingAuthorityStore>() is not { } store) return Unavailable();
        var order = await new OfferingService(store).ReadCardAsync(actor, id, context.RequestAborted).ConfigureAwait(false);
        return order is null ? Results.NotFound() : Present(order, context.RequestServices
            .GetRequiredService<IServiceProviderIsService>().IsService(typeof(OfferingCheckout)));
    }

    /// <summary>同一個持久保留勝者才能送銀行，未證實回覆只提供原單讀回。</summary>
    private static async Task<IResult> StartAsync(Guid id, HttpContext context)
    {
        if (ReadActor(context) is not { } actor) return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (id == Guid.Empty) return Results.NotFound();
        if (context.RequestServices.GetService<IOfferingAuthorityStore>() is not { } store ||
            context.RequestServices.GetService<OfferingCheckout>() is not { } checkout) return Unavailable();
        var claim = await new OfferingService(store).BeginCardAsync(actor, id, context.RequestAborted).ConfigureAwait(false);
        if (claim is null) return Results.NotFound();
        if (!claim.MayCreate) return Present(claim.Order, mayStart: false);
        var uri = await checkout.StartAsync(claim.Order, context.RequestAborted).ConfigureAwait(false);
        return Results.Ok(new { draftId = claim.Order.DraftId, status = "Unknown", canStart = false,
            paymentPage = uri?.AbsoluteUri });
    }

    /// <summary>只公布需顯示的單次狀態；已有未知或已付款結果時不可顯示付款入口。</summary>
    private static IResult Present(OfferingCardOrder order, bool mayStart) =>
        Results.Ok(new { draftId = order.DraftId, status = order.State.ToString(),
            canStart = mayStart && order.State == OfferingCardState.Prepared });
}

/// <summary>在同一產品、教會及會友範圍讀回最新已保存原案，晚到的已付款查詢不能遮蔽未知交易。</summary>
internal interface IOfferingCurrentDraft
{
    /// <summary>沿正式前單鏈讀末筆，明確不存在才回空，故障傳遞且勿建新單。</summary>
    Task<Guid?> FindAsync(OfferingActor actor, CancellationToken ct);
}

/// <summary>只能由權威資料端提供當前教會啟用的奉獻類別，回傳脫離式快照。</summary>
internal interface IOfferingCategories
{
    /// <summary>讀取最多 201 筆候選以判定超量；教會來自 F6 已核驗主體。</summary>
    Task<IReadOnlyList<OfferingCategoryRow>> ReadAsync(OfferingActor actor, CancellationToken ct);
}

/// <summary>只保存可在教會已登入會友頁顯示的固定類別資料。</summary>
/// <param name="Id">資料庫正式類別主鍵。</param>
/// <param name="ChurchId">必須等於當次啟用的教會。</param>
/// <param name="Name">已啟用的顯示名稱，不作列身分。</param>
internal sealed record OfferingCategoryRow(Guid Id, Guid ChurchId, string Name);

/// <summary>有界奉獻請求，不接受付款資料、會友、教會或商店輸入。</summary>
/// <param name="CategoryId">需由權威儲存確認屬當前教會。</param>
/// <param name="Amount">明示奉獻金額，以 TWD 整元計。</param>
/// <param name="Note">選填短備註，不作業務鍵。</param>
/// <param name="PreviousSettledDraftId">建立後續奉獻前驗同會員已付款的上筆原案。</param>
internal sealed record OfferingPrepareInput(Guid CategoryId, decimal Amount, string? Note, Guid? PreviousSettledDraftId);
