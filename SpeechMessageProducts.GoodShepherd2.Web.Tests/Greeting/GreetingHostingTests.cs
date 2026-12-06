/*
檔案整體說明
目的與定位：驗證 G2-4 祝福規劃接到 F4 時保留台北期次和逐教會範圍，測試固定的排程接點。
主要功能與流程：合成時鐘、正式分頁與工作紀錄器依次重播台北 03:00、同日兩教會、前頁游標衝突、錯置工作、
遲到及取消。斷言原 UTC、F4 唯一鍵及資料範圍，任何附件或實際資料來源都不在此處執行。
使用邊界與維護：每個案例唯一持有有界的純值替身，不共用身分與工作。工作期滿後沒有通知、計時器、連線或待處理程序。
固定資料只為驗證排程，不代表 F4 資料庫、D365、有效綁定或 LINE 發送已驗。
*/
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Greeting;
using SpeechMessageProducts.GoodShepherd2.Web.Greeting;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Greeting;

/// <summary>保護規劃工作在同教會原定期次且僅向 F4 登記所驗證的候選。</summary>
public sealed class GreetingHostingTests
{
    private static readonly DateTimeOffset Scheduled = new(2026, 12, 6, 19, 0, 0, TimeSpan.Zero);
    private static readonly DateTime Birthday = new(1970, 12, 8);

    /// <summary>同一教會同日重送沿用先前鍵，不同教會持有不同週期與候選鍵，候選不帶原出生日期。</summary>
    [Fact]
    public async Task Greeting_PlanKeepsOriginalDayAndTenantPartition()
    {
        var fixture = new ScheduleCapture(Scheduled.AddMinutes(1));
        var first = fixture.Scope;
        var second = first with { TenantId = Guid.NewGuid() };
        var contact = Guid.NewGuid();
        foreach (var scope in new[] { first, first, second })
        {
            var partition = new GreetingScope(scope.OrganizationId, scope.TenantId!.Value);
            fixture.Pages.Enqueue(new GreetingPlanPage(partition, Scheduled, TimeSpan.FromHours(8),
                [new GreetingContact(partition, contact, Birthday, null)], false));
            await fixture.Handler.ExecuteAsync(scope, GreetingWorkPayload.Write(new GreetingPlanRequest(Scheduled)), default);
        }

        var plans = fixture.Jobs.Where(item => item.Key.Name == "greeting-plan").ToArray();
        var dispatches = fixture.Jobs.Where(item => item.Key.Name == "greeting-dispatch").ToArray();
        Assert.Equal(3, plans.Length);
        Assert.Equal(3, dispatches.Length);
        Assert.Equal(plans[0], plans[1]);
        Assert.Equal(dispatches[0], dispatches[1]);
        Assert.All(plans, plan => Assert.Equal(Scheduled.AddDays(1), plan.RunAt));
        Assert.NotEqual(plans[1].Key, plans[2].Key);
        Assert.NotEqual(dispatches[1].Key, dispatches[2].Key);
        Assert.Equal(first, dispatches[0].Scope);
        Assert.Equal(second, dispatches[2].Scope);
        Assert.All(dispatches, item =>
        {
            Assert.Equal(new DateTimeOffset(2026, 12, 8, 0, 0, 0, TimeSpan.Zero), item.RunAt);
            Assert.DoesNotContain("1970", item.Payload, StringComparison.Ordinal);
        });
    }

    /// <summary>第二頁游標若重複，該頁候選零登記，已登記前頁仍維持原鍵供重跑。</summary>
    [Fact]
    public async Task Greeting_PagingRequiresStrictlyForwardContactIds()
    {
        var fixture = new ScheduleCapture(Scheduled);
        var contact = new GreetingContact(fixture.Partition, Guid.NewGuid(), Birthday, null);
        fixture.Pages.Enqueue(new GreetingPlanPage(fixture.Partition, Scheduled, TimeSpan.FromHours(8), [contact], true));
        fixture.Pages.Enqueue(new GreetingPlanPage(fixture.Partition, Scheduled, TimeSpan.FromHours(8), [contact], false));

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Handler.ExecuteAsync(fixture.Scope,
            GreetingWorkPayload.Write(new GreetingPlanRequest(Scheduled)), default));
        Assert.Equal(new[] { Guid.Empty, contact.ContactId }, fixture.Cursors);
        Assert.Single(fixture.Jobs, item => item.Key.Name == "greeting-dispatch");
    }

    /// <summary>另一教會或半頁時不排派送，已有獨立次日排程仍可按期重查。</summary>
    [Fact]
    public async Task Greeting_ForeignPageCannotPublishCandidate()
    {
        var fixture = new ScheduleCapture(Scheduled);
        fixture.Pages.Enqueue(new GreetingPlanPage(fixture.Partition with { ChurchId = Guid.NewGuid() }, Scheduled,
            TimeSpan.FromHours(8), [], false));

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Handler.ExecuteAsync(fixture.Scope,
            GreetingWorkPayload.Write(new GreetingPlanRequest(Scheduled)), default));
        Assert.Equal("greeting-plan", Assert.Single(fixture.Jobs).Key.Name);
    }

    /// <summary>停機跨日後不重播已錯過的期次，也不重新計算舊候選，恢復最近未經過的台北 03:00。</summary>
    [Fact]
    public async Task Greeting_MissedDaysResumeAtNextScheduledBoundary()
    {
        var fixture = new ScheduleCapture(Scheduled.AddDays(5).AddMinutes(-5));
        await fixture.Handler.ExecuteAsync(fixture.Scope, GreetingWorkPayload.Write(new GreetingPlanRequest(Scheduled)), default);
        Assert.Empty(fixture.Cursors);
        Assert.Equal(Scheduled.AddDays(5), Assert.Single(fixture.Jobs).RunAt);
    }

    /// <summary>錯組織、額外欄位、錯定時與取消均拒絕在頁面權威及 F4 排程之前。</summary>
    [Fact]
    public async Task Greeting_InvalidJobDoesNotInvokeAuthority()
    {
        var fixture = new ScheduleCapture(Scheduled);
        var valid = GreetingWorkPayload.Write(new GreetingPlanRequest(Scheduled));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Handler.ExecuteAsync(
            fixture.Scope with { OrganizationId = Guid.NewGuid() }, valid, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Handler.ExecuteAsync(fixture.Scope,
            """{"scheduledUtc":"2026-12-06T19:00:00+00:00","other":true}""", default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Handler.ExecuteAsync(fixture.Scope,
            GreetingWorkPayload.Write(new GreetingPlanRequest(Scheduled.AddMinutes(1))), default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Handler.ExecuteAsync(fixture.Scope, valid,
            new CancellationToken(true)));
        Assert.Empty(fixture.Cursors);
        Assert.Empty(fixture.Jobs);
    }

    /// <summary>案例使用的合成排程及頁面來源。所有輸入與輸出只保留本案例的局部純值。</summary>
    private sealed class ScheduleCapture : IJobScheduler, IGreetingPlanAuthority, IClock
    {
        /// <summary>設定原伺服器時間且建成同一工作的唯一時鐘與排程替身。</summary>
        internal ScheduleCapture(DateTimeOffset now)
        {
            UtcNow = now;
            var clock = new ChurchClock(this);
            Handler = new GreetingPlanHandler(new GreetingPlanSchedule(Scope.OrganizationId, clock, this),
                clock, this, new GreetingPlanner(clock), this);
        }

        /// <summary>明確假時鐘，不借工作機或其他測試的時區。</summary>
        public DateTimeOffset UtcNow { get; }

        /// <summary>本案固定的 F4 組織與教會。</summary>
        internal JobScope Scope { get; } = new("GoodShepherd2", Guid.NewGuid(), Guid.NewGuid());

        /// <summary>供本案來源為同資料範圍建立替身頁。</summary>
        internal GreetingScope Partition => new(Scope.OrganizationId, Scope.TenantId!.Value);

        /// <summary>本案實際的規劃工作執行器。</summary>
        internal GreetingPlanHandler Handler { get; }

        /// <summary>只保存本案已登記的少量排程命令。</summary>
        internal List<(JobKey Key, DateTimeOffset RunAt, JobScope Scope, string Payload)> Jobs { get; } = [];

        /// <summary>預先指定權威分頁順序及故障。</summary>
        internal Queue<GreetingPlanPage> Pages { get; } = new();

        /// <summary>保存每次請求的正式游標，供斷言無隱藏重跑。</summary>
        internal List<Guid> Cursors { get; } = [];

        /// <summary>驗證請求仍用原時點及 500 筆限額，只回交本案準備的一頁。</summary>
        public Task<GreetingPlanPage?> ReadPageAsync(GreetingScope scope, DateTimeOffset scheduledUtc, Guid afterContactId,
            int maximumRows, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal(Scope.OrganizationId, scope.OrganizationId);
            Assert.Equal(Scheduled, scheduledUtc);
            Assert.Equal(500, maximumRows);
            Cursors.Add(afterContactId);
            return Task.FromResult<GreetingPlanPage?>(Pages.Dequeue());
        }

        /// <summary>保存原 UTC、工作 scope 及序列化本文。替身不會執行工作或留計時器。</summary>
        public Task ScheduleAsync(JobKey key, DateTimeOffset runAtUtc, JobScope scope, string payloadJson, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Jobs.Add((key, runAtUtc, scope, payloadJson));
            return Task.CompletedTask;
        }

        /// <summary>本契約以原期次一次性工作保存時間，不得以重複靜態本文代替。</summary>
        public Task ScheduleRecurringAsync(JobKey key, string cron, string timeZoneId, JobScope scope, string payloadJson,
            CancellationToken ct) => throw new InvalidOperationException("測試不接受沒有原期次的週期本文。");

        /// <summary>規劃期次不得取消其他教會或先前年度的任何工作。</summary>
        public Task CancelAsync(JobKey key, CancellationToken ct) => throw new InvalidOperationException("測試不接受取消原案。");
    }
}
