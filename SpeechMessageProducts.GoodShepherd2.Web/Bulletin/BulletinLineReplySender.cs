/*
檔案整體說明
目的與定位：G1-9 佈告欄借用固定產品 F3 目錄與 LINE SDK，將組裝完成的一則 Flex 交由 Reply API。
主要功能與流程：以原事件經權威驗證的 Channel 取得不透明憑證，建立該事件獨占的 SDK 租約。
取消連結包含當次 Webhook 期限及 Host 停止。只呼叫一次 SDK Reply，不改用推播、不讀寫額度帳。
使用邊界與維護：固定產品的來源負責憑證更新及保留期。傳輸由 Host 唯一持有，無 Cookie、轉址或
共用認證狀態。當次租約等待 HTTP 返回後先處置 SDK 再釋放取消連結；失敗交既有 queue 診斷。
無額外計時器、通知或重送工作。合成測試在建立網路前檢查 SDK 請求與併行隔離。
*/
using Line.Messaging;
using LineMessagingProcessor.Core;
using LineMessagingProcessor.Core.ChannelPool;

namespace SpeechMessageProducts.GoodShepherd2.Web.Bulletin;

/// <summary>只對已驗的單筆事件借用同一 Channel 的 SDK Reply 能力。</summary>
internal sealed class BulletinLineReplySender(IChannelCredentialSource credentials, IHostApplicationLifetime lifetime,
    [FromKeyedServices(BulletinLineReplySender.TransportKey)] SocketsHttpHandler transport) : IBulletinReplySender
{
    /// <summary>Host 管理的佈告 Reply 傳輸名稱，與其他 LINE 業務傳輸各自排空及處置。</summary>
    internal const string TransportKey = "GoodShepherd2.BulletinReply";

    /// <summary>只用當次事件登入及回覆，等待 SDK 真正完成後歸還短期租約。錯誤由上游處理。</summary>
    public async ValueTask ReplyAsync(string channelKey, string replyToken, FlexMessage message,
        CancellationToken cancellationToken)
    {
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.ApplicationStopping);
        operation.Token.ThrowIfCancellationRequested();
        if (!credentials.TryGetCredential(channelKey, out var credential) || credential is null)
            throw new InvalidOperationException("找不到該教會頻道的 Reply 憑證。");

        using var lease = LineMessagingClientLease.OpenForHost(credential, transport, operation.Token);
        await lease.Client.ReplyMessageAsync(replyToken, [message]).ConfigureAwait(false);
    }
}
