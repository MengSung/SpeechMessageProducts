/*
 * 檔案整體說明
 * 目的與定位：驗證 G1-5 能從線 B 已合併的兌換契約，接續同一管理員綁定與宮格作業。
 * 主要流程：以隔離 Kestrel 啟動真實 Program，從事件 scope 解析管理員用途處理器。發碼及兌換使用線 B 的合成邀請儲存，回執攜帶原 OperationId／WebhookEventId。測試在管理員綁定接點注入宮格替身，保留線 B 的預設拒絕設定。
 * 故障與驗證：錯教會或錯 Channel 無法兌換，錯用途、指定 Contact、空範圍或缺少原事件識別不進綁定。原事件重送沿用正式邀請、綁定交易鍵及宮格鍵。
 * A／B 同 Channel 並行使用同一 LINE 主體，各自按原邀請確認 Contact 與宮格。注入跨案讀回，敗案只用原事件重播。
 * 沒有管理員綁定依賴時主機不提供該用途。資料層替身拒絕時不排宮格，也不回報接續成功。
 * 資源與隔離：每案例獨佔合成資料。測試擁有邀請儲存、動態 loopback 主機及事件 scope，依序釋放。無外部服務及實機資料。
 */
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>以真主機組合及線 B 合成服務驗證管理員邀請的用途分派。</summary>
[Collection("F2Host")]
public sealed class AdminInvitePurposeHandlerTests
{
    private const string LineUser = "U0123456789abcdef0123456789abcdef";

    /// <summary>原已確認兌換依相同正式主鍵續辦。兩種跨範圍輸入不產生回執，其他作業不能消耗同一邀請。</summary>
    [Fact]
    public async Task AdminInvite_ConfirmedReplay_ReusesSameMenuOperation()
    {
        var binding = new Mock<IAdminBindingStore>(MockBehavior.Strict);
        var menus = new Mock<IMenuSetService>(MockBehavior.Strict);
        await using var host = new GoodShepherd2TestHost(services =>
        {
            services.AddSingleton(binding.Object);
            services.AddScoped(_ => new AdminBindingService(binding.Object, menus.Object));
        });
        await host.InitializeAsync();
        await using var scope = host.Services.CreateAsyncScope();
        var handler = Assert.Single(scope.ServiceProvider.GetServices<IInvitePurposeHandler>());
        Assert.Equal(InvitePurpose.Administrator, handler.Purpose);

        using var invites = new InMemoryInviteCodeService(static () => DateTimeOffset.UnixEpoch);
        var inviteScope = new InviteScope(GoodShepherd2TestHost.ChurchA, Guid.NewGuid());
        var issued = await invites.IssueAsync(new InviteIssueRequest(inviteScope, InvitePurpose.Administrator,
            Guid.NewGuid(), null, null), CancellationToken.None);
        var request = new InviteRedeemRequest(inviteScope, LineUser, Guid.NewGuid(), issued.Code)
        {
            SourceWebhookEventId = "admin-invite-original-event"
        };
        Assert.Null(await invites.RedeemAsync(request with
        {
            Scope = inviteScope with { ChurchId = GoodShepherd2TestHost.ChurchB }
        }, CancellationToken.None));
        Assert.Null(await invites.RedeemAsync(request with
        {
            Scope = inviteScope with { ChannelId = Guid.NewGuid() }
        }, CancellationToken.None));
        binding.VerifyNoOtherCalls();
        menus.VerifyNoOtherCalls();

        Guid contactId = Guid.NewGuid();
        var expected = new AdminInviteRedemption(issued.InviteId, inviteScope.ChurchId, inviteScope.ChannelId, LineUser)
        {
            OperationId = request.OperationId,
            SourceWebhookEventId = request.SourceWebhookEventId
        };
        binding.Setup(store => store.EnsureBindingAsync(expected, CancellationToken.None))
            .ReturnsAsync(new AdminBindingReceipt(expected, contactId, MenuRole.TrialStaffAdministration));
        Guid menuId = Guid.NewGuid();
        menus.Setup(service => service.SwitchMemberMenuAsync(It.Is<MenuSetMemberSwitchRequest>(menu =>
            menu.IdempotencyKey == issued.InviteId && menu.ChurchId == inviteScope.ChurchId &&
            menu.ChannelId == inviteScope.ChannelId && menu.ContactId == contactId &&
            menu.MenuRole == MenuRole.TrialStaffAdministration), CancellationToken.None)).ReturnsAsync(menuId);

        var redemption = Assert.IsType<InviteRedemption>(await invites.RedeemAsync(request, CancellationToken.None));
        await handler.HandleAsync(redemption, CancellationToken.None);
        Assert.Null(await invites.RedeemAsync(request with { OperationId = Guid.NewGuid() }, CancellationToken.None));
        var replay = Assert.IsType<InviteRedemption>(await invites.RedeemAsync(request, CancellationToken.None));
        await handler.HandleAsync(replay, CancellationToken.None);

        binding.Verify(store => store.EnsureBindingAsync(expected, CancellationToken.None), Times.Exactly(2));
        menus.Verify(service => service.SwitchMemberMenuAsync(It.IsAny<MenuSetMemberSwitchRequest>(),
            CancellationToken.None), Times.Exactly(2));
        binding.VerifyNoOtherCalls();
        menus.VerifyNoOtherCalls();
        Assert.Equal(host.LeaseAcquires, host.LeaseReleases);
    }

    /// <summary>
    /// 兩間教會共用同一 Channel 且有同一 LINE 主體時，必須按正式邀請區分教會、Contact 與宮格作業。
    /// 注入 B 第一次讀回錯案，確認 A 可續辦、B 零宮格，原事件重送只以 B 既有邀請完成。
    /// </summary>
    [Fact]
    public async Task TenantIsolation_AdminInvite_ConcurrentAB()
    {
        var binding = new Mock<IAdminBindingStore>(MockBehavior.Strict);
        var menus = new Mock<IMenuSetService>(MockBehavior.Strict);
        await using var host = new GoodShepherd2TestHost(services =>
        {
            services.AddSingleton(binding.Object);
            services.AddScoped(_ => new AdminBindingService(binding.Object, menus.Object));
        });
        await host.InitializeAsync();
        await using var scopeA = host.Services.CreateAsyncScope();
        await using var scopeB = host.Services.CreateAsyncScope();
        var handlerA = Assert.Single(scopeA.ServiceProvider.GetServices<IInvitePurposeHandler>());
        var handlerB = Assert.Single(scopeB.ServiceProvider.GetServices<IInvitePurposeHandler>());

        using var invites = new InMemoryInviteCodeService(static () => DateTimeOffset.UnixEpoch);
        Guid channel = Guid.NewGuid();
        var churchA = new InviteScope(GoodShepherd2TestHost.ChurchA, channel);
        var churchB = new InviteScope(GoodShepherd2TestHost.ChurchB, channel);
        var a = await invites.IssueAsync(new InviteIssueRequest(churchA, InvitePurpose.Administrator,
            Guid.NewGuid(), null, null), CancellationToken.None);
        var b = await invites.IssueAsync(new InviteIssueRequest(churchB, InvitePurpose.Administrator,
            Guid.NewGuid(), null, null), CancellationToken.None);
        var eventA = new InviteRedeemRequest(churchA, LineUser, Guid.NewGuid(), a.Code)
        {
            SourceWebhookEventId = "admin-invite-event-a"
        };
        var eventB = new InviteRedeemRequest(churchB, LineUser, Guid.NewGuid(), b.Code)
        {
            SourceWebhookEventId = "admin-invite-event-b"
        };
        Assert.Null(await invites.RedeemAsync(eventA with { Scope = churchB }, CancellationToken.None));
        Assert.Null(await invites.RedeemAsync(eventB with { Scope = churchA }, CancellationToken.None));

        var redeemed = await Task.WhenAll(invites.RedeemAsync(eventA, CancellationToken.None),
            invites.RedeemAsync(eventB, CancellationToken.None));
        var redemptionA = Assert.IsType<InviteRedemption>(redeemed[0]);
        var redemptionB = Assert.IsType<InviteRedemption>(redeemed[1]);
        var expectedA = new AdminInviteRedemption(a.InviteId, churchA.ChurchId, channel, LineUser)
        {
            OperationId = eventA.OperationId,
            SourceWebhookEventId = eventA.SourceWebhookEventId
        };
        var expectedB = new AdminInviteRedemption(b.InviteId, churchB.ChurchId, channel, LineUser)
        {
            OperationId = eventB.OperationId,
            SourceWebhookEventId = eventB.SourceWebhookEventId
        };
        var receiptA = new AdminBindingReceipt(expectedA, Guid.NewGuid(), MenuRole.TrialStaffAdministration);
        var receiptB = new AdminBindingReceipt(expectedB, Guid.NewGuid(), MenuRole.TrialStaffAdministration);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        binding.Setup(store => store.EnsureBindingAsync(expectedA, CancellationToken.None))
            .Returns(async (AdminInviteRedemption _, CancellationToken ct) =>
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                return receiptA;
            });
        binding.SetupSequence(store => store.EnsureBindingAsync(expectedB, CancellationToken.None))
            .Returns(() =>
            {
                entered.SetResult();
                return Task.FromResult<AdminBindingReceipt?>(receiptA);
            })
            .ReturnsAsync(receiptB);

        var menuA = new MenuSetMemberSwitchRequest(channel, churchA.ChurchId, receiptA.ContactId,
            a.InviteId, MenuRole.TrialStaffAdministration);
        var menuB = new MenuSetMemberSwitchRequest(channel, churchB.ChurchId, receiptB.ContactId,
            b.InviteId, MenuRole.TrialStaffAdministration);
        menus.Setup(item => item.SwitchMemberMenuAsync(It.Is<MenuSetMemberSwitchRequest>(request => MatchesMenu(request, menuA)), CancellationToken.None)).ReturnsAsync(Guid.NewGuid());
        menus.Setup(item => item.SwitchMemberMenuAsync(It.Is<MenuSetMemberSwitchRequest>(request => MatchesMenu(request, menuB)), CancellationToken.None)).ReturnsAsync(Guid.NewGuid());

        var acceptedA = handlerA.HandleAsync(redemptionA, CancellationToken.None);
        var rejectedB = Assert.ThrowsAsync<InvalidOperationException>(() =>
            handlerB.HandleAsync(redemptionB, CancellationToken.None));
        await Task.WhenAll(acceptedA, rejectedB);
        menus.Verify(item => item.SwitchMemberMenuAsync(It.Is<MenuSetMemberSwitchRequest>(request => MatchesMenu(request, menuA)), CancellationToken.None), Times.Once);
        menus.Verify(item => item.SwitchMemberMenuAsync(It.Is<MenuSetMemberSwitchRequest>(request => MatchesMenu(request, menuB)), CancellationToken.None), Times.Never);

        var replay = Assert.IsType<InviteRedemption>(await invites.RedeemAsync(eventB, CancellationToken.None));
        Assert.Equal(b.InviteId, replay.InviteId);
        Assert.Null(await invites.RedeemAsync(eventB with { OperationId = Guid.NewGuid() }, CancellationToken.None));
        await handlerB.HandleAsync(replay, CancellationToken.None);
        binding.Verify(store => store.EnsureBindingAsync(expectedA, CancellationToken.None), Times.Once);
        binding.Verify(store => store.EnsureBindingAsync(expectedB, CancellationToken.None), Times.Exactly(2));
        menus.Verify(item => item.SwitchMemberMenuAsync(It.Is<MenuSetMemberSwitchRequest>(request => MatchesMenu(request, menuB)), CancellationToken.None), Times.Once);
        binding.VerifyNoOtherCalls();
        menus.VerifyNoOtherCalls();
        Assert.Equal(host.LeaseAcquires, host.LeaseReleases);
    }

    /// <summary>宮格請求為新物件，逐欄比對已保存正式邀請、教會、頻道、會友與角色。</summary>
    private static bool MatchesMenu(MenuSetMemberSwitchRequest actual, MenuSetMemberSwitchRequest expected) =>
        actual.ChannelId == expected.ChannelId && actual.ChurchId == expected.ChurchId &&
        actual.ContactId == expected.ContactId && actual.IdempotencyKey == expected.IdempotencyKey &&
        actual.MenuRole == expected.MenuRole;

    /// <summary>缺少權威綁定資料層時，真主機不提供管理員用途處理器。</summary>
    [Fact]
    public async Task AdminInvite_MissingBindingStore_DoesNotRegisterHandler()
    {
        await using var host = new GoodShepherd2TestHost();
        await host.InitializeAsync();
        await using var scope = host.Services.CreateAsyncScope();
        Assert.Empty(scope.ServiceProvider.GetServices<IInvitePurposeHandler>());
    }

    /// <summary>錯誤用途、空教會或有指定 Contact 的回執必須在任何資料存取前拒絕。權威範圍衝突也不能排宮格。</summary>
    [Fact]
    public async Task AdminInvite_InvalidOrUnconfirmedBinding_DoesNotAssignMenu()
    {
        var binding = new Mock<IAdminBindingStore>(MockBehavior.Strict);
        var menus = new Mock<IMenuSetService>(MockBehavior.Strict);
        await using var host = new GoodShepherd2TestHost(services =>
        {
            services.AddSingleton(binding.Object);
            services.AddScoped(_ => new AdminBindingService(binding.Object, menus.Object));
        });
        await host.InitializeAsync();
        await using var scope = host.Services.CreateAsyncScope();
        var handler = Assert.Single(scope.ServiceProvider.GetServices<IInvitePurposeHandler>());
        var verified = new InviteRedemption(Guid.NewGuid(), new InviteScope(GoodShepherd2TestHost.ChurchA, Guid.NewGuid()),
            InvitePurpose.Administrator, LineUser, null)
        {
            OperationId = Guid.NewGuid(),
            SourceWebhookEventId = "admin-invite-unconfirmed-event"
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            handler.HandleAsync(verified with { Purpose = InvitePurpose.ProxyRegistration }, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            handler.HandleAsync(verified with { Scope = verified.Scope with { ChurchId = Guid.Empty } }, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            handler.HandleAsync(verified with { TargetContactId = Guid.NewGuid() }, CancellationToken.None));
        binding.VerifyNoOtherCalls();

        binding.Setup(store => store.EnsureBindingAsync(It.IsAny<AdminInviteRedemption>(), CancellationToken.None))
            .ReturnsAsync((AdminBindingReceipt?)null);
        await Assert.ThrowsAsync<InvalidOperationException>(() => handler.HandleAsync(verified, CancellationToken.None));
        binding.Verify(store => store.EnsureBindingAsync(It.IsAny<AdminInviteRedemption>(), CancellationToken.None), Times.Once);
        menus.VerifyNoOtherCalls();
        Assert.Equal(host.LeaseAcquires, host.LeaseReleases);
    }
}
