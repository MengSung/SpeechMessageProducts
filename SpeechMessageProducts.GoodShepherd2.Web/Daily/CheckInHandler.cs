/*
檔案整體說明
目的與定位：好牧人 2.0 G2-1 已驗教會 Channel 的簽到事件入口，支援宮格及完整文字命令。
主要功能與流程：宮格 action=attend 只請求聚會選項；每個明確聚會動作與對應文字由同一 Core 寫入同一業務鍵。
已確認出席後可選擇經文回覆來源，沿原 webhook 衍生鍵取得並重用原選擇；正式來源尚須由 D365 owner 以已核定的歷史欄鍵實作。
只有已驗事件原 Reply token 及有權會友參與，失敗交現有 queue 診斷。沒有小組歸屬時只回引導。
使用邊界與維護：真實權威以本次 LINE 主體、教會、Channel、Contact 與小組為界。Reply 擁有一次性傳輸，
由發送器在回覆前再確認歸屬與教會署名。本入口 await 資料及回覆，不另設排程、不保存事件、會友或 token。
代禱唯有固定前綴與非空本文才進產品流程，文字入口最多 500 字。已驗事件只導出一組持久操作鍵，
即使重送時教會或會友改變，寫入器仍須以原鍵核對原範圍。本文只借用至交易返回，不加入 Reply 或診斷。
資料和連線由各自在運作期間的擁有者處理；取消、例外與資源釋放由擁有者完成後才返回。離線量測不含現場網路。
*/
using System.Globalization;
using System.Text.Json;
using LineMessagingProcessor.AspNetCore.Webhooks;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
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
    NoGroup,
    /// <summary>原操作已確定提交或已存在，回覆不含代禱本文。</summary>
    PrayerReceived,
    /// <summary>文字超過界線，提示使用 LIFF 代禱表單。</summary>
    PrayerUseForm
}

/// <summary>可安全附加到已確認出席回覆的經文純值；正式 ID 用於最近十節排除，不作文字身分。</summary>
internal sealed record CheckInVerseReply(Guid Id, string Reference, string Text)
{
    /// <summary>診斷只交固定型別，不輸出經文內容或識別。</summary>
    public override string ToString() => nameof(CheckInVerseReply);
}

/// <summary>按已驗 scope、原 Channel 與 webhook 衍生作業鍵取得或恢復經文。</summary>
internal interface ICheckInVerseReplySource
{
    /// <summary>
    /// 只接受伺服器已驗範圍、原 Channel 及穩定作業鍵。實作者以正式經文 ID 呼叫 VersePicker，排除
    /// 本人最近十節，並以教會、Channel、Contact 與原鍵核對事件收據。新的歷史 CAS／Create 與收據 Create
    /// 必須原子提交；結果未知時先讀回原收據。有效候選皆已用盡時回 null，簽到結果仍可回覆。
    /// </summary>
    /// <param name="scope">事件通過權威驗證的組織與教會。</param>
    /// <param name="channelId">LINE webhook 原 Channel，不由衍生操作鍵反推。</param>
    /// <param name="contactId">事件當次已驗證的資料庫 Contact ID。</param>
    /// <param name="operationId">由伺服器依原事件建立且重送穩定的操作鍵。</param>
    /// <param name="cancellationToken">呼叫端取消訊號；同步 SDK 必須返回及歸還租約後才可傳遞。</param>
    Task<CheckInVerseReply?> GetOrCreateAsync(AttendanceScope scope, string channelId, Guid contactId, Guid operationId,
        CancellationToken cancellationToken);
}

/// <summary>本次事件的 LINE Reply 傳輸接點。負責教會署名、經文與正式資源排空。</summary>
internal interface ICheckInReplySender
{
    /// <summary>將固定結果交一次性 Reply。結果未明保留當次記錄，不改用推播或新鍵補送。</summary>
    ValueTask SendAsync(WebhookEnvelope envelope, CheckInMember member, CheckInReply reply,
        CheckInVerseReply? verse, CancellationToken ct);
}

/// <summary>驗證簽到命令後，依正式授權與同週原子鍵派送同一已驗事件。</summary>
internal sealed class CheckInHandler(ICheckInEventAuthority authority, CheckInService checkIn,
    ICheckInReplySender sender, PrayerService? prayer = null, ICheckInVerseReplySource? verses = null)
    : IChurchMessageHandler
{
    /// <summary>組合根用的固定名稱。</summary>
    public string Name => "gs2-check-in";
    /// <summary>只處理精確命令，優先序只供同事件的預期分派。</summary>
    public int Priority => 100;
    /// <summary>既有出席宮格及所屬明確動作，保留其餘功能前綴。</summary>
    public IReadOnlyCollection<string> PostbackPrefixes { get; } = Array.AsReadOnly(new[] { "action=attend" });

    /// <summary>僅命中已知操作，讀取 JSON 不觸及資料庫或 LINE。</summary>
    public bool CanHandle(WebhookEnvelope envelope)
    {
        var command = ReadCommand(envelope.Event, out _);
        return command != Command.None && (command != Command.Prayer || prayer is not null);
    }

    /// <summary>已授權的精確簽到走同一 Core，Reply 只向本事件，並等待傳輸完成。</summary>
    public async ValueTask HandleAsync(WebhookEnvelope envelope, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var command = ReadCommand(envelope.Event, out var prayerBody);
        if (command == Command.None || command == Command.Prayer && prayer is null || envelope.ReplyToken is null ||
            !envelope.Event.TryGetProperty("source", out var source) || ReadString(source, "type") != "user" ||
            ReadString(source, "userId") is not { Length: 33 } subject || subject[0] != 'U' ||
            subject.Skip(1).Any(c => c is not (>= '0' and <= '9' or >= 'a' and <= 'f')))
            return;
        var member = await authority.ResolveAsync(envelope, subject, cancellationToken).ConfigureAwait(false);
        if (member is null || member.ContactId == Guid.Empty || member.Scope.OrganizationId == Guid.Empty || member.Scope.ChurchId == Guid.Empty)
            return;

        CheckInReply reply;
        if (command == Command.Prayer && prayer is not null && prayerBody is not null)
        {
            reply = CheckInReply.PrayerUseForm;
            if (FitsPrayerText(prayerBody))
            {
                // 原 Channel、LINE 主體及事件識別交資料擁有者，讓交易內重驗現行 F6 綁定。
                var origin = PrayerSubmissionOrigin.FromWebhook(member.Scope.OrganizationId, envelope.ChannelId,
                    subject, envelope.WebhookEventId);
                try
                {
                    await prayer.SubmitAsync(member.Scope, member.ContactId, origin, prayerBody, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (DailyPrayerDeniedException)
                {
                    // 已驗事件進入資料端前可能發生換綁，停止向原主體回覆。
                    return;
                }
                reply = CheckInReply.PrayerReceived;
            }
        }
        else if (command == Command.Prompt)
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

        CheckInVerseReply? verse = null;
        if (verses is not null && reply is (CheckInReply.Recorded or CheckInReply.AlreadyRecorded))
        {
            var operation = VerseReplyPersistenceProtocol.CreateOperationId(member.Scope.OrganizationId,
                envelope.ChannelId, envelope.WebhookEventId);
            verse = await verses.GetOrCreateAsync(member.Scope, envelope.ChannelId, member.ContactId, operation, cancellationToken)
                .ConfigureAwait(false);
        }

        await sender.SendAsync(envelope, member, reply, verse, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>僅接受完整合法的兩種輸入形狀與固定動作，不修剪、不猜聚會。</summary>
    private static Command ReadCommand(JsonElement value, out string? prayerBody)
    {
        prayerBody = null;
        var type = ReadString(value, "type");
        if (type == "message" && value.TryGetProperty("message", out var message) && ReadString(message, "type") == "text")
        {
            var text = ReadString(message, "text");
            const string prayerPrefix = "代禱：";
            if (text is not null && text.StartsWith(prayerPrefix, StringComparison.Ordinal))
            {
                prayerBody = text[prayerPrefix.Length..].Trim();
                return prayerBody.Length == 0 ? Command.None : Command.Prayer;
            }

            return text switch
            {
                "主日出席" => Command.Sunday,
                "小組出席" => Command.SmallGroup,
                _ => Command.None
            };
        }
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

    /// <summary>以 Unicode 文字元素判斷 500 字，另遵循 Core 的 UTF-16 大小上限。</summary>
    private static bool FitsPrayerText(string body)
    {
        if (body.Length > 2000)
            return false;
        var remaining = body.AsSpan();
        for (var count = 0; count < 500 && !remaining.IsEmpty; count++)
            remaining = remaining[StringInfo.GetNextTextElementLength(remaining)..];
        return remaining.IsEmpty;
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
        PrayerMeeting,
        /// <summary>有正文的固定代禱文字指令，不寫出席紀錄。</summary>
        Prayer
    }
}
