/*
 * 檔案整體說明
 * 目的與定位：C-047 的管理員邀請 API，供管理中心取得一次發碼操作並沿原操作重送。
 * 主要功能與流程：每次使用共用 F6 重驗登入及選定教會，再由 F8 即時判斷教會級 Create，讀回教會當下正式 Channel。
 * 首次只簽發十分鐘的伺服器操作憑據；POST 核對憑據範圍後才以原操作呼叫線 B 的受管邀請入口。
 * 等待儲存後再驗同一發碼人、權限與配發，避免撤權或改派與回應競爭時公開邀請碼。
 * 使用邊界與維護：不接受 caller 提供教會、Channel、發碼人或用途。憑據綁定產品、Contact、教會及 Channel。
 * 沿用線 B 在測試站裝配的 F3 配發讀取。缺權威讀取或邀請持久服務時回 503。邀請服務在原子儲存及兌換時須重驗配發，避免在資料變更時舊碼可用。
 * 資源與失敗：無背景工作或可變共用資料。各步驟等待借入依賴及取消。F3 在單一短期 SDK 租約內驗組織與名額，歸還後只交付脫離資料層的識別。操作憑據與明碼只留在 no-store 回應，
 * 不回傳至未授權請求，不進網址、診斷或持久狀態。合成主機驗證撤權、跨教會及 Channel 改派拒絕。
 */
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using SpeechMessage.Access;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>管理中心權威接點，由部署驗證同一 Contact、已選教會、固定產品與當前 F3 正式 Channel。</summary>
internal interface IAdminInviteCurrentScope
{
    /// <summary>僅返回當下已驗收的測試教會及正式頻道識別，零筆或歧義均不得發碼。</summary>
    Task<InviteScope?> ResolveAsync(Actor actor, CancellationToken cancellationToken);
}

/// <summary>同一登入及配發範圍才能領發碼憑據或續辦既有邀請。</summary>
internal static class SecondAdminEndpoints
{
    /// <summary>線 C 的 F8 教會級 Create 種子功能代碼。</summary>
    internal const string Feature = "onboarding.admininvite";
    private const string OperationHeader = "X-Admin-Invite-Operation";

    /// <summary>兩條路由都先走 F6，匿名及其他產品身分在讀資料前遭拒。</summary>
    internal static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/onboarding/admin-invite/operation", PrepareAsync).AddEndpointFilter<LiffAuthenticationFilter>();
        endpoints.MapPost("/api/onboarding/admin-invite", IssueAsync).AddEndpointFilter<LiffAuthenticationFilter>();
    }

    /// <summary>已授權的管理員以目前正式 Channel 簽發新操作，不先建立任何邀請列。</summary>
    private static async Task<IResult> PrepareAsync(HttpContext context, IDataProtectionProvider protection)
    {
        context.Response.Headers.CacheControl = "no-store";
        var (identity, rejection) = await ReadAuthorizedAsync(context).ConfigureAwait(false);
        if (identity is null) return rejection!;

        string operation = ForScope(protection, identity, "GoodShepherd2.AdminInvite.Operation.v1")
            .Protect(Guid.NewGuid().ToString("D"), TimeSpan.FromMinutes(10));
        return Results.Json(new { operation });
    }

    /// <summary>原憑據須與同一發碼人、教會及目前 Channel 相符，並在儲存完成後重驗才發出明碼。</summary>
    private static async Task<IResult> IssueAsync(HttpContext context, IDataProtectionProvider protection)
    {
        context.Response.Headers.CacheControl = "no-store";
        var (identity, rejection) = await ReadAuthorizedAsync(context).ConfigureAwait(false);
        if (identity is null) return rejection!;
        var headers = context.Request.Headers[OperationHeader];
        if (headers.Count != 1 || !TryReadOperation(protection, identity, headers[0],
                "GoodShepherd2.AdminInvite.Operation.v1", out Guid operation))
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        var invites = context.RequestServices.GetRequiredService<IInviteCodeService>();
        var request = new InviteIssueRequest(identity.Scope, InvitePurpose.Administrator, operation, identity.ContactId, null);
        IssuedInvite invite = await invites.IssueAsync(request, context.RequestAborted).ConfigureAwait(false);
        var (current, currentRejection) = await ReadAuthorizedAsync(context).ConfigureAwait(false);
        if (current is null) return currentRejection!;
        if (current != identity) return Results.StatusCode(StatusCodes.Status403Forbidden);

        if (invite.InviteId == Guid.Empty || invite.Code is not { Length: 8 } || !invite.Code.All(char.IsAsciiLetterOrDigit))
            throw new InvalidOperationException("The administrator invitation could not be confirmed.");

        return Results.Json(new { code = invite.Code, expiresAt = invite.ExpiresAt });
    }

    /// <summary>不依賴 LIFF 頁面顯示的角色字串。正式 F8 必須在每個 GET 或 POST 即時回覆同教會 Create。</summary>
    /// <param name="context">當次已由 LIFF filter 驗證的 HTTP 請求。</param>
    /// <returns>固定教會與 Channel 範圍，或不含敏感值的 HTTP 拒絕結果。</returns>
    internal static async Task<(AuthorizedScope? Identity, IResult? Failure)> ReadAuthorizedAsync(HttpContext context)
    {
        if (context.Items[LiffAuthenticationFilter.ActorItemKey] is not LiffActor current ||
            current.ContactId == Guid.Empty || current.TenantId == Guid.Empty)
            return (null, Results.StatusCode(StatusCodes.Status403Forbidden));
        var services = context.RequestServices;
        var scopes = services.GetService<IAdminInviteCurrentScope>();
        var authority = scopes is null ? services.GetService<MenuJobChannelAuthority>() : null;
        if (services.GetService<IAccessPolicy>() is not { } access ||
            (scopes is null && authority is null) ||
            services.GetService<IServiceProviderIsService>() is not { } registrations ||
            !registrations.IsService(typeof(IInviteCodeService)))
            return (null, Results.StatusCode(StatusCodes.Status503ServiceUnavailable));

        var actor = new Actor(current.ContactId, current.TenantId, GoodShepherd2Product.Name);
        var authorization = await access.AuthorizeAsync(actor, Feature, AccessOperation.Create,
            new DataScope(actor.TenantId, null, null), context.RequestAborted).ConfigureAwait(false);
        if (!authorization.Allowed || authorization.Scope != ScopeLevel.Tenant)
            return (null, Results.StatusCode(StatusCodes.Status403Forbidden));
        var scope = scopes is not null
            ? await scopes.ResolveAsync(actor, context.RequestAborted).ConfigureAwait(false)
            : ReadF3Scope(authority!, actor, context.RequestAborted);
        return scope is { ChannelId: var channel, ChurchId: var church } resolved &&
            channel != Guid.Empty && church == actor.TenantId
            ? (new AuthorizedScope(actor.ContactId, resolved), null)
            : (null, Results.StatusCode(StatusCodes.Status403Forbidden));
    }

    /// <summary>
    /// 以 F8 已驗的教會及固定測試組織重讀線 B 的 F3 配發。查詢在同一 SDK 租約核對實際組織、
    /// 反向教會及部署 Channel，歸還租約後才交付純值。不快取跨請求授權結果。
    /// </summary>
    private static InviteScope? ReadF3Scope(MenuJobChannelAuthority authority, Actor actor, CancellationToken ct)
    {
        var scope = new JobScope(GoodShepherd2Product.Name,
            D365TenantApplicationAccountLookup.TestOrganizationId, actor.TenantId);
        return authority.ResolveCurrent(scope, ct) is { } current
            ? new InviteScope(actor.TenantId, current.Id)
            : null;
    }

    /// <summary>用途、正式發碼者、教會及頻道各自隔離。每次只借用 Host 金鑰環，不保存用途憑據。</summary>
    /// <param name="protection">Host 管理且跨執行個體穩定的資料保護 provider。</param>
    /// <param name="identity">本次請求剛完成 F6、F8 與 F3 核對的純值範圍。</param>
    /// <param name="purpose">入口專用的固定保護用途，用來隔離不同發碼流程的短期 token。</param>
    /// <returns>已依操作者、教會及 Channel 分區的限時 protector。</returns>
    internal static ITimeLimitedDataProtector ForScope(IDataProtectionProvider protection, AuthorizedScope identity,
        string purpose) =>
        protection.CreateProtector(purpose,
            identity.ContactId.ToString("N"), identity.Scope.ChurchId.ToString("N"), identity.Scope.ChannelId.ToString("N"))
            .ToTimeLimitedDataProtector();

    /// <summary>只接受 Host 簽發且未過期的固定憑據，不能使用可自行生成的任意 UUID 啟動發碼。</summary>
    /// <param name="protection">Host 管理的資料保護 provider。</param>
    /// <param name="identity">目前請求重新驗證後的發碼人及 F3 範圍。</param>
    /// <param name="value">單一操作標頭中的限時保護值。</param>
    /// <param name="purpose">簽發該值時使用的固定入口用途。</param>
    /// <param name="operation">只有成功解封且為非空 GUID 時才輸出的原作業識別。</param>
    /// <returns>值與簽發者、教會、Channel 及用途全部相符時為 true。</returns>
    internal static bool TryReadOperation(IDataProtectionProvider protection, AuthorizedScope identity, string? value,
        string purpose, out Guid operation)
    {
        operation = Guid.Empty;
        if (value is not { Length: > 0 and <= 256 } ||
            value.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_')))
            return false;
        try
        {
            return Guid.TryParseExact(ForScope(protection, identity, purpose).Unprotect(value), "D", out operation) &&
                operation != Guid.Empty;
        }
        catch (CryptographicException) { return false; }
    }

    /// <summary>單一請求的正式發碼人和範圍；不保存原 LINE 憑據或對其他請求發布。</summary>
    internal sealed record AuthorizedScope(Guid ContactId, InviteScope Scope);
}
