/*
檔案整體說明
目的與定位：送件背景程序與字軌操作使用的持久化契約，集中表達已驗證的範圍、租約擁有者及期限。
主要功能與流程：工作者每批只在指定賣方領取到期工作。必要時在安全期限交回，逾期後由新擁有者重新判定查詢風險。字軌取號按賣方、字軌和發票期別原子遞增。
使用邊界與維護：本檔不建立背景工作、連線或資源。持久化實作者持有資料庫操作到完成，釋放命令及連線，租約擁有者停止時先排空再交回；不得借賣方 A 領取 B 或舊金鑰版次工作。以 LocalDB 併行及取消測試驗證契約。
*/
using System.Collections.Immutable;
using SpeechMessage.Invoicing.Models;

namespace SpeechMessage.Invoicing.Abstractions;

/// <summary>送件佇列在一個已驗證賣方邊界的領取及交回契約。</summary>
public interface IOutboxStore
{
    /// <summary>在單次 SQL 作業原子領取到期工作；可以領的件數、時間及版次均由實作核對。</summary>
    /// <param name="scope">限制該次請領的已驗證賣方。</param>
    /// <param name="owner">工作執行個體伺服器產生的唯一持有者。</param>
    /// <param name="nowUtc">工作執行個體注入時鐘的當前 UTC 時間。</param>
    /// <param name="leaseUntilUtc">新租約自動到期的 UTC 時間。</param>
    /// <param name="batchSize">限制記憶體與單次鎖定的批次上限。</param>
    /// <param name="cancellationToken">取消請領，若寫入結果不確定須由原持有者及租約到期清理。</param>
    /// <returns>只包含此賣方取得的不可變租約集合。</returns>
    Task<ImmutableArray<OutboxLease>> ClaimAsync(SellerScope scope, Guid owner,
        DateTimeOffset nowUtc, DateTimeOffset leaseUntilUtc, int batchSize, CancellationToken cancellationToken);

    /// <summary>只交回仍由本擁有者持有的租約，其他賣方及較新的領取不受影響。</summary>
    /// <param name="scope">交回租約所屬已驗證賣方。</param>
    /// <param name="lease">當次領取快照，須核對擁有者及期限。</param>
    /// <param name="cancellationToken">關閉清理由背景工作自己提供短且獨立的權杖。</param>
    /// <returns>是否本次成功交回。</returns>
    Task<bool> ReleaseAsync(SellerScope scope, OutboxLease lease, CancellationToken cancellationToken);
}

/// <summary>字軌的已驗證賣方與環境範圍存取契約。</summary>
public interface ITrackRangeStore
{
    /// <summary>只有發票與範圍期別相符、仍有剩餘且屬合法環境才可原子取號。</summary>
    /// <param name="scope">已驗證賣方。</param>
    /// <param name="trackRangeId">所選同賣方的持久化字軌。</param>
    /// <param name="yearMonth">由開立時間計算的發票期別。</param>
    /// <param name="cancellationToken">取消不允許回收可能已配出的號碼。</param>
    /// <returns>新號碼或空值。</returns>
    Task<TrackNumber?> TakeNextAsync(SellerScope scope, Guid trackRangeId, string yearMonth,
        CancellationToken cancellationToken);

    /// <summary>登記未開成的已取用號碼，供期末空白區間核對；不可遞減既有序列。</summary>
    /// <param name="scope">已驗證賣方。</param>
    /// <param name="number">已持久化領用的同賣方字軌號碼。</param>
    /// <param name="invoiceId">對應的原發票，若未建立可為空。</param>
    /// <param name="recordedAtUtc">由時鐘產生的 UTC 紀錄時間。</param>
    /// <param name="cancellationToken">取消當次寫入，重跑時以同一號碼重新登記。</param>
    Task MarkSkippedAsync(SellerScope scope, TrackNumber number, Guid? invoiceId,
        DateTimeOffset recordedAtUtc, CancellationToken cancellationToken);
}
