/*
檔案整體說明
目的與定位：以固定時鐘、有界合成交易及傳輸替身，驗證 G3-1 提醒規劃、同時段合併和立即停課通知。
主要功能與流程：在 UTC／台北跨日邊界建立正式事件，注入已關閉偏好、重播原交易、截斷、跨教會、來源故障與晚到取消。
斷言同名異 ID 完整保留，未知只能從原批次對帳，所有發送只收原本人。替身使提交後回應遺失仍可查回。
使用邊界與維護：所有清冊、工作、取消來源及憑證無關純值都屬個案，await 完成後由本案清理。
無 F4、F5、LINE 或 D365 實機，固定上限及測試清冊不進入產品宿主。
*/
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Calendar;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Calendar;

/// <summary>保護提醒以同一教會、本人、正式事件及時段構成業務鍵且只一次提交原批次。</summary>
public sealed class ReminderJobsTests
{
    private static readonly DateTimeOffset Edge = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);

    /// <summary>服事前一日台北 20:00 跨年也以教會日期計算，課程與場地依實際起點倒推固定時間。</summary>
    [Theory]
    [InlineData(CalendarEventType.Service, 2026, 12, 31, 12)]
    [InlineData(CalendarEventType.Course, 2027, 1, 1, 0)]
    [InlineData(CalendarEventType.Venue, 2027, 1, 1, 1)]
    public async Task Reminder_DefaultTimeUsesChurchWallClockAndUtc(CalendarEventType type, int year, int month, int day, int hour)
    {
        using var f = new Fixture();
        var row = await f.EventAsync(type, new DateTime(2027, 1, 1, 10, 0, 0));
        var item = Assert.IsType<ReminderOccurrence>(ReminderPlanner.Plan(row, f.Recipient, new ChurchClock()));
        Assert.Equal(new DateTimeOffset(year, month, day, hour, 0, 0, TimeSpan.Zero), item.DueAtUtc);
        Assert.Equal(row.Id, item.EventId);
        Assert.InRange(item.ReminderKey.Length, 1, 150);
    }

    /// <summary>一般個人偏好可關閉，主日預設無提醒。紀念日只計算當天 08:00 時點且不建立事件。</summary>
    [Fact]
    public async Task Reminder_PreferencesAndAnniversaryDoNotInventEvents()
    {
        using var f = new Fixture();
        var venue = await f.EventAsync(CalendarEventType.Venue);
        Assert.Null(ReminderPlanner.Plan(venue, f.Recipient with { Enabled = false }, new ChurchClock()));
        var sunday = await f.EventAsync(CalendarEventType.Sunday);
        Assert.Null(ReminderPlanner.Plan(sunday, f.Recipient, new ChurchClock()));
        Assert.Equal(new DateTimeOffset(2026, 12, 13, 0, 0, 0, TimeSpan.Zero),
            ReminderPlanner.GetAnniversaryDueAtUtc(f.Scope, new ChurchDate(2026, 12, 13), new ChurchClock()));
    }

    /// <summary>相同名稱的兩個正式事件與時段右端點一起合併，左端點屬上一批，跨 IDs 不去重。</summary>
    [Fact]
    public async Task Calendar_SameSlotReminders_Merged()
    {
        using var f = new Fixture();
        var first = await f.ItemAsync(Edge.AddMinutes(-14));
        var second = await f.ItemAsync(Edge);
        f.Due = [second, first];
        Assert.Equal(ReminderDispatchOutcome.Sent, await f.Job.DispatchSlotAsync(f.Scope, Edge, default));
        var batch = Assert.Single(f.Sends);
        Assert.Equal(f.Scope.ContactId, batch.Key.Scope.ContactId);
        Assert.Equal(new[] { first.Id, second.Id }, batch.Occurrences.Select(x => x.Id));
        Assert.All(batch.Occurrences, x => Assert.Equal("同名活動", x.Name));
        Assert.NotEqual(first.EventId, second.EventId);
    }

    /// <summary>同時段重播只用原批次，不重送或加入後續候選，同批次內的原提醒鍵沒有改變。</summary>
    [Fact]
    public async Task Reminder_SameKey_SentOnce()
    {
        using var f = new Fixture();
        f.Due = [await f.ItemAsync(Edge)];
        Assert.Equal(ReminderDispatchOutcome.Sent, await f.Job.DispatchSlotAsync(f.Scope, Edge, default));
        f.Due = [await f.ItemAsync(Edge)];
        Assert.Equal(ReminderDispatchOutcome.Sent, await f.Job.DispatchSlotAsync(f.Scope, Edge, default));
        Assert.Single(f.Sends);
        Assert.Equal(1, f.ReadCalls);
        Assert.Empty(f.Reconciliations);
    }

    /// <summary>相同 UTC 時段在另一教會是獨立業務範圍，帶錯組織、教會或本人資料不能在本次發布。</summary>
    [Theory]
    [InlineData("org")]
    [InlineData("church")]
    [InlineData("contact")]
    [InlineData("left-boundary")]
    [InlineData("duplicate")]
    [InlineData("truncated")]
    public async Task Reminder_BadSnapshotRejectsBeforeAnyReserve(string fault)
    {
        using var f = new Fixture();
        var item = await f.ItemAsync(Edge);
        var second = await f.ItemAsync(Edge.AddMinutes(-15));
        f.Due = fault switch
        {
            "org" => [item with { Scope = item.Scope with { OrganizationId = Guid.NewGuid() } }],
            "church" => [item with { Scope = item.Scope with { ChurchId = Guid.NewGuid() } }],
            "contact" => [item with { Scope = item.Scope with { ContactId = Guid.NewGuid() } }],
            "duplicate" => [item, item],
            "left-boundary" => [item, second],
            _ => [item]
        };
        f.HasMore = fault == "truncated";
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Job.DispatchSlotAsync(f.Scope, Edge, default));
        Assert.Empty(f.Sends);
        Assert.Empty(f.Rows);
    }

    /// <summary>原提醒鍵的正式教會、本人、事件及 UTC 時點各自入鍵，換教會和顯示名稱都不會影響其他人的結果。</summary>
    [Fact]
    public async Task Reminder_FormalKeysSeparateChurchPersonEventAndInstant()
    {
        using var f = new Fixture();
        var own = await f.ItemAsync(Edge);
        var differentTime = own.DueAtUtc.AddMinutes(1);
        var row = await f.EventAsync(CalendarEventType.Personal);
        var clock = new ChurchClock();
        var first = Assert.IsType<ReminderOccurrence>(ReminderPlanner.Plan(row, f.Recipient, clock, own.DueAtUtc));
        var later = Assert.IsType<ReminderOccurrence>(ReminderPlanner.Plan(row, f.Recipient, clock, differentTime));
        Assert.NotEqual(own.Id, first.Id);
        Assert.NotEqual(first.Id, later.Id);
        Assert.Equal(own.ReminderKey, (own with { Name = "顯示名稱" }).ReminderKey);
        var slot = new ReminderDeliveryKey(f.Scope, Edge);
        Assert.NotEqual(slot.GetBatchId(), (slot with { Scope = f.Scope with { ChurchId = Guid.NewGuid() } }).GetBatchId());
    }

    /// <summary>不明傳輸已保留時只能對帳原批次，稍後新增候選完全不讀，回復確認後也不重送。</summary>
    [Fact]
    public async Task Reminder_UnknownOnlyReconcilesOriginalBatch()
    {
        using var f = new Fixture { SendResult = ReminderGatewayOutcome.Unknown };
        var original = await f.ItemAsync(Edge);
        f.Due = [original];
        Assert.Equal(ReminderDispatchOutcome.ReconciliationRequired, await f.Job.DispatchSlotAsync(f.Scope, Edge, default));
        f.Due = [await f.ItemAsync(Edge)];
        f.ReadbackResult = ReminderGatewayOutcome.Accepted;
        Assert.Equal(ReminderDispatchOutcome.Sent, await f.Job.DispatchSlotAsync(f.Scope, Edge, default));
        var sent = Assert.Single(f.Sends);
        var reconciled = Assert.Single(f.Reconciliations);
        Assert.Equal(sent.Key.GetBatchId(), reconciled.Key.GetBatchId());
        Assert.Equal(original.Id, Assert.Single(reconciled.Occurrences).Id);
        Assert.Equal(1, f.ReadCalls);
    }

    /// <summary>真正傳輸例外保留原物件，下一次也只能查既有批次。提交確認後不受較晚 caller 取消干擾。</summary>
    [Fact]
    public async Task Reminder_FaultAndLateCancellationKeepReservation()
    {
        using var f = new Fixture();
        using var cancel = new CancellationTokenSource();
        var failure = new TimeoutException("Synthetic timeout");
        f.Failure = failure;
        f.Due = [await f.ItemAsync(Edge)];
        Assert.Same(failure, await Assert.ThrowsAsync<TimeoutException>(() => f.Job.DispatchSlotAsync(f.Scope, Edge, default)));
        f.ReadbackResult = ReminderGatewayOutcome.Accepted;
        f.AfterGateway = cancel.Cancel;
        Assert.Equal(ReminderDispatchOutcome.Sent, await f.Job.DispatchSlotAsync(f.Scope, Edge, cancel.Token));
        Assert.Single(f.Sends);
        Assert.Single(f.Reconciliations);
        Assert.Equal(ReminderReservationState.Sent, Assert.Single(f.Rows).Value.State);
    }

    /// <summary>已取消的執行不讀來源，未來以及未與十五分鐘邊界對齊的工作都拒絕。</summary>
    [Fact]
    public async Task Reminder_InvalidSlotsAndCallerCancellationDoNotLoad()
    {
        using var f = new Fixture();
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Job.DispatchSlotAsync(f.Scope, Edge, stop.Token));
        await Assert.ThrowsAsync<ArgumentException>(() => f.Job.DispatchSlotAsync(f.Scope, Edge.AddSeconds(1), default));
        await Assert.ThrowsAsync<ArgumentException>(() => f.Job.DispatchSlotAsync(f.Scope, Edge.AddMinutes(15), default));
        Assert.Equal(0, f.ReadCalls);
    }

    /// <summary>停課不等一般時段、不看個人偏好，原正式事件同一提交時間只一次與 F5 正式派送。</summary>
    [Fact]
    public async Task Calendar_Cancellation_ImmediateAndMandatory()
    {
        using var f = new Fixture();
        var notice = new CancellationNotice(new ChurchClock(f), f.Job);
        var row = await f.EventAsync(CalendarEventType.CancellationNotice);
        var nonAligned = Edge.AddSeconds(-14);
        var recipient = f.Recipient with { Enabled = false };
        Assert.Equal(ReminderDispatchOutcome.Sent, await notice.DispatchAsync(row, recipient, nonAligned, default));
        Assert.Equal(ReminderDispatchOutcome.Sent, await notice.DispatchAsync(row, recipient, nonAligned, default));
        Assert.Empty(f.Due);
        var sent = Assert.Single(f.Sends);
        Assert.Equal(nonAligned, sent.Key.ThroughUtc);
        var item = Assert.Single(sent.Occurrences);
        Assert.Equal(nonAligned, item.DueAtUtc);
        Assert.True(item.IsMandatory);
        Assert.Equal(row.Id, sent.Key.ImmediateEventId);
        Assert.Equal(0, f.ReadCalls);
    }

    /// <summary>同一正式停課來源若以另一時間重播，批次 ID 維持不變，時間衝突不形成第二次發送。</summary>
    [Fact]
    public async Task Calendar_CancellationCannotChangeOriginalDispatchInstant()
    {
        using var f = new Fixture();
        var notice = new CancellationNotice(new ChurchClock(f), f.Job);
        var row = await f.EventAsync(CalendarEventType.CancellationNotice);
        Assert.Equal(ReminderDispatchOutcome.Sent, await notice.DispatchAsync(row, f.Recipient, Edge.AddSeconds(-10), default));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => notice.DispatchAsync(row, f.Recipient, Edge.AddSeconds(-5), default));
        Assert.Single(f.Sends);
        Assert.Single(f.Rows);
    }

    /// <summary>停課忽略偏好但仍驗原公私受眾及教會，沒有授權或錯教會都不能送出。</summary>
    [Fact]
    public async Task Calendar_CancellationStillRequiresAuthority()
    {
        using var f = new Fixture();
        var notice = new CancellationNotice(new ChurchClock(f), f.Job);
        var row = await f.EventAsync(CalendarEventType.CancellationNotice);
        Assert.Equal(ReminderDispatchOutcome.NoWork,
            await notice.DispatchAsync(row, f.Recipient with { Authorized = false }, Edge, default));
        await Assert.ThrowsAsync<ArgumentException>(() => notice.DispatchAsync(row,
            f.Recipient with { Scope = f.Scope with { ChurchId = Guid.NewGuid() } }, Edge, default));
        Assert.Empty(f.Sends);
    }

    /// <summary>每案持有一份有界正式事件及傳輸模擬。不連線，Dispose 清除僅屬本案的合成資料。</summary>
    private sealed class Fixture : IReminderDeliveryStore, IReminderDeliveryGateway, IClock, IDisposable
    {
        private readonly InMemoryCalendarStore events = new(12);

        public Fixture()
        {
            Scope = new CalendarScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Asia/Taipei");
            Recipient = new ReminderRecipient(Scope, true, true);
            Job = new ReminderDispatchJob(new ChurchClock(this), this, this);
        }

        public CalendarScope Scope { get; }
        public ReminderRecipient Recipient { get; }
        public ReminderDispatchJob Job { get; }
        public DateTimeOffset UtcNow => Edge;
        public IReadOnlyList<ReminderOccurrence> Due { get; set; } = [];
        public bool HasMore { get; set; }
        public int ReadCalls { get; private set; }
        public List<ReminderDeliveryBatch> Sends { get; } = [];
        public List<ReminderDeliveryBatch> Reconciliations { get; } = [];
        public Dictionary<Guid, ReminderReservation> Rows { get; } = [];
        public ReminderGatewayOutcome SendResult { get; set; } = ReminderGatewayOutcome.Accepted;
        public ReminderGatewayOutcome ReadbackResult { get; set; } = ReminderGatewayOutcome.Unknown;
        public Exception? Failure { get; set; }
        public Action? AfterGateway { get; set; }

        public async Task<CalendarEventSnapshot> EventAsync(CalendarEventType type, DateTime? time = null)
        {
            var start = time ?? new DateTime(2026, 12, 13, 10, 0, 0);
            var source = new CalendarSource(type == CalendarEventType.CancellationNotice ? CalendarSourceKind.CourseSession
                : CalendarSourceKind.Manual, Guid.NewGuid());
            var change = new CalendarEventChange(Scope, source, type, CalendarAudience.Self,
                "同名活動", new LocalDateTimeOfChurch(start, Scope.IanaTimeZoneId),
                new LocalDateTimeOfChurch(start.AddHours(1), Scope.IanaTimeZoneId), 1, CalendarEventStatus.Scheduled);
            var result = await events.ApplyAsync(change, default);
            return Assert.Single(events.ReadOwnEvents(Scope), row => row.Id == result.Id);
        }

        public async Task<ReminderOccurrence> ItemAsync(DateTimeOffset due) =>
            Assert.IsType<ReminderOccurrence>(ReminderPlanner.Plan(await EventAsync(CalendarEventType.Personal),
                Recipient, new ChurchClock(), due));

        public ValueTask<ReminderDueSnapshot> ReadDueAsync(CalendarScope scope, DateTimeOffset afterUtc,
            DateTimeOffset throughUtc, int maximum, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            ReadCalls++;
            Assert.Equal(Scope, scope);
            Assert.Equal(throughUtc.AddMinutes(-15), afterUtc);
            Assert.InRange(maximum, 1, 200);
            return new ValueTask<ReminderDueSnapshot>(new ReminderDueSnapshot(scope, throughUtc, Due, HasMore));
        }

        public ValueTask<ReminderReservation?> FindAsync(ReminderDeliveryKey key, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return new ValueTask<ReminderReservation?>(Rows.TryGetValue(key.GetBatchId(), out var row) ? row with { Created = false } : null);
        }

        public ValueTask<ReminderReservation> ReserveAsync(ReminderDeliveryBatch batch, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var id = batch.Key.GetBatchId();
            if (Rows.TryGetValue(id, out var prior))
                return new ValueTask<ReminderReservation>(prior with { Created = false });
            Assert.True(Rows.Count < 8);
            var row = new ReminderReservation(batch, ReminderReservationState.Pending, true);
            Rows.Add(id, row);
            return new ValueTask<ReminderReservation>(row);
        }

        public ValueTask CompleteAsync(ReminderDeliveryKey key, ReminderReservationState state, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var id = key.GetBatchId();
            Rows[id] = Rows[id] with { State = state, Created = false };
            return default;
        }

        public ValueTask<ReminderGatewayOutcome> SendAsync(ReminderDeliveryBatch batch, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.True(Sends.Count < 8);
            Sends.Add(batch);
            if (Failure is { } error) return new ValueTask<ReminderGatewayOutcome>(Task.FromException<ReminderGatewayOutcome>(error));
            AfterGateway?.Invoke();
            return new ValueTask<ReminderGatewayOutcome>(SendResult);
        }

        public ValueTask<ReminderGatewayOutcome> ReconcileAsync(ReminderDeliveryBatch batch, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.True(Reconciliations.Count < 8);
            Reconciliations.Add(batch);
            AfterGateway?.Invoke();
            return new ValueTask<ReminderGatewayOutcome>(ReadbackResult);
        }

        public void Dispose()
        {
            events.Dispose();
            Sends.Clear();
            Reconciliations.Clear();
            Rows.Clear();
        }
    }
}
