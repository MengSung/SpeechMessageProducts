/*
檔案整體說明
目的與定位：驗證 G2-3 的 F4 單教會工作鍵與原定台北週一時刻。
主要功能與流程：用合成時鐘及 F4 記錄器測同輪重送同鍵、不同教會及週分離、錯時間或取消零提交，並注入 F4 儲存故障驗證原始例外向上傳遞且重試維持同一冪等鍵。
使用邊界與維護：資料、時鐘、取消及紀錄器屬每個案例。替身只保存少量固定工作純值，測試結束沒有
計時器、工作程序、平台資料庫、D365 或 LINE 資源；試驗只證明排程命令與業務鍵。
*/
using System.IO;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Care;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Care;

/// <summary>保護原定期次不受實際執行時間或另一教會的排程影響。</summary>
public sealed class CareDetectionScheduleTests
{
    /// <summary>同一期次重送固定工作鍵，不同教會和不同週各有自己的 F4 鍵。</summary>
    [Fact]
    public async Task WeeklyDetection_RetainsTheOriginalMondayAndTenantKey()
    {
        var owner = new ScheduleCapture();
        var organization = Guid.NewGuid();
        var first = new JobScope("GoodShepherd2", organization, Guid.NewGuid());
        var second = first with { TenantId = Guid.NewGuid() };
        var trigger = new DateTimeOffset(2026, 12, 6, 22, 0, 0, TimeSpan.Zero);
        var scheduler = new CareDetectionSchedule(organization, new ChurchClock(owner), owner);
        await scheduler.ScheduleAsync(first, trigger, default);
        await scheduler.ScheduleAsync(first, trigger.ToOffset(TimeSpan.FromHours(8)), default);
        await scheduler.ScheduleAsync(second, trigger, default);
        await scheduler.ScheduleAsync(first, trigger.AddDays(7), default);

        Assert.Equal(owner.Items[0], owner.Items[1]);
        Assert.Equal(3, owner.Items.Select(item => item.Key).Distinct().Count());
        Assert.Equal(first, owner.Items[0].Scope);
        Assert.Equal(second, owner.Items[2].Scope);
        Assert.Equal(trigger, owner.Items[0].UtcTime);
        Assert.Equal("""{"scheduledForUtc":"2026-12-06T22:00:00.0000000Z"}""", owner.Items[0].Payload);
        Assert.All(owner.Items, item => Assert.Equal("care-detection", item.Key.Name));
    }

    /// <summary>組織、教會、時間或取消不相符都在交給權威排程器前拒絕。</summary>
    [Fact]
    public async Task WeeklyDetection_BadScopeOrInstantDoesNotSchedule()
    {
        var owner = new ScheduleCapture();
        var organization = Guid.NewGuid();
        var scope = new JobScope("GoodShepherd2", organization, Guid.NewGuid());
        var trigger = new DateTimeOffset(2026, 12, 6, 22, 0, 0, TimeSpan.Zero);
        var scheduler = new CareDetectionSchedule(organization, new ChurchClock(owner), owner);
        await Assert.ThrowsAsync<ArgumentException>(() => scheduler.ScheduleAsync(scope with { TenantId = null }, trigger, default));
        await Assert.ThrowsAsync<ArgumentException>(() => scheduler.ScheduleAsync(scope with { OrganizationId = Guid.NewGuid() }, trigger, default));
        await Assert.ThrowsAsync<ArgumentException>(() => scheduler.ScheduleAsync(scope, trigger.AddMinutes(1), default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scheduler.ScheduleAsync(scope, trigger, new CancellationToken(true)));
        Assert.Empty(owner.Items);
    }

    /// <summary>F4 工作登記失敗必須原樣回傳且不可被記憶體替代；後續重試仍用相同期次鍵。</summary>
    [Fact]
    public async Task WeeklyDetection_SchedulerFailureRemainsVisibleForSameIdempotencyKeyRetry()
    {
        var owner = new ScheduleCapture();
        var organization = Guid.NewGuid();
        var scope = new JobScope("GoodShepherd2", organization, Guid.NewGuid());
        var trigger = new DateTimeOffset(2026, 12, 6, 22, 0, 0, TimeSpan.Zero);
        var scheduler = new CareDetectionSchedule(organization, new ChurchClock(owner), owner);
        owner.Failure = new IOException("合成 F4 儲存失敗");

        var observed = await Assert.ThrowsAsync<IOException>(() => scheduler.ScheduleAsync(scope, trigger, default));

        Assert.Same(owner.Failure, observed);
        Assert.Single(owner.Items);
        owner.Failure = null;
        await scheduler.ScheduleAsync(scope, trigger, default);

        Assert.Equal(2, owner.Items.Count);
        Assert.Equal(owner.Items[0].Key, owner.Items[1].Key);
        Assert.Equal(owner.Items[0].Scope, owner.Items[1].Scope);
        Assert.Equal(owner.Items[0].Payload, owner.Items[1].Payload);
    }

    /// <summary>案例唯一純值紀錄器，沒有資料庫或工作執行 owner。</summary>
    private sealed class ScheduleCapture : IJobScheduler, IClock
    {
        /// <summary>固定時鐘，週期計算不使用實驗機時間。</summary>
        public DateTimeOffset UtcNow { get; } = new(2026, 12, 6, 0, 0, 0, TimeSpan.Zero);
        /// <summary>確認單次端點使用精確期次與範圍。</summary>
        public List<(JobKey Key, DateTimeOffset UtcTime, JobScope Scope, string Payload)> Items { get; } = [];

        /// <summary>注入單次持久排程故障，測試不得把失敗轉成記憶體排程成功。</summary>
        public Exception? Failure { get; set; }

        /// <summary>保留此測試當次確認的 F4 候選，沒有副作用。</summary>
        public Task ScheduleAsync(JobKey key, DateTimeOffset runAtUtc, JobScope scope, string payloadJson, CancellationToken ct)
        {
            Items.Add((key, runAtUtc, scope, payloadJson));
            if (Failure is { } failure)
                return Task.FromException(failure);
            return Task.CompletedTask;
        }

        /// <summary>傳靜態週期本文會丟失原期次，故此測試拒絕該路徑。</summary>
        public Task ScheduleRecurringAsync(JobKey key, string cron, string timeZoneId, JobScope scope, string payloadJson,
            CancellationToken ct) => throw new InvalidOperationException("不可改用沒有原期次的週期本文。");

        /// <summary>排程不改寫或取消別人原期次。</summary>
        public Task CancelAsync(JobKey key, CancellationToken ct) => throw new InvalidOperationException("不可取消其他期次。");
    }
}
