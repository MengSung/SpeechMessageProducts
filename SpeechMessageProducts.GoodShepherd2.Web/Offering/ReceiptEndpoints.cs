/*
 * 檔案整體說明
 * 目的與定位：提供教會年度奉獻收據資料與統計，保持只有財務可讀明細。
 * 主要流程：F6 驗主體，F8 驗同教會合計讀取，再由權威服務檢核當次能力並核對同一批已核銷費用。
 * 使用邊界與維護：回覆 no-store，不匯出銀行資料、不產 PDF，無共用快取或背景查詢。
 * 驗證與清理：所有 I/O 等候完成及傳遞取消，只有完整正規化快照可出版；離線雙教會驗金額與明細拒絕。
 */
using SpeechMessage.Access;
using SpeechMessageProducts.GoodShepherd.Core.OfferingPayments;

namespace SpeechMessageProducts.GoodShepherd2.Web.Offering;

/// <summary>年度資料僅依已核銷的原收費資料，統計與明細由同一切面產生。</summary>
internal static class ReceiptEndpoints
{
    /// <summary>依本次教會身分與權限讀年度合計，財務明細由權威服務在資料查詢時決定。</summary>
    internal static async Task<IResult> ReadAsync(int year, HttpContext context)
    {
        if (OfferingEndpoints.ReadActor(context) is not { } actor ||
            !await OfferingEndpoints.HasTenantAccessAsync(context, actor, OfferingEndpoints.StatisticsFeature,
                AccessOperation.Read).ConfigureAwait(false))
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (year is < 1900 or > 9998) return Results.BadRequest();
        if (context.RequestServices.GetService<IOfferingAuthorityStore>() is not { } store)
            return OfferingEndpoints.Unavailable();
        try
        {
            var receipt = await new AnnualReceiptService(store).ReadAsync(actor, year, context.RequestAborted).ConfigureAwait(false);
            return receipt is null ? Results.StatusCode(StatusCodes.Status403Forbidden) : Results.Ok(receipt);
        }
        catch (UnauthorizedAccessException)
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }
    }
}
