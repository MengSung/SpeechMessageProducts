/*
檔案整體說明
目的與定位：G3-3 排班摘要與完整名單純規則驗收，保護管理員和已接受同工的不同授權邊界。
主要功能與流程：合成跨 UTC 日／年的排班，注入同名異名額、待回覆、缺口、錯教會、錯班表及不完整快照。
斷言 D-3／D-1 當地日期、缺口置前、只允許正式受眾，序列化前的快照與來源分離。
使用邊界與維護：每案持有短期合成快照及 CTS，注入超長或含控制字元的已接受者名稱，斷言發布前整批拒絕；
using 清理後沒有任何外部工作、連線或等待。
不讀現有個資、D365、F4 或 F5，派送及授權正式來源留給業務介接層。
*/
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Calendar;
using SpeechMessageProducts.GoodShepherd.Core.Service;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Service;

/// <summary>以具體 UTC 答案驗教會本地日期與完整已授權名單。</summary>
public sealed class ServiceSummaryJobsTests
{
    private static readonly DateTimeOffset ServiceStarts = new(2026, 12, 31, 16, 30, 0, TimeSpan.Zero);
    private static readonly TimeSpan LocalSendTime = TimeSpan.FromHours(9);

    /// <summary>教會排班日為 1/1，D-3 為 12/29，管理名單只有當下管理者。缺口列優先。</summary>
    [Fact]
    public void Service_DMinus3Summary_AdminOnly()
    {
        var f = new Fixture();
        var note = Assert.IsType<ServiceNotificationIntent>(ServiceSummaryJobs.Plan(f.Schedule,
            new ServiceSummaryAudience(f.Admin, true, true), ServiceNoticeKind.AdminSummary, LocalSendTime, new ChurchClock(), default));
        Assert.Equal(new DateTimeOffset(2026, 12, 29, 1, 0, 0, TimeSpan.Zero), note.DueAtUtc);
        Assert.Equal(f.Admin, note.Key.Person);
        Assert.Equal(ServiceRosterState.Gap, note.Roster[0].State);
        Assert.Equal(4, note.Roster.Count);
        Assert.Null(ServiceSummaryJobs.Plan(f.Schedule, new ServiceSummaryAudience(f.Accepted, true, false),
            ServiceNoticeKind.AdminSummary, LocalSendTime, new ChurchClock(), default));
    }

    /// <summary>D-1 只對已接受者送本教會已接受名單，一位同工多項仍於一批作自己標記。</summary>
    [Fact]
    public void Service_DMinus1Roster_AcceptedOnly()
    {
        var f = new Fixture();
        var duty = new ServiceSummaryAudience(f.Accepted, true, false);
        var notice = Assert.IsType<ServiceNotificationIntent>(ServiceSummaryJobs.Plan(f.Schedule,
            duty, ServiceNoticeKind.AcceptedRoster, LocalSendTime, new ChurchClock(), default));
        Assert.Equal(new DateTimeOffset(2026, 12, 31, 1, 0, 0, TimeSpan.Zero), notice.DueAtUtc);
        Assert.Equal(f.Accepted, notice.Key.Person);
        Assert.Equal(2, notice.Roster.Count);
        Assert.All(notice.Roster, row =>
        {
            Assert.True(row.IsOwnAssignment);
            Assert.Equal("同名服事", row.RoleName);
        });
        Assert.NotEqual(notice.Roster[0].SlotId, notice.Roster[1].SlotId);
        Assert.True(notice.Roster[0].ArrivalAtUtc < notice.Roster[1].ArrivalAtUtc);
        Assert.Null(ServiceSummaryJobs.Plan(f.Schedule, new ServiceSummaryAudience(f.Admin, true, true),
            ServiceNoticeKind.AcceptedRoster, LocalSendTime, new ChurchClock(), default));
        Assert.Null(ServiceSummaryJobs.Plan(f.Schedule, duty with { IsAcceptedForSchedule = false },
            ServiceNoticeKind.AcceptedRoster, LocalSendTime, new ChurchClock(), default));
    }

    /// <summary>已接受者名稱超長或含控制字元時，在建立通知投影前拒絕整份名單。</summary>
    [Theory]
    [InlineData("long")]
    [InlineData("control")]
    public void Service_SummaryRejectsUnboundedOrUnsafeAcceptedNames(string fault)
    {
        var f = new Fixture();
        var name = fault == "long" ? new string('名', 101) : "合成\n會友";
        var rows = f.Rows.ToArray();
        rows[0] = rows[0] with { AcceptedName = name };

        Assert.Throws<InvalidOperationException>(() => ServiceSummaryJobs.Plan(f.Schedule with { Rows = rows },
            new ServiceSummaryAudience(f.Admin, false, true), ServiceNoticeKind.AdminSummary,
            LocalSendTime, new ChurchClock(), default));
    }

    /// <summary>來源跨組織、教會、班表，缺漏或重複正式名額時，整批拒絕。</summary>
    [Theory]
    [InlineData("church")]
    [InlineData("organization")]
    [InlineData("schedule")]
    [InlineData("duplicate")]
    [InlineData("truncated")]
    public void Service_SummaryRejectsForeignOrIncompleteSources(string fault)
    {
        var f = new Fixture();
        var bad = fault switch
        {
            "church" => f.Rows[1] with { Scope = f.Schedule.Scope with { ChurchId = Guid.NewGuid() } },
            "organization" => f.Rows[1] with { Scope = f.Schedule.Scope with { OrganizationId = Guid.NewGuid() } },
            "schedule" => f.Rows[1] with { ScheduleId = Guid.NewGuid() },
            "duplicate" => f.Rows[0],
            _ => f.Rows[1]
        };
        var snapshot = f.Schedule with { Rows = [f.Rows[0], bad], HasMore = fault == "truncated" };
        Assert.Throws<InvalidOperationException>(() => ServiceSummaryJobs.Plan(snapshot,
            new ServiceSummaryAudience(f.Admin, true, true), ServiceNoticeKind.AdminSummary, LocalSendTime, new ChurchClock(), default));
    }

    /// <summary>已接受者名稱超長或含控制字元時，在建立通知投影前拒絕整份名單。</summary>
    [Theory]
    [InlineData("long")]
    [InlineData("control")]
    public void Service_SummaryRejectsUnboundedOrUnsafeAcceptedNames(string fault)
    {
        var f = new Fixture();
        var name = fault == "long" ? new string('名', 101) : "合成\n會友";
        var rows = f.Rows.ToArray();
        rows[0] = rows[0] with { AcceptedName = name };

        Assert.Throws<InvalidOperationException>(() => ServiceSummaryJobs.Plan(f.Schedule with { Rows = rows },
            new ServiceSummaryAudience(f.Admin, false, true), ServiceNoticeKind.AdminSummary,
            LocalSendTime, new ChurchClock(), default));
    }

    /// <summary>非本人受眾、無效送出時刻、未發布與取消均不產生揭露；已交付集合與輸入分離。</summary>
    [Fact]
    public void Service_Summary_DetachesRowsAndChecksDateAndCancellation()
    {
        var f = new Fixture();
        var viewer = new ServiceSummaryAudience(f.Admin, true, true);
        var clock = new ChurchClock();
        var selected = Assert.IsType<ServiceNotificationIntent>(ServiceSummaryJobs.Plan(f.Schedule,
            viewer, ServiceNoticeKind.AdminSummary, LocalSendTime, clock, default));
        f.Rows[0] = null!;
        Assert.Equal(4, selected.Roster.Count);
        Assert.Null(ServiceSummaryJobs.Plan(f.Schedule with { Published = false },
            viewer, ServiceNoticeKind.AdminSummary, LocalSendTime, clock, default));
        Assert.Throws<ArgumentException>(() => ServiceSummaryJobs.Plan(f.Schedule, viewer with
            { Person = f.Admin with { ChurchId = Guid.NewGuid() } },
            ServiceNoticeKind.AdminSummary, LocalSendTime, clock, default));
        Assert.Throws<ArgumentException>(() => ServiceSummaryJobs.Plan(f.Schedule, viewer,
            ServiceNoticeKind.AdminSummary, TimeSpan.FromDays(1), clock, default));
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => ServiceSummaryJobs.Plan(f.Schedule,
            viewer, ServiceNoticeKind.AdminSummary, LocalSendTime, clock, stop.Token));
    }

    /// <summary>單案建立正式班表與兩位已核對的活動人員，全部只保留到本測試結束。</summary>
    private sealed class Fixture
    {
        public Fixture()
        {
            var scope = new ServiceScheduleScope(Guid.NewGuid(), Guid.NewGuid(), "Asia/Taipei");
            var id = Guid.NewGuid();
            Admin = new CalendarScope(scope.OrganizationId, scope.ChurchId, Guid.NewGuid(), scope.IanaTimeZoneId);
            Accepted = Admin with { ContactId = Guid.NewGuid() };
            var role = Guid.NewGuid();
            Rows =
            [
                new(scope, id, Guid.NewGuid(), role, "同名服事", ServiceRosterState.Accepted, Accepted.ContactId, "合成會友", ServiceStarts.AddHours(-1)),
                new(scope, id, Guid.NewGuid(), role, "同名服事", ServiceRosterState.Accepted, Accepted.ContactId, "合成會友", ServiceStarts.AddHours(-2)),
                new(scope, id, Guid.NewGuid(), role, "待回覆", ServiceRosterState.Pending, null, null, null),
                new(scope, id, Guid.NewGuid(), role, "缺口", ServiceRosterState.Gap, null, null, null)
            ];
            Schedule = new ServiceSummarySchedule(scope, id, ServiceStarts, 1, true, Rows, false);
        }

        public CalendarScope Admin { get; }
        public CalendarScope Accepted { get; }
        public ServiceRosterLine[] Rows { get; }
        public ServiceSummarySchedule Schedule { get; }
    }
}
