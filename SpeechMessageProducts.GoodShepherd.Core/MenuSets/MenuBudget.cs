/*
檔案整體說明

目的與定位：定義 G1-4 宮格建立前的純值預算輸入與 fail-closed 判斷，供 Channel 分批工作
在呼叫 LINE 建立 API 之前使用。設定由 Host 從經審核的產品設定提供，本規則不讀設定檔、
不連線 LINE，也不保存跨請求資料。

主要功能與流程：將系統保留數、Channel 既有教會宮格、目前換版暫存、這次要求建立數合計，
同時核對設定的 Channel 預算、平台硬上限 1,000 與單教會上限。任何負值、超上限設定、
Channel 超額或單教會超額都在外部 I/O 前拒絕整組候選。

使用邊界與維護：數量只能來自已授權 Channel 的權威讀回／設定，不得用 caller 路由或顯示名稱
分組推算。方法不取得鎖、不建立資源，呼叫端仍須依 F4 在同一 Channel 依序分批並在換版失敗時
保留舊版。此純規則測試不能取代 LINE 容量探測或測試環境實機證據。
*/
using System;

namespace SpeechMessageProducts.GoodShepherd.Core.MenuSets;

/// <summary>單次預算判斷所需的不可變 Channel 與教會容量快照。</summary>
public sealed class MenuBudgetSnapshot
{
    /// <summary>LINE 對單一 Channel 的宮格硬上限。</summary>
    public int ChannelLimit { get; }
    /// <summary>產品設定的 Channel 容量，不得高於平台硬上限。</summary>
    public int ConfiguredChannelBudget { get; }
    /// <summary>產品設定的單一教會宮格上限。</summary>
    public int PerChurchLimit { get; }
    /// <summary>目前由平台保留的 Channel 共用宮格數。</summary>
    public int SystemReservedMenus { get; }
    /// <summary>Channel 內所有教會已存在且仍保留的宮格數。</summary>
    public int ActiveTenantMenus { get; }
    /// <summary>目前唯一進行換版的暫存宮格數。</summary>
    public int SwapTemporaryMenus { get; }
    /// <summary>這次操作候選要求新增的宮格數。</summary>
    public int RequestedMenus { get; }
    /// <summary>目標教會目前已存在的宮格數。</summary>
    public int CurrentChurchMenus { get; }

    /// <summary>建立一份單次使用的容量快照；實際限值由產品設定提供。</summary>
    /// <param name="channelLimit">LINE Channel 技術硬上限，範圍 1 到 1,000。</param>
    /// <param name="configuredChannelBudget">設定中的 Channel 預算，範圍 1 到 channelLimit。</param>
    /// <param name="perChurchLimit">設定中的單教會上限，不可超過 channelLimit。</param>
    /// <param name="systemReservedMenus">平台共用保留數量。</param>
    /// <param name="activeTenantMenus">Channel 所有教會既有宮格總數。</param>
    /// <param name="swapTemporaryMenus">單一換版暫存數量。</param>
    /// <param name="requestedMenus">這次候選所需建立數。</param>
    /// <param name="currentChurchMenus">目標教會目前宮格數。</param>
    /// <exception cref="ArgumentOutOfRangeException">限值負值、超出平台硬上限或計數為負時。</exception>
    public MenuBudgetSnapshot(int channelLimit, int configuredChannelBudget, int perChurchLimit,
        int systemReservedMenus, int activeTenantMenus, int swapTemporaryMenus, int requestedMenus,
        int currentChurchMenus = 0)
    {
        if (channelLimit < 1 || channelLimit > MenuBudget.PlatformChannelLimit)
            throw new ArgumentOutOfRangeException(nameof(channelLimit));
        if (configuredChannelBudget < 1 || configuredChannelBudget > channelLimit)
            throw new ArgumentOutOfRangeException(nameof(configuredChannelBudget));
        if (perChurchLimit < 1 || perChurchLimit > channelLimit)
            throw new ArgumentOutOfRangeException(nameof(perChurchLimit));
        RequireNonNegative(systemReservedMenus, nameof(systemReservedMenus));
        RequireNonNegative(activeTenantMenus, nameof(activeTenantMenus));
        RequireNonNegative(swapTemporaryMenus, nameof(swapTemporaryMenus));
        RequireNonNegative(requestedMenus, nameof(requestedMenus));
        RequireNonNegative(currentChurchMenus, nameof(currentChurchMenus));

        ChannelLimit = channelLimit;
        ConfiguredChannelBudget = configuredChannelBudget;
        PerChurchLimit = perChurchLimit;
        SystemReservedMenus = systemReservedMenus;
        ActiveTenantMenus = activeTenantMenus;
        SwapTemporaryMenus = swapTemporaryMenus;
        RequestedMenus = requestedMenus;
        CurrentChurchMenus = currentChurchMenus;
    }

    private static void RequireNonNegative(int value, string parameterName)
    {
        if (value < 0) throw new ArgumentOutOfRangeException(parameterName);
    }
}

/// <summary>對單一 MenuBudgetSnapshot 執行無 I/O 的容量判斷。</summary>
public static class MenuBudget
{
    /// <summary>LINE 對一個 Channel 可建立的硬容量上限；產品預算仍由設定檔決定。</summary>
    public const int PlatformChannelLimit = 1000;

    /// <summary>當 Channel 總容量或目標教會上限不足時，在建立任何宮格前拒絕整組操作。</summary>
    /// <param name="snapshot">由呼叫端取得且只屬於本次操作的權威計數快照。</param>
    /// <exception cref="ArgumentNullException">快照為 null。</exception>
    /// <exception cref="InvalidOperationException">本次候選超過設定 Channel 預算或教會上限。</exception>
    public static void EnsureCanAllocate(MenuBudgetSnapshot snapshot)
    {
#if NET10_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(snapshot);
#else
        if (snapshot is null) throw new ArgumentNullException(nameof(snapshot));
#endif

        var projectedChannelTotal = (long)snapshot.SystemReservedMenus + snapshot.ActiveTenantMenus +
            snapshot.SwapTemporaryMenus + snapshot.RequestedMenus;
        var projectedChurchTotal = (long)snapshot.CurrentChurchMenus + snapshot.RequestedMenus;
        var permittedChannelTotal = Math.Min(snapshot.ChannelLimit, snapshot.ConfiguredChannelBudget);
        if (projectedChannelTotal > permittedChannelTotal || projectedChurchTotal > snapshot.PerChurchLimit)
            throw new InvalidOperationException("The menu candidate exceeds the configured Channel or church budget.");
    }
}
