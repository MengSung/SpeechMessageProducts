/*
 * 檔案整體說明
 *
 * 目的與定位：G3-2 場地與資源申請、本人取消及簽核領域服務。Web 先辨識同教會與同工，F9 先解析實際
 * 審核事件，資料層於操作中再核對資源、版本、申請人及簽核權限。
 *
 * 主要功能與流程：檢查時間、場長與用途，按原請求鍵讀回；新案採用權威配置，建立唯一識別並原子提交時段、
 * 狀態及發送意圖。簽核事件需符合原綁定版本與 ID，拒絕過期或撤回的卡片。本人取消及駁回使用原案 CAS 與精確鎖釋放。
 *
 * 使用邊界與維護：只有已授權的離散快照與有限建議交給使用端，服務不擁有連線、Session、快取或背景作業。
 * 實際交易、F4 與 Calendar 意圖由權威透過單案有界 I/O 維護；註冊失效、取消與逾時不可盲寫新案或假報提交。
 */
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Calendar;
using SpeechMessageProducts.GoodShepherd.Core.Rules;

namespace SpeechMessageProducts.GoodShepherd.Core.Venue;

/// <summary>只保留權威服務與時鐘依賴，所有申請、簽核、公開集合及 CAS 候選皆屬當次操作。</summary>
public sealed class VenueBookingService
{
    private const int MaximumPurposeLength = 200;
    private readonly IVenueBookingStore _store;
    private readonly SlotLockWriter _locks;
    private readonly Func<DateTimeOffset> _utcNow;

    /// <summary>借用權威資料層與可注入的主機時鐘，依賴的關閉及排空責任仍由主機持有。</summary>
    public VenueBookingService(IVenueBookingStore store, Func<DateTimeOffset> utcNow)
    {
        _store = store;
        _locks = new SlotLockWriter(store);
        _utcNow = utcNow;
    }

    /// <summary>
    /// 核對完整教會及同工、場地政策、時間範圍與請求唯一鍵。完整提交或讀到原真實案例才回傳快照；
    /// 衝突只公開催權資源的有限空檔，任何資料層故障由呼叫端保留原請求鍵診斷。
    /// </summary>
    public async Task<VenueBookingResult> CreateAsync(VenueActor actor, VenueBookingRequest request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (actor.TenantId == Guid.Empty || actor.ContactId == Guid.Empty ||
            request is null || request.RequestKey == Guid.Empty || request.ResourceId == Guid.Empty ||
            request.Purpose is { Length: > MaximumPurposeLength } || request.Attendance <= 0 || request.Quantity <= 0 ||
            !SlotKey.IsValidSeries(request.StartsAt, request.EndsAt, request.WeeklyOccurrences) ||
            !SlotKey.TryNormalize(request.StartsAt, out var start) || !SlotKey.TryNormalize(request.EndsAt, out var end))
            return Result(VenueBookingOutcome.Invalid);

        var existing = await _store.ReadByRequestAsync(actor, request.RequestKey, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
            return CheckExisting(actor, request, existing);

        var now = _utcNow().ToUniversalTime();
        if (start <= now)
            return Result(VenueBookingOutcome.Invalid);

        var policy = await _store.ReadPolicyAsync(actor, request.ResourceId, cancellationToken).ConfigureAwait(false);
        if (policy is null)
            return Result(VenueBookingOutcome.NotFound);
        if (policy.TenantId != actor.TenantId || policy.ResourceId != request.ResourceId || policy.Version <= 0 ||
            policy.HoldHours is <= 0 or > 168 || policy.BeforeSlots is < 0 or > 8 || policy.AfterSlots is < 0 or > 8 ||
            policy.MaximumAttendance <= 0 || policy.MaximumQuantity <= 0 || !MatchesCalendarScope(policy.CalendarScope, actor))
            throw new InvalidOperationException("A venue policy did not match the requested scope or limits.");
        if (request.Attendance > policy.MaximumAttendance || request.Quantity > policy.MaximumQuantity)
            return Result(VenueBookingOutcome.Invalid);

        // 權威資料層以整秒保存建立時間；在交易前正規化，避免實際回讀精度差異被誤判成未知提交。
        var createdAt = new DateTimeOffset(now.Ticks - now.Ticks % TimeSpan.TicksPerSecond, TimeSpan.Zero);
        var cutoff = createdAt.AddHours(policy.HoldHours);
        var booking = new VenueBookingSnapshot(actor.TenantId, Guid.NewGuid(), actor.ContactId, request.RequestKey,
            request.ResourceId, start, end, createdAt, start < cutoff ? start.ToUniversalTime() : cutoff, 1,
            policy.NeedsApproval ? VenueBookingState.Pending : VenueBookingState.Approved, null, null, 0)
        {
            Purpose = request.Purpose,
            Attendance = request.Attendance,
            Quantity = request.Quantity,
            WeeklyOccurrences = request.WeeklyOccurrences,
            CalendarScope = policy.CalendarScope,
        };
        var commit = await _locks.TryWriteAsync(booking, policy, CreateIntents(booking), cancellationToken)
            .ConfigureAwait(false);
        switch (commit.Outcome)
        {
            case VenueBookingOutcome.Created:
                if (commit.Booking != booking)
                    throw new InvalidOperationException("The committed venue booking does not match its requested snapshot.");

                return Result(VenueBookingOutcome.Created, booking);
            case VenueBookingOutcome.Existing:
                return CheckExisting(actor, request, commit.Booking ??
                    throw new InvalidOperationException("An existing venue booking result has no snapshot."));
            case VenueBookingOutcome.Conflict:
                if (commit.Booking is not null)
                    throw new InvalidOperationException("A venue conflict returned a booking outside its response contract.");

                var alternatives = await _locks.FindAlternativesAsync(booking, policy, _utcNow().ToUniversalTime(),
                    cancellationToken).ConfigureAwait(false);
                return new VenueBookingResult(VenueBookingOutcome.Conflict, null, alternatives);
            case VenueBookingOutcome.Invalid:
            case VenueBookingOutcome.NotFound:
                return Result(commit.Outcome);
            default:
                throw new InvalidOperationException("The authoritative venue create result is invalid.");
        }
    }

    /// <summary>只回傳同教會、同案並且屬於本次已驗同工的資料。另一個同工無法靠案件鍵讀對方預約。</summary>
    public async Task<VenueBookingSnapshot?> GetMineAsync(VenueActor actor, Guid bookingId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (actor.ContactId == Guid.Empty)
            return null;

        var booking = await ReadScopedAsync(_store, actor.TenantId, bookingId, cancellationToken).ConfigureAwait(false);
        return booking?.ApplicantContactId == actor.ContactId ? booking : null;
    }

    /// <summary>本人取消只作用於當前原案版本，與舊 F9 決定、逾期或其他取消競爭時由權威原子決定。</summary>
    public async Task<VenueMutationOutcome> CancelAsync(VenueActor actor, Guid bookingId, long expectedVersion,
        CancellationToken cancellationToken)
    {
        if (expectedVersion <= 0)
            return VenueMutationOutcome.Invalid;

        var booking = await GetMineAsync(actor, bookingId, cancellationToken).ConfigureAwait(false);
        if (booking is null)
            return VenueMutationOutcome.NotFound;
        // 結案版本只比對原取消前一版，讓回應遺失的重送確認同一取消，不生第二次釋放意圖。
        if (booking.State == VenueBookingState.Cancelled && booking.Version - 1 == expectedVersion)
            return VenueMutationOutcome.AlreadyProcessed;
        if (booking.Version != expectedVersion || booking.State is not (VenueBookingState.Pending or VenueBookingState.Approved))
            return VenueMutationOutcome.Stale;

        var next = booking with { State = VenueBookingState.Cancelled, Version = checked(booking.Version + 1) };
        var calendar = booking.State == VenueBookingState.Approved ? OneIntent(next, VenueIntentKind.RemoveCalendar) : [];
        return await _store.TryMutateAsync(new VenueMutation(booking, next, VenueMutationKind.Cancel,
            _utcNow().ToUniversalTime(), actor, null, calendar), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>只允許目前擁有同場地管理權的已驗同工撤銷原案，原子釋放全系列並撤回原日曆投影。</summary>
    public async Task<VenueMutationOutcome> RevokeAsync(VenueActor actor, Guid bookingId, long expectedVersion,
        CancellationToken cancellationToken)
    {
        if (actor.ContactId == Guid.Empty || expectedVersion <= 0)
            return VenueMutationOutcome.Invalid;

        var booking = await ReadScopedAsync(_store, actor.TenantId, bookingId, cancellationToken).ConfigureAwait(false);
        if (booking is null)
            return VenueMutationOutcome.NotFound;
        if (!await _store.CanRevokeAsync(actor, booking, cancellationToken).ConfigureAwait(false))
            return VenueMutationOutcome.Forbidden;
        if (booking.State == VenueBookingState.Revoked && booking.Version - 1 == expectedVersion)
            return VenueMutationOutcome.AlreadyProcessed;
        if (booking.Version != expectedVersion || booking.State is not (VenueBookingState.Pending or VenueBookingState.Approved))
            return VenueMutationOutcome.Stale;

        var next = booking with { State = VenueBookingState.Revoked, Version = checked(booking.Version + 1) };
        var calendar = booking.State == VenueBookingState.Approved ? OneIntent(next, VenueIntentKind.RemoveCalendar) : [];
        return await _store.TryMutateAsync(new VenueMutation(booking, next, VenueMutationKind.Revoke,
            _utcNow().ToUniversalTime(), actor, null, calendar), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>綁定權威建立的當前 F9 審核身分，要求原案版本且仍未逾期，並回應同一綁定的精確重送。</summary>
    public async Task<VenueMutationOutcome> BindApprovalAsync(Guid tenantId, Guid bookingId, Guid approvalId, long expectedVersion,
        CancellationToken cancellationToken)
    {
        if (approvalId == Guid.Empty || expectedVersion <= 0)
            return VenueMutationOutcome.Invalid;

        var booking = await ReadScopedAsync(_store, tenantId, bookingId, cancellationToken).ConfigureAwait(false);
        if (booking is null)
            return VenueMutationOutcome.NotFound;
        if (booking.State != VenueBookingState.Pending)
            return VenueMutationOutcome.Stale;
        var now = _utcNow().ToUniversalTime();
        if (now >= booking.HoldExpiresAtUtc)
            return VenueMutationOutcome.Expired;
        if (booking.ApprovalId == approvalId && booking.ApprovalVersion - 1 == expectedVersion)
            return VenueMutationOutcome.AlreadyProcessed;
        if (booking.ApprovalId.HasValue || booking.SupersededApprovalId == approvalId || booking.Version != expectedVersion)
            return VenueMutationOutcome.Stale;

        var boundVersion = checked(booking.Version + 1);
        var next = booking with { ApprovalId = approvalId, ApprovalVersion = boundVersion, Version = boundVersion };
        return await _store.TryMutateAsync(new VenueMutation(booking, next, VenueMutationKind.BindApproval, now,
            null, null, []), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>供 F9 進入自身 CAS 前唯讀預檢，檢查原案、事件版本及當前簽核人，結果不代替寫入交易授權。</summary>
    public async Task<VenueMutationOutcome> ValidateApprovalAsync(VenueApprovalEvent approval, CancellationToken cancellationToken)
    {
        var (outcome, _) = await ReadApprovalAsync(approval, _utcNow().ToUniversalTime(), cancellationToken)
            .ConfigureAwait(false);
        return outcome;
    }

    /// <summary>以已持久化 F9 決定套用同案原子操作，交易內再確認即時授權及期限，避免撤權後寫入或重複送達。</summary>
    public async Task<VenueMutationOutcome> ApplyApprovalAsync(VenueApprovalEvent approval, CancellationToken cancellationToken)
    {
        var (outcome, booking) = await ReadApprovalAsync(approval, _utcNow().ToUniversalTime(), cancellationToken)
            .ConfigureAwait(false);
        if (outcome != VenueMutationOutcome.Ready || booking is null)
            return outcome;

        var now = _utcNow().ToUniversalTime();
        if (now >= booking.HoldExpiresAtUtc)
            return VenueMutationOutcome.Expired;
        var next = booking with
        {
            State = approval.Approve ? VenueBookingState.Approved : VenueBookingState.Rejected,
            Version = checked(booking.Version + 1),
        };
        return await _store.TryMutateAsync(new VenueMutation(booking, next,
            approval.Approve ? VenueMutationKind.Approve : VenueMutationKind.Reject, now, null, approval,
            approval.Approve ? OneIntent(next, VenueIntentKind.UpsertCalendar) : []), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>讀取已驗租戶的唯一案件，資料層投影若含錯誤範圍或缺少正式識別則關閉並交宿主診斷。</summary>
    internal static async Task<VenueBookingSnapshot?> ReadScopedAsync(IVenueBookingStore store, Guid tenantId, Guid bookingId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (tenantId == Guid.Empty || bookingId == Guid.Empty)
            return null;

        var booking = await store.ReadAsync(tenantId, bookingId, cancellationToken).ConfigureAwait(false);
        if (booking is not null && (booking.TenantId != tenantId || booking.BookingId != bookingId || !HasIdentity(booking)))
            throw new InvalidOperationException("The authoritative venue booking did not match the requested scope.");

        return booking;
    }

    /// <summary>產生交給同原案權威交易的單筆唯讀意圖，不從呼叫資料選接收者或目的地。</summary>
    internal static IReadOnlyList<VenueIntent> OneIntent(VenueBookingSnapshot booking, VenueIntentKind kind) =>
        Array.AsReadOnly(new[] { Intent(booking, kind) });

    /// <summary>以原案版本建構固定意圖，行事曆異動附每次場次的正式來源，不攜帶借用目的或通知收件人。</summary>
    internal static VenueIntent Intent(VenueBookingSnapshot booking, VenueIntentKind kind)
    {
        var intent = new VenueIntent(kind, booking.TenantId, booking.BookingId, booking.Version);
        if (kind is not (VenueIntentKind.UpsertCalendar or VenueIntentKind.RemoveCalendar) || booking.CalendarScope is not { } scope)
            return intent;

        if (!MatchesCalendarScope(scope, new VenueActor(booking.TenantId, booking.ApplicantContactId)))
            throw new InvalidOperationException("The original venue booking calendar scope is invalid.");

        var occurrences = booking.ReadOccurrences();
        var changes = new CalendarEventChange[occurrences.Count];
        var state = kind == VenueIntentKind.UpsertCalendar ? CalendarEventStatus.Scheduled : CalendarEventStatus.Cancelled;
        for (int index = 0; index < changes.Length; index++)
        {
            var occurrence = occurrences[index];
            var id = DeterministicGuid.Create("goodshepherd.venue.calendar-occurrence", scope.OrganizationId,
                scope.ChurchId, booking.BookingId, occurrence.Ordinal);
            changes[index] = new CalendarEventChange(scope, new CalendarSource(CalendarSourceKind.VenueBooking, id),
                CalendarEventType.Venue, CalendarAudience.Self, "場地借用",
                new LocalDateTimeOfChurch(occurrence.StartsAt.DateTime, scope.IanaTimeZoneId),
                new LocalDateTimeOfChurch(occurrence.EndsAt.DateTime, scope.IanaTimeZoneId), booking.Version, state);
        }
        return intent with { CalendarChanges = Array.AsReadOnly(changes) };
    }

    /// <summary>確認權威的原組織、教會及申請人；本包時格使用核定臺北時區，其他來源不能替換原意圖。</summary>
    private static bool MatchesCalendarScope(CalendarScope scope, VenueActor actor) =>
        scope.OrganizationId != Guid.Empty && scope.ChurchId == actor.TenantId && scope.ContactId == actor.ContactId &&
        string.Equals(scope.IanaTimeZoneId, "Asia/Taipei", StringComparison.Ordinal);

    /// <summary>確認資料層既有結果屬同一申請人，然後比較所有可改變業務意義的欄位。</summary>
    private static VenueBookingResult CheckExisting(VenueActor actor, VenueBookingRequest request, VenueBookingSnapshot existing)
    {
        if (existing.TenantId != actor.TenantId || existing.ApplicantContactId != actor.ContactId ||
            existing.RequestKey != request.RequestKey || !HasIdentity(existing))
            throw new InvalidOperationException("The existing venue booking response did not match the request identity.");

        return existing.ResourceId == request.ResourceId && existing.StartsAt == request.StartsAt &&
            existing.EndsAt == request.EndsAt && string.Equals(existing.Purpose, request.Purpose, StringComparison.Ordinal) &&
            existing.Attendance == request.Attendance && existing.Quantity == request.Quantity &&
            existing.WeeklyOccurrences == request.WeeklyOccurrences
            ? Result(VenueBookingOutcome.Existing, existing)
            : Result(VenueBookingOutcome.Invalid);
    }

    /// <summary>核對需要權威正式識別的最小不變條件，空 GUID 或非正版本不能公開或提交 CAS。</summary>
    private static bool HasIdentity(VenueBookingSnapshot booking) =>
        booking.BookingId != Guid.Empty && booking.ApplicantContactId != Guid.Empty && booking.RequestKey != Guid.Empty &&
        booking.ResourceId != Guid.Empty && booking.Version > 0 &&
        SlotKey.IsValidSeries(booking.StartsAt, booking.EndsAt, booking.WeeklyOccurrences);

    /// <summary>以固定種類建立同一交易的意圖；已免簽僅寫行事曆，未屆窗口的排程才建立。</summary>
    private static IReadOnlyList<VenueIntent> CreateIntents(VenueBookingSnapshot booking)
    {
        if (booking.State == VenueBookingState.Approved)
            return OneIntent(booking, VenueIntentKind.UpsertCalendar);

        var intents = new List<VenueIntent>(4)
        {
            Intent(booking, VenueIntentKind.OpenApproval),
            Intent(booking, VenueIntentKind.ScheduleExpiry),
        };
        if (booking.HoldExpiresAtUtc > booking.CreatedAtUtc.AddHours(24))
            intents.Add(Intent(booking, VenueIntentKind.ScheduleReminder));
        if (booking.HoldExpiresAtUtc > booking.CreatedAtUtc.AddHours(48))
            intents.Add(Intent(booking, VenueIntentKind.ScheduleEscalation));

        return intents.AsReadOnly();
    }

    /// <summary>無建議的結果使用空唯讀集合，失敗分類不得帶入其他案件。</summary>
    private static VenueBookingResult Result(VenueBookingOutcome outcome, VenueBookingSnapshot? booking = null) =>
        new(outcome, booking, Array.Empty<VenueAlternative>());

    /// <summary>讀取當前精確 F9 綁定及同工權限，僅 Ready 可把已分離的快照交給後續 CAS。</summary>
    private async Task<(VenueMutationOutcome Outcome, VenueBookingSnapshot? Booking)> ReadApprovalAsync(VenueApprovalEvent approval,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (approval.ApprovalId == Guid.Empty || approval.ApproverContactId == Guid.Empty || approval.ExpectedVersion <= 0)
            return (VenueMutationOutcome.Invalid, null);

        var booking = await ReadScopedAsync(_store, approval.TenantId, approval.BookingId, cancellationToken).ConfigureAwait(false);
        if (booking is null)
            return (VenueMutationOutcome.NotFound, null);
        if (booking.ApprovalId != approval.ApprovalId || booking.ApprovalVersion != approval.ExpectedVersion)
            return (VenueMutationOutcome.Stale, null);
        if (!await _store.CanApproveAsync(approval, cancellationToken).ConfigureAwait(false))
            return (VenueMutationOutcome.Forbidden, null);

        var finalState = approval.Approve ? VenueBookingState.Approved : VenueBookingState.Rejected;
        if (booking.State == finalState)
            return (VenueMutationOutcome.AlreadyProcessed, null);
        if (booking.State == VenueBookingState.Expired || booking.State == VenueBookingState.Pending && now >= booking.HoldExpiresAtUtc)
            return (VenueMutationOutcome.Expired, null);
        if (booking.State != VenueBookingState.Pending)
            return (VenueMutationOutcome.Stale, null);

        return (VenueMutationOutcome.Ready, booking);
    }
}
