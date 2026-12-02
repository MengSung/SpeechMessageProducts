/*
檔案整體說明
目的與定位：定義電子發票與財政部查詢、中獎資料及產品帳冊之間的共用介面，讓核心不依賴某一個傳輸協議。
主要功能與流程：查詢介面收固定用途的值及已驗證賣方設定，回報明確結果或待確認；兩種讀取來源分別按賣方與期別或業務日提供逐筆資料。
使用邊界與維護：介面不儲存查詢值及秘密、不開立發票。實作者須限定授權賣方及有界逾時；查詢失敗不得假裝不存在，不重用不確定的傳輸狀態。非同步資料來源依取消停止並於列舉結束釋放 reader、串流與連線。使用者資料不得出現在回傳診斷。
*/
using SpeechMessage.Invoicing.Models;

namespace SpeechMessage.Invoicing.Abstractions;

/// <summary>電子發票平台的營業人查詢；只按已驗證賣方設定及核定環境處理。</summary>
public interface IPlatformQueryClient
{
    /// <summary>檢查手機條碼，只有可信且可關聯的回應能判成明確不存在。</summary>
    /// <param name="profile">由伺服器取得的賣方設定。</param>
    /// <param name="barcode">待驗證的完整載具，只供本次查詢，不記錄。</param>
    /// <param name="cancellationToken">取消本次查詢並釋放借用資源。</param>
    /// <returns>安全的結果分類與可選代碼。</returns>
    Task<PlatformQueryResult> LookupMobileBarcodeAsync(SellerProfile profile, string barcode,
        CancellationToken cancellationToken);

    /// <summary>檢查買方選擇的捐贈碼，通訊或格式異常時回待確認。</summary>
    /// <param name="profile">由伺服器取得的賣方設定。</param>
    /// <param name="donationCode">待查詢的選擇。</param>
    /// <param name="cancellationToken">取消本次查詢。</param>
    /// <returns>官方明確判定或待確認。</returns>
    Task<PlatformQueryResult> LookupDonationCodeAsync(SellerProfile profile, string donationCode,
        CancellationToken cancellationToken);

    /// <summary>確認統編是否屬有資格的營業人，不將傳輸錯誤解讀為無效。</summary>
    /// <param name="profile">由伺服器取得的賣方設定。</param>
    /// <param name="taxId">待核對之統一編號。</param>
    /// <param name="cancellationToken">取消本次查詢。</param>
    /// <returns>結果與官方業別代碼（如有）。</returns>
    Task<PlatformQueryResult> LookupTaxIdAsync(SellerProfile profile, string taxId,
        CancellationToken cancellationToken);

    /// <summary>查詢是否已設定發票接收方式；不自行啟用通道。</summary>
    /// <param name="profile">由伺服器取得的賣方設定。</param>
    /// <param name="taxId">待查統一編號。</param>
    /// <param name="cancellationToken">取消本次查詢。</param>
    /// <returns>結果與去敏後的接收方式代碼（如有）。</returns>
    Task<PlatformQueryResult> LookupReceiveRouteAsync(SellerProfile profile, string taxId,
        CancellationToken cancellationToken);
}

/// <summary>中獎名單來源；讀取器由列舉運作範圍擁有，離開時即釋放。</summary>
public interface IAwardListSource
{
    /// <summary>按已驗證賣方與期別串流中獎名單，核心須再次核對各筆與自有發票的關聯。</summary>
    /// <param name="scope">已驗證賣方範圍。</param>
    /// <param name="yearMonth">有效的民國年偶數月期別。</param>
    /// <param name="cancellationToken">取消串流並停止取得後續行。</param>
    /// <returns>呼叫端以 await foreach 消費的順序資料，由列舉 owner 清理。</returns>
    IAsyncEnumerable<AwardListEntry> ReadAsync(SellerScope scope, string yearMonth, CancellationToken cancellationToken);
}

/// <summary>由產品依伺服器授權範圍提供對帳用收費帳冊，不存取其他賣方交易。</summary>
public interface IInvoiceSourceLedger
{
    /// <summary>按固定業務日與賣方讀出記錄，讀取失敗要明確回報而非傳回部分成功。</summary>
    /// <param name="scope">已驗證賣方範圍。</param>
    /// <param name="businessDate">使用臺灣時間決定的業務日期。</param>
    /// <param name="cancellationToken">取消讀取，釋放該列舉的任何資料來源。</param>
    /// <returns>持有當次讀取生命週期的非同步資料序列。</returns>
    IAsyncEnumerable<InvoiceSourceEntry> ReadAsync(SellerScope scope, DateOnly businessDate,
        CancellationToken cancellationToken);
}
