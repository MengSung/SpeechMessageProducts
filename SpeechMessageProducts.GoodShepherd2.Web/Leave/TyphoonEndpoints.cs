/*
 * 檔案整體說明
 * 目的與定位：以 GS-D7 的手動方式接收本教會管理員已確認的停班日，不透過外部自動偵測。
 * 主要功能與流程：F6 與 F8 在 handler 先核對教會及權限，再由權威交易更新當日明細、逐筆返還與原通知意圖。
 * 使用邊界與維護：不從請求選取教會、LINE 收件人或時鐘範圍；路由沒有直接外部通知，權威失敗保留原故障。
 * 資源與驗證：有界 JSON、操作取消與權威服務只存到本次請求完成。離線以合成資料確認非管理員禁止更新及原操作冪等。
 */
using SpeechMessage.Access;
using SpeechMessageProducts.GoodShepherd.Core.Leave;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;

namespace SpeechMessageProducts.GoodShepherd2.Web.Leave;

/// <summary>手動停班端點，只接當前教會授權管理命令。</summary>
internal static class TyphoonEndpoints
{
    /// <summary>教會級權限守門，時間只接受純本地日，拒絕未明時區或帶時間輸入。</summary>
    internal static async Task<IResult> RegisterAsync(HttpContext context)
    {
        if (LeaveEndpoints.ReadScope(context) is not { } scope ||
            !await LeaveEndpoints.AuthorizeAsync(context, scope, "leave.typhoon", AccessOperation.Update, forSelf: false)
                .ConfigureAwait(false))
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (context.RequestServices.GetService<TyphoonDayService>() is not { } service) return LeaveEndpoints.Unavailable();
        var (input, failure) = await SettingsEndpoints.ReadEditAsync<TyphoonInput>(context, 512).ConfigureAwait(false);
        if (failure is not null) return failure;
        if (input is null || input.Date == default) return Results.BadRequest();

        try
        {
            var result = await service.RegisterAsync(scope, input.Date.ToDateTime(TimeOnly.MinValue),
                context.RequestAborted).ConfigureAwait(false);
            return Results.Ok(new { result.LocalDate, result.AffectedRequests, result.ReturnedMinutes,
                result.AlreadyRegistered });
        }
        catch (LeaveRuleException fault) { return LeaveEndpoints.Reject(fault.Failure); }
    }
}

/// <summary>停班手動登記只接受行政適用的本地日期。</summary>
/// <param name="Date">相應教會牆上日曆上的日期，不接受時戳或時區推算。</param>
internal sealed record TyphoonInput(DateOnly Date);
