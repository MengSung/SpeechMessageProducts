/*
檔案整體說明
目的與定位：G3-1 提醒規劃純規則，接收已授權的正式行事曆事件與單一會友，計算可保存的提醒。
主要功能與流程：使用已核定的教會時鐘計算服事前一日 20:00、課程前兩小時及場地預約前一小時。
主日無預設提醒，其餘選用明確設定。紀念日回傳當地 08:00 的時間，原權威不必虛建行事曆事件。
每人每事件每 UTC 時點使用固定正式鍵，停課的立即時間走專用強制入口。
使用邊界與維護：授權來自伺服器重新核對的受眾及人員，不信任 caller 投影；正式派送前還須重驗。
純值只保存於該次計算及明確交易意圖，無憑證、Session、連線、共享可變資料或計時器。
雙目標測試覆蓋時區、偏好、權限及鍵；結果只表示候選，無任何儲存或傳輸副作用。
*/
#nullable enable
using System;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Rules;

namespace SpeechMessageProducts.GoodShepherd.Core.Calendar;

/// <summary>權威已重驗的單一受眾資訊，個人偏好和授權彼此獨立。</summary>
/// <param name="Scope">正式組織、教會、本人與 IANA。</param>
/// <param name="Authorized">來源即時核對正式事件受眾及身分的結果；送出前仍須續查。</param>
/// <param name="Enabled">一般提醒開關，不影響明文強制的停課通知。</param>
public readonly record struct ReminderRecipient(CalendarScope Scope, bool Authorized, bool Enabled);

/// <summary>可入列的一個提醒，正式主鍵由受權本人、原事件及 UTC 時點衍生。</summary>
/// <param name="Id">正式候選提醒的資料列主鍵。</param>
/// <param name="Scope">完整的組織、教會及本人邊界。</param>
/// <param name="EventId">資料庫正式事件主鍵。</param>
/// <param name="EventRowVersion">規劃所依據的正式事件列版本，送出前須核對現況。</param>
/// <param name="Type">固定且經核對的事件類別。</param>
/// <param name="Name">僅供原授權本人顯示的事件名稱，不能用作去重或錯誤日誌。</param>
/// <param name="DueAtUtc">原定提醒的精確 UTC 時點。</param>
public sealed record ReminderOccurrence(Guid Id, CalendarScope Scope, Guid EventId, long EventRowVersion,
    CalendarEventType Type, string Name, DateTimeOffset DueAtUtc)
{
    /// <summary>對應 new_reminderkey 的固定 ASCII 識別，正式寫入仍依資料庫唯一約束。</summary>
    public string ReminderKey => $"gs2-reminder-{Id:N}";

    /// <summary>停課或改期的提醒依法使用立即路徑，不套一般偏好。</summary>
    public bool IsMandatory => Type == CalendarEventType.CancellationNotice;

    /// <summary>以原主鍵重算隔離範圍與正式識別，拒絕未核對的名稱、時間和版次。</summary>
    internal void Validate()
    {
        Scope.Validate();
        if (EventId == Guid.Empty || EventRowVersion <= 0 || DueAtUtc == default || DueAtUtc.Offset != TimeSpan.Zero ||
            Type is < CalendarEventType.Sunday or > CalendarEventType.Personal ||
            string.IsNullOrWhiteSpace(Name) || Name.Length > 100 || Id != RecordId(Scope, EventId, DueAtUtc))
            throw new ArgumentException("提醒事件識別、範圍或時間無效。");
    }

    /// <summary>依固定完整組織、教會、本人、事件與時點取得原正式鍵，非授權證明。</summary>
    internal static Guid RecordId(CalendarScope scope, Guid eventId, DateTimeOffset dueAtUtc) =>
        DeterministicGuid.Create("Gs2.Calendar.Reminder.v1", scope.OrganizationId, scope.ChurchId,
            scope.ContactId, eventId, dueAtUtc.UtcDateTime);

    /// <summary>禁止一般日誌展開事件名稱或人員範圍。</summary>
    public override string ToString() => nameof(ReminderOccurrence);
}

/// <summary>純提醒規劃，不讀取來源、不更改偏好、不直接派送。</summary>
public static class ReminderPlanner
{
    /// <summary>計算一般提醒名單中的單一正式事件。未核准、停課、已取消、關閉或無預設時間時不產生候選。</summary>
    /// <param name="scheduledEvent">受權讀回的正式行事曆事件。</param>
    /// <param name="recipient">只由伺服器核對的當次收件者。</param>
    /// <param name="clock">呼叫端借用共用時鐘，以正確處理教會日界及 DST。</param>
    /// <param name="configuredDueAtUtc">可選權威個人設定；必須為 UTC，且不晚於事件起點。</param>
    /// <returns>已確認的單位提醒命令或沒有候選。</returns>
    public static ReminderOccurrence? Plan(CalendarEventSnapshot scheduledEvent, ReminderRecipient recipient,
        IChurchClock clock, DateTimeOffset? configuredDueAtUtc = null)
    {
#if NETFRAMEWORK
        if (clock is null) throw new ArgumentNullException(nameof(clock));
#else
        ArgumentNullException.ThrowIfNull(clock);
#endif
        if (!IsEligible(scheduledEvent, recipient) || !recipient.Enabled || scheduledEvent.IsMandatory)
            return null;

        var due = configuredDueAtUtc ?? scheduledEvent.Type switch
        {
            CalendarEventType.Service => EarlierServiceEvening(scheduledEvent, clock),
            CalendarEventType.Course => scheduledEvent.StartsAtUtc.AddHours(-2),
            CalendarEventType.Venue => scheduledEvent.StartsAtUtc.AddHours(-1),
            _ => (DateTimeOffset?)null
        };
        if (due is not { } instant) return null;
        if (instant > scheduledEvent.StartsAtUtc)
            throw new ArgumentException("一般提醒不可晚於原事件開始時間。", nameof(configuredDueAtUtc));
        return CreateOccurrence(scheduledEvent, recipient.Scope, instant);
    }

    /// <summary>以同教會的紀念日純日期計算當地 08:00，該日期沒有需要保存的新行事曆事件。</summary>
    public static DateTimeOffset GetAnniversaryDueAtUtc(CalendarScope scope, ChurchDate date, IChurchClock clock)
    {
#if NETFRAMEWORK
        if (clock is null) throw new ArgumentNullException(nameof(clock));
#else
        ArgumentNullException.ThrowIfNull(clock);
#endif
        scope.Validate();
        return ToUtc(clock, date.ToDateTime().AddHours(8), scope.IanaTimeZoneId);
    }

    /// <summary>重驗來源、教會時區及本人界線。共同事件的實際權限由上游解析，私有事件再核對正式本人。</summary>
    internal static bool IsEligible(CalendarEventSnapshot row, ReminderRecipient recipient)
    {
#if NETFRAMEWORK
        if (row is null) throw new ArgumentNullException(nameof(row));
#else
        ArgumentNullException.ThrowIfNull(row);
#endif
        recipient.Scope.Validate();
        if (row.Scope.OrganizationId != recipient.Scope.OrganizationId || row.Scope.ChurchId != recipient.Scope.ChurchId ||
            row.Scope.IanaTimeZoneId != recipient.Scope.IanaTimeZoneId ||
            row.RowVersion <= 0 || row.SourceVersion <= 0 || row.StartsAtUtc.Offset != TimeSpan.Zero ||
            row.EndsAtUtc.Offset != TimeSpan.Zero || row.EndsAtUtc <= row.StartsAtUtc ||
            string.IsNullOrWhiteSpace(row.Name) || row.Name.Length > 100 ||
            row.Status is not (CalendarEventStatus.Scheduled or CalendarEventStatus.Cancelled))
            throw new ArgumentException("提醒的權威事件資料與收件範圍不符。");

        var key = CalendarEventChange.GetEventKey(row.Scope, row.Source, row.Type, row.Audience, row.GroupId);
        if (!string.Equals(row.EventKey, key, StringComparison.Ordinal) ||
            row.Id != CalendarEventChange.GetEventId(row.Scope, key))
            throw new ArgumentException("提醒來源的正式事件識別無效。");

        return recipient.Authorized && row.Status == CalendarEventStatus.Scheduled &&
            (row.Audience != CalendarAudience.Self || row.Scope.ContactId == recipient.Scope.ContactId);
    }

    /// <summary>沿已驗正式事件與固定 UTC 瞬間組純值提醒，再核對整份候選。</summary>
    internal static ReminderOccurrence CreateOccurrence(CalendarEventSnapshot row, CalendarScope scope, DateTimeOffset dueAtUtc)
    {
        var occurrence = new ReminderOccurrence(ReminderOccurrence.RecordId(scope, row.Id, dueAtUtc), scope, row.Id,
            row.RowVersion, row.Type, row.Name, dueAtUtc);
        occurrence.Validate();
        return occurrence;
    }

    /// <summary>用教會實際事件日期算前一日 20:00，不能假設 UTC 或固定倒推幾小時。</summary>
    private static DateTimeOffset EarlierServiceEvening(CalendarEventSnapshot row, IChurchClock clock)
    {
        var local = clock.ToChurchTime(row.StartsAtUtc.UtcDateTime, row.Scope.IanaTimeZoneId);
        return ToUtc(clock, local.Date.AddDays(-1).AddHours(20), row.Scope.IanaTimeZoneId);
    }

    /// <summary>只認共用時鐘回傳的 UTC 結果，避免舊框架轉換時回落主機時區。</summary>
    private static DateTimeOffset ToUtc(IChurchClock clock, DateTime local, string timeZone)
    {
        var utc = clock.ToUtc(new LocalDateTimeOfChurch(local, timeZone));
        if (utc.Kind != DateTimeKind.Utc)
            throw new InvalidOperationException("教會時鐘未回傳 UTC。");
        return new DateTimeOffset(utc);
    }
}
