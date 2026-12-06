/*
 * 檔案整體說明
 * 目的與定位：G2-5 宮格與 Flex 進入同一 LIFF 後使用的課程查詢、報名及原單狀態 API。
 * 主要功能與流程：F6 核身及選定教會後讀回固定測試部署的 F3 配發，再以正式會友及課程主鍵呼叫 Core。
 * 回應只含當次操作資料，以 no-store 傳送。範圍錯誤、重複課程主鍵及不完整回執不發布。
 * 使用邊界與維護：教會、頻道、Contact 及金額不由瀏覽器傳入。未裝配權威資料端時停止在 HTTP 邊界。
 * SDK 借用由 F3 處理，本檔只保存當次脫離式結果，等候所有依賴及取消，無跨請求快取或背景工作。
 * 已保存的付費報名以同一原報名及期限安排 F4；查證只有在原單未送出、未逾期且有付款服務時才回傳首次付款資格。合成 Kestrel 驗匿名拒絕、兩教會隔離與原案重播。測試無實際金流。
 */
using SpeechMessage.Access;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Enrollment;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

namespace SpeechMessageProducts.GoodShepherd2.Web.Courses;

/// <summary>提供已核身的單次課程範圍，正式使用固定組織的 F3，測試可覆寫成合成配發。</summary>
internal interface ICourseScopeResolver
{
    /// <summary>只回應仍有效且與已驗教會一致的正式會友及 Channel。</summary>
    Task<CourseMemberScope?> ReadAsync(Actor actor, CancellationToken ct);
}

/// <summary>讀取固定於同一組織與產品的會友課程候選，不持有瀏覽器或 Session 狀態。</summary>
internal interface ICourseCatalogReader
{
    /// <summary>以已驗範圍及筆數上限取得脫離式候選。若超過上限，呼叫端拒絕發布此清單。</summary>
    Task<IReadOnlyList<CourseDefinition>> ReadAsync(CourseMemberScope member, int limit, CancellationToken ct);
}

/// <summary>兩個入口共用同一保護及資料邊界，會員專屬回應不接受租戶選擇參數。</summary>
internal static class CourseEnrollEndpoints
{
    private const int PageSize = 100;

    /// <summary>全部新 API 都由 F6 驗身分，付款查詢亦無匿名 API。</summary>
    internal static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/courses", ListAsync).AddEndpointFilter<LiffAuthenticationFilter>();
        endpoints.MapPost("/api/courses/{courseId:guid}/enroll", EnrollAsync).AddEndpointFilter<LiffAuthenticationFilter>();
        endpoints.MapPost("/api/courses/enrollments/{enrollmentId:guid}/checkout", StartCheckoutAsync)
            .AddEndpointFilter<LiffAuthenticationFilter>();
        endpoints.MapPost("/api/courses/enrollments/{enrollmentId:guid}/payment-status", ReadPaymentAsync)
            .AddEndpointFilter<LiffAuthenticationFilter>();
    }

    /// <summary>確認每列都是同教會、唯一且上架開放，才一次發布有限課程投影。</summary>
    private static async Task<IResult> ListAsync(HttpContext context, IChurchClock clock)
    {
        context.Response.Headers.CacheControl = "no-store";
        var (scope, failure) = await ReadScopeAsync(context).ConfigureAwait(false);
        if (scope is null) return failure!;
        if (context.RequestServices.GetService<ICourseCatalogReader>() is not { } store)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        var rows = await store.ReadAsync(scope, PageSize + 1, context.RequestAborted).ConfigureAwait(false);
        if (rows.Count > PageSize)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        var courses = CourseCatalog.OpenCourses(scope.ChurchId, rows, clock.UtcNow);
        return Results.Ok(courses.Select(row => new { row.Id, row.Name, row.FeeTwd, row.EnrollUntilUtc }));
    }

    /// <summary>異教會或未開放同回 404。滿額只在本教會有效課程顯示原因。</summary>
    private static async Task<IResult> EnrollAsync(Guid courseId, HttpContext context, IChurchClock clock)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (courseId == Guid.Empty) return Results.NotFound();
        var (scope, failure) = await ReadScopeAsync(context).ConfigureAwait(false);
        if (scope is null) return failure!;
        if (context.RequestServices.GetService<ICourseEnrollmentStore>() is not { } store)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        var expiry = context.RequestServices.GetService<CourseExpiryScheduling>();
        var result = await new EnrollmentService(store).EnrollAsync(scope, courseId, clock.UtcNow,
            context.RequestAborted, canScheduleUnpaidExpiry: expiry is not null).ConfigureAwait(false);
        if (result.Enrollment is { FeeTwd: > 0, Status: CourseEnrollmentStatus.Unpaid } payment)
        {
            if (expiry is null)
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            await expiry.ScheduleAsync(payment, context.RequestAborted).ConfigureAwait(false);
        }
        return result.Outcome switch
        {
            EnrollmentOutcome.Enrolled when result.Enrollment is { } row =>
                Results.Ok(new { enrollmentId = row.Id, status = row.Status.ToString(), row.FeeTwd }),
            EnrollmentOutcome.CapacityReached => Results.Conflict(new { message = result.Reason }),
            EnrollmentOutcome.PaymentUnavailable => Results.StatusCode(StatusCodes.Status503ServiceUnavailable),
            _ => Results.NotFound()
        };
    }

    /// <summary>由正式權威資料端保留原單後才提供一次性付款頁。傳輸不明只回原單查證狀態。</summary>
    private static async Task<IResult> StartCheckoutAsync(Guid enrollmentId, HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (enrollmentId == Guid.Empty) return Results.NotFound();
        var (scope, failure) = await ReadScopeAsync(context).ConfigureAwait(false);
        if (scope is null) return failure!;
        if (context.RequestServices.GetService<CoursePaymentSubmission>() is not { } submission)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        var checkout = await submission.StartAsync(scope, enrollmentId, context.RequestAborted).ConfigureAwait(false);
        return checkout.Found
            ? Results.Ok(new { enrollmentId, status = checkout.Checkout is null ? "Unknown" : "Pending",
                paymentPage = checkout.Checkout?.AbsoluteUri })
            : Results.NotFound();
    }


    /// <summary>只查本人的原收費單，未知以後端固定分類呈現且無重新付款提示。</summary>
    private static async Task<IResult> ReadPaymentAsync(Guid enrollmentId, HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (enrollmentId == Guid.Empty) return Results.NotFound();
        var (scope, failure) = await ReadScopeAsync(context).ConfigureAwait(false);
        if (scope is null) return failure!;
        if (context.RequestServices.GetService<ICoursePaymentStore>() is not { } store ||
            context.RequestServices.GetService<ICourseOriginalPaymentQuery>() is not { } query)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        var payment = await new CoursePaymentService(store, query)
            .ReadOriginalAsync(scope, enrollmentId, context.RequestAborted).ConfigureAwait(false);
        return payment is null ? Results.NotFound() :
            Results.Ok(new
            {
                enrollmentId = payment.Enrollment.Id,
                status = payment.Stage.ToString(),
                canStart = payment.Stage == CoursePaymentStage.NotSubmitted &&
                    payment.Enrollment.Status == CourseEnrollmentStatus.Unpaid &&
                    payment.DueAtUtc > context.RequestServices.GetRequiredService<IChurchClock>().UtcNow &&
                    context.RequestServices.GetRequiredService<IServiceProviderIsService>()
                        .IsService(typeof(CoursePaymentSubmission))
            });
    }

    /// <summary>使用 F6 及 F3 讀回組成同一範圍，測試覆寫亦須回傳同教會及 Contact。</summary>
    internal static async Task<(CourseMemberScope? Scope, IResult? Failure)> ReadScopeAsync(HttpContext context)
    {
        if (context.Items[LiffAuthenticationFilter.ActorItemKey] is not LiffActor liff ||
            liff.TenantId == Guid.Empty || liff.ContactId == Guid.Empty)
            return (null, Results.StatusCode(StatusCodes.Status403Forbidden));
        var services = context.RequestServices;
        var actor = new Actor(liff.ContactId, liff.TenantId, GoodShepherd2Product.Name);
        CourseMemberScope? scope;
        if (services.GetService<ICourseScopeResolver>() is { } resolver)
            scope = await resolver.ReadAsync(actor, context.RequestAborted).ConfigureAwait(false);
        else if (services.GetService<MenuJobChannelAuthority>() is { } authority)
        {
            var job = new JobScope(GoodShepherd2Product.Name,
                D365TenantApplicationAccountLookup.TestOrganizationId, actor.TenantId);
            scope = authority.ResolveCurrent(job, context.RequestAborted) is { } channel
                ? new CourseMemberScope(actor.TenantId, channel.Id, actor.ContactId)
                : null;
        }
        else return (null, Results.StatusCode(StatusCodes.Status503ServiceUnavailable));

        return scope is not null && scope.ChurchId == actor.TenantId && scope.ContactId == actor.ContactId &&
            scope.ChannelId != Guid.Empty
            ? (scope, null)
            : (null, Results.StatusCode(StatusCodes.Status403Forbidden));
    }
}
