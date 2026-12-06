/*
檔案整體說明
目的與定位：好牧人 2.0 G2-2 小組回報的 Web 邊界。線 C 組合保護的 LIFF 端點，
以 F6 權威身分、部署組織及當次資料角色確認小組長的編輯範圍。
主要功能與流程：GET 列出當前身分可操作的小組與週報模式；POST 只接正式選項、
當前週鍵比對標記與表單欄位。保存週鍵仍由伺服器決定，過期頁面只回固定衝突。ETag 繫結同頁主體與週。
使用邊界與維護：固定部署組織不接受 query 或 body 覆寫，權限適配器每次即時重驗
身分、教會、小組及用途。原始 JSON 的 8 KiB 位元組暫存依共用 helper 在 finally 清除。
回應不快取，也不回顯代禱、備註、actor 或權威路由。未配置回固定 503，真正故障保留
原例外交主機診斷。沒有 Session、背景傳輸或本端點擁有的長生命資源。
*/
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.WeeklyRollup;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;

namespace SpeechMessageProducts.GoodShepherd2.Web.Weekly;

/// <summary>固定部署快照，無使用者狀態。組織來自同一產品的 F4 正式部署設定。</summary>
/// <param name="Organization">由主機組合根確認的非空組織 GUID。</param>
internal sealed record WeeklyDeployment(Guid Organization);

/// <summary>權威本組提交選項，正式小組及區域由後端的每次授權確認。</summary>
/// <param name="Group">當次片段所屬教會、正式小組及上層區。</param>
/// <param name="Name">名冊讀回的短顯示文字，前端應使用純文字呈現。</param>
internal sealed record WeeklyGroupChoice(WeeklyGroup Group, string Name);

/// <summary>區長目前有權的區域選項，區域即使同名也保持不同正式 GUID。</summary>
/// <param name="Id">同教會正式區域識別。</param>
/// <param name="Name">區域顯示名稱。</param>
internal sealed record WeeklyAreaChoice(Guid Id, string Name);

/// <summary>一個請求使用的已驗授權候選，不可跨請求快取或可變後交付快照服務。</summary>
/// <param name="Scope">被權威適配器確認的部署組織與教會。</param>
/// <param name="ContactId">這份授權判斷的正式聯絡人。</param>
/// <param name="CanViewChurch">當次牧師或等價權威角色的整教會週報權限。</param>
/// <param name="Groups">當次可提交的小組；來源已核對角色和小組正式指派。</param>
/// <param name="Areas">當次可讀取的區；來源已核對區長的正式指派。</param>
internal sealed record WeeklyAccess(WeeklyScope Scope, Guid ContactId, bool CanViewChurch,
    IReadOnlyList<WeeklyGroupChoice> Groups, IReadOnlyList<WeeklyAreaChoice> Areas);

/// <summary>從權威來源建立本次 F8 用途授權，無授權時回空而非用 LIFF 角色名稱推測範圍。</summary>
internal interface IWeeklyAccessAuthority
{
    /// <summary>核對已驗 F6 主體、目前有效角色、範圍和用途後完整回傳；來源故障保留真例外。</summary>
    Task<WeeklyAccess?> ResolveAsync(WeeklyScope scope, LiffActor actor, CancellationToken cancellationToken);
}

/// <summary>請求純值。週鍵只作過期表單比對，小組 GUID 只用作權威選項選擇，均不能取得授權。</summary>
/// <param name="GroupId">從已授權選項選擇的小組 GUID。</param>
/// <param name="ExpectedWeek">GET 回傳供表單使用的八字元伺服器週鍵。</param>
/// <param name="Present">已回報出席人數。</param>
/// <param name="Newcomers">已回報新朋友人數。</param>
/// <param name="Prayer">可選代禱敘述。</param>
/// <param name="Notes">可選備註。</param>
internal sealed record WeeklySubmissionRequest([property: JsonRequired] Guid GroupId,
    [property: JsonRequired] string ExpectedWeek, [property: JsonRequired] int Present,
    [property: JsonRequired] int Newcomers, string? Prayer, string? Notes);

/// <summary>本頁可顯示的授權選項。只送正式資料識別、顯示文字和操作模式，不回傳權威身分。</summary>
/// <param name="CurrentWeek">伺服器認定的當前週鍵。</param>
/// <param name="LastClosedWeek">頁面預設查詢的上一個已截止週鍵。</param>
/// <param name="CanViewChurch">是否應顯示整教會週報操作。</param>
/// <param name="Groups">本次可提交的已驗正式小組選項。</param>
/// <param name="Areas">本次可讀的已驗正式區域選項。</param>
internal sealed record WeeklyPageAccess(string CurrentWeek, string LastClosedWeek, bool CanViewChurch,
    IReadOnlyList<WeeklyAreaChoice> Groups, IReadOnlyList<WeeklyAreaChoice> Areas);

/// <summary>本次提交的已確認回執；使用輸出正式回報資料庫識別與週鍵，不含表單本文。</summary>
/// <param name="Id">資料端讀回的正式回報 GUID。</param>
/// <param name="Week">伺服器採用的正式週鍵。</param>
internal sealed record WeeklyReceipt(Guid Id, string Week);

/// <summary>週報頁資料與提交入口，全部使用 F6 filter，權威依賴缺失時停止。</summary>
internal static class WeeklyEndpoints
{
    /// <summary>好牧人 2.0 週報唯一固定 API 前綴，不接受產品或租戶路由段。</summary>
    internal const string Route = "/api/gs2/weekly";

    /// <summary>收納本週正式端點；向 Request DI 借用完整相依，不自行建立服務容器。</summary>
    internal static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(Route, (Delegate)((HttpContext context) => ReadAsync(context,
                context.RequestServices.GetService<WeeklyDeployment>(),
                context.RequestServices.GetService<IWeeklyAccessAuthority>(),
                context.RequestServices.GetService<IChurchClock>())))
            .AddEndpointFilter<LiffAuthenticationFilter>();
        endpoints.MapPost(Route, (Delegate)((HttpContext context) => SubmitAsync(context,
                context.RequestServices.GetService<WeeklyDeployment>(),
                context.RequestServices.GetService<IWeeklyAccessAuthority>(),
                context.RequestServices.GetService<WeeklyReportService>())))
            .AddEndpointFilter<LiffAuthenticationFilter>();
        PastorDashboardEndpoints.Map(endpoints);
    }

    /// <summary>列出當次當權小組、區與前一已截止週，避免前端透過本機時鐘或路由取得操作範圍。</summary>
    internal static async Task<IResult> ReadAsync(HttpContext context, WeeklyDeployment? deployment,
        IWeeklyAccessAuthority? authority, IChurchClock? clock)
    {
        var (access, rejection) = await CheckAsync(context, deployment, authority, clock is not null).ConfigureAwait(false);
        if (rejection is not null) return rejection;
        if (context.Request.Query.Count != 0) return Results.BadRequest();

        var current = WeeklyPeriod.At(access!.Scope, clock!, clock!.UtcNow);
        var previous = new WeeklyPeriod(access.Scope, current.LocalSunday.AddDays(-7));
        context.Response.Headers.ETag = CreateFormTag(access, current.WeekKey);
        return Results.Ok(new WeeklyPageAccess(current.WeekKey, previous.WeekKey, access.CanViewChurch,
            access.Groups.Select(item => new WeeklyAreaChoice(item.Group.GroupId, item.Name)).ToArray(), access.Areas));
    }

    /// <summary>完成角色與範圍確認後，驗證最長 8 KiB JSON 並只用權威小組資料建立回報。</summary>
    internal static async Task<IResult> SubmitAsync(HttpContext context, WeeklyDeployment? deployment,
        IWeeklyAccessAuthority? authority, WeeklyReportService? service)
    {
        var (access, rejection) = await CheckAsync(context, deployment, authority, service is not null).ConfigureAwait(false);
        if (rejection is not null) return rejection;
        if (context.Request.Query.Count != 0) return Results.BadRequest();
        if (access!.Groups.Count == 0) return Results.StatusCode(StatusCodes.Status403Forbidden);
        var (input, failure) = await SettingsEndpoints.ReadEditAsync<WeeklySubmissionRequest>(context, 8192).ConfigureAwait(false);
        if (failure is not null) return failure;
        if (input is null || input.GroupId == Guid.Empty || !PastorDashboardEndpoints.TryParseWeek(input.ExpectedWeek, out _))
            return Results.BadRequest();
        var formTag = context.Request.Headers.IfMatch;
        if (formTag.Count != 1 ||
            !string.Equals(formTag[0], CreateFormTag(access, input.ExpectedWeek), StringComparison.Ordinal))
            return Results.StatusCode(StatusCodes.Status412PreconditionFailed);
        var content = new WeeklySubmission(input.Present, input.Newcomers, input.Prayer, input.Notes);
        if (!content.IsValid()) return Results.BadRequest();
        var group = access.Groups.FirstOrDefault(item => item.Group.GroupId == input.GroupId)?.Group;
        if (group is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        try
        {
            var report = await service!.SubmitAsync(group, content, context.RequestAborted, input.ExpectedWeek).ConfigureAwait(false);
            return Results.Ok(new WeeklyReceipt(report.Id, report.Period.WeekKey));
        }
        catch (WeeklyPeriodChangedException) { return Results.Conflict(); }
    }

    /// <summary>每次獨立重建權限，核對精確教會及正式主體，若適配器回傳錯誤資料便讓主機診斷。</summary>
    internal static async Task<(WeeklyAccess? Access, IResult? Rejection)> CheckAsync(HttpContext context,
        WeeklyDeployment? deployment, IWeeklyAccessAuthority? authority, bool configured)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (context.Items[LiffAuthenticationFilter.ActorItemKey] is not LiffActor actor)
            return (null, Results.StatusCode(StatusCodes.Status403Forbidden));
        if (deployment is null || deployment.Organization == Guid.Empty || authority is null || !configured)
            return (null, Results.StatusCode(StatusCodes.Status503ServiceUnavailable));

        var scope = new WeeklyScope(deployment.Organization, actor.TenantId);
        var access = await authority.ResolveAsync(scope, actor, context.RequestAborted).ConfigureAwait(false);
        context.RequestAborted.ThrowIfCancellationRequested();
        if (access is null) return (null, Results.StatusCode(StatusCodes.Status403Forbidden));
        if (access.Scope != scope || access.ContactId != actor.ContactId ||
            access.Groups.Count > WeeklySnapshot.MaximumGroups || access.Areas.Count > WeeklySnapshot.MaximumGroups)
            throw new InvalidOperationException("週報權威回傳錯誤範圍或超限。");

        var groups = access.Groups.ToArray();
        var areas = access.Areas.ToArray();
        var ids = new HashSet<Guid>();
        foreach (var group in groups)
            if (group is null || group.Group.Scope != scope || group.Group.AreaId == Guid.Empty ||
                group.Group.GroupId == Guid.Empty || !IsDisplayName(group.Name) || !ids.Add(group.Group.GroupId))
                throw new InvalidOperationException("週報權威含錯誤或重複的小組單元。");

        ids.Clear();
        foreach (var area in areas)
            if (area is null || area.Id == Guid.Empty || !IsDisplayName(area.Name) || !ids.Add(area.Id))
                throw new InvalidOperationException("週報權威含錯誤或重複的區域單元。");

        return (access with { Groups = Array.AsReadOnly(groups), Areas = Array.AsReadOnly(areas) }, null);
    }

    /// <summary>阻擋舊頁於登入或教會改變後誤送表單；標記不替代當前角色授權。</summary>
    private static string CreateFormTag(WeeklyAccess access, string week)
    {
        var value = FormattableString.Invariant($"Gs2.Weekly.Form.v1:{access.Scope.OrganizationId:D}:{access.Scope.ChurchId:D}:{access.ContactId:D}:{week}");
        return "\"" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value))) + "\"";
    }

    /// <summary>限制經 F8 回來的顯示文字尺寸；空白及控制字元表示權威來源錯誤。</summary>
    private static bool IsDisplayName(string name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= 100 && !name.Any(char.IsControl);
}
