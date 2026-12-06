/*
檔案整體說明
目的與定位：好牧人 2.0 G2-1 已驗教會 Channel 的簽到事件入口，支援宮格及完整文字命令。
主要功能與流程：宮格 action=attend 只請求聚會選項；每個明確聚會動作與對應文字由同一 Core 寫入同一業務鍵。
只有已驗事件原 Reply token 及有權會友參與，失敗交現有 queue 診斷。沒有小組歸屬時只回引導。
使用邊界與維護：真實權威以本次 LINE 主體、教會、Channel、Contact 與小組為界。Reply 擁有一次性傳輸，
由發送器在回覆前再確認歸屬與教會署名。本入口 await 資料及回覆，不另設排程、不保存事件、會友或 token。
資料和連線由各自在運作期間的擁有者處理；取消、例外與資源釋放由擁有者完成後才返回。離線量測不含現場網路。
*/
using System.Text.Json;
using LineMessagingProcessor.AspNetCore.Webhooks;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd2.Web.Composition;

namespace SpeechMessageProducts.GoodShepherd2.Web.Daily;

/// <summary>已核對原 Channel 的單次會友投影，純值不保留事件或資料服務。</summary>
internal sealed record CheckInMember(AttendanceScope Scope, Guid ContactId, Guid? GroupId);

/// <summary>由既有固定產品、原 Channel、驗簽 LINE 與已驗 Contact 取得單次範圍。</summary>
internal interface ICheckInEventAuthority
{
    /// <summary>完整重驗本次 scope。缺會友綁定或原教會時只回拒絕，歸還資源後再交純值。</summary>
    ValueTask<CheckInMember?> ResolveAsync(WebhookEnvelope envelope, string subject, CancellationToken ct);
}

/// <summary>簽到已授權的固定 Reply 分類，沒有任何推播額度操作。</summary>
internal enum CheckInReply
{
    /// <summary>以 Quick Reply 提供三類聚會選擇，沒有簽到寫入。</summary>
    Prompt,
    /// <summary>首次簽到已提交。回已核定的署名及經文。</summary>
    Recorded,
    /// <summary>查得原週簽到。回固定本週已回報提示及經文。</summary>
    AlreadyRecorded,
    /// <summary>會友沒有已驗小組，提示聯絡小組長。</summary>
    NoGroup
}

/// <summary>本次事件的 LINE Reply 傳輸接點。負責教會署名、經文與正式資源排空。</summary>
internal interface ICheckInReplySender
{
    /// <summary>將固定結果交一次性 Reply。結果未明保留當次記錄，不改用推播或新鍵補送。</summary>
    ValueTask SendAsync(WebhookEnvelope envelope, CheckInMember member, CheckInReply reply, CancellationToken ct);
}

/// <summary>驗證簽到命令後，依正式授權與同週原子鍵派送同一已驗事件。</summary>
internal sealed class CheckInHandler(ICheckInEventAuthority authority, CheckInService checkIn, ICheckInReplySender sender)
    : IChurchMessageHandler
{
    /// <summary>組合根用的固定名稱。</summary>
    public string Name => "gs2-check-in";
    /// <summary>只處理精確命令，優先序只供同事件的預期分派。</summary>
    public int Priority => 100;
    /// <summary>既有出席宮格及所屬明確動作，保留其餘功能前綴。</summary>
    public IReadOnlyCollection<string> PostbackPrefixes { get; } = Array.AsReadOnly(new[] { "action=attend" });

    /// <summary>僅命中已知操作，讀取 JSON 不觸及資料庫或 LINE。</summary>
    public bool CanHandle(WebhookEnvelope envelope) => ReadCommand(envelope.Event) is not Command.None;

    /// <summary>已授權的精確簽到走同一 Core，Reply 只向本事件，並等待傳輸完成。</summary>
    public async ValueTask HandleAsync(WebhookEnvelope envelope, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var command = ReadCommand(envelope.Event);
        if (command == Command.None || envelope.ReplyToken is null ||
            !envelope.Event.TryGetProperty("source", out var source) || ReadString(source, "type") != "user" ||
            ReadString(source, "userId") is not { Length: 33 } subject || subject[0] != 'U' ||
            subject.Skip(1).Any(c => c is not (>= '0' and <= '9' or >= 'a' and <= 'f')))
            return;
        var member = await authority.ResolveAsync(envelope, subject, cancellationToken).ConfigureAwait(false);
        if (member is null || member.ContactId == Guid.Empty || member.Scope.OrganizationId == Guid.Empty || member.Scope.ChurchId == Guid.Empty)
            return;

        CheckInReply reply;
        if (command == Command.Prompt)
            reply = CheckInReply.Prompt;
        else if (command == Command.SmallGroup && member.GroupId is null)
            reply = CheckInReply.NoGroup;
        else
        {
            var meeting = command switch
            {
                Command.Sunday => AttendanceMeeting.Sunday,
                Command.SmallGroup => AttendanceMeeting.SmallGroup,
                Command.PrayerMeeting => AttendanceMeeting.PrayerMeeting,
                _ => throw new InvalidOperationException("不支援的簽到聚會。")
            };
            var group = meeting == AttendanceMeeting.SmallGroup ? member.GroupId : null;
            var added = await checkIn.CheckInAsync(member.Scope, member.ContactId, group, meeting, cancellationToken).ConfigureAwait(false);
            reply = added ? CheckInReply.Recorded : CheckInReply.AlreadyRecorded;
        }

        await sender.SendAsync(envelope, member, reply, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>僅接受完整合法的兩種輸入形狀與固定動作，不修剪、不猜聚會。</summary>
    private static Command ReadCommand(JsonElement value)
    {
        var type = ReadString(value, "type");
        if (type == "message" && value.TryGetProperty("message", out var message) && ReadString(message, "type") == "text")
            return ReadString(message, "text") switch
            {
                "主日出席" => Command.Sunday,
                "小組出席" => Command.SmallGroup,
                _ => Command.None
            };
        if (type == "postback" && value.TryGetProperty("postback", out var postback))
            return ReadString(postback, "data") switch
            {
                "action=attend" => Command.Prompt,
                "action=attend-sunday" => Command.Sunday,
                "action=attend-small-group" => Command.SmallGroup,
                "action=attend-prayer" => Command.PrayerMeeting,
                _ => Command.None
            };
        return Command.None;
    }

    /// <summary>巢狀物件掃描有界，任何影響分類或身分的欄位只接受唯一有效字串。</summary>
    private static string? ReadString(JsonElement value, string name)
    {
        if (value.ValueKind != JsonValueKind.Object)
            return null;
        var count = 0;
        var found = false;
        string? text = null;
        foreach (var property in value.EnumerateObject())
        {
            if (++count > 20)
                return null;
            if (!property.NameEquals(name))
                continue;
            if (found || property.Value.ValueKind != JsonValueKind.String)
                return null;
            found = true;
            text = property.Value.GetString();
        }
        return text;
    }

    /// <summary>從已驗事件解析出的封閉命令。</summary>
    private enum Command
    {
        /// <summary>事件不屬簽到。</summary>
        None,
        /// <summary>宮格的聚會選擇動作。</summary>
        Prompt,
        /// <summary>明確主日簽到。</summary>
        Sunday,
        /// <summary>明確小組簽到。</summary>
        SmallGroup,
        /// <summary>明確禱告會簽到。</summary>
        PrayerMeeting
    }
}
