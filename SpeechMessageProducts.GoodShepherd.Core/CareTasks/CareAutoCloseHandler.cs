/*
檔案整體說明
目的與定位：G2-3 後續正式出席的單筆自動結案規則。由 F4 或已授權出席介接提供正式出席及會期，
再針對同人未結案任務要求權威層條件寫入。
主要功能與流程：驗核人員、組織、教會、小組與 G2-1 台北週鍵。實際會期須晚於任務開立，
補登寫入時間不作既往會期的回訪證據。權威交易重讀正式出席及列版本後才轉自動結案。
使用邊界與維護：任務與出席純值只存在本次操作與交易，借用 Host 時鐘與交易，不擁有 SDK、queue、
快取、背景工作或需排空資源。來源故障與取消保留給 Host，重播不覆寫終態，不排入通知或自由文字。
雙目標離線測試以固定 UTC 驗證回訪、補登及租戶隔離；出席來源授權與正式寫回由接點驗證。
*/
#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;

namespace SpeechMessageProducts.GoodShepherd.Core.CareTasks;

/// <summary>權威出席介接層核對的正式出席列及實際參加時間，兩者均須在同次條件寫入查證。</summary>
/// <param name="Record">G2-1 正式出席紀錄；RecordedAtUtc 可能是較晚補登時間。</param>
/// <param name="OccurredAtUtc">權威聚會實際參加瞬間，用於判斷是否為開立後回訪。</param>
public readonly record struct CareConfirmedAttendance(AttendanceRecord Record, DateTimeOffset OccurredAtUtc);

/// <summary>單筆自動結案的權威寫入指令，不提交日誌描述、人工結果碼或投遞意圖。</summary>
/// <param name="Expected">未結案任務快照，其中正式範圍及版本須在交易內重驗。</param>
/// <param name="Attendance">須重讀核對的正式出席與實際參加時間。</param>
public readonly record struct CareAutoCloseWrite(CareTaskSnapshot Expected, CareConfirmedAttendance Attendance);

/// <summary>把同人同範圍的新出席轉成條件自動結案，真正持久化交同一權威交易接點。</summary>
/// <param name="clock">由 Host 持有的台北換週及 UTC 時間來源。</param>
/// <param name="transactions">由 Host 持有並等待排空的權威交易。</param>
public sealed class CareAutoCloseHandler(IChurchClock clock, ICareTaskTransactions transactions)
{
    private readonly IChurchClock clock = clock ?? throw new ArgumentNullException(nameof(clock));
    private readonly ICareTaskTransactions transactions = transactions ?? throw new ArgumentNullException(nameof(transactions));

    /// <summary>接受開立後才實際發生、且已得到正式確認的同人出席。成功轉移時不產生通知。</summary>
    public Task<CareMutationResult> TryCloseAsync(CareTaskSnapshot task, CareConfirmedAttendance evidence,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        task.Validate();
        var record = evidence.Record;
        var occurred = evidence.OccurredAtUtc;
        if (record is null || record.Id == Guid.Empty || record.Scope != task.Key.Scope ||
            record.ContactId != task.Key.ContactId || occurred == default ||
            !(record.Meeting is AttendanceMeeting.Sunday or AttendanceMeeting.PrayerMeeting && record.GroupId is null ||
              record.Meeting == AttendanceMeeting.SmallGroup && record.GroupId == task.GroupId) ||
            occurred > record.RecordedAtUtc || record.RecordedAtUtc > clock.UtcNow)
            throw new ArgumentException("關懷結案的正式出席與任務範圍或時序不符。", nameof(evidence));

        CheckInService.ValidateWeek(record.LocalSunday);
        if (CheckInService.LocalSunday(clock, occurred) != record.LocalSunday)
            throw new ArgumentException("關懷結案的實際出席與正式週鍵不符。", nameof(evidence));
        if (!task.IsOpen || record.LocalSunday < task.Key.TriggerWeek || occurred <= task.OpenedAtUtc)
            return Task.FromResult(CareMutationResult.NoChange);

        return transactions.AutoCloseAsync(new CareAutoCloseWrite(task, evidence), cancellationToken);
    }
}
