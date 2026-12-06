/*
檔案整體說明
目的與定位：把週報區長訊息交給既有 F5 唯一推播出口。只接受核心給的一位正式區長
和單區計數，週報使用營運類別，對應規劃書的 C 類。
主要功能與流程：送出前逐案重新查有效的區長、同教會 Channel 及已綁定使用者，
再以固定 EventId 交 F5。僅接受 F5 報告明確接受一人，未知沿原鍵進入既有對帳。
使用邊界與維護：傳輸權限、測試租戶限制、重試帳本和 HTTP 生命期由 F5 所擁有。
正式聯絡人及 LINE userId 只存於此 async 作業的局部資料，不寫記錄、Session、長期
快取或例外。真實發送異常向 F4 原樣傳遞；已失去角色的收件人不進 F5。
*/
using System.Globalization;
using Line.Messaging;
using LineMessagingProcessor.Core.Gateway;
using SpeechMessageProducts.GoodShepherd.Core.WeeklyRollup;

namespace SpeechMessageProducts.GoodShepherd2.Web.Weekly;

/// <summary>待發送的短期權威路由，只可用於目前的一次區長週報流程。</summary>
/// <param name="Leader">送出前重驗的同一正式角色及區域。</param>
/// <param name="Scope">F5 需要且會再次核對的正式產品、教會和 Channel。</param>
/// <param name="UserId">同一位區長在同一 Channel 的綁定使用者，不可進入診斷。</param>
internal sealed record WeeklyLineRecipient(WeeklyAreaLeader Leader, PushScope Scope, string UserId)
{
    /// <summary>避免記錄器預設展開送訊識別與來源路由。</summary>
    public override string ToString() => "WeeklyLineRecipient";
}

/// <summary>送出時再查現行、使用中且符合當前教會區域的正式角色與綁定。</summary>
internal interface IWeeklyAreaRecipientAuthority
{
    /// <summary>如果角色已移除或該使用者無有效綁定，回空值；來源故障保留原例外。</summary>
    Task<WeeklyLineRecipient?> ResolveAsync(WeeklyAreaLeader leader, CancellationToken cancellationToken);
}

/// <summary>自已驗區長指派借用既有 F5 呼叫，分類及事件鍵由產品程式決定。</summary>
/// <param name="deployment">同一個可信組合根決定的固定組織。</param>
/// <param name="authority">送出時重驗區長授權及 LINE 路由。</param>
/// <param name="gateway">Host owner 提供的既有 F5 gateway。</param>
internal sealed class WeeklyAreaLineSender(WeeklyDeployment deployment, IWeeklyAreaRecipientAuthority authority,
    ILinePushGateway gateway) : IWeeklyAreaReportSender
{
    /// <summary>只投遞此時仍具資格的區長，F5 前置拒絕、未接受或對帳中保持明確失敗。</summary>
    public async Task SendOnceAsync(WeeklyAreaNotice notice, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (notice.EventId == Guid.Empty || notice.Recipient.Scope != notice.Period.Scope ||
            notice.Period.Scope.OrganizationId != deployment.Organization)
            throw new InvalidOperationException("週報訊息未通過固定部署組織驗證。");
        var resolved = await authority.ResolveAsync(notice.Recipient, cancellationToken).ConfigureAwait(false);
        if (resolved is null) return;
        if (resolved.Leader != notice.Recipient || resolved.Scope.Product != GoodShepherd2Product.Name ||
            resolved.Scope.TenantId != notice.Period.Scope.ChurchId || resolved.Scope.PlatformApplicationId is not null ||
            string.IsNullOrWhiteSpace(resolved.UserId))
            throw new InvalidOperationException("週報訊息的角色、教會或 Channel 不符。");

        var totals = notice.Totals;
        var text = string.Create(CultureInfo.InvariantCulture,
            $"本區週報 {notice.Period.WeekKey}\n已回報 {totals.Uploaded} 組，未知 {totals.Unknown} 組\n已回報出席 {totals.Present} 人，新朋友 {totals.Newcomers} 人");
        var result = await gateway.SendAsync(resolved.Scope, [resolved.UserId], [new TextMessage(text)],
            MessageCategory.Operational, notice.EventId.ToString("N"), cancellationToken).ConfigureAwait(false);
        if (result.RejectedReason != PushRejectedReason.None || result.RequiresReconciliation || result.AcceptedRecipientCount != 1)
            throw new InvalidOperationException("區長週報未取得原發送事件的明確平台接受結果。");
    }
}
