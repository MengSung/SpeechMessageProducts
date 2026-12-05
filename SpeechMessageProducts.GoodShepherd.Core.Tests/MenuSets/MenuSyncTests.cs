/*
檔案整體說明

目的與定位：驗證規劃書第 11.4 節圖 8 的純 Core MenuSync 判定矩陣，保護不同 Contact／草稿、
服務狀態、管理角色、組長身分及訂閱狀態得到唯一且可重複的宮格角色。測試不連 D365、LINE、
LIFF、F4 或真實帳務資料來源。

主要功能與流程：以方法內合成 facts 注入圖 8 每一個分支與優先序，包含暫停服務、未綁定但有／無
草稿、停用 Contact、一般管理員、試用管理員、管理組長、一般組長與一般會友；另注入未知列舉。

保護契約與故障注入：每案斷言固定 MenuRole 與停用 Contact 的解除連結旗標，並確認暫停服務優先於
Contact 停用。未知 enum 必須在建構快照時拒絕，不得退回較低權限角色；所有狀態為區域純值，
沒有共用可變 owner、外部連線、背景工作或待清理資源。離線規則測試不代表整合或實機驗收。

使用邊界與維護：測試合成 facts 不提供授權證據；Web 呼叫端須從權威來源建立 facts 並負責將決策
送入作用範圍完整的 link／bulk link 工作。新增狀態前同步核對圖 8、MenuRole 及雙目標測試。
*/
using System;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.MenuSets;

/// <summary>以合成伺服器事實驗證 MenuSync 全部固定判定分支及拒絕邊界。</summary>
public sealed class MenuSyncTests
{
    /// <summary>暫停服務時管理員使用 S-A 共用宮格。</summary>
    [Fact]
    public void MenuSync_SuspendedAdministrator_UsesSharedAdminMenu()
    {
        var decision = MenuSync.Evaluate(Facts(serviceStatus: MenuChurchServiceStatus.Suspended,
            hasContact: false, hasAdministrationRole: true));

        Assert.Equal(MenuRole.ServiceSuspendedAdministrator, decision.Role);
        Assert.False(decision.RemoveChurchMenuLink);
    }

    /// <summary>暫停服務時非管理員使用 S-M 共用宮格，即使尚未綁定 Contact。</summary>
    [Fact]
    public void MenuSync_SuspendedMember_PrecedesContactChecks()
    {
        var decision = MenuSync.Evaluate(Facts(serviceStatus: MenuChurchServiceStatus.Suspended,
            hasContact: false, hasRegistrationDraft: true));

        Assert.Equal(MenuRole.ServiceSuspendedMember, decision.Role);
        Assert.False(decision.RemoveChurchMenuLink);
    }

    /// <summary>尚無 Contact 且沒有草稿時回 Channel 的 M0 預設宮格。</summary>
    [Fact]
    public void MenuSync_NoContactAndNoDraft_UsesChannelDefault()
    {
        var decision = MenuSync.Evaluate(Facts(hasContact: false));

        Assert.Equal(MenuRole.ChannelDefault, decision.Role);
        Assert.False(decision.RemoveChurchMenuLink);
    }

    /// <summary>尚無 Contact 但有註冊草稿時使用 ①，不顯示審核進度。</summary>
    [Fact]
    public void MenuSync_DraftWithoutContact_UsesRegistrationReview()
    {
        var decision = MenuSync.Evaluate(Facts(hasContact: false, hasRegistrationDraft: true));

        Assert.Equal(MenuRole.RegistrationReview, decision.Role);
        Assert.False(decision.RemoveChurchMenuLink);
    }

    /// <summary>Contact 已停用時回 M0 並要求解除教會宮格連結，避免殘留受限權限。</summary>
    [Fact]
    public void MenuSync_DisabledContact_UsesDefaultAndRemovesChurchLink()
    {
        var decision = MenuSync.Evaluate(Facts(contactEnabled: false, hasAdministrationRole: true,
            isGroupLeader: true));

        Assert.Equal(MenuRole.ChannelDefault, decision.Role);
        Assert.True(decision.RemoveChurchMenuLink);
    }

    /// <summary>正式同工管理員依圖 8 使用⑤。</summary>
    [Fact]
    public void MenuSync_StaffAdministrator_UsesRegularAdministrationMenu()
    {
        Assert.Equal(MenuRole.StaffAdministration,
            MenuSync.Evaluate(Facts(hasAdministrationRole: true)).Role);
    }

    /// <summary>試用同工管理員以⑤T取代正式⑤。</summary>
    [Fact]
    public void MenuSync_TrialStaffAdministrator_UsesTrialMenu()
    {
        Assert.Equal(MenuRole.TrialStaffAdministration,
            MenuSync.Evaluate(Facts(hasAdministrationRole: true,
                subscriptionStatus: MenuSubscriptionStatus.Trial)).Role);
    }

    /// <summary>兼任小組長的正式管理員使用⑦。</summary>
    [Fact]
    public void MenuSync_GroupLeaderAdministrator_UsesLeaderAdministrationMenu()
    {
        Assert.Equal(MenuRole.GroupLeaderAdministration,
            MenuSync.Evaluate(Facts(hasAdministrationRole: true, isGroupLeader: true)).Role);
    }

    /// <summary>兼任小組長的試用管理員以⑦T取代正式⑦。</summary>
    [Fact]
    public void MenuSync_TrialGroupLeaderAdministrator_UsesTrialMenu()
    {
        Assert.Equal(MenuRole.TrialGroupLeaderAdministration,
            MenuSync.Evaluate(Facts(hasAdministrationRole: true, isGroupLeader: true,
                subscriptionStatus: MenuSubscriptionStatus.Trial)).Role);
    }

    /// <summary>沒有管理角色的小組長使用③。</summary>
    [Fact]
    public void MenuSync_GroupLeaderWithoutAdmin_UsesLeaderMenu()
    {
        Assert.Equal(MenuRole.GroupLeader,
            MenuSync.Evaluate(Facts(isGroupLeader: true)).Role);
    }

    /// <summary>一般有效 Contact 使用②。</summary>
    [Fact]
    public void MenuSync_OrdinaryMember_UsesMemberMenu()
    {
        Assert.Equal(MenuRole.Member, MenuSync.Evaluate(Facts()).Role);
    }

    /// <summary>未知服務或訂閱列舉於進入判定前拒絕，不退回低權限選單。</summary>
    [Theory]
    [InlineData((MenuChurchServiceStatus)99, MenuSubscriptionStatus.Regular)]
    [InlineData(MenuChurchServiceStatus.Active, (MenuSubscriptionStatus)99)]
    public void MenuSync_UnknownServerState_IsRejected(MenuChurchServiceStatus serviceStatus,
        MenuSubscriptionStatus subscriptionStatus)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Facts(
            serviceStatus: serviceStatus, subscriptionStatus: subscriptionStatus));
    }

    private static MenuSyncFacts Facts(
        MenuChurchServiceStatus serviceStatus = MenuChurchServiceStatus.Active,
        bool hasContact = true,
        bool hasRegistrationDraft = false,
        bool contactEnabled = true,
        bool hasAdministrationRole = false,
        bool isGroupLeader = false,
        MenuSubscriptionStatus subscriptionStatus = MenuSubscriptionStatus.Regular) =>
        new MenuSyncFacts(serviceStatus, hasContact, hasRegistrationDraft, contactEnabled,
            hasAdministrationRole, isGroupLeader, subscriptionStatus);
}
