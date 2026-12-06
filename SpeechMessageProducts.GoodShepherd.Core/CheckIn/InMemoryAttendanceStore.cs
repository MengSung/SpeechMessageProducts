/*
檔案整體說明
目的與定位：G2-1 介面先行的離線假實作，供 G2-2、G2-3 在權威接線之前模擬有限出席清冊。
主要功能與流程：正式鍵在單一鎖內判斷及建立；讀取挑選已驗組織、教會、週及正式對象，回傳分離的唯讀快照。
容量到頂後拒絕。取消在鎖前及取得鎖後檢查，已提交的回應不被晚到取消覆蓋。
使用邊界與維護：只由單次測試或模擬 owner 持有，保存上限由建構式驗證並且不供部署註冊。
無租約、非同步 I/O、背景工作或憑證，持鎖時沒有外部回呼。正式儲存須由資料庫保障跨程序唯一。
*/
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.CheckIn;

/// <summary>有限生命週期的離線假實作，快照只含不可變純值，可供測試並行使用。</summary>
public sealed class InMemoryAttendanceStore : IAttendanceQuery, IAttendanceWriter
{
    private readonly int maximum;
    private readonly object gate = new();
    private readonly Dictionary<Guid, AttendanceRecord> records = new();

    /// <summary>每個測試 owner 提供 1 至 10,000 的容量，不允許無界成長。</summary>
    public InMemoryAttendanceStore(int maximum)
    {
        if (maximum is < 1 or > 10000)
            throw new ArgumentOutOfRangeException(nameof(maximum));
        this.maximum = maximum;
    }

    /// <summary>同一教會、會員、聚會及週首只允許一次，拒絕被外部換過的正式鍵。</summary>
    public Task<bool> TryRecordAsync(AttendanceRecord record, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
#if NET10_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(record);
#else
        if (record is null)
            throw new ArgumentNullException(nameof(record));
#endif
        record.Scope.Validate();
        CheckInService.ValidateWeek(record.LocalSunday);
        if (record.ContactId == Guid.Empty || record.GroupId == Guid.Empty ||
            !(record.Meeting is AttendanceMeeting.Sunday or AttendanceMeeting.PrayerMeeting && record.GroupId is null ||
              record.Meeting == AttendanceMeeting.SmallGroup && record.GroupId.HasValue) ||
            record.RecordedAtUtc.Offset != TimeSpan.Zero ||
            record.Id != CheckInService.RecordId(record.Scope, record.ContactId, record.Meeting, record.LocalSunday))
            throw new ArgumentException("出席正式候選不相符。", nameof(record));
        lock (gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (records.TryGetValue(record.Id, out var saved))
            {
                if (saved.Scope != record.Scope || saved.ContactId != record.ContactId ||
                    saved.Meeting != record.Meeting || saved.LocalSunday != record.LocalSunday)
                    throw new InvalidOperationException("出席識別與已保存資料衝突。");
                return Task.FromResult(false);
            }
            if (records.Count == maximum)
                throw new InvalidOperationException("測試出席清冊容量已滿。");
            records.Add(record.Id, record);
            return Task.FromResult(true);
        }
    }

    /// <summary>在受限測試清冊讀取單週與核定對象，回傳獨立快照，結果按正式主鍵排序。</summary>
    public Task<IReadOnlyList<AttendanceRecord>> ReadWeekAsync(AttendanceScope scope, DateTime localSunday,
        Guid? contactId, Guid? groupId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        scope.Validate();
        CheckInService.ValidateWeek(localSunday);
        if (contactId == Guid.Empty || groupId == Guid.Empty)
            throw new ArgumentException("出席查詢對象缺正式識別。");
        lock (gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var snapshot = records.Values.Where(row => row.Scope == scope && row.LocalSunday == localSunday &&
                (!contactId.HasValue || row.ContactId == contactId) && (!groupId.HasValue || row.GroupId == groupId))
                .OrderBy(row => row.Id).ToArray();
            return Task.FromResult<IReadOnlyList<AttendanceRecord>>(Array.AsReadOnly(snapshot));
        }
    }
}
