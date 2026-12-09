/*
檔案整體說明
目的與定位：驗證 G1-7 的唯一邀請文字入口在既有 ChurchMessageDispatcher 中的分派契約。
主要功能與流程：交付合成已驗事件、權威範圍及兌換服務回執，核對穩定 OperationId 與原 WebhookEventId 由原事件保留並交付管理員用途處理器。
注入跨教會回執、異主體、重複欄位與用途組合缺漏，驗證不派送或不耗用邀請。
使用邊界與維護：測試使用獨立的合成依賴及事件文件。文件由各案例處置，等待分派返回才完成；
不連 LINE、D365 或平台 SQL。故障案例涵蓋異教會、異 Channel、異主體、空回執及事件識別漂移；實際持久兌換與資源讀回須另行驗收。
*/
using System.Text.Json;
using LineMessagingProcessor.AspNetCore.Webhooks;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd2.Web.Composition;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using SpeechMessageProducts.GoodShepherd2.Web.Members;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Members;

/// <summary>鎖定單一已驗文字的分派、權威範圍和釋放時點，所有依賴只活在當次測試。</summary>
public sealed class InviteRedeemTextHandlerTests
{
    private const string Subject = "U0123456789abcdef0123456789abcdef";
    private const string Channel = "1234567890";
    private const string Code = "BCDE2345";

    /// <summary>同一原事件經 dispatcher 帶入已驗事件 ID 及相同衍生作業，只交給管理員用途處理器並完整等待。</summary>
    [Fact]
    public async Task InviteRedeem_AdminPurpose_DelegatesToLaneA()
    {
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        var receipt = new InviteRedemption(Guid.NewGuid(), scope, InvitePurpose.Administrator, Subject, null);
        var authority = new ScopeResolver(scope);
        var codes = new Mock<IInviteCodeService>(MockBehavior.Strict);
        var ids = new List<Guid>();
        var delegated = new List<InviteRedemption>();
        codes.Setup(x => x.RedeemAsync(It.Is<InviteRedeemRequest>(request =>
            request.Scope == scope && request.LineUserId == Subject && request.Code == Code &&
            request.SourceWebhookEventId == "original-event"), default))
            .Callback<InviteRedeemRequest, CancellationToken>((request, _) => ids.Add(request.OperationId))
            .Returns((InviteRedeemRequest request, CancellationToken _) => Task.FromResult<InviteRedemption?>(
                receipt with { OperationId = request.OperationId, SourceWebhookEventId = request.SourceWebhookEventId }));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var admin = Handler(InvitePurpose.Administrator);
        admin.Setup(x => x.HandleAsync(It.IsAny<InviteRedemption>(), default))
            .Callback<InviteRedemption, CancellationToken>((value, _) => delegated.Add(value)).Returns(() =>
        {
            started.TrySetResult();
            return completed.Task;
        });
        var handler = new InviteRedeemTextHandler(authority, codes.Object,
            [Handler(InvitePurpose.MemberBinding).Object, admin.Object, Handler(InvitePurpose.ProxyRegistration).Object]);
        var dispatcher = new ChurchMessageDispatcher([handler], []);
        var envelope = Envelope();
        var pending = dispatcher.HandleAsync(envelope, default).AsTask();
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(pending.IsCompleted);
        }
        finally
        {
            completed.TrySetResult();
            await pending;
        }
        await dispatcher.HandleAsync(Envelope(), default);
        Assert.Equal(2, ids.Count);
        Assert.NotEqual(Guid.Empty, ids[0]);
        Assert.Equal(ids[0], ids[1]);
        Assert.Equal(2, delegated.Count);
        Assert.All(delegated, value =>
        {
            Assert.Equal(ids[0], value.OperationId);
            Assert.Equal("original-event", value.SourceWebhookEventId);
        });
        admin.Verify(x => x.HandleAsync(It.IsAny<InviteRedemption>(), default), Times.Exactly(2));
    }

    /// <summary>任一範圍無權威時在兌換前返回，已保存回執不相符時保留異常且不會呼叫用途處理器。</summary>
    [Theory]
    [InlineData("unknown")]
    [InlineData("foreign-church")]
    [InlineData("foreign-channel")]
    [InlineData("foreign-subject")]
    [InlineData("missing-binding-contact")]
    [InlineData("denied")]
    public async Task OnlyVerifiedScopedReceiptsCanDispatch(string scenario)
    {
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        var authority = new ScopeResolver(scenario == "unknown" ? null : scope);
        var codes = new Mock<IInviteCodeService>(MockBehavior.Strict);
        var receiptScope = scenario switch
        {
            "foreign-church" => scope with { ChurchId = Guid.NewGuid() },
            "foreign-channel" => scope with { ChannelId = Guid.NewGuid() },
            _ => scope
        };
        var purpose = scenario == "missing-binding-contact" ? InvitePurpose.MemberBinding : InvitePurpose.Administrator;
        var receipt = new InviteRedemption(Guid.NewGuid(), receiptScope, purpose,
            scenario == "foreign-subject" ? "U0123456789abcdef0123456789abcdee" : Subject, null);
        if (scenario != "unknown")
            codes.Setup(x => x.RedeemAsync(It.IsAny<InviteRedeemRequest>(), default))
                .Returns((InviteRedeemRequest request, CancellationToken _) => Task.FromResult<InviteRedemption?>(
                    scenario == "denied" ? null : receipt with
                    {
                        OperationId = request.OperationId,
                        SourceWebhookEventId = request.SourceWebhookEventId
                    }));
        var handler = new InviteRedeemTextHandler(authority, codes.Object,
            [Handler(InvitePurpose.Administrator).Object, Handler(InvitePurpose.MemberBinding).Object,
                Handler(InvitePurpose.ProxyRegistration).Object]);
        if (scenario is "unknown" or "denied")
            await handler.HandleAsync(Envelope(), default);
        else
            await Assert.ThrowsAsync<InvalidOperationException>(() => handler.HandleAsync(Envelope(), default).AsTask());
        codes.VerifyAll();
    }

    /// <summary>不接受有歧義的訊息欄位及聊天室來源，也不能用不完整的用途註冊先兌換後失敗。</summary>
    [Fact]
    public async Task AmbiguousTextAndIncompletePurposeMap_DoNotRedeem()
    {
        var authority = new ScopeResolver(null);
        var codes = new Mock<IInviteCodeService>(MockBehavior.Strict);
        var admin = Handler(InvitePurpose.Administrator);
        var member = Handler(InvitePurpose.MemberBinding);
        Assert.Throws<InvalidOperationException>(() => new InviteRedeemTextHandler(authority, codes.Object, [admin.Object]));
        Assert.Throws<InvalidOperationException>(() =>
            new InviteRedeemTextHandler(authority, codes.Object, [admin.Object, admin.Object, member.Object]));
        var handler = new InviteRedeemTextHandler(authority, codes.Object,
            [admin.Object, member.Object, Handler(InvitePurpose.ProxyRegistration).Object]);
        foreach (var envelope in new[] { Envelope(hasDuplicateText: true), Envelope(sourceType: "group") })
        {
            Assert.False(handler.CanHandle(envelope));
            await handler.HandleAsync(envelope, default);
        }
        Assert.Equal(0, authority.Calls);
        codes.VerifyNoOtherCalls();
    }

    /// <summary>線 B 組合只在兩個權威服務均已提供時宣告單一入口，避免不完整部署接管文字。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void LaneBComposition_RequiresBothAuthorityServices(bool hasAuthority, bool hasStore)
    {
        var builder = WebApplication.CreateSlimBuilder();
        if (hasAuthority)
            builder.Services.AddScoped<IInviteWebhookScopeResolver>(_ => new ScopeResolver(null));
        if (hasStore)
            builder.Services.AddScoped(_ => new Mock<IInviteCodeService>(MockBehavior.Strict).Object);

        LaneBComposition.AddLaneB(builder);

        Assert.Equal(hasAuthority && hasStore ? 1 : 0, builder.Services.Count(descriptor =>
            descriptor.ServiceType == typeof(IChurchMessageHandler) &&
            descriptor.ImplementationType == typeof(InviteRedeemTextHandler) &&
            descriptor.Lifetime == ServiceLifetime.Scoped));
    }

    /// <summary>建立已由測試邊界確認的合成事件。Envelope 自行複製 JSON，來源文件當場歸還。</summary>
    private static WebhookEnvelope Envelope(bool hasDuplicateText = false, string sourceType = "user")
    {
        var duplicate = hasDuplicateText ? ",\"text\":\"ABCDEFGH\"" : "";
        using var document = JsonDocument.Parse(
            $$$"""{"webhookEventId":"original-event","type":"message","message":{"type":"text","text":"{{{Code}}}"{{{duplicate}}}},"source":{"type":"{{{sourceType}}}","userId":"{{{Subject}}}"}}""");
        return new WebhookEnvelope(Channel, document.RootElement);
    }

    /// <summary>以嚴格替身取代各線處理器，未預期的用途呼叫會使測試失敗。</summary>
    private static Mock<IInvitePurposeHandler> Handler(InvitePurpose purpose)
    {
        var result = new Mock<IInvitePurposeHandler>(MockBehavior.Strict);
        result.SetupGet(x => x.Purpose).Returns(purpose);
        return result;
    }

    /// <summary>個案擁有的權威替身。固定核對事件識別，只保存指定範圍及呼叫次數。</summary>
    private sealed class ScopeResolver(InviteScope? scope) : IInviteWebhookScopeResolver
    {
        /// <summary>此個案實際進入範圍解析的次數。</summary>
        public int Calls { get; private set; }

        /// <summary>驗證來自合成事件的 Channel 與主體，再返回個案設定的權威結果。</summary>
        public ValueTask<InviteScope?> ResolveAsync(string messagingChannelId, string lineUserId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.Equal(Channel, messagingChannelId);
            Assert.Equal(Subject, lineUserId);
            Calls++;
            return ValueTask.FromResult(scope);
        }
    }
}
