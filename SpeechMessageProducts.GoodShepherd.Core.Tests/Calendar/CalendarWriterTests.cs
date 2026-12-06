/*
檔案整體說明
目的與定位：驗證 G3-1 第一天事件及封鎖日期共用契約，讓場地、服事與差勤可以離線對正資料型別。
主要功能與流程：使用兩組織、教會及同工的合成範圍，注入來源重播、不同內容、列版本衝突、先撤除再建、
無效時區、夏令時間、達上限及取消。讓正式 ID、純日期、墓碑、範圍拒絕與回復結果可明確比對。
使用邊界與維護：每案擁有有限記憶體 store，併行操作完整 await，using 釋放並清除全部合成資料。
不連 D365、F4、LINE 或正式教會，不啟動背景工作。測試只能證明替身契約與純值規則。
*/
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Calendar;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Calendar;

/// <summary>以受限合成清冊保護跨工作包寫入器的冪等、隔離、時區、版本及撤除規則。</summary>
public sealed class CalendarWriterTests
{
    /// <summary>同來源、類別、本人的正式事件識別固定，台北牆上時間只使用核定 IANA 轉成 UTC。</summary>
    [Fact]
    public async Task Calendar_SameSourceEvent_IsIdempotent()
    {
        using var writer = new InMemoryCalendarStore(8);
        var request = Event(Scope());
        var created = await writer.ApplyAsync(request, default);
        var existing = await writer.ApplyAsync(request, default);
        Assert.Equal(CalendarWriteOutcome.Applied, created.Outcome);
        Assert.Equal(created with { Outcome = CalendarWriteOutcome.AlreadyApplied }, existing);
        var row = Assert.Single(writer.ReadOwnEvents(request.Scope));
        Assert.Equal(created.Id, row.Id);
        Assert.Equal(new DateTimeOffset(2026, 12, 13, 2, 0, 0, TimeSpan.Zero), row.StartsAtUtc);
        Assert.Equal(new DateTimeOffset(2026, 12, 13, 3, 0, 0, TimeSpan.Zero), row.EndsAtUtc);
        Assert.Equal(1, row.RowVersion);
        Assert.InRange(row.EventKey.Length, 1, 100);
    }

    /// <summary>同名不同來源保留兩筆。同鍵同版本改內容需報衝突，不能重寫原事件。</summary>
    [Fact]
    public async Task Calendar_DistinctFormalIdsKeepSameName()
    {
        using var writer = new InMemoryCalendarStore(8);
        var first = Event(Scope());
        var second = first with { Source = first.Source with { Id = Guid.NewGuid() } };
        Assert.Equal(CalendarWriteOutcome.Applied, (await writer.ApplyAsync(first, default)).Outcome);
        Assert.Equal(CalendarWriteOutcome.PayloadConflict,
            (await writer.ApplyAsync(first with { Name = "改名" }, default)).Outcome);
        Assert.Equal(CalendarWriteOutcome.Applied, (await writer.ApplyAsync(second, default)).Outcome);
        var rows = writer.ReadOwnEvents(first.Scope);
        Assert.Equal(2, rows.Count);
        Assert.NotEqual(rows[0].Id, rows[1].Id);
        Assert.All(rows, row => Assert.Equal("合成活動", row.Name));
    }

    /// <summary>同一個來源在兩個教會、組織及人員範圍不串資料，取消只會改動當次人員正式事件。</summary>
    [Fact]
    public async Task Calendar_OnlyOwnEvents_AndTenantIsolation()
    {
        using var writer = new InMemoryCalendarStore(8);
        var request = Event(Scope());
        var first = await writer.ApplyAsync(request, default);
        Assert.Single(writer.ReadOwnEvents(request.Scope));
        var scopes = new[]
        {
            request.Scope with { ContactId = Guid.NewGuid() },
            request.Scope with { ChurchId = Guid.NewGuid() },
            request.Scope with { OrganizationId = Guid.NewGuid() }
        };
        var ids = new HashSet<Guid> { first.Id!.Value };
        foreach (var scope in scopes)
        {
            Assert.Empty(writer.ReadOwnEvents(scope));
            var row = await writer.ApplyAsync(request with { Scope = scope }, default);
            Assert.Equal(CalendarWriteOutcome.Applied, row.Outcome);
            Assert.True(ids.Add(row.Id!.Value));
            Assert.Single(writer.ReadOwnEvents(scope));
        }
    }

    /// <summary>共享場地事件只用一個教會事件鍵；其他人取得相同鍵仍不能藉寫入讀出或改寫原列。</summary>
    [Fact]
    public async Task Calendar_PublicEventHasOneKeyWithoutLeakingOwner()
    {
        using var writer = new InMemoryCalendarStore(8);
        var publicEvent = Event(Scope()) with
        {
            Source = new CalendarSource(CalendarSourceKind.VenueBooking, Guid.NewGuid()),
            Type = CalendarEventType.Venue,
            Audience = CalendarAudience.Everyone
        };
        var accepted = await writer.ApplyAsync(publicEvent, default);
        Assert.Equal(CalendarWriteOutcome.Applied, accepted.Outcome);
        var other = publicEvent with { Scope = publicEvent.Scope with { ContactId = Guid.NewGuid() } };
        var denied = await writer.ApplyAsync(other, default);
        Assert.Equal(CalendarWriteOutcome.Forbidden, denied.Outcome);
        Assert.Null(denied.Id);
        Assert.Null(denied.RowVersion);
        Assert.Empty(writer.ReadOwnEvents(other.Scope));
        Assert.Single(writer.ReadOwnEvents(publicEvent.Scope));
    }

    /// <summary>停課通知是獨立強制種類。取消只接受目前版本，完成後同案重送不改動列版本。</summary>
    [Fact]
    public async Task Calendar_CancellationNoticeIsMandatory_AndUsesCompareExchange()
    {
        using var writer = new InMemoryCalendarStore(8);
        var request = Event(Scope()) with
        {
            Source = new CalendarSource(CalendarSourceKind.CourseSession, Guid.NewGuid()),
            Type = CalendarEventType.CancellationNotice
        };
        await writer.ApplyAsync(request, default);
        Assert.True(Assert.Single(writer.ReadOwnEvents(request.Scope)).IsMandatory);
        var changed = request with { Status = CalendarEventStatus.Cancelled, SourceVersion = 2, ExpectedRowVersion = 2 };
        Assert.Equal(CalendarWriteOutcome.VersionConflict, (await writer.ApplyAsync(changed, default)).Outcome);
        Assert.Equal(CalendarEventStatus.Scheduled, Assert.Single(writer.ReadOwnEvents(request.Scope)).Status);
        changed = changed with { ExpectedRowVersion = 1 };
        Assert.Equal(CalendarWriteOutcome.Applied, (await writer.ApplyAsync(changed, default)).Outcome);
        Assert.Equal(CalendarWriteOutcome.AlreadyApplied, (await writer.ApplyAsync(changed, default)).Outcome);
        var row = Assert.Single(writer.ReadOwnEvents(request.Scope));
        Assert.Equal(2, row.RowVersion);
        Assert.Equal(CalendarEventStatus.Cancelled, row.Status);
    }

    /// <summary>先處理較新的取消意圖時，晚到的原建立只能判定來源較舊，無法復活或另開新列。</summary>
    [Fact]
    public async Task Calendar_StaleSourceCannotResurrectCancelledEvent()
    {
        using var writer = new InMemoryCalendarStore(8);
        var request = Event(Scope());
        var cancelled = request with { SourceVersion = 2, Status = CalendarEventStatus.Cancelled };
        Assert.Equal(CalendarWriteOutcome.Applied, (await writer.ApplyAsync(cancelled, default)).Outcome);
        Assert.Equal(CalendarWriteOutcome.StaleSource, (await writer.ApplyAsync(request, default)).Outcome);
        Assert.Equal(CalendarEventStatus.Cancelled, Assert.Single(writer.ReadOwnEvents(request.Scope)).Status);
    }

    /// <summary>已核准的日期不做 UTC 移日，同案重播相同且不同 Contact 的正式封鎖 ID 保持獨立。</summary>
    [Fact]
    public async Task Calendar_BlockedDate_IsolatedIdempotentAndPureDate()
    {
        using var writer = new InMemoryCalendarStore(8);
        var request = Block(Scope());
        var first = await writer.ApplyAsync(request, default);
        Assert.Equal(CalendarWriteOutcome.Applied, first.Outcome);
        Assert.Equal(first with { Outcome = CalendarWriteOutcome.AlreadyApplied }, await writer.ApplyAsync(request, default));
        var other = request with { Scope = request.Scope with { ContactId = Guid.NewGuid() } };
        var second = await writer.ApplyAsync(other, default);
        Assert.Equal(CalendarWriteOutcome.Applied, second.Outcome);
        Assert.NotEqual(first.Id, second.Id);
        var row = Assert.Single(writer.ReadOwnBlockedDates(request.Scope));
        Assert.Equal(new ChurchDate(2026, 12, 20), row.StartsOn);
        Assert.Equal(new ChurchDate(2026, 12, 21), row.EndsOn);
        Assert.Empty(writer.ReadOwnBlockedDates(request.Scope with { ChurchId = Guid.NewGuid() }));
    }

    /// <summary>撤除只停用原封鎖日，重複撤除保留列版本，舊追加不會把日期再發布為不可服事。</summary>
    [Fact]
    public async Task Calendar_BlockedDateRemovalKeepsTombstone()
    {
        using var writer = new InMemoryCalendarStore(8);
        var request = Block(Scope());
        await writer.ApplyAsync(request, default);
        var removed = request with { SourceVersion = 2, Active = false, ExpectedRowVersion = 1 };
        var result = await writer.ApplyAsync(removed, default);
        Assert.Equal(CalendarWriteOutcome.Applied, result.Outcome);
        Assert.Equal(result with { Outcome = CalendarWriteOutcome.AlreadyApplied }, await writer.ApplyAsync(removed, default));
        Assert.Equal(CalendarWriteOutcome.StaleSource, (await writer.ApplyAsync(request, default)).Outcome);
        Assert.Empty(writer.ReadOwnBlockedDates(request.Scope));
    }

    /// <summary>同活動來源的 64 次併行只建立一筆，與其他人的資料集保持獨立且已取快照不受後續清除影響。</summary>
    [Fact]
    public async Task Calendar_ConcurrentWriters_AreAtomicAndDetached()
    {
        var first = Event(Scope());
        var second = first with { Scope = first.Scope with { ContactId = Guid.NewGuid() } };
        IReadOnlyList<CalendarEventSnapshot> captured;
        using (var writer = new InMemoryCalendarStore(2))
        {
            var results = await Task.WhenAll(Enumerable.Range(0, 64).Select(i => Task.Run(async () =>
                await writer.ApplyAsync(i % 2 == 0 ? first : second, default))));
            Assert.Equal(2, results.Count(receipt => receipt.Outcome == CalendarWriteOutcome.Applied));
            Assert.Equal(62, results.Count(receipt => receipt.Outcome == CalendarWriteOutcome.AlreadyApplied));
            captured = writer.ReadOwnEvents(first.Scope);
            Assert.Single(writer.ReadOwnEvents(second.Scope));
        }
        Assert.Single(captured);
    }

    /// <summary>取消、未知區域、夏令模糊起點、日期倒序及容量上限都不能造成部分寫入。</summary>
    [Fact]
    public async Task Calendar_InvalidCommandsAndCapacityFailClosed()
    {
        using var writer = new InMemoryCalendarStore(1);
        var taipei = Scope();
        var request = Event(taipei);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await writer.ApplyAsync(request, cancelled.Token));
        await Assert.ThrowsAsync<ArgumentException>(async () => await writer.ApplyAsync(
            request with { Scope = taipei with { IanaTimeZoneId = "Taipei Standard Time" } }, default));
        await Assert.ThrowsAsync<ArgumentException>(async () => await writer.ApplyAsync(
            request with { Source = request.Source with { Id = Guid.Empty } }, default));
        await Assert.ThrowsAsync<ArgumentException>(async () => await writer.ApplyAsync(
            request with { EndsAt = request.StartsAt }, default));
        var london = taipei with { IanaTimeZoneId = "Europe/London" };
        await Assert.ThrowsAsync<ArgumentException>(async () => await writer.ApplyAsync(
            Event(london) with
            {
                StartsAt = new LocalDateTimeOfChurch(new DateTime(2027, 10, 31, 1, 30, 0), london.IanaTimeZoneId),
                EndsAt = new LocalDateTimeOfChurch(new DateTime(2027, 10, 31, 3, 0, 0), london.IanaTimeZoneId)
            }, default));
        var block = Block(taipei);
        await Assert.ThrowsAsync<ArgumentException>(async () => await writer.ApplyAsync(
            block with { StartsOn = block.EndsOn, EndsOn = block.StartsOn }, default));
        Assert.Empty(writer.ReadOwnEvents(taipei));
        Assert.Equal(CalendarWriteOutcome.Applied, (await writer.ApplyAsync(request, default)).Outcome);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await writer.ApplyAsync(block, default));
        Assert.Single(writer.ReadOwnEvents(taipei));
        Assert.Empty(writer.ReadOwnBlockedDates(taipei));
    }

    /// <summary>閉店後不可繼續讀寫任何測試 owner 的先前資料。</summary>
    [Fact]
    public async Task Calendar_DisposalRejectsNewOperations()
    {
        var scope = Scope();
        using var writer = new InMemoryCalendarStore(2);
        await writer.ApplyAsync(Event(scope), default);
        writer.Dispose();
        Assert.Throws<ObjectDisposedException>(() => writer.ReadOwnEvents(scope));
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await writer.ApplyAsync(Block(scope), default));
    }

    /// <summary>建立不同測試分區，各自有正式組織、教會、人員與明確台北時區。</summary>
    private static CalendarScope Scope() => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Asia/Taipei");

    /// <summary>同案日期使用確定的牆上時間，使用真實 ChurchClock 驗證轉換。</summary>
    private static CalendarEventChange Event(CalendarScope scope) =>
        new(scope, new CalendarSource(CalendarSourceKind.Manual, Guid.NewGuid()), CalendarEventType.Personal,
            CalendarAudience.Self, "合成活動", new LocalDateTimeOfChurch(new DateTime(2026, 12, 13, 10, 0, 0), scope.IanaTimeZoneId),
            new LocalDateTimeOfChurch(new DateTime(2026, 12, 13, 11, 0, 0), scope.IanaTimeZoneId),
            1, CalendarEventStatus.Scheduled);

    /// <summary>建立獨立假單來源的純日期事件，可測試撤除及跨員工重送分區。</summary>
    private static BlockedDateChange Block(CalendarScope scope) =>
        new(scope, new CalendarSource(CalendarSourceKind.ApprovedLeave, Guid.NewGuid()), new ChurchDate(2026, 12, 20),
            new ChurchDate(2026, 12, 21), 1, true);
}
