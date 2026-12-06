/*
檔案整體說明
目的與定位：驗證 G2-1 出席查詢與簽到的 Core 契約，讓 G2-2 週報及 G2-3 關懷有可重播測試來源。
主要功能與流程：以兩教會共用合成 Contact ID、不同聚會與週首驗證分區，再用兩個獨立工作模擬同週點擊。
另於台北午夜切換週鍵並注入取消及測試容量上限，斷言資料與拒絕路徑一致。
使用邊界與維護：記憶體假實作由每個測試建立，任務全部等候完成，取消來源以 using 釋放。
不讀 D365、LINE 或外部資料，跨程序持久交易及回覆秒數另由 Web 與正式環境測試。
*/
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.CheckIn;

/// <summary>以真實域服務及有界記憶體儲存器驗證兩個目標框架共同的週鍵、原子與隔離契約。</summary>
public sealed class CheckInServiceTests
{
    /// <summary>兩個請求臨近同週點擊，只有同一伺服器正式鍵的一筆寫入成立。</summary>
    [Fact]
    public async Task Attend_DoubleTap_OneRecord()
    {
        var store = new InMemoryAttendanceStore(8);
        var service = new CheckInService(new ChurchClock(new Clock("2026-12-06T00:00:00+00:00")), store);
        var scope = new AttendanceScope(Guid.NewGuid(), Guid.NewGuid());
        var contact = Guid.NewGuid();
        var group = Guid.NewGuid();
        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(() =>
            service.CheckInAsync(scope, contact, group, AttendanceMeeting.SmallGroup, default))));
        Assert.Single(results, item => item);
        var rows = await store.ReadWeekAsync(scope, new DateTime(2026, 12, 6), contact, group, default);
        Assert.Single(rows);
        Assert.NotEqual(Guid.Empty, rows[0].Id);
    }

    /// <summary>固定時鐘在台北週日午夜前後各記一筆。Caller 僅可交範圍與聚會，週鍵由時鐘取得。</summary>
    [Fact]
    public async Task Attend_WeekKeyServerSide()
    {
        var store = new InMemoryAttendanceStore(8);
        var scope = new AttendanceScope(Guid.NewGuid(), Guid.NewGuid());
        var contact = Guid.NewGuid();
        var first = new CheckInService(new ChurchClock(new Clock("2026-12-05T15:59:59+00:00")), store);
        var second = new CheckInService(new ChurchClock(new Clock("2026-12-05T16:00:00+00:00")), store);
        Assert.True(await first.CheckInAsync(scope, contact, null, AttendanceMeeting.Sunday, default));
        Assert.True(await second.CheckInAsync(scope, contact, null, AttendanceMeeting.Sunday, default));
        var lastWeek = Assert.Single(await store.ReadWeekAsync(scope, new DateTime(2026, 11, 29), contact, null, default));
        var thisWeek = Assert.Single(await store.ReadWeekAsync(scope, new DateTime(2026, 12, 6), contact, null, default));
        Assert.NotEqual(lastWeek.Id, thisWeek.Id);
    }

    /// <summary>相同 Contact 在不同教會、組織及聚會有獨立正式鍵，無符合小組時只回本次查詢的空結果。</summary>
    [Fact]
    public async Task Query_ConcurrentChurchesAndMeetingTypes_KeepScope()
    {
        var store = new InMemoryAttendanceStore(8);
        var organization = Guid.NewGuid();
        var first = new AttendanceScope(organization, Guid.NewGuid());
        var second = new AttendanceScope(organization, Guid.NewGuid());
        var foreign = new AttendanceScope(Guid.NewGuid(), first.ChurchId);
        var member = Guid.NewGuid();
        var group = Guid.NewGuid();
        var week = new DateTime(2026, 12, 6);
        var service = new CheckInService(new ChurchClock(new Clock("2026-12-06T00:00:00+00:00")), store);
        await Task.WhenAll(
            service.CheckInAsync(first, member, null, AttendanceMeeting.Sunday, default),
            service.CheckInAsync(first, member, group, AttendanceMeeting.SmallGroup, default),
            service.CheckInAsync(second, member, group, AttendanceMeeting.SmallGroup, default));
        var firstRows = await store.ReadWeekAsync(first, week, member, null, default);
        var secondRow = Assert.Single(await store.ReadWeekAsync(second, week, member, null, default));
        Assert.Equal(2, firstRows.Count);
        Assert.All(firstRows, row => Assert.Equal(first, row.Scope));
        Assert.DoesNotContain(firstRows, row => row.Id == secondRow.Id);
        Assert.Single(await store.ReadWeekAsync(first, week, member, group, default));
        Assert.Empty(await store.ReadWeekAsync(foreign, week, member, null, default));
    }

    /// <summary>超容量及呼叫端已取消時均無部分資料。原成功資料仍可完整查回。</summary>
    [Fact]
    public async Task CheckIn_RefusesCapacityAndCancellationWithoutChangingSnapshot()
    {
        var store = new InMemoryAttendanceStore(1);
        var scope = new AttendanceScope(Guid.NewGuid(), Guid.NewGuid());
        var service = new CheckInService(new ChurchClock(new Clock("2026-12-06T00:00:00+00:00")), store);
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await service.CheckInAsync(scope, Guid.NewGuid(), null, AttendanceMeeting.Sunday, cancel.Token));
        var contact = Guid.NewGuid();
        Assert.True(await service.CheckInAsync(scope, contact, null, AttendanceMeeting.Sunday, default));
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await service.CheckInAsync(scope, Guid.NewGuid(), null, AttendanceMeeting.Sunday, default));
        var single = Assert.Single(await store.ReadWeekAsync(scope, new DateTime(2026, 12, 6), null, null, default));
        Assert.Equal(contact, single.ContactId);
    }

    /// <summary>案例持有不可變 UTC 快照供共用教會時鐘轉換，沒有可釋放資源或可變全域測試資料。</summary>
    private sealed class Clock(string instant) : IClock
    {
        /// <summary>回傳此案例唯一瞬間，與系統時間無關。</summary>
        public DateTimeOffset UtcNow { get; } = DateTimeOffset.Parse(instant, System.Globalization.CultureInfo.InvariantCulture);
    }
}
