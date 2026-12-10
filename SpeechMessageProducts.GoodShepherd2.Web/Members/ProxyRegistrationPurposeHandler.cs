/*
檔案整體說明
目的與定位：G1-7 ProxyRegistration 邀請的 LIFF 續作導引，提供邀請文字 owner 所需的用途接手及原回執密文連結。
主要流程：先確認用途為 ProxyRegistration、邀請與教會 Channel 有效且沒有目標 Contact，再用部署專用 Data Protection 保護原 InviteId、OperationId、Webhook event id 及範圍，組成固定 LIFF 註冊路徑的 fragment URL。此導引不耗用邀請；最終表單資料 owner 必須重新查詢邀請並在建立草稿的同一交易內消耗它。
使用邊界與資源生命週期：只使用固定 Host LiffOptions 與短效票證服務，不建立連線、快取、計時器或背景工作。票證由 Host 金鑰環管理，綁定原 LINE 主體，最多存活十五分鐘；呼叫端只將 URL 放入本次 Reply，前端須立即移除 fragment 並以 header 傳票證。
失敗與驗證：用途、主鍵、Channel、LIFF ID 或事件鍵形狀不符時在回覆前拒絕。合成測試驗證原鍵回復、主體隔離與到期，不代表 D365 邀請已消耗、正式欄鍵已讀回或 LINE 實機發送。
*/
using System;
using System.Threading;
using System.Threading.Tasks;
using Line.Messaging;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd.Core.Invites;

namespace SpeechMessageProducts.GoodShepherd2.Web.Members;

/// <summary>當次邀請用途可選擇回覆使用者的安全續作訊息；只用於原驗簽 ReplyToken。</summary>
internal interface IInvitePurposeReplyProvider
{
    /// <summary>由已驗用途回執建構固定用途的回覆，不保存事件、身份或訊息至下一個 DI scope。</summary>
    TextMessage CreateReply(InviteRedemption redemption);
}

/// <summary>使用原 Webhook 事件 token 回覆邀請用途導引，不提供 Push 或額度旁路。</summary>
internal interface IInviteRedeemReplySender
{
    /// <summary>以已驗 Channel 及單次 ReplyToken 傳送一則訊息並完整等待傳輸結束。</summary>
    ValueTask ReplyAsync(string channelKey, string replyToken, TextMessage message,
        CancellationToken cancellationToken);
}

/// <summary>建構邀請用途專屬續作連結的受限伺服器端功能；回傳網址只供原 Webhook Reply 使用。</summary>
internal sealed class ProxyRegistrationPurposeHandler(RegistrationSubmissionTickets tickets, LiffOptions liff)
    : IInvitePurposeHandler, IInvitePurposeReplyProvider
{
    private const string LiffHost = "https://liff.line.me/";

    /// <summary>此處理器只接既有 ProxyRegistration 邀請，其他用途必須由各自 owner 負責。</summary>
    public InvitePurpose Purpose => InvitePurpose.ProxyRegistration;

    /// <summary>
    /// 確認回執可用於產生續作導引。此階段不耗用邀請或建立草稿，避免尚未收到姓名電話就消耗單次邀請。
    /// </summary>
    /// <param name="redemption">邀請碼資料 owner 對原 Webhook 事件的驗證回執。</param>
    /// <param name="cancellationToken">呼叫端取消訊號。</param>
    public Task HandleAsync(InviteRedemption redemption, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateRedemption(redemption);
        return Task.CompletedTask;
    }

    /// <summary>
    /// 以原邀請回執核發短效、主體綁定的續作 URL。LIFF fragment 不會隨 HTTP 初始請求送出，前端需讀取後立即清除。
    /// </summary>
    /// <param name="redemption">已驗證但尚未消耗的原邀請回執。</param>
    /// <returns>僅指向部署設定 LIFF 註冊路徑的 HTTPS URL。</returns>
    internal string CreateContinuationUrl(InviteRedemption redemption)
    {
        ValidateRedemption(redemption);
        if (liff is not { IsConfigured: true, LiffId: { Length: >= 3 and <= 128 } id } ||
            !id.StartsWith(liff.LoginChannelId + "-", StringComparison.Ordinal) ||
            !IsValidLiffId(id))
            throw new InvalidOperationException("代理註冊 LIFF 部署識別無效。");

        var ticket = tickets.IssueInvite(redemption);
        if (ticket.Length > 2048)
            throw new InvalidOperationException("代理註冊續作票證超過固定長度。");
        return LiffHost + id + "/register#invite=" + ticket;
    }

    /// <summary>回覆固定文字與短效 LIFF 連結，不顯示教會、邀請碼或帳戶資料。</summary>
    public TextMessage CreateReply(InviteRedemption redemption) =>
        new("邀請已驗證。請在十五分鐘內開啟下列連結填寫會友資料：" + CreateContinuationUrl(redemption));

    /// <summary>拒絕非代理用途、預先指定 Contact、缺少範圍或不完整原事件。</summary>
    private static void ValidateRedemption(InviteRedemption? redemption)
    {
        if (redemption is null || redemption.Purpose != InvitePurpose.ProxyRegistration || redemption.InviteId == Guid.Empty ||
            redemption.Scope.ChurchId == Guid.Empty || redemption.Scope.ChannelId == Guid.Empty ||
            redemption.TargetContactId.HasValue || redemption.OperationId == Guid.Empty ||
            redemption.SourceWebhookEventId is not { Length: >= 1 and <= 128 } eventId ||
            eventId.Any(character => char.IsWhiteSpace(character) || char.IsControl(character)))
            throw new InvalidOperationException("代理註冊邀請回執缺少原範圍或續作鍵。");
    }

    /// <summary>只接受由核定 Login Channel 前綴及安全字元組成的部署 LIFF ID。</summary>
    private static bool IsValidLiffId(string value)
    {
        foreach (var character in value)
            if (!(char.IsAsciiLetterOrDigit(character) || character is '-' or '_'))
                return false;
        return true;
    }
}
