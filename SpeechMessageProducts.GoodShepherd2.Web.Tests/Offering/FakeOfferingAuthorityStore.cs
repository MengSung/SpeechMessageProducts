/*
 * 檔案整體說明
 * 目的與定位：提供 G2-6 Web 測試使用的離線奉獻權威替身，實作 Core 的 IOfferingAuthorityStore。
 * 主要流程：於單一替身實例內以教會、Contact 與已付款前單識別原意圖，以短列版本模擬付款送出與確認 CAS；
 * 回呼查找只比對教會、商店及原商戶訂單號。此類不模擬 Dataverse、Active Alternate Key 或 ExecuteTransaction 原子性。
 * 使用邊界與不變條件：每個測試案例獨占一個實例，租戶資料及狀態不跨案例或跨測試共享。現金代登、F8、收費關聯
 * 與核銷寫入因 CR-A-010 欄鍵及同交易授權證據未讀回而固定 fail closed，不以替身推論正式資料端能力。
 * 故障與驗證：呼叫端取消在任何查詢／寫入計數前傳遞；已付款原單重播只讀回原狀態，不重複計算付款寫入。
 * 資源生命週期：替身只持有有界合成列與同步鎖，沒有連線、背景工作、timer 或外部資源；Dispose 清空集合，
 * 並使後續呼叫失敗。測試 owner 必須在案例結束時呼叫 Dispose。
 */
using SpeechMessageProducts.GoodShepherd.Core.OfferingPayments;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Offering;

/// <summary>逐案例擁有的奉獻 Core 替身；只驗證服務控制流程，不代表 D365 持久化交易。</summary>
internal sealed class FakeOfferingAuthorityStore : IOfferingAuthorityStore, IDisposable
{
    private readonly object _gate = new();
    private readonly List<OfferingCardOrder> _orders = [];
    private bool _disposed;
    private int _paymentLookupCount;
    private int _paymentWriteCount;

    /// <summary>取得案例目前所有原單的脫離式快照，供測試作精確主鍵及狀態斷言。</summary>
    internal IReadOnlyList<OfferingCardOrder> Orders
    {
        get
        {
            lock (_gate)
            {
                ThrowIfDisposed();
                return _orders.ToArray();
            }
        }
    }

    /// <summary>取得唯一奉獻意圖數量，驗證同一教會／會友重播不新增第二列。</summary>
    internal int IntentCount
    {
        get
        {
            lock (_gate)
            {
                ThrowIfDisposed();
                return _orders.Count;
            }
        }
    }

    /// <summary>取得按商店與原訂單查找的次數，驗證早期拒絕沒有觸及資料端。</summary>
    internal int PaymentLookupCount
    {
        get
        {
            lock (_gate)
            {
                ThrowIfDisposed();
                return _paymentLookupCount;
            }
        }
    }

    /// <summary>取得唯一模擬付款寫入數量，重播同一原案不得增加。</summary>
    internal int PaymentWriteCount
    {
        get
        {
            lock (_gate)
            {
                ThrowIfDisposed();
                return _paymentWriteCount;
            }
        }
    }

    /// <summary>同教會、同會友及同已付款前單只建立一筆，重播必須逐欄符合原意圖。</summary>
    public Task<OfferingCardOrder> PrepareCardAsync(OfferingCardOrder candidate, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(candidate);

        lock (_gate)
        {
            ThrowIfDisposed();
            var existing = _orders.SingleOrDefault(order => order.ChurchId == candidate.ChurchId &&
                order.ContactId == candidate.ContactId && order.PreviousSettledDraftId == candidate.PreviousSettledDraftId);
            if (existing is not null)
            {
                if (existing.CategoryId != candidate.CategoryId || existing.Amount != candidate.Amount ||
                    existing.Note != candidate.Note || existing.MerchantProfile != candidate.MerchantProfile)
                    throw new OfferingIntentConflictException();
                return Task.FromResult(existing);
            }

            if (candidate.PreviousSettledDraftId is Guid previous && !_orders.Any(order =>
                order.DraftId == previous && order.ChurchId == candidate.ChurchId &&
                order.ContactId == candidate.ContactId && order.State == OfferingCardState.Paid))
                throw new OfferingIntentConflictException();

            var saved = candidate with { State = OfferingCardState.Prepared, Version = "1" };
            _orders.Add(saved);
            return Task.FromResult(saved);
        }
    }

    /// <summary>只在當前教會與會友範圍讀取草稿，不因 GUID 相同跨越租戶或主體邊界。</summary>
    public Task<OfferingCardOrder?> FindCardByDraftAsync(OfferingActor actor, Guid draftId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(actor);

        lock (_gate)
        {
            ThrowIfDisposed();
            return Task.FromResult(_orders.SingleOrDefault(order => order.DraftId == draftId &&
                order.ChurchId == actor.ChurchId && order.ContactId == actor.ContactId));
        }
    }

    /// <summary>以商店和原訂單號精確定位原案，回跳提供的其他教會或訂單均不相符。</summary>
    public Task<OfferingCardOrder?> FindCardByOrderAsync(Guid churchId, string merchantProfile, string orderNumber,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            ThrowIfDisposed();
            _paymentLookupCount++;
            return Task.FromResult(_orders.SingleOrDefault(order => order.ChurchId == churchId &&
                order.MerchantProfile == merchantProfile && order.OrderNumber == orderNumber));
        }
    }

    /// <summary>依原版次取得一次性送出權；所有候選都留在此案例實例，避免跨測試狀態重用。</summary>
    public Task<OfferingCardOrder?> TryBeginCardAsync(OfferingCardOrder expected, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(expected);

        lock (_gate)
        {
            ThrowIfDisposed();
            var index = _orders.FindIndex(order => order.DraftId == expected.DraftId &&
                order.ChurchId == expected.ChurchId && order.ContactId == expected.ContactId &&
                order.Version == expected.Version && order.State == OfferingCardState.Prepared);
            if (index < 0) return Task.FromResult<OfferingCardOrder?>(null);

            var updated = _orders[index] with { State = OfferingCardState.Unknown, Version = NextVersion(_orders[index].Version) };
            _orders[index] = updated;
            return Task.FromResult<OfferingCardOrder?>(updated);
        }
    }

    /// <summary>只在同一未知原單和版次上模擬一次已驗付款確認，不模擬 D365 fee 或 booking 交易。</summary>
    public Task<bool> TryConfirmCardAsync(OfferingCardOrder expected, DateTimeOffset paidAt,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(expected);

        lock (_gate)
        {
            ThrowIfDisposed();
            var index = _orders.FindIndex(order => order.DraftId == expected.DraftId &&
                order.ChurchId == expected.ChurchId && order.ContactId == expected.ContactId &&
                order.OrderNumber == expected.OrderNumber && order.MerchantProfile == expected.MerchantProfile &&
                order.Version == expected.Version && order.State == OfferingCardState.Unknown);
            if (index < 0) return Task.FromResult(false);

            _orders[index] = _orders[index] with
            {
                State = OfferingCardState.Paid,
                Version = NextVersion(_orders[index].Version)
            };
            _paymentWriteCount++;
            return Task.FromResult(true);
        }
    }

    /// <summary>CR-A-010 未證明同交易 F8 撤權與奉獻費用關聯，故離線替身也拒絕模擬現金寫入成功。</summary>
    public Task<Guid?> RecordCashAsync(OfferingCashEntry entry, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            ThrowIfDisposed();
            return Task.FromResult<Guid?>(null);
        }
    }

    /// <summary>此測試替身預設沒有財務角色，避免未設定的測試意外走入受限明細操作。</summary>
    public Task<OfferingAccess> ReadAccessAsync(OfferingActor actor, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(actor);
        lock (_gate)
        {
            ThrowIfDisposed();
            return Task.FromResult(OfferingAccess.None);
        }
    }

    /// <summary>CR-A-010 的正式奉獻／收費 Lookup 尚待線 C 讀回，故不從未確認欄位投影收費。</summary>
    public Task<OfferingFeeForReconciliation?> FindFeeForReconciliationAsync(OfferingActor actor, Guid feeId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(actor);
        lock (_gate)
        {
            ThrowIfDisposed();
            return Task.FromResult<OfferingFeeForReconciliation?>(null);
        }
    }

    /// <summary>F8 同交易版本守門未獲 metadata 證明，替身不得假造成功核銷。</summary>
    public Task<OfferingReconciliation> TryReconcileAsync(OfferingActor actor, OfferingFeeForReconciliation expected,
        DateTimeOffset reconciledAt, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(expected);
        lock (_gate)
        {
            ThrowIfDisposed();
            return Task.FromResult(OfferingReconciliation.Forbidden);
        }
    }

    /// <summary>在尚無發布欄位與關聯讀回時回空的合成投影，不推論任何 D365 資料。</summary>
    public Task<IReadOnlyList<OfferingReceiptRow>> ReadReconciledFeesAsync(OfferingActor actor,
        DateTimeOffset fromInclusiveUtc, DateTimeOffset beforeExclusiveUtc, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(actor);
        lock (_gate)
        {
            ThrowIfDisposed();
            return Task.FromResult<IReadOnlyList<OfferingReceiptRow>>(Array.Empty<OfferingReceiptRow>());
        }
    }

    /// <summary>Dispose 清空唯一案例的合成列，確保後續測試不會重用前案狀態。</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _orders.Clear();
            _paymentLookupCount = 0;
            _paymentWriteCount = 0;
            _disposed = true;
        }
    }

    /// <summary>限定測試列版本為正整數字串，避免 fake 提供非單調版次。</summary>
    private static string NextVersion(string current) =>
        checked(int.Parse(current, System.Globalization.CultureInfo.InvariantCulture) + 1)
            .ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>拒絕 Dispose 後再讀寫，讓測試 owner 的生命週期錯誤立即暴露。</summary>
    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
