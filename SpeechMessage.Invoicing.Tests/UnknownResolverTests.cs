/*
檔案整體說明
目的與定位：重現發票送件未知後的五條 SQL 與權威查詢路徑。
主要功能與流程：以合成通道觸發首送已收件但遺失回覆、首送查無、查詢失敗、通道無權威查詢與取消。使用同一原操作取得 SQL 當前狀態及可領時間，確認精確退避、持久化關聯及待人工結果。
使用邊界與維護：每個測試持有唯一合成 LocalDB、時鐘、通道與記憶體計數。所有工作都受本測試等待，資料庫與短 SQL 命令各由夾具及儲存端釋放。無實際字軌、傳輸或買受人資料。
*/
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Channels.Fake;
using SpeechMessage.Invoicing.Database;
using SpeechMessage.Invoicing.Domain;
using SpeechMessage.Invoicing.Models;
using SpeechMessage.Invoicing.TestSupport;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;

namespace SpeechMessage.Invoicing.Tests;

/// <summary>以相同的 SQL 測試資料驗證權威查詢及保守未知路徑。</summary>
public sealed partial class IssuePersistenceTests
{
    /// <summary>首送已被接受但丟失回覆；查到原操作時補登且只送一次。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task Unknown_AuthoritativeQueryFinds_BackfillsWithoutSecondSend()
    {
        await using var fixture = await LocalDbFixture.CreateAsync();
        var setup = await CreateUnknownAsync(fixture, FakeInvoiceScenario.LostReplyAfterAccept);
        await setup.QueryNextAsync(TimeSpan.FromMinutes(1));
        Assert.Equal(1, setup.Channel.SendCount);
        Assert.Equal(1, setup.Channel.QueryCount);
        var invoice = await setup.ReadAsync();
        Assert.Equal(InvoiceState.Issued, invoice.State);
        Assert.NotNull(invoice.DepositDueAtUtc);
    }

    /// <summary>首送未被受理；已驗的明確查無可重送，只帶原發票及原操作鍵。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task Unknown_AuthoritativeQueryNotFound_ResendsWithSameOrderNo()
    {
        await using var fixture = await LocalDbFixture.CreateAsync();
        var setup = await CreateUnknownAsync(fixture, FakeInvoiceScenario.TimeoutBeforeAccept);
        await setup.QueryNextAsync(TimeSpan.FromMinutes(1));
        Assert.Equal(1, setup.Channel.QueryCount);
        Assert.Equal(2, setup.Channel.SendCount);
        Assert.NotNull(setup.Channel.FirstSend);
        Assert.NotNull(setup.Channel.LastSend);
        Assert.Equal(setup.Channel.FirstSend, setup.Channel.LastSend);
        Assert.Equal(InvoiceState.Issued, (await setup.ReadAsync()).State);
    }

    /// <summary>查詢無法完成時保留未知和原租約次數；兩分鐘退避前其他工作者也領不到。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task Unknown_QueryFails_StaysUnknownWithBackoff()
    {
        await using var fixture = await LocalDbFixture.CreateAsync();
        var setup = await CreateUnknownAsync(fixture, FakeInvoiceScenario.Malformed);
        await setup.QueryNextAsync(TimeSpan.FromMinutes(1));
        Assert.Equal(1, setup.Channel.SendCount);
        Assert.Equal(1, setup.Channel.QueryCount);
        Assert.Equal(InvoiceState.Unknown, (await setup.ReadAsync()).State);
        setup.Clock.Now = setup.Clock.Now.AddSeconds(119);
        Assert.Empty(await setup.ClaimAsync());
        setup.Clock.Now = setup.Clock.Now.AddSeconds(1);
        var lease = Assert.Single(await setup.ClaimAsync());
        Assert.Equal(2, lease.AttemptCount);
        Assert.True(lease.QueryRequired);
    }

    /// <summary>通道無權威能力時不使用 Query API 也不重送，達上限交給人工處理。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task Unknown_NonAuthoritativeChannel_NeverAutoResends()
    {
        await using var fixture = await LocalDbFixture.CreateAsync();
        var setup = await CreateUnknownAsync(fixture, FakeInvoiceScenario.Malformed, canQuery: false);
        for (var attempt = 1; attempt < RetryPolicy.MaximumAttempts; attempt++)
        {
            await setup.QueryNextAsync(RetryPolicy.DelayAfter(attempt));
        }

        Assert.Equal(1, setup.Channel.SendCount);
        Assert.Equal(0, setup.Channel.QueryCount);
        Assert.Equal(InvoiceState.ManualReview, (await setup.ReadAsync()).State);
        Assert.Empty(await setup.ClaimAsync());
    }

    /// <summary>以合成未知達到次數上限，重入相同租約後核對共用日誌只寫一筆人工審查。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task Retry_ExceedsLimit_ManualReviewAndAlertOnce()
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            await using var fixture = await LocalDbFixture.CreateAsync();
            await using var diagnostics = new ExceptionDiagnostics(directory, outputOptions: new(true, false));
            using var diagnosticOwner = ExceptionReporting.Attach(diagnostics);
            var setup = await CreateUnknownAsync(fixture, FakeInvoiceScenario.Malformed, canQuery: false);
            for (var attempt = 1; attempt < RetryPolicy.MaximumAttempts - 1; attempt++)
            {
                await setup.QueryNextAsync(RetryPolicy.DelayAfter(attempt));
            }

            setup.Clock.Now += RetryPolicy.DelayAfter(RetryPolicy.MaximumAttempts - 1);
            var lease = Assert.Single(await setup.ClaimAsync());
            await setup.Resolver.ResolveAsync(setup.Seller, lease, setup.Channel, default);
            await setup.Resolver.ResolveAsync(setup.Seller, lease, setup.Channel, default);
            Assert.Equal(InvoiceState.ManualReview, (await setup.ReadAsync()).State);
            Assert.Empty(await setup.ClaimAsync());
            var entries = await File.ReadAllLinesAsync(Path.Combine(directory, "Exception.log"));
            Assert.Single(entries.Where(line => line.Contains("Invoicing.ManualReview", StringComparison.Ordinal)));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    /// <summary>出站開始後才取消；由獨立持久化期限提交 Unknown，保留下一次查詢且沒有第二次送出。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task CallerCancellation_AfterSend_IsUnknownNotFailed()
    {
        await using var fixture = await LocalDbFixture.CreateAsync();
        var setup = await CreateUnknownAsync(fixture, FakeInvoiceScenario.Accepted, cancelDuringSend: true);
        Assert.Equal(1, setup.Channel.SendCount);
        setup.Clock.Now = setup.Clock.Now.AddMinutes(1);
        Assert.True(Assert.Single(await setup.ClaimAsync()).QueryRequired);
        Assert.Equal(InvoiceState.Unknown, (await setup.ReadAsync()).State);
    }

    /// <summary>從正常開立入口建立同賣方的待查作業，所有純值由當次測試獨立持有。</summary>
    private static async Task<UnknownSetup> CreateUnknownAsync(LocalDbFixture fixture,
        FakeInvoiceScenario scenario, bool canQuery = true, bool cancelDuringSend = false)
    {
        var seller = PlatformOutboxSeller();
        await InitializeAsync(fixture, seller);
        var invoices = new SqlInvoiceStore(fixture.ConnectionString);
        var issue = await NewService(seller, invoices).RequestIssueAsync(NewRequest("outbox-lookup"));
        var clock = new OutboxTestClock { Now = new FixedClock().GetUtcNow() };
        var outbox = new SqlOutboxStore(fixture.ConnectionString);
        var sql = new SqlIssueExecutionStore(fixture.ConnectionString, invoices);
        var executor = new OperationExecutor(invoices, sql, clock);
        using var caller = new CancellationTokenSource();
        var channel = new ScenarioChannel(clock, canQuery, cancelDuringSend ? caller : null);
        channel.Fake.SetScenario(seller.Scope.SellerId, issue.ChannelOrderNo!, scenario);
        var setup = new UnknownSetup(seller, Assert.IsType<Guid>(issue.InvoiceId), invoices, outbox, channel,
            clock, new UnknownResolver(sql, executor, clock));
        var lease = Assert.Single(await setup.ClaimAsync());
        Assert.True(await executor.ExecuteIssueAsync(seller, lease, channel, caller.Token));
        return setup;
    }

    /// <summary>單一 LocalDB 測試的物件所有權由夾具保留；本快照只借用服務及合成狀態。</summary>
    private sealed record UnknownSetup(SellerProfile Seller, Guid InvoiceId, SqlInvoiceStore Invoices,
        SqlOutboxStore Outbox, ScenarioChannel Channel, OutboxTestClock Clock, UnknownResolver Resolver)
    {
        /// <summary>依假時鐘以目前同賣方、全新 owner 領到期工作。</summary>
        public Task<System.Collections.Immutable.ImmutableArray<OutboxLease>> ClaimAsync() =>
            Outbox.ClaimAsync(Seller.Scope, Guid.NewGuid(), Clock.Now, Clock.Now.AddMinutes(2), 1, default);

        /// <summary>推進到指定時間，必須領到唯一的同原操作待查工作並等處理完。</summary>
        public async Task QueryNextAsync(TimeSpan delay)
        {
            Clock.Now = Clock.Now.Add(delay);
            var lease = Assert.Single(await ClaimAsync());
            Assert.True(lease.QueryRequired);
            await Resolver.ResolveAsync(Seller, lease, Channel, default);
        }

        /// <summary>以同一可信賣方讀取完整發票快照。</summary>
        public async Task<InvoiceSnapshot> ReadAsync() =>
            Assert.IsType<InvoiceSnapshot>(await Invoices.FindAsync(Seller.Scope, InvoiceId, default));
    }

    /// <summary>以逐案假時鐘推進排程，基類負責短期限計時器，所有呼叫在測試結束前排空。</summary>
    private sealed class OutboxTestClock : TimeProvider
    {
        /// <summary>本測試唯一控制的 UTC 時間。</summary>
        public DateTimeOffset Now { get; set; }

        /// <summary>回傳測試時間，不向 SQL 或通道取得。</summary>
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>包住合成通道以掌握原操作關聯與實際呼叫數，最多保留首尾兩筆純值。</summary>
    private sealed class ScenarioChannel(TimeProvider clock, bool canQuery, CancellationTokenSource? caller) : IInvoiceChannel
    {
        /// <summary>本案擁有的離線通道，未使用任何外部資料。</summary>
        public FakeInvoiceChannel Fake { get; } = new(clock);

        /// <summary>依案調整是否可權威查詢。</summary>
        public ChannelCapabilities Capabilities { get; } = new(canQuery, false, false);

        /// <summary>派送嘗試數，由單一測試依序讀寫。</summary>
        public int SendCount { get; private set; }

        /// <summary>實際使用權威查詢的次數。</summary>
        public int QueryCount { get; private set; }

        /// <summary>首次派送時的原發票、操作、冪等鍵與訂單。</summary>
        public (Guid Invoice, Guid Operation, string Key, string Order)? FirstSend { get; private set; }

        /// <summary>最後一次派送時的識別，可與原值精確比較。</summary>
        public (Guid Invoice, Guid Operation, string Key, string Order)? LastSend { get; private set; }

        /// <summary>只有內層已知合成代碼被採認。</summary>
        public bool IsKnownRejectionCode(OperationKind kind, string code) => Fake.IsKnownRejectionCode(kind, code);

        /// <summary>記錄開始出站，故障場景可讓原 caller 在此刻拉回等待。</summary>
        public Task<ChannelResult> SendAsync(SellerProfile profile, ChannelOperation operation,
            CancellationToken cancellationToken)
        {
            SendCount++;
            LastSend = (operation.Invoice.InvoiceId, operation.OperationId, operation.OperationKey,
                operation.Invoice.ChannelOrderNo);
            FirstSend ??= LastSend;
            if (caller is not null)
            {
                caller.Cancel();
                cancellationToken.ThrowIfCancellationRequested();
            }
            return Fake.SendAsync(profile, operation, cancellationToken);
        }

        /// <summary>確實同操作查詢後才增加權威查詢計數。</summary>
        public Task<ChannelLookup> QueryAsync(SellerProfile profile, ChannelOperation operation,
            CancellationToken cancellationToken)
        {
            QueryCount++;
            return Fake.QueryAsync(profile, operation, cancellationToken);
        }
    }
}
