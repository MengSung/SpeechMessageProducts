/*
 * 檔案整體說明
 *
 * 目的與定位：用離線假權威驗證 G4-1 完整帳期、重試、受款事件及 F4 收件契約。
 * 主要功能與流程：固定 UTC 時刻與合成帳期，推進出帳、查原單、欠費及補繳。併行工作全部 await。
 * 失敗與驗證：注入 D12 缺幣別和錯幣別、未閉合的原始送出、舊工作重送、跨租戶資料、outbox 故障，驗原單與同交易回復。
 * 使用邊界與維護：每案獨占時鐘與交易，無 D365、銀行、LINE、網路或背景 owner。斷言只描述離線產品契約。
 */
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Billing;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Billing;

/// <summary>驗證正式核心決策及交易意圖，外部系統僅由每案固定假權威取代。</summary>
public sealed class BillingTimelineTests
{
    /// <summary>以同教會月份併發重送，只保存首次金額與人數且只有原訂單號。</summary>
    [Fact]
    public async Task Billing_SamePeriod_OneBill()
    {
        var authority = new BillingTestAuthority();
        var timeline = Timeline(authority);
        var original = await timeline.OpenAsync(authority.Scope, Snapshot(1));
        var requests = Enumerable.Range(0, 24).Select(_ => Task.Run(() =>
            timeline.OpenAsync(authority.Scope, Snapshot(1) with { BillableContacts = 90, Due = new Money(110, "TWD") })));
        Assert.All(await Task.WhenAll(requests), row => Assert.Equal(original, row));
        Assert.Single(authority.Cycles);
        Assert.Equal(5, authority.Jobs.Count());
    }

    /// <summary>原單付款成功、重送及 outbox 故障回復，最後只能有同一張帳單的唯一發票事件。</summary>
    [Fact]
    public async Task Billing_Success_TriggersInvoice()
    {
        var authority = new BillingTestAuthority();
        var cycle = await Timeline(authority).OpenAsync(authority.Scope, Snapshot(1));
        var payment = new ChargeService(authority, authority.Clock);
        var evidence = BillingCallbackGateTests.PaidEvidence(cycle.OrderNo, 100, "TWD");
        authority.FailInvoiceEvent = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => payment.ApplyCallbackAsync(authority.Scope, evidence));
        Assert.Empty(authority.Payments);
        Assert.Empty(authority.InvoiceEvents);
        authority.FailInvoiceEvent = false;
        var calls = Enumerable.Range(0, 24)
            .Select(_ => Task.Run(() => payment.ApplyCallbackAsync(authority.Scope, evidence)));
        Assert.All(await Task.WhenAll(calls), status => Assert.Equal(BillingPaymentStatus.Paid, status));

        var item = Assert.Single(authority.InvoiceEvents);
        Assert.Equal(cycle.Id, item.BillId);
        Assert.Equal(cycle.OrderNo, item.OrderNumber);
        Assert.Equal(cycle.Scope.TenantId, item.TenantId);
        Assert.Equal(100m, item.Amount);
        Assert.Equal("TWD", item.Currency);
        Assert.Single(authority.Payments);
    }

    /// <summary>以明確拒絕重複觸發 D8／D11，只會新增兩個耐久意圖，且三者都使用同一原單。</summary>
    [Fact]
    public async Task Billing_RetryAtMostTwice()
    {
        var authority = new BillingTestAuthority();
        var timeline = Timeline(authority);
        var cycle = await timeline.OpenAsync(authority.Scope, Snapshot(1));
        await AtAsync(authority, timeline, cycle, BillingTimelineStage.Day5);
        authority.QueryEvidence = Rejected(cycle.OrderNo);
        await AtAsync(authority, timeline, cycle, BillingTimelineStage.Day8);
        await AtAsync(authority, timeline, cycle, BillingTimelineStage.Day8);
        await AtAsync(authority, timeline, cycle, BillingTimelineStage.Day11);
        var calls = Enumerable.Range(0, 24)
            .Select(_ => Task.Run(() => timeline.ExecuteAsync(authority.Scope, cycle.Id, BillingTimelineStage.Day11)));
        await Task.WhenAll(calls);

        int[] sequences = [1, 2, 3];
        Assert.Equal(sequences, authority.Attempts.Select(item => item.Sequence).OrderBy(item => item));
        Assert.All(authority.Attempts, item =>
        {
            Assert.Equal(cycle.OrderNo, item.OrderNo);
            Assert.Equal("REGULAR", item.Mode);
            Assert.Equal(new DateTimeOffset(2027, 2, 11, 16, 0, 0, TimeSpan.Zero), item.ExpiresAtUtc);
        });
    }

    /// <summary>未知及未關閉傳輸只查原單，只有已停傳且查明拒絕後才新增一筆同號意圖。</summary>
    [Fact]
    public async Task Billing_Unknown_QueryBeforeRetry()
    {
        var authority = new BillingTestAuthority();
        var timeline = Timeline(authority);
        var cycle = await timeline.OpenAsync(authority.Scope, Snapshot(1));
        await AtAsync(authority, timeline, cycle, BillingTimelineStage.Day5);
        authority.QueryEvidence = new BillingProviderEvidence(cycle.OrderNo, BillingProviderOutcome.Unknown,
            true, true, 100, "TWD", "Pending", "unknown", "合成未知");
        Assert.Equal(BillingPaymentStatus.Unknown, await AtAsync(authority, timeline, cycle, BillingTimelineStage.Day8));
        Assert.Single(authority.Attempts);
        Assert.Equal((cycle.OrderNo, 1), Assert.Single(authority.Queries));

        authority.QueryEvidence = Rejected(cycle.OrderNo);
        authority.AttemptIsClosed = false;
        await AtAsync(authority, timeline, cycle, BillingTimelineStage.Day8);
        Assert.Single(authority.Attempts);
        authority.AttemptIsClosed = true;
        await AtAsync(authority, timeline, cycle, BillingTimelineStage.Day11);
        Assert.Equal(2, authority.Attempts.Count());
        Assert.Equal((cycle.OrderNo, 1), authority.Queries.Last());
    }

    /// <summary>即使拒絕雙方驗證通過，查詢缺幣別或與應收幣別不符仍不能允許重試。</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("USD")]
    public async Task Billing_RejectQueryWithUnprovenCurrencyCannotRetry(string? currency)
    {
        var authority = new BillingTestAuthority();
        var timeline = Timeline(authority);
        var cycle = await timeline.OpenAsync(authority.Scope, Snapshot(1));
        await AtAsync(authority, timeline, cycle, BillingTimelineStage.Day5);
        authority.QueryEvidence = Rejected(cycle.OrderNo) with { Currency = currency };

        Assert.Equal(BillingPaymentStatus.Unknown, await AtAsync(authority, timeline, cycle, BillingTimelineStage.Day8));

        Assert.Single(authority.Attempts);
        Assert.Equal(cycle.OrderNo, Assert.Single(authority.Queries).OrderNo);
    }

    /// <summary>核對 D1/D5/D8/D11/D12 的教會時區及連續兩期欠費、部分補繳維持暫停與全部清償回復。</summary>
    [Fact]
    public async Task Billing_FullTimelineWithFakeClock()
    {
        var authority = new BillingTestAuthority();
        var timeline = Timeline(authority);
        var first = await timeline.OpenAsync(authority.Scope, Snapshot(1));
        foreach (var scheduled in authority.Jobs)
        {
            int day = (int)scheduled.Stage;
            Assert.Equal(new DateTimeOffset(2027, 2, day, 0, 0, 0, TimeSpan.FromHours(8)).ToUniversalTime(), scheduled.DueAtUtc);
        }
        await AtAsync(authority, timeline, first, BillingTimelineStage.Day5);
        authority.QueryEvidence = Rejected(first.OrderNo);
        await AtAsync(authority, timeline, first, BillingTimelineStage.Day8);
        await AtAsync(authority, timeline, first, BillingTimelineStage.Day11);
        await AtAsync(authority, timeline, first, BillingTimelineStage.Day12);
        Assert.Equal(BillingAccessStatus.Delinquent, authority.Access.Status);

        authority.Clock.UtcNow = new DateTimeOffset(2027, 3, 1, 0, 0, 0, TimeSpan.Zero);
        var second = await timeline.OpenAsync(authority.Scope, Snapshot(2));
        await AtAsync(authority, timeline, second, BillingTimelineStage.Day5);
        var firstRejection = authority.Access;
        authority.QueryEvidence = Rejected(second.OrderNo) with { Currency = null };
        Assert.Equal(BillingPaymentStatus.Unknown, await AtAsync(authority, timeline, second, BillingTimelineStage.Day12));
        Assert.Equal(firstRejection, authority.Access);

        authority.QueryEvidence = Rejected(second.OrderNo);
        Assert.Equal(BillingPaymentStatus.KnownRejected, await AtAsync(authority, timeline, second, BillingTimelineStage.Day12));
        Assert.Equal(BillingAccessStatus.Suspended, authority.Access.Status);

        var suspendedVersion = authority.Access.Version;
        var payment = new ChargeService(authority, authority.Clock);
        await payment.ApplyCallbackAsync(authority.Scope, BillingCallbackGateTests.PaidEvidence(second.OrderNo, 100, "TWD"));
        Assert.Equal(BillingAccessStatus.Suspended, authority.Access.Status);
        Assert.Equal(suspendedVersion + 1, authority.Access.Version);
        await payment.ApplyCallbackAsync(authority.Scope, BillingCallbackGateTests.PaidEvidence(first.OrderNo, 100, "TWD"));
        Assert.Equal(BillingAccessStatus.Active, authority.Access.Status);
        Assert.Equal(0, authority.Access.ConsecutiveUnpaid);
    }

    /// <summary>原單 D12 查證已驗付款時，先同原鍵提交再評估欠費，且不增加扣款嘗試。</summary>
    [Fact]
    public async Task Billing_Day12QueriesOriginalBeforeDelinquency()
    {
        var authority = new BillingTestAuthority();
        var timeline = Timeline(authority);
        var cycle = await timeline.OpenAsync(authority.Scope, Snapshot(1));
        await AtAsync(authority, timeline, cycle, BillingTimelineStage.Day5);
        authority.QueryEvidence = BillingCallbackGateTests.PaidEvidence(cycle.OrderNo, 100, "TWD");

        Assert.Equal(BillingPaymentStatus.Paid, await AtAsync(authority, timeline, cycle, BillingTimelineStage.Day12));

        Assert.Equal(cycle.OrderNo, Assert.Single(authority.Queries).OrderNo);
        Assert.Equal(BillingAccessStatus.Active, authority.Access.Status);
        Assert.Single(authority.Payments);
        Assert.Single(authority.InvoiceEvents);
        Assert.Single(authority.Attempts);
    }

    /// <summary>
    /// 注入缺少幣別或幣別錯配的同號查證。D12 必須保留版本與原單，直到當次查證為明確拒絕才記一次欠費。
    /// 合成權威替身只追蹤原單、出站意圖與同案重送，沒有銀行連線或跨案資料。
    /// </summary>
    [Theory]
    [InlineData(null, BillingPaymentStatus.Unknown)]
    [InlineData("USD", BillingPaymentStatus.RejectedForMismatch)]
    public async Task Billing_Day12UnprovenOutcomePreservesAccess(string? currency, BillingPaymentStatus expected)
    {
        var authority = new BillingTestAuthority();
        var timeline = Timeline(authority);
        var cycle = await timeline.OpenAsync(authority.Scope, Snapshot(1));
        await AtAsync(authority, timeline, cycle, BillingTimelineStage.Day5);
        var before = authority.Access;
        authority.QueryEvidence = BillingCallbackGateTests.PaidEvidence(cycle.OrderNo, 100, currency);

        Assert.Equal(expected, await AtAsync(authority, timeline, cycle, BillingTimelineStage.Day12));
        Assert.Equal(before, authority.Access);
        Assert.Empty(authority.Payments);
        Assert.Empty(authority.InvoiceEvents);
        Assert.Equal(cycle.OrderNo, Assert.Single(authority.Attempts).OrderNo);
        Assert.Equal((cycle.OrderNo, 1), Assert.Single(authority.Queries));
    }

    /// <summary>
    /// 查到同一原單的已驗拒絕時，若前次送出仍在途，舊觀察不得推進欠費。待傳輸關閉後，同日續查可登錄一次。
    /// </summary>
    [Fact]
    public async Task Billing_Day12OnlyClosedAttemptCanBecomeDelinquent()
    {
        var authority = new BillingTestAuthority();
        var timeline = Timeline(authority);
        var cycle = await timeline.OpenAsync(authority.Scope, Snapshot(1));
        await AtAsync(authority, timeline, cycle, BillingTimelineStage.Day5);
        authority.QueryEvidence = Rejected(cycle.OrderNo);
        authority.AttemptIsClosed = false;
        var before = authority.Access;

        Assert.Equal(BillingPaymentStatus.Unknown, await AtAsync(authority, timeline, cycle, BillingTimelineStage.Day12));
        Assert.Equal(before, authority.Access);

        authority.AttemptIsClosed = true;
        await AtAsync(authority, timeline, cycle, BillingTimelineStage.Day12);
        var recorded = authority.Access;
        Assert.Equal(BillingAccessStatus.Delinquent, recorded.Status);
        Assert.Equal(1, recorded.ConsecutiveUnpaid);

        await AtAsync(authority, timeline, cycle, BillingTimelineStage.Day12);
        Assert.Equal(recorded, authority.Access);
        Assert.Single(authority.Attempts);
        Assert.Equal(3, authority.Queries.Count);
        Assert.All(authority.Queries, item => Assert.Equal((cycle.OrderNo, 1), item));
    }

    /// <summary>只向已核定且仍有效的帳務聯絡人提供 D1 通知，不使用全員或其他教會預設收件。</summary>
    [Fact]
    public async Task Billing_MessagesOnlyToBillingContacts()
    {
        var authority = new BillingTestAuthority();
        var expected = Guid.NewGuid();
        authority.Contacts =
        [
            new BillingContact(authority.Scope.TenantId, expected, IsBillingContact: true, IsActive: true,
                ChannelId: Guid.NewGuid(), BindingVersion: "synthetic-binding-v1"),
            new BillingContact(authority.Scope.TenantId, Guid.NewGuid(), IsBillingContact: false, IsActive: true),
            new BillingContact(authority.Scope.TenantId, Guid.NewGuid(), IsBillingContact: true, IsActive: false)
        ];
        await Timeline(authority).OpenAsync(authority.Scope, Snapshot(1));
        Assert.Equal(expected, Assert.Single(authority.Jobs, job => job.Stage == BillingTimelineStage.Day1).BillingContactId);
        Assert.All(authority.Jobs.Where(job => job.Stage != BillingTimelineStage.Day1),
            job => Assert.Null(job.BillingContactId));
    }

    /// <summary>缺少建立時 Channel／綁定世代快照時，整個開帳交易回復，不留下無法安全續送的 D1 工作。</summary>
    [Fact]
    public async Task Billing_D1MissingChannelBindingSnapshot_RollsBackCycleAndJobs()
    {
        var authority = new BillingTestAuthority();
        authority.Contacts = [new BillingContact(authority.Scope.TenantId, Guid.NewGuid(), IsBillingContact: true, IsActive: true)];

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Timeline(authority).OpenAsync(authority.Scope, Snapshot(1)));

        Assert.Empty(authority.Cycles);
        Assert.Empty(authority.Jobs);
        Assert.Empty(authority.InvoiceEvents);
    }

    /// <summary>Contact 綁定世代含控制字元時拒絕 D1 排程，整筆開帳交易不得發布部分資料。</summary>
    [Fact]
    public async Task Billing_D1ControlCharacterInBindingVersion_RollsBackCycleAndJobs()
    {
        var authority = new BillingTestAuthority();
        var contact = Assert.Single(authority.Contacts);
        authority.Contacts = [contact with { BindingVersion = "binding" + (char)0x1F }];

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Timeline(authority).OpenAsync(authority.Scope, Snapshot(1)));

        Assert.Empty(authority.Cycles);
        Assert.Empty(authority.Jobs);
        Assert.Empty(authority.InvoiceEvents);
    }
    /// <summary>一筆錯教會或重複正式 ID 使整份出帳與通知候選回復。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Billing_MalformedRecipientCollectionRollsBack(bool otherTenant)
    {
        var authority = new BillingTestAuthority();
        var valid = Assert.Single(authority.Contacts);
        authority.Contacts = [valid, valid with { TenantId = otherTenant ? Guid.NewGuid() : valid.TenantId }];

        await Assert.ThrowsAsync<InvalidOperationException>(() => Timeline(authority).OpenAsync(authority.Scope, Snapshot(1)));

        Assert.Empty(authority.Cycles);
        Assert.Empty(authority.Jobs);
    }

    /// <summary>D12 評估後延遲的 D5 或 D11 工作不得新增付款嘗試。</summary>
    [Fact]
    public async Task Billing_StaleChargeJobsCannotCreateAttemptsAfterD12()
    {
        var authority = new BillingTestAuthority();
        var timeline = Timeline(authority);
        var cycle = await timeline.OpenAsync(authority.Scope, Snapshot(1));
        await AtAsync(authority, timeline, cycle, BillingTimelineStage.Day12);
        Assert.Empty(authority.Queries);
        authority.QueryEvidence = Rejected(cycle.OrderNo);

        await timeline.ExecuteAsync(authority.Scope, cycle.Id, BillingTimelineStage.Day5);
        await timeline.ExecuteAsync(authority.Scope, cycle.Id, BillingTimelineStage.Day11);

        Assert.Empty(authority.Attempts);
        Assert.Equal(BillingAccessStatus.Active, authority.Access.Status);
        Assert.Equal((cycle.OrderNo, 0), Assert.Single(authority.Queries));
    }

    /// <summary>同商店代碼的兩間教會共用服務，錯置付款回呼只會在該教會留下查無原單的訊號。</summary>
    [Fact]
    public async Task Billing_ConcurrentTenantCallbacksCannotPostToOtherTenantOrders()
    {
        var first = new BillingTestAuthority();
        var second = new BillingTestAuthority();
        var firstCycle = await Timeline(first).OpenAsync(first.Scope, Snapshot(1));
        var secondCycle = await Timeline(second).OpenAsync(second.Scope, Snapshot(1));
        Assert.NotEqual(firstCycle.OrderNo, secondCycle.OrderNo);
        var service = new ChargeService(new TwoTenantAuthority(first, second), first.Clock);
        var evidenceForFirst = BillingCallbackGateTests.PaidEvidence(firstCycle.OrderNo, 100, "TWD");
        var evidenceForSecond = BillingCallbackGateTests.PaidEvidence(secondCycle.OrderNo, 100, "TWD");

        var work = Enumerable.Range(0, 24).Select(_ => Task.Run(async () =>
        {
            Assert.Equal(BillingPaymentStatus.OrderMissing, await service.ApplyCallbackAsync(first.Scope, evidenceForSecond));
            Assert.Equal(BillingPaymentStatus.OrderMissing, await service.ApplyCallbackAsync(second.Scope, evidenceForFirst));
            Assert.Equal(BillingPaymentStatus.Paid, await service.ApplyCallbackAsync(first.Scope, evidenceForFirst));
            Assert.Equal(BillingPaymentStatus.Paid, await service.ApplyCallbackAsync(second.Scope, evidenceForSecond));
        }));
        await Task.WhenAll(work);

        Assert.Equal(firstCycle.Id, Assert.Single(first.InvoiceEvents).BillId);
        Assert.Equal(secondCycle.Id, Assert.Single(second.InvoiceEvents).BillId);
        Assert.Equal(first.Scope.TenantId, Assert.Single(first.Alerts).TenantId);
        Assert.Equal(second.Scope.TenantId, Assert.Single(second.Alerts).TenantId);
    }

    /// <summary>供 A/B 測試的固定組合根。只路由已驗權威各自的範圍，不保存回呼及連線。</summary>
    private sealed class TwoTenantAuthority(BillingTestAuthority first, BillingTestAuthority second) : IBillingAuthority
    {
        /// <summary>依當次完整 scope 路由，權威測試替身會再次查驗其教會及商店。</summary>
        public Task<T> ExecuteAsync<T>(BillingTenantScope scope, Func<IBillingTransaction, T> operation, CancellationToken cancellationToken) =>
            scope == second.Scope ? second.ExecuteAsync(scope, operation, cancellationToken) : first.ExecuteAsync(scope, operation, cancellationToken);
    }

    /// <summary>提供唯一測試 owner 的查詢、時鐘與資料層，不跨測試共用。</summary>
    private static BillingTimelineJobs Timeline(BillingTestAuthority authority) =>
        new(authority, authority.Clock, new PaymentAttemptService(authority, authority, authority.Clock));

    /// <summary>以固定價及教會時區建立合成測試快照，沒有價格或額度政策的正式主張。</summary>
    private static BillingCycleInput Snapshot(int month) =>
        new(new BillingMonth(2027, month), "synthetic-plan", 12, new Money(100, "TWD"), "Asia/Taipei");

    /// <summary>將同一假時鐘推到指定執行日，再讓正式流程驗早晚與入帳行為。</summary>
    private static Task<BillingPaymentStatus> AtAsync(BillingTestAuthority authority, BillingTimelineJobs timeline,
        BillingCycleSnapshot cycle, BillingTimelineStage stage)
    {
        authority.Clock.UtcNow = new DateTimeOffset(2027, cycle.Input.Period.Month + 1, (int)stage, 0, 0, 0, TimeSpan.Zero);
        return timeline.ExecuteAsync(authority.Scope, cycle.Id, stage);
    }

    /// <summary>合成 adapter 已依規格清單正規化的拒絕，僅固定待追查的安全欄位。</summary>
    private static BillingProviderEvidence Rejected(string orderNo) =>
        new(orderNo, BillingProviderOutcome.KnownRejected, true, true, 100, "TWD", "F", "known-test-rejection", "合成已拒絕");
}
