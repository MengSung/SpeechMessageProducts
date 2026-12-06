/*
檔案整體說明
目的與定位：G3-3 只從 Core 同工可見的原邀請建構 LINE Flex 與固定確認文字。
主要功能與流程：完整卡片含邀請標題、UTC 回覆期限，以及兩個同原邀請的固定 postback。
解析和建卡共用前綴與動作白名單，拒絕重複參數、尾碼、空或非標準 GUID，避免按鈕或回覆帶順位。
使用邊界與維護：派送 owner 在呼叫前驗正式教會、原 Channel、仍有效的邀請與同一會友。
此檔只使用無個資的純值與每次新建的可變 SDK 訊息，沒有外部 I/O、執行緒、快取、憑證、
原事件 token 或交付責任。離線測試核對 Flex 兩個按鈕與已驗事件回覆。
*/
using System.Globalization;
using Line.Messaging;
using SpeechMessageProducts.GoodShepherd.Core.Service;

namespace SpeechMessageProducts.GoodShepherd2.Web.Service;

/// <summary>只映射原邀請與動作，沒有會友、角色、教會、Channel、名額或順位參數。</summary>
internal static class ServiceInvitationPostback
{
    /// <summary>Dispatcher 的固定獨占前綴。</summary>
    internal const string Prefix = "gs2-svc=";
    private const string AcceptStart = Prefix + "accept:";
    private const string DeclineStart = Prefix + "decline:";

    /// <summary>只接受本卡片能產生的兩個動作及規範明確的正式邀請識別。</summary>
    internal static string Format(Guid invitationId, ServiceInvitationAction action)
    {
        if (invitationId == Guid.Empty) throw new ArgumentException("服事卡片缺原邀請鍵。", nameof(invitationId));
        var prefix = action switch
        {
            ServiceInvitationAction.Accept => AcceptStart,
            ServiceInvitationAction.Decline => DeclineStart,
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };
        return prefix + invitationId.ToString("D");
    }

    /// <summary>只接受固定動作與 D 格式 GUID，不修剪或忽略其餘字元。</summary>
    internal static bool TryParse(string data, out Guid invitationId, out ServiceInvitationAction action)
    {
        invitationId = default;
        action = default;
        var input = data.AsSpan();
        int prefixLength;
        if (input.StartsWith(AcceptStart, StringComparison.Ordinal))
        {
            prefixLength = AcceptStart.Length;
            action = ServiceInvitationAction.Accept;
        }
        else if (input.StartsWith(DeclineStart, StringComparison.Ordinal))
        {
            prefixLength = DeclineStart.Length;
            action = ServiceInvitationAction.Decline;
        }
        else return false;

        var value = input[prefixLength..];
        return value.Length == 36 && Guid.TryParseExact(value, "D", out invitationId) && invitationId != Guid.Empty;
    }
}

/// <summary>只用已驗原邀請的同工有限值產生當次合成或正式卡片，構造時不送出。</summary>
internal static class ServiceInviteFlexBuilder
{
    /// <summary>對同一原邀請提供接受與婉拒，不從管理名單取任何其他欄位。</summary>
    internal static FlexMessage Build(VolunteerServiceInvitation invitation)
    {
        if (invitation.Id == Guid.Empty || invitation.RespondByUtc == default || invitation.RespondByUtc.Offset != TimeSpan.Zero)
            throw new ArgumentException("服事卡片缺原邀請或有效 UTC 期限。", nameof(invitation));

        const string title = "服事邀請";
        var body = new BoxComponent(BoxLayout.Vertical);
        body.Contents.Add(new TextComponent(title) { Wrap = true });
        var deadline = invitation.RespondByUtc.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);
        body.Contents.Add(new TextComponent($"請於 {deadline} 前回覆") { Wrap = true });

        var footer = new BoxComponent(BoxLayout.Vertical);
        footer.Contents.Add(new ButtonComponent(new PostbackTemplateAction("接受",
            ServiceInvitationPostback.Format(invitation.Id, ServiceInvitationAction.Accept))));
        footer.Contents.Add(new ButtonComponent(new PostbackTemplateAction("婉拒",
            ServiceInvitationPostback.Format(invitation.Id, ServiceInvitationAction.Decline))));
        return new FlexMessage(title) { Contents = new BubbleContainer { Body = body, Footer = footer } };
    }

    /// <summary>固定確認只陳述本人的已確認決定，不帶交接、順位或其他人。</summary>
    internal static TextMessage BuildReply(ServiceInvitationAction action) => new(action switch
    {
        ServiceInvitationAction.Accept => "已接受服事邀請。",
        ServiceInvitationAction.Decline => "已婉拒服事邀請。",
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    });
}
