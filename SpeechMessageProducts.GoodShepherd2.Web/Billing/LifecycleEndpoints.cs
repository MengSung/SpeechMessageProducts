/*
 * 檔案整體說明
 * 目的與定位：G4-2 試用取消及保留期恢復的受保護產品操作，期滿請款只由 F4。
 * 主要功能與流程：F6 驗登入、F8 驗教會級即時權限，產品服務以固定測試組織、原試用及原配發再做權威操作。
 * 使用邊界與維護：不信任 URL、查詢或本文的組織、教會、付款資料或角色。執行前需要固定 F4 測試部署
 * 和相應的權威服務，缺少依賴時停止操作，以避免無法恢復或清理的持久變更。
 * 資源與驗證：取消與恢復在當次 request 等候，不儲存或重送銀行識別；未知回通用 202，離線守門拒絕匿名及非財務寫入。
 */
using SpeechMessage.Access;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd.Core.Lifecycle;
using SpeechMessage.Scheduling;

namespace SpeechMessageProducts.GoodShepherd2.Web.Billing;

/// <summary>在同一核定測試組織接入教會自己的取消與原名額恢復。</summary>
internal static class LifecycleEndpoints
{
    /// <summary>兩個操作只接受已驗 F6 授權，且一律禁止快取。</summary>
    internal static void Map(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/lifecycle")
            .AddEndpointFilter(static (invocation, next) =>
            {
                invocation.HttpContext.Response.Headers.CacheControl = "no-store";
                return next(invocation);
            })
            .AddEndpointFilter<LiffAuthenticationFilter>();
        group.MapPost("/stop-trial", (Delegate)((HttpContext context) => ExecuteAsync(context, restore: false)));
        group.MapPost("/restore", (Delegate)((HttpContext context) => ExecuteAsync(context, restore: true)));
    }

    /// <summary>依已驗身分與當次權限建立固定測試 scope，未接權威能力時沒有付款或名額操作。</summary>
    private static async Task<IResult> ExecuteAsync(HttpContext context, bool restore)
    {
        if (context.Items[LiffAuthenticationFilter.ActorItemKey] is not LiffActor actor ||
            actor.TenantId == Guid.Empty || actor.ContactId == Guid.Empty ||
            context.RequestServices.GetService<IAccessPolicy>() is not { } policy)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        var ct = context.RequestAborted;
        var access = await policy.AuthorizeAsync(new Actor(actor.ContactId, actor.TenantId, GoodShepherd2Product.Name),
            "billing_lifecycle_manage", AccessOperation.Update, new DataScope(actor.TenantId, null, null), ct)
            .ConfigureAwait(false);
        if (access is not { Allowed: true, Scope: ScopeLevel.Tenant })
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        var deployment = context.RequestServices.GetService<SchedulingOptions>();
        if (deployment is null || !LifecycleJobHosting.IsApprovedDeployment(deployment))
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        var scope = new LifecycleScope(deployment.OrganizationId, actor.TenantId);
        TrialLifecycleOutcome result;
        if (restore && context.RequestServices.GetService<RetentionService>() is { } retention)
            result = await retention.RestoreAsync(scope, actor.ContactId, ct).ConfigureAwait(false);
        else if (!restore && context.RequestServices.GetService<TrialConversionService>() is { } trials)
            result = await trials.StopAsync(scope, actor.ContactId, ct).ConfigureAwait(false);
        else
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        return result switch
        {
            TrialLifecycleOutcome.Applied or TrialLifecycleOutcome.AlreadyApplied => Results.NoContent(),
            TrialLifecycleOutcome.Unknown or TrialLifecycleOutcome.Processing => Results.Accepted(),
            TrialLifecycleOutcome.Forbidden => Results.StatusCode(StatusCodes.Status403Forbidden),
            TrialLifecycleOutcome.NotFound => Results.NotFound(),
            _ => Results.Conflict()
        };
    }
}
