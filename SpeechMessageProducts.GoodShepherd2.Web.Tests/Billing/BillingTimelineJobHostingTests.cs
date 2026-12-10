/*
 * 檔案整體說明
 *
 * 目的與定位：保護 G4-1 F4 recovery／execution handler 對 D365 durable lease 的跨層排程契約。
 * 主要流程：用單案擁有的 fake store 與 scheduler 驗證 recovery 以原 job GUID／owner 排定固定 key，
 * scheduler 回覆遺失時將原 claim 釋放為可重領；execution 收到舊 owner 時不得呼叫帳務核心或 ack。
 * 使用邊界與維護：測試只覆蓋 Host handler 和 F4 API，不連 D365、F4 SQL、銀行、LINE 或建立新付款意圖。
 * 錯誤碼只能是固定安全值；同一業務 job key 重送，租約 owner 改變後舊本文必須失效。
 * 故障注入與決定性斷言：注入 scheduler IOException 與 stale claim null，斷言錯誤原樣傳遞、原 key 保留、
 * Retry 使用固定 `scheduler-unavailable` 並傳入有限上限，stale owner 不執行或確認。Fake 僅由各測試擁有，
 * 不啟動 Task、timer、queue 或可跨案例共用的可變狀態。
 */
using System.Text.Json;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Billing;
using SpeechMessageProducts.GoodShepherd2.Web.Billing;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Billing;

/// <summary>以短小純值替身驗證 G4-1 F4 recovery 與 stale execution fencing。</summary>
public sealed class BillingTimelineJobHostingTests
{
    private static readonly Guid Organization = D365TenantApplicationAccountLookup.TestOrganizationId;
    private static readonly Guid Church = Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa");
    private static readonly Guid Cycle = Guid.Parse("bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb");
    private static readonly Guid Job = Guid.Parse("cccccccc-cccc-4ccc-8ccc-cccccccccccc");
    private static readonly Guid Owner = Guid.Parse("dddddddd-dddd-4ddd-8ddd-dddddddddddd");
    private static readonly DateTimeOffset Due = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly BillingTenantScope Scope = new(Church, "Sinopac", "JesusTest");

    /// <summary>Recovery 僅排原 Job ID 與當次 lease owner；F4 key 和本文不得改變任何業務 scope。</summary>
    [Fact]
    public async Task Recovery_UsesOriginalJobKeyAndFencedOwnerPayload()
    {
        var claim = Claim();
        var store = new FakeStore([claim]);
        var scheduler = new RecordingScheduler();
        var recovery = new BillingTimelineJobRecovery(Options(), scheduler, store, TimeProvider.System, null!);

        await recovery.ExecuteAsync(new JobScope("GoodShepherd2", Organization, null), "{}", CancellationToken.None);

        var scheduled = Assert.Single(scheduler.Scheduled);
        Assert.Equal(new JobKey("GoodShepherd2", BillingTimelineJobHosting.ExecutionHandlerName, Job.ToString("N")),
            scheduled.Key);
        Assert.Equal(new JobScope("GoodShepherd2", Organization, Church), scheduled.Scope);
        Assert.Equal(new BillingTimelineJobPayload(Job, Owner), JsonSerializer.Deserialize<BillingTimelineJobPayload>(scheduled.Payload));
        Assert.Equal(32, store.LastMaximumCount);
        Assert.Equal(TimeSpan.FromMinutes(15), store.LastLeaseDuration);
        Assert.Equal(0, store.RetryCalls);
    }

    /// <summary>排程器失敗時原例外傳播，原 Claim 以固定代碼提前可重領，不會另建帳期或新商戶訂單。</summary>
    [Fact]
    public async Task Recovery_SchedulerFailure_ReleasesOriginalClaimAndRethrows()
    {
        var failure = new IOException("synthetic scheduler acknowledgement loss");
        var store = new FakeStore([Claim()]);
        var scheduler = new RecordingScheduler(failure);
        var recovery = new BillingTimelineJobRecovery(Options(), scheduler, store, TimeProvider.System, null!);

        var actual = await Assert.ThrowsAsync<IOException>(() => recovery.ExecuteAsync(
            new JobScope("GoodShepherd2", Organization, null), "{}", CancellationToken.None));

        Assert.Same(failure, actual);
        Assert.Equal(1, store.RetryCalls);
        Assert.Equal("scheduler-unavailable", store.RetryErrorCode);
        Assert.Equal(8, store.RetryMaximumAttempts);
        Assert.Equal(Job, store.RetriedClaim.Intent.Id);
    }

    /// <summary>已接手的舊 F4 本文讀回為 stale 時，不得呼叫 payment／D1 processor 或確認其他 worker 的 lease。</summary>
    [Fact]
    public async Task Execution_StaleOwner_ReturnsWithoutProcessingOrAcknowledging()
    {
        var store = new FakeStore([]) { ReadClaimResult = null };
        var execution = new BillingTimelineJobExecution(TimeProvider.System, store, null!, null!, null!);
        string payload = JsonSerializer.Serialize(new BillingTimelineJobPayload(Job, Owner));

        await execution.ExecuteAsync(new JobScope("GoodShepherd2", Organization, Church), payload, CancellationToken.None);

        Assert.Equal((Job, Owner), store.ReadClaimRequest);
        Assert.Equal(0, store.CompleteCalls);
        Assert.Equal(0, store.RetryCalls);
    }

    /// <summary>固定 F4 產品組織及核准測試組織的純組態。</summary>
    private static SchedulingOptions Options() => new("GoodShepherd2", Organization,
        "Server=synthetic.invalid;Database=GoodShepherd2;Integrated Security=true;Encrypt=true");

    /// <summary>製造固定 D1 claim；資料僅為單案不可變純值，不含任何外部 ID token。</summary>
    private static BillingTimelineJobClaim Claim() => new(
        new BillingJobIntent(Job, Scope, Cycle, BillingTimelineStage.Day1, Due, Guid.NewGuid()),
        Owner, Due.AddMinutes(15), 1, "synthetic-row-version");

    /// <summary>只記錄本案排程輸入，亦可明確注入 scheduler 接受回覆遺失。</summary>
    private sealed class RecordingScheduler(Exception? failure = null) : IJobScheduler
    {
        public List<(JobKey Key, DateTimeOffset RunAtUtc, JobScope Scope, string Payload)> Scheduled { get; } = [];

        public Task ScheduleAsync(JobKey key, DateTimeOffset runAtUtc, JobScope scope, string payloadJson,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Scheduled.Add((key, runAtUtc, scope, payloadJson));
            return failure is null ? Task.CompletedTask : Task.FromException(failure);
        }

        public Task ScheduleRecurringAsync(JobKey key, string cron, string timeZoneId, JobScope scope,
            string payloadJson, CancellationToken ct) => throw new NotSupportedException();

        public Task CancelAsync(JobKey key, CancellationToken ct) => throw new NotSupportedException();
    }

    /// <summary>單案可變計數替身，沒有跨案例狀態或持久外部資源。</summary>
    private sealed class FakeStore(IReadOnlyList<BillingTimelineJobClaim> claims) : IBillingTimelineJobStore
    {
        public int LastMaximumCount { get; private set; }
        public TimeSpan LastLeaseDuration { get; private set; }
        public int RetryCalls { get; private set; }
        public string? RetryErrorCode { get; private set; }
        public int RetryMaximumAttempts { get; private set; }
        public BillingTimelineJobClaim RetriedClaim { get; private set; }
        public int CompleteCalls { get; private set; }
        public (Guid JobId, Guid Owner)? ReadClaimRequest { get; private set; }
        public BillingTimelineJobClaim? ReadClaimResult { get; set; }

        public Task<IReadOnlyList<BillingTimelineJobClaim>> ClaimDueAsync(DateTimeOffset nowUtc, int maximumCount,
            TimeSpan leaseDuration, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LastMaximumCount = maximumCount;
            LastLeaseDuration = leaseDuration;
            return Task.FromResult(claims);
        }

        public Task<BillingTimelineJobClaim?> ReadClaimAsync(Guid jobId, Guid leaseOwner, DateTimeOffset nowUtc,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReadClaimRequest = (jobId, leaseOwner);
            return Task.FromResult(ReadClaimResult);
        }

        public Task<bool> CompleteAsync(BillingTimelineJobClaim claim, DateTimeOffset nowUtc,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CompleteCalls++;
            return Task.FromResult(true);
        }

        public Task<bool> RetryAsync(BillingTimelineJobClaim claim, string safeErrorCode, DateTimeOffset nowUtc,
            int maximumAttempts, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RetryCalls++;
            RetriedClaim = claim;
            RetryErrorCode = safeErrorCode;
            RetryMaximumAttempts = maximumAttempts;
            return Task.FromResult(true);
        }
    }
}
