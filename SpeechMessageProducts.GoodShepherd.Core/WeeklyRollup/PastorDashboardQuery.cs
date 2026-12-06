/*
檔案整體說明
目的與定位：好牧人 2.0 G2-2 牧師儀表及區長的唯讀快照查詢，位於 F6／F8 授權與
快照資料端之間。報表只回計數、正式小組與歷史路徑。
主要功能與流程：按當次已驗正式組織、教會與週鍵讀取已發佈版，若指定已授權區域，
重新驗證確切列集合並重算區總計。查無版保留空值，不能以其他週資料替代。
使用邊界與維護：呼叫端每次須用權威資料核對牧師的教會權限或區長的正式區域。
不保存 Subject、憑證、HTTP、Session、任務或長期快取。資料端在本次呼叫內歸還資源，
故障與取消保留原語意。測試使用合成雙教會與搬移後舊路徑驗證隔離。
*/
#nullable enable
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.WeeklyRollup;

/// <summary>只讀整個已授權教會，或其中一個已被當次權威核對的正式區域。</summary>
/// <param name="snapshots">持久化快照資料端，由當次工作或請求 scope 擁有。</param>
public sealed class PastorDashboardQuery(IWeeklySnapshotStore snapshots)
{
    /// <summary>為已獲整教會週報權限的牧師讀取完整已發布版，缺料保持空值。</summary>
    /// <param name="period">當次授權的週報範圍，教會不得由前端傳入。</param>
    /// <param name="cancellationToken">目前請求或工作取消訊號。</param>
    /// <returns>同一教會、同一週的已驗不可變快照。</returns>
    public async Task<WeeklySnapshot?> ReadChurchAsync(WeeklyPeriod period, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        period.Validate();
        var published = await snapshots.ReadAsync(period, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (published is not null && published.Period != period)
            throw new InvalidOperationException("週報來源回傳未經授權的教會或週。");
        return published;
    }

    /// <summary>以歷史區域正式 GUID 投影，可見合計只由當次有權的區域列計算。</summary>
    /// <param name="period">當次經核對的正式教會及週鍵。</param>
    /// <param name="areaId">呼叫端已即時授權的正式區域 GUID。</param>
    /// <param name="cancellationToken">目前請求取消訊號。</param>
    /// <returns>同一發布版本的區域投影，原週無快照時回空值。</returns>
    public async Task<WeeklySnapshot?> ReadAreaAsync(WeeklyPeriod period, Guid areaId, CancellationToken cancellationToken)
    {
        if (areaId == Guid.Empty) throw new ArgumentException("週報需要正式區域識別。", nameof(areaId));
        var snapshot = await ReadChurchAsync(period, cancellationToken).ConfigureAwait(false);
        return snapshot is null ? null : new WeeklySnapshot(period, snapshot.Version,
            snapshot.Rows.Where(row => row.AreaId == areaId).ToArray());
    }
}
