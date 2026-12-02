/*
檔案整體說明
目的與定位：定義 E6 發票清單、時間軸、待辦與健康摘要的獨立讀取邊界，不修改已凍結的發票寫入 contracts。
主要功能與流程：服務把可信主機解析的 SellerScope、分頁條件和取消 token 傳入介面；實作須再次以完整 SellerScope 限定每個 SQL 查詢，回傳最小投影而非買受人完整資料。
使用邊界與維護：此介面不保存 request、Session、身份、快取或連線。每個呼叫只持有當次資料讀取，實作需取消傳遞並確定釋放連線、命令及讀取器；回傳集合在服務驗證穩定 ID 前只屬 operation-local 候選，錯誤不得發布部分頁面。新增查詢需維持賣方隔離、穩定分頁及無秘密投影。
*/
using SpeechMessage.Invoicing.Models;

namespace SpeechMessage.Invoicing.Abstractions;

/// <summary>E6 純讀取資料邊界；呼叫端必須先取得可信且完整的賣方範圍。</summary>
public interface IInvoiceReadStore
{
    /// <summary>依完整賣方範圍及穩定排序取得一頁發票最小投影。</summary>
    /// <param name="scope">主機解析的完整賣方與租戶範圍。</param>
    /// <param name="query">頁碼及受限頁面大小。</param>
    /// <param name="cancellationToken">傳遞到開啟連線、讀取資料的取消訊號。</param>
    /// <returns>本頁發票與符合範圍的總數。</returns>
    Task<InvoicePage> ListInvoicesAsync(SellerScope scope, InvoiceQuery query,
        CancellationToken cancellationToken);

    /// <summary>取得單張發票已持久化的建立時間與 AuditEvent，不從狀態推測缺少的事件。</summary>
    /// <param name="scope">主機解析的完整賣方與租戶範圍。</param>
    /// <param name="invoiceId">持久發票主鍵。</param>
    /// <param name="cancellationToken">傳遞到所有 SQL 讀取的取消訊號。</param>
    /// <returns>依持久事件提供的時間軸證據候選。</returns>
    Task<IReadOnlyList<InvoiceTimelineEvidence>> GetTimelineEvidenceAsync(SellerScope scope,
        Guid invoiceId, CancellationToken cancellationToken);

    /// <summary>取得未知、待修正、待人工、逾期存證及持久對帳差異的待辦候選。</summary>
    /// <param name="scope">主機解析的完整賣方與租戶範圍。</param>
    /// <param name="query">頁碼及受限頁面大小。</param>
    /// <param name="cancellationToken">傳遞到所有 SQL 讀取的取消訊號。</param>
    /// <returns>本頁待辦與符合範圍的候選總數。</returns>
    Task<PendingWorkPage> ListPendingWorkAsync(SellerScope scope,
        PendingWorkQuery query, CancellationToken cancellationToken);

    /// <summary>以單一賣方範圍查詢健康燈號需要的計數摘要。</summary>
    /// <param name="scope">主機解析的完整賣方與租戶範圍。</param>
    /// <param name="cancellationToken">傳遞到聚合 SQL 查詢的取消訊號。</param>
    /// <returns>健康計數及下一筆存證截止資料。</returns>
    Task<InvoiceHealthCounts> GetHealthCountsAsync(SellerScope scope,
        CancellationToken cancellationToken);
}
