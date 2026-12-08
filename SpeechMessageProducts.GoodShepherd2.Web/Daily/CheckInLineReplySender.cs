/*
檔案整體說明
目的與定位：G2-1 已授權簽到事件的單次 LINE Reply owner，將明確聚會選項及固定結果送回原事件。
主要功能與流程：Prompt 使用三個 Quick Reply postback，分別選主日、小組與禱告會。已確認出席可附加經文純值；傳輸 owner 不查詢或保存經文歷史。
結果訊息只回固定簽到、代禱受理或表單提示，沒有代禱本文。傳輸只使用原事件 Channel 及 ReplyToken。
使用邊界與維護：Credential source、Host lifetime、transport 由 Host DI 擁有，處理器只借用。
每筆建立有限生命的 SDK lease，連結 request cancellation 及 Host stopping，完整 await 返回後 Dispose。
缺憑證、取消與傳輸錯誤保留原始拒絕／例外；不轉 Push、不重送、不存 token 或使用者狀態。
合成 HTTP 測試逐請求驗 Channel、原 ReplyToken 及 Quick Reply，傳輸一律攔截不連外。
*/
using Line.Messaging;
using LineMessagingProcessor.AspNetCore.Webhooks;
using LineMessagingProcessor.Core;
using LineMessagingProcessor.Core.ChannelPool;

namespace SpeechMessageProducts.GoodShepherd2.Web.Daily;

/// <summary>將已驗事件的固定簽到狀態轉為單次 Reply，不呼叫 push 或額度服務。</summary>
internal sealed class CheckInLineReplySender(IChannelCredentialSource credentials, IHostApplicationLifetime lifetime,
    [FromKeyedServices("GoodShepherd2.CheckInReply")] SocketsHttpHandler transport) : ICheckInReplySender
{
    /// <summary>由 Host 唯一持有的簽到連線池識別，與佈告及宮格各自排空。</summary>
    internal const string TransportKey = "GoodShepherd2.CheckInReply";

    /// <summary>每次建立當次 Reply 的可變 DTO，避免在不同事件間共享訊息模型。</summary>
    private static QuickReply CreatePrompt() => new(
    [
        new QuickReplyButtonObject(new PostbackTemplateAction("主日出席", "action=attend-sunday")),
        new QuickReplyButtonObject(new PostbackTemplateAction("小組出席", "action=attend-small-group")),
        new QuickReplyButtonObject(new PostbackTemplateAction("禱告會出席", "action=attend-prayer"))
    ]);

    /// <summary>使用原事件的驗簽 Channel、一次性 token 及分區憑證。每次訊息候選只屬本次呼叫。</summary>
    public async ValueTask SendAsync(WebhookEnvelope envelope, CheckInMember member, CheckInReply reply,
        CheckInVerseReply? verse, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentNullException.ThrowIfNull(member);
        ct.ThrowIfCancellationRequested();
        if (envelope.ReplyToken is not { Length: > 0 } replyToken ||
            member.Scope.OrganizationId == Guid.Empty || member.Scope.ChurchId == Guid.Empty || member.ContactId == Guid.Empty)
            throw new InvalidOperationException("出席 Reply 範圍缺漏。");
        if (verse is not null && reply is not (CheckInReply.Recorded or CheckInReply.AlreadyRecorded))
            throw new InvalidOperationException("經文只能隨已確認的出席結果回覆。");
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime.ApplicationStopping);
        operation.Token.ThrowIfCancellationRequested();
        if (!credentials.TryGetCredential(envelope.ChannelId, out var credential) || credential is null)
            throw new InvalidOperationException("找不到已驗 Channel 的 Reply 憑證。");

        var message = reply switch
        {
            CheckInReply.Prompt => new TextMessage("請選擇聚會", CreatePrompt()),
            CheckInReply.Recorded => new TextMessage(AttendanceText("本週出席已記錄。", verse)),
            CheckInReply.AlreadyRecorded => new TextMessage(AttendanceText("本週已回報。", verse)),
            CheckInReply.NoGroup => new TextMessage("目前沒有可用的小組資料，請聯絡小組長。"),
            CheckInReply.PrayerReceived => new TextMessage("代禱已收到。"),
            CheckInReply.PrayerUseForm => new TextMessage("這則代禱超過文字限制，請使用 LIFF 代禱表單。"),
            _ => throw new ArgumentOutOfRangeException(nameof(reply))
        };

        using var lease = LineMessagingClientLease.OpenForHost(credential, transport, operation.Token);
        await lease.Client.ReplyMessageAsync(replyToken, [message]).ConfigureAwait(false);
    }

    /// <summary>只接受有界且具正式 ID 的經文投影；來源缺席或候選耗盡時仍保留簽到結果。</summary>
    private static string AttendanceText(string result, CheckInVerseReply? verse)
    {
        if (verse is null)
            return result;
        if (verse.Id == Guid.Empty || verse.Reference is not { Length: > 0 and <= 100 } reference ||
            reference.Any(char.IsControl) || verse.Text is not { Length: > 0 and <= 1000 } text)
            throw new InvalidOperationException("出席經文回覆來源格式無效。");
        return $"{result}\n\n{text}\n- {reference}";
    }
}
