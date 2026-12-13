/*
 * 檔案整體說明
 * 目的與定位：G3-2 場地資料端的 Dataverse 離線候選，實作預約、占用鎖及場地清單讀取介面。
 * 主要流程：固定 goodshepherd20 組織並逐次驗證 WhoAmI、測試教會及同教會 Contact；資源政策只從
 * 已驗場地主鍵讀取並保留 RowVersion。新預約以教會／申請人／原請求鍵計算持久業務鍵，在一筆
 * ExecuteTransactionRequest 內建立預約、整組半小時鎖與每個版本化派送意圖。成功後依同一業務鍵讀回；
 * 鍵競爭只讀回同一原案，未知結果不重送建立交易。本人取消與到期釋鎖按原版本 CAS，更新父案、原鎖及意圖。
 * 場地及占用讀取限制筆數與日期範圍，先驗穩定主鍵、教會 Lookup、狀態與 RowVersion，再建立脫離 SDK 的純值快照。
 * 可用時段會同時比對完整行事曆回應與持久鎖；行事曆缺失或不完整時不發布可用結果。
 * 場地政策的 new_needsapproval 是 Dataverse Boolean，metadata gate 與列值都維持原生 Boolean 型別。
 * 使用邊界與維護：欄位映射依 phase 11 候選與 CR-A-011 的【暫定】補充。每次讀寫前以
 * RetrieveAsIfPublished=false 驗證當次正式 Primary ID／Name、欄型、Lookup 目標、Concurrency 與 Active key；
 * 預約的申請人 Lookup 的 Published RequiredLevel 依現場結構可異，但每一筆本 adapter 新建的預約都會明寫已驗證 Contact；
 * 原請求讀回也必須具備並核對相同申請人。派送意圖另驗教會及父案查閱欄位各自的稽核、狀態選項與租約期限，
 * 建立時明寫待處理。
 * 任何已發布 shape 缺失或漂移都在讀取業務列與送出交易前拒絕。本類不執行 schema 變更。
 * 授權及交易限制：時段鎖唯一索引可使同資源競爭整筆回滾；F9 即時簽核人授權與 F8 撤銷權目前沒有
 * 可證明的同交易 authority port，因此簽核／撤銷預檢 fail closed，不以先讀後寫冒充原子守門。既有時段鎖的
 * 父預約 Lookup RequiredLevel 維持 Published 選填，不要求改舊欄或回填；每筆新鎖仍在單一交易明確寫入父預約。
 * 舊有無父參照的鎖依場地與時段仍視為占用，且新案件清理不會刪除它們。建立政策版本
 * 在同一 Host 交易前讀取並再次比對；若資料表或 Active 鍵尚未有線 C 已發布讀回，候選不得註冊或執行。
 * 原始操作 GUID、冪等摘要及教會／申請人 Lookup 各自保留其不同用途，禁止以摘要反推原操作識別。
 * 資源生命週期與失敗：每個同步 SDK 操作借一個 Host 擁有的短期 lease，WhoAmI 核對後完整執行並歸還；
 * 沒有快取、背景工作或跨請求 Entity。重複業務鍵只讀回同一原案；交易未知時只以原鍵確認，
 * 無法證明完整提交就保留原始例外。失敗的補充讀回只送固定 operation 名稱與例外型別至共用診斷，不包含
 * SDK Entity、個資、付款資訊或租戶識別。合成 SDK 測試只證候選 request 組裝及 lease 行為，不代表 LiveGS2；
 * 發布欄位、Active 鍵、F9/F8 同交易權限及測試教會精確清理仍須獨立驗證。
 */
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.ServiceModel;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Access;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Calendar;
using SpeechMessageProducts.GoodShepherd.Core.Venue;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessageProducts.GoodShepherd2.Web.Venue;

/// <summary>固定測試組織的場地 Dataverse adapter；未取得發布讀回前不得在正式 DI 啟用。</summary>
internal sealed class D365VenueBookingStore(IDataverseConnectionManager manager, SchedulingOptions deployment,
    ICalendarReadAuthority? calendars = null) : IVenueBookingStore, IVenueAvailabilityReader
{
    private const string Product = "GoodShepherd2";
    private const string Account = "account";
    private const string Contact = "contact";
    private const string Venue = "new_venue";
    private const string Booking = "new_venuebooking";
    private const string SlotLock = "new_venueslotlock";
    private const string Intent = "new_venueintent";
    private const string RequestKey = "new_requestkey";
    private const string DuplicateKeyField = "new_operationkey";
    private const int Yes = 100000001;
    private const int IntentPending = 100000000;
    private const int Pending = 100000000;
    private const int Approved = 100000001;
    private const int Rejected = 100000002;
    private const int Cancelled = 100000003;
    private const int Revoked = 100000004;
    private const int Expired = 100000005;
    private const int DuplicateKey = unchecked((int)0x80060892);
    private const int DuplicateRecord = unchecked((int)0x80040237);
    private const int ChangedVersion = unchecked((int)0x80060882);
    private const int MaximumSlots = 768;
    private const int MaximumRows = 201;

    /// <summary>以核身教會、Contact 及正式場地主鍵讀取完整建立政策；缺候選欄位時拒絕，不套用臆測預設。</summary>
    public Task<VenueResourcePolicy?> ReadPolicyAsync(VenueActor actor, Guid resourceId, CancellationToken cancellationToken)
    {
        if (!IsValidActor(actor) || resourceId == Guid.Empty || !IsFixedDeployment())
            return Task.FromResult<VenueResourcePolicy?>(null);

        return Task.FromResult(GoodShepherd2SchedulingCrmLease.Execute(manager,
            D365TenantApplicationAccountLookup.TestOrganizationId, service =>
            {
                RequirePublishedVenueShape(service);
                if (!VerifyActor(service, actor, cancellationToken)) return null;
                return ReadPolicy(service, actor, resourceId, cancellationToken);
            }, cancellationToken));
    }

    /// <summary>以固定 64 字元請求摘要及正式租戶／Contact 鍵，只讀回同一使用者的原案。</summary>
    public Task<VenueBookingSnapshot?> ReadByRequestAsync(VenueActor actor, Guid requestKey, CancellationToken cancellationToken)
    {
        if (!IsValidActor(actor) || requestKey == Guid.Empty || !IsFixedDeployment())
            return Task.FromResult<VenueBookingSnapshot?>(null);

        string key = CreateRequestKey(actor.TenantId, actor.ContactId, requestKey);
        return Task.FromResult(GoodShepherd2SchedulingCrmLease.Execute(manager,
            D365TenantApplicationAccountLookup.TestOrganizationId, service =>
            {
                RequirePublishedBookingShape(service);
                if (!VerifyActor(service, actor, cancellationToken)) return null;
                return ReadByRequest(service, actor.TenantId, actor.ContactId, key, cancellationToken);
            }, cancellationToken));
    }

    /// <summary>以固定教會及正式案件主鍵讀取一案；投影的教會若不符即拒絕發布。</summary>
    public Task<VenueBookingSnapshot?> ReadAsync(Guid tenantId, Guid bookingId, CancellationToken cancellationToken)
    {
        if (tenantId == Guid.Empty || bookingId == Guid.Empty || !IsFixedDeployment())
            return Task.FromResult<VenueBookingSnapshot?>(null);

        return Task.FromResult(GoodShepherd2SchedulingCrmLease.Execute(manager,
            D365TenantApplicationAccountLookup.TestOrganizationId, service =>
            {
                RequirePublishedBookingShape(service);
                cancellationToken.ThrowIfCancellationRequested();
                var row = service.Retrieve(Booking, bookingId, BookingColumns());
                cancellationToken.ThrowIfCancellationRequested();
                return row is null ? null : ProjectBooking(row, tenantId);
            }, cancellationToken));
    }

    /// <summary>
    /// 以同一交易寫入父預約、全部唯一時段鎖及全部版本化派送意圖。鍵衝突時只回讀同請求勝者；
    /// 其他未知交易錯誤只對同一請求鍵作一次權威讀回，無法證明完整成功則重拋原始例外。
    /// </summary>
    public async Task<VenueStoreCreateResult> TryCreateAsync(VenueCreateCandidate candidate, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ValidateCandidate(candidate);
        if (!IsFixedDeployment()) return new VenueStoreCreateResult(VenueBookingOutcome.NotFound);

        string key = CreateRequestKey(candidate.Booking.TenantId, candidate.Booking.ApplicantContactId,
            candidate.Booking.RequestKey);
        var transactionAttempted = false;
        try
        {
            return GoodShepherd2SchedulingCrmLease.Execute(manager,
                D365TenantApplicationAccountLookup.TestOrganizationId, service =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    RequirePublishedVenueWriteShape(service);
                    var actor = new VenueActor(candidate.Booking.TenantId, candidate.Booking.ApplicantContactId);
                    if (!VerifyActor(service, actor, cancellationToken))
                        return new VenueStoreCreateResult(VenueBookingOutcome.NotFound);
                    var policy = ReadPolicy(service, actor, candidate.Booking.ResourceId, cancellationToken);
                    if (policy is null) return new VenueStoreCreateResult(VenueBookingOutcome.NotFound);
                    if (!PolicyMatches(policy, candidate.Policy))
                        return new VenueStoreCreateResult(VenueBookingOutcome.Invalid);

                    var prior = ReadByRequest(service, actor.TenantId, actor.ContactId, key, cancellationToken);
                    if (prior is not null)
                        return SameRequest(prior, candidate.Booking)
                            ? new VenueStoreCreateResult(VenueBookingOutcome.Existing, prior)
                            : new VenueStoreCreateResult(VenueBookingOutcome.Invalid);

                    try
                    {
                        var request = BuildCreateTransaction(candidate);
                        cancellationToken.ThrowIfCancellationRequested();
                        transactionAttempted = true;
                        if (service.Execute(request) is not ExecuteTransactionResponse)
                            throw new InvalidOperationException("The venue transaction returned an invalid response.");
                    }
                    catch (FaultException<OrganizationServiceFault> exception) when (IsDuplicateFault(exception))
                    {
                        var winner = ReadByRequest(service, actor.TenantId, actor.ContactId, key, cancellationToken);
                        if (winner is not null && SameRequest(winner, candidate.Booking))
                            return new VenueStoreCreateResult(VenueBookingOutcome.Existing, winner);
                        return new VenueStoreCreateResult(VenueBookingOutcome.Conflict);
                    }

                    var committed = ReadByRequest(service, actor.TenantId, actor.ContactId, key, cancellationToken);
                    if (committed is null || !SameRequest(committed, candidate.Booking))
                        throw new InvalidOperationException("The venue transaction did not read back the complete original request.");
                    return new VenueStoreCreateResult(VenueBookingOutcome.Created, committed);
                }, cancellationToken);
        }
        catch (Exception operationFailure)
        {
            if (!transactionAttempted || cancellationToken.IsCancellationRequested) throw;
            try
            {
                var recovered = GoodShepherd2SchedulingCrmLease.Execute(manager,
                    D365TenantApplicationAccountLookup.TestOrganizationId, service =>
                    {
                        RequirePublishedVenueWriteShape(service);
                        var actor = new VenueActor(candidate.Booking.TenantId, candidate.Booking.ApplicantContactId);
                        if (!VerifyActor(service, actor, cancellationToken)) return null;
                        return ReadByRequest(service, actor.TenantId, actor.ContactId, key, cancellationToken);
                    }, cancellationToken);
                if (recovered is not null && SameRequest(recovered, candidate.Booking))
                    return new VenueStoreCreateResult(VenueBookingOutcome.Created, recovered);
            }
            catch (Exception readbackFailure)
            {
                ExceptionReporting.Report(readbackFailure, "GoodShepherd2.Venue.CreateReadbackAfterUnknown",
                    CancellationToken.None);
            }
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(operationFailure).Throw();
            throw;
        }
    }

    /// <summary>以有界資源鍵與半開區間查詢讀回鎖；孤兒鎖也算占用，不洩漏其他案件資訊。</summary>
    public Task<IReadOnlyList<SlotKey>?> ReadOccupiedSlotsAsync(VenueActor actor, Guid resourceId,
        DateTimeOffset fromInclusive, DateTimeOffset toExclusive, CancellationToken cancellationToken)
    {
        if (!IsValidActor(actor) || resourceId == Guid.Empty || toExclusive <= fromInclusive ||
            !IsValidSlotSeries(fromInclusive, toExclusive, 1) || !IsFixedDeployment())
            return Task.FromResult<IReadOnlyList<SlotKey>?>(null);

        return Task.FromResult(GoodShepherd2SchedulingCrmLease.Execute(manager,
            D365TenantApplicationAccountLookup.TestOrganizationId, service =>
            {
                RequirePublishedVenueShape(service);
                RequirePublishedSlotLockShape(service);
                if (!VerifyActor(service, actor, cancellationToken) ||
                    ReadPolicy(service, actor, resourceId, cancellationToken) is null)
                    return null;
                return ReadOccupiedSlots(service, resourceId, fromInclusive, toExclusive, cancellationToken);
            }, cancellationToken));
    }

    /// <summary>F9 的現行審核者、簽核記錄與租戶權限沒有本輪同交易查核 port，故預檢一律拒絕。</summary>
    public Task<bool> CanApproveAsync(VenueApprovalEvent approval, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(false);
    }

    /// <summary>F8 場地管理撤權尚無可序列化的權威來源，撤銷預檢 fail closed。</summary>
    public Task<bool> CanRevokeAsync(VenueActor actor, VenueBookingSnapshot booking, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(false);
    }

    /// <summary>
    /// 暫只允許本人取消與到期排程。F9 綁定／核准／退回及管理員撤銷缺當前事件／權限同交易證明，
    /// 不得只依交易前讀取值寫入。可執行變更的預約、鎖釋放和 intent outbox 仍在單一 CAS 交易。
    /// </summary>
    public Task<VenueMutationOutcome> TryMutateAsync(VenueMutation mutation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(mutation);
        if (mutation.Kind is not (VenueMutationKind.Cancel or VenueMutationKind.Expire) || !IsFixedDeployment())
            return Task.FromResult(VenueMutationOutcome.Forbidden);
        if (mutation.Expected.BookingId == Guid.Empty || mutation.Next.BookingId != mutation.Expected.BookingId ||
            mutation.Expected.TenantId != mutation.Next.TenantId || mutation.Next.Version != mutation.Expected.Version + 1)
            return Task.FromResult(VenueMutationOutcome.Invalid);

        return Task.FromResult(GoodShepherd2SchedulingCrmLease.Execute(manager,
            D365TenantApplicationAccountLookup.TestOrganizationId, service =>
            {
                var expected = mutation.Expected;
                var actor = mutation.Actor;
                RequirePublishedVenueWriteShape(service);
                if (mutation.Kind == VenueMutationKind.Cancel &&
                    (actor is not { } requestedBy || requestedBy.TenantId != expected.TenantId ||
                     requestedBy.ContactId != expected.ApplicantContactId))
                    return VenueMutationOutcome.Forbidden;
                if (mutation.Kind == VenueMutationKind.Cancel &&
                    (actor is not { } authorizedActor || !VerifyActor(service, authorizedActor, cancellationToken)))
                    return VenueMutationOutcome.Forbidden;
                if (mutation.Kind == VenueMutationKind.Expire && mutation.AtUtc < expected.HoldExpiresAtUtc)
                    return VenueMutationOutcome.NotDue;

                var currentRow = ReadBooking(service, expected.TenantId, expected.BookingId, cancellationToken);
                if (currentRow is null) return VenueMutationOutcome.NotFound;
                var current = ProjectBooking(currentRow, expected.TenantId);
                if (current.State == mutation.Next.State && current.Version > expected.Version)
                    return VenueMutationOutcome.AlreadyProcessed;
                if (!SameVersionedBooking(current, expected) ||
                    mutation.Kind == VenueMutationKind.Cancel && current.State is not (VenueBookingState.Pending or VenueBookingState.Approved) ||
                    mutation.Kind == VenueMutationKind.Expire && current.State != VenueBookingState.Pending)
                    return VenueMutationOutcome.Stale;

                var locks = ReadLocksForBooking(service, current, cancellationToken);
                var requests = new OrganizationRequestCollection
                {
                    new UpdateRequest
                    {
                        Target = new Entity(Booking, current.BookingId)
                        {
                            RowVersion = ReadRowVersion(currentRow),
                            ["new_bookingstatus"] = new OptionSetValue(ToChoice(mutation.Next.State))
                        },
                        ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
                    }
                };
                foreach (var slot in locks)
                {
                    requests.Add(new UpdateRequest
                    {
                        Target = new Entity(SlotLock, slot.Id)
                        {
                            RowVersion = ReadRowVersion(slot),
                            ["new_bookingid"] = new EntityReference(Booking, current.BookingId)
                        },
                        ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
                    });
                    requests.Add(new DeleteRequest { Target = new EntityReference(SlotLock, slot.Id) });
                }
                foreach (var intent in mutation.Intents)
                    requests.Add(new CreateRequest { Target = CreateIntentEntity(intent) });

                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (service.Execute(new ExecuteTransactionRequest { Requests = requests, ReturnResponses = false })
                        is not ExecuteTransactionResponse)
                        throw new InvalidOperationException("The venue mutation transaction returned an invalid response.");
                    return VenueMutationOutcome.Applied;
                }
                catch (FaultException<OrganizationServiceFault> exception) when (IsVersionConflict(exception))
                {
                    var latest = ReadBooking(service, expected.TenantId, expected.BookingId, cancellationToken);
                    return latest is not null && ProjectBooking(latest, expected.TenantId).State == mutation.Next.State
                        ? VenueMutationOutcome.AlreadyProcessed : VenueMutationOutcome.Stale;
                }
            }, cancellationToken));
    }

    /// <summary>讀取同教會可用場地的完整有限頁，先驗證正式鍵與穩定主鍵再回傳一次性快照。</summary>
    public Task<IReadOnlyList<VenueResourceRow>> ReadResourcesAsync(VenueActor actor, CancellationToken ct)
    {
        if (!IsValidActor(actor) || !IsFixedDeployment()) return Task.FromResult<IReadOnlyList<VenueResourceRow>>(Array.Empty<VenueResourceRow>());
        return Task.FromResult(GoodShepherd2SchedulingCrmLease.Execute(manager,
            D365TenantApplicationAccountLookup.TestOrganizationId, service =>
            {
                RequirePublishedVenueShape(service);
                if (!VerifyActor(service, actor, ct)) return (IReadOnlyList<VenueResourceRow>)Array.Empty<VenueResourceRow>();
                var query = new QueryExpression(Venue)
                {
                    ColumnSet = new ColumnSet("new_name", "new_tenantid", "new_isactive", "statecode"),
                    TopCount = MaximumRows
                };
                query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, actor.TenantId);
                query.Criteria.AddCondition("new_isactive", ConditionOperator.Equal, Yes);
                query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
                ct.ThrowIfCancellationRequested();
                var result = service.RetrieveMultiple(query);
                ct.ThrowIfCancellationRequested();
                if (result is null || result.MoreRecords || result.Entities.Count > 200)
                    throw new InvalidOperationException("The venue resource page is incomplete or exceeds its limit.");
                var rows = new VenueResourceRow[result.Entities.Count];
                var ids = new HashSet<Guid>();
                for (var index = 0; index < rows.Length; index++)
                {
                    var row = result.Entities[index];
                    if (row.LogicalName != Venue || row.Id == Guid.Empty || !ids.Add(row.Id) ||
                        !ReferenceMatches(row, "new_tenantid", Account, actor.TenantId) ||
                        Choice(row, "new_isactive") != Yes || Choice(row, "statecode") != 0 ||
                        row.GetAttributeValue<string>("new_name") is not { Length: > 0 and <= 100 } name)
                        throw new InvalidOperationException("The venue resource page contains an invalid row.");
                    rows[index] = new VenueResourceRow(actor.TenantId, row.Id, name);
                }
                return (IReadOnlyList<VenueResourceRow>)Array.AsReadOnly(rows);
            }, ct));
    }

    /// <summary>合併原鎖與完整日曆受眾後才回傳半小時預覽；缺少行事曆權威時不宣稱有空檔。</summary>
    public async Task<IReadOnlyList<VenueAvailabilityRow>?> ReadDayAsync(VenueActor actor, Guid resourceId,
        DateOnly day, CancellationToken ct)
    {
        if (!IsValidActor(actor) || resourceId == Guid.Empty || calendars is null || !IsFixedDeployment()) return null;
        var policy = await ReadPolicyAsync(actor, resourceId, ct).ConfigureAwait(false);
        if (policy is null) return null;

        var startLocal = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(8));
        var endLocal = startLocal.AddDays(1);
        var startUtc = startLocal.ToUniversalTime();
        var endUtc = endLocal.ToUniversalTime();
        var scope = policy.CalendarScope;
        var request = new CalendarReadRequest(scope, startUtc, endUtc);
        var calendar = await calendars.ReadAsync(request, 500, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (calendar is not { Complete: true } || calendar.Request != request) return null;

        var occupied = await ReadOccupiedSlotsAsync(actor, resourceId, startUtc, endUtc, ct).ConfigureAwait(false);
        if (occupied is null) return null;
        var keys = occupied.ToHashSet();
        var rows = new VenueAvailabilityRow[48];
        for (var index = 0; index < rows.Length; index++)
        {
            ct.ThrowIfCancellationRequested();
            var slotStart = startUtc.AddMinutes(index * 30);
            var slotEnd = slotStart.AddMinutes(30);
            var key = SlotKey.FromInstant(slotStart);
            var calendarBusy = calendar.Rows.Any(entry => entry.Event.StartsAtUtc < slotEnd && entry.Event.EndsAtUtc > slotStart);
            rows[index] = new VenueAvailabilityRow(actor.TenantId, resourceId, slotStart, !keys.Contains(key) && !calendarBusy);
        }
        return Array.AsReadOnly(rows);
    }

    /// <summary>產生離線候選交易；父預約、每把鎖及每筆持久派送意圖沒有任何逐筆交易路徑。</summary>
    internal static ExecuteTransactionRequest BuildCreateTransaction(VenueCreateCandidate candidate)
    {
        ValidateCandidate(candidate);
        var booking = candidate.Booking;
        var key = CreateRequestKey(booking.TenantId, booking.ApplicantContactId, booking.RequestKey);
        var requests = new OrganizationRequestCollection
        {
            new CreateRequest { Target = CreateBookingEntity(booking, key) }
        };
        foreach (var slot in candidate.Slots)
        {
            requests.Add(new CreateRequest
            {
                Target = new Entity(SlotLock)
                {
                    ["new_name"] = $"{booking.ResourceId:N}:{slot.Value}",
                    ["new_venueid"] = new EntityReference(Venue, booking.ResourceId),
                    ["new_slotkey"] = slot.Value,
                    ["new_bookingid"] = new EntityReference(Booking, booking.BookingId)
                }
            });
        }
        foreach (var intent in candidate.Intents)
            requests.Add(new CreateRequest { Target = CreateIntentEntity(intent) });
        return new ExecuteTransactionRequest { Requests = requests, ReturnResponses = false };
    }

    /// <summary>同交易建立可重讀的父案件，持久化原請求、版本、時段與候選政策投影。</summary>
    private static Entity CreateBookingEntity(VenueBookingSnapshot booking, string requestKey)
    {
        var entity = new Entity(Booking, booking.BookingId)
        {
            ["new_name"] = $"場地借用 {booking.RequestKey:N}",
            ["new_tenantid"] = new EntityReference(Account, booking.TenantId),
            ["new_venueid"] = new EntityReference(Venue, booking.ResourceId),
            ["new_requestercontactid"] = new EntityReference(Contact, booking.ApplicantContactId),
            ["new_starton"] = booking.StartsAt.UtcDateTime,
            ["new_endon"] = booking.EndsAt.UtcDateTime,
            ["new_bookingstatus"] = new OptionSetValue(ToChoice(booking.State)),
            ["new_holdexpireson"] = booking.HoldExpiresAtUtc.UtcDateTime,
            ["new_purpose"] = booking.Purpose ?? string.Empty,
            ["new_originalrequestid"] = booking.RequestKey.ToString("D"),
            [RequestKey] = requestKey,
            ["new_approvalversion"] = FormatD19(booking.ApprovalVersion ?? 0),
            ["new_escalationstage"] = booking.EscalationStage,
            ["new_attendance"] = booking.Attendance,
            ["new_quantity"] = booking.Quantity,
            ["new_weeklyoccurrences"] = booking.WeeklyOccurrences
        };
        if (booking.ApprovalId is { } approvalId)
            entity["new_approvalid"] = new EntityReference("new_approval", approvalId);
        return entity;
    }

    /// <summary>以教會／案件／意圖種類／版次衍生跨程序唯一 outbox 鍵，不保存 HTTP 或供應商資料。</summary>
    private static Entity CreateIntentEntity(VenueIntent intent)
    {
        if (intent.TenantId == Guid.Empty || intent.BookingId == Guid.Empty || intent.Version <= 0)
            throw new ArgumentException("A venue intent must have a complete authoritative identity.", nameof(intent));
        var operationKey = CreateIntentKey(intent);
        return new Entity(Intent)
        {
            ["new_name"] = $"{intent.BookingId:N}:{(int)intent.Kind}:{intent.Version.ToString(CultureInfo.InvariantCulture)}",
            ["new_tenantid"] = new EntityReference(Account, intent.TenantId),
            ["new_bookingid"] = new EntityReference(Booking, intent.BookingId),
            ["new_intentkind"] = new OptionSetValue(ToChoice(intent.Kind)),
            ["new_bookingversion"] = FormatD19(intent.Version),
            ["new_status"] = new OptionSetValue(IntentPending),
            [DuplicateKeyField] = operationKey
        };
    }

    /// <summary>重驗已發布候選的教會資源政策；欠缺 CR 欄位時只回空，不以 capacity 推造其他限制。</summary>
    private static VenueResourcePolicy? ReadPolicy(IOrganizationService service, VenueActor actor, Guid resourceId,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Entity row;
        try { row = service.Retrieve(Venue, resourceId, new ColumnSet("new_name", "new_tenantid", "new_code", "new_capacity",
            "new_bufferminutes", "new_isactive", "new_needsapproval", "new_holdhours", "new_beforebufferslots",
            "new_afterbufferslots", "new_maximumattendance", "new_maximumquantity", "statecode", "versionnumber")); }
        catch (FaultException<OrganizationServiceFault> exception) when (IsNotFound(exception)) { return null; }
        ct.ThrowIfCancellationRequested();
        if (row is not { LogicalName: Venue, Id: var id } || id != resourceId ||
            !ReferenceMatches(row, "new_tenantid", Account, actor.TenantId) || Choice(row, "new_isactive") != Yes ||
            Choice(row, "statecode") != 0 || !row.TryGetAttributeValue<int>("new_capacity", out var capacity) || capacity <= 0 ||
            row.GetAttributeValue<bool?>("new_needsapproval") is not bool needsApproval ||
            !row.TryGetAttributeValue<int>("new_holdhours", out var holdHours) || holdHours is <= 0 or > 168 ||
            !row.TryGetAttributeValue<int>("new_beforebufferslots", out var beforeSlots) || beforeSlots is < 0 or > 8 ||
            !row.TryGetAttributeValue<int>("new_afterbufferslots", out var afterSlots) || afterSlots is < 0 or > 8 ||
            !row.TryGetAttributeValue<int>("new_maximumattendance", out var maximumAttendance) || maximumAttendance <= 0 ||
            !row.TryGetAttributeValue<int>("new_maximumquantity", out var maximumQuantity) || maximumQuantity <= 0 ||
            row.GetAttributeValue<int>("new_bufferminutes") is < 0 or > 240)
            return null;
        var version = ReadVersion(row);
        var scope = new CalendarScope(D365TenantApplicationAccountLookup.TestOrganizationId, actor.TenantId,
            actor.ContactId, "Asia/Taipei");
        return new VenueResourcePolicy(actor.TenantId, resourceId, version, needsApproval, holdHours,
            beforeSlots, afterSlots, Math.Min(capacity, maximumAttendance), maximumQuantity, scope);
    }

    /// <summary>依唯一候選鍵查最多兩筆，重複或頁面不完整都拒絕公開。</summary>
    private static VenueBookingSnapshot? ReadByRequest(IOrganizationService service, Guid tenantId, Guid contactId,
        string key, CancellationToken ct)
    {
        var query = new QueryExpression(Booking)
        {
            ColumnSet = BookingColumns(),
            TopCount = 2
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, tenantId);
        query.Criteria.AddCondition("new_requestercontactid", ConditionOperator.Equal, contactId);
        query.Criteria.AddCondition(RequestKey, ConditionOperator.Equal, key);
        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is not { MoreRecords: false } || rows.Entities.Count > 1)
            throw new InvalidOperationException("The venue request-key query is incomplete or ambiguous.");
        return rows.Entities.Count == 0 ? null : ProjectBooking(rows.Entities[0], tenantId);
    }

    /// <summary>主鍵讀回後再次核對資料列教會與正式案件 ID，避免把外教會資料投影到本次呼叫。</summary>
    private static Entity? ReadBooking(IOrganizationService service, Guid tenantId, Guid bookingId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            var row = service.Retrieve(Booking, bookingId, BookingColumns());
            ct.ThrowIfCancellationRequested();
            return row is { LogicalName: Booking, Id: var id } && id == bookingId &&
                ReferenceMatches(row, "new_tenantid", Account, tenantId) ? row : null;
        }
        catch (FaultException<OrganizationServiceFault> exception) when (IsNotFound(exception)) { return null; }
    }

    /// <summary>將 SDK 列複製成完全脫離 lease 的 Core 純值；欄位缺席、Kind 不明或選項不認得都拒絕。</summary>
    private static VenueBookingSnapshot ProjectBooking(Entity row, Guid tenantId)
    {
        if (row is not { LogicalName: Booking, Id: var id } || id == Guid.Empty ||
            !ReferenceMatches(row, "new_tenantid", Account, tenantId) ||
            row.GetAttributeValue<EntityReference>("new_requestercontactid") is not { LogicalName: Contact, Id: var contact } ||
            contact == Guid.Empty || row.GetAttributeValue<EntityReference>("new_venueid") is not { LogicalName: Venue, Id: var resource } ||
            resource == Guid.Empty || row.GetAttributeValue<string>(RequestKey) is not { Length: 64 } key || !IsLowerHex(key) ||
            row.GetAttributeValue<DateTime>("new_starton") is not { Kind: DateTimeKind.Utc } start ||
            row.GetAttributeValue<DateTime>("new_endon") is not { Kind: DateTimeKind.Utc } end ||
            row.GetAttributeValue<DateTime>("new_holdexpireson") is not { Kind: DateTimeKind.Utc } hold ||
            !TryReadCanonicalGuid(row.GetAttributeValue<string>("new_originalrequestid"), out var requestId) ||
            !row.TryGetAttributeValue<int>("new_attendance", out var attendance) || attendance <= 0 ||
            !row.TryGetAttributeValue<int>("new_quantity", out var quantity) || quantity <= 0 ||
            !row.TryGetAttributeValue<int>("new_weeklyoccurrences", out var occurrences) || occurrences is < 1 or > SlotKey.MaximumOccurrences ||
            !row.TryGetAttributeValue<int>("new_escalationstage", out var escalationStage) || escalationStage is < 0 or > 2)
            throw new InvalidOperationException("The venue booking row is missing a required candidate field or has an invalid scope.");

        var approval = row.GetAttributeValue<EntityReference>("new_approvalid");
        if (approval is not null && (approval.LogicalName != "new_approval" || approval.Id == Guid.Empty))
            throw new InvalidOperationException("The venue approval lookup is invalid.");
        long? approvalVersion = null;
        if (row.Contains("new_approvalversion"))
        {
            if (!TryReadD19(row.GetAttributeValue<string>("new_approvalversion"), allowZero: true, out long parsedVersion))
                throw new InvalidOperationException("The venue approval generation is invalid.");
            approvalVersion = parsedVersion;
        }
        var status = FromChoice(Choice(row, "new_bookingstatus"));
        var rowVersion = ReadVersion(row);
        return new VenueBookingSnapshot(tenantId, id, contact, requestId, resource,
            new DateTimeOffset(start), new DateTimeOffset(end), ReadUtc(row, "createdon"), new DateTimeOffset(hold),
            rowVersion, status, approval?.Id, approvalVersion, escalationStage)
        {
            Purpose = row.GetAttributeValue<string>("new_purpose"),
            Attendance = attendance,
            Quantity = quantity,
            WeeklyOccurrences = occurrences,
            CalendarScope = new CalendarScope(D365TenantApplicationAccountLookup.TestOrganizationId, tenantId,
                contact, "Asia/Taipei")
        };
    }

    /// <summary>建立同一案的原鎖清單，超量、錯教會資源或錯誤關聯時拒絕任何部分清理。</summary>
    private static Entity[] ReadLocksForBooking(IOrganizationService service, VenueBookingSnapshot booking, CancellationToken ct)
    {
        var query = new QueryExpression(SlotLock)
        {
            ColumnSet = new ColumnSet("new_venueid", "new_slotkey", "new_bookingid", "versionnumber"),
            TopCount = MaximumSlots + 1
        };
        query.Criteria.AddCondition("new_bookingid", ConditionOperator.Equal, booking.BookingId);
        query.Criteria.AddCondition("new_venueid", ConditionOperator.Equal, booking.ResourceId);
        ct.ThrowIfCancellationRequested();
        var result = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (result is not { MoreRecords: false } || result.Entities.Count > MaximumSlots)
            throw new InvalidOperationException("The original venue lock set is incomplete or exceeds its bound.");
        foreach (var row in result.Entities)
        {
            if (row.LogicalName != SlotLock || row.Id == Guid.Empty ||
                !ReferenceMatches(row, "new_venueid", Venue, booking.ResourceId) ||
                !ReferenceMatches(row, "new_bookingid", Booking, booking.BookingId) ||
                row.GetAttributeValue<string>("new_slotkey") is not { Length: 12 } key ||
                !HasUsableVersion(row))
                throw new InvalidOperationException("The original venue lock set contains an invalid row.");
        }
        return result.Entities.ToArray();
    }

    /// <summary>鎖列的 SDK 版本可由標準 RowVersion 或匯出型 versionnumber 提供，其他型別一律拒絕。</summary>
    private static bool HasUsableVersion(Entity row)
    {
        try
        {
            _ = ReadVersion(row);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>按同教會與資源限制查唯一鍵集合，查無 booking 仍視為占用以免孤兒鎖造成雙訂。</summary>
    private static IReadOnlyList<SlotKey>? ReadOccupiedSlots(IOrganizationService service, Guid resourceId,
        DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var slotKeys = new List<string>();
        for (var current = from; current < to; current = current.AddMinutes(30))
        {
            if (slotKeys.Count >= MaximumSlots) throw new InvalidOperationException("The venue occupancy window exceeds its bound.");
            slotKeys.Add(SlotKey.FromInstant(current).Value);
        }
        if (slotKeys.Count == 0) return Array.Empty<SlotKey>();
        var query = new QueryExpression(SlotLock)
        {
            ColumnSet = new ColumnSet("new_venueid", "new_slotkey", "new_bookingid"),
            TopCount = slotKeys.Count + 1
        };
        query.Criteria.AddCondition("new_venueid", ConditionOperator.Equal, resourceId);
        query.Criteria.AddCondition("new_slotkey", ConditionOperator.In, slotKeys.Cast<object>().ToArray());
        ct.ThrowIfCancellationRequested();
        var result = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (result is not { MoreRecords: false } || result.Entities.Count > slotKeys.Count)
            throw new InvalidOperationException("The venue occupancy query is incomplete or ambiguous.");
        var allowed = slotKeys.ToHashSet(StringComparer.Ordinal);
        var occupied = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in result.Entities)
        {
            if (row.LogicalName != SlotLock || row.Id == Guid.Empty ||
                !ReferenceMatches(row, "new_venueid", Venue, resourceId) ||
                row.GetAttributeValue<string>("new_slotkey") is not { Length: 12 } key ||
                !allowed.Contains(key) || !occupied.Add(key))
                throw new InvalidOperationException("The venue occupancy query contains a repeated or out-of-scope lock.");
        }
        return Array.AsReadOnly(occupied.Select(value => new SlotKeyAccessor(value).Key).ToArray());
    }

    /// <summary>SlotKey 僅能由瞬間建構；先解析固定台北鍵，再回傳受 Core 驗證的純值。</summary>
    private readonly struct SlotKeyAccessor
    {
        internal SlotKeyAccessor(string value)
        {
            if (!DateTime.TryParseExact(value, "yyyyMMddHHmm", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var local))
                throw new InvalidOperationException("The persisted venue slot key is invalid.");
            Key = SlotKey.FromInstant(new DateTimeOffset(local, TimeSpan.FromHours(8)));
        }

        internal SlotKey Key { get; }
    }

    /// <summary>只在單一原教會、當前同工與固定部署下讀取 account／Contact，任何缺欄都拒絕。</summary>
    private static bool VerifyActor(IOrganizationService service, VenueActor actor, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var account = service.Retrieve(Account, actor.TenantId,
            new ColumnSet("new_product", "new_istenant", "new_istesttenant", "statecode"));
        ct.ThrowIfCancellationRequested();
        if (account is not { LogicalName: Account, Id: var tenant } || tenant != actor.TenantId ||
            account.GetAttributeValue<string>("new_product") != Product || Choice(account, "statecode") != 0 ||
            Choice(account, "new_istenant") != Yes || Choice(account, "new_istesttenant") != Yes)
            return false;
        var contact = service.Retrieve(Contact, actor.ContactId, new ColumnSet("parentcustomerid", "statecode"));
        ct.ThrowIfCancellationRequested();
        return contact is { LogicalName: Contact, Id: var contactId } && contactId == actor.ContactId &&
            Choice(contact, "statecode") == 0 && ReferenceMatches(contact, "parentcustomerid", Account, actor.TenantId);
    }

    /// <summary>先核對 Published 場地政策結構，再讀取任何場地列或租戶資料。</summary>
    private static void RequirePublishedVenueShape(IOrganizationService service) =>
        RequirePublishedShape(service, Venue, metadata =>
            HasEntityIdentity(metadata, Venue, "new_venueid", OwnershipTypes.UserOwned) &&
            HasRequiredLookup(metadata, "new_tenantid", Account) &&
            HasString(metadata, "new_name", 100) && HasString(metadata, "new_code", 50) &&
            HasInteger(metadata, "new_capacity") && HasInteger(metadata, "new_bufferminutes") &&
            HasInteger(metadata, "new_holdhours") && HasInteger(metadata, "new_beforebufferslots") &&
            HasInteger(metadata, "new_afterbufferslots") && HasInteger(metadata, "new_maximumattendance") &&
            HasInteger(metadata, "new_maximumquantity") && HasChoice(metadata, "new_isactive", Yes) &&
            HasBoolean(metadata, "new_needsapproval") && HasState(metadata, "statecode", 0, 1) &&
            HasActiveKey(metadata, "new_ak_venue", "new_code", "new_tenantid"));

    /// <summary>
    /// 核對預約列的正式欄位、唯一申請鍵、操作識別、版次及 Lookup 目標。申請人 Lookup 的 RequiredLevel 依已發布環境可異，
    /// 守門只核對 Lookup 目標，不依必填差異拒絕結構；新建映射仍一律寫入已由 VerifyActor 驗證的 Contact，讀回投影也拒絕缺少或跨教會的值。
    /// </summary>
    private static void RequirePublishedBookingShape(IOrganizationService service) =>
        RequirePublishedShape(service, Booking, metadata =>
            HasEntityIdentity(metadata, Booking, "new_venuebookingid", OwnershipTypes.UserOwned) &&
            HasRequiredLookup(metadata, "new_tenantid", Account) &&
            HasRequiredLookup(metadata, "new_venueid", Venue) &&
            HasLookupTarget(metadata, "new_requestercontactid", Contact) &&
            HasOptionalLookup(metadata, "new_approvalid", "new_approval") &&
            HasString(metadata, "new_name", 100) && HasString(metadata, "new_purpose", 200) &&
            HasString(metadata, RequestKey, 64) && HasString(metadata, "new_originalrequestid", 36) &&
            HasDateTime(metadata, "new_starton", DateTimeBehavior.UserLocal) &&
            HasDateTime(metadata, "new_endon", DateTimeBehavior.UserLocal) &&
            HasDateTime(metadata, "new_holdexpireson", DateTimeBehavior.UserLocal) &&
            HasChoice(metadata, "new_bookingstatus", Pending, Approved, Rejected, Cancelled, Revoked, Expired) &&
            HasString(metadata, "new_approvalversion", 19) && HasInteger(metadata, "new_escalationstage") &&
            HasInteger(metadata, "new_attendance") && HasInteger(metadata, "new_quantity") &&
            HasInteger(metadata, "new_weeklyoccurrences") && HasState(metadata, "statecode", 0, 1) &&
            HasActiveKey(metadata, "new_ak_venuebooking", RequestKey));

    /// <summary>核對既有選填父 Lookup 的目標、型別及 Active 唯一鍵欄序。新鎖由交易明確寫入父預約參照；
    /// 舊有無父參照的鎖仍視為占用，不能由新案件的精確清理流程刪除。</summary>
    private static void RequirePublishedSlotLockShape(IOrganizationService service) =>
        RequirePublishedShape(service, SlotLock, metadata =>
            HasEntityIdentity(metadata, SlotLock, "new_venueslotlockid", OwnershipTypes.OrganizationOwned) &&
            HasRequiredLookup(metadata, "new_venueid", Venue) &&
            HasOptionalLookup(metadata, "new_bookingid", Booking) &&
            HasString(metadata, "new_name", 100) && HasString(metadata, "new_slotkey", 12) &&
            HasActiveKey(metadata, "new_ak_venueslotlock", "new_slotkey", "new_venueid"));

    /// <summary>核對 durable intent entity 與唯一 operation key，僅在全部 schema 具備時允許交易寫入。</summary>
    private static void RequirePublishedIntentShape(IOrganizationService service) =>
        RequirePublishedShape(service, Intent, metadata =>
            HasEntityIdentity(metadata, Intent, "new_venueintentid", OwnershipTypes.UserOwned) &&
            HasAuditedIntentLookup(metadata, "new_tenantid", Account) &&
            HasAuditedIntentLookup(metadata, "new_bookingid", Booking) &&
            HasChoice(metadata, "new_status", IntentPending, 100000001, 100000002, 100000003) &&
            HasDateTime(metadata, "new_leaseexpireson", DateTimeBehavior.UserLocal) &&
            HasString(metadata, "new_name", 100) && HasString(metadata, DuplicateKeyField, 64) &&
            HasChoice(metadata, "new_intentkind", 100000000, 100000001, 100000002, 100000003,
                100000004, 100000005, 100000006, 100000007) &&
            HasString(metadata, "new_bookingversion", 19) &&
            HasActiveKey(metadata, "new_ak_venueintent", DuplicateKeyField));

    /// <summary>預約新增、修改或釋鎖前一次驗證全部目標結構，確認無缺欄後才觸及業務資料列。</summary>
    private static void RequirePublishedVenueWriteShape(IOrganizationService service)
    {
        RequirePublishedVenueShape(service);
        RequirePublishedBookingShape(service);
        RequirePublishedSlotLockShape(service);
        RequirePublishedIntentShape(service);
    }

    /// <summary>以未發布變更不納入的 metadata 快照驗證表形狀；缺表、缺欄或鍵未 Active 一律拒絕。</summary>
    private static void RequirePublishedShape(IOrganizationService service, string logicalName,
        Func<EntityMetadata, bool> shape)
    {
        var response = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = logicalName,
            EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
            RetrieveAsIfPublished = false
        }) as RetrieveEntityResponse;
        if (response?.EntityMetadata is not { } metadata || !shape(metadata))
            throw new InvalidOperationException("The published venue persistence contract is incomplete.");
    }

    /// <summary>確認表的正式主鍵、名稱、擁有者、稽核與 optimistic concurrency 設定。</summary>
    private static bool HasEntityIdentity(EntityMetadata metadata, string logicalName, string primaryId,
        OwnershipTypes ownership) => metadata.LogicalName == logicalName && metadata.PrimaryIdAttribute == primaryId &&
        metadata.PrimaryNameAttribute == "new_name" && metadata.OwnershipType == ownership &&
        metadata.IsAuditEnabled?.Value == true && metadata.IsOptimisticConcurrencyEnabled == true;

    /// <summary>CR-A-011 新表的兩個查閱欄各自要求已發布的稽核旗標，避免只看表級設定而放行部分套用。</summary>
    private static bool HasAuditedIntentLookup(EntityMetadata metadata, string name, string target) =>
        HasRequiredLookup(metadata, name, target) &&
        metadata.Attributes.Single(attribute => attribute.LogicalName == name).IsAuditEnabled?.Value == true;

    /// <summary>確認欄位型別、RequiredLevel 及唯一 Lookup target。</summary>
    private static bool HasRequiredLookup(EntityMetadata metadata, string name, string target) =>
        HasLookup(metadata, name, target, AttributeRequiredLevel.ApplicationRequired);

    /// <summary>
    /// 確認申請人 Lookup 仍有唯一且正確的 Contact 目標，並且 Published metadata 回傳有效的 RequiredLevel。
    /// 歷史結構可能是選填或應用程式必填，因此 RequiredLevel 不決定是否接受結構；每次新建仍在已驗證的同教會範圍明寫 Contact，
    /// 讀回流程也會檢查實際關聯，避免把欄位設定誤當成資料列授權。
    /// </summary>
    private static bool HasLookupTarget(EntityMetadata metadata, string name, string target) =>
        metadata.Attributes?.OfType<LookupAttributeMetadata>().SingleOrDefault(attribute => attribute.LogicalName == name)
            is { Targets: { Length: 1 } targets, RequiredLevel: { Value: AttributeRequiredLevel.None or
                AttributeRequiredLevel.ApplicationRequired or AttributeRequiredLevel.SystemRequired } } && targets[0] == target;

    /// <summary>確認選填 Lookup target 與 RequiredLevel。</summary>
    private static bool HasOptionalLookup(EntityMetadata metadata, string name, string target) =>
        HasLookup(metadata, name, target, AttributeRequiredLevel.None);

    /// <summary>確認 Lookup 唯一目標與 RequiredLevel 不會因同名欄位而改變關聯語意。</summary>
    private static bool HasLookup(EntityMetadata metadata, string name, string target, AttributeRequiredLevel required) =>
        metadata.Attributes?.OfType<LookupAttributeMetadata>().SingleOrDefault(attribute => attribute.LogicalName == name)
            is { Targets: { Length: 1 } targets, RequiredLevel: { Value: var level } } &&
        targets[0] == target && level == required;

    /// <summary>確認字串長度下限，避免正式欄位比持久業務鍵或固定顯示值更短。</summary>
    private static bool HasString(EntityMetadata metadata, string name, int minimumLength) =>
        metadata.Attributes?.OfType<StringAttributeMetadata>().SingleOrDefault(attribute => attribute.LogicalName == name)
            is { MaxLength: var length } && length >= minimumLength;

    /// <summary>確認整數欄位，不接受同名欄位被發布成字串或不同精度型別。</summary>
    private static bool HasInteger(EntityMetadata metadata, string name) =>
        metadata.Attributes?.OfType<IntegerAttributeMetadata>().Count(attribute => attribute.LogicalName == name) == 1;

    /// <summary>核對核准政策是原生 Boolean 欄，避免把 SDK bool 值誤讀為 OptionSetValue。</summary>
    private static bool HasBoolean(EntityMetadata metadata, string name) =>
        metadata.Attributes?.OfType<BooleanAttributeMetadata>().Count(attribute => attribute.LogicalName == name) == 1;

    /// <summary>將非負業務版次保存為固定 19 位十進位字串，保留完整 Int64 範圍及字典序。</summary>
    private static string FormatD19(long value)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(value);
        return value.ToString("D19", CultureInfo.InvariantCulture);
    }

    /// <summary>只接受精確 19 位、InvariantCulture 可解析且補零後逐字相同的版次。</summary>
    private static bool TryReadD19(string? value, bool allowZero, out long parsed)
    {
        parsed = 0;
        return value is { Length: 19 } && long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out parsed) &&
            (allowZero ? parsed >= 0 : parsed > 0) && value == FormatD19(parsed);
    }

    /// <summary>只接受標準小寫 D 格式 GUID，避免資料列主鍵被不同文字表示混淆。</summary>
    private static bool TryReadCanonicalGuid(string? value, out Guid parsed)
    {
        parsed = Guid.Empty;
        return Guid.TryParseExact(value, "D", out parsed) && parsed != Guid.Empty && value == parsed.ToString("D");
    }

    /// <summary>確認日期時間欄使用預期的 UserLocal 語意，所有核心輸入仍需帶明確 UTC offset。</summary>
    private static bool HasDateTime(EntityMetadata metadata, string name, DateTimeBehavior behavior) =>
        metadata.Attributes?.OfType<DateTimeAttributeMetadata>().SingleOrDefault(attribute => attribute.LogicalName == name)
            is { DateTimeBehavior: { Value: var actual } } && actual == behavior;

    /// <summary>確認 Choice 欄位包含程式明確映射的所有值，未知選項不會被當成已知終態。</summary>
    private static bool HasChoice(EntityMetadata metadata, string name, params int[] values)
    {
        var attribute = metadata.Attributes?.OfType<PicklistAttributeMetadata>()
            .SingleOrDefault(candidate => candidate.LogicalName == name);
        return attribute?.OptionSet?.Options is { } options &&
            values.All(value => options.Any(option => option.Value == value));
    }

    /// <summary>確認標準 State 欄位與所有使用的 State 值。</summary>
    private static bool HasState(EntityMetadata metadata, string name, params int[] values)
    {
        var attribute = metadata.Attributes?.OfType<StateAttributeMetadata>()
            .SingleOrDefault(candidate => candidate.LogicalName == name);
        return attribute?.OptionSet?.Options is { } options &&
            values.All(value => options.Any(option => option.Value == value));
    }

    /// <summary>確認具名替代鍵唯一存在、已 Active 且欄位順序精確吻合線上清冊。</summary>
    private static bool HasActiveKey(EntityMetadata metadata, string logicalName, params string[] attributes) =>
        metadata.Keys?.Count(key => key.LogicalName == logicalName) == 1 &&
        metadata.Keys.SingleOrDefault(key => key.LogicalName == logicalName) is
            { EntityKeyIndexStatus: EntityKeyIndexStatus.Active, KeyAttributes: var actual } &&
        actual.SequenceEqual(attributes, StringComparer.Ordinal);

    /// <summary>核對一次重讀的權威政策與初始候選完全一致，防止交易前設定變更造成舊政策寫入。</summary>
    private static bool PolicyMatches(VenueResourcePolicy current, VenueResourcePolicy expected) =>
        current.TenantId == expected.TenantId && current.ResourceId == expected.ResourceId &&
        current.Version == expected.Version && current.NeedsApproval == expected.NeedsApproval &&
        current.HoldHours == expected.HoldHours && current.BeforeSlots == expected.BeforeSlots &&
        current.AfterSlots == expected.AfterSlots && current.MaximumAttendance == expected.MaximumAttendance &&
        current.MaximumQuantity == expected.MaximumQuantity && current.CalendarScope == expected.CalendarScope;

    /// <summary>確認資料端重送候選與已持久化原案的業務意義完全一致，防止同鍵換資源或改金額／時段。</summary>
    private static bool SameRequest(VenueBookingSnapshot saved, VenueBookingSnapshot requested) =>
        saved.TenantId == requested.TenantId && saved.ApplicantContactId == requested.ApplicantContactId &&
        saved.RequestKey == requested.RequestKey && saved.ResourceId == requested.ResourceId &&
        saved.StartsAt == requested.StartsAt && saved.EndsAt == requested.EndsAt &&
        saved.Purpose == requested.Purpose && saved.Attendance == requested.Attendance &&
        saved.Quantity == requested.Quantity && saved.WeeklyOccurrences == requested.WeeklyOccurrences;

    /// <summary>比較付款式的不可變業務欄位與當前 CAS 版次，不比較 SDK 或呼叫端可變集合。</summary>
    private static bool SameVersionedBooking(VenueBookingSnapshot current, VenueBookingSnapshot expected) =>
        current.TenantId == expected.TenantId && current.BookingId == expected.BookingId &&
        current.ApplicantContactId == expected.ApplicantContactId && current.RequestKey == expected.RequestKey &&
        current.ResourceId == expected.ResourceId && current.Version == expected.Version && current.State == expected.State &&
        current.ApprovalId == expected.ApprovalId && current.ApprovalVersion == expected.ApprovalVersion;

    /// <summary>在 server-owned 穩定原案鍵中保留完整範圍，64 位十六進位摘要不含秘密或顯示資料。</summary>
    private static string CreateRequestKey(Guid tenantId, Guid contactId, Guid requestId) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(
            $"gs2-venue-request-v1:{tenantId:N}:{contactId:N}:{requestId:N}")));

    /// <summary>持久派送鍵按教會、原案件、固定種類及來源版次區分重播與不同事件。</summary>
    private static string CreateIntentKey(VenueIntent intent) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(
            $"gs2-venue-intent-v1:{intent.TenantId:N}:{intent.BookingId:N}:{(int)intent.Kind}:{intent.Version}")));

    /// <summary>在建立任何 SDK request 前驗全欄位、租戶與所有 slot 唯一性，避免部分候選交給呼叫端。</summary>
    private static void ValidateCandidate(VenueCreateCandidate candidate)
    {
        if (candidate.Booking is null || candidate.Policy is null || candidate.Slots is null || candidate.Intents is null)
            throw new ArgumentException("A complete venue transaction candidate is required.", nameof(candidate));
        var booking = candidate.Booking;
        if (booking.TenantId == Guid.Empty || booking.BookingId == Guid.Empty || booking.ApplicantContactId == Guid.Empty ||
            booking.RequestKey == Guid.Empty || booking.ResourceId == Guid.Empty || booking.Version <= 0 ||
            candidate.Policy.TenantId != booking.TenantId || candidate.Policy.ResourceId != booking.ResourceId ||
            candidate.Policy.Version <= 0 || candidate.Policy.CalendarScope.ChurchId != booking.TenantId ||
            candidate.Policy.CalendarScope.ContactId != booking.ApplicantContactId ||
            booking.CalendarScope is not { } scope || scope.ChurchId != booking.TenantId ||
            scope.ContactId != booking.ApplicantContactId || scope.IanaTimeZoneId != "Asia/Taipei" ||
            candidate.Slots.Count is < 1 or > MaximumSlots || booking.Attendance <= 0 || booking.Quantity <= 0 ||
            booking.WeeklyOccurrences is < 1 or > SlotKey.MaximumOccurrences ||
            !IsValidSlotSeries(booking.StartsAt, booking.EndsAt, booking.WeeklyOccurrences))
            throw new ArgumentException("The venue transaction candidate has an invalid scope or shape.", nameof(candidate));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var slot in candidate.Slots)
            if (string.IsNullOrEmpty(slot.Value) || !seen.Add(slot.Value))
                throw new ArgumentException("The venue transaction contains a repeated or invalid slot.", nameof(candidate));
        foreach (var intent in candidate.Intents)
            if (intent.TenantId != booking.TenantId || intent.BookingId != booking.BookingId || intent.Version != booking.Version)
                throw new ArgumentException("A venue intent does not match the original booking transaction.", nameof(candidate));
    }

    /// <summary>
    /// 以公開的半小時鍵建構器重現 Core 場次範圍檢查，避免 Web 組件依賴 Core 的內部方法。
    /// 除起訖邊界外，也驗證前置緩衝及最後一週後的 28 小時查詢餘裕，確保後續日期運算不溢位。
    /// </summary>
    private static bool IsValidSlotSeries(DateTimeOffset start, DateTimeOffset end, int count)
    {
        if (count is < 1 or > SlotKey.MaximumOccurrences || end <= start || end - start > TimeSpan.FromHours(24))
            return false;
        try
        {
            _ = SlotKey.FromInstant(start);
            _ = SlotKey.FromInstant(end);
            _ = SlotKey.FromInstant(start.AddHours(-4));
            _ = SlotKey.FromInstant(end.AddDays(7 * (count - 1)).AddHours(28));
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>只接受固定產品及 goodshepherd20，其他組態不會碰 D365 lease。</summary>
    private bool IsFixedDeployment() => deployment.Product == Product &&
        deployment.OrganizationId == D365TenantApplicationAccountLookup.TestOrganizationId;

    /// <summary>驗證正式教會及 Contact 主鍵非空，不把輸入型別當成授權憑證。</summary>
    private static bool IsValidActor(VenueActor actor) => actor.TenantId != Guid.Empty && actor.ContactId != Guid.Empty;

    /// <summary>一律使用同一組完整候選欄位，投影缺任一欄時由上層 fail closed。</summary>
    private static ColumnSet BookingColumns() => new("new_name", "new_tenantid", "new_venueid", "new_requestercontactid",
        "new_starton", "new_endon", "new_bookingstatus", "new_holdexpireson", "new_approvalid", "new_approvalversion",
        "new_escalationstage", "new_purpose", RequestKey, "new_originalrequestid", "new_attendance", "new_quantity",
        "new_weeklyoccurrences", "createdon", "versionnumber");

    /// <summary>從 Dataverse 標準 RowVersion 或 metadata versionnumber 取得正版次，缺席時拒絕 CAS。</summary>
    private static long ReadVersion(Entity row)
    {
        var value = row.RowVersion;
        if (value is null && row.TryGetAttributeValue<long>("versionnumber", out var number))
            value = number.ToString(CultureInfo.InvariantCulture);
        if (value is null || !long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed <= 0)
            throw new InvalidOperationException("The venue record has no usable RowVersion.");
        return parsed;
    }

    /// <summary>把當前 SDK rowversion 原字串放入 IfRowVersionMatches，不以 Long 重新格式化。</summary>
    private static string ReadRowVersion(Entity row)
    {
        if (row.RowVersion is { Length: > 0 } value) return value;
        if (row.TryGetAttributeValue<long>("versionnumber", out var number) && number > 0)
            return number.ToString(CultureInfo.InvariantCulture);
        throw new InvalidOperationException("The venue record has no usable RowVersion.");
    }

    /// <summary>選項缺席或型別錯誤表示權威資料不完整。</summary>
    private static int Choice(Entity row, string field) => row.Attributes.TryGetValue(field, out var value) &&
        value is OptionSetValue choice ? choice.Value : throw new InvalidOperationException("A venue option field is missing.");

    /// <summary>逐項映射穩定狀態值，不使用 enum 序數當作 D365 外部代碼。</summary>
    private static int ToChoice(VenueBookingState state) => state switch
    {
        VenueBookingState.Pending => Pending,
        VenueBookingState.Approved => Approved,
        VenueBookingState.Rejected => Rejected,
        VenueBookingState.Cancelled => Cancelled,
        VenueBookingState.Revoked => Revoked,
        VenueBookingState.Expired => Expired,
        _ => throw new ArgumentOutOfRangeException(nameof(state))
    };

    /// <summary>拒絕未知正式 Choice，避免把不同生命週期誤投影為可寫狀態。</summary>
    private static VenueBookingState FromChoice(int value) => value switch
    {
        Pending => VenueBookingState.Pending,
        Approved => VenueBookingState.Approved,
        Rejected => VenueBookingState.Rejected,
        Cancelled => VenueBookingState.Cancelled,
        Revoked => VenueBookingState.Revoked,
        Expired => VenueBookingState.Expired,
        _ => throw new InvalidOperationException("The venue status choice is unknown.")
    };

    /// <summary>逐項固定 intent Choice，與宣告順序無關。</summary>
    private static int ToChoice(VenueIntentKind kind) => kind switch
    {
        VenueIntentKind.OpenApproval => 100000000,
        VenueIntentKind.ScheduleReminder => 100000001,
        VenueIntentKind.ScheduleEscalation => 100000002,
        VenueIntentKind.ScheduleExpiry => 100000003,
        VenueIntentKind.RemindApprovers => 100000004,
        VenueIntentKind.EscalateApproval => 100000005,
        VenueIntentKind.UpsertCalendar => 100000006,
        VenueIntentKind.RemoveCalendar => 100000007,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    /// <summary>檢查 EntityReference 的邏輯實體與正式主鍵，避免只比 GUID 而跨表混用。</summary>
    private static bool ReferenceMatches(Entity row, string field, string target, Guid id) =>
        row.GetAttributeValue<EntityReference>(field) is { } reference && reference.LogicalName == target &&
        reference.Id == id && id != Guid.Empty;

    /// <summary>原請求摘要只接受完整小寫十六進位字串。</summary>
    private static bool IsLowerHex(string value) => value.Length == 64 && value.All(character =>
        character is >= '0' and <= '9' or >= 'a' and <= 'f');

    /// <summary>從已確認 UTC 欄位讀取無偏移時間，不允許主機本地時區替資料補值。</summary>
    private static DateTimeOffset ReadUtc(Entity row, string field) =>
        row.GetAttributeValue<DateTime>(field) is { Kind: DateTimeKind.Utc } value
            ? new DateTimeOffset(value)
            : throw new InvalidOperationException("A venue timestamp is missing or not UTC.");

    /// <summary>把 Dataverse duplicate fault 限定於已知唯一鍵錯誤，其他錯誤保留為未知結果。</summary>
    private static bool IsDuplicateFault(FaultException<OrganizationServiceFault> exception) =>
        exception.Detail?.ErrorCode is DuplicateKey or DuplicateRecord ||
        exception.Detail is ExecuteTransactionFault { ErrorCode: DuplicateKey or DuplicateRecord };

    /// <summary>只把明確的記錄不存在 SDK 錯誤轉成查無，不吞掉權限、逾時或網路錯誤。</summary>
    private static bool IsNotFound(FaultException<OrganizationServiceFault> exception) => exception.Detail?.ErrorCode == unchecked((int)0x80040217);

    /// <summary>精確辨識 RowVersion 衝突，未知交易 fault 不做自動重送。</summary>
    private static bool IsVersionConflict(FaultException<OrganizationServiceFault> exception) =>
        exception.Detail?.ErrorCode == ChangedVersion || exception.Detail is ExecuteTransactionFault { ErrorCode: ChangedVersion };
}
