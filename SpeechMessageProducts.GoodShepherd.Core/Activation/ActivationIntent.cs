/*
 * 檔案整體說明
 * 目的與定位：描述 G1-3 一間教會的付款意圖、唯一訂單及供應商證據，供啟用流程與儲存、金流轉接共同使用。
 * 主要功能與流程：每一意圖以固定部署下的教會及啟用用途取得，首次付款方式隨訂單保留。寫入依正式主鍵及資料列版本核對。付款確認後以相同意圖主鍵作 F3 名額申請的事件識別。
 * 使用邊界與維護：組合端必須先重驗登入者及教會，再提供正式教會與伺服器定價。原始 HTTP 本文、卡片與憑證不得進入資料層。銀行付款頁只留於建立請求及當次回應，禁止保存或記錄。
 * 資源與驗證：介面及快照沒有可變共用資源。資料層與付款轉接確定清理各自資源，並在不確定時保留相同訂單以便查詢。合成測試驗證 CAS、跨教會隔離及未知付款。
 */
using System;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.Activation;

/// <summary>啟用意圖建立時由伺服器保存的兩種付款方式，查詢原單時不得重新選擇。</summary>
public enum ActivationPaymentMethod
{
    /// <summary>依權威方案直接付款。</summary>
    DirectPayment = 1,
    /// <summary>為試用流程進行核定的綁卡作業。</summary>
    TrialCardBinding = 2
}

/// <summary>付款意圖的有限業務狀態，只有權威供應商證據才能確認終態。</summary>
public enum ActivationPaymentStatus
{
    /// <summary>意圖已保存，尚未提交付款。</summary>
    Pending,
    /// <summary>可能已提交，下一個動作只能用原號查詢。</summary>
    Unknown,
    /// <summary>已確認付款或核定的試用授權成功。</summary>
    Succeeded,
    /// <summary>供應商以已確認關聯的明確拒絕代碼回覆。</summary>
    Failed,
    /// <summary>供應商已明確確認取消，無法以未驗的瀏覽器返回值判定。</summary>
    Cancelled
}

/// <summary>已發布的試用提交階段。每個銀行建立操作必須先以資料列版本取得該階段的唯一提交權。</summary>
public enum TrialSubmissionStage
{
    /// <summary>新試用意圖尚未對銀行送出操作。</summary>
    NotSubmitted = 100000000,
    /// <summary>已保留綁卡提交，結果未知時只能查原綁卡。</summary>
    BindingReserved = 100000001,
    /// <summary>已用銀行簽章與原 BindNo 確認綁卡。</summary>
    BindingConfirmed = 100000002,
    /// <summary>已保留原訂單提交，結果未知時只能查原商戶訂單。</summary>
    OrderReserved = 100000003
}

/// <summary>資料庫保存的獨立意圖，訂單號在所有已確認及未確認的重試中維持一致。</summary>
/// <param name="Id">付款意圖資料列的正式主鍵，亦為成功啟用的伺服器事件識別。</param>
/// <param name="TenantId">已驗證的教會 account。</param>
/// <param name="OrderNumber">服務端產生的商戶訂單編號。</param>
/// <param name="Amount">服務端核定金額。</param>
/// <param name="Currency">固定 ISO 幣別。</param>
/// <param name="Status">權威資料目前的付款進度。</param>
/// <param name="Version">供 CAS 使用的資料列版本。</param>
/// <param name="Method">首次建立時保存的正式付款方式，不從回呼或新請求覆寫。</param>
public sealed record ActivationIntent(Guid Id, Guid TenantId, string OrderNumber, decimal Amount, string Currency,
    ActivationPaymentStatus Status, string Version, ActivationPaymentMethod Method)
{
    /// <summary>明確保存的試用提交階段。歷史空值缺少階段證據，直接付款則不使用階段。</summary>
    public TrialSubmissionStage? TrialStage { get; init; }
}

/// <summary>付款轉接驗證供應商回應後交付的資料。付款頁只供首次建立的請求使用，其餘欄位須為非機密資料。</summary>
/// <param name="Authenticated">供應商驗證成功，且已核對固定商店。</param>
/// <param name="OrderNumber">供應商回傳的正式商戶訂單編號。</param>
/// <param name="Amount">供應商回報的金額。</param>
/// <param name="Currency">供應商回報的幣別。</param>
/// <param name="Status">由轉接解析的有限候選狀態。</param>
/// <param name="KnownRejection">供應商狀態明確失敗且代碼在該供應商規格清單內。</param>
/// <param name="ProviderStatus">非機密供應商狀態原值。</param>
/// <param name="ProviderCode">非機密供應商代碼原值。</param>
/// <param name="ProviderMessage">經轉接確認可保留的非機密原文。</param>
public sealed record ActivationPaymentEvidence(bool Authenticated, string? OrderNumber, decimal? Amount,
    string? Currency, ActivationPaymentStatus Status, bool KnownRejection, string? ProviderStatus = null,
    string? ProviderCode = null, string? ProviderMessage = null)
{
    /// <summary>已核驗建立回應的銀行付款頁，只供當次回應使用。寫入前必須移除，查單不提供此值。</summary>
    [JsonIgnore]
    public Uri? CheckoutUrl { get; init; }

    /// <summary>只由啟用服務在原單查詢結束後設定，讓資料層紀錄查詢嘗試。建立回覆與回呼不設定。</summary>
    [JsonIgnore]
    public bool IsOriginalOrderQuery { get; init; }

    /// <summary>一般診斷不可自動展開銀行欄位或識別。</summary>
    public override string ToString() => nameof(ActivationPaymentEvidence);
}

/// <summary>單次啟用付款決定。內部成功意圖與短效付款頁由應用層按授權個別處理。</summary>
/// <param name="Status">正式付款狀態，付款頁存在時仍未確認入帳。</param>
/// <param name="Confirmed">由權威儲存確認的成功意圖，只可在服務端使用。</param>
/// <param name="CheckoutUrl">僅在首次建立且驗證相符時交付的付款頁，不能重播或保存。</param>
public readonly record struct ActivationPaymentResolution(ActivationPaymentStatus Status,
    [property: JsonIgnore] ActivationIntent? Confirmed = null, [property: JsonIgnore] Uri? CheckoutUrl = null)
{
    /// <summary>診斷只可記錄有限付款狀態。</summary>
    public override string ToString() => Status.ToString();
}

/// <summary>固定部署的啟用付款原子儲存。</summary>
public interface IActivationIntentStore
{
    /// <summary>依已驗證教會與啟用用途唯讀取得既有意圖。不建單，查無回 null；有多筆時須拒絕。</summary>
    Task<ActivationIntent?> FindByTenantAsync(Guid tenantId, CancellationToken ct);

    /// <summary>以教會和啟用用途唯一鍵讀取或建立，只有首次建立可保存付款方式。既有意圖一律回傳原方式與訂單。</summary>
    Task<ActivationIntent> GetOrCreateAsync(Guid tenantId, decimal amount, string currency, ActivationPaymentMethod method,
        CancellationToken ct);

    /// <summary>以固定產品與已驗商戶訂單唯一鍵只讀既有意圖。查無回 null，歧義須拒絕，絕不建立意圖。</summary>
    Task<ActivationIntent?> FindByOrderAsync(string orderNumber, CancellationToken ct);

    /// <summary>以意圖主鍵、教會、訂單與版本做條件寫入。既有終態不得由較晚或較弱的證據倒退。</summary>
    Task<ActivationIntent?> TryRecordAsync(ActivationIntent expected, ActivationPaymentStatus status,
        ActivationPaymentEvidence? evidence, CancellationToken ct);
}

/// <summary>固定測試金流轉接的啟用動作契約，同一生命週期使用相同商戶訂單。</summary>
public interface IActivationPaymentGateway
{
    /// <summary>只接受已獨占保留的付款提交，已知傳輸及解析不確定應傳回未知或保留原例外。</summary>
    Task<ActivationPaymentEvidence> CreateAsync(ActivationIntent intent, CancellationToken ct);

    /// <summary>只查同一付款意圖的原始訂單，結果不足維持未知。</summary>
    Task<ActivationPaymentEvidence> QueryAsync(ActivationIntent intent, CancellationToken ct);
}
