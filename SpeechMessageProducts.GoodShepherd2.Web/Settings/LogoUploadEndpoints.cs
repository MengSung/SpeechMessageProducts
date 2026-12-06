/*
檔案整體說明
目的與定位：G1-6 教會識別卡的 Logo 票證與 PNG 上傳入口，由線 B 組合並套用 LIFF 驗證。
主要功能與流程：核對當前表單版號及標記，再要求 F8 正式授權及目前設定讀回以核發票證。
上傳驗證同主體票證與有界 PNG，借用原請求串流交 C-036 持久發布及設定寫入，返回前續排同作業宮格換版。
使用邊界與維護：教會、操作者與作業均由伺服器決定，網址與操作結果不接受用戶轉交。回應禁止快取。
HTTP Host 擁有原串流，本入口只借用到所有非同步工作結束。檔案、SQL 鎖與 D365 租約由下游歸還。
拒絕未授權、票證異常、版本過期及非 PNG。真正故障交既有 Host 告警，同作業可用原票證發起唯讀查證。
*/
using System.Globalization;
using SpeechMessage.Assets;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd.Core.TenantSettings;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;

namespace SpeechMessageProducts.GoodShepherd2.Web.Settings;

/// <summary>單次作用域的上傳依賴，由唯一 Host 組合根注入。沒有可變作業狀態。</summary>
internal sealed record LogoUploadServices(LogoUploadTickets Tickets, LogoChangeHandler Publisher,
    SqlTrackedLogoRegistry Registry, ChurchLogoReferenceAuthority Authority, MenuJobChannelAuthority Channels,
    IMenuSetService Menus);

/// <summary>要求 LIFF 身分及 F8 修改權限的票證核發與上傳。部署未配置時停止接單。</summary>
internal static class LogoUploadEndpoints
{
    private const string Route = "/api/gs2/admin/settings/church-logo";
    private const string VersionHeader = "X-Logo-Settings-Version";
    private const string TicketHeader = "X-Logo-Upload-Ticket";
    private const int MaximumLogoBytes = 1024 * 1024;

    /// <summary>只映射固定路由，所有操作在解析教會或讀取本文前先走共用 LIFF filter。</summary>
    internal static void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost(Route + "/operation", (Delegate)((HttpContext context) => IssueAsync(context,
            context.RequestServices.GetService<TenantSettingsHostService>(),
            context.RequestServices.GetService<LogoUploadServices>()))).AddEndpointFilter<LiffAuthenticationFilter>();
        endpoints.MapPut(Route, (Delegate)((HttpContext context) => UploadAsync(context,
            context.RequestServices.GetService<TenantSettingsHostService>(),
            context.RequestServices.GetService<LogoUploadServices>()))).AddEndpointFilter<LiffAuthenticationFilter>();
    }

    /// <summary>只有表單、角色與當前版本一致才能核發一次性業務識別，原票證可供同次重送。</summary>
    internal static async Task<IResult> IssueAsync(HttpContext context, TenantSettingsHostService? settings,
        LogoUploadServices? upload)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (context.Items[LiffAuthenticationFilter.ActorItemKey] is not LiffActor actor)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (settings is null || upload is null)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        var version = context.Request.Headers[VersionHeader];
        var match = context.Request.Headers.IfMatch;
        if (version.Count != 1 || !int.TryParse(version[0], NumberStyles.None, CultureInfo.InvariantCulture, out var expected) ||
            expected <= 0 || match.Count != 1 || match[0] != settings.CreateEditTag(actor, expected))
            return Results.StatusCode(StatusCodes.Status412PreconditionFailed);
        try
        {
            if (!await settings.IsCurrentLogoEditAsync(actor, expected, context.RequestAborted).ConfigureAwait(false))
                return Results.Conflict();
            return Results.Ok(new { ticket = upload.Tickets.Issue(actor, expected) });
        }
        catch (TenantSettingsPermissionDeniedException) { return Results.StatusCode(StatusCodes.Status403Forbidden); }
    }

    /// <summary>驗證同教會票證並借用有界本文。重送由 C-036 查證原提交，成功後以原意圖續排。</summary>
    internal static async Task<IResult> UploadAsync(HttpContext context, TenantSettingsHostService? settings,
        LogoUploadServices? upload)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (context.Items[LiffAuthenticationFilter.ActorItemKey] is not LiffActor actor)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (settings is null || upload is null)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        var ticket = context.Request.Headers[TicketHeader];
        if (ticket.Count != 1 || upload.Tickets.Read(actor, ticket[0]) is not { } operation)
            return Results.StatusCode(StatusCodes.Status412PreconditionFailed);
        if (!string.Equals(context.Request.ContentType, "image/png", StringComparison.OrdinalIgnoreCase))
            return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        if (context.Request.ContentLength > MaximumLogoBytes)
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);

        try
        {
            var stored = await settings.PublishChurchLogoAsync(actor, operation.Id, operation.ExpectedVersion,
                context.Request.Body, upload.Publisher, upload.Registry, upload.Authority, context.RequestAborted)
                .ConfigureAwait(false);
            await settings.QueueChurchLogoSwapAsync(actor, stored.Version, upload.Channels, upload.Menus, context.RequestAborted)
                .ConfigureAwait(false);
            context.Response.Headers.ETag = settings.CreateEditTag(actor, stored.Version);
            return Results.Ok(new { version = stored.Version });
        }
        catch (TenantSettingsPermissionDeniedException) { return Results.StatusCode(StatusCodes.Status403Forbidden); }
        catch (TenantSettingVersionConflictException) { return Results.Conflict(); }
        catch (AssetRejectedException ex) when (ex.Code == "busy") { return Results.StatusCode(StatusCodes.Status503ServiceUnavailable); }
        catch (AssetRejectedException ex) when (ex.Code is "format" or "dimensions" or "invalid-image" or "png-too-large")
        { return Results.BadRequest(); }
        catch (LogoInputException) { return Results.BadRequest(); }
    }
}
