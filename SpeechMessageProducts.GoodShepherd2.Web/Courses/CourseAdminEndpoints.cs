/*
 * 檔案整體說明
 * 目的與定位：提供 G2-5 教會管理者新增課程草稿、上架及結束的受保護入口。
 * 主要功能與流程：F6 加 F3 決定當前正式教會，F8 每次核對該教會 Create 或 Update，之後才接資料端。
 * 新增草稿要求 canonical GUID Idempotency-Key，資料端跨程序保存原意圖並重播同一課程，不以重試新建第二列。
 * 儲存端依正式課程的狀態及版本原子提交，更新只允許草稿到上架、上架到結束，版本競爭回 409。
 * 使用邊界與維護：輸入只接受課程內容與正式資源主鍵，不接受教會、Channel、權限或版本作為授權。
 * 等候同一請求的權威資料端，不建立資源 owner、計時器、推播或跨請求快照。
 * 本地 Host 測試驗即時撤權、跨教會拒絕及保存後的範圍不變；缺正式資料端時回 503。
 */
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using SpeechMessage.Access;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd.Core.Enrollment;

namespace SpeechMessageProducts.GoodShepherd2.Web.Courses;

/// <summary>正式課程的資料與 RowVersion 投影，僅供單一條件更新範圍使用。</summary>
internal sealed record CourseAdminSnapshot(CourseDefinition Course, string Version);

/// <summary>具權的課程管理資料端，必須在同一次寫入重驗教會歸屬與有效資料版本。</summary>
internal interface ICourseAdminStore
{
    /// <summary>依同教會的明確冪等鍵建立或讀回草稿，回傳唯一已保存課程。</summary>
    Task<CourseDefinition> CreateAsync(CourseMemberScope scope, CourseDefinition draft, string idempotencyKey,
        CancellationToken ct);

    /// <summary>以當次權威管理範圍讀取同一正式課程，並附唯一列版本。</summary>
    Task<CourseAdminSnapshot?> ReadAsync(CourseMemberScope scope, Guid id, CancellationToken ct);

    /// <summary>原版本及狀態俱相符才保存新狀態，遇明確競爭回空，未知傳遞真實故障。</summary>
    Task<CourseDefinition?> TryTransitionAsync(CourseMemberScope scope, CourseAdminSnapshot original,
        CourseDefinition next, CancellationToken ct);
}

/// <summary>只處理權威站台的課程定義與生命週期。測試使用同一 API 及權限邊界。</summary>
internal static class CourseAdminEndpoints
{
    /// <summary>第一輪暫定 F8 教會級能力，權限資料未讀回時無法操作。</summary>
    internal const string Feature = "courses.manage";

    /// <summary>全部變更均重驗 F6 及 F8，沒有匿名系統操作。</summary>
    internal static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/courses/admin", (Delegate)CreateAsync).AddEndpointFilter<LiffAuthenticationFilter>();
        endpoints.MapPost("/api/courses/admin/{courseId:guid}/publish", (Guid courseId, HttpContext context) =>
            TransitionAsync(courseId, CourseStatus.Published, context)).AddEndpointFilter<LiffAuthenticationFilter>();
        endpoints.MapPost("/api/courses/admin/{courseId:guid}/end", (Guid courseId, HttpContext context) =>
            TransitionAsync(courseId, CourseStatus.Ended, context)).AddEndpointFilter<LiffAuthenticationFilter>();
    }

    /// <summary>驗證合法草稿及穩定冪等鍵後才呼叫資料端，輸入時間以正規 UTC 保存。</summary>
    private static async Task<IResult> CreateAsync(HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        var (scope, failure) = await AuthorizeAsync(context, AccessOperation.Create).ConfigureAwait(false);
        if (scope is null) return failure!;
        // F6 與 F8 均通過後才讀本文，匿名或無權請求不進入 JSON 剖析。
        const int maxBodyBytes = 4096;
        if (!context.Request.HasJsonContentType()) return Results.BadRequest();
        if (context.Request.ContentLength is > maxBodyBytes)
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit &&
            limit.MaxRequestBodySize is null or > maxBodyBytes)
            limit.MaxRequestBodySize = maxBodyBytes;

        DraftInput? input;
        try
        {
            input = await context.Request.ReadFromJsonAsync<DraftInput>(context.RequestAborted).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            return Results.BadRequest();
        }
        if (input is null || string.IsNullOrWhiteSpace(input.Name) || input.Name.Length > 120 || input.Name.Any(char.IsControl) ||
            input.Capacity <= 0 || input.FeeTwd is < 0 or > 2_000_000 ||
            input.EnrollFrom >= input.EnrollUntil || input.EnrollFrom == default)
            return Results.BadRequest();

        var idempotencyKey = context.Request.Headers["Idempotency-Key"].ToString();
        if (!Guid.TryParseExact(idempotencyKey, "D", out var operationId) || operationId == Guid.Empty ||
            !string.Equals(idempotencyKey, operationId.ToString("D"), StringComparison.OrdinalIgnoreCase))
            return Results.BadRequest();
        idempotencyKey = operationId.ToString("D");

        if (context.RequestServices.GetService<ICourseAdminStore>() is not { } store)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        var draft = new CourseDefinition(Guid.NewGuid(), scope.ChurchId, input.Name.Trim(),
            input.Capacity, input.FeeTwd, input.EnrollFrom.ToUniversalTime(), input.EnrollUntil.ToUniversalTime(),
            CourseStatus.Draft, input.RequiresApproval);
        var result = await store.CreateAsync(scope, draft, idempotencyKey, context.RequestAborted).ConfigureAwait(false);
        if (result.Id == Guid.Empty || result.ChurchId != draft.ChurchId || result.Name != draft.Name ||
            result.Capacity != draft.Capacity || result.FeeTwd != draft.FeeTwd ||
            result.EnrollFromUtc != draft.EnrollFromUtc || result.EnrollUntilUtc != draft.EnrollUntilUtc ||
            result.Status != draft.Status || result.RequiresApproval != draft.RequiresApproval)
            throw new InvalidOperationException("The saved course did not match the authorized idempotent request.");
        return Results.Json(new { result.Id, status = result.Status.ToString() }, statusCode: StatusCodes.Status201Created);
    }

    /// <summary>以權威列版本做單次轉移，跨教會與不存在相同回應。</summary>
    private static async Task<IResult> TransitionAsync(Guid courseId, CourseStatus nextStatus, HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (courseId == Guid.Empty) return Results.NotFound();
        var (scope, failure) = await AuthorizeAsync(context, AccessOperation.Update).ConfigureAwait(false);
        if (scope is null) return failure!;
        if (context.RequestServices.GetService<ICourseAdminStore>() is not { } store)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        var initial = await store.ReadAsync(scope, courseId, context.RequestAborted).ConfigureAwait(false);
        if (initial is null || initial.Course.ChurchId != scope.ChurchId || initial.Course.Id != courseId)
            return Results.NotFound();
        if (string.IsNullOrWhiteSpace(initial.Version))
            throw new InvalidOperationException("The course did not return a row version.");
        if (initial.Course.Status != (nextStatus == CourseStatus.Published ? CourseStatus.Draft : CourseStatus.Published))
            return Results.Conflict();

        var next = CourseCatalog.Transition(initial.Course, nextStatus);
        var result = await store.TryTransitionAsync(scope, initial, next, context.RequestAborted).ConfigureAwait(false);
        if (result is null) return Results.Conflict();
        if (result != next)
            throw new InvalidOperationException("The saved course did not match the authorized transition.");
        return Results.Ok(new { result.Id, status = result.Status.ToString() });
    }

    /// <summary>只接受 F8 教會級授權，不以快取的角色代碼作為資料端權限。</summary>
    private static async Task<(CourseMemberScope? Scope, IResult? Failure)> AuthorizeAsync(
        HttpContext context, AccessOperation operation)
    {
        var (scope, failure) = await CourseEnrollEndpoints.ReadScopeAsync(context).ConfigureAwait(false);
        if (scope is null) return (null, failure);
        if (context.RequestServices.GetService<IAccessPolicy>() is not { } access)
            return (null, Results.StatusCode(StatusCodes.Status503ServiceUnavailable));
        var actor = new Actor(scope.ContactId, scope.ChurchId, GoodShepherd2Product.Name);
        var permission = await access.AuthorizeAsync(actor, Feature, operation,
            new DataScope(scope.ChurchId, null, null), context.RequestAborted).ConfigureAwait(false);
        return permission.Allowed && permission.Scope == ScopeLevel.Tenant
            ? (scope, null)
            : (null, Results.StatusCode(StatusCodes.Status403Forbidden));
    }

    /// <summary>只接收草稿內容，所有正式識別由已驗身分及後端產生。</summary>
    private sealed record DraftInput(string? Name, int Capacity, int FeeTwd, DateTimeOffset EnrollFrom,
        DateTimeOffset EnrollUntil, bool RequiresApproval);
}
