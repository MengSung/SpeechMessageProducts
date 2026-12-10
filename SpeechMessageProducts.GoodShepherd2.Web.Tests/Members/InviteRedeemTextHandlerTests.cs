/*
檔案整體說明
目的與定位：驗證 G1-7 的邀請 Host 組合與唯一邀請文字入口在既有 ChurchMessageDispatcher 中的分派契約。
主要功能與流程：交付合成的已驗事件、權威範圍及兌換回執，核對三種用途的原 Webhook 事件與穩定作業 ID 只交唯一用途 owner；ProxyRegistration 沿原 ReplyToken 送出短效 LIFF 導引，Reply 遺失時重送原事件會再核發相同用途的同鍵密文。另確認固定測試組織可解析 D365 邀請碼資料端、Channel scope resolver 與隔離 Reply 傳輸。
注入跨教會回執、異主體、重複欄位與用途組合缺漏，驗證不派送或不耗用邀請。
使用邊界與維護：測試使用獨立的合成依賴及事件文件。文件由各案例處置，等待分派返回才完成；
用途失敗後的重送只證明呼叫端攜帶相同原事件與作業鍵，D365 store 的交易去重另由其合成 SDK 測試負責；本測試不宣稱併入邀請耗用與用途副作用的單一交易。測試不連 LINE、D365 或平台 SQL。故障案例涵蓋異教會、異 Channel、異主體、空回執及事件識別漂移；實際持久兌換與資源讀回須另行驗收。
*/
using System.Text.Json;
using LineMessagingProcessor.AspNetCore.Webhooks;
using LineMessagingProcessor.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using LineMessagingProcessor.Core.ChannelPool;
using Moq;
using SpeechMessage.Access;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd2.Web.Composition;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using SpeechMessageProducts.GoodShepherd2.Web.Members;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Daily.Seed;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Members;

/// <summary>鎖定單一已驗文字的分派、權威範圍和釋放時點，所有依賴只活在當次測試。</summary>
public sealed class InviteRedeemTextHandlerTests
{
    private const string Subject = "U0123456789abcdef0123456789abcdef";
    private const string Channel = "1234567890";
    private const string Code = "BCDE2345";

    /// <summary>用途 owner 完成原邀請事件並沿原 ReplyToken 發送短效密文導引，不經 Push。</summary>
    [Fact]
    public async Task InviteRedeem_ProxyRegistrationRepliesContinuationUsingOriginalEventToken()
    {
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        var redemption = new InviteRedemption(Guid.NewGuid(), scope, InvitePurpose.ProxyRegistration, Subject, null);
        var codes = new InviteMessageRedemptionFake
        {
            Redeem = (request, _) => Task.FromResult<InviteRedemption?>(redemption with
            {
                OperationId = request.OperationId,
                SourceWebhookEventId = request.SourceWebhookEventId
            })
        };
        var purpose = new ProxyRegistrationPurposeHandler(
            new RegistrationSubmissionTickets(new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider(),
                VerseSeedImporter.TestOrganizationId, new LiffOptions("123", Channel, "123-456"), TimeProvider.System),
            new LiffOptions("123", Channel, "123-456"));
        var replies = new InviteReplySender();
        var handlers = new IInvitePurposeHandler[]
        {
            Handler(InvitePurpose.Administrator).Object,
            Handler(InvitePurpose.MemberBinding).Object,
            purpose
        };
        var handler = new InviteRedeemTextHandler(new ScopeResolver(scope), codes, handlers, replies);

        await handler.HandleAsync(Envelope(includeReplyToken: true), default);

        Assert.Equal(1, replies.Calls);
        Assert.Equal(Channel, replies.Channel);
        Assert.Equal("synthetic-reply-token", replies.ReplyToken);
        Assert.Contains("https://liff.line.me/123-456/register#invite=", replies.Message!.Text,
            StringComparison.Ordinal);
        Assert.DoesNotContain(Code, replies.Message.Text, StringComparison.Ordinal);
        Assert.Single(codes.Calls);
    }

    /// <summary>同一原事件經 dispatcher 帶入已驗事件 ID 及相同衍生作業，只交給管理員用途處理器並完整等待。</summary>
    [Fact]
    public async Task InviteRedeem_AdminPurpose_DelegatesToLaneA()
    {
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        var receipt = new InviteRedemption(Guid.NewGuid(), scope, InvitePurpose.Administrator, Subject, null);
        var authority = new ScopeResolver(scope);
        var codes = new InviteMessageRedemptionFake();
        var ids = new List<Guid>();
        var delegated = new List<InviteRedemption>();
        codes.Redeem = (request, _) =>
        {
            Assert.Equal(scope, request.Scope);
            Assert.Equal(Subject, request.LineUserId);
            Assert.Equal(Code, request.Code);
            Assert.Equal("original-event", request.SourceWebhookEventId);
            ids.Add(request.OperationId);
            return Task.FromResult<InviteRedemption?>(receipt with
            {
                OperationId = request.OperationId,
                SourceWebhookEventId = request.SourceWebhookEventId
            });
        };
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var admin = Handler(InvitePurpose.Administrator);
        admin.Setup(x => x.HandleAsync(It.IsAny<InviteRedemption>(), default))
            .Callback<InviteRedemption, CancellationToken>((value, _) => delegated.Add(value)).Returns(() =>
        {
            started.TrySetResult();
            return completed.Task;
        });
        var handler = new InviteRedeemTextHandler(authority, codes,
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

    /// <summary>管理員用途 owner 首次失敗時邀請仍未耗用；原事件重送沿同一候選交接並只在 owner 成功處理後完成。</summary>
    [Fact]
    public async Task InviteRedeem_AdminCandidateReplay_RemainsUnconsumedUntilPurposeOwnerSucceeds()
    {
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        var candidate = new InviteRedemption(Guid.NewGuid(), scope, InvitePurpose.Administrator, Subject, null);
        var authority = new ScopeResolver(scope);
        bool consumedByOwner = false;
        var codes = new InviteMessageRedemptionFake
        {
            Redeem = (request, _) =>
            {
                Assert.False(consumedByOwner);
                return Task.FromResult<InviteRedemption?>(candidate with
                {
                    OperationId = request.OperationId,
                    SourceWebhookEventId = request.SourceWebhookEventId
                });
            }
        };
        var ownerCalls = 0;
        var admin = Handler(InvitePurpose.Administrator);
        admin.Setup(handler => handler.HandleAsync(It.IsAny<InviteRedemption>(), default))
            .Returns((InviteRedemption redemption, CancellationToken _) =>
            {
                ownerCalls++;
                Assert.Equal(candidate.InviteId, redemption.InviteId);
                Assert.Equal(scope, redemption.Scope);
                Assert.Equal(codes.Calls[0].OperationId, redemption.OperationId);
                Assert.Equal("original-event", redemption.SourceWebhookEventId);
                if (ownerCalls == 1)
                    throw new InvalidOperationException("Synthetic admin transaction failure before commit.");
                consumedByOwner = true;
                return Task.CompletedTask;
            });
        var handler = new InviteRedeemTextHandler(authority, codes,
        [admin.Object, Handler(InvitePurpose.MemberBinding).Object, Handler(InvitePurpose.ProxyRegistration).Object]);

        await Assert.ThrowsAsync<InvalidOperationException>(() => handler.HandleAsync(Envelope(), default).AsTask());
        Assert.False(consumedByOwner);
        await handler.HandleAsync(Envelope(), default);

        Assert.True(consumedByOwner);
        Assert.Equal(2, ownerCalls);
        Assert.Equal(2, codes.Calls.Count);
        Assert.Equal(codes.Calls[0].OperationId, codes.Calls[1].OperationId);
        Assert.All(codes.Calls, request => Assert.Equal("original-event", request.SourceWebhookEventId));
    }

    /// <summary>用途續作失敗後，重送原 Webhook 必須取回同一兌換操作並再次交給同一用途處理器。</summary>
    [Fact]
    public async Task InviteRedeem_PurposeFailure_RetryUsesOriginalWebhookOperation()
    {
        var scope = new InviteScope(Guid.NewGuid(), Guid.NewGuid());
        var receipt = new InviteRedemption(Guid.NewGuid(), scope, InvitePurpose.ProxyRegistration, Subject, null);
        var authority = new ScopeResolver(scope);
        var codes = new InviteMessageRedemptionFake();
        var requests = new List<InviteRedeemRequest>();
        codes.Redeem = (request, _) =>
            {
                requests.Add(request);
                return Task.FromResult<InviteRedemption?>(receipt with
                {
                    OperationId = request.OperationId,
                    SourceWebhookEventId = request.SourceWebhookEventId
                });
            };

        var purposeCalls = 0;
        var proxy = Handler(InvitePurpose.ProxyRegistration);
        proxy.Setup(service => service.HandleAsync(It.IsAny<InviteRedemption>(), default))
            .Returns((InviteRedemption _, CancellationToken _) =>
            {
                purposeCalls++;
                if (purposeCalls == 1)
                    throw new InvalidOperationException("synthetic purpose continuation failure");
                return Task.CompletedTask;
            });
        var handler = new InviteRedeemTextHandler(authority, codes,
        [
            Handler(InvitePurpose.Administrator).Object,
            Handler(InvitePurpose.MemberBinding).Object,
            proxy.Object
        ]);

        await Assert.ThrowsAsync<InvalidOperationException>(() => handler.HandleAsync(Envelope(), default).AsTask());
        await handler.HandleAsync(Envelope(), default);

        Assert.Equal(2, requests.Count);
        Assert.NotEqual(Guid.Empty, requests[0].OperationId);
        Assert.Equal(requests[0].OperationId, requests[1].OperationId);
        Assert.All(requests, request => Assert.Equal("original-event", request.SourceWebhookEventId));
        Assert.Equal(2, purposeCalls);
        proxy.Verify(service => service.HandleAsync(It.Is<InviteRedemption>(value =>
            value.InviteId == receipt.InviteId && value.OperationId == requests[0].OperationId &&
            value.SourceWebhookEventId == "original-event"), default), Times.Exactly(2));
        Assert.Equal(2, codes.Calls.Count);
    }

    /// <summary>初次事件只有公開 Channel 前置範圍；成功回執必須由邀請儲存提供非空教會與同 Channel。</summary>
    [Fact]
    public async Task InviteRedeem_ChannelOnlyScope_UsesChurchFromPersistentInviteReceipt()
    {
        var channel = Guid.NewGuid();
        var initialScope = new InviteScope(Guid.Empty, channel);
        var storedScope = new InviteScope(Guid.NewGuid(), channel);
        var receipt = new InviteRedemption(Guid.NewGuid(), storedScope, InvitePurpose.Administrator, Subject, null);
        var codes = new InviteMessageRedemptionFake
        {
            Redeem = (request, _) =>
            {
                Assert.Equal(initialScope, request.Scope);
                Assert.Equal(Subject, request.LineUserId);
                Assert.Equal(Code, request.Code);
                return Task.FromResult<InviteRedemption?>(receipt with
                {
                    OperationId = request.OperationId,
                    SourceWebhookEventId = request.SourceWebhookEventId
                });
            }
        };
        var admin = Handler(InvitePurpose.Administrator);
        admin.Setup(service => service.HandleAsync(It.Is<InviteRedemption>(value =>
            value.InviteId == receipt.InviteId && value.Scope == storedScope && value.OperationId != Guid.Empty &&
            value.SourceWebhookEventId == "original-event"), default)).Returns(Task.CompletedTask);
        var handler = new InviteRedeemTextHandler(new ScopeResolver(initialScope), codes,
            [Handler(InvitePurpose.MemberBinding).Object, admin.Object, Handler(InvitePurpose.ProxyRegistration).Object]);

        await handler.HandleAsync(Envelope(), CancellationToken.None);

        admin.Verify(service => service.HandleAsync(It.IsAny<InviteRedemption>(), CancellationToken.None), Times.Once);
        Assert.Single(codes.Calls);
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
        var codes = new InviteMessageRedemptionFake();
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
            codes.Redeem = (request, _) => Task.FromResult<InviteRedemption?>(
                    scenario == "denied" ? null : receipt with
                    {
                        OperationId = request.OperationId,
                        SourceWebhookEventId = request.SourceWebhookEventId
                    });
        var handler = new InviteRedeemTextHandler(authority, codes,
            [Handler(InvitePurpose.Administrator).Object, Handler(InvitePurpose.MemberBinding).Object,
                Handler(InvitePurpose.ProxyRegistration).Object]);
        if (scenario is "unknown" or "denied")
            await handler.HandleAsync(Envelope(), default);
        else
            await Assert.ThrowsAsync<InvalidOperationException>(() => handler.HandleAsync(Envelope(), default).AsTask());
        Assert.Equal(scenario == "unknown" ? 0 : 1, codes.Calls.Count);
    }

    /// <summary>不接受有歧義的訊息欄位及聊天室來源，也不能用不完整的用途註冊先兌換後失敗。</summary>
    [Fact]
    public async Task AmbiguousTextAndIncompletePurposeMap_DoNotRedeem()
    {
        var authority = new ScopeResolver(null);
        var codes = new InviteMessageRedemptionFake();
        var admin = Handler(InvitePurpose.Administrator);
        var member = Handler(InvitePurpose.MemberBinding);
        Assert.Throws<InvalidOperationException>(() => new InviteRedeemTextHandler(authority, codes, [admin.Object]));
        Assert.Throws<InvalidOperationException>(() =>
            new InviteRedeemTextHandler(authority, codes, [admin.Object, admin.Object, member.Object]));
        var handler = new InviteRedeemTextHandler(authority, codes,
            [admin.Object, member.Object, Handler(InvitePurpose.ProxyRegistration).Object]);
        foreach (var envelope in new[] { Envelope(hasDuplicateText: true), Envelope(sourceType: "group") })
        {
            Assert.False(handler.CanHandle(envelope));
            await handler.HandleAsync(envelope, default);
        }
        Assert.Equal(0, authority.Calls);
        Assert.Empty(codes.Calls);
    }

    /// <summary>線 B 組合只在權威服務及三種用途 handler 均已提供時宣告單一入口，避免不完整部署接管文字。</summary>
    [Theory]
    [InlineData(false, true, true, true, true)]
    [InlineData(true, false, true, true, true)]
    [InlineData(true, true, false, true, true)]
    [InlineData(true, true, true, false, true)]
    [InlineData(true, true, true, true, false)]
    [InlineData(true, true, true, true, true)]
    public void LaneBComposition_RequiresAllAuthorityAndPurposeServices(bool hasAuthority, bool hasStore,
        bool hasAdministratorPurpose, bool hasMemberBindingPurpose, bool hasProxyRegistrationPurpose)
    {
        var builder = WebApplication.CreateSlimBuilder();
        if (hasAuthority)
            builder.Services.AddScoped<IInviteWebhookScopeResolver>(_ => new ScopeResolver(null));
        if (hasStore)
        {
            builder.Services.AddScoped<IInviteCodeService>(_ => new Mock<IInviteCodeService>(MockBehavior.Strict).Object);
            builder.Services.AddScoped<IInviteMessageRedemptionService>(_ => new InviteMessageRedemptionFake());
        }
        if (hasAdministratorPurpose)
            builder.Services.AddScoped<IInvitePurposeHandler>(_ => Handler(InvitePurpose.Administrator).Object);
        if (hasMemberBindingPurpose)
            builder.Services.AddScoped<IInvitePurposeHandler>(_ => Handler(InvitePurpose.MemberBinding).Object);
        if (hasProxyRegistrationPurpose)
            builder.Services.AddScoped<IInvitePurposeHandler>(_ => Handler(InvitePurpose.ProxyRegistration).Object);

        LaneBComposition.AddLaneB(builder);

        var allDependenciesPresent = hasAuthority && hasStore && hasAdministratorPurpose &&
            hasMemberBindingPurpose && hasProxyRegistrationPurpose;
        Assert.Equal(allDependenciesPresent ? 1 : 0, builder.Services.Count(descriptor =>
            descriptor.ServiceType == typeof(IChurchMessageHandler) &&
            descriptor.ImplementationType == typeof(InviteRedeemTextHandler) &&
            descriptor.Lifetime == ServiceLifetime.Scoped));

        if (allDependenciesPresent)
        {
            using var provider = builder.Services.BuildServiceProvider(validateScopes: true);
            using var scope = provider.CreateScope();
            Assert.IsType<InviteRedeemTextHandler>(scope.ServiceProvider.GetServices<IChurchMessageHandler>()
                .Single(handler => handler.GetType() == typeof(InviteRedeemTextHandler)));
        }
    }

    /// <summary>只在固定 goodshepherd20 Host 註冊可解析的 D365 Channel resolver，錯誤組織不得取得入口。</summary>
    [Theory]
    [InlineData("ec4d281b-bbe7-f111-8cce-00155d007916", true)]
    [InlineData("00000000-0000-0000-0000-000000000001", false)]
    [InlineData("not-a-guid", false)]
    public void LaneBComposition_RegistersInviteWebhookResolverOnlyForFixedTestOrganization(
        string organization, bool expected)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Channels:OrganizationId"] = organization
        });
        if (Guid.TryParseExact(organization, "D", out var organizationId))
            builder.Services.AddSingleton(new SchedulingOptions("GoodShepherd2", organizationId,
                "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true"));
        builder.Services.AddSingleton(new LiffOptions("5678", Channel, "1234-abcd"));
        builder.Services.AddSingleton<global::ToolUtilityNameSpace.Dataverse.IDataverseConnectionManager>(
            new Mock<global::ToolUtilityNameSpace.Dataverse.IDataverseConnectionManager>(MockBehavior.Strict).Object);

        LaneBComposition.AddLaneB(builder);

        var descriptors = builder.Services.Where(descriptor =>
            descriptor.ServiceType == typeof(IInviteWebhookScopeResolver)).ToArray();
        Assert.Equal(expected ? 1 : 0, descriptors.Length);
        Assert.Equal(expected ? 1 : 0, builder.Services.Count(descriptor =>
            descriptor.ServiceType == typeof(IProxyRegistrationDraftStore)));
        if (!expected)
            return;
        Assert.Equal(ServiceLifetime.Scoped, Assert.Single(descriptors).Lifetime);
        using var provider = builder.Services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        var resolver = services.GetRequiredService<IInviteWebhookScopeResolver>();
        var inviteCodes = services.GetRequiredService<IInviteCodeService>();
        var messageRedemptions = services.GetRequiredService<IInviteMessageRedemptionService>();
        Assert.IsType<D365InviteWebhookScopeResolver>(resolver);
        Assert.IsType<D365InviteCodeService>(inviteCodes);
        Assert.Same(services.GetRequiredService<D365InviteCodeService>(), inviteCodes);
        Assert.Same(services.GetRequiredService<D365InviteCodeService>(), messageRedemptions);
        Assert.Same(services.GetRequiredService<D365InviteCodeService>(),
            services.GetRequiredService<IProxyRegistrationDraftStore>());
        Assert.Same(services.GetRequiredService<D365InviteWebhookScopeResolver>(), resolver);
    }

    /// <summary>只有固定 goodshepherd20 與有效 LINE credential source 才註冊代註冊用途及原事件 Reply 傳輸。</summary>
    [Theory]
    [InlineData("ec4d281b-bbe7-f111-8cce-00155d007916", true, true, true)]
    [InlineData("00000000-0000-0000-0000-000000000001", true, true, false)]
    [InlineData("ec4d281b-bbe7-f111-8cce-00155d007916", false, true, false)]
    [InlineData("ec4d281b-bbe7-f111-8cce-00155d007916", true, false, false)]
    public void LaneBComposition_RegistersProxyContinuationOnlyForTestOrganizationAndCredentialSource(
        string organization, bool hasCredentialSource, bool hasReviewOwner, bool expected)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Channels:OrganizationId"] = organization
        });
        if (Guid.TryParseExact(organization, "D", out var organizationId))
            builder.Services.AddSingleton(new SchedulingOptions("GoodShepherd2", organizationId,
                "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true"));
        builder.Services.AddSingleton(new LiffOptions("5678", Channel, "1234-abcd"));
        builder.Services.AddSingleton<global::ToolUtilityNameSpace.Dataverse.IDataverseConnectionManager>(
            new Mock<global::ToolUtilityNameSpace.Dataverse.IDataverseConnectionManager>(MockBehavior.Strict).Object);
        builder.Services.AddSingleton<IAccessPolicy>(Mock.Of<IAccessPolicy>());
        if (hasReviewOwner)
        {
            builder.Services.AddSingleton<SpeechMessage.Approvals.IApprovalService>(
                Mock.Of<SpeechMessage.Approvals.IApprovalService>());
            builder.Services.AddSingleton<SpeechMessage.Approvals.IApprovalActorResolver>(
                Mock.Of<SpeechMessage.Approvals.IApprovalActorResolver>());
            builder.Services.AddSingleton<global::LineMessagingProcessor.Core.Gateway.ILinePushGateway>(
                Mock.Of<global::LineMessagingProcessor.Core.Gateway.ILinePushGateway>());
        }
        if (hasCredentialSource)
            builder.Services.AddSingleton<IChannelCredentialSource>(new BulletinCredentialSource());
        builder.Services.AddSingleton<IHostApplicationLifetime>(Mock.Of<IHostApplicationLifetime>());

        LaneBComposition.AddLaneB(builder);

        var purposeDescriptors = builder.Services.Where(descriptor => descriptor.ServiceType == typeof(IInvitePurposeHandler) &&
            descriptor.ImplementationType == typeof(ProxyRegistrationPurposeHandler)).ToArray();
        var transportDescriptors = builder.Services.Where(descriptor => descriptor.IsKeyedService &&
            Equals(descriptor.ServiceKey, InviteRedeemLineReplySender.TransportKey)).ToArray();
        Assert.Equal(expected ? 1 : 0, purposeDescriptors.Length);
        Assert.Equal(expected ? 1 : 0, transportDescriptors.Length);
        if (!expected)
            return;

        using var provider = builder.Services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        Assert.IsType<ProxyRegistrationPurposeHandler>(scope.ServiceProvider.GetServices<IInvitePurposeHandler>()
            .Single(handler => handler.Purpose == InvitePurpose.ProxyRegistration));
        Assert.IsType<InviteRedeemLineReplySender>(scope.ServiceProvider.GetRequiredService<IInviteRedeemReplySender>());
        Assert.IsType<SocketsHttpHandler>(scope.ServiceProvider.GetRequiredKeyedService<SocketsHttpHandler>(
            InviteRedeemLineReplySender.TransportKey));
    }

    /// <summary>即使舊 F4 候選描述子在先，最終服務仍是未設定替身時也不得啟用 MemberBinding owner。</summary>
    [Fact]
    public void LaneBComposition_DoesNotRegisterMemberBindingForUnconfiguredFinalF4()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Channels:OrganizationId"] = VerseSeedImporter.TestOrganizationId.ToString("D"),
            ["MenuSets:GroupLeaderRoleCode"] = string.Empty
        });
        builder.Services.AddSingleton(new SchedulingOptions("GoodShepherd2", VerseSeedImporter.TestOrganizationId,
            "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true"));
        builder.Services.AddSingleton(Mock.Of<IJobScheduler>());
        builder.Services.AddSingleton(new LiffOptions("5678", Channel, "1234-abcd"));
        builder.Services.AddSingleton<global::ToolUtilityNameSpace.Dataverse.IDataverseConnectionManager>(
            new Mock<global::ToolUtilityNameSpace.Dataverse.IDataverseConnectionManager>(MockBehavior.Strict).Object);
        builder.Services.AddSingleton(Mock.Of<IAccessPolicy>());
        builder.Services.AddScoped<IMenuSetService, MenuSetService>();

        LaneBComposition.AddLaneB(builder);

        Assert.Empty(builder.Services.Where(descriptor => descriptor.ServiceType == typeof(IMemberInviteBindingStore)));
        Assert.Empty(builder.Services.Where(descriptor => descriptor.ServiceType == typeof(IInvitePurposeHandler) &&
            descriptor.ImplementationType == typeof(MemberInvitePurposeHandler)));
        Assert.Empty(builder.Services.Where(descriptor => descriptor.ServiceType == typeof(IChurchMessageHandler) &&
            descriptor.ImplementationType == typeof(InviteRedeemTextHandler)));

        using var provider = builder.Services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        Assert.IsType<UnconfiguredMenuSetService>(scope.ServiceProvider.GetRequiredService<IMenuSetService>());
    }

    /// <summary>固定測試組織、有效 Webhook 依賴及已組裝的 F4 adapter 齊備時，MemberBinding owner 可解析。</summary>
    [Fact]
    public void AddMemberInvitePurposeHandler_ResolvesOwnerWithConfiguredF4()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Channels:OrganizationId"] = VerseSeedImporter.TestOrganizationId.ToString("D")
        });
        builder.Services.AddSingleton(new SchedulingOptions("GoodShepherd2", VerseSeedImporter.TestOrganizationId,
            "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true"));
        builder.Services.AddSingleton(new LiffOptions("5678", Channel, "1234-abcd"));
        builder.Services.AddSingleton<global::ToolUtilityNameSpace.Dataverse.IDataverseConnectionManager>(
            new Mock<global::ToolUtilityNameSpace.Dataverse.IDataverseConnectionManager>(MockBehavior.Strict).Object);
        builder.Services.AddSingleton<IAccessPolicy>(Mock.Of<IAccessPolicy>());
        builder.Services.AddSingleton<IJobScheduler>(Mock.Of<IJobScheduler>());
        builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
        builder.Services.AddScoped<IInviteScopeVerifier, AcceptingInviteScopeVerifier>();
        builder.Services.AddScoped<IInviteMessageRedemptionService, InviteMessageRedemptionFake>();
        builder.Services.AddScoped<IInviteWebhookScopeResolver>(_ => new ScopeResolver(null));
        builder.Services.AddScoped<IMenuSetService, MenuSetService>();

        LaneBComposition.AddMemberInvitePurposeHandler(builder);

        using var provider = builder.Services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var resolvedHandler = Assert.IsType<MemberInvitePurposeHandler>(scope.ServiceProvider.GetServices<IInvitePurposeHandler>()
            .Single(handler => handler.Purpose == InvitePurpose.MemberBinding));
        Assert.IsType<D365MemberInviteBindingStore>(scope.ServiceProvider.GetRequiredService<IMemberInviteBindingStore>());
        Assert.IsType<MenuSetService>(scope.ServiceProvider.GetRequiredService<IMenuSetService>());
        Assert.Equal(InvitePurpose.MemberBinding, resolvedHandler.Purpose);
    }

    /// <summary>明選與專用原 F9 決定 owner 都只在固定 goodshepherd20 組態註冊。</summary>
    [Theory]
    [InlineData("ec4d281b-bbe7-f111-8cce-00155d007916", true)]
    [InlineData("00000000-0000-0000-0000-000000000001", false)]
    public void LaneBComposition_RegistersRegistrationSelectionStoreOnlyForFixedTestOrganization(
        string organization, bool expected)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Channels:OrganizationId"] = organization
        });
        if (Guid.TryParseExact(organization, "D", out var organizationId))
            builder.Services.AddSingleton(new SchedulingOptions("GoodShepherd2", organizationId,
                "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true"));
        builder.Services.AddSingleton(new LiffOptions("5678", Channel, "1234-abcd"));
        builder.Services.AddSingleton<global::ToolUtilityNameSpace.Dataverse.IDataverseConnectionManager>(
            new Mock<global::ToolUtilityNameSpace.Dataverse.IDataverseConnectionManager>(MockBehavior.Strict).Object);
        builder.Services.AddSingleton(Mock.Of<IAccessPolicy>());

        LaneBComposition.AddLaneB(builder);
        using var provider = builder.Services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();

        var selection = scope.ServiceProvider.GetService<IRegistrationReviewSelectionStore>();
        Assert.Equal(expected, selection is not null);
        var decision = scope.ServiceProvider.GetService<IRegistrationReviewDecisionStore>();
        Assert.Equal(expected, decision is not null);
    }

    /// <summary>即使 Channels 組織為核定值，排程部署組織不一致時也不得建立明選寫入 owner。</summary>
    [Fact]
    public void LaneBComposition_RejectsRegistrationSelectionStoreWhenSchedulingOrganizationDiffers()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Channels:OrganizationId"] = "ec4d281b-bbe7-f111-8cce-00155d007916"
        });
        builder.Services.AddSingleton(new SchedulingOptions("GoodShepherd2", Guid.NewGuid(),
            "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true"));
        builder.Services.AddSingleton(new LiffOptions("5678", Channel, "1234-abcd"));
        builder.Services.AddSingleton<global::ToolUtilityNameSpace.Dataverse.IDataverseConnectionManager>(
            new Mock<global::ToolUtilityNameSpace.Dataverse.IDataverseConnectionManager>(MockBehavior.Strict).Object);
        builder.Services.AddSingleton(Mock.Of<IAccessPolicy>());

        LaneBComposition.AddLaneB(builder);
        using var provider = builder.Services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();

        Assert.Throws<InvalidOperationException>(
            () => scope.ServiceProvider.GetRequiredService<IRegistrationReviewSelectionStore>());
    }

    /// <summary>建立已由測試邊界確認的合成事件。Envelope 自行複製 JSON，來源文件當場歸還。</summary>
    private static WebhookEnvelope Envelope(bool hasDuplicateText = false, string sourceType = "user",
        bool includeReplyToken = false)
    {
        var duplicate = hasDuplicateText ? ",\"text\":\"ABCDEFGH\"" : "";
        var replyToken = includeReplyToken ? ",\"replyToken\":\"synthetic-reply-token\"" : string.Empty;
        using var document = JsonDocument.Parse(
            $$$"""{"webhookEventId":"original-event"{{{replyToken}}},"type":"message","message":{"type":"text","text":"{{{Code}}}"{{{duplicate}}}},"source":{"type":"{{{sourceType}}}","userId":"{{{Subject}}}"}}""");
        return new WebhookEnvelope(Channel, document.RootElement);
    }

    /// <summary>以嚴格替身取代各線處理器，未預期的用途呼叫會使測試失敗。</summary>
    private static Mock<IInvitePurposeHandler> Handler(InvitePurpose purpose)
    {
        var result = new Mock<IInvitePurposeHandler>(MockBehavior.Strict);
        result.SetupGet(x => x.Purpose).Returns(purpose);
        return result;
    }

    /// <summary>只捕捉本測試事件的同步 Reply 值，不建立 LINE client 或保留跨測試狀態。</summary>
    private sealed class InviteReplySender : IInviteRedeemReplySender
    {
        /// <summary>傳送呼叫數。</summary>
        internal int Calls { get; private set; }
        /// <summary>使用的原 Channel。</summary>
        internal string? Channel { get; private set; }
        /// <summary>使用的原事件 token。</summary>
        internal string? ReplyToken { get; private set; }
        /// <summary>回覆內容。</summary>
        internal Line.Messaging.TextMessage? Message { get; private set; }

        /// <summary>完整觀察 Reply 參數後立即返回。</summary>
        public ValueTask ReplyAsync(string channelKey, string replyToken, Line.Messaging.TextMessage message,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            Channel = channelKey;
            ReplyToken = replyToken;
            Message = message;
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>組合測試用憑證來源只供 DI 解析，測試不呼叫也不產生外部憑證。</summary>
    private sealed class BulletinCredentialSource : IChannelCredentialSource
    {
        /// <summary>不提供任何真實或合成 Token，讓此型別僅作服務可解析的依賴標記。</summary>
        public bool TryGetCredential(string channelKey, out LineChannelCredential? credential)
        {
            credential = null;
            return false;
        }
    }

    /// <summary>測試專用可觀察邀請交接替身，保留輸入命令並由個案指定驗證結果，不模擬資料庫提交。</summary>
    private sealed class InviteMessageRedemptionFake : IInviteMessageRedemptionService
    {
        /// <summary>由案例注入的短期驗證結果，未設定時 fail closed。</summary>
        internal Func<InviteRedeemRequest, CancellationToken, Task<InviteRedemption?>> Redeem { get; set; } =
            static (_, _) => Task.FromResult<InviteRedemption?>(null);

        /// <summary>本案例收到的 detached 命令，用來核對原事件與同一 OperationId。</summary>
        internal List<InviteRedeemRequest> Calls { get; } = [];

        /// <summary>記錄呼叫中的非敏感測試命令，並等待案例指定的結果。</summary>
        public Task<InviteRedemption?> RedeemForDispatchAsync(InviteRedeemRequest request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls.Add(request);
            return Redeem(request, cancellationToken);
        }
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

    /// <summary>固定 Channel 測試權威，不保存跨個案狀態，也不連線 D365。</summary>
    private sealed class AcceptingInviteScopeVerifier : IInviteScopeVerifier
    {
        /// <summary>僅接受非空測試教會與 Channel，資料寫入仍由 D365 owner 執行。</summary>
        public bool IsCurrentScope(Microsoft.Xrm.Sdk.IOrganizationService service, InviteScope scope,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return scope.ChurchId != Guid.Empty && scope.ChannelId != Guid.Empty;
        }
    }
}
