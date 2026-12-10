/*
檔案整體說明
目的與定位：G1-7 邀請文字入口的原事件 Reply 傳輸 adapter，將 ProxyRegistration LIFF 導引送回觸發兌換的同一 LINE 使用者。
主要流程：以 webhook 已驗 Channel 查得不透明 credential，借用 Host 擁有且具有限制的 SocketsHttpHandler 建立單次 SDK lease，僅送一則 TextMessage，等待 Reply API 返回後釋放 client 與取消連結。
使用邊界與資源生命週期：不接受客戶端 token，不建立 Push、跨 Channel 路由、重試、快取或背景工作。傳輸為 DI keyed singleton，由 Host 停止時 Dispose；每次 client lease 只活於一次 Reply 呼叫。呼叫端擁有 queue 取消 token，Host 停止另行取消。
失敗與驗證：缺少已驗 Channel credential、取消或 LINE 故障均向原 Webhook queue 傳遞，不重發邀請或換用推播。合成測試須攔截 HTTP，LiveGS2 不代表真實使用者發送驗收。
*/
using Line.Messaging;
using LineMessagingProcessor.Core;
using LineMessagingProcessor.Core.ChannelPool;

namespace SpeechMessageProducts.GoodShepherd2.Web.Members;

/// <summary>只以已驗 Channel 及原 ReplyToken 傳送一次邀請續作文字。</summary>
internal sealed class InviteRedeemLineReplySender(IChannelCredentialSource credentials,
    IHostApplicationLifetime lifetime,
    [FromKeyedServices(InviteRedeemLineReplySender.TransportKey)] SocketsHttpHandler transport)
    : IInviteRedeemReplySender
{
    /// <summary>Host 擁有的邀請 Reply 傳輸鍵，與其他 LINE 業務隔離並隨 Host 排空。</summary>
    internal const string TransportKey = "GoodShepherd2.InviteReply";

    /// <summary>等待原事件 Reply 完成，回傳前釋放單次 SDK lease；不建立額外工作或重送。</summary>
    public async ValueTask ReplyAsync(string channelKey, string replyToken, TextMessage message,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(channelKey) || string.IsNullOrWhiteSpace(replyToken) || message is null)
            throw new ArgumentException("邀請 Reply 缺少原 Channel、ReplyToken 或訊息。");
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken,
            lifetime.ApplicationStopping);
        operation.Token.ThrowIfCancellationRequested();
        if (!credentials.TryGetCredential(channelKey, out var credential) || credential is null)
            throw new InvalidOperationException("找不到已驗 Channel 的邀請 Reply 憑證。");

        using var lease = LineMessagingClientLease.OpenForHost(credential, transport, operation.Token);
        await lease.Client.ReplyMessageAsync(replyToken, [message]).ConfigureAwait(false);
    }
}
