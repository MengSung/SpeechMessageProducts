/*
檔案整體說明
目的與定位：好牧人 G3-3 管理員發布同一正式班表的 API，兼供儀表板使用共用的 F6／F8 邊界。
主要功能與流程：F6 取得當次 LIFF actor，透過正式資料擁有者讀回教會、配發、Contact 與 F8 角色，
再與固定部署組織及 Messaging Channel 核對。只接受原班表主鍵及十進位列版本，以固定業務鍵提交。
持久端須用原版本與唯一鍵在同一交易複驗權限、寫入或查回，未知回待確認並保留原作業。
使用邊界與維護：Host 依正式來源顯式掛載路由，缺依賴時拒絕；此處不建立 SDK、資料快取或背景作業。
HTTP owner 借出 body 與取消，限量解析後清除緩衝，權威端在返回前釋放所有租約，不把身分留到下一次。
離線測試檢查回覆、重送、撤權與超限，D365 權威提交、派送及實際耗時另依測試站回執。
*/
using System.Globalization;
using System.Text.Json.Serialization;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;

namespace SpeechMessageProducts.GoodShepherd2.Web.Service;

/// <summary>F8 管理權限依用途重驗，能查看班表不代表可以發布。</summary>
internal enum ServiceAdminOperation
{
    /// <summary>教會管理者可查看本教會儀表板。</summary>
    ReadDashboard = 1,
    /// <summary>有發布權限的管理者可以條件異動。</summary>
    Publish = 2
}

/// <summary>正式 authority 在本次 F6／F8 取得的組織、教會及原配發，包含當次管理員。</summary>
/// <param name="OrganizationId">固定部署核對的正式組織。</param>
/// <param name="ChurchId">正式 Contact 所屬的目標 Account。</param>
/// <param name="ChannelId">該教會已配發的正式 Channel lookup。</param>
/// <param name="ContactId">本次經 F6 及 F8 確認的當前角色持有人。</param>
/// <param name="ProviderChannelId">同一正式配發的 Messaging Channel 公開識別。</param>
internal readonly record struct ServiceAdminScope(Guid OrganizationId, Guid ChurchId, Guid ChannelId,
    Guid ContactId, string ProviderChannelId)
{
    /// <summary>診斷不輸出當前操作者、教會或配發。</summary>
    public override string ToString() => nameof(ServiceAdminScope);
}

/// <summary>僅正式班表及已核對同一原版可交資料層；業務鍵由伺服器產生。</summary>
/// <param name="ScheduleId">需按本次範圍重讀的正式班表主鍵。</param>
/// <param name="ExpectedRowVersion">用於持久條件異動的原版。</param>
/// <param name="OperationId">由正式部署、原班表與列版本導出的固定發布鍵。</param>
internal readonly record struct ServicePublishCommand(Guid ScheduleId, long ExpectedRowVersion, Guid OperationId)
{
    /// <summary>診斷不輸出班表及原操作。</summary>
    public override string ToString() => nameof(ServicePublishCommand);
}

/// <summary>同一次持久原事件的狀態，端點只公開固定結果分類。</summary>
internal enum ServicePublishOutcome
{
    /// <summary>查無可確認的原事件結論，後續重查用同一原欄位生成同鍵。</summary>
    Unknown = 0,
    /// <summary>原決定已確認提交或已讀回既有原操作。</summary>
    Confirmed = 1,
    /// <summary>仍在受權範圍，但原列版本已更改。</summary>
    VersionConflict = 2,
    /// <summary>找不到或沒權管理原班表，不區分其他教會是否存在。</summary>
    Forbidden = 3
}

/// <summary>
/// Host 擁有的正式管理資料來源與處置界線。作用域每次由伺服器重新取得，失敗時不由端點回落其他教會。
/// 實作者擁有短期 SDK、租約及逾時，終止時排空，不能沿用前一個 request 的 actor 或 mutable 快照。
/// </summary>
internal interface IServiceAdministrationAuthority
{
    /// <summary>依固定部署、F6 actor、當前配發及 F8 用途重查本次權限。無權回空，真正來源故障保留例外。</summary>
    Task<ServiceAdminScope?> AuthorizeAsync(LiffActor actor, ServiceAdminOperation operation, CancellationToken ct);

    /// <summary>在讀取租約內再驗當前 F8、配發及正式班表，回有界完整快照。查無或無權回空，未知不能偽裝成查無。</summary>
    Task<ServiceDashboardSnapshot?> ReadDashboardAsync(ServiceAdminScope scope, Guid scheduleId,
        int maximumRows, CancellationToken ct);

    /// <summary>
    /// 在同一次持久交易重驗目前 F8、確認原配發與正式班表、列版本及完整可發布集合。
    /// 以唯一原發布鍵做 CAS、原事件稽核與既有邀請流程的交易保留，避免跨 Host 二次發布。
    /// 遇傳輸未知或重播先讀原鍵，沒有清楚結論保留 Unknown。已提交不因後到取消回成拒絕。
    /// </summary>
    Task<ServicePublishOutcome> PublishAsync(ServiceAdminScope scope, ServicePublishCommand command, CancellationToken ct);
}

/// <summary>HTTP 只接受小型正式班表定位值，路由工具不綁定組織、操作者或授權欄位。</summary>
internal static class ServiceAdminEndpoints
{
    private const int MaximumBodyBytes = 512;

    /// <summary>Host 選擇啟用時掛載發布入口，禁止使用快取，必經 F6 共用 filter。</summary>
    internal static void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        MapAuthenticatedGroup(endpoints).MapPost("/publish", (Delegate)((HttpContext context) => PublishAsync(context,
            context.RequestServices.GetService<IServiceAdministrationAuthority>(),
            context.RequestServices.GetService<SchedulingOptions>()?.OrganizationId ?? Guid.Empty,
            context.RequestServices.GetService<LiffOptions>())));
    }

    /// <summary>同一管理發布與儀表板固定路徑，不含自選教會、組織、Channel 或角色。</summary>
    internal static RouteGroupBuilder MapAuthenticatedGroup(IEndpointRouteBuilder endpoints) =>
        endpoints.MapGroup("/api/gs2/admin/service/schedules")
            .AddEndpointFilter(static (context, next) =>
            {
                context.HttpContext.Response.Headers.CacheControl = "no-store";
                return next(context);
            })
            .AddEndpointFilter<LiffAuthenticationFilter>();

    /// <summary>重驗正式管理範圍並提交原班表與原版；當次請求的真正故障交 Host 邊界。</summary>
    internal static async Task<IResult> PublishAsync(HttpContext context, IServiceAdministrationAuthority? authority,
        Guid organizationId, LiffOptions? options)
    {
        context.Response.Headers.CacheControl = "no-store";
        var ct = context.RequestAborted;
        ct.ThrowIfCancellationRequested();
        if (context.Items[LiffAuthenticationFilter.ActorItemKey] is not LiffActor actor)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (authority is null || organizationId == Guid.Empty || options is not { IsConfigured: true })
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (context.Request.QueryString.HasValue) return Results.BadRequest();

        var (input, rejection) = await SettingsEndpoints.ReadEditAsync<PublishInput>(context, MaximumBodyBytes).ConfigureAwait(false);
        if (rejection is not null) return rejection;
        if (input is null || input.ScheduleId == Guid.Empty || !TryReadVersion(input.ExpectedRowVersion, out var expected))
            return Results.BadRequest();

        var scope = await ReadScopeAsync(authority, actor, organizationId, options, ServiceAdminOperation.Publish, ct)
            .ConfigureAwait(false);
        if (scope is not { } confirmed) return Results.StatusCode(StatusCodes.Status403Forbidden);

        // 同一權威班表的同版發布是同一業務意圖，操作鍵不取代當前 F8 或原事件稽核。
        var key = DeterministicGuid.Create("Gs2.Service.Publish.v1", confirmed.OrganizationId, confirmed.ChurchId,
            confirmed.ChannelId, input.ScheduleId, expected.ToString(CultureInfo.InvariantCulture));
        var result = await authority.PublishAsync(confirmed, new ServicePublishCommand(input.ScheduleId, expected, key), ct)
            .ConfigureAwait(false);
        return result switch
        {
            ServicePublishOutcome.Confirmed => Results.NoContent(),
            ServicePublishOutcome.VersionConflict => Results.Conflict(),
            ServicePublishOutcome.Forbidden => Results.StatusCode(StatusCodes.Status403Forbidden),
            ServicePublishOutcome.Unknown => Results.StatusCode(StatusCodes.Status202Accepted),
            _ => throw new InvalidOperationException("服事發布權威回覆不符契約。")
        };
    }

    /// <summary>只接受與本次 F6、固定組織及 LIFF Messaging Channel 相符的 F8 權威回執。</summary>
    internal static async Task<ServiceAdminScope?> ReadScopeAsync(IServiceAdministrationAuthority authority, LiffActor actor,
        Guid organizationId, LiffOptions options, ServiceAdminOperation operation, CancellationToken ct)
    {
        var verified = await authority.AuthorizeAsync(actor, operation, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return verified is { } scope && scope.OrganizationId == organizationId && scope.ChurchId == actor.TenantId &&
            scope.ContactId == actor.ContactId && scope.ChannelId != Guid.Empty &&
            string.Equals(scope.ProviderChannelId, options.MessagingChannelKey, StringComparison.Ordinal)
            ? scope : null;
    }

    /// <summary>列版本十進位字串限制在正 Int64 避免 JavaScript 數值精度錯判。</summary>
    private static bool TryReadVersion(string? input, out long version)
    {
        version = 0;
        return input is { Length: >= 1 and <= 19 } && input[0] is >= '1' and <= '9' &&
            long.TryParse(input, NumberStyles.None, CultureInfo.InvariantCulture, out version) && version > 0;
    }

    /// <summary>只接已配置的正式班表鍵及原列版本。</summary>
    /// <param name="ScheduleId">需由伺服器對當次教會重新讀回的正式鍵。</param>
    /// <param name="ExpectedRowVersion">以十進位字串回送的已讀原版。</param>
    private sealed record PublishInput([property: JsonRequired] Guid ScheduleId, [property: JsonRequired] string ExpectedRowVersion);
}
