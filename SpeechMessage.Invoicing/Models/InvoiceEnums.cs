/*
檔案整體說明
目的與定位：電子發票核心的穩定列舉值，供 SQL 資料列、狀態機、通道與主機共用。
主要功能與流程：工作類型描述平台操作的意圖，結果代表通道證據分類，發票狀態區分已開立、已存證與待修正。賣方模式及環境由已解析設定提供。
使用邊界與維護：這些值對應 001 SQL 的範圍約束。新增值須同步升級儲存契約與映射測試，避免舊列被誤判。列舉本身只保存純量，沒有資源、會話或驗證副作用；此層不從列舉值取得傳輸權限。
*/
namespace SpeechMessage.Invoicing.Models;

/// <summary>持久化的發票狀態，操作只能依狀態機或權威回執向既定後繼遷移。</summary>
public enum InvoiceState
{
    /// <summary>意圖已建立，仍需驗證或補資料。</summary>
    Draft = 0,
    /// <summary>資料已驗證，對應操作可從佇列領取。</summary>
    Ready = 1,
    /// <summary>已領取並記錄送件意圖，異常中止後須先查詢。</summary>
    Sending = 2,
    /// <summary>有可靠的開立證據，存證仍需確認。</summary>
    Issued = 3,
    /// <summary>平台已確認存證結果。</summary>
    Deposited = 4,
    /// <summary>結果不確定，需對原訂單做權威查詢或交人工。</summary>
    Unknown = 5,
    /// <summary>收到已驗證且關聯相符的已知明確拒絕。</summary>
    NeedsFix = 6,
    /// <summary>無法在自動流程上限內解決，留待人工核對。</summary>
    ManualReview = 7,
    /// <summary>作廢意圖已提交，等待權威結果。</summary>
    Voiding = 8,
    /// <summary>同一張發票的作廢已確認。</summary>
    Voided = 9,
    /// <summary>依賣方模式不建立發票，僅作服務回傳狀態。</summary>
    NotApplicable = 10
}

/// <summary>持久化的發票操作種類，供單獨建立穩定操作鍵及回執關聯。</summary>
public enum OperationKind
{
    /// <summary>首次開立發票。</summary>
    Issue = 0,
    /// <summary>作廢既有發票。</summary>
    Void = 1,
    /// <summary>同號同日期註銷重開。</summary>
    CancelReissue = 2,
    /// <summary>依買方同意建立折讓。</summary>
    Allowance = 3,
    /// <summary>作廢既有折讓。</summary>
    VoidAllowance = 4
}

/// <summary>通道證據的候選分類。拒絕與接受還須在核心核對驗證及訂單關聯。</summary>
public enum OutcomeKind
{
    /// <summary>通道明確回覆操作已成立。</summary>
    Accepted = 0,
    /// <summary>通道已受理，需等待配號或更終局的證據。</summary>
    Pending = 1,
    /// <summary>通道確認拒絕，核心須核對已知代碼。</summary>
    Rejected = 2,
    /// <summary>缺少可靠證據或無法判定，核心保留原操作鍵。</summary>
    Unknown = 3
}

/// <summary>依已驗證的賣方設定決定本系統對開立意圖的責任。</summary>
public enum IssueMode
{
    /// <summary>由本系統建立意圖，平台賣方達傳輸條件才能送出。</summary>
    Managed = 0,
    /// <summary>付款商開票，本系統只登錄其回傳結果。</summary>
    PaymentProvider = 1,
    /// <summary>由已授權人員登錄外部發票，不產生新傳輸。</summary>
    External = 2,
    /// <summary>業務不開立發票，不寫入意圖或佇列。</summary>
    Disabled = 3
}

/// <summary>買受人選擇的交付方式，與統編、捐贈、列印互斥規則由驗證程序檢查。</summary>
public enum CarrierChoice
{
    /// <summary>紙本，沒有電子載具。</summary>
    Paper = 0,
    /// <summary>財政部手機條碼。</summary>
    MobileBarcode = 1,
    /// <summary>自然人憑證條碼。</summary>
    CitizenCertificate = 2,
    /// <summary>使用捐贈碼。</summary>
    Donation = 3,
    /// <summary>使用買方公司統編。</summary>
    CompanyTaxId = 4
}

/// <summary>賣方型態，租戶代為操作可建資料而不得啟用傳輸。</summary>
public enum SellerKind
{
    /// <summary>產品所屬營業人的平台賣方。</summary>
    Platform = 0,
    /// <summary>依受驗證租戶隔離的個別賣方。</summary>
    Tenant = 1
}

/// <summary>賣方設定或字軌的環境來源，需與部署設定及通道安全門一致。</summary>
public enum InvoicingEnvironment
{
    /// <summary>合成資料或財政部測試平台。</summary>
    Test = 0,
    /// <summary>保留正式環境識別，計畫執行期間不使用。</summary>
    Production = 1
}
