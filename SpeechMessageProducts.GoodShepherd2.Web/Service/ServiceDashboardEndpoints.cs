/*
檔案整體說明
目的與定位：G3-3 管理員逐次讀取本教會正式排班完成狀態，讓發布或名額更版在下一次請求即反映。
主要功能與流程：以 F6 已驗操作者重查本次 F8、教會和 Channel，僅用正式班表鍵查有界快照。
將來源名額、原班表、角色和列版次逐筆全驗後，再發布最小不可變投影。相同角色名稱可對應不同正式名額。
同一來源重複 ID、跨教會、不完整或超限均整批拒絕。
使用邊界與維護：沒有管理員共享名單、分散式快取、外連、背景計時或自動重讀；逐次 HTTP 皆 no-store。
本次 F6 資料與短期查詢資料只存活於本次 handler，持久來源擁有連線、取消及排空。
首次開啟管理看板時，Host 必須提供 IServiceDefaultsStore，先以同次 F6／F8 驗證的固定教會執行冪等公版職分初始化，
完成後才讀正式班表；缺 owner 回 503，資料層須在提交時重驗授權與教會，初始化故障不會回退為空預設或略過。
離線五秒以本機發布後讀回驗證，正式測試站延遲與手機另外驗收。
*/
using System.Globalization;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Service;

namespace SpeechMessageProducts.GoodShepherd2.Web.Service;

/// <summary>只包含本次完整讀回的單個管理名額及其正式狀態。</summary>
/// <param name="Scope">來源須證明所屬範圍且是本次已驗管理員能讀取。</param>
/// <param name="ScheduleId">此列的原班表鍵。</param>
/// <param name="SlotId">正式名額識別，名稱和順序不能作主鍵。</param>
/// <param name="RoleId">此名額的正式服事項目鍵。</param>
/// <param name="RoleName">由權威讀回的本次教會服事項目名稱。</param>
/// <param name="State">原名額狀態。</param>
/// <param name="RowVersion">目前正式版次，不能被快取代替。</param>
internal sealed record ServiceDashboardSourceRow(ServiceAdminScope Scope, Guid ScheduleId, Guid SlotId,
    Guid RoleId, string RoleName, ServiceRosterState State, long RowVersion)
{
    /// <summary>通用診斷不展開讀取來源。</summary>
    public override string ToString() => nameof(ServiceDashboardSourceRow);
}

/// <summary>必須由正式讀取一次完整建立的固定範圍班表快照。</summary>
/// <param name="Scope">當次 F6／F8 所核定的完整部署與教會。</param>
/// <param name="ScheduleId">正式班表主鍵。</param>
/// <param name="RowVersion">正式班表版本。</param>
/// <param name="Published">權威已讀取的發布狀態。</param>
/// <param name="IsComplete">只有來源證明整個有界集合才可發布答案。</param>
/// <param name="Rows">完整權威名額陣列；呼叫端必須從來源分離後才可輸出。</param>
internal sealed record ServiceDashboardSnapshot(ServiceAdminScope Scope, Guid ScheduleId, long RowVersion,
    bool Published, bool IsComplete, IReadOnlyList<ServiceDashboardSourceRow> Rows)
{
    /// <summary>診斷不展開範圍與名額。</summary>
    public override string ToString() => nameof(ServiceDashboardSnapshot);
}

/// <summary>提供已授權管理員的最小正式名額顯示值，不使用同工資料或原順位。</summary>
/// <param name="Id">list row 的唯一正式名額 ID。</param>
/// <param name="RoleName">權威服事項目名稱。</param>
/// <param name="State">名額目前狀態。</param>
/// <param name="RowVersion">已核對的完整版本；使用字串保留精度。</param>
internal sealed record ServiceDashboardSlot(Guid Id, string RoleName, ServiceRosterState State, string RowVersion)
{
    /// <summary>一般診斷不展開明細。</summary>
    public override string ToString() => nameof(ServiceDashboardSlot);
}

/// <summary>給同教會管理員的最小班表與唯一名額狀態。</summary>
/// <param name="ScheduleId">同一權威班表主鍵。</param>
/// <param name="RowVersion">只供本班表條件發布使用的正列版本。</param>
/// <param name="Published">目前正式發布狀態。</param>
/// <param name="Slots">全數經驗證且分離的名額列。</param>
internal sealed record ServiceDashboardView(Guid ScheduleId, string RowVersion, bool Published,
    IReadOnlyList<ServiceDashboardSlot> Slots)
{
    /// <summary>一般診斷不展開正式名額或班表識別。</summary>
    public override string ToString() => nameof(ServiceDashboardView);
}

/// <summary>用當下 F6 和 F8 權威重讀同一正式班表，絕不從共享快取回上次結果。</summary>
internal static class ServiceDashboardEndpoints
{
    private const int MaximumRows = 200;

    /// <summary>掛載正式班表查詢路由。缺少管理 authority 或公版初始化 store 時由 handler 回 503。</summary>
    internal static void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        ServiceAdminEndpoints.MapAuthenticatedGroup(endpoints).MapGet("/{scheduleId}/dashboard",
            (string scheduleId, HttpContext context) => ReadAsync(scheduleId, context,
                context.RequestServices.GetService<IServiceAdministrationAuthority>(),
                context.RequestServices.GetService<SchedulingOptions>()?.OrganizationId ?? Guid.Empty,
                context.RequestServices.GetService<LiffOptions>(),
                context.RequestServices.GetService<IServiceDefaultsStore>()));
    }

    /// <summary>僅在役管理權能讀，與目前正式班表同範圍時才回完整結果。</summary>
    internal static async Task<IResult> ReadAsync(string schedule, HttpContext context,
        IServiceAdministrationAuthority? authority, Guid organizationId, LiffOptions? options,
        IServiceDefaultsStore? defaults = null)
    {
        context.Response.Headers.CacheControl = "no-store";
        var ct = context.RequestAborted;
        ct.ThrowIfCancellationRequested();
        if (context.Items[LiffAuthenticationFilter.ActorItemKey] is not LiffActor actor)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (authority is null || defaults is null || organizationId == Guid.Empty || options is not { IsConfigured: true })
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (context.Request.QueryString.HasValue || schedule.Length != 36 ||
            !Guid.TryParseExact(schedule, "D", out var scheduleId) || scheduleId == Guid.Empty)
            return Results.BadRequest();

        var scope = await ServiceAdminEndpoints.ReadScopeAsync(authority, actor, organizationId, options,
            ServiceAdminOperation.ReadDashboard, ct).ConfigureAwait(false);
        if (scope is not { } confirmed) return Results.StatusCode(StatusCodes.Status403Forbidden);

        await ServiceRoleDefaults.EnsureAsync(confirmed.OrganizationId, confirmed.ChurchId, defaults, ct)
            .ConfigureAwait(false);

        var source = await authority.ReadDashboardAsync(confirmed, scheduleId, MaximumRows, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return source is null ? Results.StatusCode(StatusCodes.Status403Forbidden) :
            Results.Ok(BuildView(confirmed, scheduleId, source, ct));
    }

    /// <summary>產生操作內固定大小的完整清冊，任一重複主鍵或異範圍資料整批拒絕。</summary>
    private static ServiceDashboardView BuildView(ServiceAdminScope scope, Guid scheduleId, ServiceDashboardSnapshot source,
        CancellationToken ct)
    {
        if (source.Scope != scope || source.ScheduleId != scheduleId || source.RowVersion <= 0 ||
            !source.IsComplete || source.Rows is null || source.Rows.Count is < 0 or > MaximumRows)
            throw new InvalidOperationException("服事儀表板的權威快照不完整。");

        var slots = new ServiceDashboardSlot[source.Rows.Count];
        var ids = new HashSet<Guid>(slots.Length);
        var index = 0;
        foreach (var row in source.Rows)
        {
            ct.ThrowIfCancellationRequested();
            if (index >= slots.Length || row is null || row.Scope != scope || row.ScheduleId != scheduleId ||
                row.SlotId == Guid.Empty || !ids.Add(row.SlotId) || row.RoleId == Guid.Empty || row.RowVersion <= 0 ||
                row.State is < ServiceRosterState.Draft or > ServiceRosterState.Cancelled ||
                string.IsNullOrWhiteSpace(row.RoleName) || row.RoleName.Length > 100 || row.RoleName.Any(char.IsControl))
                throw new InvalidOperationException("服事儀表板含重複、跨範圍或不完整名額。");
            slots[index++] = new ServiceDashboardSlot(row.SlotId, row.RoleName, row.State,
                row.RowVersion.ToString(CultureInfo.InvariantCulture));
        }
        ct.ThrowIfCancellationRequested();
        if (index != slots.Length) throw new InvalidOperationException("服事儀表板名額集合在讀取期間改變。");
        return new ServiceDashboardView(scheduleId, source.RowVersion.ToString(CultureInfo.InvariantCulture),
            source.Published, Array.AsReadOnly(slots));
    }
}
