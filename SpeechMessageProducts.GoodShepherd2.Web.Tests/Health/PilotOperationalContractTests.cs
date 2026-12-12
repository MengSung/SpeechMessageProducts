/*
檔案整體說明
目的與定位：G5-4 Pilot 先備的監控重試與保留排程登記契約測試。
主要功能與流程：最小 Kestrel 主機以 loopback 映射真正的就緒端點，固定核准本機來源，並只注入四個合成探針。
首個探針保留就緒槽，離線監控替身取得 503 busy 及 Retry-After 後才按所宣告間隔續查；永久的探針失敗不重試。
非核定 TCP peer 不得借用探針。草稿過期驗收以無連線 F4 替身核對正式工作鍵、週期與部署範圍。
使用邊界與維護：測試 owner 持有本機 HTTP 監聽、診斷設定與等待來源，所有請求均等待完成，finally 先放行探針
並排空，接著停止 Host、處置 client 與容器，最後刪除本案專屬暫存目錄。§15.6 十列只核對明示的 F4 登記或待清理，
草稿另由真註冊服務搭配無連線替身驗證；本測試不連正式監控、D365、LINE 或 SQL，也不宣稱清理已在實機排程。
*/
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SpeechMessage.Hosting.Observability;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Health;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using SpeechMessageProducts.GoodShepherd2.Web.Members;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Health;

/// <summary>使用可控本機探針檢查 G5-4 對外協定，並驗證現有草稿登記不冒充全保留表。</summary>
public sealed class PilotOperationalContractTests
{
    private static readonly Uri ReadyUri = new("/health/ready", UriKind.Relative);

    /// <summary>經真 HTTP 取得 busy 與 Retry-After。監控在注入等待結束前只送一個請求，槽釋放後恢復 200。</summary>
    [Fact]
    public async Task Monitor_Busy_RespectsRetryAfter()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var waitObserved = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowNextAttempt = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var probeCalls = 0;
        await WithLocalReadyAsync(async ct =>
        {
            if (Interlocked.Increment(ref probeCalls) != 1) return true;
            entered.TrySetResult();
            await released.Task.WaitAsync(ct);
            return true;
        }, async (client, ct) =>
        {
            var probe = client.GetAsync(ReadyUri, ct);
            Task<MonitorResult>? monitoring = null;
            try
            {
                await entered.Task.WaitAsync(ct);
                monitoring = ObserveWithSingleRetryAsync(client, async (delay, cancel) =>
                {
                    waitObserved.TrySetResult(delay);
                    await allowNextAttempt.Task.WaitAsync(cancel);
                }, ct);

                Assert.Equal(TimeSpan.FromSeconds(1), await waitObserved.Task.WaitAsync(ct));
                Assert.False(monitoring.IsCompleted);
                Assert.Equal(1, Volatile.Read(ref probeCalls));
                released.TrySetResult();
                Assert.Equal(HttpStatusCode.OK, (await probe).StatusCode);
                allowNextAttempt.TrySetResult();
                Assert.Equal(new MonitorResult(HttpStatusCode.OK, 2), await monitoring);
                Assert.Equal(2, Volatile.Read(ref probeCalls));
            }
            finally
            {
                released.TrySetResult();
                allowNextAttempt.TrySetResult();
                using var first = await probe;
                if (monitoring is not null) await monitoring;
            }
        });
    }

    /// <summary>真正下游 probe 不健康的 503 無 Retry-After，合成監控一次就回故障且不需等待。</summary>
    [Fact]
    public async Task Monitor_ProbeFailureWithoutRetryAfterIsNotBusy()
    {
        await WithLocalReadyAsync(_ => Task.FromResult(false), async (client, ct) =>
        {
            var outcome = await ObserveWithSingleRetryAsync(client, static (_, _) =>
                throw new InvalidOperationException("一般故障不能進入忙碌重試。"), ct);
            Assert.Equal(new MonitorResult(HttpStatusCode.ServiceUnavailable, 1), outcome);
        });
    }

    /// <summary>透過真 HTTP 驗未核定來源在執行探針前拒絕，存活端點繼續回覆。</summary>
    [Fact]
    public async Task Ready_UnapprovedPeerNeverStartsReadinessProbes()
    {
        var probeCalls = 0;
        await WithLocalReadyAsync(_ =>
        {
            Interlocked.Increment(ref probeCalls);
            return Task.FromResult(true);
        }, async (client, ct) =>
        {
            using var ready = await client.GetAsync(ReadyUri, ct);
            Assert.Equal(HttpStatusCode.Forbidden, ready.StatusCode);
            Assert.True(ready.Headers.CacheControl?.NoStore);
            Assert.Null(ready.Headers.RetryAfter);
            Assert.Empty(await ready.Content.ReadAsStringAsync(ct));
            using var live = await client.GetAsync(new Uri("/health/live", UriKind.Relative), ct);
            Assert.Equal(HttpStatusCode.OK, live.StatusCode);
            Assert.Equal(0, Volatile.Read(ref probeCalls));
        }, allowedSource: "192.0.2.8");
    }

    /// <summary>真草稿 hosted service 的開始只提交一筆固定 F4 週期；停止不新增工作，無真 SQL。</summary>
    [Fact]
    public async Task Retention_MemberDraftRegistersExpiryMarkerOnly()
    {
        var organization = Guid.NewGuid();
        var deployment = new SchedulingOptions("GoodShepherd2", organization,
            "Server=offline.invalid;Database=Synthetic;Integrated Security=True;Encrypt=True");
        var scheduler = new ScheduleCapture();
        var registration = new DraftExpiryRegistration(deployment, scheduler);

        await registration.StartAsync(CancellationToken.None);
        await registration.StopAsync(CancellationToken.None);

        var call = Assert.IsType<RecurringRegistration>(scheduler.Call);
        Assert.Equal(new JobKey("GoodShepherd2", "member-draft-expiry", "retention"), call.Key);
        Assert.Equal("*/15 * * * *", call.Cron);
        Assert.Equal("Asia/Taipei", call.TimeZone);
        Assert.Equal(new JobScope("GoodShepherd2", organization, null), call.Scope);
        Assert.Equal("{}", call.Payload);
    }

    /// <summary>逐列核對 §15.6 十個保留項目均明示 F4 登記或待清理；不允許文件把未核定排程寫成已登記。</summary>
    [Fact]
    public void Retention_AllJobsScheduled_DeclaresF4OrPendingForEverySection15Row()
    {
        var repository = new DirectoryInfo(AppContext.BaseDirectory);
        while (repository is not null && !File.Exists(Path.Combine(repository.FullName,
                   "wp-reports", "GS2-G5-4-保留與監控驗證.md")))
            repository = repository.Parent;

        Assert.NotNull(repository);
        var rows = File.ReadAllLines(Path.Combine(repository!.FullName,
                "wp-reports", "GS2-G5-4-保留與監控驗證.md"))
            .Where(line => line.StartsWith("| ", StringComparison.Ordinal) &&
                           !line.StartsWith("| ---", StringComparison.Ordinal))
            .Select(line => line.Split('|', StringSplitOptions.TrimEntries).Skip(1).SkipLast(1).ToArray())
            .Where(columns => columns.Length >= 4 && columns[0] != "項目")
            .ToArray();

        Assert.Equal(10, rows.Length);
        var rowsByName = rows.ToDictionary(columns => columns[0], StringComparer.Ordinal);
        var expectedStates = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["註冊草稿（B，G1-7）"] = "已登記 F4",
            ["邀請（B，G1-7）"] = "標待清理",
            ["開通申請（A，G1-1）"] = "標待清理",
            ["匯入批次（C，G1-8）"] = "標待清理",
            ["差勤附件（A，G3-4）"] = "標待清理",
            ["關懷任務與紀錄（B，G2-3）"] = "標待清理",
            ["付款、帳期、扣款嘗試、發票（A，G4-1）"] = "標待清理",
            ["匿名問卷答案及具名舉手（C，G5-0）"] = "標待清理",
            ["例外記錄（共用）"] = "標待清理",
            ["已結束教會（A，G4-2）"] = "標待清理"
        };

        Assert.Equal(expectedStates.Count, rowsByName.Count);
        foreach (var (name, expectedState) in expectedStates)
        {
            Assert.True(rowsByName.TryGetValue(name, out var columns),
                $"規劃書 §15.6 保留項目「{name}」必須逐列存在。");
            Assert.Equal(expectedState, columns[^1]);
        }
    }

    /// <summary>展示監控使用 HTTP Retry-After 的離線接點；只識別本站封閉 busy 本文並最多續查一次。</summary>
    private static async Task<MonitorResult> ObserveWithSingleRetryAsync(HttpClient client,
        Func<TimeSpan, CancellationToken, Task> wait, CancellationToken ct)
    {
        using var first = await client.GetAsync(ReadyUri, ct);
        if (first.StatusCode != HttpStatusCode.ServiceUnavailable ||
            first.Headers.RetryAfter?.Delta is not { } delay || delay <= TimeSpan.Zero)
            return new MonitorResult(first.StatusCode, 1);

        using var body = JsonDocument.Parse(await first.Content.ReadAsStringAsync(ct));
        var failures = body.RootElement.GetProperty("failed");
        if (failures.GetArrayLength() != 1 || failures[0].GetString() != "busy")
            return new MonitorResult(first.StatusCode, 1);

        await wait(delay, ct);
        ct.ThrowIfCancellationRequested();
        using var retry = await client.GetAsync(ReadyUri, ct);
        return new MonitorResult(retry.StatusCode, 2);
    }

    /// <summary>實際監聽僅位於 loopback 隨機埠。組合根刻意只註冊就緒 owner、允許本機的政策和合成 probes。</summary>
    private static async Task WithLocalReadyAsync(Func<CancellationToken, Task<bool>> probe,
        Func<HttpClient, CancellationToken, Task> action, string allowedSource = "127.0.0.1")
    {
        var directory = Directory.CreateTempSubdirectory("gs2-pilot-health-").FullName;
        try
        {
            var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = directory });
            builder.Configuration.Sources.Clear();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ReadyMonitoring:AllowedSources:0"] = allowedSource
            });
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Services.AddSingleton(new ReadySourcePolicy(builder.Configuration));
            builder.Services.AddSingleton<ReadyAdmission>();
            builder.Services.AddSingleton(_ => new ExceptionDiagnostics(directory, outputOptions: new ExceptionOutputOptions(false, false)));
            builder.Services.AddSingleton(provider => new ReadinessChecks(probe, _ => Task.FromResult(true),
                _ => Task.FromResult(true), _ => Task.FromResult(true), provider.GetRequiredService<ExceptionDiagnostics>()));
            await using var app = builder.Build();
            app.MapHealthEndpoints();
            using var run = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await app.StartAsync(run.Token);
            try
            {
                var server = app.Services.GetRequiredService<IServer>();
                var address = new Uri(Assert.Single(server.Features.Get<IServerAddressesFeature>()!.Addresses));
                Assert.True(address.IsLoopback);
                using var transport = new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false };
                using var client = new HttpClient(transport, disposeHandler: false) { BaseAddress = address };
                await action(client, run.Token);
            }
            finally
            {
                using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await app.StopAsync(stop.Token);
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>合成監控結果只含狀態及操作次數，沒有 URL 或 probe 資料。</summary>
    private readonly record struct MonitorResult(HttpStatusCode Status, int Attempts);

    /// <summary>草稿到期測試保留的固定 F4 登記純值，測試完成後回收。</summary>
    private sealed record RecurringRegistration(JobKey Key, string Cron, string TimeZone, JobScope Scope, string Payload);

    /// <summary>每案只接一筆登記的 F4 測試替身，沒有排程程序、SQL、背景工作或需釋放資源。</summary>
    private sealed class ScheduleCapture : IJobScheduler
    {
        /// <summary>本次唯一捕獲的週期登記。</summary>
        public RecurringRegistration? Call { get; private set; }

        /// <summary>草稿過期登記需要週期工作；出現單次登記代表契約錯誤。</summary>
        public Task ScheduleAsync(JobKey key, DateTimeOffset runAtUtc, JobScope scope, string payloadJson, CancellationToken ct) =>
            throw new InvalidOperationException("草稿過期應登記原週期工作。");

        /// <summary>只有符合有界測試容量時才記錄真 hosted service 傳入的參數。</summary>
        public Task ScheduleRecurringAsync(JobKey key, string cron, string timeZoneId, JobScope scope, string payloadJson, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Null(Call);
            Call = new RecurringRegistration(key, cron, timeZoneId, scope, payloadJson);
            return Task.CompletedTask;
        }

        /// <summary>這個待驗測試契約不會取消另一個工作。</summary>
        public Task CancelAsync(JobKey key, CancellationToken ct) =>
            throw new InvalidOperationException("草稿登記不應取消既有工作。");
    }
}
