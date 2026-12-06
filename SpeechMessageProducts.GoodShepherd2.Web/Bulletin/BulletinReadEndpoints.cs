/*
檔案整體說明
目的與定位：G1-9 佈告摘要與全文的 LIFF 讀取入口。借用共用官方驗證 filter 及線 B 的 D365 唯讀投影。
主要功能與流程：從本請求的 actor 取得正式教會及會友，委派當下受眾解析，再核對兩個主鍵。網址中的佈告主鍵只作
為查詢目標。摘要只發布顯示欄，全文也受同教會、期間及受眾限制。回應禁止快取。權威服務尚缺時由已驗身分收到服務未就緒。
使用邊界與維護：端點不使用來自查詢的教會、角色、會友或 Channel，也不保留任何 actor、公告、token 或 HTTP 資源。
權威及 D365 租約由當次服務負責，所有讀取完整等候並傳遞取消。錯配先拒絕，資料真正故障交共用 HTTP 診斷。
合成測試核對在 D365 租約前拒絕缺失、異範圍或無效輸入，正式授權與手機另依工作包驗收。
*/
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd.Core.Bulletin;

namespace SpeechMessageProducts.GoodShepherd2.Web.Bulletin;

/// <summary>以本次正式 LIFF actor 重驗同一教會的有效會友、當前受眾及固定 Channel 配發。</summary>
internal interface IBulletinViewerSource
{
    /// <summary>僅返回與輸入 actor 相同教會、會友的有界純值。無法證明範圍回空，資源歸還後才交付。</summary>
    ValueTask<BulletinViewer?> ResolveAsync(LiffActor actor, CancellationToken cancellationToken);
}

/// <summary>LIFF 佈告讀取路由只使用伺服器發布的 request actor，不接受前端選定的讀取範圍。</summary>
internal static class BulletinReadEndpoints
{
    /// <summary>摘要與全文使用同一 LIFF filter。隱私標頭先於驗證設定，涵蓋拒絕及成功回應。</summary>
    internal static void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/gs2/bulletin")
            .AddEndpointFilter(static (invocation, next) =>
            {
                invocation.HttpContext.Response.Headers.CacheControl = "no-store";
                return next(invocation);
            })
            .AddEndpointFilter<LiffAuthenticationFilter>();

        group.MapGet("", (Delegate)((HttpContext context) => ReadFromRequestAsync(context, null)));
        group.MapGet("/{id}", (string id, HttpContext context) =>
            Guid.TryParseExact(id, "D", out var target) ? ReadFromRequestAsync(context, target) :
                Task.FromResult(Results.NotFound()));
    }

    /// <summary>依本次 request scope 解析權威及資料服務，不使未接線的入口初始化任何連線。</summary>
    private static Task<IResult> ReadFromRequestAsync(HttpContext context, Guid? id) =>
        ReadAsync(context, id, context.RequestServices.GetService<IBulletinViewerSource>(),
            context.RequestServices.GetService<D365BulletinReader>(),
            context.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System);

    /// <summary>以同一組權威範圍與時刻查摘要或指定全文。無可見全文與無該筆公告使用相同結果。</summary>
    internal static async Task<IResult> ReadAsync(HttpContext context, Guid? id,
        IBulletinViewerSource? authority, D365BulletinReader? reader, TimeProvider clock)
    {
        if (context.Items[LiffAuthenticationFilter.ActorItemKey] is not LiffActor actor)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (authority is null || reader is null)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (id == Guid.Empty)
            return Results.NotFound();

        var ct = context.RequestAborted;
        ct.ThrowIfCancellationRequested();
        var candidate = await authority.ResolveAsync(actor, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (candidate is not { } viewer || viewer.ChurchId != actor.TenantId || viewer.ContactId != actor.ContactId)
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        var asOf = clock.GetUtcNow();
        if (id is { } bulletinId)
        {
            var detail = reader.ReadDetail(viewer, bulletinId, asOf, ct);
            return detail is null ? Results.NotFound() : Results.Ok(detail);
        }

        var latest = reader.ReadLatest(viewer, asOf, ct);
        return Results.Ok(latest.Select(row => new { row.Id, row.Title, row.PublishedAt }).ToArray());
    }
}
