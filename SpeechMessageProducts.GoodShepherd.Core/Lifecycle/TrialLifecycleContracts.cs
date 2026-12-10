/*
 * 檔案整體說明
 *
 * 目的與定位：定義 G4-2 試用、原單維護及保留期恢復的權威資料契約，和 G1 啟用與 Web 排程隔開。
 *
 * 主要功能與流程：先以固定組織、教會及唯一原試用事件取得完整快照，資料層原子保留 P/C 擇一的
 * 送出權。銀行只接受該權威占用的原商戶單，未知僅可查原單；權威核對原 claim 後保存判定、診斷及後續意圖。
 *
 * 使用邊界與維護：結構只保留伺服器已驗證的範圍、正式識別及非秘密證據；不保存原 HTTP、憑證、Session
 * 或資料庫租約。實作擁有短命資源，逾時與未知必須以原鍵查詢，且不得把安全錯誤資料在重播時重新派送。
 */
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.Lifecycle;

/// <summary>由 GoodShepherd2 外圍接入的固定組織與教會範圍，資料層再驗對組織、產品及租戶，不當作獨立授權。</summary>
public readonly record struct LifecycleScope(Guid OrganizationId, Guid TenantId)
{
    /// <summary>拒絕未驗證、空值或錯誤路由識別；真實權限與產品歸屬須由資料層決定。</summary>
    public bool IsValid => OrganizationId != Guid.Empty && TenantId != Guid.Empty;

    /// <summary>一般診斷不展開可關聯不同教會的值。</summary>
    public override string ToString() => nameof(LifecycleScope);
}

/// <summary>完整的試用與停止／恢復狀態，實際 Dataverse 值由權威轉接映射。</summary>
public enum TrialLifecycleState
{
    /// <summary>有效試用，尚未選擇原單維護命令。</summary>
    Trial,
    /// <summary>有唯一原單維護占用，可能已送出，不能另發命令。</summary>
    MaintenancePending,
    /// <summary>以已驗原單請款或後續權威結算恢復，保留原名額且可用。</summary>
    Active,
    /// <summary>停止或暫停後仍保留原名額的限期狀態。</summary>
    Retained,
    /// <summary>收到明確已驗請款拒絕，由權威後續欠費流程處理。</summary>
    Delinquent,
    /// <summary>保留期已到且權威清理意圖啟動，不能以恢復搶回半清理資料。</summary>
    CleanupPending,
    /// <summary>已完整清理且核對名額釋放，舊事件不可再操作。</summary>
    Closed
}

/// <summary>只允許原商戶單的請款或取消兩種固定命令，對應永豐 OrderMaintain 的 P 及 C。</summary>
public enum TrialMaintenanceAction
{
    /// <summary>期限到且仍適用時立即請款。</summary>
    Capture = 1,
    /// <summary>具即時授權的同工明確停止試用時取消原單。</summary>
    Cancel = 2
}

/// <summary>跨層有限結果，不暴露訂單、名額或可關聯其他人的資料。</summary>
public enum TrialLifecycleOutcome
{
    /// <summary>空值、未識別工作或輸入格式錯誤。</summary>
    Invalid,
    /// <summary>找不到要求範圍的當前權威資料。</summary>
    NotFound,
    /// <summary>該階段未到期限或已超過允許動作區間。</summary>
    NotDue,
    /// <summary>目前耐久操作尚在進行，根據相同意圖重查。</summary>
    Processing,
    /// <summary>金流不可確認，僅原商戶單查詢與待查異常。</summary>
    Unknown,
    /// <summary>明確已驗的供應商拒絕，沒有把未知轉為拒絕。</summary>
    Rejected,
    /// <summary>已驗的權威狀態已成功原子變更。</summary>
    Applied,
    /// <summary>相同操作先前已完成，沒有重放任何寫入效果。</summary>
    AlreadyApplied,
    /// <summary>當前已驗身分或恢復條件不允許操作。</summary>
    Forbidden,
    /// <summary>另一個命令、世代或資料版本已取得所有權。</summary>
    Conflict
}

/// <summary>權威從原試用、原商戶單及目前名額歸屬一次讀出的不可變快照。</summary>
public sealed record TrialLifecycleSnapshot(LifecycleScope Scope, Guid TrialId, Guid SlotId, Guid ChannelId,
    string OriginalOrderNumber, decimal Amount, string Currency, DateTimeOffset TrialEndsAtUtc,
    DateTimeOffset? RetainUntilUtc, string Version, TrialLifecycleState State)
{
    /// <summary>伺服器建立試用時配置的正整數世代；未初始化的既有試用列必須維持 fail closed。</summary>
    public long Generation { get; init; }

    /// <summary>啟用時固定的權威商戶設定識別，原單送出及查詢必須沿用，不可依目前帳號猜測。</summary>
    public Guid PaymentProfileId { get; init; }

    /// <summary>不可把商戶編號及教會識別藉由日誌自動輸出。</summary>
    public override string ToString() => nameof(TrialLifecycleSnapshot);
}

/// <summary>原單維護的持久化身分，包含第一次取權時的完整權威範圍，每次重查或提交沿用同一值。</summary>
public sealed record TrialMaintenanceClaim(TrialLifecycleSnapshot Trial, Guid ClaimId, TrialMaintenanceAction Action)
{
    /// <summary>伺服器建立且重試固定沿用的原操作識別，不可由工作本文或瀏覽器提供。</summary>
    public Guid OperationId { get; init; }

    /// <summary>本次原子取權的試用世代，必須與快照一致且大於零。</summary>
    public long Generation { get; init; }

    /// <summary>由權威 CAS 單調遞增配置的 fencing token，接手後舊 worker 不可再呼叫銀行。</summary>
    public long Fence { get; init; }

    /// <summary>短效 UTC 租約期限；過期後必須重新由權威接手並取得更大的 Fence。</summary>
    public DateTimeOffset LeaseExpiresAtUtc { get; init; }
}

/// <summary>同一次原子取權的結果，只有首次成功保留的持有者可取得一次網路送出許可。</summary>
public sealed record TrialClaimResult(TrialLifecycleOutcome Outcome, TrialMaintenanceClaim? Claim = null, bool MaySubmit = false);

/// <summary>銀行明確回讀的原單狀態候選。已驗證商戶的終態仍需比對命令、金額及幣別。</summary>
public enum TrialBankState
{
    /// <summary>無法確認或仍在處理。</summary>
    Unknown,
    /// <summary>銀行已請款。</summary>
    Captured,
    /// <summary>銀行已取消。</summary>
    Cancelled,
    /// <summary>銀行明確拒絕，仍需有已知代碼與驗證關聯。</summary>
    ExplicitlyRejected
}

/// <summary>供應商轉接已去除憑證及敏感資料的原單證據。查詢也要能證明與鎖定命令對應的終態。</summary>
public sealed record TrialBankEvidence(bool Authenticated, string? OrderNumber, TrialMaintenanceAction? Action, decimal? Amount,
    string? Currency, TrialBankState State, bool KnownRejection = false, string? ProviderStatus = null,
    string? ProviderCode = null, string? ProviderMessage = null)
{
    /// <summary>由供應商轉接根據已驗的商戶關聯確定；缺少此值不能證明回應屬於原付款設定。</summary>
    public Guid PaymentProfileId { get; init; }

    /// <summary>只對受控權威異常列交付資料，避免一般診斷自動展開銀行原文。</summary>
    public override string ToString() => nameof(TrialBankEvidence);
}

/// <summary>權威異常列的固定範疇，持久化索引使用完整教會與同試用或 claim。</summary>
public enum LifecycleAnomalyKind
{
    /// <summary>原單的付款結果不可確認，需要受控查詢。</summary>
    MaintenanceUnknown,
    /// <summary>某一已核實資源的清理或釋放未完成，需要原鍵恢復。</summary>
    CleanupFailed,
    /// <summary>無間隙換版無法繼續，保留可用宮格並記錄進度。</summary>
    MenuSwapFailed
}

/// <summary>受控異常的不可變識別，不含銀行秘密、原始例外訊息或外部使用者 ID。</summary>
public sealed record LifecycleAnomaly(LifecycleScope Scope, Guid TrialId, LifecycleAnomalyKind Kind, Guid? ResourceId = null);

/// <summary>G4-2 只處理原啟用商戶單的兩個固定維護能力，逾時與認證不明時不建立任何新單。</summary>
public interface ITrialMaintenanceGateway
{
    /// <summary>以權威發出的唯一首次送出許可執行 P 或 C；不得在此方法內重送含金流效果的請求。</summary>
    Task<TrialBankEvidence?> SubmitAsync(TrialMaintenanceClaim claim, CancellationToken cancellationToken);

    /// <summary>以完全相同的原商戶單及固定商戶設定查詢，已驗證的幣別與狀態才可回報終態。</summary>
    Task<TrialBankEvidence?> QueryAsync(TrialMaintenanceClaim claim, CancellationToken cancellationToken);
}

/// <summary>原單維護的跨程序權威責任：唯一索引、同一操作資料列 CAS、異常及後續工作均由此處原子管理。</summary>
public interface ITrialMaintenanceStore
{
    /// <summary>
    /// 驗證固定產品部署、教會、期限或當前主體授權及原名額／商戶單關聯。P 僅於已到期時，C 僅由已驗同工。
    /// 兩種命令對同一次試用與原單共用唯一占用。首次提交前先持久化保留及可重試的原單查詢工作；
    /// 已有同命令占用只可回原 claim 且 MaySubmit=false，另一命令一律封閉返回。
    /// </summary>
    Task<TrialClaimResult> ClaimAsync(LifecycleScope scope, TrialMaintenanceAction action, Guid? actorId,
        DateTimeOffset nowUtc, CancellationToken cancellationToken);

    /// <summary>以已驗部署、同教會及原試用世代查尚未結束的原佔用，任何情況都不允許新的送出。</summary>
    Task<TrialMaintenanceClaim?> ReadPendingClaimAsync(LifecycleScope scope, Guid trialId, CancellationToken cancellationToken);

    /// <summary>
    /// 比對原 claim、精確教會、試用世代、名額、Channel、商戶單與命令。未知與不成功保存去敏原文，
    /// 未知加異常並沿原單查詢，保存後回 Unknown，若已有較新終態則回相應終態；P 明確拒絕轉欠費，
    /// C 拒絕保存原狀證據且封存此原單維護意圖交維運處置，重播不得對已明確拒絕回報成功；
    /// P 成功以同一交易保存 Active 與啟動 REGULAR／宮格換版意圖；C 成功保存同一名額及期限並排精確清理。
    /// 晚到的未知不得覆蓋終態，也不得在另一個世代發布後續工作。
    /// </summary>
    Task<TrialLifecycleOutcome> RecordAsync(TrialMaintenanceClaim claim, TrialLifecycleOutcome outcome, TrialBankEvidence? evidence,
        DateTimeOffset? retainUntilUtc, CancellationToken cancellationToken);
}

/// <summary>同名額恢復由權威資料層在租戶資料與名額所有權的同一邊界處理。</summary>
public interface IRetentionStore
{
    /// <summary>重驗該同工目前屬於教會才讀保留快照，不能使用 body、瀏覽器狀態或別教會的名額。</summary>
    Task<TrialLifecycleSnapshot?> ReadAsync(LifecycleScope scope, Guid actorId, CancellationToken cancellationToken);

    /// <summary>
    /// 同交易比對原教會、原試用世代、Channel、原名額、保留期及狀態版本。須重驗呼叫同工有效權限及
    /// 權威入帳／核定恢復條件；不能建立或分配新名額。只在同案恢復時提交排程取消／恢復意圖。
    /// </summary>
    Task<TrialLifecycleOutcome> TryRestoreAsync(TrialLifecycleSnapshot expected, Guid actorId,
        DateTimeOffset nowUtc, CancellationToken cancellationToken);
}
