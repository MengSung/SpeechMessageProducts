/*
 * 檔案整體說明
 * 目的與定位：執行 G1-3 已核定的生命週期轉換表，作為啟用流程與固定組織狀態儲存的邊界。
 * 主要功能與流程：檢查教會與事件識別，以及待啟用／待配發進入試用或正式的合法方向。這兩種啟用結果必須附有 F3 名額主鍵，才能由儲存原子核對名額歸屬及記錄。
 * 使用邊界與維護：呼叫端負責確認付款與配發證據，服務無法由狀態命令推知銀行結果。每筆候選只存在單一操作，資料層核對固定產品與教會。
 * 資源與驗證：不保存可變候選、快取、連線或背景工作。資料層擁有寫入及清理，服務傳遞原取消和故障。專項測試驗證禁止轉換及重播識別。
 */
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.Activation;

/// <summary>只有啟用流程允許的方向可以進入資料層，來源事件隨轉換原子記錄。</summary>
public sealed class TenantLifecycleService : ITenantLifecycleService
{
    private readonly ITenantLifecycleStore store;

    /// <summary>使用固定部署擁有的原子儲存，不接管其資源。</summary>
    public TenantLifecycleService(ITenantLifecycleStore store) =>
        this.store = store ?? throw new ArgumentNullException(nameof(store));

    /// <summary>拒絕空識別、越級狀態或缺少配發名額的啟用。資料層再核對權威狀態、名額歸屬及來源事件。</summary>
    public Task<TenantLifecycleResult> TransitionAsync(TenantLifecycleChange change, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (change is null || change.TenantId == Guid.Empty || change.EventId == Guid.Empty || change.ExpectedSlotId == Guid.Empty)
            return Task.FromResult(TenantLifecycleResult.Rejected);

        bool allowed = (change.Expected, change.Target) switch
        {
            (TenantLifecycleStatus.PendingActivation, TenantLifecycleStatus.PendingSlot) => true,
            (TenantLifecycleStatus.PendingActivation or TenantLifecycleStatus.PendingSlot,
                TenantLifecycleStatus.Trial or TenantLifecycleStatus.Active) => change.ExpectedSlotId.HasValue,
            _ => false
        };
        return allowed
            ? store.CompareAndRecordAsync(change, cancellationToken)
            : Task.FromResult(TenantLifecycleResult.Rejected);
    }
}
