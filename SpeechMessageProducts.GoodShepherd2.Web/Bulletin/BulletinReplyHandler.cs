/*
檔案整體說明
目的與定位：G1-9 的教會消息及桌機佈告欄入口，由共用 dispatcher 交付單筆已驗簽 LINE 事件。
主要功能與流程：只接固定 postback 與兩個桌機關鍵字，以驗簽 Channel 及一對一主體取得權威快照。
再驗範圍，規整公告及本人通知。G1 無可顯示週曆資料時呈現核定提示，組成三張 Flex 後借原 token 呼叫 Reply。
使用邊界與維護：角色、小組、LIFF 及教會從伺服器端取得。來源及傳送各自負責其 I/O 與租約。
本檔沒有推播、額度帳、快取、背景工作或共享可變回應，僅持有當次有界快照和訊息，完整等待來源及傳送。
取消向下游傳遞；真正異常交既有 queue 診斷。合成 dispatcher 測試驗證單次 Reply 及範圍拒絕。
*/
using System.Text.Json;
using Line.Messaging;
using LineMessagingProcessor.AspNetCore.Webhooks;
using SpeechMessageProducts.GoodShepherd.Core.Bulletin;
using SpeechMessageProducts.GoodShepherd2.Web.Composition;

namespace SpeechMessageProducts.GoodShepherd2.Web.Bulletin;

/// <summary>以已驗簽 Channel 和主體重新建立作用範圍與單次完整佈告回覆候選。</summary>
internal interface IBulletinReplyReader
{
    /// <summary>找同教會有效會友，查權威對象、當週行事曆及本人通知。無法驗證時回空，查詢和資源清理均須完整等待。</summary>
    ValueTask<BulletinReplySnapshot?> ReadAsync(string channelKey, string subject, CancellationToken cancellationToken);
}

/// <summary>只接單次已驗事件的 LINE Reply 傳送邊界，沒有推播或額度操作。</summary>
internal interface IBulletinReplySender
{
    /// <summary>以已驗 Channel 的憑證和原事件一次性 token 使用 Reply，等待回傳後歸還資源。</summary>
    ValueTask ReplyAsync(string channelKey, string replyToken, FlexMessage message, CancellationToken cancellationToken);
}

/// <summary>當次已驗證的來源範圍與完整回應候選，由本次事件持有。</summary>
/// <param name="ChannelKey">權威配發確認的 Messaging Channel 公開鍵。</param>
/// <param name="Subject">簽章事件的 LINE 主體，已重新驗為作用中會友。</param>
/// <param name="Viewer">同教會通知與佈告需要的正式身份及受眾資格。</param>
/// <param name="AsOf">來源一致查詢時刻，佈告發布和到期依此值判定。</param>
/// <param name="LiffId">與此教會 Channel 同範圍的已驗 LIFF app ID。</param>
/// <param name="Announcements">有界完整佈告候選。</param>
/// <param name="Calendar">同教會當週行事曆候選，由來源先以教會時區取當週範圍。</param>
/// <param name="Notices">有界完整的本人通知候選。</param>
/// <param name="RegistrationOnlyNotices">核定過渡期，只啟用本人 F9 通知。此值由已驗來源提供。</param>
internal sealed record BulletinReplySnapshot(string ChannelKey, string Subject, BulletinViewer Viewer,
    DateTimeOffset AsOf, string? LiffId, IReadOnlyList<BulletinRow> Announcements,
    IReadOnlyList<BulletinCalendarRow> Calendar, IReadOnlyList<MyNoticeRow> Notices, bool RegistrationOnlyNotices = false)
{
    /// <summary>固定診斷名稱，避免輸出候選、識別或標題。</summary>
    public override string ToString() => nameof(BulletinReplySnapshot);
}

/// <summary>當週可向會友顯示的行事曆摘要，使用正式主鍵檢查重複。</summary>
/// <param name="Id">權威行事曆正式主鍵。</param>
/// <param name="ChurchId">來源教會主鍵。</param>
/// <param name="Title">活動顯示摘要。</param>
/// <param name="StartsAt">當週活動開始時間，供排序使用。</param>
internal readonly record struct BulletinCalendarRow(Guid Id, Guid ChurchId, string Title, DateTimeOffset StartsAt)
{
    /// <summary>固定診斷名稱，避免輸出教會識別或活動資訊。</summary>
    public override string ToString() => nameof(BulletinCalendarRow);
}

/// <summary>只處理已驗簽、可 Reply、且屬一對一會友的教會消息命令。</summary>
internal sealed class BulletinReplyHandler(IBulletinReplyReader reader, IBulletinReplySender sender) : IChurchMessageHandler
{
    private const string Action = "action=bulletin";
    private const int CardLimit = 5;

    /// <summary>供 dispatcher 啟動驗證使用的固定名稱。</summary>
    public string Name => "bulletin-reply";

    /// <summary>固定優先序，只在精確符合本站既有命令時參與選路。</summary>
    public int Priority => 100;

    /// <summary>僅保留佈告的固定宮格 postback 前綴，另於 CanHandle 核對原字串完全相符。</summary>
    public IReadOnlyCollection<string> PostbackPrefixes { get; } = Array.AsReadOnly(new[] { Action });

    /// <summary>選路期間只驗事件形狀，不查詢資料且不送 LINE。</summary>
    public bool CanHandle(WebhookEnvelope envelope) => TryReadCommand(envelope, out _);

    /// <summary>完整查詢、核對與組裝三張卡片後，只使用原事件的 Reply。</summary>
    public async ValueTask HandleAsync(WebhookEnvelope envelope, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryReadCommand(envelope, out var subject) || envelope.ReplyToken is not { } replyToken)
            return;

        var snapshot = await reader.ReadAsync(envelope.ChannelId, subject, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (snapshot is null || snapshot.ChannelKey != envelope.ChannelId || snapshot.Subject != subject ||
            snapshot.Viewer.ChurchId == Guid.Empty || snapshot.Viewer.ContactId == Guid.Empty)
            return;

        var announcements = AudienceFilter.Latest(snapshot.Announcements, snapshot.Viewer, snapshot.AsOf,
            cancellationToken: cancellationToken);
        var notices = MyNoticesQuery.ForViewer(snapshot.Notices, snapshot.Viewer, cancellationToken: cancellationToken);
        if (snapshot.RegistrationOnlyNotices && snapshot.Notices.Any(row => row.Kind != MyNoticeKind.ApprovalResult ||
            row.ChurchId != snapshot.Viewer.ChurchId || row.ContactId != snapshot.Viewer.ContactId))
            throw new InvalidOperationException("過渡期通知來源與本人範圍不符。");
        var calendar = ReadCalendar(snapshot, cancellationToken);
        var liff = snapshot.LiffId;
        var link = liff is { Length: > 0 and <= 80 } && liff.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
            ? new UriTemplateAction("閱讀全文", $"https://liff.line.me/{liff}/bulletin")
            : null;

        var message = new FlexMessage("教會消息")
        {
            Contents = new CarouselContainer
            {
                Contents =
                {
                    Card("教會公告", announcements.Select(row => row.Title), "目前沒有公告", link),
                    Card("本週行事曆", calendar.Select(row => row.Title), "本週行事曆資料尚未提供"),
                    Card("我的通知", notices.Select(row => row.Title),
                        snapshot.RegistrationOnlyNotices ? "目前沒有通知" : "目前沒有個人通知",
                        unavailable: snapshot.RegistrationOnlyNotices ? "報名繳費、服事回覆、請假簽核資料尚未提供" : null)
                }
            }
        };
        cancellationToken.ThrowIfCancellationRequested();
        await sender.ReplyAsync(envelope.ChannelId, replyToken, message, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>核對同教會及正式事件身份，排序前拒絕超量來源或同一事件重複。</summary>
    private static BulletinCalendarRow[] ReadCalendar(BulletinReplySnapshot snapshot, CancellationToken cancellationToken)
    {
        if (snapshot.Calendar.Count > AudienceFilter.MaximumCandidates)
            throw new InvalidOperationException("行事曆來源超出單次候選上限。");

        var identities = new HashSet<Guid>();
        var candidates = new List<BulletinCalendarRow>();
        foreach (var row in snapshot.Calendar)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (row.ChurchId != snapshot.Viewer.ChurchId)
                continue;
            if (row.Id == Guid.Empty || !identities.Add(row.Id))
                throw new InvalidOperationException("行事曆來源含無效或重複的正式識別。");
            candidates.Add(row);
        }
        return candidates.OrderBy(row => row.StartsAt).ThenBy(row => row.Id).Take(CardLimit).ToArray();
    }

    /// <summary>每次組裝全新的卡片及有限摘要，超長或空白的來源摘要拒絕交付。</summary>
    private static BubbleContainer Card(string title, IEnumerable<string> texts, string empty, UriTemplateAction? link = null, string? unavailable = null)
    {
        var body = new BoxComponent(BoxLayout.Vertical) { Spacing = Spacing.Sm };
        body.Contents.Add(new TextComponent(title) { Weight = Weight.Bold, Wrap = true });
        foreach (var text in texts.Take(CardLimit))
        {
            if (string.IsNullOrWhiteSpace(text) || text.Length > 200)
                throw new InvalidOperationException("教會消息摘要缺少可顯示的有界文字。");
            body.Contents.Add(new TextComponent(text) { Wrap = true, MaxLines = 2 });
        }
        if (body.Contents.Count == 1)
            body.Contents.Add(new TextComponent(empty) { Wrap = true });
        if (unavailable is not null)
            body.Contents.Add(new TextComponent(unavailable) { Wrap = true });
        var card = new BubbleContainer { Body = body };
        if (link is not null)
        {
            var footer = new BoxComponent(BoxLayout.Vertical);
            footer.Contents.Add(new ButtonComponent(link) { Style = ButtonStyle.Link, Height = ButtonHeight.Sm });
            card.Footer = footer;
        }
        return card;
    }

    /// <summary>拒絕非一對一及模糊資料。沒有 reply token 時不搶占其他 handler 的選路。</summary>
    private static bool TryReadCommand(WebhookEnvelope envelope, out string subject)
    {
        subject = string.Empty;
        if (envelope.ReplyToken is null || !TryRead(envelope.Event, "source", out var source) ||
            ReadString(source, "type") != "user" ||
            ReadString(source, "userId") is not { Length: 33 } userId || userId[0] != 'U')
            return false;
        foreach (var character in userId.AsSpan(1))
            if (character is not (>= '0' and <= '9' or >= 'a' and <= 'f'))
                return false;

        var command = ReadString(envelope.Event, "type") switch
        {
            "postback" => TryRead(envelope.Event, "postback", out var postback) && ReadString(postback, "data") == Action,
            "message" => TryRead(envelope.Event, "message", out var message) && ReadString(message, "type") == "text" &&
                ReadString(message, "text") is "選單" or "佈告欄",
            _ => false
        };
        if (command)
            subject = userId;
        return command;
    }

    /// <summary>只取得唯一字串，不轉型、修剪或嘗試從替代欄位取值。</summary>
    private static string? ReadString(JsonElement root, string name) =>
        TryRead(root, name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>重複同名欄位時整個值不成立，避免採用 JSON 的最後一個值。</summary>
    private static bool TryRead(JsonElement root, string name, out JsonElement value)
    {
        value = default;
        if (root.ValueKind != JsonValueKind.Object)
            return false;
        foreach (var field in root.EnumerateObject())
        {
            if (!field.NameEquals(name))
                continue;
            if (value.ValueKind != JsonValueKind.Undefined)
                return false;
            value = field.Value;
        }
        return value.ValueKind != JsonValueKind.Undefined;
    }
}
