/*
檔案整體說明
目的與定位：驗證 SpeechMessageOaEventHandler 只將已驗簽 queue envelope 中的 T00 user follow 指派到 A0，不把其他 Channel、群組來源或模糊 JSON 當成申請人事件。
主要功能與流程：以真正 WebhookEnvelope clone 合成事件，對照固定 T00／event type／source type／userId 的 matching 規則；對有效事件注入嚴格 RichMenu workflow 並觀察一次指派。
故障注入與決定性斷言：workflow 以同一 IOException 故障注入時 handler 原樣傳播；預先取消的 queue token 會在 workflow 前取消；錯 Channel、非 follow、group source、錯 userId 及重複巢狀欄位均不觸發 workflow。
資源與隔離：每案 JsonDocument 由 using 擁有，WebhookEnvelope 複製事件後切斷來源文件；Moq workflow 是案例區域替身，不建網路、D365 lease、背景工作、timer 或共享 cache。測試不連 LINE，僅保護事件解析及生命週期委派契約。
*/
using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LineMessagingProcessor.AspNetCore.Webhooks;
using LineMessagingProcessor.RichMenus;
using Moq;
using SpeechMessageProducts.GoodShepherd2.Web.Webhooks.SpeechMessageOa;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Webhooks.SpeechMessageOa;

/// <summary>保護 T00 follow/userId 與一次性 A0 workflow 呼叫的事件邊界。</summary>
public sealed class SpeechMessageOaEventHandlerTests
{
    private const string ChannelId = "2012805999";
    private const string UserId = "U0123456789ABCDEF0123456789ABCDEF";

    /// <summary>只有唯一有效的 T00 user follow 可被此 handler 接管。</summary>
    [Fact]
    public async Task Handler_T00UserFollow_AssignsA0()
    {
        var workflow = new Mock<ILineRichMenuAssignmentWorkflow>(MockBehavior.Strict);
        workflow.Setup(service => service.AssignOrThrowAsync(UserId, "A0", It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        var handler = CreateHandler(workflow.Object);
        using var document = Event("follow", $"\"source\":{{\"type\":\"user\",\"userId\":\"{UserId}\"}}");
        var envelope = new WebhookEnvelope(ChannelId, document.RootElement);

        Assert.True(handler.CanHandle(envelope));
        await handler.HandleAsync(envelope, CancellationToken.None);

        workflow.VerifyAll();
    }

    /// <summary>非 T00、非 follow、非 user、非法 ID 或重複 nested key 都不能呼叫 RichMenu workflow。</summary>
    [Theory]
    [InlineData("2012805998", "follow", "\"source\":{\"type\":\"user\",\"userId\":\"U0123456789ABCDEF0123456789ABCDEF\"}")]
    [InlineData("2012805999", "message", "\"source\":{\"type\":\"user\",\"userId\":\"U0123456789ABCDEF0123456789ABCDEF\"}")]
    [InlineData("2012805999", "follow", "\"source\":{\"type\":\"group\",\"userId\":\"U0123456789ABCDEF0123456789ABCDEF\"}")]
    [InlineData("2012805999", "follow", "\"source\":{\"type\":\"user\",\"userId\":\"synthetic\"}")]
    [InlineData("2012805999", "follow", "\"source\":{\"type\":\"user\",\"userId\":\"U0123456789ABCDEF0123456789ABCDEF\",\"userId\":\"U0123456789ABCDEF0123456789ABCDEF\"}")]
    public async Task Handler_NonmatchingEnvelope_DoesNotAssign(string channelId, string eventType, string body)
    {
        var workflow = new Mock<ILineRichMenuAssignmentWorkflow>(MockBehavior.Strict);
        var handler = CreateHandler(workflow.Object);
        using var document = Event(eventType, body);
        var envelope = new WebhookEnvelope(channelId, document.RootElement);

        Assert.False(handler.CanHandle(envelope));
        await handler.HandleAsync(envelope, CancellationToken.None);

        workflow.VerifyNoOtherCalls();
    }

    /// <summary>provider 故障原樣往 queue 傳播，正常 queue cancellation 不啟動第二次 assignment。</summary>
    [Fact]
    public async Task Handler_PropagatesFailureAndObservesCancellation()
    {
        var workflow = new Mock<ILineRichMenuAssignmentWorkflow>(MockBehavior.Strict);
        var expected = new InvalidOperationException("synthetic assignment failure");
        workflow.Setup(service => service.AssignOrThrowAsync(UserId, "A0", It.IsAny<CancellationToken>()))
            .ThrowsAsync(expected);
        var handler = CreateHandler(workflow.Object);
        using var document = Event("follow", $"\"source\":{{\"type\":\"user\",\"userId\":\"{UserId}\"}}");
        var envelope = new WebhookEnvelope(ChannelId, document.RootElement);

        Assert.Same(expected, await Assert.ThrowsAsync<InvalidOperationException>(
            () => handler.HandleAsync(envelope, CancellationToken.None).AsTask()));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => handler.HandleAsync(envelope, cancellation.Token).AsTask());
        workflow.Verify(service => service.AssignOrThrowAsync(UserId, "A0", It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>建立每案唯一的 T00 設定與 workflow 借用值；不建立 Host 或外部資源。</summary>
    private static SpeechMessageOaEventHandler CreateHandler(ILineRichMenuAssignmentWorkflow workflow) =>
        new(new SpeechMessageOaWebhookConfiguration(ChannelId, "synthetic-secret", "synthetic-token"), workflow);

    /// <summary>建立具有穩定事件鍵的合成 JsonDocument，呼叫端是唯一 Dispose owner。</summary>
    private static JsonDocument Event(string eventType, string body) => JsonDocument.Parse(
        $"{{\"webhookEventId\":\"audio-handler-event\",\"type\":\"{eventType}\",{body}}}");
}
