/*
檔案整體說明

目的與定位：依好牧人 2.0 規劃書第 11.4 節的圖 8，從單一會友已由伺服器讀回的教會狀態、
Contact、註冊草稿、管理角色、小組長身分及訂閱狀態，選出唯一宮格角色。此 Core 規則不
讀取 D365、LIFF、LINE、使用者快取，也不執行任何連結或解除連結操作。

主要功能與流程：依服務暫停、尚未綁定 Contact、Contact 停用、管理員（區分小組長及試用）、
小組長、一般會友的固定順序判定，遇到第一個相符狀態即停止。停用 Contact 會明確要求呼叫端
移除該教會宮格連結並回到 Channel M0；未綁 Contact 則依是否有草稿選擇 M0 或 ①。

信任邊界與生命週期：所有輸入必須來自授權後的伺服器權威資料；用戶端提供的角色、Contact、
訂閱或服務狀態不構成事實。回傳值只含固定角色及純布林決策，沒有 userId、個資、連線、快取、
背景工作或資源，不保存跨請求狀態。呼叫端須使用 Channel／userId／教會完整作用範圍派送單人
link 或最多 500 人的 F4 bulk link，並負責把角色變更及停用事件送入持久工作。
*/
#nullable enable
using System;

namespace SpeechMessageProducts.GoodShepherd.Core.MenuSets;

/// <summary>伺服器讀回的教會服務狀態，不能由使用者輸入選擇。</summary>
public enum MenuChurchServiceStatus
{
    /// <summary>教會服務正常，可依 Contact 和角色選擇個人宮格。</summary>
    Active = 1,
    /// <summary>教會服務暫停，所有使用者改用 Channel 共用暫停宮格。</summary>
    Suspended = 2
}

/// <summary>伺服器讀回的產品訂閱狀態，僅影響管理宮格是否使用試用版本。</summary>
public enum MenuSubscriptionStatus
{
    /// <summary>正式訂閱，管理員使用正式管理宮格。</summary>
    Regular = 1,
    /// <summary>試用訂閱，管理員使用受限制的試用管理宮格。</summary>
    Trial = 2
}

/// <summary>供 MenuSync 評估的一次性、唯讀伺服器狀態快照，不含使用者提供的授權資訊。</summary>
public sealed class MenuSyncFacts
{
    /// <summary>教會 Channel 服務目前是否暫停。</summary>
    public MenuChurchServiceStatus ServiceStatus { get; }
    /// <summary>伺服器是否查得該教會所屬的正式 Contact。</summary>
    public bool HasContact { get; }
    /// <summary>未綁定 Contact 時，伺服器是否查得仍有效的註冊草稿。</summary>
    public bool HasRegistrationDraft { get; }
    /// <summary>已存在 Contact 是否處於啟用狀態。</summary>
    public bool ContactEnabled { get; }
    /// <summary>伺服器權限資料是否確認 Contact 具有教會管理角色。</summary>
    public bool HasAdministrationRole { get; }
    /// <summary>伺服器角色資料是否確認 Contact 為小組長。</summary>
    public bool IsGroupLeader { get; }
    /// <summary>伺服器帳務狀態決定的正式或試用訂閱。</summary>
    public MenuSubscriptionStatus SubscriptionStatus { get; }

    /// <summary>建立供單次規則判定使用的伺服器狀態快照。</summary>
    /// <param name="serviceStatus">由伺服器讀回的 Channel／教會服務狀態。</param>
    /// <param name="hasContact">Contact 是否已綁定本教會。</param>
    /// <param name="hasRegistrationDraft">未綁 Contact 時是否存在註冊草稿。</param>
    /// <param name="contactEnabled">已綁定 Contact 是否啟用。</param>
    /// <param name="hasAdministrationRole">伺服器是否授予該教會管理角色。</param>
    /// <param name="isGroupLeader">伺服器角色資料是否標記為小組長。</param>
    /// <param name="subscriptionStatus">伺服器訂閱狀態。</param>
    /// <exception cref="ArgumentOutOfRangeException">任一列舉值不屬於已定義狀態。</exception>
    public MenuSyncFacts(MenuChurchServiceStatus serviceStatus, bool hasContact, bool hasRegistrationDraft,
        bool contactEnabled, bool hasAdministrationRole, bool isGroupLeader,
        MenuSubscriptionStatus subscriptionStatus)
    {
#if NET10_0_OR_GREATER
        if (!Enum.IsDefined(serviceStatus))
            throw new ArgumentOutOfRangeException(nameof(serviceStatus));
        if (!Enum.IsDefined(subscriptionStatus))
            throw new ArgumentOutOfRangeException(nameof(subscriptionStatus));
#else
        if (!Enum.IsDefined(typeof(MenuChurchServiceStatus), serviceStatus))
            throw new ArgumentOutOfRangeException(nameof(serviceStatus));
        if (!Enum.IsDefined(typeof(MenuSubscriptionStatus), subscriptionStatus))
            throw new ArgumentOutOfRangeException(nameof(subscriptionStatus));
#endif
        ServiceStatus = serviceStatus;
        HasContact = hasContact;
        HasRegistrationDraft = hasRegistrationDraft;
        ContactEnabled = contactEnabled;
        HasAdministrationRole = hasAdministrationRole;
        IsGroupLeader = isGroupLeader;
        SubscriptionStatus = subscriptionStatus;
    }
}

/// <summary>MenuSync 的固定角色結果及停用 Contact 的連結清理要求。</summary>
public sealed class MenuSyncDecision
{
    /// <summary>依伺服器狀態選出的唯一宮格角色；不是授權票證。</summary>
    public MenuRole Role { get; }
    /// <summary>是否須解除此教會宮格連結，使已停用 Contact 回到 Channel M0。</summary>
    public bool RemoveChurchMenuLink { get; }

    internal MenuSyncDecision(MenuRole role, bool removeChurchMenuLink)
    {
        Role = role;
        RemoveChurchMenuLink = removeChurchMenuLink;
    }
}

/// <summary>以規劃書第 11.4 節圖 8 的由上而下固定順序決定單一宮格角色。</summary>
/// <remarks>
/// 這個純規則函式不授權呼叫端，也不快取結果。Web／工作服務須先按已核身 Contact、所屬教會、
/// F8 管理角色及訂閱資料建立 facts，接著以既有 link API 套用結果；同一事件重跑必須得到相同角色。
/// 圖 8 先處理暫停分支，依本次已驗證的管理角色選擇共用暫停宮格。
/// 正常服務分支才判斷 Contact 停用，停用時要求解除該教會的個人宮格連結。
/// </remarks>
public static class MenuSync
{
    /// <summary>依照服務狀態、Contact、草稿、角色與訂閱狀態回傳唯一的宮格角色。</summary>
    /// <param name="facts">當次請求或工作從伺服器權威來源取得的狀態快照。</param>
    /// <returns>固定 MenuRole 及必要的停用連結清理決策。</returns>
    /// <exception cref="ArgumentNullException">狀態快照為 null。</exception>
    public static MenuSyncDecision Evaluate(MenuSyncFacts facts)
    {
#if NET10_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(facts);
#else
        if (facts is null) throw new ArgumentNullException(nameof(facts));
#endif

        if (facts.ServiceStatus == MenuChurchServiceStatus.Suspended)
        {
            return new MenuSyncDecision(facts.HasAdministrationRole
                ? MenuRole.ServiceSuspendedAdministrator
                : MenuRole.ServiceSuspendedMember, false);
        }

        if (!facts.HasContact)
        {
            return new MenuSyncDecision(facts.HasRegistrationDraft
                ? MenuRole.RegistrationReview
                : MenuRole.ChannelDefault, false);
        }

        if (!facts.ContactEnabled)
            return new MenuSyncDecision(MenuRole.ChannelDefault, true);

        if (facts.HasAdministrationRole)
        {
            if (facts.IsGroupLeader)
            {
                return new MenuSyncDecision(facts.SubscriptionStatus == MenuSubscriptionStatus.Trial
                    ? MenuRole.TrialGroupLeaderAdministration
                    : MenuRole.GroupLeaderAdministration, false);
            }

            return new MenuSyncDecision(facts.SubscriptionStatus == MenuSubscriptionStatus.Trial
                ? MenuRole.TrialStaffAdministration
                : MenuRole.StaffAdministration, false);
        }

        return new MenuSyncDecision(facts.IsGroupLeader ? MenuRole.GroupLeader : MenuRole.Member, false);
    }
}
