/*
 * 檔案整體說明
 *
 * 目的與定位：定義 ApplyService 與 Dataverse adapter 間唯一的 tenant application 持久化 port，
 * 傳遞 detached immutable model，不暴露 Entity、OrganizationService、HttpContext 或 Session。
 *
 * 主要功能與流程：讀取同產品 correlation／open guard 的單筆結果，並以 CreateIfAbsentAsync
 * 寫入完整候選。實作須由資料庫 alternate keys `(new_product,new_correlationid)` 及
 * `(new_product,new_openguard)` 執行原子唯一性，將實際唯一鍵衝突明確回報為對應衝突種類與
 * 衝突資料列。服務會以此分類處理兩個併發請求，不依賴程序鎖；重複鍵後讀取不到單一合法列時
 * 必須 fail closed。所有操作接受呼叫端 cancellation token，且不得跨操作保存 token 或資料。
 *
 * 使用邊界與維護：Core 不擁有 D365 連線，adapter 借用呼叫端操作範圍內的 SDK，並負責將
 * duplicate alternate-key fault 對映成結果；其他故障原樣傳遞。回傳模型必須是 detached，
 * 不得留有 SDK、憑證或可變集合引用。此介面不建立背景工作、cache、timer 或資源 owner。
 */
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.Onboarding;

/// <summary>申請資料新增時資料庫 alternate key 的確定性結果。</summary>
public enum ApplicationStoreCreateDisposition
{
    /// <summary>資料庫已原子建立候選資料列。</summary>
    Created,
    /// <summary>`(product,correlationId)` 唯一鍵已由既有申請佔用。</summary>
    CorrelationConflict,
    /// <summary>`(product,openGuard)` 唯一鍵已由既有 open application 佔用。</summary>
    OpenGuardConflict
}

/// <summary>一次原子新增結果；唯一鍵衝突時帶回資料來源已確認的唯一既有列。</summary>
public sealed class ApplicationStoreCreateResult
{
    private ApplicationStoreCreateResult(ApplicationStoreCreateDisposition disposition,
        TenantApplication application)
    {
        Disposition = disposition;
        Application = application;
    }

    /// <summary>資料庫原子操作的新增或衝突分類。</summary>
    public ApplicationStoreCreateDisposition Disposition { get; }

    /// <summary>已建立或由唯一鍵精確讀回的 detached 申請資料列。</summary>
    public TenantApplication Application { get; }

    /// <summary>建立成功結果；adapter 只能在資料庫 Create 成功後使用。</summary>
    public static ApplicationStoreCreateResult Created(TenantApplication application) =>
        new(ApplicationStoreCreateDisposition.Created, RequireApplication(application));

    /// <summary>建立 correlation alternate key 衝突結果，必須帶精確且唯一讀回資料列。</summary>
    public static ApplicationStoreCreateResult CorrelationConflict(TenantApplication application) =>
        new(ApplicationStoreCreateDisposition.CorrelationConflict, RequireApplication(application));

    /// <summary>建立 open guard alternate key 衝突結果，必須帶精確且唯一讀回資料列。</summary>
    public static ApplicationStoreCreateResult OpenGuardConflict(TenantApplication application) =>
        new(ApplicationStoreCreateDisposition.OpenGuardConflict, RequireApplication(application));

    /// <summary>缺少唯一建立／衝突資料列屬資料層契約錯誤，不允許猜測或發布部分結果。</summary>
    private static TenantApplication RequireApplication(TenantApplication? application) => application ??
        throw new ArgumentNullException(nameof(application));
}

/// <summary>G1-1 申請資料存取契約；唯一性必須由資料庫 alternate key 保證。</summary>
public interface ITenantApplicationStore
{
    /// <summary>以完整產品範圍及 server-issued correlation 精確讀取既有送件。</summary>
    /// <param name="product">由伺服器設定的產品代碼。</param>
    /// <param name="correlationId">同一次表單送件及重試沿用的 server-issued id。</param>
    /// <param name="cancellationToken">單次操作取消權杖；實作不得保存到其他呼叫。</param>
    /// <returns>最多一筆 detached row；重複或錯誤身分資料必須 fail closed。</returns>
    Task<TenantApplication?> FindByCorrelationIdAsync(string product, Guid correlationId,
        CancellationToken cancellationToken);

    /// <summary>以完整產品範圍及 guard 精確讀取尚未結案的案件。</summary>
    /// <param name="product">由伺服器設定的產品代碼。</param>
    /// <param name="openGuard">統編優先或立案字號形成的 open-case 識別。</param>
    /// <param name="cancellationToken">單次操作取消權杖；實作不得保存到其他呼叫。</param>
    /// <returns>最多一筆 detached row；不把申請資料投影到外部回應。</returns>
    Task<TenantApplication?> FindOpenByGuardAsync(string product, OpenGuard openGuard,
        CancellationToken cancellationToken);

    /// <summary>
    /// 由資料庫唯一鍵原子新增完整申請列。必須使用 `(product,correlationId)` 與
    /// `(product,openGuard)` alternate keys，唯一鍵衝突回傳精確 conflict disposition 與 row；
    /// 不可用程序鎖或「先查後寫」作唯一性保證。非唯一鍵故障應原樣傳遞。
    /// </summary>
    /// <param name="application">完成全部驗證的 operation-local immutable 候選。</param>
    /// <param name="cancellationToken">單次操作取消權杖；實作不得保存到其他呼叫。</param>
    /// <returns>新增成功或特定替代鍵衝突的 detached 結果。</returns>
    Task<ApplicationStoreCreateResult> CreateIfAbsentAsync(TenantApplication application,
        CancellationToken cancellationToken);
}
