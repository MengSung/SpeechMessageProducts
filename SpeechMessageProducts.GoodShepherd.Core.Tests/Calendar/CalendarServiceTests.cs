/*
檔案整體說明
目的與定位：驗證 G3-1 事件只發布給本次已驗的教會與本人，保留正式 ID 及同名事件。
主要功能與流程：使用合成受眾投影注入錯教會、非本人事件、重複 ID 及無法完成的快照。先驗拒絕，再驗合法重讀，
兩教會同時有查詢時各自保留正式事件與結果範圍，呼叫端修改輸入陣列不影響手上的顯示資料。
M4 合成月曆以有界事件清冊建立教會活動、服事及課程，將已核准快照交由日曆服務與提醒規劃器核對原主鍵及時點。
使用邊界與維護：測試資料為單案純值，兩個併行讀取使用有界單次屏障，finally 一律釋放並等待排空。
合成月曆由個案 using 釋放，沒有實際通知、資料庫或計時器。正式受眾來源、提醒派送及 M4 同輪讀回待實機。
*/
#nullable enable
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Calendar;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Calendar;

/// <summary>以正式身分與事件 ID 驗證完整發布、本人限制及跨教會隔離。</summary>
public sealed class CalendarServiceTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 7, 0, 0, 0, TimeSpan.Zero);

    /// <summary>同名不同主鍵都發布，同一正式列的重複快照拒絕，合法資料重跑不被失敗快照污染。</summary>
    [Fact]
    public async Task Calendar_SameNameDifferentKeys_AreRetained()
    {
        var scope = new CalendarScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Asia/Taipei");
        var first = Row(scope);
        var second = Row(scope);
        var items = new[] { first, second };
        var service = new CalendarService(new Source(request => new CalendarAudienceSnapshot(request, items, true)));
        var result = Assert.IsType<CalendarView>(await service.ReadAsync(Window(scope), default));
        Assert.Equal(items.Select(item => item.Event.Id).OrderBy(id => id), result.Items.Select(item => item.Id));
        items[1] = first;
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ReadAsync(Window(scope), default));
        Assert.Contains(result.Items, item => item.Id == second.Event.Id);
        items[1] = second;
        Assert.Equal(2, Assert.IsType<CalendarView>(await service.ReadAsync(Window(scope), default)).Items.Count);
    }

    /// <summary>即使來源將收件者改為本人，個人事件的正式擁有權仍須核對，錯誤整批拒絕。</summary>
    [Fact]
    public async Task Calendar_OnlyOwnEvents()
    {
        var scope = new CalendarScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Asia/Taipei");
        var other = Row(scope with { ContactId = Guid.NewGuid() }) with { Recipient = scope };
        var service = new CalendarService(new Source(request => new CalendarAudienceSnapshot(request, [Row(scope), other], true)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ReadAsync(Window(scope), default));
    }

    /// <summary>同時有其他教會的請求時，各自讀到本人事件；錯置的另一教會列不能發布。</summary>
    [Fact]
    public async Task Calendar_TenantIsolation()
    {
        var first = new CalendarScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Asia/Taipei");
        var second = first with { ChurchId = Guid.NewGuid() };
        var firstRow = Row(first);
        var secondRow = Row(second);
        var firstArrived = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new CalendarService(new Source(async request =>
        {
            if (request.Viewer == first)
            {
                firstArrived.TrySetResult(true);
                await release.Task.ConfigureAwait(false);
                return new CalendarAudienceSnapshot(request, [firstRow], true);
            }
            return new CalendarAudienceSnapshot(request, [secondRow], true);
        }));
        var waiting = service.ReadAsync(Window(first), default);
        try
        {
            await firstArrived.Task;
            var other = Assert.IsType<CalendarView>(await service.ReadAsync(Window(second), default));
            Assert.Equal(secondRow.Event.Id, Assert.Single(other.Items).Id);
        }
        finally
        {
            release.TrySetResult(true);
            var result = Assert.IsType<CalendarView>(await waiting);
            Assert.Equal(firstRow.Event.Id, Assert.Single(result.Items).Id);
        }

        var mixed = new CalendarService(new Source(request => new CalendarAudienceSnapshot(request, [secondRow], true)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => mixed.ReadAsync(Window(first), default));
    }

    /// <summary>查詢完成零筆才顯示空行事曆。缺權限回空、資料不完整走錯誤，不混用兩條路徑。</summary>
    [Fact]
    public async Task Calendar_EmptyAndUncertainAreDistinct()
    {
        var scope = new CalendarScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Asia/Taipei");
        var service = new CalendarService(new Source(request => new CalendarAudienceSnapshot(request, [], true)));
        Assert.Empty(Assert.IsType<CalendarView>(await service.ReadAsync(Window(scope), default)).Items);
        service = new CalendarService(new Source(_ => (CalendarAudienceSnapshot?)null));
        Assert.Null(await service.ReadAsync(Window(scope), default));
        service = new CalendarService(new Source(request => new CalendarAudienceSnapshot(request, [], false)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ReadAsync(Window(scope), default));
    }

    /// <summary>
    /// M4 同一台北月份建立三種原事件。模擬同工可見全部、一般會友只有教會活動且乙教會為零，
    /// 再核對可見服事與課程的正式主鍵及提醒原時點相同，越權受眾不產生兩種提醒。
    /// </summary>
    [Fact]
    public async Task Calendar_MonthSourcesKeepAudienceAndSameSlotReminders()
    {
        var staff = new CalendarScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Asia/Taipei");
        var member = staff with { ContactId = Guid.NewGuid() };
        var otherChurch = staff with { ChurchId = Guid.NewGuid() };
        using var store = new InMemoryCalendarStore(5);
        var sources = new[]
        {
            (CalendarSourceKind.Manual, CalendarEventType.ChurchActivity, CalendarAudience.Everyone,
                "合成教會活動", new DateTime(2026, 12, 13, 17, 0, 0)),
            (CalendarSourceKind.ServiceAssignment, CalendarEventType.Service, CalendarAudience.Staff,
                "合成服事", new DateTime(2026, 12, 14, 10, 0, 0)),
            (CalendarSourceKind.CourseSession, CalendarEventType.Course, CalendarAudience.Staff,
                "合成課程", new DateTime(2026, 12, 13, 22, 0, 0))
        };
        foreach (var (source, type, audience, name, local) in sources)
        {
            var change = new CalendarEventChange(staff, new CalendarSource(source, Guid.NewGuid()), type, audience, name,
                new LocalDateTimeOfChurch(local, staff.IanaTimeZoneId),
                new LocalDateTimeOfChurch(local.AddHours(1), staff.IanaTimeZoneId), 1, CalendarEventStatus.Scheduled);
            var receipt = await store.ApplyAsync(change, default);
            Assert.Equal(CalendarWriteOutcome.Applied, receipt.Outcome);
        }

        var events = store.ReadOwnEvents(staff);
        var visibleToMember = Assert.Single(events.Where(row => row.Audience == CalendarAudience.Everyone));
        var service = new CalendarService(new Source(request =>
        {
            var viewer = request.Viewer;
            var allowed = viewer == staff ? events : viewer == member ? [visibleToMember] : [];
            return new CalendarAudienceSnapshot(request, allowed.Select(row => new CalendarAudienceEntry(viewer, row)).ToArray(), true);
        }));
        var month = new CalendarReadRequest(staff, new DateTimeOffset(2026, 11, 30, 16, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 12, 31, 16, 0, 0, TimeSpan.Zero));
        var views = await Task.WhenAll(service.ReadAsync(month, default), service.ReadAsync(month with { Viewer = member }, default),
            service.ReadAsync(month with { Viewer = otherChurch }, default));
        Assert.Equal(events.Select(row => row.Id), Assert.IsType<CalendarView>(views[0]).Items.Select(row => row.Id));
        Assert.Equal(visibleToMember.Id, Assert.Single(Assert.IsType<CalendarView>(views[1]).Items).Id);
        Assert.Empty(Assert.IsType<CalendarView>(views[2]).Items);

        var clock = new ChurchClock();
        var reminders = events.Select(row => ReminderPlanner.Plan(row, new ReminderRecipient(staff, true, true), clock))
            .OfType<ReminderOccurrence>().ToArray();
        Assert.Equal(events.Where(row => row.Type is CalendarEventType.Course or CalendarEventType.Service).Select(row => row.Id),
            reminders.Select(row => row.EventId));
        Assert.Equal(2, reminders.Select(reminder => reminder.Id).Distinct().Count());
        Assert.All(reminders, reminder => Assert.Equal(new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero), reminder.DueAtUtc));
        Assert.All(events, row => Assert.Null(ReminderPlanner.Plan(row, new ReminderRecipient(member, false, true), clock)));
    }

    /// <summary>只查單日本人範圍，測試日期為固定合成瞬間。</summary>
    private static CalendarReadRequest Window(CalendarScope scope) => new(scope, Start, Start.AddDays(1));

    /// <summary>使用不同正式識別產生同名私人事件，方便驗證不以名稱辨識。</summary>
    private static CalendarAudienceEntry Row(CalendarScope scope)
    {
        var source = new CalendarSource(CalendarSourceKind.Manual, Guid.NewGuid());
        return new CalendarAudienceEntry(scope, new CalendarEventSnapshot(Guid.NewGuid(), scope, source.Id.ToString("N"),
            source, CalendarEventType.Personal, CalendarAudience.Self, "同名活動", Start, Start.AddHours(1),
            1, CalendarEventStatus.Scheduled, null, 1));
    }

    /// <summary>單一案例明確擁有的合成權威，不存取資料來源。外層案例負責釋放有界同步點後等工作返回。</summary>
    private sealed class Source : ICalendarReadAuthority
    {
        private readonly Func<CalendarReadRequest, Task<CalendarAudienceSnapshot?>> read;

        /// <summary>以合成同步快照重現越界、空或重複事件。</summary>
        internal Source(Func<CalendarReadRequest, CalendarAudienceSnapshot?> read) =>
            this.read = request => Task.FromResult(read(request));

        /// <summary>接收當次等候的合成快照，用於觀察獨立請求的交錯。</summary>
        internal Source(Func<CalendarReadRequest, Task<CalendarAudienceSnapshot?>> read) => this.read = read;

        /// <summary>驗證每次只借用固定上限，不跨案例保存狀態。</summary>
        public Task<CalendarAudienceSnapshot?> ReadAsync(CalendarReadRequest request, int maximumItems, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal(500, maximumItems);
            return read(request);
        }
    }
}
