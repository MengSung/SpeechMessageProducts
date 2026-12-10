/*
檔案整體說明
目的與定位：G1-7 的 LIFF 待審草稿入口，尚無 Contact 的申請者也以官方 ID Token 核身。
主要功能與流程：使用固定 Login Channel 驗證主體，依 C-048 用教會代碼核對同 Channel 配發後發短期票證。
保存草稿時讀同主體的短期作業票證並解析有界表單。當次教會或配發失效時回相同的 403，不透露拒絕原因。
只在權威服務確認草稿已保存時回應 202。管理中心清單以 F6、固定配發及即時 F8 查詢同 Channel 的待審摘要。
管理員的候選查詢只讀原 F9 的當次正式快照。管理員的明選以當次 F6、F8 與原審核正式 ID 交給固定用途選擇交易；只讀回選擇版次。
人工續辦只在正式同案交易已接入時啟用，僅接受原 F9、明選版次與固定決定。結果未明回查原案。
本人資料由固定 F6 解析後交給短租約查詢本次 Contact，沒有路由或查詢參數選擇他人。
使用邊界與維護：教會代碼僅供定位，保存表單不接受教會、Channel、主體或作業鍵。票證與個資只在當次請求使用，回應禁止快取。
Host 擁有請求串流，入口借用後清除租用緩衝，取消等待讀取返回，沒有跨請求狀態或背景工作。
正常身份拒絕與欄位錯誤使用固定狀態，服務故障保留例外交由主機處理。
*/
using System.Buffers;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Access;
using SpeechMessage.Approvals;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd.Core.Registration;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;

namespace SpeechMessageProducts.GoodShepherd2.Web.Members;

/// <summary>接收當次已核身者的姓名及電話，依伺服器票證保存待審草稿。</summary>
internal static class RegisterEndpoints
{
    private const int MaximumBodyBytes = 2048;
    private static readonly JsonSerializerOptions FormOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        MaxDepth = 2
    };

    /// <summary>在固定線 B API 路由接入官方 token 驗證。未配置部署依賴時回明確的服務不可用。</summary>
    internal static void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/gs2/me", (Delegate)((HttpContext context) => ReadMyProfileAsync(context,
            context.RequestServices.GetRequiredService<LiffIdTokenVerifier>(),
            context.RequestServices.GetRequiredService<LiffOptions>(),
            context.RequestServices.GetRequiredService<ILiffActorResolver>(),
            context.RequestServices.GetService<MemberProfileReader>())));
        endpoints.MapPost("/api/gs2/register/draft", (Delegate)((HttpContext context) => SubmitAsync(context,
            context.RequestServices.GetRequiredService<LiffIdTokenVerifier>(),
            context.RequestServices.GetRequiredService<LiffOptions>(),
            context.RequestServices.GetService<RegistrationSubmissionTickets>(),
            context.RequestServices.GetService<RegistrationDraftSubmission>())));
        endpoints.MapGet("/api/gs2/admin/registration-reviews",
            (Delegate)((HttpContext context) => ReadReviewQueueAsync(context,
                context.RequestServices.GetService<RegistrationReviewQueue>())))
            .AddEndpointFilter<LiffAuthenticationFilter>();
        endpoints.MapGet("/api/gs2/admin/registration-reviews/{approvalId:guid}/selection",
            (Delegate)((HttpContext context) => ReadReviewSelectionAsync(context,
                Guid.TryParse(context.Request.RouteValues["approvalId"] as string, out var approvalId) ? approvalId : Guid.Empty,
                context.RequestServices.GetService<RegistrationReviewQueue>())))
            .AddEndpointFilter<LiffAuthenticationFilter>();
        endpoints.MapPost("/api/gs2/admin/registration-reviews/{approvalId:guid}/selection",
            (Delegate)((HttpContext context) => SaveReviewSelectionAsync(context,
                Guid.TryParse(context.Request.RouteValues["approvalId"] as string, out var approvalId) ? approvalId : Guid.Empty,
                context.RequestServices.GetService<IAccessPolicy>(),
                context.RequestServices.GetService<IRegistrationReviewSelectionStore>())))
            .AddEndpointFilter<LiffAuthenticationFilter>();
        endpoints.MapPost("/api/gs2/admin/registration-reviews/{approvalId:guid}/resume",
            (Delegate)((HttpContext context) => ResumeOriginalReviewAsync(context,
                Guid.TryParse(context.Request.RouteValues["approvalId"] as string, out var approvalId) ? approvalId : Guid.Empty,
                context.RequestServices.GetService<IAccessPolicy>(),
                context.RequestServices.GetService<IRegistrationReviewDecisionStore>())))
            .AddEndpointFilter<LiffAuthenticationFilter>();
        endpoints.MapPost("/api/gs2/register/ticket", (Delegate)((HttpContext context) => IssueTicketAsync(context,
            context.RequestServices.GetRequiredService<LiffIdTokenVerifier>(),
            context.RequestServices.GetRequiredService<LiffOptions>(),
            context.RequestServices.GetService<RegistrationSubmissionTickets>(),
            context.RequestServices.GetService<MenuJobChannelAuthority>())));
    }

    /// <summary>固定 Login Channel 核身，使用 F6 當次選定的教會。只回已重驗的本人欄位，禁止快取。</summary>
    internal static async Task<IResult> ReadMyProfileAsync(HttpContext context, LiffIdTokenVerifier verifier,
        LiffOptions liff, ILiffActorResolver resolver, MemberProfileReader? reader)
    {
        var (identity, failure) = await VerifyIdentityAsync(context, verifier, liff, reader is not null)
            .ConfigureAwait(false);
        if (failure is not null)
            return failure;
        var ct = context.RequestAborted;
        var actor = await resolver.ResolveAsync(identity!, ct).ConfigureAwait(false);
        return actor is not null && reader!.Read(actor, identity!, ct) is { } profile
            ? Results.Ok(profile) : Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    /// <summary>使用當次 LIFF actor 讀取管理中心摘要，禁止快取及客戶端指定教會。</summary>
    internal static async Task<IResult> ReadReviewQueueAsync(HttpContext context, RegistrationReviewQueue? queue)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (context.Items[LiffAuthenticationFilter.ActorItemKey] is not LiffActor actor)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (queue is null)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        var cases = await queue.ReadAsync(actor, context.RequestAborted).ConfigureAwait(false);
        return cases is null ? Results.StatusCode(StatusCodes.Status403Forbidden) : Results.Ok(cases);
    }

    /// <summary>以同一 F6 actor 及當次 F8 權限讀正式候選。拒絕與來源不可用皆不發布候選。</summary>
    internal static async Task<IResult> ReadReviewSelectionAsync(HttpContext context, Guid approvalId, RegistrationReviewQueue? queue)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (context.Items[LiffAuthenticationFilter.ActorItemKey] is not LiffActor actor)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (queue is null)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        var selection = await queue.ReadSelectionAsync(actor, approvalId, context.RequestAborted).ConfigureAwait(false);
        return selection is null ? Results.StatusCode(StatusCodes.Status403Forbidden) : Results.Ok(selection);
    }

    /// <summary>
    /// 此入口只保存明選。先重驗 F8 教會級權限，再由交易擁有者以同一原案的當下權威確認選擇及版次。
    /// 客戶端的核定案識別與列版本只作核對，教會、Channel、綁定及草稿均由伺服器取得。
    /// </summary>
    internal static async Task<IResult> SaveReviewSelectionAsync(HttpContext context, Guid approvalId,
        IAccessPolicy? access, IRegistrationReviewSelectionStore? store)
    {
        context.Response.Headers.CacheControl = "no-store";
        var ct = context.RequestAborted;
        ct.ThrowIfCancellationRequested();
        if (context.Items[LiffAuthenticationFilter.ActorItemKey] is not LiffActor liff)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (access is null || store is null)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (!context.Request.HasJsonContentType())
            return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        if (context.Request.ContentLength > MaximumBodyBytes)
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);

        var form = await ReadFormAsync<ReviewSelectionForm>(context.Request.Body, ct).ConfigureAwait(false);
        if (approvalId == Guid.Empty || form?.DraftVersion is not { Length: >= 1 and <= 19 } version ||
            version[0] == '0' || !long.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out var draftVersion) ||
            form.ContactId == Guid.Empty || form.CreateNew == form.ContactId.HasValue)
            return Results.BadRequest();

        var actor = new Actor(liff.ContactId, liff.TenantId, GoodShepherd2Product.Name);
        var decision = await access.AuthorizeAsync(actor, RegistrationReviewHandler.Feature, AccessOperation.Update,
            new DataScope(actor.TenantId, null, null), ct).ConfigureAwait(false);
        if (decision is not { Allowed: true, Scope: ScopeLevel.Tenant })
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        ct.ThrowIfCancellationRequested();
        var savedVersion = await store.SaveAsync(actor, approvalId, draftVersion,
            form.ContactId, form.CreateNew, ct).ConfigureAwait(false);
        if (savedVersion is null)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (savedVersion <= 0)
            throw new InvalidOperationException("註冊明選交易沒有正式版次。");
        return Results.Ok(new { selectionVersion = savedVersion.Value.ToString(CultureInfo.InvariantCulture) });
    }

    /// <summary>
    /// CX-014 的固定用途人工續辦。F6 與 F8 提供入口授權，原單與明選的同交易重驗由專用 owner 進行。
    /// 未知結果只回待對帳，入口不重送、不發憑證，也不呼叫 F9 通用決定。
    /// </summary>
    internal static async Task<IResult> ResumeOriginalReviewAsync(HttpContext context, Guid approvalId,
        IAccessPolicy? access, IRegistrationReviewDecisionStore? store)
    {
        context.Response.Headers.CacheControl = "no-store";
        var ct = context.RequestAborted;
        ct.ThrowIfCancellationRequested();
        if (context.Items[LiffAuthenticationFilter.ActorItemKey] is not LiffActor liff)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (access is null || store is null)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (!context.Request.HasJsonContentType())
            return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        if (context.Request.ContentLength > MaximumBodyBytes)
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        var form = await ReadFormAsync<ManualReviewForm>(context.Request.Body, ct).ConfigureAwait(false);
        if (approvalId == Guid.Empty || form?.SelectionVersion is not { Length: >= 1 and <= 19 } version ||
            version[0] == '0' || !long.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out var selectionVersion) ||
            form.Decision is not ("approve" or "reject"))
            return Results.BadRequest();

        var actor = new Actor(liff.ContactId, liff.TenantId, GoodShepherd2Product.Name);
        var allowed = await access.AuthorizeAsync(actor, RegistrationReviewHandler.Feature, AccessOperation.Update,
            new DataScope(actor.TenantId, null, null), ct).ConfigureAwait(false);
        if (allowed is not { Allowed: true, Scope: ScopeLevel.Tenant })
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        ct.ThrowIfCancellationRequested();
        var decision = form.Decision == "approve" ? ApprovalDecision.Approve : ApprovalDecision.Reject;
        var outcome = await store.ResumeAsync(actor, approvalId, selectionVersion, decision, ct).ConfigureAwait(false);
        return outcome switch
        {
            RegistrationManualDecisionResult.Applied or RegistrationManualDecisionResult.Recovered => Results.Ok(),
            RegistrationManualDecisionResult.ReconciliationRequired => Results.StatusCode(StatusCodes.Status202Accepted),
            RegistrationManualDecisionResult.Forbidden => Results.StatusCode(StatusCodes.Status403Forbidden),
            _ => throw new InvalidOperationException("原審核續辦結果不明。")
        };
    }

    /// <summary>同一 Login Channel 核身且教會配發於目前 Messaging Channel 才發票證。拒絕回應不帶教會資料。</summary>
    internal static async Task<IResult> IssueTicketAsync(HttpContext context, LiffIdTokenVerifier verifier, LiffOptions liff,
        RegistrationSubmissionTickets? tickets, MenuJobChannelAuthority? authority)
    {
        var (identity, failure) = await VerifyIdentityAsync(context, verifier, liff, tickets is not null && authority is not null)
            .ConfigureAwait(false);
        if (failure is not null)
            return failure;
        if (!context.Request.HasJsonContentType())
            return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        if (context.Request.ContentLength > MaximumBodyBytes)
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);

        var ct = context.RequestAborted;
        var form = await ReadFormAsync<ChurchCodeForm>(context.Request.Body, ct).ConfigureAwait(false);
        if (form?.ChurchCode is not { } churchCode || authority!.ResolveRegistrationScope(churchCode, ct) is not { } scope)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        ct.ThrowIfCancellationRequested();
        return tickets!.IssueIfCurrent(scope, identity!) is { } ticket
            ? Results.Ok(new { ticket })
            : Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    /// <summary>依序完成官方核身、原票證、表單與草稿保存。回應不包含草稿內部識別或候選資料。</summary>
    internal static async Task<IResult> SubmitAsync(HttpContext context, LiffIdTokenVerifier verifier, LiffOptions liff,
        RegistrationSubmissionTickets? tickets, RegistrationDraftSubmission? submission)
    {
        var (identity, failure) = await VerifyIdentityAsync(context, verifier, liff, tickets is not null && submission is not null)
            .ConfigureAwait(false);
        if (failure is not null)
            return failure;
        var ct = context.RequestAborted;

        var ticket = context.Request.Headers["X-Registration-Ticket"];
        var registrationOperation = ticket.Count == 1 ? tickets!.Read(identity!, ticket[0]) : null;
        var inviteRedemption = ticket.Count == 1 ? tickets!.ReadInvite(identity!, ticket[0]) : null;
        if (registrationOperation is null && inviteRedemption is null)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (!context.Request.HasJsonContentType())
            return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        if (context.Request.ContentLength > MaximumBodyBytes)
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);

        var form = await ReadFormAsync<RegistrationForm>(context.Request.Body, ct).ConfigureAwait(false);
        if (form is not { Name.Length: > 0 and <= 100, Phone.Length: > 0 and <= 64 })
            return Results.BadRequest();
        try
        {
            if (inviteRedemption is not null)
            {
                await submission!.SubmitProxyAsync(inviteRedemption, identity!, form.Name, form.Phone, ct)
                    .ConfigureAwait(false);
            }
            else
            {
                var operation = registrationOperation!;
                var command = new RegistrationRequest(operation.Scope, identity!.UserId, operation.OperationId,
                    form.Name, form.Phone);
                _ = await submission!.SubmitAsync(operation.Scope, identity, command, ct).ConfigureAwait(false);
            }
            return Results.StatusCode(StatusCodes.Status202Accepted);
        }
        catch (RegistrationScopeDeniedException)
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }
        catch (ArgumentException exception) when (exception.ParamName is "name" or "phone")
        {
            return Results.BadRequest();
        }
    }

    /// <summary>固定 Login Channel 核身，無效 Bearer 固定回拒絕，服務故障保留原始傳輸例外。</summary>
    private static async Task<(LiffIdentity? Identity, IResult? Failure)> VerifyIdentityAsync(HttpContext context,
        LiffIdTokenVerifier verifier, LiffOptions liff, bool configured)
    {
        context.Response.Headers.CacheControl = "no-store";
        var ct = context.RequestAborted;
        ct.ThrowIfCancellationRequested();
        var authorization = context.Request.Headers.Authorization;
        if (authorization.Count != 1 || authorization[0] is not { } header ||
            !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return (null, Results.Unauthorized());
        var token = header[7..];
        if (token.Length is 0 or > 16384 || token.Any(character => character <= ' ' || character > '~' || character == ','))
            return (null, Results.Unauthorized());
        if (!liff.IsConfigured || !configured)
            return (null, Results.StatusCode(StatusCodes.Status503ServiceUnavailable));

        LiffIdentity identity;
        try
        {
            identity = await verifier.VerifyAsync(token, liff.LoginChannelId, ct).ConfigureAwait(false);
        }
        catch (LiffVerificationException exception) when (!exception.IsServiceFailure) { return (null, Results.Unauthorized()); }
        catch (LiffVerificationException exception) when (exception.InnerException is { })
        {
            ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
            throw;
        }
        return (identity, null);
    }

    /// <summary>只讀取一次固定上限的 JSON。即使未宣告內容長度也讀額外一位元組偵測超限。</summary>
    private static async Task<T?> ReadFormAsync<T>(Stream body, CancellationToken ct) where T : class
    {
        var buffer = ArrayPool<byte>.Shared.Rent(MaximumBodyBytes + 1);
        try
        {
            var read = 0;
            while (read < MaximumBodyBytes + 1)
            {
                var count = await body.ReadAsync(buffer.AsMemory(read, MaximumBodyBytes + 1 - read), ct).ConfigureAwait(false);
                if (count == 0)
                    break;
                read += count;
            }
            if (read > MaximumBodyBytes)
                return null;
            return JsonSerializer.Deserialize<T>(buffer.AsSpan(0, read), FormOptions);
        }
        catch (JsonException) { return null; }
        finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
    }

    /// <summary>僅用於同 Channel 配發查詢的教會代碼，不能直接成為授權範圍。</summary>
    /// <param name="ChurchCode">使用者輸入或教會連結預填的查找提示。</param>
    private sealed record ChurchCodeForm(string ChurchCode);

    /// <summary>客戶端明選，版本用字串以保留正式列版本的整數精度，正式來源由同案交易重驗。</summary>
    private sealed record ReviewSelectionForm(string DraftVersion, Guid? ContactId, bool CreateNew)
    {
        /// <summary>診斷僅顯示表單型別。</summary>
        public override string ToString() => nameof(ReviewSelectionForm);
    }

    /// <summary>人工續辦只接受原明選版次與固定決定。原案歸屬、權限與來源由伺服器查回。</summary>
    private sealed record ManualReviewForm(string SelectionVersion, string Decision);

    /// <summary>單次送審表單的固定欄位。診斷不得輸出表單內容。</summary>
    /// <param name="Name">申請者姓名，後續沿用 Core 正規化與驗證。</param>
    /// <param name="Phone">申請者電話，後續沿用 Core 正規化與驗證。</param>
    private sealed record RegistrationForm(string Name, string Phone)
    {
        /// <summary>固定診斷名稱，不輸出個資。</summary>
        public override string ToString() => nameof(RegistrationForm);
    }
}

/// <summary>固定部署的管理清單。F8 分別在查詢前及發布前重驗，SDK 與授權資源各由 Host 擁有。</summary>
internal sealed class RegistrationReviewQueue(IAccessPolicy access, MenuJobChannelAuthority authority,
    SchedulingOptions deployment, TimeProvider clock)
{
    /// <summary>
    /// 只讀已驗證教會及現行 Channel。結果是已脫離租約的摘要，範圍或權限中途改變時不發布。
    /// </summary>
    internal async Task<IReadOnlyList<RegistrationReviewQueueEntry>?> ReadAsync(LiffActor liff, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var actor = new Actor(liff.ContactId, liff.TenantId, GoodShepherd2Product.Name);
        if (!await CanReviewAsync(actor, ct).ConfigureAwait(false))
            return null;
        var scope = new JobScope(actor.Product, deployment.OrganizationId, actor.TenantId);
        if (authority.ResolveCurrent(scope, ct) is not { } channel)
            return null;
        var cases = authority.WithCurrentChannel(scope, channel.Id, (service, current, token) =>
            current == channel ? D365RegistrationDraftStore.ReadReviewQueue(service, new InviteScope(actor.TenantId, current.Id),
                clock.GetUtcNow(), token) : null, ct);
        if (cases is null || !await CanReviewAsync(actor, ct).ConfigureAwait(false))
            return null;
        return authority.ResolveCurrent(scope, ct) == channel ? cases : null;
    }

    /// <summary>選人與待審清單共用即時授權和配發查核。確認所有資料已脫離該次租約才回傳。</summary>
    internal async Task<RegistrationSelectionSnapshot?> ReadSelectionAsync(LiffActor liff, Guid approvalId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var actor = new Actor(liff.ContactId, liff.TenantId, GoodShepherd2Product.Name);
        if (approvalId == Guid.Empty || !await CanReviewAsync(actor, ct).ConfigureAwait(false))
            return null;
        var scope = new JobScope(actor.Product, deployment.OrganizationId, actor.TenantId);
        if (authority.ResolveCurrent(scope, ct) is not { } channel)
            return null;
        var selection = authority.WithCurrentChannel(scope, channel.Id, (service, current, token) =>
            current == channel ? D365RegistrationDraftStore.ReadSelection(service, new InviteScope(actor.TenantId, current.Id),
                approvalId, clock.GetUtcNow(), token) : null, ct);
        if (selection is null || !await CanReviewAsync(actor, ct).ConfigureAwait(false))
            return null;
        return authority.ResolveCurrent(scope, ct) == channel ? selection : null;
    }

    /// <summary>核對 C-049 的教會級 Update，較窄範圍與其他教會的授權均無法讀取清單。</summary>
    private async Task<bool> CanReviewAsync(Actor actor, CancellationToken ct) =>
        await access.AuthorizeAsync(actor, RegistrationReviewHandler.Feature, AccessOperation.Update,
            new DataScope(actor.TenantId, null, null), ct).ConfigureAwait(false) is { Allowed: true, Scope: ScopeLevel.Tenant };
}

/// <summary>
/// 會友註冊明選專用交易接點。借用當次已驗操作者，獨立推導原 Channel、原草稿、同案版次與原作業。
/// 實作者擁有 SDK、逾時及未知交易查回，呼叫端不持有連線、卡片憑證或跨請求狀態。
/// </summary>
internal interface IRegistrationReviewSelectionStore
{
    /// <summary>
    /// 在同次提交重驗原 F9、有效審核人、教會、原 Channel、原草稿列版本、正式候選或明示新建。
    /// 僅保存明選並交付正整數的選擇版次。拒絕以空值回報，結果不明保留原交易並沿原識別查回。
    /// </summary>
    Task<long?> SaveAsync(Actor actor, Guid approvalId, long draftVersion, Guid? selectedContactId,
        bool createNew, CancellationToken ct);
}

/// <summary>固定會友註冊人工續辦的純值結果，拒絕與未知均不附帶原單內容。</summary>
internal enum RegistrationManualDecisionResult
{
    /// <summary>原單不符、過期、撤權、版本變動或案件不在固定用途，未提交決定。</summary>
    Forbidden,
    /// <summary>確認原案同交易及人工稽核均已提交。</summary>
    Applied,
    /// <summary>從同原案與明選版次讀回原決定、唯一稽核與續作。</summary>
    Recovered,
    /// <summary>保留原意圖，須先以原案與作業鍵對帳。</summary>
    ReconciliationRequired
}

/// <summary>會友註冊專用的決定 owner，兩個信任入口共用同一原案交易及讀回。禁止提供通用免憑證決定。</summary>
internal interface IRegistrationReviewDecisionStore
{
    /// <summary>
    /// 接已驗簽的原卡、單次事件及正式操作者。在同案交易重驗原卡雜湊、原 Channel、當下綁定、
    /// 教會級授權、保存的明選版次及原意圖。只有權威確認此單屬其他用途才能回空值，缺原案證明回拒絕。
    /// 明確確認後才回結果，未知保留原意圖。憑證及事件值只借用至該次交易或對帳結束，禁止資料留存。
    /// </summary>
    Task<RegistrationManualDecisionResult?> ConfirmOriginalCardAsync(Actor actor, ApprovalDecisionInput input,
        string channel, string subject, string eventId, CancellationToken ct);

    /// <summary>
    /// 從原單查回組織、教會、原 Channel、草稿、受限明選及權限。沿同一決定核心獨占提交決定、綁定、
    /// 唯一人工稽核、草稿終態及原宮格意圖。實作者管理租約與回覆遺失查回，不把權限重驗留在交易前。
    /// </summary>
    Task<RegistrationManualDecisionResult> ResumeAsync(Actor actor, Guid approvalId, long selectionVersion,
        ApprovalDecision decision, CancellationToken ct);
}
