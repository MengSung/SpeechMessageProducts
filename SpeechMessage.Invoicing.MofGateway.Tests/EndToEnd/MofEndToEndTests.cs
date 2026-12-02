/*
檔案整體說明
目的與定位：經本機 SQL、電子發票服務、送件工作者與合成直連通道，驗證電子發票開立與離線排空。
主要功能與流程：先建立受授權的開立意圖，經 LocalDB 領件、MIG 產生、合成回執解析與實際狀態更新。同一來源只送一次，缺回執時跨越退避後再領原工作。
使用邊界與維護：每案使用單一合成賣方、時鐘、服務容器及假傳輸。停機在傳輸已持有取消等待時開始，測試明確放行它，再核對租約、計時器與取消等待歸零。測試擁有所有資源，先排空工作者、再釋放容器與傳輸，最後由 LocalDB 夾具驗證連線已歸還並刪除合成庫。全程只執行離線驗收。
*/
using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.AspNetCore.Outbox;
using SpeechMessage.Invoicing.Database;
using SpeechMessage.Invoicing.Domain;
using SpeechMessage.Invoicing.Models;
using SpeechMessage.Invoicing.MofGateway.Channels;
using SpeechMessage.Invoicing.MofGateway.Tests.Channels;
using SpeechMessage.Invoicing.Sellers;
using SpeechMessage.Invoicing.Services;
using SpeechMessage.Invoicing.TestSupport;
using Xunit;

namespace SpeechMessage.Invoicing.MofGateway.Tests.EndToEnd;

/// <summary>啟動產品工作者的公開入口，用真實 SQL 資料列判斷是否送件及完成。</summary>
public sealed partial class MofEndToEndTests
{
    /// <summary>核對受理後的權威開立材料與日期，同一來源重試讀回原發票，只有一筆出站。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task EndToEnd_FakeTransport_IssueReachesIssued()
    {
        await using var database = await LocalDbFixture.CreateAsync();
        await using var transport = new OfflineMofTransport();
        var path = await CreatePathAsync(database, transport);
        await using var services = path.Services;
        using var worker = path.Worker;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var original = await path.RequestAsync("same-source", timeout.Token);
        await worker.StartAsync(timeout.Token);
        try
        {
            var invoice = await WaitForValueAsync(async () =>
            {
                var snapshot = await path.Invoices.FindAsync(path.Seller.Scope, original, timeout.Token);
                return snapshot?.State == InvoiceState.Issued ? snapshot : null;
            }, timeout.Token);
            Assert.Equal(OfflineMofCase.InvoiceNumber, invoice.InvoiceNumber);
            Assert.Equal(OfflineMofCase.IssuedAt, invoice.IssuedAtUtc);
            Assert.Null(invoice.DepositedAtUtc);
            Assert.Equal(original, await path.RequestAsync("same-source", timeout.Token));
        }
        finally
        {
            await StopAsync(worker);
        }

        Assert.Equal("F0401", Assert.Single(transport.Submissions));
        Assert.Equal(1, transport.ReadCount);
        Assert.Equal(new WorkCounts(0, 0, 0), await ReadWorkAsync(database, timeout.Token));
    }

    /// <summary>注入缺檔。原工作再度由公開主機領到並處理，但沒有權威查詢，仍只保留原送出。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task EndToEnd_FakeTransport_UnknownNeverAutoResent()
    {
        await using var database = await LocalDbFixture.CreateAsync();
        await using var transport = new OfflineMofTransport("missing");
        var path = await CreatePathAsync(database, transport);
        await using var services = path.Services;
        using var worker = path.Worker;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var original = await path.RequestAsync("missing-once", timeout.Token);
        var first = Assert.IsType<InvoiceSnapshot>(await path.Invoices.FindAsync(path.Seller.Scope, original, timeout.Token));
        await worker.StartAsync(timeout.Token);
        try
        {
            await WaitForValueAsync(async () =>
            {
                var counts = await ReadWorkAsync(database, timeout.Token);
                return counts == new WorkCounts(1, 1, 0) ? counts : null;
            }, timeout.Token);
            path.Clock.Advance(TimeSpan.FromMinutes(1));
            await WaitForValueAsync(async () =>
            {
                var counts = await ReadWorkAsync(database, timeout.Token);
                return counts == new WorkCounts(2, 1, 0) ? counts : null;
            }, timeout.Token);
        }
        finally
        {
            await StopAsync(worker);
        }

        var invoice = Assert.IsType<InvoiceSnapshot>(await path.Invoices.FindAsync(path.Seller.Scope, original, timeout.Token));
        Assert.Equal(InvoiceState.Unknown, invoice.State);
        Assert.Equal(first.ChannelOrderNo, invoice.ChannelOrderNo);
        Assert.Null(invoice.InvoiceNumber);
        Assert.Equal("F0401", Assert.Single(transport.Submissions));
        Assert.Equal(1, transport.ReadCount);
        Assert.Equal(0, path.Clock.ActiveTimers);
    }

    /// <summary>停機等待在途工作完成。等待及租約須先證明存在，之後核對三類資源與 SQL 連線基線。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task EndToEnd_Shutdown_DrainReturnsToBaseline()
    {
        await using var database = await LocalDbFixture.CreateAsync();
        await using var transport = new OfflineMofTransport("pause");
        var path = await CreatePathAsync(database, transport);
        await using var services = path.Services;
        using var worker = path.Worker;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var original = await path.RequestAsync("drain", timeout.Token);
        await worker.StartAsync(timeout.Token);
        try
        {
            await transport.Entered.Task.WaitAsync(timeout.Token);
            Assert.Equal(1, transport.ActiveTransfers);
            Assert.Equal(1, (await ReadWorkAsync(database, timeout.Token)).Leases);
            Assert.True(path.Clock.ActiveTimers > 0);
            var stopping = worker.StopAsync(timeout.Token);
            Assert.False(stopping.IsCompleted);
            transport.Resume.TrySetResult();
            await stopping;
        }
        finally
        {
            transport.Resume.TrySetResult();
            await StopAsync(worker);
        }

        Assert.Equal(0, path.Clock.ActiveTimers);
        Assert.Equal(0, transport.ActiveTransfers);
        Assert.Equal(0, transport.ActiveStreams);
        Assert.Equal(new WorkCounts(0, 0, 0), await ReadWorkAsync(database, timeout.Token));
        var invoice = Assert.IsType<InvoiceSnapshot>(await path.Invoices.FindAsync(path.Seller.Scope, original, timeout.Token));
        Assert.Equal(InvoiceState.Issued, invoice.State);
        Assert.Equal("F0401", Assert.Single(transport.Submissions));
    }

    /// <summary>建立同一 SQL 賣方的服務組合與獨立工作者，初始連線在回傳之前關閉。</summary>
    private static async Task<OfflinePath> CreatePathAsync(LocalDbFixture database, OfflineMofTransport transport,
        IMofOutboundDocuments? documents = null)
    {
        var (seller, operation) = OfflineMofCase.Issue();
        await using var setup = new SqlConnection(database.ConnectionString);
        await setup.OpenAsync();
        await InvoicingSchema.ApplyAsync(setup);
        using var command = setup.CreateCommand();
        command.CommandTimeout = 10;
        command.CommandText = """
            INSERT einv.SellerProfile
                (SellerId, Product, SellerKind, TenantId, TaxId, DisplayName, Address, ChannelName,
                 IssueMode, Environment, CredentialEpoch, TransmissionEnabled)
            VALUES (@id, @product, 0, NULL, @tax, @name, @address, @channel, 0, 0, @epoch, 1);
            """;
        command.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = seller.Scope.SellerId;
        command.Parameters.Add("@product", SqlDbType.VarChar, 32).Value = seller.Scope.Product;
        command.Parameters.Add("@tax", SqlDbType.Char, 8).Value = seller.TaxId;
        command.Parameters.Add("@name", SqlDbType.NVarChar, 120).Value = seller.DisplayName;
        command.Parameters.Add("@address", SqlDbType.NVarChar, 100).Value = seller.Address!;
        command.Parameters.Add("@channel", SqlDbType.VarChar, 40).Value = seller.ChannelName;
        command.Parameters.Add("@epoch", SqlDbType.BigInt).Value = seller.CredentialEpoch;
        await command.ExecuteNonQueryAsync();

        var clock = new ObservableClock();
        var profiles = new SqlSellerProfileStore(database.ConnectionString);
        var invoices = new SqlInvoiceStore(database.ConnectionString);
        var execution = new SqlIssueExecutionStore(database.ConnectionString, invoices);
        var executor = new OperationExecutor(invoices, execution, clock);
        var channel = OfflineMofCase.Channel(transport, documents, clock);
        var services = new ServiceCollection()
            .AddSingleton<ISellerProfileStore>(profiles)
            .AddSingleton<IInvoiceStore>(invoices)
            .AddSingleton<IOutboxStore>(new SqlOutboxStore(database.ConnectionString))
            .AddSingleton(executor)
            .AddSingleton(new UnknownResolver(execution, executor, clock))
            .AddKeyedSingleton<IInvoiceChannel>(seller.ChannelName, channel)
            .BuildServiceProvider();
        var worker = new InvoiceOutboxWorker(services.GetRequiredService<IServiceScopeFactory>(), seller.Scope, clock);
        var service = new InvoicingService(new OfflineCaller(seller.Scope), new SellerResolver(profiles), invoices, clock);
        var request = operation.Invoice.Request with
        {
            Lines = [operation.Invoice.Request.Lines[0] with { UnitPrice = 105m, Amount = 105m }]
        };
        return new(seller, service, request, invoices, services, worker, clock, channel);
    }

    /// <summary>從合成庫讀取工作計數，不借出 SQL 連線、命令或讀取器。</summary>
    private static async Task<WorkCounts> ReadWorkAsync(LocalDbFixture database, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        using var command = connection.CreateCommand();
        command.CommandTimeout = 10;
        command.CommandText = """
            SELECT COALESCE(MAX(AttemptCount), 0), COUNT(CASE WHEN QueryRequired = 1 THEN 1 END), COUNT(LeaseOwner)
            FROM einv.Outbox;
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        Assert.True(await reader.ReadAsync(cancellationToken));
        return new(reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2));
    }

    /// <summary>等待實際可見的資料庫狀態。外層測試期限中斷所有未完成等待。</summary>
    private static async Task<T> WaitForValueAsync<T>(Func<Task<T?>> read, CancellationToken cancellationToken)
        where T : class
    {
        var value = await read();
        while (value is null)
        {
            await Task.Delay(20, cancellationToken);
            value = await read();
        }
        return value;
    }

    /// <summary>用獨立短期限完成停止並觀測原背景工作的例外，主測試取消不能略過清理。</summary>
    private static async Task StopAsync(InvoiceOutboxWorker worker)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        await worker.StopAsync(deadline.Token);
        if (worker.ExecuteTask is { } execution)
        {
            await execution.WaitAsync(deadline.Token);
        }
    }

    /// <summary>合成庫中的工作狀態統計，僅保有純量。</summary>
    private sealed record WorkCounts(int Attempts, int PendingQueries, int Leases);

    /// <summary>固定可信的合成呼叫上下文。授權與請求本文無關，沒有連線或登入資料。</summary>
    private sealed class OfflineCaller(SellerScope scope) : IInvoicingCallerScope
    {
        /// <summary>交給核心服務本案由主機驗證的賣方範圍。</summary>
        public ValueTask<InvoicingCaller?> GetVerifiedCallerAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<InvoicingCaller?>(new(scope.Product, scope.Kind, scope.TenantId));
    }

    /// <summary>一次測試擁有的各使用階段資源，須先停工作者，再釋放容器及測試庫。</summary>
    private sealed record OfflinePath(SellerProfile Seller, InvoicingService Service, IssueRequest Request,
        SqlInvoiceStore Invoices, ServiceProvider Services, InvoiceOutboxWorker Worker, ObservableClock Clock,
        IInvoiceChannel Channel)
    {
        /// <summary>由產品公開入口得到新建或原有發票的穩定識別。</summary>
        internal async Task<Guid> RequestAsync(string sourceId, CancellationToken cancellationToken)
        {
            var result = await Service.RequestIssueAsync(Request with { SourceId = sourceId }, cancellationToken);
            return Assert.IsType<Guid>(result.InvoiceId);
        }
    }

    /// <summary>維持真實等待時間，允許測試原子推進業務時鐘；工作者必須在退出前釋放計時器。</summary>
    private sealed class ObservableClock : TimeProvider
    {
        private long offsetTicks;
        private int activeTimers;

        /// <summary>由此時鐘派發且尚未交還的計時器數。</summary>
        internal int ActiveTimers => Volatile.Read(ref activeTimers);

        /// <summary>安全推進同案 UTC，不撤銷已在途的等待。</summary>
        internal void Advance(TimeSpan elapsed) => Interlocked.Add(ref offsetTicks, elapsed.Ticks);

        /// <summary>依固定測試起點與當前位移提供業務時間。</summary>
        public override DateTimeOffset GetUtcNow() => OfflineMofCase.IssuedAt.AddTicks(Interlocked.Read(ref offsetTicks));

        /// <summary>呼叫端接管唯一計時器，Dispose 後計數只減一次。</summary>
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            Interlocked.Increment(ref activeTimers);
            return new CountedTimer(timer, this);
        }

        /// <summary>確保同步與非同步釋放共用唯一所有權。</summary>
        private sealed class CountedTimer(ITimer inner, ObservableClock clock) : ITimer
        {
            private ITimer? active = inner;

            /// <summary>轉交仍有效的計時器排程變更。</summary>
            public bool Change(TimeSpan dueTime, TimeSpan period) =>
                Volatile.Read(ref active)?.Change(dueTime, period) ?? false;

            /// <summary>釋放內部計時器後減少留存計數。</summary>
            public void Dispose()
            {
                if (Interlocked.Exchange(ref active, null) is { } timer)
                {
                    timer.Dispose();
                    Interlocked.Decrement(ref clock.activeTimers);
                }
            }

            /// <summary>等候內部工作排空後才減少留存計數。</summary>
            public async ValueTask DisposeAsync()
            {
                if (Interlocked.Exchange(ref active, null) is { } timer)
                {
                    await timer.DisposeAsync();
                    Interlocked.Decrement(ref clock.activeTimers);
                }
            }
        }
    }
}
