/*
檔案整體說明

目的與定位：承載 G1-4 線 B 的無秘密宮格容量預算與 bulk link 上限，並將 Host 啟動時
驗證過的設定轉成單次 Core 容量快照。設定來自固定發佈目錄的 `appsettings.GS2LaneB.json`，
部署環境可依 Microsoft 組態來源優先序覆寫；不讀取 request 或租戶輸入。

主要功能與流程：每小時速率由 F4 的 Host 設定單獨驗證。本容量設定不超過平台 1,000 張容量，核對 Channel 預算等於系統保留、
最大教會數乘每教會上限及換版暫存的總和，bulk link 不超過 500 人。Host 註冊 Options 啟動驗證；
呼叫端以已讀回的活動量建立 MenuBudgetSnapshot，超出設定的換版暫存量即在外部 I/O 前拒絕。

信任邊界與生命週期：本型別只含部署級整數，無使用者、租戶、秘密、快取、連線或可變請求狀態；
每個 Host 的 Options 快照由 DI 擁有並隨 Host 關閉釋放。設定錯誤使 Host 啟動失敗，不回退至
記憶體預算或預設值。變更設定須重啟 Host；實際佔用量必須由操作端讀回。
*/
using System;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;

namespace SpeechMessageProducts.GoodShepherd2.Web.LaneB;

/// <summary>由部署設定提供且於 Host 啟動驗證的 G1-4 宮格容量與速率快照。</summary>
internal sealed class MenuSetBudgetOptions
{
    /// <summary>線 B 宮格設定在組態樹中的固定區段。</summary>
    public const string SectionName = "MenuSets:Budget";

    /// <summary>Channel 允許配置的宮格總預算，不含 LINE 技術硬上限。</summary>
    public int ChannelBudget { get; set; }
    /// <summary>每 Channel 系統共用保留宮格數。</summary>
    public int SystemReservedMenus { get; set; }
    /// <summary>每 Channel 設計容量中的最大教會數。</summary>
    public int ChurchesPerChannel { get; set; }
    /// <summary>每間教會可佔用的宮格數。</summary>
    public int PerChurchLimit { get; set; }
    /// <summary>換版時允許同一教會新舊版本並存的宮格數。</summary>
    public int SwapTemporaryMenus { get; set; }
    /// <summary>單次 LINE bulk link 最多處理的使用者數。</summary>
    public int BulkLinkBatchSize { get; set; }

    /// <summary>判斷部署設定是否符合容量公式及已知平台／API 邊界。</summary>
    /// <returns>所有數值有效且 ChannelBudget 與其組成相符時為 true。</returns>
    public bool IsValid()
    {
        if (ChannelBudget < 1 || ChannelBudget > MenuBudget.PlatformChannelLimit ||
            SystemReservedMenus < 0 || ChurchesPerChannel < 1 || PerChurchLimit < 1 ||
            SwapTemporaryMenus < 1 || SwapTemporaryMenus > PerChurchLimit ||
            BulkLinkBatchSize < 1 || BulkLinkBatchSize > 500)
        {
            return false;
        }

        var computedBudget = (long)SystemReservedMenus +
            (long)ChurchesPerChannel * PerChurchLimit + SwapTemporaryMenus;
        return computedBudget == ChannelBudget;
    }

    /// <summary>以此部署設定建立本次操作的容量快照，活動量仍須來自同一授權 Channel 的權威讀回。</summary>
    /// <param name="activeTenantMenus">Channel 內所有教會目前使用中的宮格數。</param>
    /// <param name="currentChurchMenus">目標教會目前佔用宮格數。</param>
    /// <param name="currentSwapTemporaryMenus">本 Channel 當下換版暫存宮格數。</param>
    /// <param name="requestedMenus">本次候選需要建立的宮格數。</param>
    /// <returns>供 Core 在任何 LINE 建立前檢查的純值快照。</returns>
    /// <exception cref="InvalidOperationException">部署設定尚未通過啟動驗證。</exception>
    /// <exception cref="ArgumentOutOfRangeException">換版暫存量超出設定，或 Core 偵測其他負數計數。</exception>
    public MenuBudgetSnapshot CreateSnapshot(int activeTenantMenus, int currentChurchMenus,
        int currentSwapTemporaryMenus, int requestedMenus)
    {
        if (!IsValid())
            throw new InvalidOperationException("The deployed menu budget settings are invalid.");
        ArgumentOutOfRangeException.ThrowIfGreaterThan(currentSwapTemporaryMenus, SwapTemporaryMenus);

        return new MenuBudgetSnapshot(MenuBudget.PlatformChannelLimit, ChannelBudget,
            PerChurchLimit, SystemReservedMenus, activeTenantMenus, currentSwapTemporaryMenus,
            requestedMenus, currentChurchMenus);
    }
}
