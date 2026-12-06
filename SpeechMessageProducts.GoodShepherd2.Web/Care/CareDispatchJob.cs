/*
檔案整體說明
目的與定位：以 F4 的單教會工作執行 G2-3 已保留同工通知，將固定關懷卡片交既有 F5 唯一發送入口。
主要功能與流程：本文僅接受原投遞事件 GUID，從權威來源重讀原 CareDeliveryIntent 與原 Channel／LIFF，
之後重驗未結案任務、當前層級同組受指派者及該 Channel 唯一有效的正式 Contact 到 LINE 綁定。只送一張固定
無個資提示，F5 使用原事件及原 Channel，切換 Channel 或綁定失效時無第二路送訊，未知交原紀錄及 F4 告警。
使用邊界與維護：權威來源及 F5 各自擁有租約、憑證與取消／逾時，必須等所有依賴完成才關閉本工作。
本檔只暫存當次已驗純值，沒有快取、訊息佇列、新計時器、LINE client 或跨教會狀態，診斷不展開使用者或訊息。
已知平台接受後不因後到取消拋失回執，真正錯誤向上保留。離線替身驗證零跨受眾、固定鍵、未知及取消，不代表實機送達。
*/
using System.Text.Json;
using LineMessagingProcessor.Core.Gateway;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.CareTasks;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;

namespace SpeechMessageProducts.GoodShepherd2.Web.Care;

/// <summary>由單次 F4 scope 借用的派送權威，先重讀原保留事件，再確認仍受指派者及唯一有效 Channel 綁定。</summary>
internal interface ICareDispatchAuthority
{
    /// <summary>重讀已保留且未更改的事件、原 Channel 與 LIFF。正式查無或拒絕回空，資料未能確認時交原始例外。</summary>
    ValueTask<CareDispatchReservation?> ReadReservedAsync(AttendanceScope scope, Guid eventId, CancellationToken ct);

    /// <summary>
    /// 重驗同一事件、未結案、目前小組與層級指派、現在仍使用原 Channel 及 LIFF，並只解析唯一有效的正式 Contact 綁定。
    /// 查無或已失效回空；不能將移轉後的 Channel、同 LINE 對應多個 Contact 或待確認的權限當成可派送。
    /// </summary>
    ValueTask<CareDispatchBinding?> ResolveCurrentAsync(CareDispatchReservation reservation, CancellationToken ct);
}

/// <summary>與核定投遞事件持久關聯的原路徑，不能在重跑時改用現行配發覆寫，以免 F5 換批次鍵。</summary>
/// <param name="Scope">原保留事件的正式組織與教會。</param>
/// <param name="Intent">任務交易原子保留的唯一投遞事件及其初始接收候選。</param>
/// <param name="ChannelKey">跟原事件一同保存的正式 Messaging Channel 鍵。</param>
/// <param name="LiffId">跟原事件一同保存的 LIFF app，用於拒絕憑證或路徑配發不一致。</param>
internal readonly record struct CareDispatchReservation(AttendanceScope Scope, CareDeliveryIntent Intent, string ChannelKey, string LiffId);

/// <summary>單次權威續查的現行收件資料，只借入到本次 F5 完成，不能存放於背景工作 payload。</summary>
/// <param name="Scope">重讀已驗的正式組織與教會。</param>
/// <param name="EventId">同次重讀的正式原事件。</param>
/// <param name="ContactId">唯一目前有效綁定的正式收件者。</param>
/// <param name="ChannelKey">目前仍授權運作且等於原保留值的 Channel。</param>
/// <param name="LineUserId">該 LINE Channel 中此正式 Contact 的唯一有效綁定。</param>
/// <param name="Assignment">同次讀回的當前任務、層級、指派人和 LIFF。</param>
internal readonly record struct CareDispatchBinding(AttendanceScope Scope, Guid EventId, Guid ContactId, string ChannelKey,
    string LineUserId, CareNotificationAssignment Assignment)
{
    /// <summary>禁止診斷意外展開 LINE 帳號、教會或收件者識別。</summary>
    public override string ToString() => nameof(CareDispatchBinding);
}

/// <summary>通知發送尚未取得可確認的 F5 結果，僅能沿原保留事件查回，不包含收件者或診斷本文。</summary>
internal sealed class CareDispatchReconciliationRequiredException()
    : InvalidOperationException("關懷任務提示的原發送事件需要對帳。");

/// <summary>正式事件派送接點。借用 Host 現有 F4 與 F5，由權威驗證及平台接收回執決定結果。</summary>
/// <param name="organizationId">Host 已驗證的固定組織。</param>
/// <param name="authority">Host 持有的既有事件與當前收件權威。</param>
/// <param name="gateway">Host 唯一的 F5 閘道，不在本類別重建或處置。</param>
internal sealed class CareDispatchJob(Guid organizationId, ICareDispatchAuthority authority, ILinePushGateway gateway) : IScheduledJobHandler
{
    /// <summary>供組合根與工作登記的固定 handler 名稱。</summary>
    internal const string HandlerName = "care-dispatch";
    private const int MaximumPayloadLength = 128;
    private readonly ICareDispatchAuthority authority = authority ?? throw new ArgumentNullException(nameof(authority));
    private readonly ILinePushGateway gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));

    /// <summary>F4 路由原事件用的固定名稱。</summary>
    public string Name => HandlerName;

    /// <summary>重驗原保留事件及同一份現行任務／綁定；沒有有效唯一收件者時不呼叫發送閘道。</summary>
    public async Task ExecuteAsync(JobScope scope, string payloadJson, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (scope is null || scope.Product != GoodShepherd2Product.Name || organizationId == Guid.Empty ||
            scope.OrganizationId != organizationId || scope.TenantId is not { } churchId || churchId == Guid.Empty)
            throw new InvalidOperationException("關懷派送的產品、部署或教會範圍無效。");

        var eventId = ReadEventId(payloadJson);
        var expectedScope = new AttendanceScope(organizationId, churchId);
        var reserved = await authority.ReadReservedAsync(expectedScope, eventId, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (reserved is not { } original)
            return;
        if (original.Scope != expectedScope || original.Intent.Id != eventId || original.Intent.TaskId == Guid.Empty ||
            original.Intent.Recipient.Scope != expectedScope || original.Intent.Recipient.ContactId == Guid.Empty ||
            original.ChannelKey is not { Length: >= 1 and <= 20 } channel ||
            channel.AsSpan().IndexOfAnyExceptInRange('0', '9') >= 0 ||
            original.LiffId is not { Length: >= 3 and <= 128 })
            throw new InvalidOperationException("關懷派送的原保留事件或配發無效。");

        var binding = await authority.ResolveCurrentAsync(original, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (binding is not { } current)
            return;
        if (current.Scope != expectedScope || current.EventId != eventId ||
            current.ContactId != original.Intent.Recipient.ContactId ||
            !string.Equals(channel, current.ChannelKey, StringComparison.Ordinal) ||
            !string.Equals(original.LiffId, current.Assignment.LiffId, StringComparison.Ordinal) ||
            current.LineUserId is not { Length: 33 } lineUserId || lineUserId[0] != 'U' ||
            lineUserId.Skip(1).Any(static c => !char.IsAsciiHexDigitLower(c)))
            throw new InvalidOperationException("關懷派送的現行收件綁定與原事件不相符。");

        // 使用剛才權威已完整續查的快照組版；不在比對任務後再用另一份名單重新選擇收件者。
        var notice = await CareFlexBuilder.BuildAsync(original.Intent, new CurrentAssignment(current.Assignment), ct).ConfigureAwait(false);
        if (notice is null)
            return;
        if (notice.Scope != expectedScope || notice.EventId != eventId || notice.RecipientContactId != current.ContactId)
            throw new InvalidOperationException("關懷派送的固定卡片已不在原授權範圍。");

        var pushScope = new PushScope(GoodShepherd2Product.Name, channel, churchId, "", null);
        ct.ThrowIfCancellationRequested();
        var result = await gateway.SendAsync(pushScope, [lineUserId], [notice.Message], MessageCategory.Transactional,
            $"care-dispatch:{eventId:N}", ct).ConfigureAwait(false);
        AcceptGatewayResult(result);
    }

    /// <summary>只承認原 F5 閘道對單筆出具的完整接受回執，保持最新拒絕及未知狀態不導向後備發送。</summary>
    private static void AcceptGatewayResult(LinePushGatewayResult result)
    {
        if (result is not null && !result.RequiresReconciliation)
        {
            if (result.AcceptedRecipientCount == 0 && result.RejectedReason is PushRejectedReason.ForeignScope or
                PushRejectedReason.ForeignRecipient or PushRejectedReason.NonTestTenant)
                return;
            if (result.RejectedReason == PushRejectedReason.None && result.Batches is
                [{ RecordId: var recordId, RecipientCount: 1 } batch] && recordId != Guid.Empty)
            {
                if (result.AcceptedRecipientCount == 1 && batch.Outcome == SendRecordOutcome.Accepted)
                    return;
                if (result.AcceptedRecipientCount == 0 && batch.Outcome == SendRecordOutcome.Failed)
                    throw new InvalidOperationException("關懷任務提示未獲平台接受。");
            }
        }

        throw new CareDispatchReconciliationRequiredException();
    }

    /// <summary>限制本文只帶正式事件 GUID；無法解析的排程資料統一交 F4，錯誤訊息不帶本文。</summary>
    private static Guid ReadEventId(string payloadJson)
    {
        if (payloadJson is not { Length: > 0 and <= MaximumPayloadLength })
            throw new InvalidOperationException("關懷派送的原事件格式無效。");

        try
        {
            using var document = JsonDocument.Parse(payloadJson, new JsonDocumentOptions { MaxDepth = 2 });
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                var properties = document.RootElement.EnumerateObject();
                if (properties.MoveNext())
                {
                    var property = properties.Current;
                    if (property.NameEquals("eventId") && property.Value.ValueKind == JsonValueKind.String &&
                        property.Value.GetString() is { Length: 36 } value && Guid.TryParseExact(value, "D", out var id) &&
                        id != Guid.Empty && !properties.MoveNext())
                        return id;
                }
            }
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException("關懷派送的原事件格式無效。", exception);
        }

        throw new InvalidOperationException("關懷派送的原事件格式無效。");
    }

    /// <summary>借入同一份剛完成查證的任務與配發，沿用既有 builder 的收件與卡片規則，不持有連線或 LINE 帳號。</summary>
    private sealed class CurrentAssignment(CareNotificationAssignment assignment) : ICareNotificationAuthority
    {
        /// <summary>回交同一當次權威快照，組版前仍拒絕呼叫端已取消或缺少原事件的狀況。</summary>
        public ValueTask<CareNotificationAssignment?> ReadCurrentAsync(CareDeliveryIntent intent, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return ValueTask.FromResult<CareNotificationAssignment?>(intent.TaskId == assignment.Task.Id ? assignment : null);
        }
    }
}
