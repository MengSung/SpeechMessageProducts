/*
檔案整體說明
目的與定位：G2-1 主日與小組簽到的純核心流程，從伺服器時鐘產生週鍵，將一筆正式候選交原子寫入。
主要功能與流程：呼叫端交已驗教會、Contact 與聚會歸屬。使用既有 ChurchClock 以及穩定正規識別，
把同一組織、教會、Contact、聚會與週鍵星期日的重送交給同一資料庫鍵。
使用邊界與維護：本服務僅借用由 Host 擁有的時鐘及寫入器，無共享可變狀態、快取、佇列或背景任務。
呼叫端負責驗當下小組歸屬，寫入器負責交易、對帳及連線排空。取消、手續及錯誤由原呼叫端觀察。
*/
#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Rules;

namespace SpeechMessageProducts.GoodShepherd.Core.CheckIn;

/// <summary>依伺服器唯一的 UTC 時間，記錄同會友同聚會同週的一次出席。</summary>
public sealed class CheckInService
{
    private readonly IChurchClock clock;
    private readonly IAttendanceWriter writer;

    /// <summary>借用明確時鐘與原子寫入器，生命週期由呼叫方持有。</summary>
    public CheckInService(IChurchClock clock, IAttendanceWriter writer)
    {
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        this.writer = writer ?? throw new ArgumentNullException(nameof(writer));
    }

    /// <summary>從已驗範圍計算本週，不接收用戶提供的日期或操作鍵。返回首次是否成功記錄。</summary>
    public Task<bool> CheckInAsync(AttendanceScope scope, Guid contactId, Guid? groupId, AttendanceMeeting meeting,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        scope.Validate();
        if (contactId == Guid.Empty || groupId == Guid.Empty ||
            !(meeting is AttendanceMeeting.Sunday or AttendanceMeeting.PrayerMeeting && groupId is null ||
              meeting == AttendanceMeeting.SmallGroup && groupId.HasValue))
            throw new ArgumentException("出席會友或聚會歸屬無效。");
        var now = clock.UtcNow.ToUniversalTime();
        var week = LocalSunday(clock, now);
        var id = RecordId(scope, contactId, meeting, week);
        return writer.TryRecordAsync(new AttendanceRecord(id, scope, contactId, groupId, meeting, week, now),
            cancellationToken);
    }

    /// <summary>跨程序一致的正式事件鍵，選擇或轉移小組不能製造同週第二筆。</summary>
    internal static Guid RecordId(AttendanceScope scope, Guid contact, AttendanceMeeting meeting, DateTime week) =>
        DeterministicGuid.Create("Gs2.CheckIn.Record.v1", scope.OrganizationId, scope.ChurchId, contact, (int)meeting, week);

    /// <summary>依既有 Attendance 的台北週六換週規則，以所屬週日午夜標識該週。</summary>
    internal static DateTime LocalSunday(IChurchClock clock, DateTimeOffset now)
    {
        var date = clock.ToChurchTime(now.UtcDateTime, "Asia/Taipei").Date;
        return date.AddDays(1 - ((int)date.DayOfWeek + 1) % 7);
    }

    /// <summary>拒絕用本機或 UTC 日期冒充台北週日午夜。</summary>
    internal static void ValidateWeek(DateTime week)
    {
        if (week.Kind != DateTimeKind.Unspecified || week.TimeOfDay != TimeSpan.Zero || week.DayOfWeek != DayOfWeek.Sunday)
            throw new ArgumentException("出席週鍵必須是台北週鍵的星期日午夜。", nameof(week));
    }
}
