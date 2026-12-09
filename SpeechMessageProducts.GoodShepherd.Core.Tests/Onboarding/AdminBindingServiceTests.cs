/*
 * 檔案整體說明
 * 目的與定位：驗證 G1-5 管理員兌換後的 Core 綁定流程與宮格作業範圍。
 * 主要流程：以帶同一 OperationId／WebhookEventId 的伺服器兌換回執及已驗事件範圍呼叫正式服務。資料層替身回傳同案持久結果，
 * 宮格以有界記憶體服務保存當次測試的作業，驗證即使沒有追蹤事件也能接續。
 * 故障與隔離：注入零教會、異教會、異 Channel、異帳號或資料層範圍不符。
 * 認證不符須在零資料層呼叫且零宮格提交時拒絕，資料層拒絕與錯誤讀回均不能排程。
 * 資源與清理：測試獨占合成身分與替身，完整等待每次操作，最後處置有界宮格服務。
 * 注入缺少 OperationId 的舊式回執，必須在零資料層呼叫下拒絕。無 D365、LINE、F4 或真實邀請，測試未證明資料庫唯一鍵與實機角色指派。
 */
using System;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Onboarding;

/// <summary>保護已驗邀請、目前 Channel 與綁定讀回的一致性。</summary>
public sealed class AdminBindingServiceTests
{
    private const string LineUser = "U0123456789abcdef0123456789abcdef";
    private const string OtherLineUser = "Uabcdef0123456789abcdef0123456789";

    /// <summary>已是好友者只需已驗兌換。重送使用同一正式收據、Contact 與宮格作業。</summary>
    [Fact]
    public async Task AdminInvite_AlreadyFriend_NoFollowNeeded()
    {
        var invite = CreateRedemption();
        Guid contactId = Guid.NewGuid();
        using var menus = new InMemoryMenuSetService(1);
        var store = new BindingStore(invite, contactId, MenuRole.TrialStaffAdministration);
        var service = new AdminBindingService(store, menus);

        var first = await service.BindAsync(invite, invite.ChurchId, invite.ChannelId, LineUser, CancellationToken.None);
        var retry = await service.BindAsync(invite, invite.ChurchId, invite.ChannelId, LineUser, CancellationToken.None);
        var request = new MenuSetMemberSwitchRequest(invite.ChannelId, invite.ChurchId, contactId, invite.InviteId,
            MenuRole.TrialStaffAdministration);

        Assert.NotNull(first);
        Assert.Equal(first, retry);
        Assert.Equal(first, await menus.SwitchMemberMenuAsync(request, CancellationToken.None));
    }

    /// <summary>空教會或與已核身事件的教會、Channel、帳號不符時，不進入綁定儲存。</summary>
    [Theory]
    [InlineData("empty")]
    [InlineData("church")]
    [InlineData("channel")]
    [InlineData("user")]
    [InlineData("missing-operation")]
    public async Task AdminBinding_ScopeMismatch_RejectsBeforeStore(string scenario)
    {
        var invite = scenario == "missing-operation"
            ? CreateRedemption() with { OperationId = Guid.Empty }
            : CreateRedemption();
        var store = new BindingStore(invite, Guid.NewGuid(), MenuRole.TrialStaffAdministration);
        using var menus = new InMemoryMenuSetService(1);
        var service = new AdminBindingService(store, menus);
        Guid churchId = scenario == "empty" ? Guid.Empty : scenario == "church" ? Guid.NewGuid() : invite.ChurchId;
        Guid channelId = scenario == "channel" ? Guid.NewGuid() : invite.ChannelId;
        string lineId = scenario == "user" ? OtherLineUser : LineUser;

        Assert.Null(await service.BindAsync(invite, churchId, channelId, lineId, CancellationToken.None));
        Assert.Equal(0, store.Calls);
        Assert.NotEqual(Guid.Empty, await menus.BuildForChurchAsync(
            new MenuSetOperationRequest(invite.ChannelId, invite.ChurchId, Guid.NewGuid()), CancellationToken.None));
    }

    /// <summary>儲存讀回錯誤對象或不具管理資格時不發布宮格，真實資料一致性故障保持可診斷。</summary>
    [Theory]
    [InlineData("user")]
    [InlineData("contact")]
    [InlineData("role")]
    public async Task AdminBinding_InconsistentReadback_RejectsBeforeMenu(string scenario)
    {
        var invite = CreateRedemption();
        var resultInvite = scenario == "user" ? invite with { LineUserId = OtherLineUser } : invite;
        var store = new BindingStore(resultInvite, scenario == "contact" ? Guid.Empty : Guid.NewGuid(),
            scenario == "role" ? MenuRole.Member : MenuRole.StaffAdministration);
        using var menus = new InMemoryMenuSetService(1);
        var service = new AdminBindingService(store, menus);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.BindAsync(invite, invite.ChurchId, invite.ChannelId, LineUser, CancellationToken.None));
        Assert.Equal(1, store.Calls);
        Assert.NotEqual(Guid.Empty, await menus.BuildForChurchAsync(
            new MenuSetOperationRequest(invite.ChannelId, invite.ChurchId, Guid.NewGuid()), CancellationToken.None));
    }

    /// <summary>資料層發現兌換已不屬於當次 Channel 時，服務沿用拒絕，宮格容量仍完整可用。</summary>
    [Fact]
    public async Task AdminBinding_AuthoritativeRejection_LeavesMenuUnchanged()
    {
        var invite = CreateRedemption();
        var store = new BindingStore(invite, Guid.NewGuid(), MenuRole.TrialStaffAdministration, denied: true);
        using var menus = new InMemoryMenuSetService(1);
        var service = new AdminBindingService(store, menus);

        Assert.Null(await service.BindAsync(invite, invite.ChurchId, invite.ChannelId, LineUser, CancellationToken.None));
        Assert.Equal(1, store.Calls);
        Assert.NotEqual(Guid.Empty, await menus.BuildForChurchAsync(
            new MenuSetOperationRequest(invite.ChannelId, invite.ChurchId, Guid.NewGuid()), CancellationToken.None));
    }

    /// <summary>建立帶伺服器原事件識別的合成兌換，測試不略過正式冪等前置。</summary>
    private static AdminInviteRedemption CreateRedemption() =>
        new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), LineUser)
        {
            OperationId = Guid.NewGuid(),
            SourceWebhookEventId = "admin-binding-test-event"
        };

    /// <summary>每個案例獨占一筆合成資料層結果。只記入場次數，無外部依賴或待釋放資源。</summary>
    private sealed class BindingStore(AdminInviteRedemption invite, Guid contactId, MenuRole role, bool denied = false) : IAdminBindingStore
    {
        /// <summary>只供此測試確認授權拒絕發生於資料層之前或之後。</summary>
        internal int Calls { get; private set; }

        /// <summary>模擬資料層對同一正式兌換交付同一 Contact 與已驗管理角色，並觀察呼叫端取消。</summary>
        public Task<AdminBindingReceipt?> EnsureBindingAsync(AdminInviteRedemption redemption, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Calls++;
            return Task.FromResult<AdminBindingReceipt?>(denied ? null : new AdminBindingReceipt(invite, contactId, role));
        }
    }
}
