/*
檔案整體說明
目的與定位：好牧人 2.0 G5-1 單 Channel、二十個合成教會的離線壓力候選入口。
主要功能與流程：以真 Program、F6、Webhook 佇列、F5 與宮格配額轉接，核對二十個
教會可同時處理身分、開通、簽到、出席讀取、真實報名及收件；交叉測試故意異教會名額、
會友與收件人。另注入每小時
額度耗盡、取消與未整合階段，驗證沒有發送、錯誤成功或資源殘留。
使用邊界與維護：不使用真實 D365、SQL、LINE、金流或測試站。所有測試 owner 皆在
單一案例建立，等待每個作業返回並釋放業務清冊、HTTP、計數及兩個 loopback listener。
本套件沒有 LiveGS2 標記，不拿本機測試當作 M2–M5 或 L2/L3 實機彩排。
*/
using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Line.Messaging;
using LineMessagingProcessor.AspNetCore.Webhooks;
using LineMessagingProcessor.Core.Gateway;
using SpeechMessage.Hosting.Observability;
using SpeechMessageProducts.GoodShepherd.Core.Enrollment;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Stress.Support;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Stress;

/// <summary>測試固定單 Channel 的二十教會並行、實際 HTTP 模擬及確定性排空。</summary>
/// <param name="output">xUnit 擁有的去識別化測量摘要輸出，不輸出合成權杖或個別操作。</param>
[Collection("F2Host")]
[Trait("Category", "Gs2StressOffline")]
[Trait("WP", "G5-1")]
public sealed class TwentyChurchesConcurrentTests(ITestOutputHelper output)
{
    /// <summary>g050–g069 共同走本機身分、啟用、簽到、出席、課程報名與推播，重送保留報名與推播原事件。</summary>
    [Fact]
    public async Task Stress_TwentyChurches_NoCrossTenantLeak()
    {
        await using var fixture = await StressFixture.StartAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var ct = deadline.Token;
        using var business = fixture.CreateBusinessRound();
        var start = Stopwatch.StartNew();
        Assert.Equal(Enumerable.Range(50, 20).Select(index => FormattableString.Invariant($"g{index:000}")),
            fixture.Churches.Select(church => church.Marker));
        var timings = await Task.WhenAll(fixture.Churches.Select(async (church, index) =>
        {
            try
            {
                var before = Stopwatch.GetTimestamp();
                var neighbor = fixture.Churches[(index + 1) % fixture.Churches.Count];
                await CheckIdentityAsync(fixture, church, neighbor, ct);
                var foreign = await fixture.SendAsync(church, neighbor.LineId, "cross-probe", ct);
                Assert.Equal(PushRejectedReason.ForeignRecipient, foreign.RejectedReason);
                Assert.Equal(0, foreign.AcceptedRecipientCount);
                var elapsed = Stopwatch.GetElapsedTime(before).TotalMilliseconds;
                await business.RunAsync(church, neighbor, ct);
                await CheckEnrollmentAsync(fixture, church, neighbor, ct);
                return elapsed;
            }
            catch
            {
                // 任一教會前置失敗時取消共享回合，讓尚在二十人閘門的同伴立即離開。
                await deadline.CancelAsync();
                throw;
            }
        }));
        Assert.Equal((20, 20), business.Reached);
        Assert.Equal(20, business.ActivatedCount);
        Assert.Equal(80, business.ReplyCount);
        Assert.Equal((20, 20, 20, 20), fixture.Courses.State);
        Assert.Equal((20, 0, 20), fixture.Courses.Reads);
        Assert.Equal(20, fixture.Churches.Select(church => fixture.Courses.EnrollmentFor(church.ChurchId)!.Id).Distinct().Count());
        var requests = fixture.Churches.Select(church => fixture.SendAsync(church, church.LineId, "local-probe", ct)).ToArray();
        try
        {
            await fixture.FakeLine.AllPushesEntered.WaitAsync(ct);
            Assert.Equal(20, fixture.FakeLine.PeakPushes);
            Assert.Equal(20, fixture.Meters.GetSnapshot().PushBatchesInflight);
            Assert.Equal(20, fixture.Meters.GetSnapshot().DataverseLeasesActive);
        }
        finally
        {
            fixture.FakeLine.ReleasePushes();
            await Task.WhenAll(requests);
        }
        Assert.All(await Task.WhenAll(requests), result => Assert.Equal(1, result.AcceptedRecipientCount));

        // 同一伺服器事件再交一次，只讀取原接受紀錄，無新 HTTP。
        var replays = await Task.WhenAll(fixture.Churches.Select(church => fixture.SendAsync(church, church.LineId, "local-probe", ct)));
        Assert.All(replays, result => Assert.Equal(1, result.AcceptedRecipientCount));
        Assert.Equal(20, fixture.FakeLine.Notices.Count);
        Assert.Equal(20, fixture.FakeLine.Notices.Select(receipt => receipt.RetryKey).Distinct().Count());
        foreach (var church in fixture.Churches)
        {
            var row = Assert.Single(fixture.FakeLine.Notices, receipt => receipt.Recipient == church.LineId);
            Assert.Equal(church.Brand, row.Sender);
            Assert.Equal(church.Marker, row.Text);
        }
        Assert.Equal(40, fixture.RecordCount);
        await fixture.WaitForDrainAsync(ct);
        Assert.Equal(fixture.LeaseAcquires, fixture.LeaseReleases);
        business.Dispose();
        Assert.Equal(0, business.ActivatedCount);
        Assert.Equal(0, business.ReplyCount);
        Assert.True(business.AttendanceReleased);
        await fixture.DisposeAsync();
        Assert.Equal((0, 0, 20, 20), fixture.Courses.State);
        Assert.Equal(0, fixture.Courses.Reads.Active);
        Assert.True(fixture.ProductPortReleased);
        Assert.True(fixture.FakeLine.PortReleased);
        Array.Sort(timings);
        output.WriteLine(FormattableString.Invariant(
            $"churches=20, activation=20, checkInReplies=80, attendanceRows=60, courseEnrolled=20, courseReplayOriginal=20, courseForeign404=20, courseOccupiedAfterDrain=0, peakPush=20, accepted=20, foreignRejected=20, replaysWithoutHttp=20, identityAndIsolationP95Ms={timings[18]:F1}, totalMs={start.Elapsed.TotalMilliseconds:F1}"));
    }

    /// <summary>取消已進場的二十筆 HTTP，排空產品 queue、SDK 租約及傳輸後才釋放 owner 與各 listener。</summary>
    [Fact]
    public async Task Stress_TwentyChurches_ResourcesReturnToBaseline()
    {
        await using var fixture = await StressFixture.StartAsync();
        var before = fixture.Meters.GetSnapshot();
        Assert.Equal(new HostingMeterSnapshot(0, 0, 0, 0), before);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var jobs = fixture.Churches.Select(church => fixture.SendAsync(church, church.LineId, "cancel-probe", deadline.Token)).ToArray();
        try
        {
            await fixture.FakeLine.AllPushesEntered.WaitAsync(deadline.Token);
            await Task.WhenAll(fixture.Churches.Select(church => QueueUnknownAsync(fixture, church, deadline.Token)));
            await deadline.CancelAsync();
            foreach (var job in jobs)
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => job);

            // HTTP caller 完成取消時 Kestrel 尚可能沒有觀察到斷線。保持 provider 屏障，
            // 直到所有請求真的以 RequestAborted 離開，避免解閘與傳輸關閉競爭。
            using var providerDrain = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await fixture.WaitForDrainAsync(providerDrain.Token);
        }
        finally
        {
            await deadline.CancelAsync();
            fixture.FakeLine.ReleasePushes();
            try { await Task.WhenAll(jobs); }
            catch (OperationCanceledException) { }
        }

        using var drain = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await fixture.WaitForDrainAsync(drain.Token);
        Assert.Equal(before, fixture.Meters.GetSnapshot());
        Assert.Equal(fixture.LeaseAcquires, fixture.LeaseReleases);
        Assert.Equal(20, fixture.UncertainRecords);
        Assert.Empty(fixture.FakeLine.Notices);
        await fixture.DisposeAsync();
        Assert.True(fixture.ProductPortReleased);
        Assert.True(fixture.FakeLine.PortReleased);
        Assert.Equal(0, fixture.RecordCount);
        output.WriteLine(FormattableString.Invariant(
            $"peakPush=20, queued=20, leases={fixture.LeaseAcquires}/{fixture.LeaseReleases}, meters=0/0/0/0, uncertain=20, survivingRecords=0, listenersRebound=2"));
    }

    /// <summary>要求產品宮格轉接在同 Channel 各 UTC 小時分開限制建立和刪除；耗盡不得抵達假 LINE。</summary>
    [Fact]
    public async Task Stress_HourlyMenuLimit_Respected()
    {
        await using var fixture = await StressFixture.StartAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var result = await fixture.RunMenuHourAsync(deadline.Token);
        Assert.Equal(100, result.Creates);
        Assert.Equal(100, result.Deletes);
        Assert.Equal(20, result.DeferredCreates);
        Assert.Equal(20, result.DeferredDeletes);
        Assert.Equal(1, result.NextHourCreates);
        Assert.Equal(1, result.NextHourDeletes);
        Assert.Equal(0, fixture.FakeLine.ActiveMenus);
        output.WriteLine("oneChannel=1, create=100+20-deferred, delete=100+20-deferred, nextUtcHour=1/1, menusRemaining=0");
    }

    /// <summary>缺階段正式接點或證據輸入時彩排候選只能回傳阻擋，不能因壓力子步驟通過而標全流程成功。</summary>
    [Fact]
    public async Task Stress_RehearsalInputs_FailClosed()
    {
        await using var fixture = await StressFixture.StartAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var pending = await fixture.ProbeUnavailableFlowsAsync(deadline.Token);
        Assert.Equal(40, pending.Count);
        Assert.All(pending.GroupBy(row => row.WorkPackage), rows => Assert.Equal(20, rows.Count()));
        Assert.Contains(pending, row => row.WorkPackage == "G1-3" && row.Status != HttpStatusCode.OK);
        Assert.Contains(pending, row => row.WorkPackage == "G2-1" && row.Status != HttpStatusCode.OK);
        Assert.Empty(fixture.FakeLine.Notices);
        output.WriteLine(string.Join(", ", pending.GroupBy(row => (row.WorkPackage, row.Status))
            .OrderBy(group => group.Key.WorkPackage, StringComparer.Ordinal)
            .Select(group => FormattableString.Invariant($"{group.Key.WorkPackage}={(int)group.Key.Status}x{group.Count()}"))));
    }

    /// <summary>已綁會友的真 HTTP 報名保留原正式列，鄰教會即使同 Channel 也無法讀取它或占席。</summary>
    private static async Task CheckEnrollmentAsync(StressFixture fixture, StressChurch church, StressChurch neighbor,
        CancellationToken ct)
    {
        var course = fixture.Courses.CourseFor(church.ChurchId);
        using var enroll = await fixture.EnrollAsync(church, course.Id, ct);
        Assert.Equal(HttpStatusCode.OK, enroll.StatusCode);
        using var first = JsonDocument.Parse(await enroll.Content.ReadAsByteArrayAsync(ct));
        var original = first.RootElement;
        var id = original.GetProperty("enrollmentId").GetGuid();
        Assert.NotEqual(Guid.Empty, id);
        Assert.Equal("Enrolled", original.GetProperty("status").GetString());
        Assert.Equal(0, original.GetProperty("feeTwd").GetInt32());
        Assert.Equal(3, original.EnumerateObject().Count());
        var saved = Assert.IsType<CourseEnrollment>(
            fixture.Courses.EnrollmentFor(church.ChurchId));
        Assert.Equal(id, saved.Id);
        Assert.Equal(church.ChurchId, saved.Member.ChurchId);
        Assert.Equal(church.ContactId, saved.Member.ContactId);
        Assert.Equal(course.Id, saved.CourseId);
        Assert.Null(saved.FeeId);
        Assert.Null(saved.OrderNumber);

        using var retry = await fixture.EnrollAsync(church, course.Id, ct);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        using var repeated = JsonDocument.Parse(await retry.Content.ReadAsByteArrayAsync(ct));
        Assert.Equal(original.GetRawText(), repeated.RootElement.GetRawText());
        Assert.Equal(saved, fixture.Courses.EnrollmentFor(church.ChurchId));

        using var denied = await fixture.EnrollAsync(neighbor, course.Id, ct);
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        Assert.Empty(await denied.Content.ReadAsByteArrayAsync(ct));
        Assert.True(denied.Headers.CacheControl?.NoStore);
        Assert.Equal(saved, fixture.Courses.EnrollmentFor(church.ChurchId));
    }

    /// <summary>從產品 F6 HTTP 正常入口核對 Contact、教會及品牌，隔離檢查以另一教會正式鍵重入。</summary>
    private static async Task CheckIdentityAsync(StressFixture fixture, StressChurch church, StressChurch neighbor, CancellationToken ct)
    {
        using var response = await fixture.GetAsync("/api/liff/whoami", church, ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        Assert.Equal(church.Brand, json.RootElement.GetProperty("tenantName").GetString());
        Assert.False(json.RootElement.TryGetProperty("contactId", out _));
        Assert.Equal(church.ChurchId, json.RootElement.GetProperty("tenantId").GetGuid());
        Assert.DoesNotContain(neighbor.ChurchId.ToString("D"), json.RootElement.GetRawText(), StringComparison.OrdinalIgnoreCase);
        using var own = await fixture.GetAsync($"/api/liff/tenant/{church.ChurchId:D}/ping", church, ct);
        using var foreign = await fixture.GetAsync($"/api/liff/tenant/{neighbor.ChurchId:D}/ping", church, ct);
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
    }

    /// <summary>將無已授權處理器的 detached 合成事件交真產品有界 queue，lease 由呼叫端釋放。</summary>
    private static async Task QueueUnknownAsync(StressFixture fixture, StressChurch church, CancellationToken ct)
    {
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(new { webhookEventId = church.Marker, type = "message" }));
        await using var registration = new StressRegistration();
        Assert.True(await fixture.Queue.TryEnqueueAsync(new WebhookEnvelope(StressFixture.ChannelKey, document.RootElement), registration, ct));
        Assert.True(registration.Committed);
    }

    /// <summary>單次測試權威的 queue 預留槽，只有當次 commit 可成功，沒有資料庫或背景 I/O。</summary>
    private sealed class StressRegistration : IWebhookEventRegistration
    {
        /// <summary>同一 queue 送入的 detached envelope 只提交一次。</summary>
        internal bool Committed { get; private set; }
        /// <summary>辨別取消或重複提交；釋放所有權仍在測試呼叫端。</summary>
        public ValueTask CommitAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Committed) throw new InvalidOperationException("Synthetic registration was already committed.");
            Committed = true;
            return ValueTask.CompletedTask;
        }
        /// <summary>純值測試沒有外部資源，無額外回補或背景工作。</summary>
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
