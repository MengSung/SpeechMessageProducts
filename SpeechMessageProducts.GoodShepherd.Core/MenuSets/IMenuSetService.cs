/*
檔案整體說明

目的與定位：定義好牧人 2.0 租戶宮格的跨線 Core 契約，供開通、教會設定、角色同步及
註冊流程要求建立、換版、切換個人宮格或清理。介面是產品領域邊界，不是 LINE API 或
F4 排程器的轉接型別。

主要功能與流程：每個方法接收已建立的不可變請求和呼叫端取消權杖，回傳伺服器產生的
作業 GUID；實際實作須由 F4 依 Channel 排隊，並依計畫規則完成穩定 ID、預算、發布前驗證、
換版順序及 D365 狀態記錄。Core 契約不暴露 HTTP、LINE userId、token、影像、D365 Entity
或 F4 JobKey，讓 G1-4 可首日先合併並由其他線對假實作開發。

使用邊界與維護：呼叫端必須先從 F6 核身與權威資料推導並驗證 Channel、教會、Contact、角色
和訂閱狀態；
請求欄位的存在不構成授權。實作及 Host 各自擁有自己的短生命期資源；呼叫必須觀察完成、
遵守 caller cancellation，並在 Host 停止時由唯一背景工作 owner drain 後 Dispose。介面本身
不保存跨請求狀態、快取、連線、計時器、取消註冊或背景工作。
*/
#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.MenuSets;

/// <summary>提供有界且可冪等的租戶宮格操作；Channel、教會與會友授權仍由伺服器呼叫端負責。</summary>
public interface IMenuSetService
{
    /// <summary>為單一教會建立目前設定的完整宮格候選，通過預算與穩定識別檢查後排入 F4。</summary>
    /// <param name="request">由伺服器核實 Channel／教會範圍並產生冪等鍵的請求。</param>
    /// <param name="cancellationToken">呼叫端取消訊號；實作不得遺留未觀察的傳輸或工作。</param>
    /// <returns>同一 Channel、教會與冪等鍵重試時相同的伺服器作業 GUID。</returns>
    Task<Guid> BuildForChurchAsync(MenuSetOperationRequest request, CancellationToken cancellationToken);

    /// <summary>建立新版並依核定順序更新 alias／使用者連結；失敗時保留原可用宮格。</summary>
    /// <param name="request">由伺服器核實 Channel／教會範圍並產生冪等鍵的請求。</param>
    /// <param name="cancellationToken">呼叫端取消訊號；已開始的單一傳輸必須排空。</param>
    /// <returns>同一 Channel、教會與冪等鍵重試時相同的伺服器作業 GUID。</returns>
    Task<Guid> SwapForChurchAsync(MenuSetOperationRequest request, CancellationToken cancellationToken);

    /// <summary>依伺服器已確認的 Contact 與角色切換單一會友宮格，不接受用戶端角色作授權。</summary>
    /// <param name="request">Channel、教會、正式 Contact、固定角色代碼及伺服器冪等鍵。</param>
    /// <param name="cancellationToken">呼叫端取消訊號；不得留下背景中的舊角色操作。</param>
    /// <returns>同一 Channel、教會與冪等鍵重試時相同的伺服器作業 GUID。</returns>
    Task<Guid> SwitchMemberMenuAsync(MenuSetMemberSwitchRequest request, CancellationToken cancellationToken);

    /// <summary>依 Channel 與教會範圍解除連結並清除該教會自有的宮格與 alias，不得觸及其他租戶。</summary>
    /// <param name="request">由伺服器核實 Channel／教會範圍並產生冪等鍵的請求。</param>
    /// <param name="cancellationToken">呼叫端取消訊號；停止時需排空本操作已開始的 I/O。</param>
    /// <returns>同一 Channel、教會與冪等鍵重試時相同的伺服器作業 GUID。</returns>
    Task<Guid> CleanupChurchAsync(MenuSetOperationRequest request, CancellationToken cancellationToken);
}
