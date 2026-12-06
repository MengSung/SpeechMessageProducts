/*
檔案整體說明
目的與定位：G3-1 行事曆 LIFF 查詢介面，提供已驗會友的月、週、日事件。日期路由只選時間，不選人、組織或教會。
主要功能與流程：由 F6 核身，再由 Host 正式權威讀回當次組織、教會、本人與時區；將本地查詢窗轉成 UTC，
交 CalendarService 完整檢核並回傳最小純值。不存在、權限拒絕、來源未就緒及合法零筆各走既定 HTTP 路徑。
使用邊界與維護：HTTP request 擁有 actor 及取消，兩次資料作業各自等待並由資料端歸還短期租約，沒有共用查詢快取。
路由不信任 URL 的帳號、來源類型、時區或教會。錯權限零內容，查詢錯誤由 Host 共用例外界線收容，不換成空行事曆。
合成測試驗證同教會及本人隔離、週與月底邊界；正式 D365 受眾來源和 T01 手機另依工作包讀回。
*/
using System.Globalization;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Calendar;

namespace SpeechMessageProducts.GoodShepherd2.Web.Calendar;

/// <summary>依本次 F6 actor 逐次查驗既有租戶與時區，無有效範圍回空，權威故障保留原例外。</summary>
internal interface ICalendarViewerAuthority
{
    /// <summary>回交在固定測試組織、教會內核對的本人及 IANA 時區，已釋放當次工作所持的連線。</summary>
    Task<CalendarScope?> ReadViewerAsync(LiffActor actor, CancellationToken ct);
}

/// <summary>被動註冊固定讀取入口，只有已核對範圍及正式讀取權威的 Host 才能承接流量。</summary>
internal static class CalendarEndpoints
{
    /// <summary>設定本工作包的唯讀服務，不能以離線假實作為正常 Host 來源。</summary>
    internal static void Add(IServiceCollection services)
    {
        if (services.Any(item => item.ServiceType == typeof(ICalendarViewerAuthority)) &&
            services.Any(item => item.ServiceType == typeof(ICalendarReadAuthority)))
            services.AddScoped<CalendarService>();
    }

    /// <summary>同一入口選查詢類型及本地日期。先驗 F6，每一次回應禁快取。</summary>
    internal static void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/gs2/calendar/{view}/{day}", (string view, string day, HttpContext context) =>
                ReadAsync(view, day, context, context.RequestServices.GetService<ICalendarViewerAuthority>(),
                    context.RequestServices.GetService<CalendarService>(), context.RequestServices.GetService<IChurchClock>(),
                    context.RequestServices.GetService<SchedulingOptions>()?.OrganizationId ?? Guid.Empty))
            .AddEndpointFilter(static (call, next) =>
            {
                call.HttpContext.Response.Headers.CacheControl = "no-store";
                return next(call);
            })
            .AddEndpointFilter<LiffAuthenticationFilter>();
    }

    /// <summary>以固定部署核對已驗本人，確定日期窗後才去查業務資料。</summary>
    internal static async Task<IResult> ReadAsync(string view, string day, HttpContext context,
        ICalendarViewerAuthority? viewer, CalendarService? service, IChurchClock? clock, Guid organizationId)
    {
        context.Response.Headers.CacheControl = "no-store";
        var ct = context.RequestAborted;
        ct.ThrowIfCancellationRequested();
        if (context.Items[LiffAuthenticationFilter.ActorItemKey] is not LiffActor actor)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (service is null || viewer is null || clock is null || organizationId == Guid.Empty)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        var today = day == "today";
        var date = default(DateOnly);
        if (context.Request.QueryString.HasValue || !today && (!DateOnly.TryParseExact(day, "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out date) || date.Year is < 2000 or > 2099) ||
            view is not ("month" or "week" or "day"))
            return Results.BadRequest();

        var scope = await viewer.ReadViewerAsync(actor, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (scope is not { } verified || verified.OrganizationId != organizationId ||
            verified.ContactId != actor.ContactId || verified.ChurchId != actor.TenantId)
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        if (today)
            date = DateOnly.FromDateTime(clock.ToChurchTime(clock.UtcNow.UtcDateTime, verified.IanaTimeZoneId));

        var interval = LocalQueryInterval(view, date);
        var from = clock.ToUtc(new LocalDateTimeOfChurch(interval.From.ToDateTime(TimeOnly.MinValue), verified.IanaTimeZoneId));
        var until = clock.ToUtc(new LocalDateTimeOfChurch(interval.Until.ToDateTime(TimeOnly.MinValue), verified.IanaTimeZoneId));
        var result = await service.ReadAsync(new CalendarReadRequest(verified, new DateTimeOffset(from), new DateTimeOffset(until)), ct)
            .ConfigureAwait(false);
        return result is null ? Results.StatusCode(StatusCodes.Status403Forbidden)
            : Results.Ok(new { selectedDate = date, from = interval.From, until = interval.Until, result.IanaTimeZoneId, result.Items });
    }

    /// <summary>每週由星期日起算，月與日採下一個本地日界，避免固定加二十四小時的夏令時間偏差。</summary>
    private static (DateOnly From, DateOnly Until) LocalQueryInterval(string view, DateOnly date)
    {
        if (view == "month")
        {
            var start = new DateOnly(date.Year, date.Month, 1);
            return (start, start.AddMonths(1));
        }
        if (view == "week")
        {
            var start = date.AddDays(-((int)date.DayOfWeek));
            return (start, start.AddDays(7));
        }

        return (date, date.AddDays(1));
    }
}
