/*
檔案整體說明
目的與定位：在好牧人 2.0 的 G2-1 提供代禱表單及小組代登的固定 LIFF 端點。
主要功能與流程：F6 驗證每次請求。顯示輸入表單前先核發確認當次頁面所屬教會的 context 票；
所有業務端點要求該票與目前 F6 actor 一致，切換教會立即拒絕。代禱另核發綁人綁教會的原作業票，
同票重送只提交原意圖。
代登名單先向權威取得本組候選，檢查完整正式主鍵再一次發布。同名不同 ID 保留，重複 ID 拒絕。
POST 只辨識正式 Contact ID、週鍵或票證及正文。資料擁有者仍須在同一操作重驗現行配發、綁定、
小組及 F8；動作不得要求伺服器相信客戶端教會、角色或登入資訊。
使用邊界與維護：端點只借用 DI 與本請求的 body，租用的輸入緩衝在完成、故障或取消時清除歸還。
正文及票證只存活到單次依賴呼叫結束，不寫入診斷、快取、回覆或背景工作。寫入未知沿原票對帳；
真正例外交 Host 診斷。缺權威服務回 503，操作結果不含其他會友資料。測試以合成端驗隔離與重送。
*/
using System.Buffers;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessageProducts.GoodShepherd2.Web.Daily;

/// <summary>查閱與寫入都由當次資料擁有者即時核對目前配發、F8 小組級資格及所選受權成員。</summary>
internal interface IDailyProxyAttendance
{
    /// <summary>只交付本小組的完整脫離 SDK 快照；來源不可確證回空值，正常零筆回空集合。</summary>
    Task<IReadOnlyList<DailyProxyMember>?> ReadAsync(LiffActor actor, CancellationToken ct);

    /// <summary>同次操作核對本組、正式週鍵、代登窗口與唯一鍵。未明結果沿同組同人同週原鍵查回。</summary>
    Task<DailyProxyResult> SubmitAsync(LiffActor actor, Guid member, DateTime week, CancellationToken ct);
}

/// <summary>從已授權名單投影的最小顯示資料，主鍵是資料庫正式 Contact ID。</summary>
internal sealed record DailyProxyMember(Guid Id, string Name);

/// <summary>代登擁有者判定的固定結果。拒絕或未知不帶對象識別。</summary>
internal enum DailyProxyResult
{
    /// <summary>已確認本週原資料或本次建立。</summary>
    RecordedOrExisting,
    /// <summary>對象、作用範圍或目前小組授權不符，未寫入。</summary>
    Forbidden,
    /// <summary>已核對作用範圍，但週鍵不在可補登窗口。</summary>
    OutsideWindow,
    /// <summary>未能證明原交易終態，應續查同一鍵。</summary>
    ReconciliationRequired
}

/// <summary>本次主體、配發或原教會授權已失效，由 LIFF 拒絕或 Webhook 靜默結束。</summary>
internal sealed class DailyPrayerDeniedException() : Exception("代禱範圍已失效。");

/// <summary>正式代禱資料端只在同鍵提交結果未明時回此訊號，訊息不得帶本文、票證或使用者識別。</summary>
internal sealed class DailyPrayerReconciliationRequiredException(Exception? cause = null)
    : Exception("代禱原作業有待對帳。", cause);

/// <summary>只向已核身的本次 actor 發布最小結果，未接資料擁有者時不接受任何代寫。</summary>
internal static class DailyEndpoints
{
    private const int MaximumBodyBytes = 12_288;
    private const int MaximumProxyMembers = 5_000;
    private static readonly JsonSerializerOptions Forms = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        MaxDepth = 2
    };

    /// <summary>所有方法由既有 F6 filter 保護。使用固定路徑，不從前端讀取租戶與產品設定。</summary>
    internal static void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var daily = endpoints.MapGroup("/api/gs2/daily");
        daily.MapGet("/context", (Delegate)IssueContext).AddEndpointFilter<LiffAuthenticationFilter>();
        var operations = daily.MapGroup("")
            .AddEndpointFilter<DailyAccessBoundary>()
            .AddEndpointFilter<LiffAuthenticationFilter>()
            .AddEndpointFilter<DailyContextFilter>();
        operations.MapGet("/prayer-ticket", (Delegate)((HttpContext context) => IssuePrayerTicketAsync(
            context, context.RequestServices.GetService<DailyPrayerTickets>(), context.RequestServices.GetService<PrayerService>())));
        operations.MapPost("/prayer", (Delegate)((HttpContext context) => SubmitPrayerAsync(
            context, context.RequestServices.GetService<DailyPrayerTickets>(), context.RequestServices.GetService<PrayerService>())));
        operations.MapGet("/proxy-directory", (Delegate)((HttpContext context) => ReadProxyDirectoryAsync(
            context, context.RequestServices.GetService<IDailyProxyAttendance>())));
        operations.MapPost("/proxy", (Delegate)((HttpContext context) => SubmitProxyAsync(
            context, context.RequestServices.GetService<IDailyProxyAttendance>())));
    }

    /// <summary>顯示表單前，以當次 F6 actor 核發只供該教會日常頁使用的 context 票證。</summary>
    private static IResult IssueContext(HttpContext context)
    {
        var actor = Actor(context);
        if (actor is null)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        var tickets = context.RequestServices.GetService<DailyPrayerTickets>();
        return tickets is null ? Results.StatusCode(StatusCodes.Status503ServiceUnavailable)
            : Results.Ok(new { contextTicket = tickets.IssueContext(actor) });
    }

    /// <summary>只有專用寫入器存在時才核發短時原作業。當次 actor 取自 F6，且票證回覆禁止快取。</summary>
    internal static Task<IResult> IssuePrayerTicketAsync(HttpContext context, DailyPrayerTickets? tickets, PrayerService? service)
    {
        var actor = Actor(context);
        return Task.FromResult(actor is null ? Results.StatusCode(StatusCodes.Status403Forbidden)
            : tickets is null || service is null ? Results.StatusCode(StatusCodes.Status503ServiceUnavailable)
            : Results.Ok(new { operationTicket = tickets.Issue(actor) }));
    }

    /// <summary>用原票證核對固定組織、教會與會友，再提交有界正文。未知狀態只讓呼叫端以同票查回。</summary>
    internal static async Task<IResult> SubmitPrayerAsync(HttpContext context, DailyPrayerTickets? tickets,
        PrayerService? service)
    {
        var actor = Actor(context);
        if (actor is null)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (tickets is null || service is null)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (InvalidEncoding(context.Request) is { } failure)
            return failure;

        var ct = context.RequestAborted;
        var form = await ReadFormAsync<PrayerForm>(context.Request.Body, ct).ConfigureAwait(false);
        if (form?.Body is not { Length: > 0 and <= 2000 } body || string.IsNullOrWhiteSpace(body))
            return Results.BadRequest();
        if (tickets.Read(actor, form.OperationTicket) is not Guid original)
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        try
        {
            var origin = PrayerSubmissionOrigin.FromLiff(tickets.ChannelId, original);
            await service.SubmitAsync(new AttendanceScope(tickets.OrganizationId, actor.TenantId), actor.ContactId,
                origin, body, ct).ConfigureAwait(false);
            return Results.Ok();
        }
        catch (DailyPrayerDeniedException)
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }
        catch (DailyPrayerReconciliationRequiredException error)
        {
            context.RequestServices?.GetService<ExceptionDiagnostics>()?.Report(error, "GoodShepherd2.Daily.Prayer", ct);
            return Results.StatusCode(StatusCodes.Status202Accepted);
        }
    }

    /// <summary>先驗證在精確目錄內的唯一主鍵與有界顯示資料，才發布與來源集合分離的快照。</summary>
    internal static async Task<IResult> ReadProxyDirectoryAsync(HttpContext context, IDailyProxyAttendance? service)
    {
        var actor = Actor(context);
        if (actor is null)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (service is null)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        var ct = context.RequestAborted;
        var candidates = await service.ReadAsync(actor, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (candidates is null)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (candidates.Count > MaximumProxyMembers)
            throw new InvalidOperationException("代登名單超過容量。");

        var ids = new HashSet<Guid>(candidates.Count);
        var members = new List<DailyProxyMember>(candidates.Count);
        foreach (var member in candidates)
        {
            if (members.Count == MaximumProxyMembers || member is not { Id: var id, Name: { Length: > 0 and <= 200 } name } ||
                string.IsNullOrWhiteSpace(name) || id == Guid.Empty || !ids.Add(id))
                throw new InvalidOperationException("代登名單缺少唯一正式識別。");
            members.Add(member);
        }

        return Results.Ok(new { members = members.AsReadOnly() });
    }

    /// <summary>寫入端即時核對 actor 與同教會同組成員，並用伺服器週界拒絕超過兩週的補登。</summary>
    internal static async Task<IResult> SubmitProxyAsync(HttpContext context, IDailyProxyAttendance? service)
    {
        var actor = Actor(context);
        if (actor is null)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (service is null)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (InvalidEncoding(context.Request) is { } failure)
            return failure;

        var ct = context.RequestAborted;
        var form = await ReadFormAsync<ProxyForm>(context.Request.Body, ct).ConfigureAwait(false);
        if (form is null || form.ContactId == Guid.Empty ||
            !DateOnly.TryParseExact(form.LocalSunday, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var date) || date.DayOfWeek != DayOfWeek.Sunday)
            return Results.BadRequest();
        var result = await service.SubmitAsync(actor, form.ContactId, date.ToDateTime(TimeOnly.MinValue), ct)
            .ConfigureAwait(false);
        return result switch
        {
            DailyProxyResult.RecordedOrExisting => Results.Ok(),
            DailyProxyResult.Forbidden => Results.StatusCode(StatusCodes.Status403Forbidden),
            DailyProxyResult.OutsideWindow => Results.BadRequest(),
            DailyProxyResult.ReconciliationRequired => Results.StatusCode(StatusCodes.Status202Accepted),
            _ => throw new InvalidOperationException("不支援的代登結果。")
        };
    }

    /// <summary>當次 F6 filter 借出的 actor 只在本端點呼叫中使用，讀寫結果禁止快取。</summary>
    private static LiffActor? Actor(HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.RequestAborted.ThrowIfCancellationRequested();
        return context.Items[LiffAuthenticationFilter.ActorItemKey] as LiffActor;
    }

    /// <summary>早期拒絕錯格式及過長 header。無 Content-Length 的請求仍由下層限定讀取長度。</summary>
    private static IResult? InvalidEncoding(HttpRequest request) =>
        !request.HasJsonContentType() ? Results.StatusCode(StatusCodes.Status415UnsupportedMediaType)
        : request.ContentLength > MaximumBodyBytes ? Results.StatusCode(StatusCodes.Status413PayloadTooLarge) : null;

    /// <summary>有界讀取後嚴格反序列化。body 仍由主機持有，含正文的池化緩衝在任何路徑清除後歸還。</summary>
    private static async Task<T?> ReadFormAsync<T>(Stream stream, CancellationToken ct) where T : class
    {
        var data = ArrayPool<byte>.Shared.Rent(MaximumBodyBytes + 1);
        try
        {
            var length = await stream.ReadAtLeastAsync(data.AsMemory(0, MaximumBodyBytes + 1), MaximumBodyBytes + 1,
                false, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return length > MaximumBodyBytes ? null : JsonSerializer.Deserialize<T>(data.AsSpan(0, length), Forms);
        }
        catch (JsonException)
        {
            return null;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(data, clearArray: true);
        }
    }

    /// <summary>代禱的固定 JSON 形狀。正文和票證只借用於操作。</summary>
    private sealed record PrayerForm(string OperationTicket, string Body);

    /// <summary>代登 JSON 只接目標及台北週鍵。教會、小組或角色都由正式擁有者得出。</summary>
    private sealed record ProxyForm(Guid ContactId, string LocalSunday);
}

/// <summary>F6 之後再將已驗 actor 與初始頁面票比對。票證不授予讀寫權、沒有跨請求保留。</summary>
internal sealed class DailyContextFilter : IEndpointFilter
{
    /// <summary>只用一份當頁原票比對，不得從 query、body 或 cookie 取得。</summary>
    internal const string HeaderName = "X-GS2-Daily-Context";

    /// <summary>舊頁面、過期或範圍改變時在讀 body 或查業務資料之前回 428，要求清除舊頁資料。</summary>
    public ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        http.Response.Headers.CacheControl = "no-store";
        http.RequestAborted.ThrowIfCancellationRequested();
        var tickets = http.RequestServices.GetService<DailyPrayerTickets>();
        var header = http.Request.Headers[HeaderName];
        if (http.Items[LiffAuthenticationFilter.ActorItemKey] is not LiffActor actor || tickets is null ||
            header.Count != 1 || !tickets.MatchesContext(actor, header[0]))
            return ValueTask.FromResult<object?>(Results.StatusCode(StatusCodes.Status428PreconditionRequired));
        http.Items[DailyAccessBoundary.VerifiedPage] = true;
        return next(context);
    }
}

/// <summary>區分 F6 已無 actor 與有效頁面的業務拒絕，讓舊頁清除全部資料。</summary>
internal sealed class DailyAccessBoundary : IEndpointFilter
{
    /// <summary>當次請求的非秘密完成標記，請求結束即清除，不依用戶輸入或跨請求保存。</summary>
    internal static readonly object VerifiedPage = new();

    /// <summary>F6 若先拒絕範圍，在內側頁面票獲驗前用 428 要求清除。不改動已驗頁面的正常業務結果。</summary>
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        http.Response.Headers.CacheControl = "no-store";
        http.Items.Remove(VerifiedPage);
        try
        {
            var result = await next(context).ConfigureAwait(false);
            return !http.Items.ContainsKey(VerifiedPage) &&
                result is IStatusCodeHttpResult { StatusCode: StatusCodes.Status403Forbidden }
                    ? Results.StatusCode(StatusCodes.Status428PreconditionRequired) : result;
        }
        finally
        {
            http.Items.Remove(VerifiedPage);
        }
    }
}
