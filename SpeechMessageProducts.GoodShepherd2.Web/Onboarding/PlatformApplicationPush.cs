/*
 * 檔案整體說明
 * 目的與定位：把已驗平台案件的通知交給好牧人 Host 既有的 F5 發送出口。
 * 主要流程：帶入正式案件識別與原業務事件鍵，F5 重讀固定平台、T00 與權威收件人。純文字與整批審核卡走同一傳送入口。
 * 信任與隔離：本轉接不授權，不以輸入品牌、帳戶或收件人代替資料庫核對。只有 F5 確認接受才返回成功。
 * 資源與驗證：所有資料只保留到當次 await 結束，F5 擁有 SDK、HTTP、紀錄與重試策略。
 * 不另建工作或重送。離線證據驗證同一 F5 出口及案件事件鍵，不代表 LINE 實機送達。
 */
using Line.Messaging;
using LineMessagingProcessor.Core.Gateway;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>既有 F5 的平台案件通知轉接，只接受已驗的伺服器端候選。</summary>
internal sealed class PlatformApplicationPush(ILinePushGateway gateway) : IPlatformApplicationPush
{
    /// <summary>將固定平台案件與當次通知交給 F5，保留原事件鍵及取消邊界。</summary>
    public Task<bool> SendAsync(Guid platformId, string channelId, Guid applicationId, string recipientId,
        string text, string operationKey, CancellationToken ct) =>
        SendMessagesAsync(platformId, channelId, applicationId, [recipientId], [new TextMessage(text)], operationKey, ct);

    /// <summary>將同一案件的完整通知交給 F5，所有收件人都已確認接受才回成功。</summary>
    internal async Task<bool> SendMessagesAsync(Guid platformId, string channelId, Guid applicationId,
        IReadOnlyList<string> recipients, IReadOnlyList<ISendMessage> messages, string operationKey, CancellationToken ct)
    {
        var scope = new PushScope(GoodShepherd2Product.Name, channelId, platformId, "", null)
        {
            PlatformApplicationId = applicationId
        };
        int recipientCount = recipients.Count;
        var result = await gateway.SendAsync(scope, recipients, messages,
            MessageCategory.Transactional, operationKey, ct).ConfigureAwait(false);
        return result.RejectedReason == PushRejectedReason.None && result.AcceptedRecipientCount == recipientCount &&
            !result.RequiresReconciliation;
    }
}
