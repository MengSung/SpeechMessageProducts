/*
檔案整體說明
目的與定位：接上 G1-9 公告建立、發布和下架的管理 API，供管理中心保留一次經核對的操作。
主要功能與流程：F6 filter 驗證本次 LIFF 主體，F8 教會級權限核可後才能讀取管理清單、小組選項或取得短期票證。提交
以同主體、原命令和原票證還原作業，交固定組織的公告服務重驗。命令只允許受眾、公告內容、目標及列版本，
教會與操作者取自當次驗證，所有資料路由先比對開頁時的權威教會；回應禁止快取。原寫入票證失效後使用獨立憑證唯讀查核同一事件。
使用邊界與維護：借用 Host 的請求串流和範圍服務，最多讀 32 KiB JSON 並清除讀取緩衝。等待 SDK
操作返回後歸還租約，不在端點重送、不保留票證或內容。合成測試驗證缺教會、異教會、權限撤銷及未知回覆。
*/
using System.Globalization;
using System.ServiceModel;
using Microsoft.Xrm.Sdk;
using SpeechMessage.Access;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd.Core.Bulletin;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;

namespace SpeechMessageProducts.GoodShepherd2.Web.Bulletin;

/// <summary>只接受本次伺服器授權的 LIFF 操作者，將同一票證綁定到一個公告命令。</summary>
internal static class BulletinAdminEndpoints
{
    private const int MaximumBodyBytes = 32 * 1024;
    private const string TicketHeader = "X-Bulletin-Operation-Ticket";

    /// <summary>在 F6 前寫入禁止快取標頭，核發與提交皆使用同一既有驗證 filter。</summary>
    internal static void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/gs2/admin/bulletin")
            .AddEndpointFilter(static (invocation, next) =>
            {
                invocation.HttpContext.Response.Headers.CacheControl = "no-store";
                return next(invocation);
            })
            .AddEndpointFilter<LiffAuthenticationFilter>();
        group.MapGet("/context", (Delegate)((HttpContext context) => IssuePageContext(context,
            context.RequestServices.GetService<BulletinAdminTickets>())));
        var scoped = group.MapGroup("").AddEndpointFilter(VerifyPageContext);
        scoped.MapGet("", (Delegate)((HttpContext context) => ReadAsync(context,
            context.RequestServices.GetService<BulletinAdministration>(), groups: false)));
        scoped.MapGet("/groups", (Delegate)((HttpContext context) => ReadAsync(context,
            context.RequestServices.GetService<BulletinAdministration>(), groups: true)));
        scoped.MapPost("/operation-ticket", (Delegate)((HttpContext context) => IssueAsync(context,
            context.RequestServices.GetService<BulletinAdministration>(), context.RequestServices.GetService<BulletinAdminTickets>())));
        scoped.MapPost("/operations", (Delegate)((HttpContext context) => SubmitAsync(context,
            context.RequestServices.GetService<BulletinAdministration>(), context.RequestServices.GetService<BulletinAdminTickets>())));
        scoped.MapPost("/operation-status", (Delegate)((HttpContext context) => ReconcileAsync(context,
            context.RequestServices.GetService<BulletinAdministration>(), context.RequestServices.GetService<BulletinAdminTickets>())));
    }

    private const string PageContextHeader = "X-Bulletin-Context";

    /// <summary>從本次 F6 actor 建立隔離頁面，回覆不含教會或會友正式識別。</summary>
    private static IResult IssuePageContext(HttpContext context, BulletinAdminTickets? tickets)
    {
        if (context.Items[LiffAuthenticationFilter.ActorItemKey] is not LiffActor actor)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        return tickets is null ? Results.StatusCode(StatusCodes.Status503ServiceUnavailable) :
            Results.Ok(new BulletinAdminTicket(tickets.IssuePageContext(actor)));
    }

    /// <summary>先相符本頁範圍才可呼叫資料端點，當次 actor 仍是唯一的伺服器授權輸入。</summary>
    internal static ValueTask<object?> VerifyPageContext(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var context = invocation.HttpContext;
        if (context.Items[LiffAuthenticationFilter.ActorItemKey] is not LiffActor actor)
            return ValueTask.FromResult<object?>(Results.StatusCode(StatusCodes.Status403Forbidden));
        var tickets = context.RequestServices.GetService<BulletinAdminTickets>();
        if (tickets is null)
            return ValueTask.FromResult<object?>(Results.StatusCode(StatusCodes.Status503ServiceUnavailable));
        var headers = context.Request.Headers[PageContextHeader];
        return headers.Count == 1 && tickets.MatchesPageContext(actor, headers[0]) ? next(invocation) :
            ValueTask.FromResult<object?>(Results.StatusCode(StatusCodes.Status428PreconditionRequired));
    }

    /// <summary>分頁參數只選當頁。資料範圍和用途權限由 F6 與 F8 確定，所有回應禁止快取。</summary>
    internal static async Task<IResult> ReadAsync(HttpContext context, BulletinAdministration? service, bool groups)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (context.Items[LiffAuthenticationFilter.ActorItemKey] is not LiffActor actor)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (service is null)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        var values = context.Request.Query["page"];
        var page = 1;
        if (values.Count > 0 && (values.Count != 1 ||
            !int.TryParse(values[0], NumberStyles.None, CultureInfo.InvariantCulture, out page) ||
            page is < 1 or > BulletinAdministration.MaximumDirectoryPage))
            return Results.BadRequest();

        try
        {
            return groups
                ? Results.Ok(await service.ReadGroupOptionsAsync(actor, page, context.RequestAborted).ConfigureAwait(false))
                : Results.Ok(await service.ReadDirectoryAsync(actor, page, context.RequestAborted).ConfigureAwait(false));
        }
        catch (UnauthorizedAccessException) { return Results.StatusCode(StatusCodes.Status403Forbidden); }
    }

    /// <summary>只在命令形狀與當下教會權限有效之後核發原作業票證。此端點無資料寫入。</summary>
    internal static async Task<IResult> IssueAsync(HttpContext context, BulletinAdministration? service, BulletinAdminTickets? tickets)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (context.Items[LiffAuthenticationFilter.ActorItemKey] is not LiffActor actor)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (service is null || tickets is null)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        var (command, rejection) = await SettingsEndpoints.ReadEditAsync<BulletinAdminCommand>(context, MaximumBodyBytes)
            .ConfigureAwait(false);
        if (rejection is not null)
            return rejection;
        if (command is null || !command.IsValid())
            return Results.BadRequest();

        try
        {
            await service.AuthorizeOperationAsync(actor, command.RequiredPermission, context.RequestAborted).ConfigureAwait(false);
            return Results.Ok(tickets.Issue(actor, command));
        }
        catch (UnauthorizedAccessException) { return Results.StatusCode(StatusCodes.Status403Forbidden); }
    }

    /// <summary>用獨立唯讀票證查原作業。查無可證明回執時回未確認，不能因此建立新作業。</summary>
    internal static async Task<IResult> ReconcileAsync(HttpContext context, BulletinAdministration? service, BulletinAdminTickets? tickets)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (context.Items[LiffAuthenticationFilter.ActorItemKey] is not LiffActor actor)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (service is null || tickets is null)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        var (command, rejection) = await SettingsEndpoints.ReadEditAsync<BulletinAdminCommand>(context, MaximumBodyBytes)
            .ConfigureAwait(false);
        if (rejection is not null)
            return rejection;
        if (command is null || !command.IsValid())
            return Results.BadRequest();

        var header = context.Request.Headers["X-Bulletin-Reconciliation-Ticket"];
        if (header.Count != 1 || tickets.Read(actor, command, header[0], reconciliation: true) is not { } operation)
            return Results.StatusCode(StatusCodes.Status412PreconditionFailed);

        try
        {
            var row = await service.ReconcileAsync(actor, command, operation, context.RequestAborted).ConfigureAwait(false);
            return row is { } confirmed ? Results.Ok(confirmed) : Results.StatusCode(StatusCodes.Status202Accepted);
        }
        catch (UnauthorizedAccessException) { return Results.StatusCode(StatusCodes.Status403Forbidden); }
        catch (BulletinWriteConflictException) { return Results.StatusCode(StatusCodes.Status202Accepted); }
    }

    /// <summary>提交時重新授權，以受保護的原事件生效。逾時或出現不明交易結果時由 Host 記錄原故障。</summary>
    internal static async Task<IResult> SubmitAsync(HttpContext context, BulletinAdministration? service, BulletinAdminTickets? tickets)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (context.Items[LiffAuthenticationFilter.ActorItemKey] is not LiffActor actor)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (service is null || tickets is null)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        var (command, rejection) = await SettingsEndpoints.ReadEditAsync<BulletinAdminCommand>(context, MaximumBodyBytes)
            .ConfigureAwait(false);
        if (rejection is not null)
            return rejection;
        if (command is null || !command.IsValid())
            return Results.BadRequest();

        var header = context.Request.Headers[TicketHeader];
        if (header.Count != 1 || tickets.Read(actor, command, header[0]) is not { } operation)
            return Results.StatusCode(StatusCodes.Status412PreconditionFailed);

        try
        {
            var ct = context.RequestAborted;
            var row = command.Action == "draft"
                ? await service.CreateDraftAsync(actor, operation, command.Title!, command.Body, command.Audience!.Value,
                    command.GroupId, ct, command.ExpiresAt).ConfigureAwait(false)
                : await service.ChangeStatusAsync(actor, command.Id!.Value, operation,
                    command.Action == "publish" ? BulletinStatus.Published : BulletinStatus.Withdrawn,
                    command.Version!, ct).ConfigureAwait(false);
            return Results.Ok(row);
        }
        catch (UnauthorizedAccessException) { return Results.StatusCode(StatusCodes.Status403Forbidden); }
        catch (ArgumentOutOfRangeException exception) when (exception.ParamName == "expiresAt") { return Results.BadRequest(); }
        catch (BulletinWriteConflictException) { return Results.Conflict(); }
        catch (FaultException<OrganizationServiceFault> exception) when (SettingsEndpoints.IsSettingsWriteConflict(exception.Detail))
        { return Results.Conflict(); }
    }
}

/// <summary>只向已驗主體交付這次原操作票證，不附作業摘要或任何 SDK 資源。</summary>
/// <param name="Ticket">同主體與原命令可以短期重送的受保護值。</param>
internal sealed record BulletinAdminTicket(string Ticket);

/// <summary>有界公告命令。草稿欄位與狀態更新欄位互斥，所有要求都拒絕額外的身分或作業欄位。</summary>
internal sealed record BulletinAdminCommand(string? Action, string? Title, string? Body, BulletinAudience? Audience,
    Guid? GroupId, DateTimeOffset? ExpiresAt, Guid? Id, string? Version)
{
    /// <summary>判斷固定命令形狀及欄位上限。正式教會與小組歸屬須由持久服務重驗。</summary>
    internal bool IsValid() => Action switch
    {
        "draft" => Id is null && Version is null && Title?.Trim() is { Length: >= 1 and <= 100 } &&
            (Body is null or { Length: <= 4000 }) &&
            (Audience == BulletinAudience.Group ? GroupId is { } group && group != Guid.Empty :
                (Audience is BulletinAudience.Everyone or BulletinAudience.Coworkers or BulletinAudience.GroupLeaders) && GroupId is null),
        "publish" or "withdraw" => Id is { } id && id != Guid.Empty && BulletinAdministration.IsVersion(Version) &&
            Title is null && Body is null && Audience is null && GroupId is null && ExpiresAt is null,
        _ => false
    };

    /// <summary>草稿只使用教會級 Create，狀態更改只使用教會級 Update。</summary>
    internal AccessOperation RequiredPermission => Action == "draft" ? AccessOperation.Create : AccessOperation.Update;
}
