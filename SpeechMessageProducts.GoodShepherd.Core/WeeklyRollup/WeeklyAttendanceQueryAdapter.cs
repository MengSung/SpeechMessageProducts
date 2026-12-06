/*
檔案整體說明
目的與定位：把 G2-1 權威出席投影交給 G2-2 週報，將出席當下的正式 List 查閱映射成牧養節點。
主要功能與流程：呼叫端提供已授權的組織、教會、週次及可選節點。先取得同一歷史週的完整有界對照，
再查原出席。每筆原資料須核對週期、聚會、正式身分和 List。驗完整份候選後才回傳小組純值。
使用邊界與維護：只借用兩個由 Host 擁有的當次資料來源，不保存會友或對照，不連接 SDK、SQL、LINE，
不建立快取、計時器或背景工作。資料來源負責自己的連線、非同步排空及歷史證據。取消與故障不替代成空結果。
*/
#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;

namespace SpeechMessageProducts.GoodShepherd.Core.WeeklyRollup;

/// <summary>取得出席當時的 List 對照，只接受已授權組織、教會及歷史週。</summary>
public interface IWeeklyAttendanceListMappingSource
{
    /// <summary>
    /// 回傳當週完整而有界的 List 對照，或選定節點的唯一對照。來源需核對當週正式關聯、兩端教會及完整性。
    /// 查無對照、歧義或來源不完整時不得使用目前小組；取消與來源例外保留，所有 I/O 先結束並歸還。
    /// </summary>
    Task<WeeklyAttendanceListMappingSnapshot> ReadAsync(WeeklyPeriod period, Guid? nodeId, CancellationToken cancellationToken);
}

/// <summary>歷史週正式 List 關聯的分離純值，無會友或現時小組指派。</summary>
/// <param name="Period">核對此關聯的正式組織、教會與週次。</param>
/// <param name="ListId">該週出席資料列實際查閱的 List 主鍵。</param>
/// <param name="NodeId">該歷史關聯所指向的正式牧養小組節點主鍵。</param>
public sealed record WeeklyAttendanceListMapping(WeeklyPeriod Period, Guid ListId, Guid NodeId);

/// <summary>權威來源的完整唯讀回執，逐列範圍仍由轉接器驗證。</summary>
/// <param name="Period">來源實際使用的組織、教會與週次。</param>
/// <param name="SelectedNodeId">實際篩選的正式牧養節點。查全週時為空值。</param>
/// <param name="Rows">來源擁有的分離不可變對照，最多該週報可處理的正式小組數。</param>
public sealed record WeeklyAttendanceListMappingSnapshot(WeeklyPeriod Period, Guid? SelectedNodeId,
    IReadOnlyList<WeeklyAttendanceListMapping> Rows);

/// <summary>在短期作業內轉換已驗的歷史小組出席。</summary>
/// <param name="attendance">借入原週出席讀端，按原 List 識別限縮單組。</param>
/// <param name="mappings">借入已核對歷史 List 與節點歸屬的讀端。</param>
public sealed class WeeklyAttendanceQueryAdapter(IAttendanceQuery attendance, IWeeklyAttendanceListMappingSource mappings)
    : IWeeklyAttendanceQuery
{
    private readonly IAttendanceQuery attendance = attendance ?? throw new ArgumentNullException(nameof(attendance));
    private readonly IWeeklyAttendanceListMappingSource mappings = mappings ?? throw new ArgumentNullException(nameof(mappings));

    /// <summary>只公開完整驗證後的同週小組出席，指定小組時僅讀其正式歷史 List。</summary>
    public async Task<IReadOnlyList<WeeklyAttendance>> ReadWeekAsync(WeeklyPeriod period, Guid? groupId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        period.Validate();
        if (groupId == Guid.Empty)
            throw new ArgumentException("週報需要正式牧養節點識別。", nameof(groupId));

        var snapshot = await mappings.ReadAsync(period, groupId, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var (byList, selectedList) = IndexMappings(snapshot, period, groupId, cancellationToken);

        var scope = new AttendanceScope(period.Scope.OrganizationId, period.Scope.ChurchId);
        var rows = await attendance.ReadWeekAsync(scope, period.LocalSunday, null, selectedList, cancellationToken)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (rows is null)
            throw new InvalidOperationException("週報缺少原始出席快照。");
        var count = rows.Count;
        if (count is < 0 or > WeeklyAttendanceRules.MaximumRows)
            throw new InvalidOperationException("週報原始出席快照超過上限。");
        var projected = new List<WeeklyAttendance>(count);
        var rowOwners = new Dictionary<Guid, Guid>(count);
        var memberMeetings = new HashSet<(Guid Contact, AttendanceMeeting Meeting)>();
        for (var index = 0; index < count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var row = rows[index];
            if (row is null || row.Scope != scope || row.LocalSunday != period.LocalSunday ||
                row.LocalSunday.Kind != DateTimeKind.Unspecified || row.Id == Guid.Empty || row.ContactId == Guid.Empty ||
                row.RecordedAtUtc == default || row.RecordedAtUtc.Offset != TimeSpan.Zero ||
                (selectedList.HasValue && row.GroupId != selectedList) ||
                !memberMeetings.Add((row.ContactId, row.Meeting)))
                throw new InvalidOperationException("週報原始出席含錯誤範圍、週鍵或重複身分。");

            // 舊模型以同一正式週列儲存不同聚會。這些投影可以共享原 ID，但該週列只能有一位正式會友。
            if (rowOwners.TryGetValue(row.Id, out var owner))
            {
                if (owner != row.ContactId)
                    throw new InvalidOperationException("同一原始出席週列對應不同會友。");
            }
            else rowOwners.Add(row.Id, row.ContactId);

            switch (row.Meeting)
            {
                case AttendanceMeeting.SmallGroup when row.GroupId is Guid listId && byList.TryGetValue(listId, out var node):
                    projected.Add(new WeeklyAttendance(row.Id, period, node, row.ContactId));
                    break;
                case AttendanceMeeting.Sunday or AttendanceMeeting.PrayerMeeting when row.GroupId is null:
                    break;
                default:
                    throw new InvalidOperationException("原始出席的聚會或歷史 List 歸屬無效。");
            }
        }

        WeeklyAttendanceRules.Validate(projected, period, groupId);
        cancellationToken.ThrowIfCancellationRequested();
        return projected.AsReadOnly();
    }

    /// <summary>驗證歷史對照邊界與單一對應。只在小組查詢使用正向已驗的 List，無任何現行成員對照。</summary>
    private static (Dictionary<Guid, Guid> ByList, Guid? SelectedList) IndexMappings(
        WeeklyAttendanceListMappingSnapshot? snapshot, WeeklyPeriod period, Guid? groupId, CancellationToken ct)
    {
        if (snapshot is null || snapshot.Period != period || snapshot.Period.LocalSunday.Kind != DateTimeKind.Unspecified ||
            snapshot.SelectedNodeId != groupId || snapshot.Rows is not { } rows)
            throw new InvalidOperationException("歷史 List 對照缺失或超出指定範圍。");
        var count = rows.Count;
        if (count is <= 0 or > WeeklySnapshot.MaximumGroups || (groupId.HasValue && count != 1))
            throw new InvalidOperationException("歷史 List 對照筆數超出指定範圍。");
        var byList = new Dictionary<Guid, Guid>(count);
        var nodes = new HashSet<Guid>();
        Guid? selectedList = null;
        for (var index = 0; index < count; index++)
        {
            ct.ThrowIfCancellationRequested();
            var row = rows[index];
            if (row is null || row.Period != period || row.Period.LocalSunday.Kind != DateTimeKind.Unspecified ||
                row.ListId == Guid.Empty || row.NodeId == Guid.Empty ||
                (groupId.HasValue && row.NodeId != groupId.Value) ||
                byList.ContainsKey(row.ListId) || !nodes.Add(row.NodeId))
                throw new InvalidOperationException("歷史 List 對照含跨範圍或不唯一的正式識別。");

            byList.Add(row.ListId, row.NodeId);
            if (groupId.HasValue) selectedList = row.ListId;
        }
        return (byList, selectedList);
    }
}
