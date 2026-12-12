/*
 * 檔案整體說明
 *
 * 目的與定位：G2-6 財務代登、單人核銷與唯一 F8 稽核的 Dataverse 交易。呼叫端只能指定先前
 * 已驗證的原草稿或收費原案，金額、操作者及時間在本次短期租約內重新建立權威對應。
 * 主要流程：重新驗證財務能力與該權限列版本，代登用教會＋草稿 operation 固定原號；核銷
 * 同時 CAS 原費用、預約與奉獻，收費、核銷及稽核全部在同一交易。
 * 使用邊界與維護：只對 goodshepherd20 的有效測試教會有作用，schema 或授權缺失就拒寫。
 * 專用 F8 觸碰欄及支票映射尚待 Published 讀回。任何未知提交都先歸還原租約，只讀相同
 * 原鍵與稽核，無重送寫入。SDK 工作由借用租約確定釋放，候選無全域快取、背景重試或跨租戶保存。
 * 驗證以合成交易檢查重送／撤權與原鍵後讀回，實機由同一 F12 測試教會做精確清理。
 */
using System.Runtime.ExceptionServices;
using System.ServiceModel;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Access;
using SpeechMessageProducts.GoodShepherd.Core.OfferingPayments;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessageProducts.GoodShepherd2.Web.Offering;

/// <summary>集中執行原代登草稿與同教會奉獻收費單的財務寫入。</summary>
internal sealed partial class D365OfferingAuthorityStore
{
    private const string AuditTable = "new_auditentry";
    private const string AuditEvent = "new_eventid";
    private const string CashAuditField = "offering.cash";
    private const string FeeActor = "new_keyin_contact_new_fee";
    private const string PaymentMethod = "new_pay_way";
    private const string DraftOperation = "new_operationid";
    private const string DraftCategory = "new_offeringcategoryid";
    private const string DraftDonor = "new_donorcontactid";

    /// <summary>重新讀取同財務人的代登原草稿，以固定原單、當次權限及唯一稽核原子入帳。</summary>
    public async Task<Guid?> RecordCashAsync(OfferingCashEntry entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var actor = entry.Actor;
        var ct = cancellationToken;
        if (entry.DelegationId == Guid.Empty || entry.DonorContactId == Guid.Empty ||
            entry.CategoryId == Guid.Empty || entry.Amount is <= 0 or > int.MaxValue ||
            decimal.Truncate(entry.Amount) != entry.Amount || entry.Note is { Length: > 120 } ||
            !await AllowsOfferingAsync(actor, OfferingEndpoints.CashFeature, AccessOperation.Create, ct)
                .ConfigureAwait(false))
            return null;

        Guid key = DeterministicGuid.Create("gs2.offering.cash", actor.ChurchId, entry.DelegationId);
        string order = "GS2D" + key.ToString("N");
        Guid feeId = LedgerId(FeeTable, actor.ChurchId, order);
        var method = CashMethod(entry.Method);
        var at = WholeUtcSecond((clock ?? TimeProvider.System).GetUtcNow());
        bool attempted = false;
        try
        {
            return GoodShepherd2SchedulingCrmLease.Execute<Guid?>(manager,
                D365TenantApplicationAccountLookup.TestOrganizationId, service =>
                {
                    RequireCashDraftMetadata(service, ct);
                    RequireFinanceFenceMetadata(service, includeCashDraft: true, ct);
                    RequireCashLedgerMetadata(service, method.Fee, method.Dedication, method.Status, ct);
                    RequireAuditMetadata(service, ct);
                    var draft = FindCashDraft(service, actor.ChurchId, entry.DelegationId, ct);
                    if (!MatchesCashDraft(draft, entry, method.Draft)) return null;

                    Guid twd = ReadTwdCurrency(service, ct);
                    var writes = BuildFinanceFences(service, actor, OfferingEndpoints.CashFeature,
                        AccessOperation.Create, entry.DonorContactId, entry.CategoryId, draft, ct);
                    if (writes is null) return null;
                    if (ReadCashResult(service, entry, order, key, feeId, twd, method.Fee, ct)) return feeId;

                    var (booking, dedication, fee) = BuildLedgerRows(actor.ChurchId, entry.DonorContactId,
                        entry.CategoryId, order, entry.Amount, twd, at, method.Fee, method.Dedication, method.Status);
                    fee[FeeActor] = new EntityReference("contact", actor.ContactId);
                    if (entry.Note is not null) booking["new_explain"] = entry.Note;
                    writes.Add(new CreateRequest { Target = booking });
                    writes.Add(new CreateRequest { Target = dedication });
                    writes.Add(new CreateRequest { Target = fee });
                    writes.Add(BuildFinancialAudit(actor, key, at, feeId, CashAuditField, "錄入", "奉獻代登"));
                    ct.ThrowIfCancellationRequested();
                    attempted = true;
                    ExecuteFinancialWrites(service, writes, ct);
                    if (!ReadCashResult(service, entry, order, key, feeId, twd, method.Fee, ct))
                        throw new InvalidOperationException(ContractUnavailable);
                    return feeId;
                }, ct);
        }
        catch (Exception failure) when (attempted && !ct.IsCancellationRequested)
        {
            bool recovered = false;
            try
            {
                if (await AllowsOfferingAsync(actor, OfferingEndpoints.CashFeature, AccessOperation.Create, ct)
                    .ConfigureAwait(false))
                    recovered = GoodShepherd2SchedulingCrmLease.Execute(manager,
                        D365TenantApplicationAccountLookup.TestOrganizationId, service =>
                        {
                            RequireAuditMetadata(service, ct);
                            var twd = RequireReceiptSchema(service, ct);
                            return ReadCashResult(service, entry, order, key, feeId, twd, method.Fee, ct);
                        }, ct);
            }
            catch (Exception readbackFailure) when (!ct.IsCancellationRequested)
            {
                ExceptionReporting.Report(readbackFailure, "GoodShepherd2.OfferingCash.Readback", ct);
            }
            if (!IsOfferingVersionConflict(failure))
                ExceptionReporting.Report(failure, "GoodShepherd2.OfferingCash.Commit", ct);
            if (recovered && await AllowsOfferingAsync(actor, OfferingEndpoints.CashFeature, AccessOperation.Create, ct)
                    .ConfigureAwait(false)) return feeId;

            ct.ThrowIfCancellationRequested();
            if (IsOfferingVersionConflict(failure)) return null;
            ExceptionDispatchInfo.Capture(failure).Throw();
            throw;
        }
    }

    /// <summary>先驗財務權限及原費用版本，再以同一交易核銷並寫入唯一稽核。</summary>
    public async Task<OfferingReconciliation> TryReconcileAsync(OfferingActor actor,
        OfferingFeeForReconciliation expected, DateTimeOffset reconciledAt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(expected);
        var ct = cancellationToken;
        if (expected.ChurchId != actor.ChurchId || expected.FeeId == Guid.Empty) return OfferingReconciliation.NotFound;
        if (reconciledAt == default || string.IsNullOrWhiteSpace(expected.Version))
            throw new ArgumentException("The offering reconciliation snapshot is incomplete.", nameof(expected));
        if (!await AllowsOfferingAsync(actor, OfferingEndpoints.ReconciliationFeature, AccessOperation.Update, ct)
                .ConfigureAwait(false))
            return OfferingReconciliation.Forbidden;

        Guid eventId = DeterministicGuid.Create("gs2.offering.reconcile", actor.ChurchId, expected.FeeId);
        var at = WholeUtcSecond(reconciledAt);
        bool attempted = false;
        try
        {
            return GoodShepherd2SchedulingCrmLease.Execute(manager,
                D365TenantApplicationAccountLookup.TestOrganizationId, service =>
                {
                    var twd = RequireReceiptSchema(service, ct);
                    var fee = FindReceiptRow(service, actor.ChurchId, expected.FeeId, twd, ct);
                    if (fee is null) return OfferingReconciliation.NotFound;
                    if (fee.Id != expected.FeeId) throw new InvalidOperationException(ContractUnavailable);
                    var receipt = ProjectReceipt(fee, actor.ChurchId, twd);
                    if (receipt.ReconciledAt is not null) return OfferingReconciliation.AlreadyReconciled;
                    if (fee.RowVersion != expected.Version || expected.IsReconciled)
                        return OfferingReconciliation.Conflict;

                    RequireReconcileMetadata(service, ct);
                    RequireFinanceFenceMetadata(service, includeCashDraft: false, ct);
                    RequireAuditMetadata(service, ct);
                    var writes = BuildFinanceFences(service, actor, OfferingEndpoints.ReconciliationFeature,
                        AccessOperation.Update, receipt.ContactId, receipt.CategoryId, null, ct);
                    if (writes is null) return OfferingReconciliation.Forbidden;

                    var original = fee.GetAttributeValue<string>(OriginalOrder);
                    var bookingRef = fee.GetAttributeValue<EntityReference>(FeeBooking);
                    if (original is not { Length: > 0 and <= 40 } || bookingRef is null)
                        throw new InvalidOperationException(ContractUnavailable);
                    StageOfferingReconciliation(service, writes, actor, fee, original, bookingRef.Id, receipt.ContactId,
                        receipt.CategoryId, eventId, at, ct);
                    ct.ThrowIfCancellationRequested();
                    attempted = true;
                    ExecuteFinancialWrites(service, writes, ct);
                    if (CheckReconciledResult(service, actor, expected.FeeId, eventId, twd, ct)
                        != OfferingReconciliation.Reconciled)
                        throw new InvalidOperationException(ContractUnavailable);
                    return OfferingReconciliation.Reconciled;
                }, ct);
        }
        catch (Exception failure) when (attempted && !ct.IsCancellationRequested)
        {
            OfferingReconciliation? recovered = null;
            try
            {
                if (!await AllowsOfferingAsync(actor, OfferingEndpoints.ReconciliationFeature, AccessOperation.Update,
                        ct).ConfigureAwait(false))
                    return OfferingReconciliation.Forbidden;
                recovered = GoodShepherd2SchedulingCrmLease.Execute(manager,
                    D365TenantApplicationAccountLookup.TestOrganizationId, service =>
                    {
                        RequireAuditMetadata(service, ct);
                        var twd = RequireReceiptSchema(service, ct);
                        return CheckReconciledResult(service, actor, expected.FeeId, eventId, twd, ct);
                    }, ct);
            }
            catch (Exception readbackFailure) when (!ct.IsCancellationRequested)
            {
                ExceptionReporting.Report(readbackFailure, "GoodShepherd2.OfferingReconcile.Readback", ct);
            }
            if (!IsOfferingVersionConflict(failure))
                ExceptionReporting.Report(failure, "GoodShepherd2.OfferingReconcile.Commit", ct);
            if (recovered is { } disposition && await AllowsOfferingAsync(actor, OfferingEndpoints.ReconciliationFeature,
                    AccessOperation.Update, ct).ConfigureAwait(false))
                return disposition;

            ct.ThrowIfCancellationRequested();
            if (IsOfferingVersionConflict(failure)) return OfferingReconciliation.Conflict;
            ExceptionDispatchInfo.Capture(failure).Throw();
            throw;
        }
    }

    /// <summary>驗證三列同一原號與關聯，並以原費用／預約／奉獻的版本和唯一稽核組成更新批次。</summary>
    private static void StageOfferingReconciliation(IOrganizationService service, OrganizationRequestCollection writes,
        OfferingActor actor, Entity fee, string order, Guid bookingId, Guid donorId, Guid categoryId, Guid eventId,
        DateTimeOffset at, CancellationToken ct)
    {
        var booking = ReadByOrder(service, BookingTable, order, new ColumnSet(OriginalOrder, BookingContact, Category,
            ReconciledOn, ReconciledBy, "statecode", "versionnumber"), ct);
        var dedication = ReadByOrder(service, DedicationTable, order, new ColumnSet(OriginalOrder, DedicationContact,
            DedicationBooking, ReconciledOn, ReconciledBy, "statecode", "versionnumber"), ct);
        if (booking is null || booking.Id != bookingId || !MatchesReference(booking, BookingContact, "contact", donorId) ||
            !MatchesReference(booking, Category, "new_offeringcategory", categoryId) || dedication is null ||
            !MatchesReference(dedication, DedicationBooking, BookingTable, bookingId) ||
            !MatchesReference(dedication, DedicationContact, "contact", donorId))
            throw new InvalidOperationException(ContractUnavailable);

        foreach (var source in new[] { booking, dedication })
        {
            if (source.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
                source.GetAttributeValue<DateTime?>(ReconciledOn) is not null ||
                source.GetAttributeValue<EntityReference>(ReconciledBy) is not null)
                throw new InvalidOperationException(ContractUnavailable);
            writes.Add(CompareAndSet(source, new Entity(source.LogicalName, source.Id)
            {
                [ReconciledOn] = at.UtcDateTime,
                [ReconciledBy] = new EntityReference("contact", actor.ContactId)
            }));
        }
        writes.Add(CompareAndSet(fee, new Entity(FeeTable, fee.Id) { [FinanceTouch] = eventId.ToString("D") }));
        writes.Add(BuildFinancialAudit(actor, eventId, at, fee.Id, ReconciledOn, "已核銷", "奉獻核銷"));
    }

    /// <summary>確認原代登草稿的發起人、奉獻者、教會與金額完全匹配，拒絕同鍵換內容。</summary>
    private static bool MatchesCashDraft(Entity? row, OfferingCashEntry entry, int method) =>
        row is { LogicalName: CashDraftTable } && row.Id != Guid.Empty &&
        row.GetAttributeValue<OptionSetValue>("statecode") is { Value: 0 } &&
        MatchesReference(row, "new_tenantid", "account", entry.Actor.ChurchId) &&
        MatchesReference(row, "new_actorcontactid", "contact", entry.Actor.ContactId) &&
        MatchesReference(row, DraftDonor, "contact", entry.DonorContactId) &&
        MatchesReference(row, DraftCategory, "new_offeringcategory", entry.CategoryId) &&
        row.GetAttributeValue<string>(DraftOperation) == entry.DelegationId.ToString("D") &&
        row.GetAttributeValue<int?>("new_amount") == entry.Amount &&
        row.GetAttributeValue<string>("new_note") == entry.Note &&
        row.GetAttributeValue<OptionSetValue>("new_method")?.Value == method;

    /// <summary>只由原費用、同教會唯一稽核及原案關聯判斷代登回覆遺失後的結果。</summary>
    private static bool ReadCashResult(IOrganizationService service, OfferingCashEntry entry, string order,
        Guid eventId, Guid feeId, Guid twd, int method, CancellationToken ct)
    {
        var actor = entry.Actor;
        var fee = FindReceiptRow(service, actor.ChurchId, feeId, twd, ct);
        var audit = FindOfferingAudit(service, actor.ChurchId, eventId, ct);
        if (fee is null && audit is null) return false;
        if (fee is null || audit is null || fee.Id != feeId || fee.GetAttributeValue<string>(OriginalOrder) != order)
            throw new InvalidOperationException(ContractUnavailable);

        var receipt = ProjectReceipt(fee, actor.ChurchId, twd);
        var storedFee = ReadByOrder(service, FeeTable, order, new ColumnSet(OriginalOrder, FeeActor, PaymentMethod, "new_paymentoutcome"), ct);
        var dedication = ReadByOrder(service, DedicationTable, order, new ColumnSet(OriginalOrder, Currency,
            DedicationContact, DedicationBooking, "new_dedication_amount"), ct);
        var booking = ReadByOrder(service, BookingTable, order, new ColumnSet(OriginalOrder, Currency, BookingContact,
            Category, "new_dedication_amount", "new_explain"), ct);
        var bookingId = LedgerId(BookingTable, actor.ChurchId, order);
        if (receipt.ContactId != entry.DonorContactId || receipt.CategoryId != entry.CategoryId ||
            receipt.Amount != entry.Amount || storedFee?.Id != feeId ||
            !MatchesReference(storedFee, FeeActor, "contact", actor.ContactId) ||
            storedFee.GetAttributeValue<OptionSetValue>(PaymentMethod)?.Value != method ||
            storedFee.GetAttributeValue<OptionSetValue>("new_paymentoutcome") is not { Value: 100000000 } ||
            !MatchesReference(fee, FeeBooking, BookingTable, bookingId) ||
            !MatchesCashLedger(booking, BookingTable, bookingId, BookingContact, entry, order, twd) ||
            !MatchesReference(booking!, Category, "new_offeringcategory", entry.CategoryId) ||
            booking!.GetAttributeValue<string>("new_explain") != entry.Note ||
            !MatchesCashLedger(dedication, DedicationTable, LedgerId(DedicationTable, actor.ChurchId, order),
                DedicationContact, entry, order, twd) ||
            !MatchesReference(dedication!, DedicationBooking, BookingTable, bookingId) ||
            !MatchesOfferingAudit(audit, actor.ChurchId, eventId, feeId, CashAuditField, actor.ContactId))
            throw new InvalidOperationException(ContractUnavailable);
        return true;
    }

    /// <summary>驗代登產生的奉獻與預約都是原號／原奉獻者及固定 TWD 金額。</summary>
    private static bool MatchesCashLedger(Entity? row, string table, Guid id, string contactField,
        OfferingCashEntry entry, string order, Guid twd) =>
        row is not null && row.LogicalName == table && row.Id == id &&
        row.GetAttributeValue<string>(OriginalOrder) == order &&
        MatchesReference(row, contactField, "contact", entry.DonorContactId) &&
        MatchesReference(row, Currency, "transactioncurrency", twd) &&
        row.GetAttributeValue<Money>("new_dedication_amount")?.Value == entry.Amount;

    /// <summary>核銷寫入後重查原費用、預約、奉獻及同一事件，才確認該次核銷已落地。</summary>
    private static OfferingReconciliation? CheckReconciledResult(IOrganizationService service, OfferingActor actor,
        Guid feeId, Guid eventId, Guid twd, CancellationToken ct)
    {
        var fee = FindReceiptRow(service, actor.ChurchId, feeId, twd, ct);
        if (fee is null || fee.Id != feeId) return null;
        var receipt = ProjectReceipt(fee, actor.ChurchId, twd);
        if (receipt.ReconciledAt is not { } at) return null;
        var audit = FindOfferingAudit(service, actor.ChurchId, eventId, ct);
        if (audit is null) return null;

        var by = ReadReceiptLink(fee, "booking", BookingTable, ReconciledBy) as EntityReference;
        if (by is null || !MatchesOfferingAudit(audit, actor.ChurchId, eventId, feeId, ReconciledOn, by.Id) ||
            audit.GetAttributeValue<DateTime?>("new_at") is not { } auditAt || auditAt != at.UtcDateTime ||
            fee.GetAttributeValue<string>(OriginalOrder) is not { Length: > 0 and <= 40 } order)
            throw new InvalidOperationException(ContractUnavailable);
        var dedication = ReadByOrder(service, DedicationTable, order, new ColumnSet(OriginalOrder, DedicationBooking,
            DedicationContact, ReconciledBy, ReconciledOn), ct);
        if (dedication is null || dedication.GetAttributeValue<DateTime?>(ReconciledOn) != at.UtcDateTime ||
            !MatchesReference(dedication, ReconciledBy, "contact", by.Id) ||
            !MatchesReference(dedication, DedicationContact, "contact", receipt.ContactId) ||
            !MatchesReference(dedication, DedicationBooking, BookingTable, fee.GetAttributeValue<EntityReference>(FeeBooking).Id))
            throw new InvalidOperationException(ContractUnavailable);
        return by.Id == actor.ContactId ? OfferingReconciliation.Reconciled : OfferingReconciliation.AlreadyReconciled;
    }

    /// <summary>使用 F8 的既有欄名，由伺服器事件鍵識別一次原子財務異動。</summary>
    private static CreateRequest BuildFinancialAudit(OfferingActor actor, Guid eventId, DateTimeOffset time, Guid feeId,
        string field, string after, string title) =>
        new()
        {
            Target = new Entity(AuditTable)
            {
                ["new_name"] = title,
                ["new_entity"] = FeeTable,
                ["new_recordid"] = feeId.ToString("D"),
                [AuditEvent] = eventId.ToString("D"),
                ["new_correlationid"] = eventId.ToString("D"),
                ["new_field"] = field,
                ["new_after"] = after,
                ["new_actorcontactid"] = new EntityReference("contact", actor.ContactId),
                ["new_tenantid"] = new EntityReference("account", actor.ChurchId),
                ["new_at"] = time.UtcDateTime
            }
        };

    /// <summary>讀同教會的唯一稽核原事件，拒絕重複或 SDK 回傳不完整。</summary>
    private static Entity? FindOfferingAudit(IOrganizationService service, Guid churchId, Guid eventId, CancellationToken ct)
    {
        var query = new QueryExpression(AuditTable)
        {
            ColumnSet = new ColumnSet("new_tenantid", AuditEvent, "new_field", "new_entity", "new_recordid",
                "new_actorcontactid", "new_at"),
            TopCount = 2
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, churchId);
        query.Criteria.AddCondition(AuditEvent, ConditionOperator.Equal, eventId.ToString("D"));
        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is not { MoreRecords: false } || rows.Entities.Count > 1)
            throw new InvalidOperationException(ContractUnavailable);
        return rows.Entities.SingleOrDefault();
    }

    /// <summary>只在稽核精確屬同一教會、原事件、原收費列與操作者時當作證據。</summary>
    private static bool MatchesOfferingAudit(Entity audit, Guid churchId, Guid eventId, Guid feeId, string field,
        Guid actorId) =>
        audit.LogicalName == AuditTable && audit.Id != Guid.Empty &&
        MatchesReference(audit, "new_tenantid", "account", churchId) &&
        MatchesReference(audit, "new_actorcontactid", "contact", actorId) &&
        audit.GetAttributeValue<string>(AuditEvent) == eventId.ToString("D") &&
        audit.GetAttributeValue<string>("new_entity") == FeeTable &&
        audit.GetAttributeValue<string>("new_recordid") == feeId.ToString("D") &&
        audit.GetAttributeValue<string>("new_field") == field;

    /// <summary>驗既有稽核表原序 Active 鍵、權威 Lookup、正式 GUID 格式及 UTC 欄型。</summary>
    private static void RequireAuditMetadata(IOrganizationService service, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var result = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = AuditTable,
            EntityFilters = EntityFilters.Entity | EntityFilters.Attributes | EntityFilters.Relationships,
            RetrieveAsIfPublished = false
        }) as RetrieveEntityResponse;
        ct.ThrowIfCancellationRequested();
        if (result?.EntityMetadata is not { LogicalName: AuditTable, PrimaryIdAttribute: "new_auditentryid",
                OwnershipType: OwnershipTypes.OrganizationOwned } metadata ||
            metadata.Keys?.Count(key => key.LogicalName == "new_ak_auditevent" &&
                key.EntityKeyIndexStatus == EntityKeyIndexStatus.Active &&
                key.KeyAttributes is [AuditEvent, "new_tenantid"]) != 1 ||
            !HasString(metadata, AuditEvent, 36, true) || !HasString(metadata, "new_recordid", 36, false) ||
            !HasLookup(metadata, "new_actorcontactid", "contact", false) ||
            !HasLookup(metadata, "new_tenantid", "account", true) ||
            !HasLedgerDate(metadata, "new_at", DateTimeFormat.DateAndTime))
            throw new InvalidOperationException(ContractUnavailable);
    }

    /// <summary>驗收費、奉獻的既有付款型別與代登必要欄位。支票在對應 Choice 發布前不得寫入。</summary>
    private static void RequireCashLedgerMetadata(IOrganizationService service, int feeMethod, int dedicationMethod,
        int status, CancellationToken ct)
    {
        var fee = ReadLedgerMetadata(service, FeeTable, "new_ak_fee_orderno", ct);
        var dedication = ReadLedgerMetadata(service, DedicationTable, "new_ak_dedication_orderno", ct);
        var booking = ReadLedgerMetadata(service, BookingTable, "new_ak_dedicationbooking_orderno", ct);
        if (!HasLookup(booking, BookingContact, "contact", false) ||
            !HasLookup(booking, Category, "new_offeringcategory", false) ||
            !HasLedgerFields<MoneyAttributeMetadata>(booking, "new_dedication_amount", "new_dedication_paid",
                "new_not_yet_paid") || !HasLedgerFields<MemoAttributeMetadata>(booking, "new_explain") ||
            !HasLedgerChoice(booking, "new_dedication_booking_status", 100000002) ||
            !HasLookup(dedication, DedicationContact, "contact", false) ||
            !HasLookup(dedication, DedicationBooking, BookingTable, false) ||
            !HasLedgerFields<MoneyAttributeMetadata>(dedication, "new_dedication_amount") ||
            !HasLedgerDate(dedication, "new_dedication_date", DateTimeFormat.DateOnly) ||
            !HasLedgerChoice(dedication, PaymentMethod, dedicationMethod) ||
            !HasLookup(fee, FeeContact, "contact", false) || !HasLookup(fee, FeeBooking, BookingTable, false) ||
            !HasLookup(fee, Category, "new_offeringcategory", false) || !HasLookup(fee, FeeActor, "contact", false) ||
            !HasLedgerFields<MoneyAttributeMetadata>(fee, "new_fee_shoud_pay", "new_fee_really_paid") ||
            !HasLedgerDate(fee, "new_pay_date", DateTimeFormat.DateOnly) ||
            !HasLedgerChoice(fee, PaymentMethod, feeMethod) || !HasLedgerChoice(fee, "new_pay_status", status) ||
            !HasLedgerChoice(fee, "new_paymentoutcome", 100000000))
            throw new InvalidOperationException(ContractUnavailable);
    }

    /// <summary>核銷不可改寫金額，收費只用獨立觸碰欄 CAS；奉獻保留既有核銷人與 UTC 欄。</summary>
    private static void RequireReconcileMetadata(IOrganizationService service, CancellationToken ct)
    {
        RequireFinanceTouch(service, FeeTable, ct);
        var dedication = ReadLedgerMetadata(service, DedicationTable, "new_ak_dedication_orderno", ct);
        if (!HasLookup(dedication, ReconciledBy, "contact", false) ||
            !HasLedgerDate(dedication, ReconciledOn, DateTimeFormat.DateAndTime))
            throw new InvalidOperationException(ContractUnavailable);
    }

    /// <summary>按舊收費方式保留各表映射，支票 100000009 是待線 C 預檢的只新增選項。</summary>
    private static (int Draft, int Fee, int Dedication, int Status) CashMethod(OfferingMethod method) => method switch
    {
        OfferingMethod.Cash => (100000000, 100000000, 100000000, 100000003),
        OfferingMethod.Atm => (100000001, 100000002, 100000002, 100000002),
        OfferingMethod.Transfer => (100000002, 100000006, 100000002, 100000004),
        OfferingMethod.Cheque => (100000003, 100000009, 100000009, 100000009),
        _ => throw new ArgumentOutOfRangeException(nameof(method))
    };

    /// <summary>以 SDK 既有秒精度保存稽核及核銷，避免重讀時毫秒造成假衝突。</summary>
    private static DateTimeOffset WholeUtcSecond(DateTimeOffset at)
    {
        var utc = at.UtcDateTime;
        return new DateTimeOffset(new DateTime(utc.Ticks - utc.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc));
    }

    /// <summary>同一原子提交必須得到正式 SDK 回應。取消及故障會由租約 owner 清理。</summary>
    private static void ExecuteFinancialWrites(IOrganizationService service, OrganizationRequestCollection writes,
        CancellationToken ct)
    {
        if (service.Execute(new ExecuteTransactionRequest { Requests = writes, ReturnResponses = false })
            is not ExecuteTransactionResponse)
            throw new InvalidOperationException(ContractUnavailable);
        ct.ThrowIfCancellationRequested();
    }

    /// <summary>預期 RowVersion 衝突不是未處理故障，其他 SDK 失敗保留堆疊與診斷。</summary>
    private static bool IsOfferingVersionConflict(Exception failure) =>
        failure is FaultException<OrganizationServiceFault> { Detail.ErrorCode: VersionMismatch };
}
