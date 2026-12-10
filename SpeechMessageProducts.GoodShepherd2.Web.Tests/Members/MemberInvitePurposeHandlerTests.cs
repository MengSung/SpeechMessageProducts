/*
檔案整體說明
目的與定位：驗證 G1-7 MemberBinding 用途 owner 與 F4 會友宮格續作的產品流程邊界。
主要功能與流程：以測試自有的綁定 store 及嚴格 F4 mock，確認 handler 只將原 InviteId、OperationId、Contact 與同教會／Channel 傳入用途 owner，只有 store 回讀指定 Contact 後才排入固定 MenuRole.Member 的 F4 工作；缺少綁定回執時不排程。
使用邊界與維護：替身不連線 D365、LINE、SQL 或 F4。每個測試只有區域內 request／callback 狀態，沒有靜態集合、timer、subscription 或背景工作；所有 Task 由測試 await 完成。這些案例只驗 handler 委派和工作鍵，不代表同交易 SDK、Published metadata 或 LiveGS2 通過。
*/
using SpeechMessageProducts.GoodShepherd.Core.Invites;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd2.Web.Members;
using Moq;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Members;

/// <summary>保護既有會友綁定成功讀回後才接續 F4，拒絕時不能排宮格工作。</summary>
public sealed class MemberInvitePurposeHandlerTests
{
    /// <summary>只把完整指定 Contact 回執交給原 InviteId 的固定會友角色 F4 工作。</summary>
    [Fact]
    public async Task HandleAsync_ConfirmedBinding_EnqueuesMemberMenuUsingOriginalInviteKey()
    {
        var redemption = CreateRedemption();
        var binding = new BindingStoreFake(redemption.TargetContactId);
        var menus = new Mock<IMenuSetService>(MockBehavior.Strict);
        menus.Setup(service => service.SwitchMemberMenuAsync(It.Is<MenuSetMemberSwitchRequest>(request =>
                request.ChannelId == redemption.Scope.ChannelId && request.ChurchId == redemption.Scope.ChurchId &&
                request.ContactId == redemption.TargetContactId && request.IdempotencyKey == redemption.InviteId &&
                request.MenuRole == MenuRole.Member), default))
            .ReturnsAsync(Guid.NewGuid());
        var handler = new MemberInvitePurposeHandler(binding, menus.Object);

        await handler.HandleAsync(redemption, default);

        Assert.Equal(redemption, Assert.Single(binding.Calls));
        menus.VerifyAll();
    }

    /// <summary>交易 owner 未讀回指定 Contact 時，向原事件回報失敗且不得排入 F4。</summary>
    [Fact]
    public async Task HandleAsync_MissingBindingReadback_DoesNotScheduleF4()
    {
        var redemption = CreateRedemption();
        var binding = new BindingStoreFake(null);
        var menus = new Mock<IMenuSetService>(MockBehavior.Strict);
        var handler = new MemberInvitePurposeHandler(binding, menus.Object);

        await Assert.ThrowsAsync<InvalidOperationException>(() => handler.HandleAsync(redemption, default));

        Assert.Equal(redemption, Assert.Single(binding.Calls));
        menus.VerifyNoOtherCalls();
    }

    /// <summary>固定同一事件資料，避免候選輸入暗帶另一個操作或 Contact。</summary>
    private static InviteRedemption CreateRedemption() => new(Guid.NewGuid(),
        new InviteScope(Guid.NewGuid(), Guid.NewGuid()), InvitePurpose.MemberBinding,
        "U0123456789abcdef0123456789abcdef", Guid.NewGuid())
    {
        OperationId = Guid.NewGuid(),
        SourceWebhookEventId = "original-member-invite-event"
    };

    /// <summary>測試自有的綁定 owner 替身，只保存本案回執與 detached 輸入。</summary>
    private sealed class BindingStoreFake(Guid? contactId) : IMemberInviteBindingStore
    {
        /// <summary>呼叫端交付的當次回執。</summary>
        internal List<InviteRedemption> Calls { get; } = [];

        /// <summary>記錄輸入後回傳預先指定的回讀結果，不模擬或宣稱 Dataverse 交易。</summary>
        public Task<Guid?> EnsureBindingAsync(InviteRedemption redemption, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls.Add(redemption);
            return Task.FromResult(contactId);
        }
    }
}
