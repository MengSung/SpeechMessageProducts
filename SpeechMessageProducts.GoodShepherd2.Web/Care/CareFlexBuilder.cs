/*
檔案整體說明
目的與定位：G2-3 同工的固定關懷任務提示，供正式 F4/F5 介接取得單一收件候選。
主要功能與流程：用原投遞事件重讀任務、在目前教會小組受權且仍在當前層級的指派人，以及該 Channel 的
有效 LIFF app。正式範圍、原投遞與讀回內容一致才產生持有單一正式收件人的 Flex 候選；本文及網址不帶
任務對象、理由、組織資料或查詢參數。
使用邊界與維護：只有權威資料持有人可重驗目前的授權與 Channel；F5 送出前還須沿同範圍再查收件歸屬，
並沿原事件鍵防重。本檔不送出、保存或快取任何卡片、身分、憑證與 HTTP 資源；await 等到當次權威操作完成，
取消與原故障交宿主。離線測試注入跨範圍、本人、舊指派與關閉任務，驗證無卡片及固定文字路徑。
*/
using Line.Messaging;
using SpeechMessageProducts.GoodShepherd.Core.CareTasks;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;

namespace SpeechMessageProducts.GoodShepherd2.Web.Care;

/// <summary>當次資料擁有者重讀投遞、正式任務、當前授權、同教會 Channel 及 LIFF app 的權威入口。</summary>
internal interface ICareNotificationAuthority
{
    /// <summary>核對正式事件、資料範圍及配發。失效、角色不符或無法確認回空，真正來源故障保留原例外。</summary>
    ValueTask<CareNotificationAssignment?> ReadCurrentAsync(CareDeliveryIntent intent, CancellationToken ct);
}

/// <summary>已核對的來源、當前受權及 LIFF 連結資訊，只供本次候選建立。</summary>
/// <param name="Task">權威讀回的同一未結案任務。</param>
/// <param name="Recipient">正式仍受指派並在當前層級、組織、教會和小組有權限的同工。</param>
/// <param name="LiffId">以當前教會及其 Channel 解析的伺服器 LIFF app ID。</param>
internal readonly record struct CareNotificationAssignment(CareTaskSnapshot Task, CareWorker Recipient, string LiffId);

/// <summary>帶權威正式接收範圍的單一 Flex，派送端只能使用本接收者及原事件對帳。</summary>
/// <param name="Scope">F5 查同一組織與教會配發用的權威範圍。</param>
/// <param name="RecipientContactId">唯一正式收件者，沒有可替換的備援會友或廣播名單。</param>
/// <param name="EventId">原交易保留的正式事件識別，重送必須沿用。</param>
/// <param name="Message">只在本次交付存活的固定無個資卡片。</param>
internal sealed record CareFlexNotice(AttendanceScope Scope, Guid RecipientContactId, Guid EventId, FlexMessage Message);

/// <summary>只從重驗有效的投遞建立一次關懷提示，不擁有 LINE 客戶端或發送責任。</summary>
internal static class CareFlexBuilder
{
    /// <summary>權威續查相符才產生卡片，移轉授權及已結案的舊通知不得重新轉送。</summary>
    internal static async ValueTask<CareFlexNotice?> BuildAsync(CareDeliveryIntent intent, ICareNotificationAuthority authority,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(authority);
        ct.ThrowIfCancellationRequested();
        if (intent.Id == Guid.Empty || intent.TaskId == Guid.Empty ||
            intent.Level is < CareEscalationLevel.Group or > CareEscalationLevel.Pastor)
            return null;

        var assignment = await authority.ReadCurrentAsync(intent, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (assignment is not { } current || current.Recipient != intent.Recipient || !MatchesTask(intent, current.Task) ||
            current.LiffId is not { Length: >= 3 and <= 128 } liffId ||
            liffId.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_')))
            return null;

        const string text = "您有待處理的關懷任務";
        var body = new BoxComponent(BoxLayout.Vertical);
        body.Contents.Add(new TextComponent(text) { Wrap = true });
        var footer = new BoxComponent(BoxLayout.Vertical);
        footer.Contents.Add(new ButtonComponent(
            new UriTemplateAction("開啟關懷任務", $"https://liff.line.me/{liffId}/care")));
        var message = new FlexMessage(text)
        {
            Contents = new BubbleContainer { Body = body, Footer = footer }
        };
        return new CareFlexNotice(current.Recipient.Scope, current.Recipient.ContactId, intent.Id, message);
    }

    /// <summary>核對原投遞及現行資料列的正式身份及狀態，接收者永遠不可是被關懷的對象。</summary>
    private static bool MatchesTask(CareDeliveryIntent intent, CareTaskSnapshot task)
    {
        var recipient = intent.Recipient;
        var role = intent.Level switch
        {
            CareEscalationLevel.Group => CareWorkerRole.GroupLeader,
            CareEscalationLevel.Area => CareWorkerRole.AreaLeader,
            _ => CareWorkerRole.Pastor
        };
        return recipient.Scope.OrganizationId != Guid.Empty && recipient.Scope.ChurchId != Guid.Empty &&
            recipient.GroupId != Guid.Empty && recipient.ContactId != Guid.Empty && recipient.Role == role &&
            task.Id == intent.TaskId && task.Version > 0 &&
            task.Key.Scope == recipient.Scope && task.Key.ContactId != Guid.Empty &&
            task.Key.ContactId != recipient.ContactId && task.GroupId == recipient.GroupId &&
            task.AssigneeContactId == recipient.ContactId && task.Level == intent.Level &&
            task.Status is CareTaskStatus.Pending or CareTaskStatus.InProgress or CareTaskStatus.Escalated &&
            task.Id == task.Key.GetTaskId();
    }
}
