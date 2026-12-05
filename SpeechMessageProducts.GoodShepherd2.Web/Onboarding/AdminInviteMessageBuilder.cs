/*
 * 檔案整體說明
 * 目的與定位：組裝 G1-5 開通後給申請人的 LINE 管理員邀請訊息，供已驗證的名額配發流程交給 F5。
 * 主要流程：提供可在發碼前驗證的同教會、同 Channel QR 規則。建立訊息時再重驗媒體及八碼形狀，交付各自獨立的圖片和文字。
 * 使用邊界與維護：名額、發布資產及邀請碼的歸屬由伺服器呼叫端重驗。本文不接收使用者指定目的網址，
 * 不發布加好友網址或快速回覆。LINE 圖片模型只帶公開取圖位置，邀請碼只在同一次發送的文字候選中使用。
 * 資源與驗證：無圖片下載、持久化、快取或背景發送；輸入不符以固定訊息拒絕，離線測試涵蓋內容與範圍。
 */
using Line.Messaging;
using LineMessagingProcessor.AspNetCore.Webhooks;

namespace SpeechMessageProducts.GoodShepherd2.Web.Onboarding;

/// <summary>由教會 QR 發布來源提供的純媒體位置及其正式配發範圍。</summary>
/// <param name="ChurchId">已核對的教會 account ID。</param>
/// <param name="ChannelId">已配發給該教會的 LINE Channel。</param>
/// <param name="Original">公開可讀的 QR 原圖 HTTPS 媒體位置。</param>
/// <param name="Preview">公開可讀的 LINE 預覽圖 HTTPS 媒體位置。</param>
internal sealed record AdminInviteQr(Guid ChurchId, string ChannelId, Uri Original, Uri Preview)
{
    /// <summary>避免一般診斷自動展開配發或媒體位置。</summary>
    public override string ToString() => nameof(AdminInviteQr);
}

/// <summary>將已核定的配發、QR 與邀請碼轉成當次 LINE 候選，不持有發送或資料儲存資源。</summary>
internal static class AdminInviteMessageBuilder
{
    /// <summary>建立同教會同 Channel 的 QR 和純文字八碼邀請，既有好友可直接輸入。</summary>
    internal static IReadOnlyList<ISendMessage> Build(Guid churchId, string channelId, AdminInviteQr qr, string code)
    {
        ArgumentNullException.ThrowIfNull(qr);
        if (!IsValidQr(churchId, channelId, qr))
            throw new ArgumentException("Admin invitation QR scope or media is invalid.", nameof(qr));

        if (code is not { Length: 8 } || !code.All(char.IsAsciiLetterOrDigit))
            throw new ArgumentException("Admin invitation code has an invalid shape.", nameof(code));

        return Array.AsReadOnly<ISendMessage>([
            new ImageMessage(qr.Original.AbsoluteUri, qr.Preview.AbsoluteUri),
            new TextMessage($"教會頻道已開通。請掃描上方 QR 加入教會 LINE，再於聊天室輸入邀請碼。\n已加入者可直接輸入。\n管理員邀請碼：{code}")
        ]);
    }

    /// <summary>發碼前確認同一教會、同一數字 LINE 頻道及可公開取用的兩張圖片，避免發出無法交付的邀請。</summary>
    internal static bool IsValidQr(Guid churchId, string channelId, AdminInviteQr? qr) =>
        qr is not null && churchId != Guid.Empty && WebhookOptions.IsValidChannelId(channelId) &&
        qr.ChurchId == churchId && qr.ChannelId == channelId &&
        IsPublicMediaReference(qr.Original) && IsPublicMediaReference(qr.Preview);

    /// <summary>只接受合規且有界的公開 HTTPS 取圖位置，拒絕可攜帶認證資料的 URI 欄位。</summary>
    internal static bool IsPublicMediaReference(Uri? uri) =>
        uri is { IsAbsoluteUri: true } && uri.IsWellFormedOriginalString() &&
        uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.HostNameType == UriHostNameType.Dns &&
        uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0 &&
        uri.AbsoluteUri.Length <= 1000;
}
