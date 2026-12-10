/*
 * 檔案整體說明
 * 目的與定位：F9 產品 Webhook handler 的離線資料流契約，保護已驗來源、審核單租戶、F8 結果回覆及 F5 事件關聯，不把直接測 engine 當成產品接線完成。
 * 主要功能與流程：以合成 envelope 執行真正 handler，替身只取代共用服務與推播外部邊界；核對 parser 結果、Actor、Channel、recipient、訊息及 wh correlation。另驗固定 T00 路徑與教會路徑互斥，以及平台未就緒時拒絕。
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
using SpeechMessageProducts.GoodShepherd.Core.Leave;
using SpeechMessageProducts.GoodShepherd2.Web.Approvals;
using SpeechMessageProducts.GoodShepherd2.Web.Leave;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Members;
using SpeechMessageProducts.GoodShepherd2.Web.Webhooks.SpeechMessageOa;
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

    /// <summary>已知會友註冊原卡由專用交易處理，確認後才能回覆；未明結果保留原案且零推播。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Handler_RegistrationUsesOnlyOriginalDecisionOwner(bool known)
    {
        var actor = new Actor(Guid.NewGuid(), Guid.NewGuid(), "GoodShepherd2");
        Assert.True(ApprovalPostbackParser.TryParse(Data, out var input));
        var approvals = new Mock<IApprovalService>(MockBehavior.Strict);
        var resolver = new Mock<IApprovalActorResolver>(MockBehavior.Strict);
        resolver.Setup(x => x.ResolveAsync(input.ApprovalId, "2012804957", User, default)).ReturnsAsync(actor);
        var gateway = new Mock<ILinePushGateway>(MockBehavior.Strict);
        if (known)
            gateway.Setup(x => x.SendAsync(It.IsAny<PushScope>(), It.IsAny<IReadOnlyList<string>>(),
                It.IsAny<IReadOnlyList<ISendMessage>>(), MessageCategory.Transactional, "wh-f9-event-1", default))
                .ReturnsAsync(Accepted());
        var decision = new RegistrationDecisionStore(actor, input, known);

        using var json = Event();
        var handler = new ApprovalPostbackHandler(approvals.Object, resolver.Object, gateway.Object, registration: decision);
        await handler.HandleAsync(new WebhookEnvelope("2012804957", json.RootElement), default);

        Assert.Equal(1, decision.Calls);
        approvals.VerifyNoOtherCalls();
        resolver.VerifyAll();
        gateway.VerifyAll();
        if (!known) gateway.VerifyNoOtherCalls();
    }

    /// <summary>已驗的教會差勤卡只交共用 F9 typed dispatcher；不得退回通用 Decide，回覆沿同一 webhook event id。</summary>
    [Fact]
    public async Task Handler_ChurchLeavePostback_UsesTypedDispatcherAndOriginalEventForReply()
    {
        var actor = new Actor(Guid.NewGuid(), Guid.NewGuid(), "GoodShepherd2");
        Assert.True(ApprovalPostbackParser.TryParse(Data, out var input));
        var approvals = new Mock<IApprovalService>(MockBehavior.Strict);
        var resolver = new Mock<IApprovalActorResolver>(MockBehavior.Strict);
        resolver.Setup(value => value.ResolveAsync(input.ApprovalId, "2012804957", User, It.IsAny<CancellationToken>()))
            .ReturnsAsync(actor);
        var dispatcher = new Mock<IApprovalTypedEventDispatcher>(MockBehavior.Strict);
        var gateway = new Mock<ILinePushGateway>(MockBehavior.Strict);
        var leaveAuthority = new Mock<ILeaveAuthority>(MockBehavior.Strict);
        var leave = new LeaveApprovalHandler(new LeaveRequestService(leaveAuthority.Object, new LeaveCalculator()));
        var original = new ApprovalTypedEvent(input.ApprovalId, actor.TenantId, "gs2_leave_v1",
            "new_leaverequest", Guid.NewGuid(), "leave_approve");
        dispatcher.Setup(value => value.DispatchAsync(input, "2012804957", User, leave, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApprovalTypedDispatchResult(ApprovalTypedDispatchStatus.Applied, original));
        gateway.Setup(value => value.SendAsync(It.Is<PushScope>(scope => scope.TenantId == actor.TenantId),
            It.Is<IReadOnlyList<string>>(recipients => recipients.Count == 1 && recipients[0] == User),
            It.Is<IReadOnlyList<ISendMessage>>(messages =>
                messages.Count == 1 && Assert.IsType<TextMessage>(messages[0]).Text == "審核已完成。"),
            MessageCategory.Transactional, "wh-f9-event-1", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Accepted());
        using var json = Event();

        await new ApprovalPostbackHandler(approvals.Object, resolver.Object, gateway.Object, leave: leave,
            typed: dispatcher.Object).HandleAsync(new WebhookEnvelope("2012804957", json.RootElement), CancellationToken.None);

        resolver.VerifyAll();
        dispatcher.VerifyAll();
        gateway.VerifyAll();
        approvals.VerifyNoOtherCalls();
        leaveAuthority.VerifyNoOtherCalls();
    }

    /// <summary>每案持有單一原卡命令的測試替身，沒有跨事件資料或資源。</summary>
    private sealed class RegistrationDecisionStore(Actor expected, ApprovalDecisionInput original, bool known)
        : IRegistrationReviewDecisionStore
    {
        /// <summary>本案只交一次專用權威交易。</summary>
        public int Calls { get; private set; }

        /// <summary>核對已驗的事件範圍、原卡和當次操作者，持久提交由資料 owner 另驗。</summary>
        public Task<RegistrationManualDecisionResult?> ConfirmOriginalCardAsync(Actor actor, ApprovalDecisionInput input,
            string channel, string subject, string eventId, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal(expected, actor);
            Assert.Equal(original, input);
            Assert.Equal("2012804957", channel);
            Assert.Equal(User, subject);
            Assert.Equal("f9-event-1", eventId);
            Calls++;
            return Task.FromResult<RegistrationManualDecisionResult?>(known ? RegistrationManualDecisionResult.Applied :
                RegistrationManualDecisionResult.ReconciliationRequired);
        }

        /// <summary>本案只驗原簽章卡的分派，因此沒有管理中心請求。</summary>
        public Task<RegistrationManualDecisionResult> ResumeAsync(Actor actor, Guid approvalId, long selectionVersion,
            ApprovalDecision decision, CancellationToken ct) => throw new InvalidOperationException("不應改走人工續辦。");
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

    /// <summary>已配置的 T00 由平台審核流程獨占。平台處理器未就緒時，仍不讀取教會範圍或發送。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Handler_PlatformChannelNeverFallsBackToChurch(bool platformReady)
    {
        const string channel = "1234";
        using var configuration = new SpeechMessageOaWebhookConfiguration(channel, "test-secret", "test-token");
        var service = new Mock<IApprovalService>(MockBehavior.Strict);
        var resolver = new Mock<IApprovalActorResolver>(MockBehavior.Strict);
        var gateway = new Mock<ILinePushGateway>(MockBehavior.Strict);
        var route = new PlatformRoute();
        using var json = Event();
        using var cancellation = new CancellationTokenSource();
        var envelope = new WebhookEnvelope(channel, json.RootElement);
        Assert.True(ApprovalPostbackParser.TryParse(Data, out var input));
        var handler = new ApprovalPostbackHandler(service.Object, resolver.Object, gateway.Object, configuration,
            platformReady ? route : null);

        await handler.HandleAsync(envelope, cancellation.Token);

        if (platformReady)
            Assert.Equal((input, envelope, User, cancellation.Token), Assert.Single(route.Calls));
        else
            Assert.Empty(route.Calls);
        service.VerifyNoOtherCalls();
        resolver.VerifyNoOtherCalls();
        gateway.VerifyNoOtherCalls();
    }

    /// <summary>其他頻道沿原審核路徑查詢 Actor，已配置平台處理器也不能接到該事件。</summary>
    [Fact]
    public async Task Handler_ChurchChannelKeepsOriginalRouteWithPlatformConfigured()
    {
        const string churchChannel = "2012804957";
        using var configuration = new SpeechMessageOaWebhookConfiguration("1234", "test-secret", "test-token");
        var service = new Mock<IApprovalService>(MockBehavior.Strict);
        var resolver = new Mock<IApprovalActorResolver>(MockBehavior.Strict);
        var gateway = new Mock<ILinePushGateway>(MockBehavior.Strict);
        var route = new PlatformRoute();
        Assert.True(ApprovalPostbackParser.TryParse(Data, out var input));
        resolver.Setup(x => x.ResolveAsync(input.ApprovalId, churchChannel, User, CancellationToken.None))
            .ReturnsAsync((Actor?)null);
        var handler = new ApprovalPostbackHandler(service.Object, resolver.Object, gateway.Object, configuration, route);
        using var json = Event();

        await handler.HandleAsync(new WebhookEnvelope(churchChannel, json.RootElement), CancellationToken.None);

        resolver.VerifyAll();
        Assert.Empty(route.Calls);
        service.VerifyNoOtherCalls();
        gateway.VerifyNoOtherCalls();
    }

    /// <summary>真正平台分流只用已驗 F9 案件及原事件。輸送未知、異平台與無權限各維持封閉結果。</summary>
    [Theory]
    [InlineData(ApprovalTypedDispatchStatus.Applied, "此審核已有決定。", true, false)]
    [InlineData(ApprovalTypedDispatchStatus.AlreadyProcessed, "此審核已有決定。", true, false)]
    [InlineData(ApprovalTypedDispatchStatus.ChecklistIncomplete, "請完成三項核驗後再核准。", true, false)]
    [InlineData(ApprovalTypedDispatchStatus.StaleVersion, "申請內容已更新，請看最新卡片。", true, false)]
    [InlineData(ApprovalTypedDispatchStatus.Forbidden, null, true, false)]
    [InlineData(ApprovalTypedDispatchStatus.Applied, null, true, true)]
    [InlineData(ApprovalTypedDispatchStatus.Applied, "此審核已有決定。", false, false)]
    public async Task Handler_PlatformResultUsesAuthorizedEventAndOriginalDeliveryKey(
        ApprovalTypedDispatchStatus status, string? expectedText, bool accepted, bool foreign)
    {
        const string channel = "1234";
        Guid platform = Guid.NewGuid(), application = Guid.NewGuid();
        using var configuration = new SpeechMessageOaWebhookConfiguration(channel, "test-secret", "test-token");
        using var json = Event();
        var envelope = new WebhookEnvelope(channel, json.RootElement);
        Assert.True(ApprovalPostbackParser.TryParse(Data, out var input));
        var processor = new Mock<IApprovalTypedEventProcessor>(MockBehavior.Strict).Object;
        var dispatcher = new Mock<IApprovalTypedEventDispatcher>(MockBehavior.Strict);
        var approvalEvent = new ApprovalTypedEvent(input.ApprovalId, foreign ? Guid.NewGuid() : platform,
            "tenantapplication_v2", "new_tenantapplication", application, "onboarding_review");
        dispatcher.Setup(x => x.DispatchAsync(input, channel, User, processor, CancellationToken.None))
            .ReturnsAsync(new ApprovalTypedDispatchResult(status, approvalEvent));
        var push = new PlatformPush(accepted);
        var route = new PlatformApprovalPostback(platform, channel, dispatcher.Object, processor, push);
        var service = new Mock<IApprovalService>(MockBehavior.Strict);
        var resolver = new Mock<IApprovalActorResolver>(MockBehavior.Strict);
        var gateway = new Mock<ILinePushGateway>(MockBehavior.Strict);
        var handler = new ApprovalPostbackHandler(service.Object, resolver.Object, gateway.Object, configuration, route);

        if (accepted)
            await handler.HandleAsync(envelope, CancellationToken.None);
        else
            await Assert.ThrowsAsync<InvalidOperationException>(() => handler.HandleAsync(envelope, CancellationToken.None).AsTask());

        dispatcher.VerifyAll();
        if (expectedText is null)
            Assert.Empty(push.Calls);
        else
            Assert.Equal((platform, channel, application, User, expectedText, "wh-f9-event-1"),
                Assert.Single(push.Calls));
        service.VerifyNoOtherCalls();
        resolver.VerifyNoOtherCalls();
        gateway.VerifyNoOtherCalls();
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

    /// <summary>單一案例擁有的替身，只記錄當次合成參數供斷言，沒有背景作業或外部資源。</summary>
    private sealed class PlatformRoute : IPlatformApprovalPostback
    {
        /// <summary>測試結束後即捨棄當次合成事件，不與其他測試共享。</summary>
        internal List<(ApprovalDecisionInput Input, WebhookEnvelope Envelope, string Source, CancellationToken Token)> Calls { get; } = [];

        /// <summary>記錄產品交付的已驗參數，讓測試檢查頻道隔離及原取消權杖。</summary>
        public ValueTask HandleAsync(ApprovalDecisionInput input, WebhookEnvelope envelope, string sourceLineUserId,
            CancellationToken cancellationToken)
        {
            Calls.Add((input, envelope, sourceLineUserId, cancellationToken));
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>測試擁有的 F5 替身，驗證收件範圍及事件鍵，並可模擬推播未確認。</summary>
    private sealed class PlatformPush(bool accepted) : IPlatformApplicationPush
    {
        /// <summary>僅保留單一案例內的合成發送證據，沒有外部 I/O 或背景工作。</summary>
        internal List<(Guid Platform, string Channel, Guid Application, string Recipient, string Text, string Operation)> Calls { get; } = [];

        /// <summary>記錄原案件、身分及事件鍵，將案例指定的接受結果交回呼叫端。</summary>
        public Task<bool> SendAsync(Guid platformId, string channelId, Guid applicationId, string recipientId,
            string text, string operationKey, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Calls.Add((platformId, channelId, applicationId, recipientId, text, operationKey));
            return Task.FromResult(accepted);
        }
    }
}
