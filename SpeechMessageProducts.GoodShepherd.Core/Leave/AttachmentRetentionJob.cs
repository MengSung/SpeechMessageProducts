/*
 * 檔案整體說明
 *
 * 目的與定位：執行差勤附件結案後三十天的單鍵清理。排程只提供正式組合鍵，結案時間、附件狀態及占用權由權威儲存核實。
 *
 * 主要功能與流程：使用注入時計計算 UTC 截止點，先原子占用同教會、請假單及附件的合格參照，再刪除
 * 實體檔案，最後以同一占用權對照更新為已刪除。檔案若先前已刪除則可重試完成，過期持有者不得覆寫接手者的進度。
 *
 * 使用邊界與維護：每次執行只借入儲存及時計，沒有計時器、跨教會狀態或脫離呼叫端的作業。故障與取消保留原例外，
 * 最多兩分鐘後原占用可被接手，前提是排程仍依權威參照重試。附件識別永不重用，以便跨程序重入實體刪除。
 */
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.Leave;

/// <summary>針對同一附件的權威參照提供跨程序原子占用與完成操作，不接受資料列外部聲稱的結案日期。</summary>
public interface ILeaveAttachmentRetentionStore
{
    /// <summary>
    /// 原子核對完整鍵、永久結案且結案 UTC 不晚於截止時間、參照未刪除，以及未占用或先前租約已到期；
    /// 相符才設新 claim 與截止時間。資料列不存在、尚未到期、已完成或被占用時回傳 false。
    /// </summary>
    Task<bool> TryClaimAsync(LeaveAttachmentKey key, DateTimeOffset closedByUtc, DateTimeOffset nowUtc,
        DateTimeOffset leaseUntilUtc, Guid claimId, CancellationToken cancellationToken);

    /// <summary>
    /// 已確認檔案不存在後，僅當同一完整鍵仍屬於此 claim 時原子標記已刪除並清除占用。
    /// 失去占用或已有其他持有者完成時回傳 false，保留現有狀態。
    /// </summary>
    Task<bool> CompleteAsync(LeaveAttachmentKey key, Guid claimId, CancellationToken cancellationToken);
}

/// <summary>
/// 單次附件保留工作。持有者只有有限時間完成，更換持有者時可安全重試同一已永久結案附件的冪等刪除。
/// </summary>
/// <param name="references">借用的權威參照操作，由主機管理其生命週期及操作逾時。</param>
/// <param name="files">借用的私有實體儲存，只收到同一已占用的附件鍵。</param>
/// <param name="utcNow">由主機提供的 UTC 時計，測試可注入固定時間。</param>
public sealed class AttachmentRetentionJob(ILeaveAttachmentRetentionStore references, IPrivateAttachmentStore files,
    Func<DateTimeOffset> utcNow)
{
    /// <summary>
    /// 對一筆正式附件嘗試完整清理。未達期限、占用失敗或完成時比對不符傳回 false。
    /// 取消或刪除失敗不提前完成，由排程於租約到期後重試。
    /// </summary>
    public async Task<bool> RunAsync(LeaveAttachmentKey key, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!key.IsValid)
            return false;

        var now = utcNow().ToUniversalTime();
        var claimId = Guid.NewGuid();
        if (!await references.TryClaimAsync(key, now.AddDays(-30), now, now.AddMinutes(2), claimId, cancellationToken)
                .ConfigureAwait(false))
            return false;

        await files.DeleteAsync(key, cancellationToken).ConfigureAwait(false);
        return await references.CompleteAsync(key, claimId, cancellationToken).ConfigureAwait(false);
    }
}
