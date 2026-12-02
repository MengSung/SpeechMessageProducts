/*
檔案整體說明
目的與定位：核心電子發票意圖、權威通道與交易儲存的呼叫邊界，讓產品、通道與 SQL 各自實作而共用同一份識別。
主要功能與流程：主機解出已驗證賣方，服務以該範圍建立／讀回一次意圖。送件使用原操作鍵與通道訂單編號，交易層套用該賣方當前版本及證據。
使用邊界與維護：介面只宣告契約。SQL、HTTP、回呼、取消與排空由實作者擁有，不得持有呼叫端 Session、密鑰或取消註冊。所有存取皆要求已驗證範圍；通道拒絕證據、原編號重試與交易原子性由後續測試驗證。
*/
using SpeechMessage.Invoicing.Models;

namespace SpeechMessage.Invoicing.Abstractions;

/// <summary>由產品組合根使用的開立及登錄入口，先解析本次主機驗證的賣方。</summary>
public interface IInvoicingService
{
    /// <summary>原子建立業務來源及送件意圖；對同一賣方來源反覆呼叫必須回傳同一發票識別。</summary>
    /// <param name="request">已由伺服器取得的來源及開立資料。</param>
    /// <param name="cancellationToken">取消不代表已提交的意圖失敗；重跑只能用同樣來源。</param>
    /// <returns>此次確認的意圖狀態。</returns>
    Task<IssueResult> RequestIssueAsync(IssueRequest request, CancellationToken cancellationToken = default);

    /// <summary>僅適用賣方外部開票模式，登錄已有權威編號，無新增對外送件。</summary>
    /// <param name="registration">賣方允許登錄的外部發票資料。</param>
    /// <param name="cancellationToken">取消當次登錄；不會將同一業務來源換成另一個通道編號。</param>
    /// <returns>既有或本次完成的登錄狀態。</returns>
    Task<IssueResult> RegisterExternalInvoiceAsync(ExternalInvoiceRegistration registration,
        CancellationToken cancellationToken = default);
}

/// <summary>所有通道共用的送件及查詢契約。通道自行釋放每次傳輸資源，且不保存跨賣方密鑰。</summary>
public interface IInvoiceChannel
{
    /// <summary>此通道依已核實規格支援的行為；能力值不能作為單筆查詢已驗證的證據。</summary>
    ChannelCapabilities Capabilities { get; }

    /// <summary>以核定通道代碼表確認明確失敗代碼；未識別的值不可升成拒絕。</summary>
    /// <param name="kind">原始操作類型。</param>
    /// <param name="code">通道回應的原始狀態代碼。</param>
    /// <returns>代碼對該操作有已知明確失敗含意時才回傳 true。</returns>
    bool IsKnownRejectionCode(OperationKind kind, string code);

    /// <summary>使用原始穩定通道訂單及操作鍵送出；逾時、例外或未取得可靠關聯屬不確定。</summary>
    /// <param name="profile">已驗證且與操作屬於同一賣方、環境及版次的設定。</param>
    /// <param name="operation">借用本次送件的完整不可變快照。</param>
    /// <param name="cancellationToken">作業端取消；有送出可能時需由核心保守追蹤。</param>
    /// <returns>僅包含不可變憑證驗證狀態及去敏的通道證據。</returns>
    Task<ChannelResult> SendAsync(SellerProfile profile, ChannelOperation operation,
        CancellationToken cancellationToken);

    /// <summary>依唯一通道訂單及原操作查權威狀態，發出查詢不等同取得可重送證明。</summary>
    /// <param name="profile">此次授權且版次正確的同賣方設定。</param>
    /// <param name="operation">原操作及通道訂單快照。</param>
    /// <param name="cancellationToken">作業端取消，不改變原意圖。</param>
    /// <returns>找到、確定不存在或不確定的核對材料。</returns>
    Task<ChannelLookup> QueryAsync(SellerProfile profile, ChannelOperation operation,
        CancellationToken cancellationToken);
}

/// <summary>原意圖與發票的 scoped 儲存介面；任何寫入都應有原子性，任何查詢都先限制已驗證賣方。</summary>
public interface IInvoiceStore
{
    /// <summary>同一交易寫入發票、明細、操作及佇列；來源唯一索引撞擊後只在同賣方讀回原意圖。</summary>
    /// <param name="scope">由伺服器解析並驗證的賣方。</param>
    /// <param name="intent">原子建立所需的完整候選資料。</param>
    /// <param name="cancellationToken">取消等待；不保證遠端未提交。</param>
    /// <returns>新寫入或同來源既有的發票快照。</returns>
    Task<InvoiceSnapshot> InsertIssueOrReadAsync(SellerScope scope, IssueIntent intent,
        CancellationToken cancellationToken);

    /// <summary>使用已取得的發票號碼登錄外部資料，沒有開立佇列工作。</summary>
    /// <param name="scope">由伺服器解析的有效賣方。</param>
    /// <param name="invoice">尚待儲存的外部發票快照。</param>
    /// <param name="cancellationToken">取消當次資料庫作業。</param>
    /// <returns>登錄後的發票快照。</returns>
    Task<InvoiceSnapshot> RegisterExternalAsync(SellerScope scope, InvoiceSnapshot invoice,
        CancellationToken cancellationToken);

    /// <summary>依已受驗證賣方與穩定發票 ID 讀取單筆，不發布其他賣方的存在訊息。</summary>
    /// <param name="scope">由伺服器解析的有效賣方。</param>
    /// <param name="invoiceId">欲讀取的資料庫主鍵。</param>
    /// <param name="cancellationToken">取消當次讀取，實作須先關閉 reader／連線再結束。</param>
    /// <returns>同賣方可讀到的不可變資料；無授權範圍命中時為空。</returns>
    Task<InvoiceSnapshot?> FindAsync(SellerScope scope, Guid invoiceId, CancellationToken cancellationToken);

    /// <summary>查詢該賣方持久化的操作及其完整發票快照，供送件及查詢重用。</summary>
    /// <param name="scope">由伺服器解析的有效賣方。</param>
    /// <param name="operationId">資料庫內的原操作主鍵。</param>
    /// <param name="cancellationToken">取消當次讀取。</param>
    /// <returns>完整隔離的原操作或空值。</returns>
    Task<ChannelOperation?> FindOperationAsync(SellerScope scope, Guid operationId,
        CancellationToken cancellationToken);
}
