/*
檔案整體說明
目的與定位：G3-3 候選規劃的純測試，保護三順位、日期與月次軟限制、缺口及固定候選來源。
主要功能與流程：用同教會合成名額呈現符合排班、短間隔、已達月次、黃燈及硬性封鎖。
驗證只按管理員所選正式 Contact 組成不可變結果，兩個人的資料彼此不相換，不以拒絕留空後外找人補入。
使用邊界與維護：各案使用獨立集合，不連外、不載入使用者資料或呼叫邀請服務。
測試用 Commitments 模擬已確認服務，不等同現場名額並行、授權或寫入。
*/
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Calendar;
using SpeechMessageProducts.GoodShepherd.Core.Service;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Service;

/// <summary>保護三個管理員明選候選的排序與輸出邊界。</summary>
public sealed class CandidatePlannerTests
{
    /// <summary>兩週及月上限只降順序並保留提示，黃燈不硬拒；順位從一開始且連續。</summary>
    [Fact]
    public void SoftLimitsRankCandidatesWithoutRemovingThem()
    {
        var rig = new Rig();
        var overMonth = rig.Person();
        overMonth = overMonth with { Assignments = [
            rig.Commitment(overMonth, -20), rig.Commitment(overMonth, -18), rig.Commitment(overMonth, -14)
        ] };
        var shortInterval = rig.Person();
        shortInterval = shortInterval with { Assignments = [rig.Commitment(shortInterval, -13)] };
        var yellow = rig.Person();
        yellow = yellow with { Assignments = [rig.Commitment(yellow, 0, hours: 0.5)] };

        var plan = rig.Plan([overMonth, shortInterval, yellow]);

        Assert.Equal(rig.Slot.Id, plan.SlotId);
        Assert.Collection(plan.Ranked,
            first => Assert.Equal(new RankedServiceCandidate(1, shortInterval.Person.ContactId,
                ServiceRotationWarning.ShortInterval, false), first),
            second => Assert.Equal(new RankedServiceCandidate(2, yellow.Person.ContactId,
                ServiceRotationWarning.ShortInterval, true), second),
            third => Assert.Equal(new RankedServiceCandidate(3, overMonth.Person.ContactId,
                ServiceRotationWarning.MonthlyLimit, false), third));
        Assert.Empty(plan.Rejected);
    }

    /// <summary>同分保留管理員的原順位順序，讀取候選後呼叫端改陣列也不能替換正式邀請名單。</summary>
    [Fact]
    public void ExplicitOrderBreaksExactTiesAndPublishedRanksAreDetached()
    {
        var rig = new Rig();
        var selected = new[] { rig.Person(), rig.Person(), rig.Person() };
        var firstContact = selected[0].Person.ContactId;
        var secondContact = selected[1].Person.ContactId;
        var plan = rig.Plan(selected);
        selected[0] = rig.Person();

        Assert.Equal(firstContact, plan.Ranked[0].ContactId);
        Assert.Equal(secondContact, plan.Ranked[1].ContactId);
        Assert.False(plan.IsGap);
    }

    /// <summary>硬性封鎖及紅燈只回最小拒絕原因；清單耗盡時成為原名額缺口。</summary>
    [Fact]
    public void Service_NoCandidates_BecomesGap()
    {
        var rig = new Rig();
        var red = rig.Person();
        red = red with { Assignments = [rig.Commitment(red, 0, sameGroup: true)] };
        var blocked = rig.Person();
        var source = new CalendarSource(CalendarSourceKind.Manual, Guid.NewGuid());
        var day = new ChurchDate(2026, 12, 27);
        var change = new BlockedDateChange(blocked.Person, source, day, day, 5, true);
        blocked = blocked with { BlockedDates = [
            new BlockedDateSnapshot(change.GetBlockedDateId(), blocked.Person, source, day, day, 5, true, 60)
        ] };

        var gap = rig.Plan([red, blocked]);

        Assert.True(gap.IsGap);
        Assert.Empty(gap.Ranked);
        Assert.Collection(gap.Rejected,
            item => Assert.Equal(new RejectedServiceCandidate(red.Person.ContactId, ServiceHardConflict.SameGroupOverlap), item),
            item => Assert.Equal(new RejectedServiceCandidate(blocked.Person.ContactId, ServiceHardConflict.BlockedDate), item));
        Assert.True(rig.Plan([]).IsGap);
    }

    /// <summary>正好有三人時保留、第四人明確拒絕，重複及跨教會名單不得只略過衝突資料。</summary>
    [Fact]
    public void InvalidRosterCannotTruncateDeduplicateOrExpand()
    {
        var rig = new Rig();
        var selected = rig.Person();
        var other = selected with { Person = selected.Person with { ChurchId = Guid.NewGuid() } };

        Assert.Throws<ArgumentException>(() => rig.Plan([selected, selected]));
        Assert.Throws<ArgumentException>(() => rig.Plan([selected, other]));
        Assert.Throws<ArgumentException>(() => rig.Plan([selected, rig.Person(), rig.Person(), rig.Person()]));
    }

    /// <summary>使用固定台北日建立同教會已驗快照，案例結束無連線、資料或延續工作。</summary>
    private sealed class Rig
    {
        private readonly DateTimeOffset start = new(2026, 12, 27, 1, 0, 0, TimeSpan.Zero);
        private readonly Guid group = Guid.NewGuid();
        internal ServicePlanningSlot Slot { get; }

        /// <summary>給此案固定新名額、正式範圍及群組。</summary>
        internal Rig()
        {
            Slot = new ServicePlanningSlot(Guid.NewGuid(), Guid.NewGuid(), "Asia/Taipei", Guid.NewGuid(),
                Guid.NewGuid(), new ServiceTimeRange(start, start.AddHours(1)), [group]);
        }

        /// <summary>產生沒有其他承諾或封鎖的合成已驗正式會友。</summary>
        internal ServiceCandidate Person() => new(new CalendarScope(Slot.OrganizationId, Slot.ChurchId, Guid.NewGuid(),
            Slot.IanaTimeZoneId), [], []);

        /// <summary>依個案設定間隔、跨群組或同群組的其他承諾。</summary>
        internal ServiceAssignmentEvidence Commitment(ServiceCandidate candidate, int days, bool sameGroup = false, double hours = 0)
        {
            var when = start.AddDays(days).AddHours(hours);
            return new ServiceAssignmentEvidence(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), candidate.Person,
                new ServiceTimeRange(when, when.AddHours(1)), sameGroup ? [group] : [Guid.NewGuid()]);
        }

        /// <summary>從真實純規劃器取得同名額的分離結果。</summary>
        internal ServiceCandidatePlan Plan(IReadOnlyList<ServiceCandidate> selected) =>
            new CandidatePlanner(new ConflictChecker(new ChurchClock())).Plan(Slot, selected, default);
    }
}
