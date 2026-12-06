/*
 * 檔案整體說明
 * 目的與定位：執行 G2-6 財務單人核銷與同一代登草稿的現金／轉帳／支票入帳。
 * 主要流程：F6 確立教會與會友，F8 再驗當前教會財務操作，資料端持久交易寫入或讀回原細項。
 * 信任邊界：只接受正式收費主鍵或已驗代登草稿主鍵，代登草稿只能由權威來源解析教會、對象與金額。
 * 使用邊界與維護：所有資料只保留至當次 HTTP scope，借用 Store 不保留連線、排程或角色快取。
 * 失敗與驗證：拒絕弱權限及跨教會，CAS 衝突維持原案。Kestrel 合成案例驗非財務在資料存取前回 403。
 */
using SpeechMessage.Access;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.OfferingPayments;

namespace SpeechMessageProducts.GoodShepherd2.Web.Offering;

/// <summary>只把教會級財務操作交 Core 的同一原案稽核交易。</summary>
internal static class ReconcileEndpoints
{
    /// <summary>讀取 F8 後以時鐘的 UTC 瞬間與原收費主鍵執行單人核銷。</summary>
    internal static async Task<IResult> ReconcileAsync(Guid id, HttpContext context, IChurchClock clock)
    {
        if (OfferingEndpoints.ReadActor(context) is not { } actor ||
            !await OfferingEndpoints.HasTenantAccessAsync(context, actor, OfferingEndpoints.ReconciliationFeature,
                AccessOperation.Update).ConfigureAwait(false))
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (id == Guid.Empty) return Results.NotFound();
        if (context.RequestServices.GetService<IOfferingAuthorityStore>() is not { } store)
            return OfferingEndpoints.Unavailable();

        var state = await new ReconciliationService(store).ReconcileAsync(actor, id, clock.UtcNow,
            context.RequestAborted).ConfigureAwait(false);
        return state switch
        {
            OfferingReconciliation.Reconciled or OfferingReconciliation.AlreadyReconciled => Results.NoContent(),
            OfferingReconciliation.Forbidden => Results.StatusCode(StatusCodes.Status403Forbidden),
            OfferingReconciliation.Conflict => Results.Conflict(),
            _ => Results.NotFound()
        };
    }

    /// <summary>唯一代登草稿經同教會、同操作人與權限驗證後寫入或讀回原案。</summary>
    internal static async Task<IResult> RecordCashAsync(Guid id, HttpContext context)
    {
        if (OfferingEndpoints.ReadActor(context) is not { } actor ||
            !await OfferingEndpoints.HasTenantAccessAsync(context, actor, OfferingEndpoints.CashFeature,
                AccessOperation.Create).ConfigureAwait(false))
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (id == Guid.Empty) return Results.NotFound();
        if (context.RequestServices.GetService<IOfferingCashDrafts>() is not { } drafts ||
            context.RequestServices.GetService<IOfferingAuthorityStore>() is not { } store)
            return OfferingEndpoints.Unavailable();

        var ct = context.RequestAborted;
        var draft = await drafts.ReadAsync(actor, id, ct).ConfigureAwait(false);
        if (draft is null) return Results.NotFound();
        if (draft.DelegationId != id || (draft.Actor.ChurchId != actor.ChurchId || draft.Actor.ContactId != actor.ContactId))
            throw new InvalidOperationException("The offering cash draft is out of scope.");
        var fee = await new OfferingService(store).RecordCashAsync(actor, draft.DelegationId, draft.DonorContactId,
            draft.CategoryId, draft.Amount, draft.Note, draft.Method, ct).ConfigureAwait(false);
        return fee is { } feeId ? Results.Ok(new { feeId }) : Results.StatusCode(StatusCodes.Status403Forbidden);
    }
}

/// <summary>依當次權威財務身分定位既有服務端代登草稿，與奉獻入帳的冪等鍵相同。</summary>
internal interface IOfferingCashDrafts
{
    /// <summary>只讀本人同教會的原代登資料；不接受前端重新定義原筆付款人或金額。</summary>
    Task<OfferingCashEntry?> ReadAsync(OfferingActor actor, Guid id, CancellationToken ct);
}
