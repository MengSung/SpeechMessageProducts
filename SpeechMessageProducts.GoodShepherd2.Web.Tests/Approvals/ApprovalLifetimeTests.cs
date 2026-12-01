/*
 * 檔案整體說明
 * 目的與定位：F9 啟動與 F11 推播的首次解析／關閉競爭離線整合，保護已接受 queue 事件不因尚未解析 gateway 而在停止時遺失。
 * 主要功能與流程：使用真 BoundedWebhookEventQueue、真 F9 lifecycle、真 F11 push owner、真 F5 gateway 與記錄 adapter，僅替換 SDK 和 HTTP 最底層。handler 故意等停止開始後才首次取 gateway，以 barrier 重現原競爭窗口。
 * 故障注入與斷言：Starting 必須只建立一次 transport、不送出或取得 lease；Stopping 在 handler barrier 期間不得完成，解除後一筆正式 F5 接受、queue 與四計數歸零，然後才關推播。
 * 使用邊界與維護：沒有外部網路或秘密，所有 TaskCompletionSource 只屬單案；finally 解除 barrier，依 queue／審核／推播順序完整 await，再由 fixture 釋放 diagnostics、manager、transport 與 Meter。離線結果不冒稱實機發送或手機顯示。
 */
using System.Text.Json;
using Line.Messaging;
using LineMessagingProcessor.AspNetCore.Webhooks;
using LineMessagingProcessor.AspNetCore.Webhooks.Queue;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SpeechMessage.Access;
using SpeechMessage.Approvals;
using SpeechMessage.Hosting.Observability;
using SpeechMessageProducts.GoodShepherd2.Web.Approvals;
using SpeechMessageProducts.GoodShepherd2.Web.Observability;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Health;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Approvals;

/// <summary>首次解析並非傳送權威，真正送出仍經 F5；關閉以實際工作完成而非計數假歸零驗證。</summary>
public sealed class ApprovalLifetimeTests
{
    /// <summary>停止時 handler 才第一次要 gateway，啟動預解析及 queue drain 必須確保它成功完成且資源回到基線。</summary>
    [Fact]
    public async Task ColdGateway_StartupPrimesWithoutSending_StopDrainsBeforeGatewayClose()
    {
        await using var f = new PushObservationFixture();
        var services = new ServiceCollection(); services.AddLogging(); services.AddSingleton(f.Meters); services.AddSingleton(f.Diagnostics);
        var state = new State(f); services.AddSingleton(state); services.AddScoped<IWebhookEnvelopeHandler, Handler>();
        services.AddBoundedWebhookQueue(new WebhookQueueOptions(8, 1));
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var queue = Assert.IsType<BoundedWebhookEventQueue>(provider.GetRequiredService<IWebhookEventQueue>());
        int transports = 0;
        await using var push = new GoodShepherd2PushLifetime(f.Organization, f.Manager, f.Credentials, f.Meters, f.Diagnostics, queue,
            () => { transports++; return new PushObservationFixture.ControlledTransport(); });
        state.Gateway = () => push.Gateway;
        await using var approvals = new DataverseApprovalService(_ => throw new InvalidOperationException("No approval SDK is used by this lifecycle test."),
            Mock.Of<IAccessPolicy>(), f.Diagnostics, "GoodShepherd2", f.Organization);
        await using var lifetime = new GoodShepherd2ApprovalLifetime(queue, approvals, push, f.Diagnostics);
        Task? stopping = null;
        try
        {
            await lifetime.StartingAsync(default);
            Assert.Equal(1, transports); Assert.Equal(0, f.LeaseAcquires);
            await queue.StartAsync(default);
            using var json = JsonDocument.Parse("{\"webhookEventId\":\"f9-cold-close\",\"type\":\"message\"}");
            var registration = new Mock<IWebhookEventRegistration>(MockBehavior.Strict);
            registration.Setup(r => r.CommitAsync(It.IsAny<CancellationToken>())).Returns(ValueTask.CompletedTask);
            Assert.True(await queue.TryEnqueueAsync(new WebhookEnvelope("2012804957", json.RootElement), registration.Object, default));
            await state.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            stopping = lifetime.StoppingAsync(default); Assert.False(stopping.IsCompleted);
        }
        finally
        {
            state.Release.TrySetResult();
            await (stopping ?? lifetime.StoppingAsync(default)).WaitAsync(TimeSpan.FromSeconds(20));
            await push.StoppingAsync(default); await queue.StopAsync(default);
        }
        await Assert.ThrowsAsync<ObjectDisposedException>(() => approvals.ResolveAsync(Guid.NewGuid(), "2012804957", "U11111111111111111111111111111111"));
        Assert.Equal(1, state.Accepted); Assert.Equal(1, transports); Assert.Equal(f.LeaseAcquires, f.LeaseReleases);
        Assert.Equal(new HostingMeterSnapshot(0, 0, 0, 0), f.Meters.GetSnapshot());
    }

    /// <summary>未知queue沒有可證明的排空契約，啟動與停止均拒絕；停止故障仍關審核且重複Dispose傳回同一故障，不建立transport。</summary>
    [Fact]
    public async Task UnsupportedQueue_FailsClosed_StillClosesApprovalsAndRetainsDisposal()
    {
        await using var f = new PushObservationFixture();
        var queue = Mock.Of<IWebhookEventQueue>(); int transports = 0;
        await using var push = new GoodShepherd2PushLifetime(f.Organization, f.Manager, f.Credentials, f.Meters, f.Diagnostics, queue,
            () => { transports++; return new PushObservationFixture.ControlledTransport(); });
        await using var approvals = new DataverseApprovalService(_ => throw new InvalidOperationException("No SDK expected."),
            Mock.Of<IAccessPolicy>(), f.Diagnostics, "GoodShepherd2", f.Organization);
        var lifetime = new GoodShepherd2ApprovalLifetime(queue, approvals, push, f.Diagnostics);
        await Assert.ThrowsAsync<InvalidOperationException>(() => lifetime.StartingAsync(default));
        var first = lifetime.DisposeAsync().AsTask(); var second = lifetime.DisposeAsync().AsTask(); Assert.Same(first, second);
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => first);
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => second));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => approvals.ResolveAsync(Guid.NewGuid(), "2012804957", "U11111111111111111111111111111111"));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => lifetime.StartingAsync(default));
        Assert.Equal(0, transports); Assert.Equal(0, f.LeaseAcquires); Assert.Equal(new HostingMeterSnapshot(0, 0, 0, 0), f.Meters.GetSnapshot());
    }

    /// <summary>只有本案 barrier 與借用 fixture，完成後不保留 envelope 或來源。</summary>
    private sealed class State(PushObservationFixture fixture)
    {
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Func<ILinePushGateway> Gateway { get; set; } = null!;
        internal int Accepted;
        /// <summary>真正 SDK／HTTP 工作仍由 gateway owner 追蹤並清理。</summary>
        internal async Task SendAsync(WebhookEnvelope envelope, CancellationToken ct)
        {
            Entered.TrySetResult(); await Release.Task.WaitAsync(ct);
            var result = await Gateway().SendAsync(fixture.Scope, [PushObservationFixture.User(1)], [new TextMessage("合成停止回覆")], MessageCategory.Transactional, envelope.CorrelationId, ct);
            Accepted = result.AcceptedRecipientCount;
        }
    }

    /// <summary>queue 建立且確定關閉的單事件 scope，沒有背景工作或自有資源。</summary>
    private sealed class Handler(State state) : IWebhookEnvelopeHandler
    {
        /// <summary>完整等待 barrier 與 F5，不把尚未處理完的事件當成已 drain。</summary>
        public async ValueTask HandleAsync(WebhookEnvelope envelope, CancellationToken cancellationToken) => await state.SendAsync(envelope, cancellationToken);
    }
}
