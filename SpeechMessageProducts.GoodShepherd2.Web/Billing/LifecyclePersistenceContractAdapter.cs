/*
 * 檔案整體說明
 * 目的與定位：G4-2 暫時性 Web adapter，在正式權威 schema、同交易條件及跨程序冪等讀回尚未齊備時實作四個 Core port。
 * 主要流程：所有原單維護、保留恢復、逐項清理及宮格換版呼叫先檢查當次取消權杖，再以固定契約例外拒絕。
 * 使用邊界與不變條件：本類別不接受組織、租戶、SDK、付款、HTTP 或 LINE client，也不依輸入推導任何權限或資料結果；
 * 讀取不可把未知契約回成查無，寫入不可回傳終態、Processing、AlreadyApplied 或成功。
 * 失敗處理與驗證：錯誤訊息固定且不含業務識別，呼叫端取消原樣傳遞。專屬測試逐一覆蓋四個介面的全部方法，
 * 並檢查無 constructor dependency 與 instance state。CR 與讀回補齊後須以真正的交易 adapter 取代本暫時實作。
 * 資源生命週期：純無狀態拒絕器，沒有連線、lease、快取、計時器、背景工作、外部請求或待釋放資源。
 */
using System;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessageProducts.GoodShepherd.Core.Lifecycle;

namespace SpeechMessageProducts.GoodShepherd2.Web.Billing;

/// <summary>指出 G4-2 持久化／原子交易契約尚無已發布讀回，因此本次權威操作被封閉拒絕。</summary>
internal sealed class LifecyclePersistenceContractException : InvalidOperationException
{
    /// <summary>供呼叫端安全顯示或分類的固定訊息，不展開教會、案件、訂單或資料欄位。</summary>
    internal const string SafeMessage = "G4-2 權威資料契約尚未完成發布讀回；操作已拒絕。";

    /// <summary>建立不含外部資料或變動識別的固定契約錯誤。</summary>
    internal LifecyclePersistenceContractException() : base(SafeMessage)
    {
    }
}

/// <summary>
/// 在 G4-2 持久化能力未讀回期間封閉所有四個 Core 權威介面。
/// 此類別刻意不接收 D365、付款或 LINE 依賴，避免把不存在的原子能力偽裝為查無或成功。
/// </summary>
internal sealed class LifecyclePersistenceContractAdapter : ITrialMaintenanceStore, IRetentionStore,
    ITenantCleanupAuthority, ITrialMenuSwapAuthority
{
    /// <summary>原單 P／C claim 缺少可證明的共同唯一占用時拒絕操作。</summary>
    public Task<TrialClaimResult> ClaimAsync(LifecycleScope scope, TrialMaintenanceAction action, Guid? actorId,
        DateTimeOffset nowUtc, CancellationToken cancellationToken) =>
        Reject<TrialClaimResult>(cancellationToken);

    /// <summary>缺少已發布的原 claim 欄位時拒絕讀取，避免把未實作能力誤報為沒有 pending claim。</summary>
    public Task<TrialMaintenanceClaim?> ReadPendingClaimAsync(LifecycleScope scope, Guid trialId,
        CancellationToken cancellationToken) => Reject<TrialMaintenanceClaim?>(cancellationToken);

    /// <summary>缺少原單維護與生命週期同交易欄位時拒絕記錄銀行結果或排定後續工作。</summary>
    public Task<TrialLifecycleOutcome> RecordAsync(TrialMaintenanceClaim claim, TrialLifecycleOutcome outcome,
        TrialBankEvidence? evidence, DateTimeOffset? retainUntilUtc, CancellationToken cancellationToken) =>
        Reject<TrialLifecycleOutcome>(cancellationToken);

    /// <summary>缺少保留期與原案世代正式映射時拒絕讀取，不回傳 null 冒充沒有可恢復案件。</summary>
    public Task<TrialLifecycleSnapshot?> ReadAsync(LifecycleScope scope, Guid actorId,
        CancellationToken cancellationToken) => Reject<TrialLifecycleSnapshot?>(cancellationToken);

    /// <summary>沒有原名額、期限、版本及授權的原子 CAS 契約時拒絕恢復或改動排程。</summary>
    public Task<TrialLifecycleOutcome> TryRestoreAsync(TrialLifecycleSnapshot expected, Guid actorId,
        DateTimeOffset nowUtc, CancellationToken cancellationToken) => Reject<TrialLifecycleOutcome>(cancellationToken);

    /// <summary>缺少耐久清理 claim 與資源清冊前不得宣稱無待清理工作或釋放名額。</summary>
    public Task<TenantCleanupClaimResult> ClaimCleanupAsync(LifecycleScope scope, Guid expectedTrialId,
        DateTimeOffset nowUtc, CancellationToken cancellationToken) => Reject<TenantCleanupClaimResult>(cancellationToken);

    /// <summary>缺少逐資源 ownership 與進度 fence 時拒絕任何 D365、F4 或 LINE 清理動作。</summary>
    public Task<TrialLifecycleOutcome> ProcessResourceAsync(TenantCleanupPlan plan, CleanupResource resource,
        CancellationToken cancellationToken) => Reject<TrialLifecycleOutcome>(cancellationToken);

    /// <summary>缺少原清理 claim 與異常 outbox 的持久化契約時拒絕寫入異常或變更狀態。</summary>
    public Task RecordCleanupFailureAsync(TenantCleanupPlan plan, LifecycleAnomaly anomaly,
        CancellationToken cancellationToken) => Reject(cancellationToken);

    /// <summary>缺少持久換版意圖及同世代 fence 時拒絕宣告可取得目的地。</summary>
    public Task<TrialMenuSwapClaim> PrepareDestinationAsync(LifecycleScope scope, Guid trialId,
        CancellationToken cancellationToken) => Reject<TrialMenuSwapClaim>(cancellationToken);

    /// <summary>缺少可續作換版 saga 欄位及 LINE 權限讀回時拒絕連結或驗證目的宮格。</summary>
    public Task<TrialLifecycleOutcome> LinkAndVerifyAsync(TrialMenuSwapPlan plan,
        CancellationToken cancellationToken) => Reject<TrialLifecycleOutcome>(cancellationToken);

    /// <summary>缺少同一換版 fence 及逐 alias 讀回時拒絕退役原宮格。</summary>
    public Task<TrialLifecycleOutcome> RetireOriginalAsync(TrialMenuSwapPlan plan,
        CancellationToken cancellationToken) => Reject<TrialLifecycleOutcome>(cancellationToken);

    /// <summary>缺少原換版意圖及異常 outbox 契約時拒絕寫入失敗狀態。</summary>
    public Task RecordSwapFailureAsync(TrialMenuSwapPlan plan, LifecycleAnomaly anomaly,
        CancellationToken cancellationToken) => Reject(cancellationToken);

    /// <summary>在建立契約例外前傳遞呼叫端取消，不建立任何外部工作或資源。</summary>
    private static Task<T> Reject<T>(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromException<T>(new LifecyclePersistenceContractException());
    }

    /// <summary>Task 型寫入入口使用與泛型入口相同的固定錯誤與取消順序。</summary>
    private static Task Reject(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromException(new LifecyclePersistenceContractException());
    }
}
