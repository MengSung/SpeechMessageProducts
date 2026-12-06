/*
檔案整體說明
目的與定位：G3-3 衝突檢查的純 Core 測試，保護正式教會、人員、時段和無法服事日期。
主要功能與流程：使用線 C 多群組種子形狀合成同組／跨組承諾，對照半開 UTC 時段及台北跨日封鎖。
另注入停用墓碑、同名不相關識別、非本人資料、錯時區、重複持久列及取消。
使用邊界與維護：各案的合成 GUID、行事曆日期和集合只活於該案；不讀 SDK、任務、憑證或實際服事清冊。
共用時鐘只轉換絕對時間。測試確定無全域狀態或背景資源，不代表 D365 正式來源已讀回。
*/
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Calendar;
using SpeechMessageProducts.GoodShepherd.Core.Service;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Service;

/// <summary>驗證同一教會已驗資料的紅黃衝突及不可服事日。</summary>
public sealed class ConflictCheckerTests
{
    /// <summary>任一正式群組相交都為紅燈，連續承諾碰到邊界時間不是重疊。</summary>
    [Fact]
    public void Service_RedConflict_Blocked()
    {
        var rig = new Rig();
        var same = rig.Assignment(rig.Start.AddMinutes(30), rig.Start.AddHours(2), [Guid.NewGuid(), rig.Group]);
        var touching = rig.Assignment(rig.Start.AddHours(1), rig.Start.AddHours(2), [rig.Group]);

        var red = rig.Check([same]);
        Assert.Equal(ServiceHardConflict.SameGroupOverlap, red.HardConflicts);
        Assert.False(red.HasCrossGroupOverlap);
        Assert.Equal(ServiceHardConflict.None, rig.Check([touching]).HardConflicts);
    }

    /// <summary>沒有共用群組，或一個職分沒有配置群組時，同一時段仍有黃燈但不阻擋。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Service_YellowConflict_WarnsOnly(bool assignedGroup)
    {
        var rig = new Rig();
        var overlap = rig.Assignment(rig.Start, rig.Start.AddHours(1), assignedGroup ? [Guid.NewGuid()] : []);

        var warning = rig.Check([overlap]);

        Assert.Equal(ServiceHardConflict.None, warning.HardConflicts);
        Assert.True(warning.HasCrossGroupOverlap);
    }

    /// <summary>無法服事日期是台北曆日含頭尾，活動到午夜整點與隔日活動有不同結果。</summary>
    [Fact]
    public void Service_OnLeave_NotScheduledAcrossTaipeiMidnight()
    {
        var rig = new Rig();
        var starts = new DateTimeOffset(2026, 12, 5, 15, 0, 0, TimeSpan.Zero); // 台北 23:00
        var ends = starts.AddHours(1); // 台北翌日 00:00
        var leave = rig.Leave(new ChurchDate(2026, 12, 6), new ChurchDate(2026, 12, 8));
        var untilMidnight = rig.Slot with { Time = new ServiceTimeRange(starts, ends) };
        var crossesMidnight = untilMidnight with { Time = new ServiceTimeRange(starts, ends.AddMinutes(1)) };

        Assert.Equal(ServiceHardConflict.None, rig.Check([], [leave], untilMidnight).HardConflicts);
        Assert.Equal(ServiceHardConflict.BlockedDate, rig.Check([], [leave], crossesMidnight).HardConflicts);
        Assert.Equal(ServiceHardConflict.None, rig.Check([], [leave with { Active = false }], crossesMidnight).HardConflicts);

        var endDate = new DateTimeOffset(2026, 12, 8, 1, 0, 0, TimeSpan.Zero);
        Assert.Equal(ServiceHardConflict.BlockedDate,
            rig.Check([], [leave], rig.Slot with { Time = new ServiceTimeRange(endDate, endDate.AddHours(1)) }).HardConflicts);
    }

    /// <summary>正在重新評估的原名額不自我衝突，但原名額回讀時段或職分不一致必須拒絕。</summary>
    [Fact]
    public void SameSlotUsesTheVerifiedIdentityAndExcludesItself()
    {
        var rig = new Rig();
        var existing = rig.Assignment(rig.Start, rig.Start.AddHours(1), [rig.Group]) with
        { SlotId = rig.Slot.Id, RoleId = rig.Slot.RoleId };

        var result = rig.Check([existing]);
        Assert.Equal(ServiceHardConflict.None, result.HardConflicts);
        Assert.Equal(0, result.MonthCommitments);
        Assert.Null(result.NearestCommitmentDays);
        Assert.Throws<ArgumentException>(() => rig.Check([existing with { RoleId = Guid.NewGuid() }]));
    }

    /// <summary>拒絕跨正式範圍或不完整的證據，即使較早看見紅燈也必須檢查整批。</summary>
    [Fact]
    public void InvalidScopeOrDuplicateProjectionFailsClosed()
    {
        using var cancelled = new CancellationTokenSource();
        var rig = new Rig();
        var item = rig.Assignment(rig.Start, rig.Start.AddHours(1), [rig.Group]);
        var leave = rig.Leave(new ChurchDate(2026, 12, 6), new ChurchDate(2026, 12, 6));
        var foreign = rig.Person with { ChurchId = Guid.NewGuid() };

        Assert.Throws<ArgumentException>(() => rig.Check([item, item]));
        Assert.Throws<ArgumentException>(() => rig.Check([item, item with { Id = Guid.NewGuid() }]));
        Assert.Throws<ArgumentException>(() => rig.Check([item, item with { Id = Guid.NewGuid(), SlotId = Guid.NewGuid(), Person = foreign }]));
        Assert.Throws<ArgumentException>(() => rig.Check([], [leave with { Scope = foreign }]));
        Assert.Throws<ArgumentException>(() => rig.Check([], [leave, leave]));
        Assert.Throws<ArgumentException>(() => rig.Check([], [leave with { RowVersion = 0 }]));
        Assert.Throws<ArgumentException>(() => rig.Check([item with { ConflictGroupIds = [rig.Group, rig.Group] }]));
        Assert.Throws<ArgumentException>(() => rig.Check([item with { Time = new ServiceTimeRange(rig.Start,
            rig.Start.AddHours(1).ToOffset(TimeSpan.FromHours(8))) }]));

        cancelled.Cancel();
        var error = Assert.Throws<OperationCanceledException>(() => rig.Check([], ct: cancelled.Token));
        Assert.Equal(cancelled.Token, error.CancellationToken);
    }

    /// <summary>淘汰跨月的承諾，最近間隔採台北曆日，不把 UTC 日期或候選本身算入。</summary>
    [Fact]
    public void RotationUsesTheChurchCalendar()
    {
        var rig = new Rig();
        var januaryLocal = new DateTimeOffset(2026, 12, 31, 17, 0, 0, TimeSpan.Zero);
        var request = rig.Slot with { Time = new ServiceTimeRange(januaryLocal, januaryLocal.AddHours(1)) };
        var decemberLocal = rig.Assignment(januaryLocal.AddHours(-2), januaryLocal.AddHours(-1), []);
        var januaryFuture = rig.Assignment(januaryLocal.AddDays(14), januaryLocal.AddDays(14).AddHours(1), []);

        var result = rig.Check([decemberLocal, januaryFuture], slot: request);

        Assert.Equal(1, result.MonthCommitments);
        Assert.Equal(1, result.NearestCommitmentDays);
    }

    /// <summary>每個案例獨立擁有正式教會、同工、時段與群組，無共享資源。</summary>
    private sealed class Rig
    {
        internal DateTimeOffset Start { get; } = new(2026, 12, 6, 1, 0, 0, TimeSpan.Zero);
        internal Guid Group { get; } = Guid.NewGuid();
        internal CalendarScope Person { get; }
        internal ServicePlanningSlot Slot { get; }

        /// <summary>建立不含資料線或識別資料的合成教會名額。</summary>
        internal Rig()
        {
            Person = new CalendarScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Asia/Taipei");
            Slot = new ServicePlanningSlot(Person.OrganizationId, Person.ChurchId, Person.IanaTimeZoneId,
                Guid.NewGuid(), Guid.NewGuid(), new ServiceTimeRange(Start, Start.AddHours(1)), [Group]);
        }

        /// <summary>為本人建立不同名額的正式承諾投影。</summary>
        internal ServiceAssignmentEvidence Assignment(DateTimeOffset start, DateTimeOffset end, IReadOnlyList<Guid> groups) =>
            new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Person, new ServiceTimeRange(start, end), groups);

        /// <summary>依行事曆原來源建立核准封鎖，兩日期均以當地原值使用。</summary>
        internal BlockedDateSnapshot Leave(ChurchDate from, ChurchDate through)
        {
            var source = new CalendarSource(CalendarSourceKind.ApprovedLeave, Guid.NewGuid());
            var command = new BlockedDateChange(Person, source, from, through, 8, true);
            return new BlockedDateSnapshot(command.GetBlockedDateId(), Person, source, from, through, 8, true, 123);
        }

        /// <summary>透過真實教會時鐘及指定快照檢查一次。</summary>
        internal ServiceConflictAssessment Check(IReadOnlyList<ServiceAssignmentEvidence> assignments,
            IReadOnlyList<BlockedDateSnapshot>? blocked = null, ServicePlanningSlot? slot = null, CancellationToken ct = default) =>
            new ConflictChecker(new ChurchClock()).Check(slot ?? Slot, new ServiceCandidate(Person, assignments, blocked ?? []), ct);
    }
}
