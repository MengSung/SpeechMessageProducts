/*
檔案整體說明
目的與定位：驗證 G3-1 事件只發布給本次已驗的教會與本人，保留正式 ID 及同名事件。
主要功能與流程：使用合成受眾投影注入錯教會、非本人事件、重複 ID 及無法完成的快照。先驗拒絕，再驗合法重讀，
兩教會同時有查詢時各自保留正式事件與結果範圍，呼叫端修改輸入陣列不影響手上的顯示資料。
使用邊界與維護：測試資料為單案純值，兩個併行讀取使用有界單次屏障，finally 一律釋放並等待排空。
來源無實際通知、資料庫或計時器。此測試只證明純服務發佈行為，正式受眾驗證待實機。
*/
#nullable enable
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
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
