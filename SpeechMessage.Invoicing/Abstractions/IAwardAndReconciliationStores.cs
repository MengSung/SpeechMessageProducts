/*
檔案整體說明
目的與定位：定義 E6 服務和 SQL 持久化之間的中獎與對帳候選交換契約，避免服務依賴 SQL 實作。
主要功能與流程：中獎服務提交已完整驗證的期別候選；對帳服務讀取指定賣方及臺灣業務日的發票投影，再提交整批差異。SQL 實作者須自行驗證完整賣方範圍並以單一交易發布。
使用邊界與維護：契約資料不保有連線或呼叫端 Session；每個非同步呼叫接受取消並由實作者在結束時釋放連線、命令、讀取器及未提交交易。帳冊來源識別只可在服務作業記憶體中使用，提交差異時僅提供摘要。
失敗處理與驗證：I/O、取消、無授權賣方或唯一性衝突須向呼叫端明確失敗，不回報部分成功；LocalDB EiSql 驗證跨賣方隔離、交易完整性及冪等。
*/
using System.Collections.Immutable;
using SpeechMessage.Invoicing.Models;

namespace SpeechMessage.Invoicing.Abstractions;

/// <summary>中獎及收費來源對帳資料的持久化邊界；呼叫者只傳入完成驗證的 operation-local 候選。</summary>
public interface IAwardAndReconciliationStore
{
    /// <summary>原子發布 E0504 中獎候選，僅關聯同一完整賣方範圍的發票。</summary>
    /// <param name="scope">伺服器解析並授權的完整賣方範圍。</param>
    /// <param name="publication">期別一致、無重複鍵且已完成來源讀取的候選。</param>
    /// <param name="cancellationToken">取消交易並確保未提交工作回滾。</param>
    /// <returns>確實新增或已存在且類型一致的同賣方匹配摘要。</returns>
    Task<AwardMatchResult> PublishAwardsAsync(SellerScope scope, AwardPublication publication, CancellationToken cancellationToken);

    /// <summary>讀取臺灣業務日內、已驗證賣方的發票來源鍵與金額投影。</summary>
    /// <param name="scope">伺服器解析並授權的完整賣方範圍。</param>
    /// <param name="businessDate">以 Asia/Taipei 定義的日期，不採伺服器本地日期。</param>
    /// <param name="cancellationToken">取消後釋放此次 SQL 讀取資源。</param>
    /// <returns>該日同賣方發票快照，不包含買方資料。</returns>
    Task<ImmutableArray<ReconciliationEntry>> ReadInvoicesAsync(SellerScope scope, DateOnly businessDate,
        CancellationToken cancellationToken);

    /// <summary>在單一 SQL 交易寫入差異，利用既有唯一鍵跨程序原子去重。</summary>
    /// <param name="scope">伺服器解析並授權的完整賣方範圍。</param>
    /// <param name="businessDate">來源與發票共同使用的臺灣業務日。</param>
    /// <param name="differences">完整比對完成後產生、只含雜湊來源參照的候選。</param>
    /// <param name="cancellationToken">取消交易時不得留下部分差異。</param>
    /// <returns>本次比對差異數，重試時包含已存在且符合唯一鍵的差異。</returns>
    Task<int> PublishDifferencesAsync(SellerScope scope, DateOnly businessDate,
        ImmutableArray<ReconciliationDifference> differences, CancellationToken cancellationToken);
}
