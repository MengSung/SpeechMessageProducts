/*
 * 檔案整體說明
 *
 * 目的與定位：定義好牧人奉獻由單一財務人員核銷的核心流程。主機傳入經身分驗證的操作者，
 * 資料權威負責即時 F8 角色、教會歸屬、正式收費列及必要交易。
 * 主要流程：先確認財務權限再讀同教會的待核銷單據，核對 ID 與原列版本後由權威以同
 * 交易寫入核銷時間與操作者軌跡。兩個操作同時碰到一張單時由持久化 CAS 選出唯一勝者。
 * 使用邊界與維護：本服務不持有 F8 角色快取、會友資料、Session 或連線；主機及權威各自
 * 負責其資源的期限與釋放，只有該次操作的列純值及取消訊號沿呼叫鏈傳遞。
 * 失敗與驗證：非財務不讀敏感列，權限於實際交易再驗，資料異常拒絕覆寫。
 * 測試以合成資料及撤權注入檢查拒絕結果，並驗證重播只有一筆稽核。
 */
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.OfferingPayments;

/// <summary>本次 F8 授權提供的奉獻資料範圍。</summary>
public enum OfferingAccess
{
    /// <summary>無權限，不能查看奉獻帳務或核銷。</summary>
    None,
    /// <summary>可讀同教會整體統計，不能讀取會友明細。</summary>
    Statistics,
    /// <summary>可讀同教會帳務明細、人工代登及核銷。</summary>
    Finance,
}

/// <summary>該次核銷的授權與交易結果；呼叫端可據此映射 HTTP 回應。</summary>
public enum OfferingReconciliation
{
    /// <summary>操作者當下欠缺財務權限。</summary>
    Forbidden,
    /// <summary>查無可操作的本教會奉獻單據。</summary>
    NotFound,
    /// <summary>資料版本變更且尚未核銷，需按權威狀態處理。</summary>
    Conflict,
    /// <summary>單次核銷及其稽核已完成同一交易。</summary>
    Reconciled,
    /// <summary>同一收費列已核銷，這次請求沒有新增軌跡。</summary>
    AlreadyReconciled,
}

/// <summary>權威提供的奉獻收費單版本快照；單次用於精確範圍和 CAS 比對。</summary>
/// <param name="FeeId">正式資料庫收費主鍵。</param>
/// <param name="ChurchId">收費列所屬的教會主鍵。</param>
/// <param name="IsReconciled">權威讀取時的核銷狀態。</param>
/// <param name="Version">本次精確讀取的資料庫原列版本。</param>
public sealed record OfferingFeeForReconciliation(Guid FeeId, Guid ChurchId, bool IsReconciled, string Version);

/// <summary>安排單人核銷的前置範圍核對，交易與稽核由權威執行。</summary>
public sealed class ReconciliationService
{
    private readonly IOfferingAuthorityStore _store;

    /// <summary>借用監督財務即時權限與交易的權威；本服務不接管其生命週期。</summary>
    public ReconciliationService(IOfferingAuthorityStore store) =>
        _store = store ?? throw new ArgumentNullException(nameof(store));

    /// <summary>對同教會奉獻進行核銷；權威必須於單一 CAS 交易重新驗角色並寫入軌跡。</summary>
    /// <param name="actor">由主機確認之操作者身分和教會，稽核寫入此會友主鍵。</param>
    /// <param name="feeId">欲核銷的正式收費單 ID，不可由同名或表格位置推導。</param>
    /// <param name="reconciledAt">主機的目前時間，於交易統一寫入 UTC。</param>
    /// <param name="cancellationToken">由呼叫端管理的單次操作取消信號。</param>
    public async Task<OfferingReconciliation> ReconcileAsync(OfferingActor actor, Guid feeId,
        DateTimeOffset reconciledAt, CancellationToken cancellationToken)
    {
        actor = actor ?? throw new ArgumentNullException(nameof(actor));
        if (await _store.ReadAccessAsync(actor, cancellationToken).ConfigureAwait(false) != OfferingAccess.Finance)
            return OfferingReconciliation.Forbidden;
        if (feeId == Guid.Empty) return OfferingReconciliation.NotFound;
#if NET10_0_OR_GREATER
        ArgumentOutOfRangeException.ThrowIfEqual(reconciledAt, default);
#else
        if (reconciledAt == default) throw new ArgumentOutOfRangeException(nameof(reconciledAt));
#endif

        var fee = await _store.FindFeeForReconciliationAsync(actor, feeId, cancellationToken).ConfigureAwait(false);
        if (fee is null) return OfferingReconciliation.NotFound;
        if (fee.ChurchId != actor.ChurchId || fee.FeeId != feeId || string.IsNullOrWhiteSpace(fee.Version))
            throw new InvalidOperationException("The offering reconciliation lookup returned an unexpected fee.");

        return await _store.TryReconcileAsync(actor, fee, reconciledAt.ToUniversalTime(), cancellationToken)
            .ConfigureAwait(false);
    }
}
