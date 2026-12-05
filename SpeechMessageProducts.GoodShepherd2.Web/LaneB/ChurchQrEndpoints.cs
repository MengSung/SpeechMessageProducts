/*
檔案整體說明
目的與定位：本檔屬好牧人 2.0 線 B Web 模組，提供已驗證教會成員取得教會加好友 QR 海報 PNG 的唯讀 HTTP 端點；圖片編碼委派既有 GoodShepherd.Hosting QrImageRenderer。
主要功能與流程：端點先由共用 LIFF filter 驗證官方 ID Token，並只從本次 HttpContext.Items 讀取伺服器解析的 LiffActor。教會 ID 取自 actor.TenantId，Messaging Channel key 取自 Host 固定 LiffOptions，再由 server-owned IChurchQrProfileProvider 取得兩者完全相符的加好友網址。確認 HTTPS LINE 連結格式後才產生 PNG 並回傳附件；query、route、header 與 body 均不能指定教會、Channel 或網址。
使用邊界與維護：provider 必須只依受信任設定或已驗證資料提供 profile，且回傳的 ChurchId、ChannelKey 必須與傳入值完全相同。URL 僅允許 line.me 或 lin.ee 的 HTTPS URL，不接受 user-info、query 或 fragment。回應設為 no-store；不保存 actor、token、Session、圖片或跨請求狀態。PNG stream 由結果唯一持有並在傳輸成功、失敗或取消後釋放；renderer 自行管理 ImageSharp 像素及產圖失敗清理。組合根須註冊 profile provider 與本地 renderer adapter，Host DI 容器在停止時釋放服務。
失敗處理與驗證：缺少 actor 回 403，缺 profile 或 scope 不相符採 fail closed，非法 URL 拒絕產圖；provider／renderer 的真正故障交 Host 共用錯誤處理，不吞例外。離線測試注入合成 profile、故障 provider 與觀察型 stream，驗證 scope 不受 caller 參數影響、PNG 結果及成功／故障清理；不連 D365、LINE、SQL 或正式服務，也不代表實機驗收。
*/
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd.Hosting.QrImages;

namespace SpeechMessageProducts.GoodShepherd2.Web.LaneB;

/// <summary>單一教會與固定 Messaging Channel 的 server-owned 加好友連結投影。</summary>
/// <param name="ChurchId">由受信任資料來源確認的 Dataverse 教會主鍵。</param>
/// <param name="ChannelKey">Host 部署所選的 Messaging Channel key。</param>
/// <param name="FriendAddUrl">該 Channel 的 LINE 官方加好友 HTTPS URL，不接受呼叫端提供。</param>
internal sealed record ChurchQrProfile(Guid ChurchId, string ChannelKey, string FriendAddUrl);

/// <summary>按已驗證的教會與固定 Channel 讀取加好友設定，不保存任何 request 身分。</summary>
internal interface IChurchQrProfileProvider
{
    /// <summary>以伺服器提供的完整 scope 取得唯一 profile；缺設定時回 null 並拒絕發布。</summary>
    ChurchQrProfile? Find(string channelKey, Guid churchId);
}

/// <summary>線 B 端點消費的本地 PNG 介面，實際編碼由既有 GoodShepherd.Hosting renderer 完成。</summary>
internal interface IChurchQrRenderer
{
    /// <summary>將已驗證的 LINE 加好友 URL 轉成 caller-owned PNG stream。</summary>
    Task<Stream> RenderAsync(string content, CancellationToken cancellationToken);
}

/// <summary>把線 B 的 renderer seam 委派至既有 Hosting QR API，不複製編碼或資源生命週期。</summary>
internal sealed class ChurchQrRenderer : IChurchQrRenderer
{
    private readonly QrImageRenderer _renderer = new();

    /// <summary>直接沿用共用有界 ImageSharp／ZXing PNG 產生器，成功 stream 移交 endpoint 結果。</summary>
    public Task<Stream> RenderAsync(string content, CancellationToken cancellationToken) =>
        _renderer.RenderAsync(content, cancellationToken);
}

/// <summary>線 B 的教會加好友 QR 海報路由；只輸出經伺服器 scope 驗證的 PNG。</summary>
internal static class ChurchQrEndpoints
{
    /// <summary>映射唯一受 LIFF 驗證保護的加好友 QR 端點。</summary>
    /// <param name="endpoints">Host 的 endpoint route builder。</param>
    internal static void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapGet("/api/gs2/church/add-friend-qr", HandleAsync)
            .AddEndpointFilter<LiffAuthenticationFilter>();
    }

    /// <summary>從當次已驗 actor 與 Host 固定 Channel 推導 scope，產出由結果負責釋放的 QR PNG。</summary>
    /// <param name="context">當次 HTTP context；方法返回後不保留。</param>
    /// <param name="options">Host 的固定 Channel 對應，不接受 request 覆寫。</param>
    /// <param name="profiles">server-owned 教會設定來源。</param>
    /// <param name="renderer">既有 Hosting QR PNG renderer，無狀態且不持有跨 request 資料。</param>
    /// <returns>缺少 actor 或 profile 時為固定拒絕，成功時為 no-store PNG 附件。</returns>
    internal static async Task<IResult> HandleAsync(HttpContext context, LiffOptions options,
        IChurchQrProfileProvider profiles, IChurchQrRenderer renderer)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(renderer);

        context.Response.Headers.CacheControl = "no-store";
        if (context.Items[LiffAuthenticationFilter.ActorItemKey] is not LiffActor actor || !options.IsConfigured)
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        var profile = profiles.Find(options.MessagingChannelKey, actor.TenantId);
        if (profile is null || profile.ChurchId != actor.TenantId ||
            !string.Equals(profile.ChannelKey, options.MessagingChannelKey, StringComparison.Ordinal) ||
            !IsFriendAddUrl(profile.FriendAddUrl))
            return Results.StatusCode(StatusCodes.Status404NotFound);

        context.RequestAborted.ThrowIfCancellationRequested();
        var stream = await renderer.RenderAsync(profile.FriendAddUrl, context.RequestAborted).ConfigureAwait(false);
        if (stream is null || !stream.CanRead || !stream.CanSeek || stream.Length is < 1 or > 512 * 1024)
        {
            stream?.Dispose();
            throw new InvalidDataException("Church QR renderer returned an invalid image stream.");
        }

        stream.Position = 0;
        return Results.File(stream, "image/png", "church-add-friend-qr.png", enableRangeProcessing: false);
    }

    /// <summary>只接受固定 LINE 官方網域的 HTTPS 加好友 URL，避免資料來源被誤設為任意目的地。</summary>
    internal static bool IsFriendAddUrl(string? value)
    {
        if (value is not { Length: > 0 and <= 512 } || value.Any(char.IsControl) ||
            !Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            return false;

        var validPath = uri.Host.Equals("line.me", StringComparison.OrdinalIgnoreCase)
            ? uri.AbsolutePath.StartsWith("/R/ti/p/", StringComparison.Ordinal)
            : uri.Host.Equals("lin.ee", StringComparison.OrdinalIgnoreCase) && uri.AbsolutePath.Length > 1;
        return validPath;
    }
}
