/*
檔案整體說明
目的與定位：以真正 SQL 操作及假通道測試送件佇列的領取、隔離、到期接手與回收。
主要功能與流程：使用一個合成賣方建立 200 件正常業務意圖，兩個獨立工作者同步掃描，各自領取後送出。另一項測試以假時鐘跨越租約截止，並驗證他賣方及舊持有者不可交還接手者的工作。
使用邊界與維護：本案的資料庫、時鐘與通道只含合成資料。每筆 SQL 命令由作業完成後釋放；所有工作者都排空後，由夾具清除資料庫，不接觸財政部或正式字軌。
*/
using System.Collections.Concurrent;
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Channels.Fake;
using SpeechMessage.Invoicing.Database;
using SpeechMessage.Invoicing.Domain;
using SpeechMessage.Invoicing.Models;
using SpeechMessage.Invoicing.TestSupport;
using Xunit;

namespace SpeechMessage.Invoicing.Tests;

/// <summary>以與開立驗收相同的真實儲存層測試租約持有者與通道派送。</summary>
public sealed partial class IssuePersistenceTests
{
    /// <summary>兩個獨立擁有者競爭 200 筆工作；每張只存一筆受理，所有工作完成後佇列清空。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task Outbox_TwoWorkersConcurrent_EachOperationSentOnce()
    {
        await using var fixture = await LocalDbFixture.CreateAsync();
        var seller = PlatformOutboxSeller();
        await InitializeAsync(fixture, seller);
        var invoices = new SqlInvoiceStore(fixture.ConnectionString);
        var service = NewService(seller, invoices);
        var clock = new FixedClock();
        var channel = new CountingOutboxChannel(clock);
        var now = clock.GetUtcNow();
        foreach (var id in Enumerable.Range(1, 200))
        {
            await service.RequestIssueAsync(NewRequest(FormattableString.Invariant($"outbox-load-{id}")));
        }

        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task WorkAsync()
        {
            var outbox = new SqlOutboxStore(fixture.ConnectionString);
            var executor = new OperationExecutor(invoices,
                new SqlIssueExecutionStore(fixture.ConnectionString, invoices), clock);
            await start.Task;
            while (true)
            {
                var batch = await outbox.ClaimAsync(seller.Scope, Guid.NewGuid(), now, now.AddMinutes(2), 8, default);
                if (batch.IsEmpty)
                {
                    return;
                }

                foreach (var lease in batch)
                {
                    Assert.True(await executor.ExecuteIssueAsync(seller, lease, channel));
                }
            }
        }

        var firstWorker = WorkAsync();
        var secondWorker = WorkAsync();
        start.SetResult();
        await Task.WhenAll(firstWorker, secondWorker);
        Assert.Equal(200, channel.Sends.Count);
        Assert.All(channel.Sends.Values, count => Assert.Equal(1, count));
        int[] expectedCounts = [200, 200, 200, 0];
        Assert.Equal(expectedCounts, await CountsAsync(fixture));
    }

    /// <summary>在到期前拒絕第二持有者，接手後舊租約與其他賣方都不能交還。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task Outbox_LeaseExpired_OtherWorkerTakesOver()
    {
        await using var fixture = await LocalDbFixture.CreateAsync();
        var seller = PlatformOutboxSeller();
        var otherSeller = NewSeller();
        await InitializeAsync(fixture, seller, otherSeller);
        var invoices = new SqlInvoiceStore(fixture.ConnectionString);
        await NewService(seller, invoices).RequestIssueAsync(NewRequest("outbox-takeover"));
        var now = new FixedClock().GetUtcNow();
        var outbox = new SqlOutboxStore(fixture.ConnectionString);
        var first = Assert.Single(await outbox.ClaimAsync(seller.Scope, Guid.NewGuid(),
            now, now.AddMinutes(1), 1, default));
        Assert.Empty(await outbox.ClaimAsync(seller.Scope, Guid.NewGuid(), now.AddSeconds(59),
            now.AddMinutes(2), 1, default));
        Assert.Empty(await outbox.ClaimAsync(otherSeller.Scope, Guid.NewGuid(), now.AddMinutes(1),
            now.AddMinutes(2), 1, default));

        var taken = Assert.Single(await outbox.ClaimAsync(seller.Scope, Guid.NewGuid(), now.AddMinutes(1),
            now.AddMinutes(2), 1, default));
        Assert.Equal(first.OperationId, taken.OperationId);
        Assert.NotEqual(first.Owner, taken.Owner);
        Assert.False(taken.QueryRequired);
        Assert.False(await outbox.ReleaseAsync(seller.Scope, first, default));
        Assert.False(await outbox.ReleaseAsync(otherSeller.Scope, taken, default));
        Assert.True(await outbox.ReleaseAsync(seller.Scope, taken, default));
    }

    /// <summary>返回只屬於本案 SQL 的合成平台賣方，沒有任何網路組態或秘密。</summary>
    private static SellerProfile PlatformOutboxSeller() => NewSeller() with
    {
        Scope = new SellerScope(Guid.NewGuid(), "GS", SellerKind.Platform, null),
        TransmissionEnabled = true
    };

    /// <summary>單一測試使用的有界假通道裝飾，計算實際送出的每筆原操作；擁有的計數最多為合成測試的 200 筆。</summary>
    private sealed class CountingOutboxChannel(TimeProvider clock) : IInvoiceChannel
    {
        /// <summary>離線真實合成行為，不建立連線或計時器。</summary>
        private readonly FakeInvoiceChannel inner = new(clock);

        /// <summary>這次執行每個持久操作的呼叫總數，各執行者原子增量。</summary>
        public ConcurrentDictionary<Guid, int> Sends { get; } = new();

        /// <summary>沿用內層合成通道的能力宣告。</summary>
        public ChannelCapabilities Capabilities => inner.Capabilities;

        /// <summary>只採認內層測試本身公開的合成拒絕碼。</summary>
        public bool IsKnownRejectionCode(OperationKind kind, string code) => inner.IsKnownRejectionCode(kind, code);

        /// <summary>原子計數後將同一原操作及其範圍傳給合成通道。</summary>
        public Task<ChannelResult> SendAsync(SellerProfile profile, ChannelOperation operation,
            CancellationToken cancellationToken)
        {
            Sends.AddOrUpdate(operation.OperationId, 1, static (_, count) => count + 1);
            return inner.SendAsync(profile, operation, cancellationToken);
        }

        /// <summary>維持原關聯及賣方，委派離線權威查詢。</summary>
        public Task<ChannelLookup> QueryAsync(SellerProfile profile, ChannelOperation operation,
            CancellationToken cancellationToken) => inner.QueryAsync(profile, operation, cancellationToken);
    }
}
