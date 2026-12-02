/*
檔案整體說明
目的與定位：定義 E6 查詢服務與讀取儲存層交換的精簡、不可變資料模型，不延伸既有已凍結的發票寫入契約。
主要功能與流程：清單與待處理查詢用 page/pageSize 表達分頁；InvoiceListItem 僅包含伺服器發票 ID、來源類別、狀態、建立時間、票號與總額；時間軸資料只承載持久事件 ID、事件種類、時間及可選證據參照。
使用邊界與維護：這些模型不是授權憑證，scope 必須由可信主機解析後逐次傳入 store。模型刻意不含買受人完整資料、載具、金鑰或傳輸秘密；集合由讀取服務在發布前驗證重複穩定 ID。純資料不持有連線、Session、快取或可變外部資源，失敗與取消由服務和 store 傳遞。
*/
using System.Collections.Immutable;

namespace SpeechMessage.Invoicing.Models;

/// <summary>發票清單的 keyset 分頁條件；游標只定位資料，授權仍由每次查詢重驗賣方範圍。</summary>
/// <param name="BeforeCreatedAtUtc">上一頁末列建立時間；須與 BeforeInvoiceId 同時提供或同時省略。</param>
/// <param name="BeforeInvoiceId">上一頁末列資料庫主鍵，用於建立時間相同時穩定定位。</param>
/// <param name="PageSize">要求的最大列數。</param>
public sealed record InvoiceQuery(DateTimeOffset? BeforeCreatedAtUtc, Guid? BeforeInvoiceId, int PageSize);

/// <summary>待處理清單的 keyset 條件；游標不是授權資料且每頁重驗賣方範圍。</summary>
/// <param name="BeforeOccurredAtUtc">上一頁末列持久時間；須與工作 ID 和分類同時提供或同時省略。</param>
/// <param name="BeforeWorkItemId">上一頁末列排序用發票 ID；未關聯發票的差異列使用待辦 ID。</param>
/// <param name="BeforeKind">上一頁末列待辦分類，用於跨來源排序的完整定位。</param>
/// <param name="BeforeStableRowId">上一頁末列真實待辦資料庫 ID，用來區分同發票同分類的多筆差異。</param>
/// <param name="PageSize">要求的最大列數。</param>
public sealed record PendingWorkQuery(DateTimeOffset? BeforeOccurredAtUtc, Guid? BeforeWorkItemId,
    PendingWorkKind? BeforeKind, Guid? BeforeStableRowId, int PageSize);

/// <summary>只供授權發票清單使用的最小投影，不含買受人或秘密欄位。</summary>
/// <param name="InvoiceId">持久化發票的穩定主鍵。</param>
/// <param name="SourceKind">伺服器登錄的來源類型，不是買受人顯示名稱。</param>
/// <param name="State">發票持久狀態。</param>
/// <param name="CreatedAtUtc">意圖持久化時間。</param>
/// <param name="InvoiceNumber">有持久資料時的發票號碼。</param>
/// <param name="TotalAmount">發票總額。</param>
public sealed record InvoiceListItem(Guid InvoiceId, string SourceKind, InvoiceState State,
    DateTimeOffset CreatedAtUtc, string? InvoiceNumber, decimal TotalAmount);

/// <summary>發票讀取服務回傳的不可變頁面及資料庫符合條件的總列數。</summary>
/// <param name="Items">完成穩定身分檢查後發布的本頁資料。</param>
/// <param name="TotalCount">套用同一賣方範圍及篩選條件的總列數。</param>
/// <param name="NextBeforeCreatedAtUtc">下一頁游標的建立時間；沒有列時為空。</param>
/// <param name="NextBeforeInvoiceId">下一頁游標的穩定發票 ID；沒有列時為空。</param>
public sealed record InvoicePage(IReadOnlyList<InvoiceListItem> Items, int TotalCount,
    DateTimeOffset? NextBeforeCreatedAtUtc = null, Guid? NextBeforeInvoiceId = null)
{
    /// <summary>建立發票候選的不可變副本，避免發布 store 的可變集合。</summary>
    /// <param name="items">已完成身分驗證的候選資料。</param>
    /// <param name="totalCount">完整篩選集合的總列數。</param>
    public InvoicePage(IEnumerable<InvoiceListItem> items, int totalCount)
        : this(items.ToImmutableArray(), totalCount) { }
}

/// <summary>待處理工作頁面，使用穩定工作資料庫 ID 識別每一列。</summary>
/// <param name="Items">待辦最小投影。</param>
/// <param name="TotalCount">完整符合範圍及分類的待辦總數。</param>
/// <param name="NextBeforeOccurredAtUtc">下一頁游標的持久時間。</param>
/// <param name="NextBeforeWorkItemId">下一頁游標的排序發票 ID 或待辦 ID。</param>
/// <param name="NextBeforeKind">下一頁游標的待辦分類。</param>
/// <param name="NextBeforeStableRowId">下一頁游標的待辦資料庫 ID。</param>
public sealed record PendingWorkPage(IReadOnlyList<PendingWorkItem> Items, int TotalCount,
    DateTimeOffset? NextBeforeOccurredAtUtc = null, Guid? NextBeforeWorkItemId = null,
    PendingWorkKind? NextBeforeKind = null, Guid? NextBeforeStableRowId = null)
{
    /// <summary>建立待辦候選的不可變副本，避免發布 store 的可變集合。</summary>
    /// <param name="items">已完成身分驗證的候選資料。</param>
    /// <param name="totalCount">完整符合條件的待辦列數。</param>
    public PendingWorkPage(IEnumerable<PendingWorkItem> items, int totalCount)
        : this(items.ToImmutableArray(), totalCount) { }
}

/// <summary>一筆來自發票建立欄位或持久 AuditEvent 的時間軸證據。</summary>
/// <param name="EvidenceId">持久事件 ID；建立事件以發票 ID 作為穩定證據鍵。</param>
/// <param name="InvoiceId">關聯的持久發票 ID。</param>
/// <param name="EventKind">持久化事件類型，不以目前狀態推測未記錄的步驟。</param>
/// <param name="OccurredAtUtc">資料庫記錄的事件時間。</param>
/// <param name="EvidenceReference">可選的安全證據參照，不包含原始回應或秘密。</param>
public sealed record InvoiceTimelineEvidence(Guid EvidenceId, Guid InvoiceId, string EventKind,
    DateTimeOffset OccurredAtUtc, string? EvidenceReference);

/// <summary>時間軸回應；HasEvidence=false 明確表示目前沒有可發布的持久事件。</summary>
/// <param name="InvoiceId">要求的發票 ID。</param>
/// <param name="HasEvidence">是否找到至少一筆持久證據。</param>
/// <param name="Events">依持久 UTC 時間與穩定 ID 排序的事件。</param>
public sealed record InvoiceTimeline(Guid InvoiceId, bool HasEvidence,
    IReadOnlyList<InvoiceTimelineEvidence> Events);

/// <summary>待處理工作來源分類，與資料庫穩定工作 ID 一起識別清單列。</summary>
public enum PendingWorkKind
{
    /// <summary>發票結果未知，需沿原操作查詢。</summary>
    UnknownInvoice,
    /// <summary>已知拒絕，需修正發票資料。</summary>
    InvoiceNeedsFix,
    /// <summary>需要人工核對的發票。</summary>
    InvoiceManualReview,
    /// <summary>已開立但超過存證截止時間。</summary>
    DepositOverdue,
    /// <summary>收費來源與發票對帳差異。</summary>
    ReconciliationDifference
}

/// <summary>後台待辦最小投影，身分使用來源資料庫主鍵而不是標題或清單位置。</summary>
/// <param name="WorkItemId">發票 ID 或對帳項目 ID 等穩定資料庫主鍵。</param>
/// <param name="InvoiceId">若工作關聯發票則填入其穩定 ID。</param>
/// <param name="Kind">待處理分類。</param>
/// <param name="Title">不含買受人資料的固定類型標籤。</param>
/// <param name="OccurredAtUtc">持久狀態或證據記錄的 UTC 時間。</param>
/// <param name="Amount">對帳差異有記錄金額時的摘要值。</param>
public sealed record PendingWorkItem(Guid WorkItemId, Guid? InvoiceId, PendingWorkKind Kind,
    string Title, DateTimeOffset OccurredAtUtc, decimal? Amount);
