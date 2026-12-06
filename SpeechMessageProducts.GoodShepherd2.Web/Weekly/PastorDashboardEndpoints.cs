/*
檔案整體說明
目的與定位：好牧人 2.0 G2-2 牧師整教會儀表及區長本區週報讀取 HTTP 入口。
主要功能與流程：完成 F6／F8 驗證及固定部署比對後，只接受已截止週；區長另核對
當次正式區域。輸出已發布快照的最小列資料、歷史名稱與同一可見範圍總計。
使用邊界與維護：不向呼叫端曝光 Contact、教會路由、回報本文或原例外，
也不採用請求給的任何身分提示。只有 HTTP request 範圍與可序列化純值，
資料讀端由 DI 釋放。異常交主機告警，正規取消向上傳遞；查無完整資料為 404。
*/
using System.Globalization;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.WeeklyRollup;

namespace SpeechMessageProducts.GoodShepherd2.Web.Weekly;

/// <summary>由固定 Web 路由選擇整教會儀表或本區報表，皆須權威授權且不快取。</summary>
internal static class PastorDashboardEndpoints
{
    /// <summary>映射具 F6 filter 的兩個唯讀入口，不將使用者控制的 path 選作業模式。</summary>
    internal static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(WeeklyEndpoints.Route + "/dashboard", Handler(area: false))
            .AddEndpointFilter<LiffAuthenticationFilter>();
        endpoints.MapGet(WeeklyEndpoints.Route + "/area", Handler(area: true))
            .AddEndpointFilter<LiffAuthenticationFilter>();
    }

    /// <summary>按固定路由的模式建立處理器委派，沒有 scope 或使用者資料進入閉包。</summary>
    private static Delegate Handler(bool area) => (HttpContext context) => ReadAsync(context,
        context.RequestServices.GetService<WeeklyDeployment>(), context.RequestServices.GetService<IWeeklyAccessAuthority>(),
        context.RequestServices.GetService<IChurchClock>(), context.RequestServices.GetService<PastorDashboardQuery>(), area);

    /// <summary>重驗權限並限制查詢參數，讓資料端只接收伺服器核定範圍和已截止週。</summary>
    internal static async Task<IResult> ReadAsync(HttpContext context, WeeklyDeployment? deployment,
        IWeeklyAccessAuthority? authority, IChurchClock? clock, PastorDashboardQuery? query, bool area)
    {
        var (access, rejection) = await WeeklyEndpoints.CheckAsync(context, deployment, authority,
            clock is not null && query is not null).ConfigureAwait(false);
        if (rejection is not null) return rejection;
        var parameters = context.Request.Query;
        var week = parameters["week"];
        if (parameters.Count != (area ? 2 : 1) || week.Count != 1 || !TryParseWeek(week[0], out var localSunday))
            return Results.BadRequest();

        var period = new WeeklyPeriod(access!.Scope, localSunday);
        if (localSunday >= WeeklyPeriod.At(access.Scope, clock!, clock!.UtcNow).LocalSunday)
            return Results.BadRequest();

        WeeklySnapshot? result;
        if (area)
        {
            var requested = parameters["areaId"];
            if (requested.Count != 1 || !Guid.TryParseExact(requested[0], "D", out var areaId) || areaId == Guid.Empty)
                return Results.BadRequest();
            if (!access.Areas.Any(candidate => candidate.Id == areaId))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            result = await query!.ReadAreaAsync(period, areaId, context.RequestAborted).ConfigureAwait(false);
        }
        else
        {
            if (!access.CanViewChurch) return Results.StatusCode(StatusCodes.Status403Forbidden);
            result = await query!.ReadChurchAsync(period, context.RequestAborted).ConfigureAwait(false);
        }

        return result is null ? Results.NotFound() : Results.Ok(new
        {
            result.Period.WeekKey,
            result.Version,
            result.Totals,
            Rows = result.Rows.Select(row => new
            {
                row.GroupId,
                Path = row.Path.Nodes.Select(node => node.Name).ToArray(),
                row.Present,
                row.Newcomers,
                row.LinkedAttendance
            }).ToArray()
        });
    }

    /// <summary>接受固定八位數星期日日期，避免 ISO 日期、時區及文化自動解析擴大輸入範圍。</summary>
    internal static bool TryParseWeek(string? value, out DateTime localSunday) =>
        DateTime.TryParseExact(value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out localSunday) &&
        localSunday.DayOfWeek == DayOfWeek.Sunday;
}
