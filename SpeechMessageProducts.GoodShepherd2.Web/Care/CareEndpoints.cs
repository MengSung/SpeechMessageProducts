/*
檔案整體說明
目的與定位：G2-3 已核身同工的 LIFF 任務清單及結果送出，供 /care 頁面消費。
主要功能與流程：初次開頁沿 F6 actor 取得專用權威擁有者的有界清冊，整批驗證範圍及正式 ID 唯一性後
才一起發布清冊與短期頁面票。後續讀寫先驗原頁票，異教會、異操作者、失效或缺票回 428，並在該次請求
停止讀取業務資料和寫入。結果寫入接受版次十進位字串、封閉結果碼及結案旗標，依伺服器範圍、
已驗 actor 與原決定生成重試鍵。
使用邊界與維護：教會、組織與角色由伺服器驗定。頁票只比對十五分鐘內的原頁範圍，
權威擁有者須在查詢及提交各自重驗現行 F8、
同小組與指派，持久端以版本及原操作鍵原子提交或查回。拒絕及未知皆不回會友、理由或交易內容，真實
故障由既有 Host HTTP 邊界處理。每個 request 的 actor、純值及有界讀取緩衝只存活至該次完成，body 由 Host
擁有；沒有快取、連線、訂閱或背景工作。離線測試驗證完整來源、正式版次、嚴格輸入及失敗回應。
*/
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd.Core.CareTasks;
using SpeechMessageProducts.GoodShepherd.Core.Rules;

namespace SpeechMessageProducts.GoodShepherd2.Web.Care;

/// <summary>專用資料擁有者，以本次 F6 actor 重查產品範圍、現行資格、正式指派與資料列版本。</summary>
internal interface ICareOperations
{
    /// <summary>由部署及資料端驗證的單一組織 ID，不從 request 或用戶選擇取得。</summary>
    Guid OrganizationId { get; }

    /// <summary>重驗目前授權後只回分離的完整有界未結案指派快照。空集合是已知沒有任務，空值為無權。超限不得只回部分。</summary>
    Task<IReadOnlyList<CareTaskSnapshot>?> ReadAssignedAsync(LiffActor actor, int maximumItems, CancellationToken ct);

    /// <summary>對照正式任務與當下指派重新授權，查原操作或以精確版本原子記錄封閉結果。已提交不得因後到取消拋失結果。</summary>
    Task<CareOperationResult> RecordResultAsync(LiffActor actor, CareOperationDecision decision, CancellationToken ct);
}

/// <summary>單次已解析的固定操作指令，傳入的版次僅供條件核對，不賦予操作權限。</summary>
/// <param name="TaskId">正式任務資料列 ID，後端仍須依本次 actor 取得。</param>
/// <param name="Version">從已核對清單回送的完整資料列版次。</param>
/// <param name="Code">正式白名單選項。</param>
/// <param name="Close">伺服器要求重驗時一併核對的結案意圖。</param>
/// <param name="OperationId">由伺服器依完整範圍及決定確定產生的重試鍵。</param>
internal readonly record struct CareOperationDecision(Guid TaskId, long Version, CareResultCode Code, bool Close, Guid OperationId);

/// <summary>權威操作結果的封閉 HTTP 映射。</summary>
internal enum CareOperationResult
{
    /// <summary>未驗證出結論，續查同一原操作鍵。</summary>
    Unknown = 0,
    /// <summary>同一正式決定已確認成功。</summary>
    RecordedOrExisting = 1,
    /// <summary>無權或找不到該 actor 持有的任務，不區分異範圍資料是否真的存在。</summary>
    Forbidden = 2,
    /// <summary>已核對仍受授權，但任務版次已變，先重讀才可提交新決定。</summary>
    VersionConflict = 3
}

/// <summary>只從 F6 actor 取得本次操作身分，將權威任務發布為最小的已驗純值。</summary>
internal static class CareEndpoints
{
    private const int MaximumTasks = 200;
    private const int MaximumBodyBytes = 512;
    private static readonly JsonSerializerOptions DecisionJson = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        NumberHandling = JsonNumberHandling.Strict,
        MaxDepth = 2
    };

    /// <summary>註冊固定關懷資料路由，登入失敗也不進快取。主機在配置好權威來源後才啟用本功能。</summary>
    internal static void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/gs2/care")
            .AddEndpointFilter(static (invocation, next) =>
            {
                invocation.HttpContext.Response.Headers.CacheControl = "no-store";
                return next(invocation);
            })
            .AddEndpointFilter<LiffAuthenticationFilter>();
        group.MapGet("/page", (Delegate)((HttpContext context) =>
            OpenAsync(context, context.RequestServices.GetService<ICareOperations>(),
                context.RequestServices.GetService<CarePageTickets>())));
        group.MapGet("", (Delegate)((HttpContext context) =>
            ReadAsync(context, context.RequestServices.GetService<ICareOperations>(),
                context.RequestServices.GetService<CarePageTickets>())));
        group.MapPost("/{id}/result", (string id, HttpContext context) =>
            SubmitAsync(context, id, context.RequestServices.GetService<ICareOperations>(),
                context.RequestServices.GetService<CarePageTickets>()));
    }

    /// <summary>初次開頁。只在權威來源完整且正式識別唯一時，一起發布清冊與目前操作者的頁面票。</summary>
    internal static Task<IResult> OpenAsync(HttpContext context, ICareOperations? authority, CarePageTickets? tickets) =>
        ReadTasksAsync(context, authority, tickets, opening: true);

    /// <summary>既有頁面重讀。原頁票必須與此次 F6 操作者相符，正式擁有者仍須重查資格及指派。</summary>
    internal static Task<IResult> ReadAsync(HttpContext context, ICareOperations? authority, CarePageTickets? tickets) =>
        ReadTasksAsync(context, authority, tickets, opening: false);

    /// <summary>共用原子清冊投影。重讀不可重新核發頁面票或延長頁面有效期間。</summary>
    private static async Task<IResult> ReadTasksAsync(HttpContext context, ICareOperations? authority,
        CarePageTickets? tickets, bool opening)
    {
        if (Actor(context) is not { } actor)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (!opening && !MatchesPage(context, actor, tickets))
            return Results.StatusCode(StatusCodes.Status428PreconditionRequired);
        if (context.Request.QueryString.HasValue || (opening && context.Request.Headers.ContainsKey(CarePageTickets.HeaderName)))
            return Results.BadRequest();
        var organization = authority?.OrganizationId ?? Guid.Empty;
        if (authority is null || tickets is not { IsConfigured: true } || tickets.OrganizationId != organization)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        var ct = context.RequestAborted;
        var tasks = await authority.ReadAssignedAsync(actor, MaximumTasks, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (tasks is null)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        var count = tasks.Count;
        if (count is < 0 or > MaximumTasks)
            throw new InvalidOperationException("關懷任務清單超過已配置的完整資料上限。");

        var ids = new HashSet<Guid>(count);
        var items = new CareTaskListItem[count];
        for (var i = 0; i < count; i++)
        {
            var task = tasks[i];
            if (task.Key.Scope.OrganizationId != organization || task.Key.Scope.ChurchId != actor.TenantId ||
                task.AssigneeContactId != actor.ContactId || task.Key.ContactId == actor.ContactId ||
                task.GroupId == Guid.Empty || task.Id == Guid.Empty || task.Version <= 0 ||
                task.Status is not (CareTaskStatus.Pending or CareTaskStatus.InProgress or CareTaskStatus.Escalated) ||
                task.Id != task.Key.GetTaskId() || !ids.Add(task.Id))
                throw new InvalidOperationException("關懷任務來源含跨範圍、非本人指派或重複正式識別。");
            items[i] = new CareTaskListItem(task.Id, task.Status, task.DueAtUtc?.ToUniversalTime(),
                task.Version.ToString(CultureInfo.InvariantCulture));
        }
        if (tasks.Count != count)
            throw new InvalidOperationException("關懷任務清單在查閱期間改變。");

        var snapshot = Array.AsReadOnly(items);
        return opening
            ? Results.Ok(new { tasks = snapshot, pageTicket = tickets.Issue(actor) })
            : Results.Ok(new { tasks = snapshot });
    }

    /// <summary>先驗原頁，再提交固定結果欄與原版次。結果未知時只回通用失敗並由同鍵續查。</summary>
    internal static async Task<IResult> SubmitAsync(HttpContext context, string id, ICareOperations? authority,
        CarePageTickets? tickets)
    {
        if (Actor(context) is not { } actor)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (!MatchesPage(context, actor, tickets))
            return Results.StatusCode(StatusCodes.Status428PreconditionRequired);
        var organization = authority?.OrganizationId ?? Guid.Empty;
        if (authority is null || tickets?.OrganizationId != organization)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (context.Request.QueryString.HasValue || !Guid.TryParseExact(id, "D", out var taskId) || taskId == Guid.Empty)
            return Results.BadRequest();
        if (!context.Request.HasJsonContentType())
            return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        if (context.Request.ContentLength > MaximumBodyBytes)
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);

        var ct = context.RequestAborted;
        var data = new byte[MaximumBodyBytes + 1];
        var length = await context.Request.Body.ReadAtLeastAsync(data, data.Length, false, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (length > MaximumBodyBytes)
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);

        CareDecisionForm? form;
        try { form = JsonSerializer.Deserialize<CareDecisionForm>(data.AsSpan(0, length), DecisionJson); }
        catch (JsonException) { return Results.BadRequest(); }
        if (form is null || form.Version is not { Length: > 0 and <= 19 } versionText ||
            versionText[0] == '0' || versionText.AsSpan().IndexOfAnyExceptInRange('0', '9') >= 0 ||
            !long.TryParse(versionText, NumberStyles.None, CultureInfo.InvariantCulture, out var version) ||
            form.Code is < CareResultCode.Contacted or > CareResultCode.Other)
            return Results.BadRequest();

        var operation = DeterministicGuid.Create("Gs2.Care.Liff.Result.v1", organization, actor.TenantId,
            actor.ContactId, taskId, version, (int)form.Code, form.Close);
        var decision = new CareOperationDecision(taskId, version, form.Code, form.Close, operation);
        var result = await authority.RecordResultAsync(actor, decision, ct).ConfigureAwait(false);
        return result switch
        {
            CareOperationResult.RecordedOrExisting => Results.Ok(),
            CareOperationResult.Forbidden => Results.StatusCode(StatusCodes.Status403Forbidden),
            CareOperationResult.VersionConflict => Results.Conflict(),
            CareOperationResult.Unknown => Results.StatusCode(StatusCodes.Status503ServiceUnavailable),
            _ => throw new InvalidOperationException("無法辨識關懷結果交易狀態。")
        };
    }

    /// <summary>比對唯一的原頁標頭。不從 query、表單、Cookie 或呼叫端聲稱的範圍取得授權資料。</summary>
    private static bool MatchesPage(HttpContext context, LiffActor actor, CarePageTickets? tickets)
    {
        var header = context.Request.Headers[CarePageTickets.HeaderName];
        return header.Count == 1 && tickets?.Matches(actor, header[0]) == true;
    }

    /// <summary>只取 F6 於本次呼叫提供的有效 actor，範圍缺漏時不可接觸資料擁有者。</summary>
    private static LiffActor? Actor(HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.RequestAborted.ThrowIfCancellationRequested();
        return context.Items[LiffAuthenticationFilter.ActorItemKey] is LiffActor actor &&
            actor.TenantId != Guid.Empty && actor.ContactId != Guid.Empty ? actor : null;
    }

    /// <summary>固定 JSON 輸入結構；版次使用十進位字串以避免瀏覽器數值精度誤差。</summary>
    private sealed record CareDecisionForm(string Version, CareResultCode Code, bool Close);

    /// <summary>發佈的最小任務列，唯一主鍵是資料庫正式 ID，不回會員、教會與原因。</summary>
    private sealed record CareTaskListItem(Guid Id, CareTaskStatus Status, DateTimeOffset? DueAtUtc, string Version);
}
