/*
檔案整體說明
目的與定位：G3-1 的正式課程停課／改期事件一經提交，即可交付權威派送接點向符合受眾的本人通知。
主要功能與流程：接受同一個已提交的正式停課事件及原 UTC 時間，重新核對受眾、教會、主鍵和資料列。
原個人提醒偏好不阻擋強制通知，一個事件每個人仍沿用原派送事件保留及 F5 對帳，不進十五分鐘等待。
使用邊界與維護：活動尚未提交、非課程來源、排定時間未到、跨教會及未確認受眾不能接續派送。
本類借用 Host 時鐘及已注入的協調器，純值只留在當次工作，取消直接交上游與派送，沒有連線、
訂閱、計時器、共享身分或獨立佇列。雙目標離線測試檢查立即、不可關閉及單人對帳語意。
*/
#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Localization;

namespace SpeechMessageProducts.GoodShepherd.Core.Calendar;

/// <summary>課程停課與改期立即通知入口，仍受正式事件、當下受眾與完整本人範圍限制。</summary>
/// <param name="clock">Host 借出的共用 UTC 時鐘。</param>
/// <param name="dispatch">同一 Host 的原批次保留與派送協調器。</param>
public sealed class CancellationNotice(IChurchClock clock, ReminderDispatchJob dispatch)
{
    private readonly IChurchClock clock = clock ?? throw new ArgumentNullException(nameof(clock));
    private readonly ReminderDispatchJob dispatch = dispatch ?? throw new ArgumentNullException(nameof(dispatch));

    /// <summary>立即提交已確認停課／改期的時點；同一份正式通知即使偏好關閉仍使用保留批次及原事件。</summary>
    public Task<ReminderDispatchOutcome> DispatchAsync(CalendarEventSnapshot row, ReminderRecipient recipient,
        DateTimeOffset committedAtUtc, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
#if NETFRAMEWORK
        if (row is null) throw new ArgumentNullException(nameof(row));
#else
        ArgumentNullException.ThrowIfNull(row);
#endif
        if (!row.IsMandatory || row.Source.Kind != CalendarSourceKind.CourseSession || committedAtUtc == default ||
            committedAtUtc.Offset != TimeSpan.Zero || committedAtUtc > clock.UtcNow)
            throw new ArgumentException("立即停課通知須由已提交的權威課程事件與原 UTC 時刻觸發。");

        if (!ReminderPlanner.IsEligible(row, recipient))
            return Task.FromResult(ReminderDispatchOutcome.NoWork);

        // 個人偏好適用一般提醒；這個固定停課用途仍由正式受眾來源及派送前的權威授權管制。
        return dispatch.DispatchImmediateAsync(ReminderPlanner.CreateOccurrence(row, recipient.Scope, committedAtUtc), ct);
    }
}
