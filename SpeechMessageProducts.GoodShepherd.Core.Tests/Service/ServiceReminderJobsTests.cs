/*
檔案整體說明
目的與定位：離線驗證 G3-3 催覆期次與原意圖，供既有 F4/F5 ownership 介接。
主要功能與流程：使用固定 UTC、台北與倫敦時區，測試正式邀請的催覆壓縮、跨日和夏令時間，注入已回覆、
未核對、不同聯絡人及未知送達。斷言最多兩期、穩定正式鍵、未知仍由原 owner 查證。
使用邊界與維護：所有資料及 fake 屬本案，沒有 SDK、F4 SQL、HTTP 或背景工作。測試以 using 清除 CTS，
測試 owner 的有限資料只存在本案，所有派送委派都 await 完成，不宣稱實機通知已送達。
*/
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Calendar;
using SpeechMessageProducts.GoodShepherd.Core.Service;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Service;

/// <summary>保護原邀請、原受眾、最多兩期及教會已核定時區的催覆契約。</summary>
public sealed class ServiceReminderJobsTests
{
    private static readonly DateTimeOffset Opened = new(2026, 12, 31, 16, 0, 0, TimeSpan.Zero);

    /// <summary>邀請仍待覆時只計算正式第 3 及第 6 期，而且近跨年也沿教會當地期次。</summary>
    [Fact]
    public void Service_ReminderAtMostTwice()
    {
        var invite = Invitation();
        var plans = ServiceReminderJobs.Plan(invite, new ChurchClock(), default);
        Assert.Equal(new[] { Opened.AddDays(3), Opened.AddDays(6) }, plans.Select(x => x.DueAtUtc));
        Assert.Equal(new[] { ServiceNoticeKind.FirstReminder, ServiceNoticeKind.SecondReminder },
            plans.Select(x => x.Key.Kind));
        Assert.NotEqual(plans[0].Key.GetEventId(), plans[1].Key.GetEventId());
        Assert.All(plans, x =>
        {
            Assert.Equal(invite.Person, x.Key.Person);
            Assert.Equal(invite.InvitationId, x.Key.SourceId);
            Assert.Empty(x.Roster);
        });
    }

    /// <summary>有效窗口四天又十六小時，依 3/7 和 6/7 等比得到兩天及四天，兩期都早於期限。</summary>
    [Fact]
    public void Service_LessThan7Days_CompressedReminder()
    {
        var invite = Invitation() with { ExpiresAtUtc = Opened.AddHours(112) };
        var plans = ServiceReminderJobs.Plan(invite, new ChurchClock(), default);
        Assert.Equal(new[] { Opened.AddHours(48), Opened.AddHours(96) }, plans.Select(x => x.DueAtUtc));
        Assert.All(plans, plan => Assert.True(plan.DueAtUtc < invite.ExpiresAtUtc));
    }

    /// <summary>若服事開始早於邀請期限，以服事瞬間作上限，兩期都不能發到排班已開始之後。</summary>
    [Fact]
    public void Service_ServiceStartsBeforeInvitationExpiryCapsTheWindow()
    {
        var invite = Invitation() with { ServiceStartsAtUtc = Opened.AddHours(112) };
        var plans = ServiceReminderJobs.Plan(invite, new ChurchClock(), default);
        Assert.Equal(new[] { Opened.AddHours(48), Opened.AddHours(96) }, plans.Select(x => x.DueAtUtc));
        Assert.All(plans, plan => Assert.True(plan.DueAtUtc < invite.ServiceStartsAtUtc));
    }

    /// <summary>越過夏令切換的正常期限保持本地邀約牆上時間，不假設第 3 天就是 72 小時後。</summary>
    [Fact]
    public void Service_ReminderKeepsLocalClockAcrossDaylightSaving()
    {
        var issue = new DateTimeOffset(2027, 3, 26, 10, 0, 0, TimeSpan.Zero);
        var invite = Invitation() with
        {
            Person = Invitation().Person with { IanaTimeZoneId = "Europe/London" },
            IssuedAtUtc = issue,
            ExpiresAtUtc = issue.AddDays(9),
            ServiceStartsAtUtc = issue.AddDays(10)
        };
        var plans = ServiceReminderJobs.Plan(invite, new ChurchClock(), default);
        Assert.Equal(issue.AddDays(3).AddHours(-1), plans[0].DueAtUtc);
        Assert.Equal(issue.AddDays(6).AddHours(-1), plans[1].DueAtUtc);
    }

    /// <summary>同教會換人或換邀請都是獨立事件，跨教會、跨組織的原事件鍵不可能互相覆蓋。</summary>
    [Fact]
    public void Service_ReminderIdentityScopesBothPersonAndInvitation()
    {
        var source = ServiceReminderJobs.Plan(Invitation(), new ChurchClock(), default)[0].Key;
        var keys = new[]
        {
            source,
            source with { SourceId = Guid.NewGuid() },
            source with { Person = source.Person with { OrganizationId = Guid.NewGuid() } },
            source with { Person = source.Person with { ChurchId = Guid.NewGuid() } },
            source with { Person = source.Person with { ContactId = Guid.NewGuid() } }
        };
        Assert.Equal(keys.Length, keys.Select(key => key.GetEventId()).Distinct().Count());
    }

    /// <summary>失效邀請與取消不產候選，錯時間及缺正式識別使整個規劃拒絕。</summary>
    [Fact]
    public void Service_OnlyCurrentAuthorizedPendingInvitationPlansReminder()
    {
        var clock = new ChurchClock();
        var invite = Invitation();
        Assert.Empty(ServiceReminderJobs.Plan(invite with { IsCurrentPending = false }, clock, default));
        Assert.Empty(ServiceReminderJobs.Plan(invite with { Authorized = false }, clock, default));
        Assert.Throws<ArgumentException>(() => ServiceReminderJobs.Plan(invite with { SlotId = Guid.Empty }, clock, default));
        Assert.Throws<ArgumentException>(() => ServiceReminderJobs.Plan(invite with { ExpiresAtUtc = Opened }, clock, default));
        Assert.Throws<ArgumentException>(() => ServiceReminderJobs.Plan(
            invite with { Person = invite.Person with { IanaTimeZoneId = "Taipei Standard Time" } }, clock, default));
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => ServiceReminderJobs.Plan(invite, clock, stop.Token));
    }

    /// <summary>執行未知後用同一事件及同一受眾委派原 owner 查證，且不會在到期後新派送。</summary>
    [Fact]
    public async Task Service_ReminderUnknownStaysOnOriginalDelivery()
    {
        var invite = Invitation();
        var owner = new Owner();
        Assert.Equal(ServiceNoticeOutcome.NoWork, await ServiceReminderJobs.DispatchAsync(invite,
            ServiceNoticeKind.FirstReminder, new ChurchClock(new FixedClock(Opened)), owner, default));
        Assert.Empty(owner.Events);
        var due = new ChurchClock(new FixedClock(Opened.AddDays(3)));
        Assert.Equal(ServiceNoticeOutcome.ReconciliationRequired,
            await ServiceReminderJobs.DispatchAsync(invite, ServiceNoticeKind.FirstReminder, due, owner, default));
        Assert.Equal(ServiceNoticeOutcome.Accepted,
            await ServiceReminderJobs.DispatchAsync(invite, ServiceNoticeKind.FirstReminder, due, owner, default));
        Assert.Equal(2, owner.Events.Count);
        Assert.Equal(owner.Events[0], owner.Events[1]);
        Assert.Equal(1, owner.NewOperations);
        var expired = new ChurchClock(new FixedClock(invite.ExpiresAtUtc));
        Assert.Equal(ServiceNoticeOutcome.NoWork,
            await ServiceReminderJobs.DispatchAsync(invite, ServiceNoticeKind.SecondReminder, expired, owner, default));
        Assert.Equal(2, owner.Events.Count);
    }

    /// <summary>每個測試建立完整正式邀請和原當事人，並用已知 UTC 期限。</summary>
    private static ServiceReminderInvitation Invitation() =>
        new(new CalendarScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Asia/Taipei"),
            Guid.NewGuid(), Guid.NewGuid(), Opened, Opened.AddDays(8), Opened.AddDays(10), 1, true, true);

    /// <summary>借用指定 UTC 的純值時鐘，不擁有回呼、計時器或資源。</summary>
    private sealed class FixedClock(DateTimeOffset instant) : IClock
    {
        /// <summary>固定合成瞬間。</summary>
        public DateTimeOffset UtcNow => instant;
    }

    /// <summary>每個測試擁有的有限派送替身。第一個原事件占用後回未知，後續只以原鍵查證。</summary>
    private sealed class Owner : IServiceNotificationOwner
    {
        /// <summary>該測試的有界呼叫鍵，測試完成便釋放。</summary>
        public List<ServiceNotificationKey> Events { get; } = [];
        /// <summary>首次保留的運輸數。</summary>
        public int NewOperations { get; private set; }

        /// <summary>模擬固定鍵防重，已保留者查原結果。</summary>
        public Task<ServiceNoticeOutcome> DeliverOrReadBackAsync(ServiceNotificationIntent intent, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.True(Events.Count < 4);
            var exists = Events.Contains(intent.Key);
            Events.Add(intent.Key);
            if (exists) return Task.FromResult(ServiceNoticeOutcome.Accepted);
            NewOperations++;
            return Task.FromResult(ServiceNoticeOutcome.ReconciliationRequired);
        }
    }
}
