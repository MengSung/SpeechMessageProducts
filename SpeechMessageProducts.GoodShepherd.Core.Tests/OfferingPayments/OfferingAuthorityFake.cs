/*
 * 檔案整體說明
 *
 * 目的與定位：為奉獻核心離線測試提供逐案例擁有的權威替身，模擬 D365 唯一鍵、列版本、
 * 現金代登與核銷稽核，無實機副作用。
 * 主要流程：以鎖保護測試集合中的原單、收費與稽核交易；注入回呼競爭、權限撤銷與重複項，
 * 令測試可驗證產品服務遇到 CAS 衝突及權限變動的行為。收據資料沿原收費列、金額與實際核銷時間產生。
 * 使用邊界與維護：只用合成教會及會友，各案例建立自己的替身且等待所有注入工作結束，
 * 沒有程序共用集合、憑證、連線或需 Dispose 的物件；記錄與委派僅於案例期間持有。
 * 失敗與驗證：版本或範圍不符返回 CAS 衝突；回呼重播不得增加已付收費計數。
 * fake 的流程用於離線核心契約，無法驗證正式資料庫的替代鍵和交易能力。
 */
using SpeechMessageProducts.GoodShepherd.Core.OfferingPayments;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.OfferingPayments;

/// <summary>單案例生命週期內模擬唯一原單與同交易寫入；競爭由測試擁有的完成信號控制。</summary>
internal sealed class OfferingAuthorityFake : IOfferingAuthorityStore
{
    private readonly object _gate = new();
    private readonly List<OfferingCardOrder> _cards = new();
    private readonly HashSet<string> _paidFees = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, OfferingReceiptRow> _receiptSources = new();

    /// <summary>取得目前可見的原單數量；只在測試已排空後讀取。</summary>
    internal int CardCount => _cards.Count;
    /// <summary>取得已驗證付款所建立的唯一收費列數量。</summary>
    internal int PaidFees => _paidFees.Count;
    /// <summary>測試注入的目前伺服器 F8 權限。</summary>
    internal OfferingAccess Access { get; set; }
    /// <summary>測試注入的待核銷列；依各筆正式收費主鍵儲存，維護獨立列版本。</summary>
    internal Dictionary<Guid, OfferingFeeForReconciliation> Fees { get; } = new();
    /// <summary>測試擁有的收據來源資料；讀取時組成新的候選陣列。</summary>
    internal List<OfferingReceiptRow> Rows { get; } = new();
    /// <summary>現金作業以教會及穩定代登 ID 索引，固定對應到該筆正式收費列。</summary>
    internal Dictionary<(Guid ChurchId, Guid DelegationId), (OfferingCashEntry Entry, Guid FeeId)> CashEntries { get; } = new();
    /// <summary>在付款 CAS 之前等待案例本身的完成信號。</summary>
    internal Func<Task>? BeforeConfirm { get; set; }
    /// <summary>在核銷 CAS 之前注入即時權限撤銷。</summary>
    internal Action? BeforeReconcile { get; set; }
    /// <summary>在取得收據候選後、重新檢查權限前注入降權。</summary>
    internal Action? AfterRows { get; set; }
    /// <summary>追蹤未獲財務授權時是否仍讀取敏感單據。</summary>
    internal int ReconciliationReads { get; private set; }
    /// <summary>取得本替身成功寫入的核銷軌跡數。</summary>
    internal int AuditCount { get; private set; }
    /// <summary>取得核銷軌跡所記錄的實際操作者。</summary>
    internal Guid AuditActor { get; private set; }
    /// <summary>取得核銷軌跡的固定事件時間。</summary>
    internal DateTimeOffset AuditAt { get; private set; }

    /// <summary>檢查前單歸屬及已付款狀態，並原子保留整個教會與會友的唯一原單。</summary>
    public Task<OfferingCardOrder> PrepareCardAsync(OfferingCardOrder candidate, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var existing = _cards.SingleOrDefault(row => row.ChurchId == candidate.ChurchId &&
                row.ContactId == candidate.ContactId && row.PreviousSettledDraftId == candidate.PreviousSettledDraftId);
            if (existing is not null)
                return Task.FromResult(existing);

            if (candidate.PreviousSettledDraftId is Guid source && !_cards.Any(row =>
                row.DraftId == source && row.ChurchId == candidate.ChurchId &&
                row.ContactId == candidate.ContactId && row.State == OfferingCardState.Paid))
                throw new OfferingIntentConflictException();

            var saved = Copy(candidate, OfferingCardState.Prepared, "1");
            _cards.Add(saved);
            return Task.FromResult(saved);
        }
    }

    /// <summary>僅以單一教會及會友下的原單主鍵讀取，不因 GUID 相符跨越授權邊界。</summary>
    public Task<OfferingCardOrder?> FindCardByDraftAsync(OfferingActor actor, Guid draftId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
            return Task.FromResult<OfferingCardOrder?>(_cards.SingleOrDefault(row => row.DraftId == draftId &&
                row.ChurchId == actor.ChurchId && row.ContactId == actor.ContactId));
    }

    /// <summary>按已驗證的教會、商店與原訂單號定位付款；外教會同號不匹配。</summary>
    public Task<OfferingCardOrder?> FindCardByOrderAsync(Guid churchId, string merchantProfile,
        string orderNumber, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
            return Task.FromResult<OfferingCardOrder?>(_cards.SingleOrDefault(row => row.ChurchId == churchId &&
                row.MerchantProfile == merchantProfile && row.OrderNumber == orderNumber));
    }

    /// <summary>比對同一列版本後取得唯一送出權，轉成未知狀態並更新版本。</summary>
    public Task<OfferingCardOrder?> TryBeginCardAsync(OfferingCardOrder expected, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var index = _cards.FindIndex(row => row.DraftId == expected.DraftId && row.Version == expected.Version &&
                row.State == OfferingCardState.Prepared);
            if (index < 0) return Task.FromResult<OfferingCardOrder?>(null);
            _cards[index] = Copy(expected, OfferingCardState.Unknown, "2");
            return Task.FromResult<OfferingCardOrder?>(_cards[index]);
        }
    }

    /// <summary>在測試控制的位置等待重播，隨後以版本與訂單唯一鍵模擬一次交易。</summary>
    public async Task<bool> TryConfirmCardAsync(OfferingCardOrder expected, DateTimeOffset paidAt,
        CancellationToken cancellationToken)
    {
        if (BeforeConfirm is { } before) await before();
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var index = _cards.FindIndex(row => row.DraftId == expected.DraftId && row.Version == expected.Version &&
                row.State == OfferingCardState.Unknown);
            if (index < 0 || !_paidFees.Add(expected.OrderNumber)) return false;
            CreateFee(expected.ChurchId, expected.ContactId, expected.CategoryId, expected.Amount);
            _cards[index] = Copy(expected, OfferingCardState.Paid, "3");
            return true;
        }
    }

    /// <summary>模擬即時財務權限及同一現金事件的一筆正式收費列。</summary>
    public Task<Guid?> RecordCashAsync(OfferingCashEntry entry, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Access != OfferingAccess.Finance) return Task.FromResult<Guid?>(null);
        lock (_gate)
        {
            var identity = (entry.Actor.ChurchId, entry.DelegationId);
            if (CashEntries.TryGetValue(identity, out var saved))
            {
                var previous = saved.Entry;
                if (previous.Actor.ContactId != entry.Actor.ContactId ||
                    previous.DonorContactId != entry.DonorContactId || previous.CategoryId != entry.CategoryId ||
                    previous.Amount != entry.Amount || previous.Method != entry.Method || previous.Note != entry.Note)
                    throw new InvalidOperationException("Conflicting cash delegation.");

                return Task.FromResult<Guid?>(saved.FeeId);
            }

            var feeId = CreateFee(entry.Actor.ChurchId, entry.DonorContactId, entry.CategoryId, entry.Amount);
            CashEntries.Add(identity, (entry, feeId));
            return Task.FromResult<Guid?>(feeId);
        }
    }

    /// <summary>讀取案例設定的即時角色；核心必須在資料發布之前再次取值。</summary>
    public Task<OfferingAccess> ReadAccessAsync(OfferingActor actor, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Access);
    }

    /// <summary>只返回本教會正式收費列；保留讀取次數以驗證未授權時是否提前終止。</summary>
    public Task<OfferingFeeForReconciliation?> FindFeeForReconciliationAsync(OfferingActor actor, Guid feeId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            ReconciliationReads++;
            return Task.FromResult(Fees.TryGetValue(feeId, out var fee) && fee.ChurchId == actor.ChurchId ? fee : null);
        }
    }

    /// <summary>同一測試交易重新確認權限及版本，保存結果和操作者軌跡。</summary>
    public Task<OfferingReconciliation> TryReconcileAsync(OfferingActor actor, OfferingFeeForReconciliation expected,
        DateTimeOffset reconciledAt, CancellationToken cancellationToken)
    {
        BeforeReconcile?.Invoke();
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (Access != OfferingAccess.Finance) return Task.FromResult(OfferingReconciliation.Forbidden);
            if (!Fees.TryGetValue(expected.FeeId, out var row) || row.ChurchId != actor.ChurchId)
                return Task.FromResult(OfferingReconciliation.NotFound);
            if (row.IsReconciled) return Task.FromResult(OfferingReconciliation.AlreadyReconciled);
            if (row.Version != expected.Version) return Task.FromResult(OfferingReconciliation.Conflict);
            Fees[row.FeeId] = new OfferingFeeForReconciliation(row.FeeId, row.ChurchId, true, "2");
            if (_receiptSources.TryGetValue(row.FeeId, out var original))
                Rows.Add(original with { ReconciledAt = reconciledAt });
            AuditCount++;
            AuditActor = actor.ContactId;
            AuditAt = reconciledAt;
            return Task.FromResult(OfferingReconciliation.Reconciled);
        }
    }

    /// <summary>複製本教會時間範圍內的已核銷資料，並執行測試指定的查詢後故障。</summary>
    public Task<IReadOnlyList<OfferingReceiptRow>> ReadReconciledFeesAsync(OfferingActor actor,
        DateTimeOffset fromInclusiveUtc, DateTimeOffset beforeExclusiveUtc, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var rows = Rows.Where(row => row.ChurchId == actor.ChurchId &&
            row.ReconciledAt >= fromInclusiveUtc && row.ReconciledAt < beforeExclusiveUtc).ToArray();
        AfterRows?.Invoke();
        return Task.FromResult<IReadOnlyList<OfferingReceiptRow>>(rows);
    }

    /// <summary>以當次測試交易持有的原會友、類別及金額建立唯一收費列，核銷時才加入收據。</summary>
    private Guid CreateFee(Guid churchId, Guid contactId, Guid categoryId, decimal amount)
    {
        var id = Guid.NewGuid();
        Fees.Add(id, new OfferingFeeForReconciliation(id, churchId, false, "1"));
        _receiptSources.Add(id, new OfferingReceiptRow(id, churchId, contactId, categoryId, amount, default));
        return id;
    }

    /// <summary>複製既有教會、會友及原號；只允許測試交易更新狀態與版本。</summary>
    private static OfferingCardOrder Copy(OfferingCardOrder row, OfferingCardState state, string version)
        => new(row.DraftId, row.ChurchId, row.ContactId, row.CategoryId, row.Amount, row.Note,
            row.MerchantProfile, row.OrderNumber, state, version, row.PreviousSettledDraftId);
}
