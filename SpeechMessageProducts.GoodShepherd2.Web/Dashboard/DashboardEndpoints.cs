/*
檔案整體說明
目的與定位：G4-4 真實產品 HTTP 路由、固定 SpeechMessage LIFF 空殼與每次營運授權。
主要功能與流程：先以 F6 官方驗證器核對已固定的音訊科技 Login Channel，再要求該平台 F8
即時讀取授權。只在同一已驗 subject、產品、組織、平台、固定 Read feature 及 Tenant scope 相符後，
讀同一現行資料端的已發布完整快照。資料讀回後重驗同一 Contact 仍有權，才回可用名額和剩餘點數。
使用邊界與維護：每次權限決策及 token 只由本請求保留，無 Session、權限快取、SDK 或原始資料來源。
沒有已啟用設定時，頁面資產和資料路由均不可用。授權埠與已發布投影須提供非 D365 即時存取。透過主機依賴借入 owner，逾時或取消後
完整 await 才返回。來源故障經共用診斷，固定拒絕不回供應商本文。HTML 與腳本為嵌入資產，不受公開
靜態檔案路徑規則影響。GET/HEAD 只可走白名單別名，response 及資產 stream 在返回前釋放。
*/
using SpeechMessage.Access;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd.Core.Dashboard;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessageProducts.GoodShepherd2.Web.Dashboard;

/// <summary>一次已驗 subject 的固定 F8 查詢。只交純值，不保存 ID Token、Session 或完整 HTTP context。</summary>
/// <param name="Scope">伺服器部署固定的產品、組織與平台帳戶。</param>
/// <param name="LoginChannelId">本次 F6 已驗的音訊科技 Login Channel。</param>
/// <param name="Subject">官方已驗 LINE 主體，只能在本次查詢期間使用。</param>
/// <param name="Feature">營運儀表板專用 feature，不能沿用其他 F8 功能權限。</param>
/// <param name="Operation">固定 Read。</param>
/// <param name="ExpiresAt">本次 F6 已驗身分到期點，過期後不可再解析或授權。</param>
internal sealed record DashboardOperatorRequest(DashboardScope Scope, string LoginChannelId, string Subject,
    string Feature, AccessOperation Operation, DateTimeOffset ExpiresAt = default)
{
    /// <summary>只顯示型別以免輸出 LINE 主體或正式平台識別。</summary>
    public override string ToString() => nameof(DashboardOperatorRequest);
}

/// <summary>F8 當次決策的具名讀回，包含完整關聯及正式對應 Contact。</summary>
/// <param name="Request">權威實際處理的本次查詢，不可用其他請求回條替代。</param>
/// <param name="ContactId">目前有效且屬同平台的正式 Contact。</param>
/// <param name="Decision">即時 F8 Read 決策，僅 Tenant 允許此營運來源。</param>
internal sealed record DashboardOperatorReadback(DashboardOperatorRequest Request, Guid ContactId, AccessDecision Decision)
{
    /// <summary>避免一般診斷輸出權限和關聯識別。</summary>
    public override string ToString() => nameof(DashboardOperatorReadback);
}

/// <summary>核定部署提供的不查 D365 營運 F8 即時授權，引擎未接通時功能停用。</summary>
internal interface IDashboardAccessAuthority
{
    /// <summary>
    /// 以已驗 audience/sub 解析目前同一固定平台的有效 Contact，對固定 feature／Read 重新取得
    /// 當次 F8 權限。須能辨識即時撤權。禁止記憶體後備、舊准許快取、名稱判斷或直接查 D365。
    /// 權威拒絕或找不到回 null，連線或權限來源故障傳原例外。單次資料與資源在完成後釋放。
    /// </summary>
    Task<DashboardOperatorReadback?> AuthorizeAsync(DashboardOperatorRequest request, CancellationToken ct);
}

/// <summary>營運資料及頁面資產的產品層唯讀入口。</summary>
internal static class DashboardEndpoints
{
    private const string Feature = "operations.dashboard";
    private const string AssetRoot = "GS2.OperationDashboard.";

    /// <summary>沒有可信啟用描述子就不建立 API 路由，避免保留可探測的公開端點。</summary>
    internal static void Map(IEndpointRouteBuilder endpoints)
    {
        if (endpoints.ServiceProvider.GetService<DashboardDeployment>() is null) return;
        endpoints.MapGet("/api/gs2/operations/dashboard", ReadAsync);
    }

    /// <summary>只回頁面空殼。只靠固定 path 的顯式資產對應，通用靜態 FileProvider 沒有檔案。</summary>
    internal static async Task ServeLiffAssetsAsync(HttpContext context, RequestDelegate next)
    {
        var asset = context.Request.Path.Value switch
        {
            "/speechmessage/operations" or "/speechmessage/operations/" or "/speechmessage/operations/index.html"
                => ("index.html", "text/html; charset=utf-8"),
            "/speechmessage/operations/read.js" => ("read.js", "text/javascript; charset=utf-8"),
            _ => default
        };
        if (asset.Item1 is null || context.Request.PathBase.Value?.EndsWith("/liff", StringComparison.Ordinal) != true ||
            !(HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method)))
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        await using var stream = typeof(DashboardEndpoints).Assembly.GetManifestResourceStream(AssetRoot + asset.Item1)
            ?? throw new InvalidOperationException("營運儀表板固定資產不存在。");
        SafeHeaders(context.Response);
        context.Response.ContentType = asset.Item2;
        context.Response.ContentLength = stream.Length;
        if (!HttpMethods.IsHead(context.Request.Method))
            await stream.CopyToAsync(context.Response.Body, context.RequestAborted).ConfigureAwait(false);
    }

    /// <summary>已驗的身份與有效權限是每次讀取已發布快照的前置，不能用快照或角色名稱當授權快取。</summary>
    private static async Task<IResult> ReadAsync(HttpContext context, DashboardDeployment deployment,
        LiffIdTokenVerifier verifier, IDashboardAccessAuthority access, IDashboardDataAuthority data,
        TimeProvider clock, ExceptionDiagnostics diagnostics)
    {
        SafeHeaders(context.Response);
        var authorization = context.Request.Headers.Authorization;
        if (authorization.Count != 1 || authorization[0] is not { } header ||
            !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) || header.Length is <= 7 or > 16_391)
            return Results.Unauthorized();
        string token = header[7..];
        if (token.Any(value => value <= ' ' || value > '~' || value == ',')) return Results.Unauthorized();

        var ct = context.RequestAborted;
        LiffIdentity identity;
        try { identity = await verifier.VerifyAsync(token, deployment.LoginChannelId, ct).ConfigureAwait(false); }
        catch (LiffVerificationException failure) when (!failure.IsServiceFailure) { return Results.Unauthorized(); }
        catch (LiffVerificationException failure)
        {
            diagnostics.Report(failure.InnerException ?? failure, "GoodShepherd2.OperationsDashboard.Verify", ct);
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        var request = new DashboardOperatorRequest(deployment.Scope, deployment.LoginChannelId, identity.UserId,
            Feature, AccessOperation.Read, identity.ExpiresAt);
        var contact = AuthorizedContact(await access.AuthorizeAsync(request, deadline.Token).ConfigureAwait(false), request);
        deadline.Token.ThrowIfCancellationRequested();
        if (contact is null)
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        var readback = await data.ReadLatestAsync(deployment.Scope, deadline.Token).ConfigureAwait(false);
        deadline.Token.ThrowIfCancellationRequested();
        if (readback is null || readback.CurrentDataBindingId == Guid.Empty || readback.Snapshot is not { } snapshot)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (readback.Scope != deployment.Scope || snapshot.Scope != deployment.Scope || snapshot.Generation <= 0 ||
            snapshot.AvailableSlots is < 0 or > DashboardSnapshotJob.MaximumDisplayCount ||
            snapshot.RemainingMessageQuota is < 0 or > DashboardSnapshotJob.MaximumDisplayCount)
            throw new InvalidOperationException("營運已發布快照無法確認本平台範圍。");
        if (snapshot.DataBindingId != readback.CurrentDataBindingId ||
            !DashboardSnapshotJob.IsCurrent(snapshot.CapturedAtUtc, clock.GetUtcNow()))
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        // 快照讀取期間可能撤權或改綁。每次回應前以同一已驗主體重驗，已讀快照不得作為授權憑據。
        var currentContact = AuthorizedContact(await access.AuthorizeAsync(request, deadline.Token).ConfigureAwait(false), request);
        deadline.Token.ThrowIfCancellationRequested();
        var now = clock.GetUtcNow();
        if (identity.ExpiresAt <= now) return Results.Unauthorized();
        if (currentContact != contact) return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (!DashboardSnapshotJob.IsCurrent(snapshot.CapturedAtUtc, now))
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        return Results.Ok(new { availableSlots = snapshot.AvailableSlots, remainingMessageQuota = snapshot.RemainingMessageQuota });
    }

    /// <summary>只接受本次固定查詢、同 scope 及仍有效的正式 Contact；權限或關聯無法確認即拒絕。</summary>
    private static Guid? AuthorizedContact(DashboardOperatorReadback? proof, DashboardOperatorRequest request) =>
        proof is { Decision: { Allowed: true, Scope: ScopeLevel.Tenant } } &&
        proof.Request == request && proof.ContactId != Guid.Empty ? proof.ContactId : null;

    /// <summary>固定禁止快取、來源洩漏及瀏覽器猜測回應類型。</summary>
    private static void SafeHeaders(HttpResponse response)
    {
        response.Headers.CacheControl = "no-store";
        response.Headers["X-Content-Type-Options"] = "nosniff";
        response.Headers["Referrer-Policy"] = "no-referrer";
    }
}
