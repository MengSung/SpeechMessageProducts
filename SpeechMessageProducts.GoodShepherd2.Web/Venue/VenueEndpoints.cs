/*
 * 檔案整體說明
 * 目的與定位：G3-2 同教會場地與資源借用的受保護 LIFF API。場地範圍及候選時段由權威讀取。
 * 主要功能與流程：F6 驗教會及申請人，F8 決定建立／取消能力，Core 以原作業鍵及所有 30 分鐘鎖在同一交易建立。
 * 忙碌時間只發布有限候選狀態；衝突交還同範圍替代時段，不透露他人的原申請、備註或出席資料。
 * 使用邊界與維護：表單不選擇教會或角色。資料端未配置即 503，Store 依同一租戶與正式資料主鍵核對歸屬及版本。
 * 生命週期：固定有界 JSON 使用共用讀取器；各請求等待資料端完成或取消，無跨請求狀態與背景重送。
 * 驗證：匿名路由全數拒絕；Kestrel 缺權威時不建立記錄。CAS 與隔離用明確的合成權威驗證。
 */
using System.Globalization;
using System.Text.Json;
using SpeechMessage.Access;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using SpeechMessageProducts.GoodShepherd.Core.Venue;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;

namespace SpeechMessageProducts.GoodShepherd2.Web.Venue;

/// <summary>固定路由與 F6 的授權邊界。F8 決策及資料端權限不快取。</summary>
internal static class VenueEndpoints
{
    /// <summary>F8 授權本教會可申請或取消本人的場地借用。</summary>
    internal const string Feature = "venue.book";

    /// <summary>獨立 F8 撤銷動作，須擁有該教會管理範圍且由交易重驗實際資源。</summary>
    internal const string RevokeFeature = "venue.revoke";

    /// <summary>所有端點在 F6 驗證前設定 no-store，拒絕任何匿名選擇教會。</summary>
    internal static void Map(IEndpointRouteBuilder endpoints)
    {
        var routes = endpoints.MapGroup("/api/venues")
            .AddEndpointFilter(static (invocation, next) =>
            {
                invocation.HttpContext.Response.Headers.CacheControl = "no-store";
                return next(invocation);
            })
            .AddEndpointFilter<LiffAuthenticationFilter>();
        routes.MapGet("/resources", (Delegate)ReadResourcesAsync);
        routes.MapGet("/resources/{resourceId:guid}/availability", (Delegate)ReadAvailabilityAsync);
        routes.MapGet("/bookings/{bookingId:guid}", (Delegate)ReadBookingAsync);
        routes.MapPost("/bookings", (Delegate)CreateAsync);
        routes.MapPost("/bookings/{bookingId:guid}/cancel", (Delegate)CancelAsync);
        routes.MapPost("/bookings/{bookingId:guid}/revoke", (Delegate)RevokeAsync);
    }

    /// <summary>以 F6 驗證後的聯絡人建立一次操作的服務範圍。</summary>
    private static VenueActor? ReadActor(HttpContext context) =>
        context.Items[LiffAuthenticationFilter.ActorItemKey] is LiffActor actor &&
        actor.TenantId != Guid.Empty && actor.ContactId != Guid.Empty
            ? new VenueActor(actor.TenantId, actor.ContactId) : null;

    /// <summary>權威持久資料端由 DI 登錄，不以記憶體替代跨程序原子性。</summary>
    private static VenueBookingService? Service(HttpContext context) =>
        context.RequestServices.GetService<IVenueBookingStore>() is { } store
            ? new VenueBookingService(store, context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow)
            : null;

    /// <summary>以同教會及正式會友主鍵核對本次操作，資料交易仍重驗權限及原件版本。</summary>
    private static async Task<bool> AuthorizedAsync(HttpContext context, VenueActor actor, AccessOperation operation,
        string feature = Feature)
    {
        if (context.RequestServices.GetService<IAccessPolicy>() is not { } policy) return false;
        var access = await policy.AuthorizeAsync(new Actor(actor.ContactId, actor.TenantId, GoodShepherd2Product.Name), feature,
            operation, new DataScope(actor.TenantId, actor.ContactId, null), context.RequestAborted).ConfigureAwait(false);
        return access is { Allowed: true, Scope: ScopeLevel.Tenant } || feature == Feature && access is { Allowed: true, Scope: ScopeLevel.Self };
    }

    /// <summary>只有同教會、有效且正式主鍵無重複時才發布可借用候選。</summary>
    private static async Task<IResult> ReadResourcesAsync(HttpContext context)
    {
        if (ReadActor(context) is not { } actor ||
            !await AuthorizedAsync(context, actor, AccessOperation.Read).ConfigureAwait(false)) return Reject();
        if (context.RequestServices.GetService<IVenueAvailabilityReader>() is not { } source) return Unavailable();
        var rows = await source.ReadResourcesAsync(actor, context.RequestAborted).ConfigureAwait(false);
        if (rows.Count > 100) throw new InvalidOperationException("Venue resource snapshot exceeds its capacity.");
        var ids = new HashSet<Guid>();
        if (rows.Any(row => row.TenantId != actor.TenantId || row.Id == Guid.Empty || !ids.Add(row.Id) ||
            string.IsNullOrWhiteSpace(row.Name) || row.Name.Length > 100))
            throw new InvalidOperationException("Invalid venue resource snapshot.");
        return Results.Ok(rows.Select(row => new { row.Id, row.Name }).ToArray());
    }

    /// <summary>顯示指定臺北日同一正式場地每半小時可用狀態；即時資料在正式交易重查。</summary>
    private static async Task<IResult> ReadAvailabilityAsync(Guid resourceId, HttpContext context)
    {
        if (ReadActor(context) is not { } actor ||
            !await AuthorizedAsync(context, actor, AccessOperation.Read).ConfigureAwait(false)) return Reject();
        if (resourceId == Guid.Empty) return Results.NotFound();
        var query = context.Request.Query["day"];
        if (query.Count != 1 || !DateOnly.TryParseExact(query[0], "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var day)) return Results.BadRequest();
        if (context.RequestServices.GetService<IVenueAvailabilityReader>() is not { } source) return Unavailable();
        var rows = await source.ReadDayAsync(actor, resourceId, day, context.RequestAborted).ConfigureAwait(false);
        if (rows is null) return Results.NotFound();
        if (rows.Count > 48) throw new InvalidOperationException("Venue slot snapshot exceeds its capacity.");
        var ids = new HashSet<DateTimeOffset>();
        var taipei = TimeSpan.FromHours(8);
        if (rows.Any(row => row.TenantId != actor.TenantId || row.ResourceId != resourceId ||
            DateOnly.FromDateTime(row.StartsAt.ToOffset(taipei).Date) != day ||
            row.StartsAt.UtcTicks % TimeSpan.FromMinutes(30).Ticks != 0 || !ids.Add(row.StartsAt)))
            throw new InvalidOperationException("Invalid venue slot snapshot.");
        return Results.Ok(rows.OrderBy(row => row.StartsAt).Select(row => new { row.StartsAt, row.Available }).ToArray());
    }

    /// <summary>只借用本人的原案狀態與時段。猜測別人主鍵無法取得同教會的其他記錄。</summary>
    private static async Task<IResult> ReadBookingAsync(Guid bookingId, HttpContext context)
    {
        if (ReadActor(context) is not { } actor ||
            !await AuthorizedAsync(context, actor, AccessOperation.Read).ConfigureAwait(false)) return Reject();
        if (Service(context) is not { } service) return Unavailable();
        var booking = await service.GetMineAsync(actor, bookingId, context.RequestAborted).ConfigureAwait(false);
        return booking is null ? Results.NotFound() : Present(booking, actor);
    }

    /// <summary>只收已核對的場地、半小時區間與用途，再由權威一次保留所有時段。</summary>
    private static async Task<IResult> CreateAsync(HttpContext context)
    {
        if (ReadActor(context) is not { } actor ||
            !await AuthorizedAsync(context, actor, AccessOperation.Create).ConfigureAwait(false)) return Reject();
        if (Service(context) is not { } service) return Unavailable();
        var (body, failure) = await SettingsEndpoints.ReadEditAsync<VenueBookInput>(context, 2048).ConfigureAwait(false);
        if (failure is not null) return failure;
        if (body is null || body.OperationId == Guid.Empty || body.ResourceId == Guid.Empty ||
            !TryReadExplicitInstant(body.StartsAt, out var startsAt) || !TryReadExplicitInstant(body.EndsAt, out var endsAt) ||
            startsAt <= DateTimeOffset.UnixEpoch || endsAt <= startsAt || endsAt - startsAt > TimeSpan.FromDays(1) ||
            body.Purpose is not { Length: > 0 and <= 200 } || string.IsNullOrWhiteSpace(body.Purpose) ||
            body.Attendance is < 1 or > 5000 || body.Quantity is < 1 or > 1000 ||
            body.WeeklyOccurrences is < 1 or > SlotKey.MaximumOccurrences || body.Purpose.Any(char.IsControl))
            return Results.BadRequest();

        var request = new VenueBookingRequest(DeterministicGuid.Create("goodshepherd.venue.operation", actor.TenantId, actor.ContactId, body.OperationId), body.ResourceId, startsAt, endsAt)
        {
            Purpose = body.Purpose, Attendance = body.Attendance, Quantity = body.Quantity,
            WeeklyOccurrences = body.WeeklyOccurrences
        };
        var booked = await service.CreateAsync(actor, request, context.RequestAborted).ConfigureAwait(false);
        return booked.Outcome switch
        {
            VenueBookingOutcome.Created or VenueBookingOutcome.Existing when booked.Booking is { } row => Present(row, actor),
            VenueBookingOutcome.Conflict => Results.Conflict(new { alternatives = booked.Alternatives }),
            VenueBookingOutcome.Invalid => Results.BadRequest(),
            _ => Results.NotFound()
        };
    }

    /// <summary>撤銷本人同一已保存列需要目前版本；舊版卡片及不同申請人都不釋放時段。</summary>
    private static async Task<IResult> CancelAsync(Guid bookingId, HttpContext context)
    {
        if (ReadActor(context) is not { } actor ||
            !await AuthorizedAsync(context, actor, AccessOperation.Update).ConfigureAwait(false)) return Reject();
        if (Service(context) is not { } service) return Unavailable();
        var (body, failure) = await SettingsEndpoints.ReadEditAsync<VenueCancelInput>(context, 512).ConfigureAwait(false);
        if (failure is not null) return failure;
        if (body is null || body.Version < 1 || bookingId == Guid.Empty) return Results.BadRequest();
        var outcome = await service.CancelAsync(actor, bookingId, body.Version, context.RequestAborted).ConfigureAwait(false);
        return outcome switch
        {
            VenueMutationOutcome.Applied or VenueMutationOutcome.AlreadyProcessed => Results.NoContent(),
            VenueMutationOutcome.NotFound => Results.NotFound(),
            VenueMutationOutcome.Forbidden => Reject(),
            _ => Results.Conflict()
        };
    }

    /// <summary>只有具獨立教會級撤銷權的同工可提出請求，核心再核對當前資源授權與原版本。</summary>
    private static async Task<IResult> RevokeAsync(Guid bookingId, HttpContext context)
    {
        if (ReadActor(context) is not { } actor ||
            !await AuthorizedAsync(context, actor, AccessOperation.Update, RevokeFeature).ConfigureAwait(false)) return Reject();
        if (Service(context) is not { } service) return Unavailable();
        var (body, failure) = await SettingsEndpoints.ReadEditAsync<VenueCancelInput>(context, 512).ConfigureAwait(false);
        if (failure is not null) return failure;
        if (body is null || body.Version < 1 || bookingId == Guid.Empty) return Results.BadRequest();
        return (await service.RevokeAsync(actor, bookingId, body.Version, context.RequestAborted).ConfigureAwait(false)) switch
        {
            VenueMutationOutcome.Applied or VenueMutationOutcome.AlreadyProcessed => Results.NoContent(),
            VenueMutationOutcome.NotFound or VenueMutationOutcome.Forbidden => Results.NotFound(),
            _ => Results.Conflict()
        };
    }

    /// <summary>只公布權限允許且屬於本人的回應，權威結果有錯教會時共用邊界記錄故障並拒絕發布。</summary>
    private static IResult Present(VenueBookingSnapshot booking, VenueActor actor)
    {
        if (booking.TenantId != actor.TenantId || booking.ApplicantContactId != actor.ContactId ||
            booking.BookingId == Guid.Empty) throw new InvalidOperationException("Venue booking is out of scope.");
        return Results.Ok(new { booking.BookingId, booking.ResourceId, booking.StartsAt, booking.EndsAt, booking.Version,
            booking.HoldExpiresAtUtc, booking.WeeklyOccurrences, status = booking.State.ToString() });
    }

    /// <summary>拒絕沒有 Z 或明確正負偏移的 ISO 字串，以免 JSON 轉換使用伺服器的本地時區。</summary>
    private static bool TryReadExplicitInstant(JsonElement input, out DateTimeOffset instant)
    {
        instant = default;
        if (input.ValueKind != JsonValueKind.String ||
            input.GetString() is not { Length: >= 17 and <= 40 } text ||
            (text[^1] != 'Z' && (text[^6] is not ('+' or '-') || text[^3] != ':')))
            return false;

        return input.TryGetDateTimeOffset(out instant);
    }


    /// <summary>固定預期授權拒絕，沒有租戶或角色資訊。</summary>
    private static IResult Reject() => Results.StatusCode(StatusCodes.Status403Forbidden);

    /// <summary>權威服務未配置時保留保護邊界。</summary>
    private static IResult Unavailable() => Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
}

/// <summary>客戶端只提供場地、區間與用途；正式教會及代表權限不從此取得。</summary>
/// <param name="OperationId">本頁這次操作的重送識別，只用於與權威教會及同工衍生鍵，不是案單主鍵。</param>
/// <param name="ResourceId">候選的正式場地主鍵。</param>
/// <param name="StartsAt">明確 offset 的開始瞬間。</param>
/// <param name="EndsAt">明確 offset 的結束瞬間。</param>
/// <param name="Purpose">短用途，僅供本單及權責人員查看。</param>
/// <param name="Attendance">預估人數，需核對該場地容量。</param>
/// <param name="Quantity">預估借用數量，由權威政策核對上限。</param>
/// <param name="WeeklyOccurrences">此申請每週相同起訖的總場次，未指定即一次。</param>
internal sealed record VenueBookInput(Guid OperationId, Guid ResourceId, JsonElement StartsAt, JsonElement EndsAt,
    string? Purpose, int Attendance, int Quantity = 1, int WeeklyOccurrences = 1);

/// <summary>本人取消只需要目前資料端版本，身分由 HTTP filter 決定。</summary>
/// <param name="Version">讀取當下的權威版本。</param>
internal sealed record VenueCancelInput(long Version);

/// <summary>讀取已授權的課表占用、活動及暫保留，不透露他人借用資料。</summary>
internal interface IVenueAvailabilityReader
{
    /// <summary>以已核驗教會讀有效正式資源，最多一頁完整結果。</summary>
    Task<IReadOnlyList<VenueResourceRow>> ReadResourcesAsync(VenueActor actor, CancellationToken ct);
    /// <summary>只讀某一臺北日依權威日曆與原鎖產生的 30 分鐘可用清單。</summary>
    Task<IReadOnlyList<VenueAvailabilityRow>?> ReadDayAsync(VenueActor actor, Guid resourceId, DateOnly day, CancellationToken ct);
}

/// <summary>保留維持隔離所需正式教會與正式資源 ID。</summary>
/// <param name="TenantId">權威資料所屬教會。</param>
/// <param name="Id">正式資源的穩定主鍵。</param>
/// <param name="Name">可向本教會展示的短名稱。</param>
internal sealed record VenueResourceRow(Guid TenantId, Guid Id, string Name);

/// <summary>單一群組可用格。正式時段權威仍須重查行事曆與目前保留。</summary>
/// <param name="TenantId">同次查證的正式教會。</param>
/// <param name="ResourceId">正式場地或資源 ID。</param>
/// <param name="StartsAt">臺北時區的半小時格起點。</param>
/// <param name="Available">權威讀快照當下可用，瀏覽器不把預覽當保留。</param>
internal sealed record VenueAvailabilityRow(Guid TenantId, Guid ResourceId, DateTimeOffset StartsAt, bool Available);
