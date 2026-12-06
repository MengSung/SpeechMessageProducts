/*
 * 檔案整體說明
 * 目的與定位：定義好牧人 2.0 G3-4 同工差勤本人請假、讀回與私有附件的 HTTP 入口。
 * 主要功能與流程：F6 身分決定當前教會、同工，F8 同工建立權限核准才可申請。正式請假單的唯一鍵
 * 由伺服器依本次已驗身份與正規輸入建立，Core 的權威交易重驗員工旗標、代理和日曆。首次開啟由教會級權限且內嵌核定清冊時才可委派。
 * 使用邊界與維護：日期是教會本地時間，未含時區的瀏覽器牆上時間不可視作 UTC。回應僅投影本人作業資料。
 * 傳輸與清理：借用 Host 的有界 request body，按操作 scope 等待權威服務或取消後返回，沒有背景重送或 Session。
 * 失敗與驗證：缺服務回 503、匿名回 401、跨教會返回 403／404，禁止快取。定向 Kestrel 測試已驗證的邊界與缺件各自呈現。
 */
using System.Security.Cryptography;
using System.Text.Json;
using SpeechMessage.Access;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd.Core.Leave;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;

namespace SpeechMessageProducts.GoodShepherd2.Web.Leave;

/// <summary>只從真實 F6 filter 取得同工身分，所有權限與資料均以同一教會範圍處理。</summary>
internal static class LeaveEndpoints
{
    /// <summary>建立本人請假須當前 F8 自己或涵蓋自身的當前教會級權限。</summary>
    internal const string ApplyFeature = "leave.apply";

    /// <summary>在認證前先設定 no-store；沒有匿名假單、停班或附件端點。</summary>
    internal static void Map(IEndpointRouteBuilder endpoints)
    {
        var root = endpoints.MapGroup("/api/leave")
            .AddEndpointFilter(static (invocation, next) =>
            {
                invocation.HttpContext.Response.Headers.CacheControl = "no-store";
                return next(invocation);
            })
            .AddEndpointFilter<LiffAuthenticationFilter>();
        root.MapGet("/options", (Delegate)ReadOptionsAsync);
        root.MapPost("/initialize", (Delegate)InitializeAsync);
        root.MapPost("/requests", (Delegate)SubmitAsync);
        root.MapGet("/requests/{id:guid}", (Delegate)ReadAsync);
        root.MapPost("/typhoon", (Delegate)TyphoonEndpoints.RegisterAsync);
        root.MapPost("/requests/{id:guid}/attachments", (Delegate)LeaveAttachmentEndpoints.UploadAsync);
        root.MapGet("/requests/{id:guid}/attachments/{attachmentId:guid}", (Delegate)LeaveAttachmentEndpoints.DownloadAsync);
    }

    /// <summary>只有明確的首次啟用操作才可嘗試初始化。提交時資料層會同交易重新查驗教會級權限。</summary>
    private static async Task<IResult> InitializeAsync(HttpContext context)
    {
        if (ReadScope(context) is not { } scope ||
            !await AuthorizeAsync(context, scope, "leave.configure", AccessOperation.Update, forSelf: false)
                .ConfigureAwait(false))
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (context.RequestServices.GetService<LeaveTypeDefaults>() is not { } defaults) return Unavailable();
        await defaults.InitializeAsync(scope, context.RequestAborted).ConfigureAwait(false);
        return Results.NoContent();
    }

    /// <summary>取出測試 Host 或產品真實 F6 的已驗證主體，不從路由、body 或 header 推導。</summary>
    internal static LeaveActorScope? ReadScope(HttpContext context) =>
        context.Items[LiffAuthenticationFilter.ActorItemKey] is LiffActor actor &&
        actor.TenantId != Guid.Empty && actor.ContactId != Guid.Empty
            ? new LeaveActorScope(actor.TenantId, actor.ContactId) : null;

    /// <summary>每次驗證本次操作者與所需要權限，無已驗主管或員工資訊可重用至其他請求。</summary>
    internal static async Task<bool> AuthorizeAsync(HttpContext context, LeaveActorScope scope, string feature,
        AccessOperation operation, bool forSelf)
    {
        if (context.RequestServices.GetService<IAccessPolicy>() is not { } policy) return false;
        var actor = new Actor(scope.ContactId, scope.TenantId, GoodShepherd2Product.Name);
        var target = new DataScope(scope.TenantId, forSelf ? scope.ContactId : null, null);
        var decision = await policy.AuthorizeAsync(actor, feature, operation, target, context.RequestAborted)
            .ConfigureAwait(false);
        return decision.Allowed && (decision.Scope == ScopeLevel.Tenant || (forSelf && decision.Scope == ScopeLevel.Self));
    }

    /// <summary>只由固定的當次 scope 借入裝配完成的權威服務。</summary>
    internal static LeaveRequestService? Resolve(HttpContext context) =>
        context.RequestServices.GetService<LeaveRequestService>();

    /// <summary>沒有權威資料時用同一 HTTP 狀態，回應不帶設備、使用者或完整錯誤。</summary>
    internal static IResult Unavailable() => Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

    /// <summary>只發布當次員工有權使用的假別、同教會代理名單及正式識別，完整驗證後才回應。</summary>
    private static async Task<IResult> ReadOptionsAsync(HttpContext context)
    {
        if (ReadScope(context) is not { } scope ||
            !await AuthorizeAsync(context, scope, ApplyFeature, AccessOperation.Create, forSelf: true).ConfigureAwait(false))
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (context.RequestServices.GetService<ILeaveEntryOptions>() is not { } source) return Unavailable();
        var view = await source.ReadAsync(scope, context.RequestAborted).ConfigureAwait(false);
        if (view is null) return Unavailable();
        if (view.TenantId != scope.TenantId || view.ApplicantId != scope.ContactId ||
            view.Types.Count > 64 || view.Deputies.Count > 200)
            throw new InvalidOperationException("Invalid leave option scope.");
        var codes = new HashSet<string>(StringComparer.Ordinal);
        if (view.Types.Any(t => string.IsNullOrWhiteSpace(t.Code) || t.Code.Length > 32 || !codes.Add(t.Code) ||
            string.IsNullOrWhiteSpace(t.Name) || t.Name.Length > 120))
            throw new InvalidOperationException("Invalid leave type options.");
        var contacts = new HashSet<Guid>();
        if (view.Deputies.Any(d => d.Id == Guid.Empty || d.Id == scope.ContactId || !contacts.Add(d.Id) ||
            string.IsNullOrWhiteSpace(d.DisplayName) || d.DisplayName.Length > 120))
            throw new InvalidOperationException("Invalid leave deputy options.");
        return Results.Ok(new { view.Types, view.Deputies });
    }

    /// <summary>驗證員工建立能力、有界輸入與日期形狀後提交同一 canonical 請假鍵。</summary>
    private static async Task<IResult> SubmitAsync(HttpContext context)
    {
        if (ReadScope(context) is not { } scope ||
            !await AuthorizeAsync(context, scope, ApplyFeature, AccessOperation.Create, forSelf: true).ConfigureAwait(false))
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (Resolve(context) is not { } leave) return Unavailable();
        var (input, failure) = await SettingsEndpoints.ReadEditAsync<LeaveApplyInput>(context, 2048).ConfigureAwait(false);
        if (failure is not null) return failure;
        if (input is null || input.LeaveTypeCode is not { Length: > 0 and <= 32 } code ||
            string.IsNullOrWhiteSpace(code) || code.Any(char.IsControl) || input.DeputyContactId == Guid.Empty ||
            input.StartsAtLocal.Kind != DateTimeKind.Unspecified || input.EndsAtLocal.Kind != DateTimeKind.Unspecified ||
            input.StartsAtLocal >= input.EndsAtLocal || input.EndsAtLocal - input.StartsAtLocal > TimeSpan.FromDays(90) ||
            input.StartsAtLocal.Ticks % TimeSpan.TicksPerMinute != 0 ||
            input.EndsAtLocal.Ticks % TimeSpan.TicksPerMinute != 0)
            return Results.BadRequest();

        var command = new LeaveApplication(RequestKey(scope, input), code, input.DeputyContactId,
            input.StartsAtLocal, input.EndsAtLocal);
        try
        {
            var row = await leave.SubmitAsync(scope, command, context.RequestAborted).ConfigureAwait(false);
            return Present(row, scope);
        }
        catch (LeaveRuleException fault) { return Reject(fault.Failure); }
    }

    /// <summary>只讀同一主體的正式請假單，若遺失送出回覆仍以權威原鍵續辦。</summary>
    private static async Task<IResult> ReadAsync(Guid id, HttpContext context)
    {
        if (ReadScope(context) is not { } scope) return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (id == Guid.Empty) return Results.NotFound();
        if (Resolve(context) is not { } leave) return Unavailable();
        try
        {
            var row = await leave.GetAsync(scope, id, context.RequestAborted).ConfigureAwait(false);
            return row is null ? Results.NotFound() : Present(row, scope);
        }
        catch (LeaveRuleException fault) { return Reject(fault.Failure); }
    }

    /// <summary>只對確定的業務拒絕回固定狀態。缺日曆要保留服務未齊，禁止以預設值補足。</summary>
    internal static IResult Reject(LeaveRuleFailure reason) => reason switch
    {
        LeaveRuleFailure.Forbidden => Results.StatusCode(StatusCodes.Status403Forbidden),
        LeaveRuleFailure.Unavailable => Results.NotFound(),
        LeaveRuleFailure.CalendarUnavailable => Unavailable(),
        LeaveRuleFailure.InvalidInput => Results.BadRequest(),
        _ => Results.Conflict()
    };

    /// <summary>只傳回本人需知道的狀態、期間、正規分鐘數和正式識別；其他同工識別不在回應。</summary>
    private static IResult Present(LeaveRequestSnapshot row, LeaveActorScope scope)
    {
        if (row.TenantId != scope.TenantId || row.ApplicantContactId != scope.ContactId || row.Id == Guid.Empty)
            throw new InvalidOperationException("The leave reply is out of scope.");
        return Results.Ok(new { requestId = row.Id, status = row.Status.ToString(), stage = row.Stage.ToString(),
            row.LeaveTypeCode, row.StartsAtLocal, row.EndsAtLocal, row.TotalMinutes });
    }

    /// <summary>以固定欄位序列化同一合法命令，保護跨執行個體重送，服務端仍在交易內重驗原列。</summary>
    private static string RequestKey(LeaveActorScope scope, LeaveApplyInput payload) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { scope.TenantId, scope.ContactId, payload })));
}

/// <summary>會友可提出的最小請假命令；處理時間為教會本地鐘讀。</summary>
/// <param name="LeaveTypeCode">權威假別範本代碼，需查已啟用版本。</param>
/// <param name="DeputyContactId">同教會可代理人，權威檢查在職、非自己及無代理環。</param>
/// <param name="StartsAtLocal">請假起點，使用不含 UTC offset 的時間。</param>
/// <param name="EndsAtLocal">請假終點，使用不含 UTC offset 的時間。</param>
internal sealed record LeaveApplyInput(string? LeaveTypeCode, Guid DeputyContactId, DateTime StartsAtLocal,
    DateTime EndsAtLocal);

/// <summary>從權威已啟用的版本與現場同工資格取有界的本次表單選項，不保存跨請求身分。</summary>
internal interface ILeaveEntryOptions
{
    /// <summary>同教會適用同工的本次假別與代理選項，版本及代理有效性還需於提交交易重驗。</summary>
    Task<LeaveEntryOptions?> ReadAsync(LeaveActorScope scope, CancellationToken ct);
}

/// <summary>含正式教會及當事人以供發布前驗證；HTTP 只回資料選項。</summary>
/// <param name="TenantId">權威教會唯一主鍵。</param>
/// <param name="ApplicantId">本次已驗同工。</param>
/// <param name="Types">該教會採用且已核准的假別。</param>
/// <param name="Deputies">當前可選代理人，候選來源先驗教會及員工旗標。</param>
internal sealed record LeaveEntryOptions(Guid TenantId, Guid ApplicantId, IReadOnlyList<LeaveTypeOption> Types,
    IReadOnlyList<LeaveDeputyOption> Deputies);

/// <summary>只顯示假別的固定代碼及名稱。</summary>
/// <param name="Code">同一教會內權威假別代碼。</param>
/// <param name="Name">當前語言的短顯示名稱。</param>
internal sealed record LeaveTypeOption(string Code, string Name);

/// <summary>列出可作代理人的正式識別與名稱，同名不同識別完整保留。</summary>
/// <param name="Id">經權威查核的 Contact 主鍵。</param>
/// <param name="DisplayName">供會友選取，不作去重或授權判斷。</param>
internal sealed record LeaveDeputyOption(Guid Id, string DisplayName);
