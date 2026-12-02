/*
檔案整體說明
目的與定位：定義電子發票服務與持久化、租約及字軌之間的資料契約，避免將連線或交易帶出儲存層。
主要功能與流程：開立運用已驗證賣方、持久來源、發票快照與操作的組合；租約交由工作程序在時間及版次內領用；字軌由原子更新回傳單一新號。
使用邊界與維護：模型不擁有任何資源或秘密，也不建立可共用的請求狀態。租約能否完成、回收與重送須由持久層檢查賣方、原操作、持有者及期限，並由隔離測試驗證。版本及時間不可信任客戶端；敏感資料不從模型字串化輸出。
*/
namespace SpeechMessage.Invoicing.Models;

/// <summary>一次開立或外部登錄完成後對呼叫端發布的最小結果。</summary>
/// <param name="InvoiceId">原業務意圖對應的穩定發票 ID；不開立模式時為空。</param>
/// <param name="ChannelOrderNo">所有重試維持相同的伺服器通道訂單編號，可為空。</param>
/// <param name="State">當次已確認的資料狀態。</param>
public sealed record IssueResult(Guid? InvoiceId, string? ChannelOrderNo, InvoiceState State);

/// <summary>外部已有發票時的授權登錄資料；登錄不觸發送件。</summary>
/// <param name="Request">固定的業務來源及已驗證買方快照。</param>
/// <param name="InvoiceNumber">權威來源已開立的發票號碼。</param>
/// <param name="IssuedAtUtc">已開立發票的權威時間。</param>
public sealed record ExternalInvoiceRegistration(IssueRequest Request, string InvoiceNumber, DateTimeOffset IssuedAtUtc)
{
    /// <summary>不將外部發票的識別及完整請求納入日誌。</summary>
    public override string ToString() => nameof(ExternalInvoiceRegistration);
}

/// <summary>伺服器交易內產生的原始意圖候選，由儲存層確認唯一性後才可公布。</summary>
/// <param name="Invoice">此次請求的候選發票與明細。</param>
/// <param name="OperationId">同一交易新增的原始開立操作識別。</param>
/// <param name="OperationKey">操作的穩定冪等鍵。</param>
/// <param name="CredentialEpoch">領取此工作時要比對的賣方密鑰版次。</param>
public sealed record IssueIntent(InvoiceSnapshot Invoice, Guid OperationId, string OperationKey, long CredentialEpoch)
{
    /// <summary>不輸出訂單、完整明細或操作冪等鍵。</summary>
    public override string ToString() => nameof(IssueIntent);
}

/// <summary>持久化送件租約的快照，配合原操作處理非同步結果。</summary>
/// <param name="OperationId">持久化操作識別。</param>
/// <param name="Owner">只有此唯一工作者可以續租或提交所領操作。</param>
/// <param name="UntilUtc">租約截止 UTC 時間，逾期作業必須重新核對所有權及風險。</param>
/// <param name="CredentialEpoch">領取時匹配的秘密版次。</param>
/// <param name="AttemptCount">目前持久化的嘗試次數。</param>
/// <param name="QueryRequired">租約下一步是否先查詢原編號。</param>
public sealed record OutboxLease(Guid OperationId, Guid Owner, DateTimeOffset UntilUtc,
    long CredentialEpoch, int AttemptCount, bool QueryRequired);

/// <summary>字軌範圍原子取出的一個號碼，遺失或失敗時不得回收供另一張發票。</summary>
/// <param name="TrackRangeId">取號所用的同賣方字軌。</param>
/// <param name="YearMonth">取號時核對過的發票期別。</param>
/// <param name="Prefix">正式訊息依環境使用的兩字軌前綴。</param>
/// <param name="Number">該範圍本次被取用的整數號碼。</param>
public sealed record TrackNumber(Guid TrackRangeId, string YearMonth, string Prefix, int Number);

/// <summary>驗證賣方後由主機提供的呼叫端身分，不接受 HTTP 傳入身分或憑證。</summary>
/// <param name="Product">由主機授權的應用程式代碼。</param>
/// <param name="Kind">平台賣方或租戶賣方，必須與登入責任相符。</param>
/// <param name="TenantId">已驗證的租戶資料庫穩定 ID；平台賣方為空。</param>
public sealed record InvoicingCaller(string Product, SellerKind Kind, Guid? TenantId)
{
    /// <summary>一般診斷不印出主機授權的產品與租戶身分。</summary>
    public override string ToString() => nameof(InvoicingCaller);
}
