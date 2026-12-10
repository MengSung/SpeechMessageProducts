/*
 * 檔案整體說明
 *
 * 目的與定位：保護 G4-1 durable paid-event publisher 對 G4-5 的重播與確認契約。
 * 主要流程：使用案例自有的 outbox fake 與消費 delegate 驗證原事件逐欄讀回、成功後 ack、
 * 已完成事件冪等重送，以及 consumer／ack 失敗時不把 Pending 假裝完成。
 * 使用邊界與維護：所有依賴都是記憶體替身，不建立 Host、SDK lease、背景工作或網路資源。
 * 每個測試建立獨立 fake；消費異常及 caller cancellation 是明確故障注入。
 * 失敗與驗證：決定性斷言為 consumer 只收到原 EventId，consumer 失敗時 Ack 次數為零，
 * ack 失敗向 dispatcher 傳遞，且已 Dispatched 的事件不再次呼叫消費者。
 * 這些案例驗離線投遞契約，不代表 D365 outbox 欄鍵已發布或 LiveGS2 已執行。
 */
using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessageProducts.GoodShepherd.Core.Billing;
using SpeechMessageProducts.GoodShepherd.Core.InvoiceBridge;
using SpeechMessageProducts.GoodShepherd2.Web.Billing;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Billing;

/// <summary>驗證 paid-event 發出端只確認 consumer 成功處理的原 EventId。</summary>
public sealed class BillingPaidEventPublisherTests
{
    private static readonly BillingPaidEvent Message = new(
        Guid.Parse("11111111-1111-4111-8111-111111111111"),
        Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa"),
        Guid.Parse("bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb"),
        "GS2BILLINGORDER0001", 100m, "TWD",
        DateTimeOffset.Parse("2026-12-10T04:00:00+00:00", CultureInfo.InvariantCulture));

    /// <summary>完整 await consumer 後才以原 EventId ack，且不替換任何租戶或付款資料。</summary>
    [Fact]
    public async Task PublishPaidAsync_ConsumesAuthoritativeEventBeforeAcknowledging()
    {
        var outbox = new FakeOutbox(new BillingPaidEventOutboxEntry(Message, false));
        BillingPaidEvent? consumed = null;
        var publisher = new BillingPaidEventPublisher(outbox, (message, _) =>
        {
            consumed = message;
            return Task.FromResult(InvoiceBridgeResult.HandedOff);
        });

        await publisher.PublishPaidAsync(Message, CancellationToken.None);

        Assert.Equal(Message, consumed);
        Assert.Equal(Message.EventId, outbox.AcknowledgedEventId);
        Assert.Equal(1, outbox.ReadCount);
        Assert.Equal(1, outbox.AcknowledgeCount);
    }

    /// <summary>consumer 可能已部分執行或回應遺失；任何例外都必須讓 Pending 留給同鍵恢復。</summary>
    [Fact]
    public async Task PublishPaidAsync_ConsumerFailure_LeavesOriginalOutboxUnacknowledged()
    {
        var failure = new InvalidOperationException("synthetic invoice consumer failure");
        var outbox = new FakeOutbox(new BillingPaidEventOutboxEntry(Message, false));
        var publisher = new BillingPaidEventPublisher(outbox, (_, _) =>
            Task.FromException<InvoiceBridgeResult>(failure));

        var observed = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            publisher.PublishPaidAsync(Message, CancellationToken.None));

        Assert.Same(failure, observed);
        Assert.Equal(0, outbox.AcknowledgeCount);
        Assert.False(outbox.Entry!.IsDispatched);
    }

    /// <summary>若 consumer 已成功但 ack 失敗，保留未知提交並讓同 EventId 重播。</summary>
    [Fact]
    public async Task PublishPaidAsync_AcknowledgementFailure_PropagatesForSameKeyRecovery()
    {
        var failure = new TimeoutException("synthetic outbox acknowledgement timeout");
        var outbox = new FakeOutbox(new BillingPaidEventOutboxEntry(Message, false), failure);
        int consumed = 0;
        var publisher = new BillingPaidEventPublisher(outbox, (message, _) =>
        {
            Assert.Equal(Message.EventId, message.EventId);
            consumed++;
            return Task.FromResult(InvoiceBridgeResult.HandedOff);
        });

        var observed = await Assert.ThrowsAsync<TimeoutException>(() =>
            publisher.PublishPaidAsync(Message, CancellationToken.None));

        Assert.Same(failure, observed);
        Assert.Equal(1, consumed);
        Assert.Equal(Message.EventId, outbox.AcknowledgedEventId);
        Assert.False(outbox.Entry!.IsDispatched);
    }

    /// <summary>發票橋回報 Deferred 時仍保留原 Pending，讓 outbox 以相同 EventId 稍後重播。</summary>
    [Fact]
    public async Task PublishPaidAsync_DeferredConsumerResult_LeavesOriginalOutboxPending()
    {
        var outbox = new FakeOutbox(new BillingPaidEventOutboxEntry(Message, false));
        var publisher = new BillingPaidEventPublisher(outbox, (_, _) =>
            Task.FromResult(InvoiceBridgeResult.Deferred));

        await publisher.PublishPaidAsync(Message, CancellationToken.None);

        Assert.Equal(0, outbox.AcknowledgeCount);
        Assert.False(outbox.Entry!.IsDispatched);
    }

    /// <summary>已持久標成 Dispatched 的原事件重送不得再次呼叫 G4-5 consumer。</summary>
    [Fact]
    public async Task PublishPaidAsync_AlreadyDispatched_ReturnsWithoutConsumingAgain()
    {
        var outbox = new FakeOutbox(new BillingPaidEventOutboxEntry(Message, true));
        int consumed = 0;
        var publisher = new BillingPaidEventPublisher(outbox, (_, _) =>
        {
            consumed++;
            return Task.FromResult(InvoiceBridgeResult.HandedOff);
        });

        await publisher.PublishPaidAsync(Message, CancellationToken.None);

        Assert.Equal(0, consumed);
        Assert.Equal(0, outbox.AcknowledgeCount);
    }

    /// <summary>outbox 中同一 EventId 若內容漂移，必須在 consumer 前整筆拒絕。</summary>
    [Fact]
    public async Task PublishPaidAsync_EventIdContentMismatch_RejectsBeforeConsumer()
    {
        var conflicting = Message with { Amount = 101m };
        var outbox = new FakeOutbox(new BillingPaidEventOutboxEntry(conflicting, false));
        int consumed = 0;
        var publisher = new BillingPaidEventPublisher(outbox, (_, _) =>
        {
            consumed++;
            return Task.FromResult(InvoiceBridgeResult.HandedOff);
        });

        await Assert.ThrowsAsync<BillingPersistenceContractException>(() =>
            publisher.PublishPaidAsync(Message, CancellationToken.None));

        Assert.Equal(0, consumed);
        Assert.Equal(0, outbox.AcknowledgeCount);
    }

    /// <summary>不完整事件在讀取或觸碰持久 outbox 前拒絕。</summary>
    [Fact]
    public async Task PublishPaidAsync_InvalidEvent_RejectsBeforeOutboxAccess()
    {
        var outbox = new FakeOutbox(new BillingPaidEventOutboxEntry(Message, false));
        var publisher = new BillingPaidEventPublisher(outbox, (_, _) =>
            Task.FromResult(InvoiceBridgeResult.HandedOff));

        await Assert.ThrowsAsync<BillingPersistenceContractException>(() => publisher.PublishPaidAsync(
            Message with { Currency = string.Empty }, CancellationToken.None));

        Assert.Equal(0, outbox.ReadCount);
        Assert.Equal(0, outbox.AcknowledgeCount);
    }

    /// <summary>此案例擁有所有可變狀態，模擬 outbox 只有成功 ack 後才變更狀態。</summary>
    private sealed class FakeOutbox(BillingPaidEventOutboxEntry entry, Exception? acknowledgeFailure = null)
        : IBillingPaidEventOutbox
    {
        public BillingPaidEventOutboxEntry? Entry { get; private set; } = entry;
        public Guid? AcknowledgedEventId { get; private set; }
        public int ReadCount { get; private set; }
        public int AcknowledgeCount { get; private set; }

        /// <summary>依原 EventId 回傳此測試案例擁有的 detached immutable event。</summary>
        public Task<BillingPaidEventOutboxEntry?> ReadAsync(BillingPaidEvent expected, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReadCount++;
            return Task.FromResult(Entry?.Message.EventId == expected.EventId ? Entry : null);
        }

        /// <summary>注入 ack 成功或失敗；只有成功才把本地 fake row 變成 Dispatched。</summary>
        public Task MarkDispatchedAsync(BillingPaidEvent expected, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AcknowledgeCount++;
            AcknowledgedEventId = expected.EventId;
            if (acknowledgeFailure is not null)
                return Task.FromException(acknowledgeFailure);
            Entry = new BillingPaidEventOutboxEntry(expected, true);
            return Task.CompletedTask;
        }
    }
}
