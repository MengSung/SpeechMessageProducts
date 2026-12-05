/*
 * 檔案整體說明
 * 目的與定位：定義 G1-3 教會啟用與名額配發的生命週期轉換契約，以及原子保存轉換與來源事件的資料邊界。
 * 主要功能與流程：呼叫端從伺服器驗證付款及教會歸屬後提交正式教會、來源事件和預期狀態。依 F3 名額啟用時一併提交正式名額主鍵。資料層在固定組織及產品下原子核對當前名額歸屬、記錄事件並更新狀態。
 * 使用邊界與維護：教會及來源事件不得從表單或回呼文字直接信任。資料層負責教會隔離、唯一鍵與 CAS，遇同一事件但內容不同回衝突。
 * 資源與失敗：介面及純值無共享可變狀態。實作必須 await 完成，取消不得隱藏已提交事實，已借用資源交同一次操作釋放。測試以合成資料層驗證傳遞與拒絕，不代表實機原子性。
 */
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.Activation;

/// <summary>G1-3 允許進入的教會生命週期狀態，資料層負責對應已核定選項。</summary>
public enum TenantLifecycleStatus
{
    /// <summary>已核准且等待付款或試用綁卡。</summary>
    PendingActivation,
    /// <summary>已確認成功且正在等待名額。</summary>
    PendingSlot,
    /// <summary>教會已取得試用資格與名額。</summary>
    Trial,
    /// <summary>教會已完成正式付款並取得名額。</summary>
    Active
}

/// <summary>在固定部署內操作一間教會的不可變轉換，所有識別均須由伺服器驗證。</summary>
/// <param name="TenantId">教會 account 的正式 ID。</param>
/// <param name="EventId">同一成功付款或配發事件重播沿用的正式 ID。</param>
/// <param name="Expected">寫入時須核對的權威狀態。</param>
/// <param name="Target">本次已核准的目標狀態。</param>
/// <param name="ExpectedSlotId">進入試用或正式啟用必須提供 F3 名額主鍵，資料層核對當下仍由該教會持有。轉為待配發時可留空。</param>
public sealed record TenantLifecycleChange(Guid TenantId, Guid EventId, TenantLifecycleStatus Expected,
    TenantLifecycleStatus Target, Guid? ExpectedSlotId = null);

/// <summary>生命週期轉換的有限結果，不攜帶任何教會資料。</summary>
public enum TenantLifecycleResult
{
    /// <summary>資料層已原子保存轉換與事件。</summary>
    Applied,
    /// <summary>同一教會及來源事件已保存完全相符的轉換。</summary>
    AlreadyApplied,
    /// <summary>輸入或狀態轉換無效，沒有存取資料層。</summary>
    Rejected,
    /// <summary>找不到該範圍教會或權威狀態或事件已與候選不符。</summary>
    Conflict
}

/// <summary>提供固定部署的教會生命週期轉換入口，不接收外部付款資料或憑證。</summary>
public interface ITenantLifecycleService
{
    /// <summary>核對啟用階段允許的狀態轉換，等待單次原子寫入後回傳結果。</summary>
    Task<TenantLifecycleResult> TransitionAsync(TenantLifecycleChange change, CancellationToken cancellationToken);
}

/// <summary>固定組織及產品的生命週期資料合約。實作只接受由伺服器核定的候選。</summary>
public interface ITenantLifecycleStore
{
    /// <summary>
    /// 原子驗證教會及目前狀態，以教會與來源事件記錄並轉換。指定名額時，必須驗證該教會仍持有名額，包含回報既有結果時。
    /// 同一事件與完全相符的命令可回報已處理，狀態或名額不符不寫入。取消不可隱藏已提交的事實。
    /// </summary>
    Task<TenantLifecycleResult> CompareAndRecordAsync(TenantLifecycleChange change, CancellationToken cancellationToken);
}
