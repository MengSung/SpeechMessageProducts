/*
檔案整體說明
目的與定位：以合成 LINE 及授權快照驗證 G1-4 單人宮格切換與解除。
主要功能與流程：注入原連結、角色變動、成功、讀回不一致與其他教會連結。確認受授權的異動
只發生一次，結果不明須重新讀回，其他教會與未核對角色均不能觸發寫入。
使用邊界與維護：各案例獨占替身、快照及識別，不建立連線、背景工作或憑證，所有 I/O 等待歸還。
*/
using System.Net;
using Line.Messaging;
using Moq;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.LaneB;

/// <summary>驗證短期 LINE 租約上的寫入與讀回，錯誤資料不影響其他教會。</summary>
public sealed class MenuMemberSwitchOperationTests
{
    /// <summary>角色或目前教會在查詢期間改派不得設定。原作業重送沿用已達成的結果。</summary>
    [Theory]
    [InlineData("link", 1)]
    [InlineData("already", 0)]
    [InlineData("bad-role", 0)]
    [InlineData("reassigned", 0)]
    [InlineData("link-changed", 0)]
    [InlineData("mismatch", 1)]
    [InlineData("deleted-target", 0)]
    public async Task Active_ReadsAuthorityBeforeWriteAndConfirmsResult(string scenario, int count)
    {
        const string user = "Uaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        const string target = "richmenu-target";
        var contact = new MenuJobSwitchMember(Guid.NewGuid(), user, true);
        var role = scenario == "bad-role" ? MenuRole.GroupLeader : MenuRole.Member;
        var decision = new MenuSyncFacts(MenuChurchServiceStatus.Active, true, false, true, false,
            false, MenuSubscriptionStatus.Regular);
        var sdk = new Mock<ILineMessagingClient>(MockBehavior.Strict);
        var current = scenario == "already" ? target : "richmenu-current";
        sdk.Setup(s => s.GetRichMenuIdOfUserAsync(user)).ReturnsAsync(() => current);
        if (scenario == "link-changed")
            sdk.SetupSequence(s => s.GetRichMenuIdOfUserAsync(user))
                .ReturnsAsync("richmenu-current").ReturnsAsync("richmenu-new-assignment");
        sdk.Setup(s => s.GetRichMenuAsync(target)).ReturnsAsync(() =>
            new RichMenu().ToResponseRichMenu(scenario == "deleted-target" ? "richmenu-other" : target));
        sdk.Setup(s => s.LinkRichMenuToUserAsync(user, target)).Callback(() =>
        {
            if (scenario != "mismatch") current = target;
        }).Returns(Task.CompletedTask);
        var checks = 0;
        Task<MenuJobSwitchMember> Recheck(CancellationToken _) => scenario == "reassigned" && ++checks == 2
            ? Task.FromResult(contact with { Enabled = false }) : Task.FromResult(contact);

        var work = MenuMemberSwitchOperation.ApplyAsync(sdk.Object, contact, role, target,
            Recheck, _ => MenuSync.Evaluate(decision), _ => false, default);
        if (scenario is "link" or "already") await work;
        else await Assert.ThrowsAsync<InvalidOperationException>(() => work);

        sdk.Verify(s => s.LinkRichMenuToUserAsync(user, target), Times.Exactly(count));
        sdk.Verify(s => s.UnLinkRichMenuFromUserAsync(It.IsAny<string>()), Times.Never);
    }

    /// <summary>僅在確認目前連結屬於此教會時解除，且須確認系統預設有效與解除後查無個人連結。</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task Disabled_RejectsForeignMenuAndReplaysAbsentBinding(bool owned, bool absent)
    {
        const string user = "Ubbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        const string oldMenu = "richmenu-own";
        const string defaultMenu = "richmenu-default";
        var contact = new MenuJobSwitchMember(Guid.NewGuid(), user, false);
        var decision = new MenuSyncFacts(MenuChurchServiceStatus.Active, true, false, false, false,
            false, MenuSubscriptionStatus.Regular);
        var sdk = new Mock<ILineMessagingClient>(MockBehavior.Strict);
        var linked = !absent;
        sdk.Setup(s => s.GetRichMenuIdOfUserAsync(user)).Returns(() => linked
            ? Task.FromResult(oldMenu)
            : Task.FromException<string>(new HttpRequestException("合成查無個人連結", null, HttpStatusCode.NotFound)));
        sdk.Setup(s => s.GetDefaultRichMenuIdAsync()).ReturnsAsync(defaultMenu);
        sdk.Setup(s => s.GetRichMenuAsync(defaultMenu)).ReturnsAsync(new RichMenu().ToResponseRichMenu(defaultMenu));
        sdk.Setup(s => s.UnLinkRichMenuFromUserAsync(user)).Callback(() => linked = false).Returns(Task.CompletedTask);

        var work = MenuMemberSwitchOperation.ApplyAsync(sdk.Object, contact, MenuRole.ChannelDefault, null,
            _ => Task.FromResult(contact), _ => MenuSync.Evaluate(decision), id => id == oldMenu && owned, default);
        if (owned || absent) await work;
        else await Assert.ThrowsAsync<InvalidOperationException>(() => work);

        sdk.Verify(s => s.UnLinkRichMenuFromUserAsync(user), Times.Exactly(owned && !absent ? 1 : 0));
        sdk.Verify(s => s.LinkRichMenuToUserAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }
}
