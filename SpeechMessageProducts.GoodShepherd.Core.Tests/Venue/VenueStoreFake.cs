/*
 * 檔案整體說明
 *
 * 目的與定位：G3-2 離線測試的單一借用權威替身，用來模擬資料庫交易及版本競爭，而非供應產品資料。
 *
 * 主要功能與流程：以正式案件索引、本人重送索引與教會／資源／半小時唯一鍵維護合成快照。候選先完整
 * 進行檢查，受控故障後不發布任何列；異租戶同時段可並行。決定時比對舊快照、同案綁定與當前簽核人。
 *
 * 使用邊界與維護：有限字典與集合由單一測試擁有，在同個同步區段發布。沒有網路、Dataverse、快取、
 * 計時器或使用者 Session。測試等待所有 Task 後釋放替身，以獨立數量、鍵、事件與意圖驗證業務契約。
 */
using SpeechMessageProducts.GoodShepherd.Core.Calendar;
using SpeechMessageProducts.GoodShepherd.Core.Venue;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Venue;

/// <summary>只在測試範圍提供合成權威交易、占用狀態與故障注入。</summary>
internal sealed class VenueStoreFake : IVenueBookingStore
{
    private readonly object _gate = new();
    private readonly Dictionary<(Guid Tenant, Guid Booking), VenueBookingSnapshot> _bookings = [];
    private readonly Dictionary<(VenueActor Actor, Guid Request), Guid> _requests = [];
    private readonly Dictionary<(Guid Tenant, Guid Resource, SlotKey Slot), Guid> _locks = [];
    private readonly HashSet<(Guid Tenant, Guid Resource, SlotKey Slot)> _calendar = [];
    private readonly List<VenueIntent> _intents = [];

    /// <summary>本測試 owner 專用正式組織識別，與其他測試的場地儲存隔離。</summary>
    internal Guid OrganizationId { get; } = Guid.NewGuid();

    /// <summary>注入外教會投影範圍，供決定性測試確認沒有預約、時格或投影發行。</summary>
    internal CalendarScope? CalendarScopeOverride { get; set; }

    /// <summary>允許處理測試 F9 決定的唯一模擬同工。</summary>
    internal Guid ApproverContactId { get; } = Guid.NewGuid();

    /// <summary>同教會有權管理原系列的合成同工。</summary>
    internal Guid RevokerContactId { get; } = Guid.NewGuid();

    /// <summary>注入預檢通過後、CAS 之前撤回管理權的故障。</summary>
    internal bool RevokeManagerAtCommit { get; set; }

    /// <summary>在候選生成第一格後注入故障，權威不得有部分照寫的結果。</summary>
    internal bool FailCreateAfterFirstSlot { get; set; }

    /// <summary>模擬在唯讀預檢和資料庫提交之間撤銷簽核權限。</summary>
    internal bool RevokeApproverAtCommit { get; set; }

    /// <summary>測試設定的任一側半小時緩衝格數。</summary>
    internal int BufferSlots { get; set; }

    /// <summary>模擬權威判定為免簽的資源或該資源負責人。</summary>
    internal bool NeedsApproval { get; set; } = true;

    /// <summary>模擬建立衝突後的查詢受到撤權。</summary>
    internal bool WithholdOccupancy { get; set; }

    /// <summary>模擬權威違反唯一索引契約，重複回傳同一占用鍵。</summary>
    internal bool DuplicateOccupancy { get; set; }

    /// <summary>在並行處理排空後驗證目前合成時段鎖數。</summary>
    internal int LockCount { get { lock (_gate) return _locks.Count; } }

    /// <summary>在並行處理排空後驗證目前合成預約數。</summary>
    internal int BookingCount { get { lock (_gate) return _bookings.Count; } }

    /// <summary>只交回測試操作專用的意圖快照，不共用內部變動集合。</summary>
    internal VenueIntent[] Intents { get { lock (_gate) return _intents.ToArray(); } }

    /// <summary>加入同教會同資源的另一權威來源，模擬直接建立的主日或行事曆活動。</summary>
    internal void AddCalendarSlot(Guid tenant, Guid resource, SlotKey slot)
    {
        lock (_gate)
            _calendar.Add((tenant, resource, slot));
    }

    /// <summary>每個已驗證測試範圍各有一筆相同值的合成政策；此替身沒有外部角色來源。</summary>
    public Task<VenueResourcePolicy?> ReadPolicyAsync(VenueActor actor, Guid resourceId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var scope = CalendarScopeOverride ?? new CalendarScope(OrganizationId, actor.TenantId, actor.ContactId, "Asia/Taipei");
        return Task.FromResult<VenueResourcePolicy?>(new VenueResourcePolicy(actor.TenantId, resourceId, 1,
            NeedsApproval, 72, BufferSlots, BufferSlots, 20, 5, scope));
    }

    /// <summary>僅按指定教會、同工及請求鍵讀回原案件。</summary>
    public Task<VenueBookingSnapshot?> ReadByRequestAsync(VenueActor actor, Guid requestKey, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            return Task.FromResult(_requests.TryGetValue((actor, requestKey), out var bookingId)
                ? _bookings[(actor.TenantId, bookingId)] : null);
        }
    }

    /// <summary>資料讀回只依完整教會及正式案件鍵，結果是不可變快照。</summary>
    public Task<VenueBookingSnapshot?> ReadAsync(Guid tenantId, Guid bookingId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
            return Task.FromResult(_bookings.TryGetValue((tenantId, bookingId), out var snapshot) ? snapshot : null);
    }

    /// <summary>完成合成唯一性檢查、故障注入及資料投影後才在同一測試臨界區提交。</summary>
    public Task<VenueStoreCreateResult> TryCreateAsync(VenueCreateCandidate candidate, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var booking = candidate.Booking;
        var actor = new VenueActor(booking.TenantId, booking.ApplicantContactId);
        lock (_gate)
        {
            if (_requests.TryGetValue((actor, booking.RequestKey), out var existing))
                return Task.FromResult(new VenueStoreCreateResult(VenueBookingOutcome.Existing, _bookings[(booking.TenantId, existing)]));

            var candidateLocks = new List<(Guid Tenant, Guid Resource, SlotKey Slot)>(candidate.Slots.Count);
            foreach (var slot in candidate.Slots)
            {
                var key = (booking.TenantId, booking.ResourceId, slot);
                if (_locks.ContainsKey(key) || _calendar.Contains(key))
                    return Task.FromResult(new VenueStoreCreateResult(VenueBookingOutcome.Conflict));
                if (FailCreateAfterFirstSlot && candidateLocks.Count == 1)
                    throw new IOException("Synthetic transactional failure after staging one slot.");

                candidateLocks.Add(key);
            }

            cancellationToken.ThrowIfCancellationRequested();
            _bookings.Add((booking.TenantId, booking.BookingId), booking);
            _requests.Add((actor, booking.RequestKey), booking.BookingId);
            foreach (var entry in candidateLocks)
                _locks.Add(entry, booking.BookingId);

            _intents.AddRange(candidate.Intents);
            return Task.FromResult(new VenueStoreCreateResult(VenueBookingOutcome.Created, booking));
        }
    }

    /// <summary>回傳同範圍的有界占用鍵，行事曆和鎖各為獨立來源並投影成每格占用狀態。</summary>
    public Task<IReadOnlyList<SlotKey>?> ReadOccupiedSlotsAsync(VenueActor actor, Guid resourceId, DateTimeOffset fromInclusive,
        DateTimeOffset toExclusive, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (WithholdOccupancy)
            return Task.FromResult<IReadOnlyList<SlotKey>?>(null);

        var start = SlotKey.FromInstant(fromInclusive).Value;
        var end = SlotKey.FromInstant(toExclusive).Value;
        lock (_gate)
        {
            var occupied = new HashSet<SlotKey>();
            foreach (var entry in _locks.Keys.Concat(_calendar))
            {
                if (entry.Tenant == actor.TenantId && entry.Resource == resourceId &&
                    StringComparer.Ordinal.Compare(entry.Slot.Value, start) >= 0 &&
                    StringComparer.Ordinal.Compare(entry.Slot.Value, end) < 0)
                    occupied.Add(entry.Slot);
            }

            var keys = occupied.ToList();
            if (DuplicateOccupancy && keys.Count > 0)
                keys.Add(keys[0]);
            return Task.FromResult<IReadOnlyList<SlotKey>?>(keys.AsReadOnly());
        }
    }

    /// <summary>模擬同案的即時讀取授權，交權威交易前允許另外注入撤權。</summary>
    public Task<bool> CanApproveAsync(VenueApprovalEvent approval, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
            return Task.FromResult(_bookings.TryGetValue((approval.TenantId, approval.BookingId), out var booking) &&
                MatchesDecision(approval, booking));
    }

    /// <summary>只允許權威指定的合成管理員撤銷屬同教會的原案，沒完成真的組織授權。</summary>
    public Task<bool> CanRevokeAsync(VenueActor actor, VenueBookingSnapshot booking, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(actor.TenantId == booking.TenantId && actor.ContactId == RevokerContactId);
    }

    /// <summary>以原案、當前版本及合成權限執行原子變更，同交易精確釋放原案自己的鎖與加入意圖。</summary>
    public Task<VenueMutationOutcome> TryMutateAsync(VenueMutation mutation, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var key = (mutation.Expected.TenantId, mutation.Expected.BookingId);
        lock (_gate)
        {
            if (!_bookings.TryGetValue(key, out var current))
                return Task.FromResult(VenueMutationOutcome.NotFound);
            if (current != mutation.Expected)
                return Task.FromResult(VenueMutationOutcome.Stale);
            if (mutation.Kind is VenueMutationKind.Approve or VenueMutationKind.Reject &&
                (RevokeApproverAtCommit || mutation.Approval is not { } approval || !MatchesDecision(approval, current)))
                return Task.FromResult(VenueMutationOutcome.Forbidden);
            if (mutation.Kind == VenueMutationKind.Cancel &&
                mutation.Actor != new VenueActor(current.TenantId, current.ApplicantContactId))
                return Task.FromResult(VenueMutationOutcome.Forbidden);
            if (mutation.Kind == VenueMutationKind.Revoke && (RevokeManagerAtCommit ||
                mutation.Actor != new VenueActor(current.TenantId, RevokerContactId)))
                return Task.FromResult(VenueMutationOutcome.Forbidden);
            if (mutation.Kind is VenueMutationKind.BindApproval or VenueMutationKind.Approve or VenueMutationKind.Reject &&
                mutation.AtUtc >= current.HoldExpiresAtUtc)
                return Task.FromResult(VenueMutationOutcome.Expired);
            if (mutation.Kind == VenueMutationKind.Expire && mutation.AtUtc < current.HoldExpiresAtUtc)
                return Task.FromResult(VenueMutationOutcome.NotDue);
            if (mutation.Next.Version != current.Version + 1 || mutation.Next.BookingId != current.BookingId ||
                mutation.Next.TenantId != current.TenantId || mutation.Next.ResourceId != current.ResourceId)
                throw new InvalidOperationException("A synthetic venue transition did not match its original record.");

            if (mutation.Kind is VenueMutationKind.Reject or VenueMutationKind.Cancel or VenueMutationKind.Expire or VenueMutationKind.Revoke)
            {
                var ownedLocks = _locks.Where(entry => entry.Key.Tenant == current.TenantId &&
                    entry.Key.Resource == current.ResourceId && entry.Value == current.BookingId)
                    .Select(entry => entry.Key).ToArray();

                foreach (var owned in ownedLocks)
                    _locks.Remove(owned);
            }

            _bookings[key] = mutation.Next;
            _intents.AddRange(mutation.Intents);
            return Task.FromResult(VenueMutationOutcome.Applied);
        }
    }

    /// <summary>確認合成案件當前綁定與同案合格同工，涵蓋原決定結案重送，避免僅以是否登入取得權限。</summary>
    private bool MatchesDecision(VenueApprovalEvent approval, VenueBookingSnapshot booking) =>
        approval.TenantId == booking.TenantId &&
        approval.BookingId == booking.BookingId && approval.ApprovalId == booking.ApprovalId &&
        approval.ExpectedVersion == booking.ApprovalVersion && approval.ApproverContactId == ApproverContactId;
}
