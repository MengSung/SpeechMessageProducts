/*
 * 檔案整體說明
 * 目的與定位：F9 產品 Webhook handler 的離線資料流契約，保護已驗來源、審核單租戶、F8 結果回覆及 F5 事件關聯，不把直接測 engine 當成產品接線完成。
 * 主要功能與流程：以合成 envelope 執行真正 handler，替身只取代共用服務與推播外部邊界；精確核對 parser 結果、Actor、Channel、recipient、訊息及 wh correlation，並注入無關事件與巢狀重複屬性。
 * 故障注入與斷言：無權或無效結果不能帶 byName；未解析到 Actor 不得推播；SDK／發送故障保留原例外向 queue 傳遞。沒有 SDK、HTTP 或 User Secrets，純值結果建構接縫僅在測試使用反射，不執行產品資料或網路。
 * 使用邊界與維護：每案 JsonDocument using 釋放、envelope 自有 clone，所有子工作 await；沒有 singleton、timer 或可釋放外部資源。這些案例不代表真正 LINE 接受或手機顯示。
 */
using System.Reflection;
using System.Text.Json;
using Line.Messaging;
using LineMessagingProcessor.AspNetCore.Webhooks;
using LineMessagingProcessor.Core.Gateway;
using Moq;
using SpeechMessage.Access;
using SpeechMessage.Approvals;
using SpeechMessageProducts.GoodShepherd2.Web.Approvals;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Approvals;

/// <summary>真產品 handler 的單事件接線；所有測試資料均合成，不以 caller 租戶當來源權威。</summary>
public sealed class ApprovalPostbackHandlerTests
{
    private const string User = "U11111111111111111111111111111111";
    private const string Data = "ap=01020304050607080910111213141516&t=1111111111111111111111111111111111111111111111111111111111111111&d=approve";

    /// <summary>每個封閉結果只回正確文字並經 F5，同一已驗 envelope 的 wh 事件編號不被改成 approval token 或新亂數。</summary>
    [Theory]
    [InlineData(ApprovalOutcomeKind.Applied, "審核已完成。")]
    [InlineData(ApprovalOutcomeKind.AlreadyDecided, "此審核已由 合成決定者 於 2026-11-28 16:00 UTC 完成。")]
    [InlineData(ApprovalOutcomeKind.Expired, "此審核已到期。")]
    [InlineData(ApprovalOutcomeKind.Forbidden, "無法處理此審核。")]
    [InlineData(ApprovalOutcomeKind.Invalid, "無法處理此審核。")]
    public async Task Handler_ValidPostback_UsesResolvedActorAndAuthoritativeGateway(ApprovalOutcomeKind kind, string expected)
    {
        var actor = new Actor(Guid.NewGuid(), Guid.NewGuid(), "GoodShepherd2");
        var service = new Mock<IApprovalService>(MockBehavior.Strict); var resolver = new Mock<IApprovalActorResolver>(MockBehavior.Strict);
        var gateway = new Mock<ILinePushGateway>(MockBehavior.Strict);
        Assert.True(ApprovalPostbackParser.TryParse(Data, out var input));
        resolver.Setup(r => r.ResolveAsync(input.ApprovalId, "2012804957", User, It.IsAny<CancellationToken>())).ReturnsAsync(actor);
        service.Setup(s => s.DecideAsync(input, actor, It.IsAny<CancellationToken>())).ReturnsAsync(new ApprovalOutcome(kind,
            kind == ApprovalOutcomeKind.AlreadyDecided ? "合成決定者" : null, kind == ApprovalOutcomeKind.AlreadyDecided ? new DateTimeOffset(2026, 11, 28, 16, 0, 0, TimeSpan.Zero) : null));
        gateway.Setup(g => g.SendAsync(It.IsAny<PushScope>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<IReadOnlyList<ISendMessage>>(), MessageCategory.Transactional,
            "wh-f9-event-1", It.IsAny<CancellationToken>())).Callback<PushScope, IReadOnlyList<string>, IReadOnlyList<ISendMessage>, MessageCategory, string, CancellationToken>((scope, recipients, messages, _, _, _) =>
            {
                Assert.Equal(actor.TenantId, scope.TenantId); Assert.Equal("GoodShepherd2", scope.Product); Assert.Equal("2012804957", scope.ChannelKey);
                Assert.Equal(User, Assert.Single(recipients)); Assert.Equal(expected, Assert.IsType<TextMessage>(Assert.Single(messages)).Text);
            }).ReturnsAsync(Accepted());
        var handler = new ApprovalPostbackHandler(service.Object, resolver.Object, gateway.Object);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(new { webhookEventId = "f9-event-1", type = "postback", source = new { type = "user", userId = User }, postback = new { data = Data } }));
        await handler.HandleAsync(new WebhookEnvelope("2012804957", json.RootElement), default);
        service.VerifyAll(); resolver.VerifyAll(); gateway.VerifyAll();
    }

    /// <summary>無關事件、無效 ap、非 user 來源或重複巢狀屬性不觸發任何資料或推播操作。</summary>
    [Theory]
    [InlineData("{\"type\":\"message\"}")]
    [InlineData("{\"type\":\"postback\",\"source\":{\"type\":\"user\",\"userId\":\"{user}\"},\"postback\":{\"data\":\"ap=bad\"}}")]
    [InlineData("{\"type\":\"postback\",\"source\":{\"type\":\"group\",\"userId\":\"{user}\"},\"postback\":{\"data\":\"{data}\"}}")]
    [InlineData("{\"type\":\"postback\",\"source\":{\"type\":\"user\",\"userId\":\"{user}\",\"userId\":\"{user}\"},\"postback\":{\"data\":\"{data}\"}}")]
    [InlineData("{\"type\":\"postback\",\"source\":{\"type\":\"user\",\"userId\":\"{user}\"},\"postback\":{\"data\":\"{data}\",\"data\":\"{data}\"}}")]
    public async Task Handler_UnrelatedOrAmbiguous_DoesNotPerformBusiness(string template)
    {
        var service = new Mock<IApprovalService>(MockBehavior.Strict); var resolver = new Mock<IApprovalActorResolver>(MockBehavior.Strict); var gateway = new Mock<ILinePushGateway>(MockBehavior.Strict);
        string body = template.Replace("{user}", User, StringComparison.Ordinal).Replace("{data}", Data, StringComparison.Ordinal);
        using var json = JsonDocument.Parse("{\"webhookEventId\":\"f9-event-1\"," + body[1..]);
        await new ApprovalPostbackHandler(service.Object, resolver.Object, gateway.Object).HandleAsync(new WebhookEnvelope("2012804957", json.RootElement), default);
        service.VerifyNoOtherCalls(); resolver.VerifyNoOtherCalls(); gateway.VerifyNoOtherCalls();
    }

    /// <summary>不存在或跨產品的Actor不呼叫決定與F5，不能用有效ap字串作為授權。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Handler_UnresolvedActor_DoesNotDecideOrPush(bool foreign)
    {
        var service = new Mock<IApprovalService>(MockBehavior.Strict); var gateway = new Mock<ILinePushGateway>(MockBehavior.Strict);
        var resolver = new Mock<IApprovalActorResolver>(MockBehavior.Strict);
        resolver.Setup(r => r.ResolveAsync(It.IsAny<Guid>(), "2012804957", User, It.IsAny<CancellationToken>()))
            .ReturnsAsync(foreign ? new Actor(Guid.NewGuid(), Guid.NewGuid(), "GoodButler") : null);
        using var json = Event();
        await new ApprovalPostbackHandler(service.Object, resolver.Object, gateway.Object).HandleAsync(new WebhookEnvelope("2012804957", json.RootElement), default);
        service.VerifyNoOtherCalls(); gateway.VerifyNoOtherCalls(); resolver.VerifyAll();
    }

    /// <summary>解析、SDK或推播的真正失敗原物件拋給queue共用告警；不改寫Invalid，不產生新事件重送。</summary>
    [Theory]
    [InlineData("resolve")]
    [InlineData("decide")]
    [InlineData("push")]
    public async Task Handler_TrueFailure_PreservesExceptionForQueue(string stage)
    {
        var service = new Mock<IApprovalService>(MockBehavior.Strict); var gateway = new Mock<ILinePushGateway>(MockBehavior.Strict);
        var resolver = new Mock<IApprovalActorResolver>(MockBehavior.Strict); var expected = new IOException("synthetic");
        var actor = new Actor(Guid.NewGuid(), Guid.NewGuid(), "GoodShepherd2");
        var resolution = resolver.Setup(r => r.ResolveAsync(It.IsAny<Guid>(), "2012804957", User, It.IsAny<CancellationToken>()));
        if (stage == "resolve") resolution.ThrowsAsync(expected); else resolution.ReturnsAsync(actor);
        if (stage != "resolve")
        {
            var decision = service.Setup(a => a.DecideAsync(It.IsAny<ApprovalDecisionInput>(), actor, It.IsAny<CancellationToken>()));
            if (stage == "decide") decision.ThrowsAsync(expected); else decision.ReturnsAsync(new ApprovalOutcome(ApprovalOutcomeKind.Applied));
        }
        if (stage == "push") gateway.Setup(g => g.SendAsync(It.IsAny<PushScope>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<IReadOnlyList<ISendMessage>>(),
            MessageCategory.Transactional, "wh-f9-event-1", It.IsAny<CancellationToken>())).ThrowsAsync(expected);
        using var json = Event();
        Assert.Same(expected, await Assert.ThrowsAsync<IOException>(() => new ApprovalPostbackHandler(service.Object, resolver.Object, gateway.Object)
            .HandleAsync(new WebhookEnvelope("2012804957", json.RootElement), default).AsTask()));
        resolver.VerifyAll(); service.VerifyAll(); gateway.VerifyAll();
    }

    /// <summary>F5不確定或零接受是真失敗，須交queue通知；明確scope撤回才是預期拒絕，不能自行重送。</summary>
    [Theory]
    [InlineData(true, PushRejectedReason.None, true)]
    [InlineData(false, PushRejectedReason.None, true)]
    [InlineData(false, PushRejectedReason.ForeignRecipient, false)]
    [InlineData(false, PushRejectedReason.ForeignScope, false)]
    [InlineData(false, PushRejectedReason.NonTestTenant, false)]
    [InlineData(false, PushRejectedReason.PayloadConflict, true)]
    public async Task Handler_GatewayResult_ClassifiesUncertainty(bool uncertain, PushRejectedReason rejected, bool fails)
    {
        var actor = new Actor(Guid.NewGuid(), Guid.NewGuid(), "GoodShepherd2");
        var service = new Mock<IApprovalService>(MockBehavior.Strict); var resolver = new Mock<IApprovalActorResolver>(MockBehavior.Strict); var gateway = new Mock<ILinePushGateway>(MockBehavior.Strict);
        resolver.Setup(r => r.ResolveAsync(It.IsAny<Guid>(), "2012804957", User, It.IsAny<CancellationToken>())).ReturnsAsync(actor);
        service.Setup(s => s.DecideAsync(It.IsAny<ApprovalDecisionInput>(), actor, It.IsAny<CancellationToken>())).ReturnsAsync(new ApprovalOutcome(ApprovalOutcomeKind.Applied));
        gateway.Setup(g => g.SendAsync(It.IsAny<PushScope>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<IReadOnlyList<ISendMessage>>(), MessageCategory.Transactional,
            "wh-f9-event-1", It.IsAny<CancellationToken>())).ReturnsAsync(Result(0, uncertain, rejected));
        using var json = Event(); var handler = new ApprovalPostbackHandler(service.Object, resolver.Object, gateway.Object);
        if (fails) await Assert.ThrowsAsync<InvalidOperationException>(() => handler.HandleAsync(new WebhookEnvelope("2012804957", json.RootElement), default).AsTask());
        else await handler.HandleAsync(new WebhookEnvelope("2012804957", json.RootElement), default);
        gateway.Verify(g => g.SendAsync(It.IsAny<PushScope>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<IReadOnlyList<ISendMessage>>(), MessageCategory.Transactional,
            "wh-f9-event-1", It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>每案完整JSON owner，呼叫端using釋放；envelope自己clone不保留原document。</summary>
    private static JsonDocument Event() => JsonDocument.Parse(JsonSerializer.Serialize(new { webhookEventId = "f9-event-1", type = "postback", source = new { type = "user", userId = User }, postback = new { data = Data } }));

    /// <summary>只建立外部F5結果純值，未知旗標不實作重送或授權。</summary>
    private static LinePushGatewayResult Result(int accepted, bool uncertain, PushRejectedReason reason) => (LinePushGatewayResult)typeof(LinePushGatewayResult)
        .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single().Invoke([accepted, uncertain, reason, Array.Empty<SendBatchSummary>()]);

    /// <summary>只為 handler 外部邊界建立已接受純值，不複製 F5 的授權、claim 或 HTTP 演算法。</summary>
    private static LinePushGatewayResult Accepted() => (LinePushGatewayResult)typeof(LinePushGatewayResult).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic)
        .Single().Invoke([1, false, PushRejectedReason.None, Array.Empty<SendBatchSummary>()]);
}
