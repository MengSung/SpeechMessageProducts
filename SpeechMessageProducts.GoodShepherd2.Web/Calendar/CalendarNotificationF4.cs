/*
檔案整體說明
目的與定位：G3-1 的 F4 一次性工作，從正規原事件續辦個人提醒窗口或課程停課通知。
主要功能與流程：排程以教會和原工作 GUID 分鍵，只保存原工作識別。執行時從當前權威來源讀回教會、
本人、原時段及原事件，再交 ReminderDispatchJob 或 CancellationNotice。結果未知交 F4 延後，
下一次仍按原鍵查回，不在工作本文保存內容、受眾或 F5 傳輸資料。
使用邊界與維護：只允許固定 goodshepherd20 及 F4 租戶；權威、派送及時鐘由每次工作 scope 借用。
本檔沒有 SDK 連線、再排送佇列、計時器或跨工作快取，等待來源及協調器完成才退出。
各來源必須區分權威查無與暫時無法確認。離線組合才能證明註冊與原鍵；D365 與 LINE 另行實機驗證。
*/
using System.Text.Json;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Calendar;

namespace SpeechMessageProducts.GoodShepherd2.Web.Calendar;

/// <summary>派送入口的原工作查回；必須重驗當前測試租戶、本人、來源及受眾，只有權威確認無工作才回空。</summary>
internal interface ICalendarNotificationWorkSource
{
    /// <summary>依固定教會及原 F4 工作 ID 查回同一個人時段。查詢取消或結果不明應交回呼叫端。</summary>
    ValueTask<CalendarReminderWork?> ReadReminderAsync(JobScope scope, Guid workId, CancellationToken ct);

    /// <summary>依原工作 ID 讀已提交停課事件及原通知對象，查詢故障不可當成查無。</summary>
    ValueTask<CalendarCancellationWork?> ReadCancellationAsync(JobScope scope, Guid workId, CancellationToken ct);
}

/// <summary>單次 F4 借用的原工作、已驗本人範圍與十五分鐘 UTC 右端點。</summary>
internal readonly record struct CalendarReminderWork(Guid Id, CalendarScope Recipient, DateTimeOffset ThroughUtc);

/// <summary>單次 F4 借用的原停課作業、原事件及已驗收件者，傳輸仍由 Core 保留批次及 F5 重驗。</summary>
internal readonly record struct CalendarCancellationWork(Guid Id, CalendarEventSnapshot Event, ReminderRecipient Recipient,
    DateTimeOffset CommittedAtUtc);

/// <summary>登記已耐久保留的日曆原工作，工作鍵不受重跑時間或 Channel 改派影響。</summary>
internal sealed class CalendarNotificationSchedule(IJobScheduler scheduler)
{
    /// <summary>個人提醒的時段由權威工作保存。每次只登記原工作，完成後歸還呼叫端借入的 scope。</summary>
    internal Task ScheduleReminderAsync(JobScope scope, Guid workId, DateTimeOffset runAtUtc, CancellationToken ct) =>
        ScheduleAsync(CalendarNotificationKind.Reminder, scope, workId, runAtUtc, ct);

    /// <summary>已提交停課使用原事件的耐久工作，不與十五分鐘時段合併。</summary>
    internal Task ScheduleCancellationAsync(JobScope scope, Guid workId, DateTimeOffset runAtUtc, CancellationToken ct) =>
        ScheduleAsync(CalendarNotificationKind.Cancellation, scope, workId, runAtUtc, ct);

    /// <summary>同一教會、用途與工作 ID 使用相同 F4 鍵，本文只帶服務端原 GUID。</summary>
    private Task ScheduleAsync(CalendarNotificationKind kind, JobScope scope, Guid workId,
        DateTimeOffset runAtUtc, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var church = CalendarNotificationJob.RequireChurch(scope);
        if (workId == Guid.Empty || runAtUtc == default || runAtUtc.Offset != TimeSpan.Zero)
            throw new ArgumentException("日曆通知缺原工作 ID 或 UTC 排程時間。");
        var key = new JobKey(scope.Product, CalendarNotificationJob.HandlerName(kind), $"{church:N}.{workId:N}");
        return scheduler.ScheduleAsync(key, runAtUtc, scope, JsonSerializer.Serialize(workId), ct);
    }
}

/// <summary>區分一般提醒與不等下一個窗口的停課通知。</summary>
internal enum CalendarNotificationKind
{
    /// <summary>原本的個人提醒時段。</summary>
    Reminder,
    /// <summary>原課程停課／改期事件。</summary>
    Cancellation
}

/// <summary>兩個固定 F4 handler 各自處理原事件，借用 scope 服務，直到協調器返回才釋放。</summary>
internal sealed class CalendarNotificationJob(CalendarNotificationKind kind, ICalendarNotificationWorkSource source,
    ReminderDispatchJob reminders, CancellationNotice cancellations) : IScheduledJobHandler
{
    /// <summary>固定工作名稱，與排程保存的 key 一致。</summary>
    public string Name => HandlerName(kind);

    /// <summary>依核定範圍讀回，同一工作與收件範圍完全相符後才交 Core；未知依原工作對帳。</summary>
    public async Task ExecuteAsync(JobScope scope, string payloadJson, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var church = RequireChurch(scope);
        if (payloadJson is not { Length: 38 } || payloadJson[0] != '"' || payloadJson[^1] != '"' ||
            !Guid.TryParseExact(payloadJson.AsSpan(1, 36), "D", out var workId) || workId == Guid.Empty ||
            !string.Equals(payloadJson, JsonSerializer.Serialize(workId), StringComparison.Ordinal))
            throw new InvalidOperationException("日曆通知的原 F4 工作識別無效。");

        ReminderDispatchOutcome outcome;
        if (kind == CalendarNotificationKind.Reminder)
        {
            var result = await source.ReadReminderAsync(scope, workId, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (result is not { } reminder)
                return;
            RequireOriginal(scope.OrganizationId, church, workId, reminder.Id, reminder.Recipient);
            outcome = await reminders.DispatchSlotAsync(reminder.Recipient, reminder.ThroughUtc, ct).ConfigureAwait(false);
        }
        else
        {
            var result = await source.ReadCancellationAsync(scope, workId, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (result is not { } cancellation)
                return;
            RequireOriginal(scope.OrganizationId, church, workId, cancellation.Id, cancellation.Recipient.Scope);
            if (cancellation.Event is not { } row ||
                row.Scope.OrganizationId != scope.OrganizationId || row.Scope.ChurchId != church)
                throw new InvalidOperationException("停課來源與同教會原工作不符。");
            outcome = await cancellations.DispatchAsync(row, cancellation.Recipient, cancellation.CommittedAtUtc, ct)
                .ConfigureAwait(false);
        }

        if (outcome == ReminderDispatchOutcome.ReconciliationRequired)
            throw new InvalidOperationException("日曆通知需沿原 F4 工作與 F5 批次繼續對帳。");
    }

    /// <summary>只有產品固定測試組織及具名教會工作可向權威讀取。</summary>
    internal static Guid RequireChurch(JobScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (scope.Product != GoodShepherd2Product.Name || scope.OrganizationId != D365CalendarAuthority.GoodsShepherd20Organization ||
            scope.TenantId is not { } church || church == Guid.Empty)
            throw new InvalidOperationException("日曆通知超出固定測試組織或教會。");
        return church;
    }

    /// <summary>回傳既有 F4 路由用的固定名稱，不允許工作本文指定處理器。</summary>
    internal static string HandlerName(CalendarNotificationKind kind) => kind switch
    {
        CalendarNotificationKind.Reminder => "calendar-reminder",
        CalendarNotificationKind.Cancellation => "calendar-cancellation",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    /// <summary>權威回覆不得將原工作轉到不同組織、教會或空白本人。</summary>
    private static void RequireOriginal(Guid organization, Guid church, Guid expected, Guid actual, CalendarScope recipient)
    {
        if (expected != actual || recipient.OrganizationId != organization ||
            recipient.ChurchId != church || recipient.ContactId == Guid.Empty)
            throw new InvalidOperationException("日曆通知讀回與原工作及受眾範圍不符。");
    }
}
