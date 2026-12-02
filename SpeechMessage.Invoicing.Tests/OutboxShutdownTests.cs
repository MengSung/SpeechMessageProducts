/*
檔案整體說明
目的與定位：在真 LocalDB 與可控制的合成通道驗證主機停止後的排空順序。
主要功能與流程：讓原開立操作進入在途，再要求停止。測試釋放合成通道後等待 Worker 完成，核對 SQL 租約、主機計時器與測試通道的取消註冊都釋放。
使用邊界與維護：資料庫、時鐘、Host DI 及通道皆為本案獨占，沒有財政部連線、外部權杖及正式字軌。測試以訊號等待代替猜測排程延遲；用短期限避免失敗時懸掛。夾具驗證沒有租約、沒有資料庫用戶連線，再清理合成庫。
*/
using Microsoft.Extensions.DependencyInjection;
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.AspNetCore.Outbox;
using SpeechMessage.Invoicing.Channels.Fake;
using SpeechMessage.Invoicing.Database;
using SpeechMessage.Invoicing.Domain;
using SpeechMessage.Invoicing.Models;
using SpeechMessage.Invoicing.TestSupport;
using Xunit;

namespace SpeechMessage.Invoicing.Tests;

/// <summary>使用 BackgroundService 真正的啟動及停止入口驗證正常排空邊界。</summary>
public sealed partial class IssuePersistenceTests
{
    /// <summary>停止後等待已經在途的一筆完成，並釋放租約、主機計時器及通道取消註冊。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task Shutdown_Drain_ReturnsToBaseline()
    {
        await using var fixture = await LocalDbFixture.CreateAsync();
        var seller = PlatformOutboxSeller();
        await InitializeAsync(fixture, seller);
        var invoices = new SqlInvoiceStore(fixture.ConnectionString);
        var store = new SqlOutboxStore(fixture.ConnectionString);
        var sql = new SqlIssueExecutionStore(fixture.ConnectionString, invoices);
        var service = NewService(seller, invoices);
        var issue = await service.RequestIssueAsync(NewRequest("outbox-drain"));
        var clock = new TrackingWorkerClock(new FixedClock().GetUtcNow());
        var channel = new BlockingOutboxChannel(clock);
        await using var provider = new ServiceCollection()
            .AddSingleton<ISellerProfileStore>(new FixedProfileStore(seller))
            .AddSingleton<IOutboxStore>(store)
            .AddSingleton<IInvoiceStore>(invoices)
            .AddSingleton(new OperationExecutor(invoices, sql, clock))
            .AddKeyedSingleton<IInvoiceChannel>(seller.ChannelName, channel)
            .BuildServiceProvider();
        using var worker = new InvoiceOutboxWorker(provider.GetRequiredService<IServiceScopeFactory>(),
            seller.Scope, clock);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await worker.StartAsync(timeout.Token);
        try
        {
            await channel.Started.Task.WaitAsync(timeout.Token);
            var stopped = worker.StopAsync(timeout.Token);
            Assert.False(stopped.IsCompleted);
            channel.Complete.TrySetResult();
            await stopped;
        }
        finally
        {
            channel.Complete.TrySetResult();
            await worker.StopAsync(CancellationToken.None);
        }

        Assert.Equal(0, clock.ActiveTimers);
        Assert.Equal(0, channel.ActiveRegistrations);
        Assert.Empty(await store.ClaimAsync(seller.Scope, Guid.NewGuid(), clock.GetUtcNow(),
            clock.GetUtcNow().AddMinutes(2), 1, CancellationToken.None));
        var invoiceId = Assert.IsType<Guid>(issue.InvoiceId);
        var snapshot = Assert.IsType<InvoiceSnapshot>(await invoices.FindAsync(seller.Scope, invoiceId, default));
        Assert.Equal(InvoiceState.Issued, snapshot.State);
    }

    /// <summary>同一測試的不可變賣方資料，不能回傳其他模式、產品或租戶。</summary>
    private sealed class FixedProfileStore(SellerProfile seller) : ISellerProfileStore
    {
        /// <summary>只回傳本案授權的同一產品、賣方型態及租戶。</summary>
        public Task<SellerProfile?> FindAsync(InvoicingCaller caller, CancellationToken cancellationToken) =>
            Task.FromResult(caller == new InvoicingCaller(seller.Scope.Product, seller.Scope.Kind, seller.Scope.TenantId)
                ? seller : null);

        /// <summary>完整核對同一賣方，無借出連線或呼叫端身分。</summary>
        public Task<SellerProfile?> FindByScopeAsync(SellerScope scope, CancellationToken cancellationToken) =>
            Task.FromResult(scope == seller.Scope ? seller : null);
    }

    /// <summary>使通道可在確切在途時停止；取消註冊由傳輸方法本身在退出時釋放。</summary>
    private sealed class BlockingOutboxChannel(TimeProvider clock) : IInvoiceChannel
    {
        /// <summary>本案實際接受後返回的合成證據來源。</summary>
        private readonly FakeInvoiceChannel inner = new(clock);
        /// <summary>目前合成傳輸擁有的註冊數。</summary>
        private int registrations;

        /// <summary>在註冊取消後告知測試可要求排空。</summary>
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>測試控制傳輸成功關閉的時刻。</summary>
        public TaskCompletionSource Complete { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>停止後須回到零的取消註冊數。</summary>
        public int ActiveRegistrations => Volatile.Read(ref registrations);
        /// <summary>本案只模擬首次送件，沒有真實查詢能力。</summary>
        public ChannelCapabilities Capabilities { get; } = new(false, false, false);

        /// <summary>此合成通道不採用任何拒絕碼。</summary>
        public bool IsKnownRejectionCode(OperationKind kind, string code) => false;

        /// <summary>只對本次工作擁有一個取消註冊，完成或取消均在返回以前 Dispose。</summary>
        public async Task<ChannelResult> SendAsync(SellerProfile profile, ChannelOperation operation,
            CancellationToken cancellationToken)
        {
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Interlocked.Increment(ref registrations);
            try
            {
                using var registration = cancellationToken.Register(() => completion.TrySetCanceled(cancellationToken));
                Started.TrySetResult();
                var ended = await Task.WhenAny(completion.Task, Complete.Task);
                await ended;
                return await inner.SendAsync(profile, operation, cancellationToken);
            }
            finally
            {
                Interlocked.Decrement(ref registrations);
            }
        }

        /// <summary>若錯誤呼叫未啟用的查詢就立即讓測試失敗。</summary>
        public Task<ChannelLookup> QueryAsync(SellerProfile profile, ChannelOperation operation,
            CancellationToken cancellationToken) => throw new InvalidOperationException("No synthetic query expected.");
    }

    /// <summary>替主機的真正短計時器計次；計時器由呼叫端擁有並在退出時釋放。</summary>
    private sealed class TrackingWorkerClock(DateTimeOffset time) : TimeProvider
    {
        /// <summary>仍由本案主機持有的計時器數目。</summary>
        private int timers;
        /// <summary>供排空測試核對的目前計時器數。</summary>
        public int ActiveTimers => Volatile.Read(ref timers);

        /// <summary>僅固定業務時間；計時器仍依真實經過時間取消。</summary>
        public override DateTimeOffset GetUtcNow() => time;

        /// <summary>借用真正計時器並回傳具有可觀測釋放結果的唯一 wrapper。</summary>
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            Interlocked.Increment(ref timers);
            return new TrackingWorkerTimer(timer, () => Interlocked.Decrement(ref timers));
        }
    }

    /// <summary>每個計時器唯一擁有者，同步及非同步釋放合計只調整一次計數。</summary>
    private sealed class TrackingWorkerTimer(ITimer timer, Action onDispose) : ITimer
    {
        /// <summary>釋放時原子取走實際計時器，避免重複釋放。</summary>
        private ITimer? owned = timer;

        /// <summary>計時器仍存活時保留主機提供的變更語意。</summary>
        public bool Change(TimeSpan dueTime, TimeSpan period) => owned?.Change(dueTime, period) ?? false;

        /// <summary>同步釋放計時器後扣掉責任計數。</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref owned, null) is { } active)
            {
                active.Dispose();
                onDispose();
            }
        }

        /// <summary>非同步等待實際計時器排空後扣掉責任計數。</summary>
        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref owned, null) is { } active)
            {
                await active.DisposeAsync();
                onDispose();
            }
        }
    }
}
