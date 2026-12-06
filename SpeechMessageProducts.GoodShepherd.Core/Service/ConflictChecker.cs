/*
檔案整體說明
目的與定位：G3-3 檢查同教會已驗服事承諾和 G3-1 無法服事日，供排序及其後授權交易重新查證。
主要功能與流程：以 UTC 半開區間判斷同一人的承諾是否重疊。任一共用正式互斥群組為紅燈，沒有共用
群組為黃燈。無法服事日依同教會時區判斷涵蓋的純日期，包含來源起迄日；已撤除墓碑不生效。
同時輸出該人當月承諾數及最近承諾的當地日間隔。以正式名額和出席人識別拒絕重複、異教會及不完整資料。
使用邊界與維護：此處只借用共用時鐘及已由伺服器驗證的有界快照，並在返回前檢查全部輸入。
不保存排班、請假原因、聯絡資料、SDK、快取、計時器或背景工作。取消不交付任何部分判定。
正式資料服務仍須在邀請與接受前以當下授權和原名額版次重驗，再與資料異動一同處理。此檔不負責持久化。
*/
#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Calendar;

namespace SpeechMessageProducts.GoodShepherd.Core.Service;

/// <summary>已由伺服器轉成 UTC 的半開服事時段。相鄰名額在時間端點接觸不算重疊。</summary>
/// <param name="StartsAtUtc">含此起始瞬間，offset 必須為零。</param>
/// <param name="EndsAtUtc">不含此結束瞬間，須晚於起始，offset 必須為零。</param>
public readonly record struct ServiceTimeRange(DateTimeOffset StartsAtUtc, DateTimeOffset EndsAtUtc)
{
    /// <summary>拒絕未轉 UTC 或空白與反向的時間範圍，不能拿本機時間替代。</summary>
    internal void Validate()
    {
        if (StartsAtUtc.Offset != TimeSpan.Zero || EndsAtUtc.Offset != TimeSpan.Zero ||
            StartsAtUtc == default || EndsAtUtc <= StartsAtUtc)
            throw new ArgumentException("服事時段必須使用正向 UTC 區間。");
    }

    /// <summary>只接受已驗兩區間；提前結束或剛好相鄰沒有重疊。</summary>
    internal bool Overlaps(ServiceTimeRange other) => StartsAtUtc < other.EndsAtUtc && other.StartsAtUtc < EndsAtUtc;
}

/// <summary>正式名額的規劃投影，藉相同組織、教會與已驗職分限制各種判定。</summary>
/// <param name="OrganizationId">固定部署的正式組織。</param>
/// <param name="ChurchId">當次管理員有權排班的正式教會。</param>
/// <param name="IanaTimeZoneId">當次已核對教會時間設定。</param>
/// <param name="Id">由伺服器確認的正式名額主鍵。</param>
/// <param name="RoleId">本名額已配置的正式服事項目主鍵。</param>
/// <param name="Time">已核對的服事時間。</param>
/// <param name="ConflictGroupIds">此職分所屬的正式互斥群組，可同屬多組，查無群組的合法值為空集合。</param>
/// <param name="RowVersion">既有名額核對的原列版本。純預覽可空，正式寫入者須另重驗。</param>
public sealed record ServicePlanningSlot(Guid OrganizationId, Guid ChurchId, string IanaTimeZoneId, Guid Id,
    Guid RoleId, ServiceTimeRange Time, IReadOnlyList<Guid> ConflictGroupIds, long? RowVersion = null)
{
    /// <summary>一般診斷省略正式教會、名額與時間資料。</summary>
    public override string ToString() => nameof(ServicePlanningSlot);
}

/// <summary>本候選人另一筆仍成立的服事承諾。已取消、婉拒及尚未形成承諾的邀請不應列入。</summary>
/// <param name="Id">承諾資料列的正式主鍵，同一快照僅能出現一次。</param>
/// <param name="SlotId">承諾對應的正式名額主鍵，用於排除目前正在編排的原名額。</param>
/// <param name="RoleId">該既有名額的正式職分主鍵。</param>
/// <param name="Person">承諾所屬正式同工、組織、教會與教會時區。</param>
/// <param name="Time">承諾的絕對時段，用於判定同時段衝突。</param>
/// <param name="ConflictGroupIds">由權威讀取的職分互斥群組集合。只採正式識別。</param>
public readonly record struct ServiceAssignmentEvidence(Guid Id, Guid SlotId, Guid RoleId, CalendarScope Person,
    ServiceTimeRange Time, IReadOnlyList<Guid> ConflictGroupIds)
{
    /// <summary>避免一般診斷輸出個人承諾及內容。</summary>
    public override string ToString() => nameof(ServiceAssignmentEvidence);
}

/// <summary>同教會可排本名額的已驗人選及完整相關證據，資料取得及職分資格由呼叫端負責。</summary>
/// <param name="Person">管理員明選且經權威核對的正式 Contact。</param>
/// <param name="Assignments">完整處理時段的正式承諾快照。至少含可能重疊、間隔十四日內及本地當月各列。</param>
/// <param name="BlockedDates">G3-1 同一人的權威不可服事日期。確認沒有生效資料時才可給空。</param>
public sealed record ServiceCandidate(CalendarScope Person, IReadOnlyList<ServiceAssignmentEvidence> Assignments,
    IReadOnlyList<BlockedDateSnapshot> BlockedDates)
{
    /// <summary>一般診斷不輸出名單或日期。</summary>
    public override string ToString() => nameof(ServiceCandidate);
}

/// <summary>不允許排班或邀請的固定原因，未傳遞原請假原因或其他名額內容。</summary>
[Flags]
public enum ServiceHardConflict
{
    /// <summary>未見硬性限制。</summary>
    None = 0,
    /// <summary>同一人與同一互斥群組已有重疊承諾，紅燈。</summary>
    SameGroupOverlap = 1,
    /// <summary>該時段涵蓋已生效的無法服事日。</summary>
    BlockedDate = 2
}

/// <summary>完整證據判定後的最小純值，用於信任範圍內的排序及提醒。</summary>
/// <param name="HardConflicts">任何非零值皆阻擋候選。</param>
/// <param name="HasCrossGroupOverlap">有未共享互斥群組的重疊承諾，只給黃燈資訊。</param>
/// <param name="MonthCommitments">候選起始的教會曆月已有承諾數，排除本名額。</param>
/// <param name="NearestCommitmentDays">最近承諾起始與本名額的本地曆日差。查無承諾為空。</param>
public readonly record struct ServiceConflictAssessment(ServiceHardConflict HardConflicts, bool HasCrossGroupOverlap,
    int MonthCommitments, int? NearestCommitmentDays);

/// <summary>在單次同教會已驗範圍內，純粹判定紅黃衝突與封鎖日期。可以同一實例並行使用。</summary>
/// <param name="clock">借用由主機唯一擁有的共用時鐘，只用於明確 IANA 時區換算。</param>
public sealed class ConflictChecker(IChurchClock clock)
{
    private const int MaximumGroupCount = 64;
    private const int MaximumEvidenceCount = 4096;

    /// <summary>判定一位完成權威讀回的候選。未知或不完整來源應由上游拒絕而非用空集合替代。</summary>
    public ServiceConflictAssessment Check(ServicePlanningSlot slot, ServiceCandidate candidate, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Check(Prepare(slot), candidate, ct);
    }

    /// <summary>先驗名額及正式群組並換算一次當地曆日，供最多三位已驗候選共用此單次純值。</summary>
    internal ConflictWindow Prepare(ServicePlanningSlot slot)
    {
#if NETFRAMEWORK
        if (slot is null) throw new ArgumentNullException(nameof(slot));
#else
        ArgumentNullException.ThrowIfNull(slot);
#endif
        if (slot.OrganizationId == Guid.Empty || slot.ChurchId == Guid.Empty ||
            slot.Id == Guid.Empty || slot.RoleId == Guid.Empty || slot.RowVersion is <= 0)
            throw new ArgumentException("服事名額的正式教會、職分或版次無效。", nameof(slot));

        slot.Time.Validate();
        var start = clock.ToChurchTime(slot.Time.StartsAtUtc.UtcDateTime, slot.IanaTimeZoneId).Date;
        var through = clock.ToChurchTime(slot.Time.EndsAtUtc.UtcDateTime.AddTicks(-1), slot.IanaTimeZoneId).Date;
        return new ConflictWindow(slot, ReadGroups(slot.ConflictGroupIds), start, through);
    }

    /// <summary>逐列校驗完整承諾及封鎖資料，縱使早先發現硬性衝突也不跳過後續真實錯誤。</summary>
    internal ServiceConflictAssessment Check(ConflictWindow window, ServiceCandidate candidate, CancellationToken ct)
    {
#if NETFRAMEWORK
        if (candidate is null) throw new ArgumentNullException(nameof(candidate));
#else
        ArgumentNullException.ThrowIfNull(candidate);
#endif
        ct.ThrowIfCancellationRequested();
        var slot = window.Slot;
        var person = candidate.Person;
        if (person.OrganizationId != slot.OrganizationId || person.ChurchId != slot.ChurchId ||
            person.ContactId == Guid.Empty || person.IanaTimeZoneId != slot.IanaTimeZoneId ||
            candidate.Assignments is null || candidate.Assignments.Count is < 0 or > MaximumEvidenceCount ||
            candidate.BlockedDates is null || candidate.BlockedDates.Count is < 0 or > MaximumEvidenceCount)
            throw new ArgumentException("服事候選的正式身分或權威快照不符。", nameof(candidate));

        var hard = ReadHardDateConflicts(window, candidate, ct);
        var yellow = false;
        var count = 0;
        int? nearest = null;
        var assignmentIds = new HashSet<Guid>();
        var slotIds = new HashSet<Guid>();
        foreach (var entry in candidate.Assignments)
        {
            ct.ThrowIfCancellationRequested();
            if (entry.Person != person || entry.Id == Guid.Empty || entry.SlotId == Guid.Empty || entry.RoleId == Guid.Empty ||
                !assignmentIds.Add(entry.Id) || !slotIds.Add(entry.SlotId))
                throw new ArgumentException("服事承諾來源重複或不屬於該候選人。", nameof(candidate));

            entry.Time.Validate();
            var groups = ReadGroups(entry.ConflictGroupIds);
            if (entry.SlotId == slot.Id)
            {
                if (entry.RoleId != slot.RoleId || entry.Time != slot.Time || !groups.SetEquals(window.ConflictGroupIds))
                    throw new ArgumentException("既有承諾與原名額的時段或職分不一致。", nameof(candidate));
                continue;
            }

            var localDate = clock.ToChurchTime(entry.Time.StartsAtUtc.UtcDateTime, slot.IanaTimeZoneId).Date;
            if (localDate.Year == window.StartsOn.Year && localDate.Month == window.StartsOn.Month)
                count++;

            var interval = Math.Abs((localDate - window.StartsOn).Days);
            if (!nearest.HasValue || interval < nearest.Value)
                nearest = interval;

            if (slot.Time.Overlaps(entry.Time))
            {
                if (groups.Overlaps(window.ConflictGroupIds))
                    hard |= ServiceHardConflict.SameGroupOverlap;
                else
                    yellow = true;
            }
        }

        ct.ThrowIfCancellationRequested();
        return new ServiceConflictAssessment(hard, yellow, count, nearest);
    }

    /// <summary>只採 G3-1 原來源的生效封鎖，全部按當地純日期且包含起迄日。</summary>
    private static ServiceHardConflict ReadHardDateConflicts(ConflictWindow window, ServiceCandidate candidate, CancellationToken ct)
    {
        var hard = ServiceHardConflict.None;
        var blockedIds = new HashSet<Guid>();
        var sources = new HashSet<CalendarSource>();
        foreach (var entry in candidate.BlockedDates)
        {
            ct.ThrowIfCancellationRequested();
            if (entry is null || entry.Id == Guid.Empty || entry.Scope != candidate.Person ||
                entry.Source.Kind is not (CalendarSourceKind.Manual or CalendarSourceKind.ApprovedLeave) ||
                entry.Source.Id == Guid.Empty || entry.SourceVersion <= 0 || entry.RowVersion <= 0 ||
                !blockedIds.Add(entry.Id) || !sources.Add(entry.Source))
                throw new ArgumentException("無法服事日期的正式來源重複或不完整。", nameof(candidate));
            var from = entry.StartsOn.ToDateTime();
            var through = entry.EndsOn.ToDateTime();
            if (through < from)
                throw new ArgumentException("無法服事日期區間順序無效。", nameof(candidate));
            if (entry.Active && from <= window.EndsOn && through >= window.StartsOn)
                hard |= ServiceHardConflict.BlockedDate;
        }
        return hard;
    }

    /// <summary>接受正式群組多對多關聯。群組空集合允許，缺值、空 ID 或重複投影須拒絕。</summary>
    private static HashSet<Guid> ReadGroups(IReadOnlyList<Guid> ids)
    {
        if (ids is null || ids.Count is < 0 or > MaximumGroupCount)
            throw new ArgumentException("服事項目的互斥群組快照不完整。", nameof(ids));
        var groups = new HashSet<Guid>();
        foreach (var id in ids)
            if (id == Guid.Empty || !groups.Add(id))
                throw new ArgumentException("服事項目的互斥群組識別無效。", nameof(ids));
        return groups;
    }

    /// <summary>單次規劃用的有界名額及正規化日期，內部集合不離開該檢查或規劃。</summary>
    internal readonly record struct ConflictWindow(ServicePlanningSlot Slot, HashSet<Guid> ConflictGroupIds,
        DateTime StartsOn, DateTime EndsOn);
}
