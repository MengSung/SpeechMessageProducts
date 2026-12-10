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

    /// <summary>固定時鐘在沿用的台北週六午夜前後各記一筆。Caller 僅可交範圍與聚會，週鍵由時鐘取得。</summary>
    [Fact]
    public async Task Attend_WeekKeyServerSide()
    {
        var store = new InMemoryAttendanceStore(8);
        var scope = new AttendanceScope(Guid.NewGuid(), Guid.NewGuid());
        var contact = Guid.NewGuid();
        var first = new CheckInService(new ChurchClock(new Clock("2026-12-04T15:59:59+00:00")), store);
        var second = new CheckInService(new ChurchClock(new Clock("2026-12-04T16:00:00+00:00")), store);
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

    /// <summary>兩週窗口以既有週六換週、週日作鍵。未來與三週前均不交代登交易。</summary>
    [Theory]
    [InlineData(2026, 11, 15, false)]
    [InlineData(2026, 11, 22, true)]
    [InlineData(2026, 12, 6, true)]
    [InlineData(2026, 12, 13, false)]
    public async Task Proxy_BackfillOver2Weeks_Rejected(int year, int month, int day, bool allowed)
    {
        var scope = new AttendanceScope(Guid.NewGuid(), Guid.NewGuid());
        var contact = Guid.NewGuid();
        var group = Guid.NewGuid();
        var leader = Guid.NewGuid();
        var week = new DateTime(year, month, day);
        var writer = new ProxyWriter(leader, scope, contact, group, week);
        var service = new ProxyAttendanceService(new ChurchClock(new Clock("2026-12-05T00:00:00+00:00")), writer);
        Assert.Equal(allowed, await service.TryBackfillAsync(scope, "1234", leader, contact, group, week, default));
        Assert.Equal(allowed ? 1 : 0, writer.Calls);
    }

    /// <summary>代登交易 writer 必須收到部署核定的 Messaging Channel，才能於提交時 fence F6 範圍。</summary>
    [Fact]
    public void ProxyWriterContractCarriesMessagingChannelForCommitFence()
    {
        var method = typeof(IProxyAttendanceWriter).GetMethod(nameof(IProxyAttendanceWriter.TryRecordAsync));
        Assert.NotNull(method);
        Assert.Contains(method!.GetParameters(), parameter => parameter.ParameterType == typeof(string));
    }

    /// <summary>部署 Channel 格式無效時拒絕代登，避免以非核定租戶範圍呼叫交易 writer。</summary>
    [Fact]
    public async Task Proxy_BackfillRejectsInvalidMessagingChannelBeforeWriter()
    {
        var scope = new AttendanceScope(Guid.NewGuid(), Guid.NewGuid());
        var writer = new ProxyWriter(Guid.NewGuid(), scope, Guid.NewGuid(), Guid.NewGuid(), new DateTime(2026, 12, 6));
        var service = new ProxyAttendanceService(new ChurchClock(new Clock("2026-12-05T00:00:00+00:00")), writer);

        await Assert.ThrowsAsync<ArgumentException>(() => service.TryBackfillAsync(
            scope, "1234/other", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), new DateTime(2026, 12, 6), default));

        Assert.Equal(0, writer.Calls);
    }

    /// <summary>將一筆合法第十一節留在候選，並拒絕重複正式 ID。樣本沒有經文文字或外部資料。</summary>
    [Fact]
    public void VersePicker_ExcludesRecentTen()
    {
        var ids = Enumerable.Range(0, 11).Select(_ => Guid.NewGuid()).ToArray();
        Assert.Equal(ids[10], VersePicker.Pick(ids, ids.Take(10).ToArray(), 0));
        Assert.Null(VersePicker.Pick(ids.Take(10).ToArray(), ids.Take(10).ToArray(), 0));
        Assert.Throws<InvalidOperationException>(() => VersePicker.Pick([ids[0], ids[0]], [], 0));
    }

    /// <summary>每案持有一個代登交易替身，只核對接點，無 SDK、共用快取或背景工作。</summary>
    private sealed class ProxyWriter(Guid leader, AttendanceScope scope, Guid contact, Guid group, DateTime week)
        : IProxyAttendanceWriter
    {
        /// <summary>呼叫次數可驗證窗口外沒有接觸寫入。</summary>
        public int Calls { get; private set; }

        /// <summary>核對已核身的小組長及正式候選，測試由替身回報已提交。</summary>
        public Task<bool> TryRecordAsync(string channelId, Guid leaderId, AttendanceRecord record,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.Equal("1234", channelId);
            Assert.Equal(leader, leaderId);
            Assert.Equal(scope, record.Scope);
            Assert.Equal(contact, record.ContactId);
            Assert.Equal(group, record.GroupId);
            Assert.Equal(week, record.LocalSunday);
            Assert.Equal(AttendanceMeeting.SmallGroup, record.Meeting);
            Calls++;
            return Task.FromResult(true);
        }
    }

    /// <summary>重送跨過整十分鐘刻度時仍去重，兩教會可各自提交，窗口過去可建立新事件。</summary>
    [Fact]
    public async Task Prayer_Resubmit10Min_Deduped()
    {
        var organization = Guid.NewGuid();
        var church = new AttendanceScope(organization, Guid.NewGuid());
        var other = new AttendanceScope(organization, Guid.NewGuid());
        var contact = Guid.NewGuid();
        var memory = new PrayerWriter();
        var first = new PrayerService(new ChurchClock(new Clock("2026-12-06T00:09:59+00:00")), memory);
        var second = new PrayerService(new ChurchClock(new Clock("2026-12-06T00:10:01+00:00")), memory);
        var next = new PrayerService(new ChurchClock(new Clock("2026-12-06T00:20:00+00:00")), memory);
        var lineUserId = "U" + new string('a', 32);
        var firstOrigin = PrayerSubmissionOrigin.FromWebhook(organization, "1234", lineUserId, "event-first");
        var replayOrigin = PrayerSubmissionOrigin.FromWebhook(organization, "1234", lineUserId, "event-replay");
        var otherChurchOrigin = PrayerSubmissionOrigin.FromWebhook(organization, "1234", lineUserId, "event-other-church");
        var laterOrigin = PrayerSubmissionOrigin.FromWebhook(organization, "1234", lineUserId, "event-later");
        Assert.True(await first.SubmitAsync(church, contact, firstOrigin, "合成代禱文字", default));
        Assert.False(await second.SubmitAsync(church, contact, replayOrigin, "合成代禱文字", default));
        Assert.True(await second.SubmitAsync(other, contact, otherChurchOrigin, "合成代禱文字", default));
        Assert.False(await next.SubmitAsync(church, contact, firstOrigin, "合成代禱文字", default));
        Assert.True(await next.SubmitAsync(church, contact, laterOrigin, "合成代禱文字", default));
        Assert.Equal(3, memory.Count);
    }

    /// <summary>同一原 webhook 作業鍵若在重送時映射到另一教會，writer 必須拒絕而不能建立跨範圍副本。</summary>
    [Fact]
    public async Task Prayer_OriginalWebhookOperationCannotMoveToAnotherChurch()
    {
        var organization = Guid.NewGuid();
        var church = new AttendanceScope(organization, Guid.NewGuid());
        var otherChurch = new AttendanceScope(organization, Guid.NewGuid());
        var contact = Guid.NewGuid();
        var origin = PrayerSubmissionOrigin.FromWebhook(organization, "1234", "U" + new string('a', 32), "event-scope-drift");
        var writer = new PrayerWriter();
        var service = new PrayerService(new ChurchClock(new Clock("2026-12-06T00:09:59+00:00")), writer);

        Assert.True(await service.SubmitAsync(church, contact, origin, "合成代禱文字", default));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SubmitAsync(otherChurch, contact, origin, "合成代禱文字", default));

        Assert.Equal(1, writer.Count);
    }

    /// <summary>測試擁有的有限交易替身，只保存合成資料。單案鎖模擬原子匹配，無租約或跨測試資料。</summary>
    private sealed class PrayerWriter : IPrayerSubmissionWriter
    {
        private readonly object gate = new();
        private readonly List<PrayerSubmission> entries = [];

        /// <summary>單一測試 await 所有工作之後取得正式候選筆數。</summary>
        public int Count => entries.Count;

        /// <summary>以原操作鍵及最近窗口查位置相符的原意圖，已知重送不更新時間。</summary>
        public Task<bool> TrySubmitAsync(PrayerSubmission submission, DateTimeOffset replayFromUtc, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (gate)
            {
                var original = entries.SingleOrDefault(item => item.OperationId == submission.OperationId);
                if (original is not null)
                {
                    if (original.Scope != submission.Scope || original.ContactId != submission.ContactId ||
                        original.Body != submission.Body || original.Origin != submission.Origin)
                        throw new InvalidOperationException("代禱原作業的來源或範圍已改變。");
                    return Task.FromResult(false);
                }
                if (entries.Any(item => item.Scope == submission.Scope && item.ContactId == submission.ContactId &&
                    item.Body == submission.Body && item.SubmittedAtUtc >= replayFromUtc))
                    return Task.FromResult(false);
                entries.Add(submission);
                return Task.FromResult(true);
            }
        }
    }

    /// <summary>案例持有不可變 UTC 快照供共用教會時鐘轉換，沒有可釋放資源或可變全域測試資料。</summary>
    private sealed class Clock(string instant) : IClock
    {
        /// <summary>回傳此案例唯一瞬間，與系統時間無關。</summary>
        public DateTimeOffset UtcNow { get; } = DateTimeOffset.Parse(instant, System.Globalization.CultureInfo.InvariantCulture);
    }
}
