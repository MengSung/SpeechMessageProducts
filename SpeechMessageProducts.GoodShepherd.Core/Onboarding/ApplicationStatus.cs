/*
 * 檔案整體說明
 *
 * 目的與定位：定義好牧人 2.0 開通申請的純領域狀態，對應 new_tenantapplication.new_appstatus。
 * 狀態由 Core 服務及 Web/D365 adapter 傳遞，選項值映射由資料層負責，不在此檔執行 I/O。
 *
 * 主要功能與流程：列舉涵蓋草稿、已送出、審核中、已核准、已駁回、已撤回及已啟用七個
 * 規劃狀態。狀態本身不授權轉換；G1-2 及後續生命週期服務需在各自契約中驗證可用轉換。
 *
 * 使用邊界與維護：此型別為無狀態純值，不持有申請人、Session、租戶、SDK、快取或資源。
 * 未知資料庫選項值應由 adapter fail closed，不得直接轉成一個已定義狀態。此 enum 的
 * 數字不代表 Dataverse 選項值，必須由 adapter 明確映射並以 schema 驗證。
 */
namespace SpeechMessageProducts.GoodShepherd.Core.Onboarding;

/// <summary>開通申請在產品流程中的七個規劃生命週期狀態。</summary>
public enum ApplicationStatus
{
    /// <summary>尚未送出的申請草稿。</summary>
    Draft,

    /// <summary>申請人已送出，等待營運審核流程接手。</summary>
    Submitted,

    /// <summary>營運人員正在核驗申請資料。</summary>
    UnderReview,

    /// <summary>核驗完成並獲核准，尚待後續啟用流程。</summary>
    Approved,

    /// <summary>申請遭駁回。</summary>
    Rejected,

    /// <summary>申請人在啟用前撤回申請。</summary>
    Withdrawn,

    /// <summary>申請已完成啟用並關聯至正式租戶。</summary>
    Activated
}
