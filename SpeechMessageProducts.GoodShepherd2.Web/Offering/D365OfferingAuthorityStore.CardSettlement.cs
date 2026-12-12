/*
 * 檔案整體說明
 *
 * 目的與定位：G2-6 信用卡奉獻的 Dataverse 入帳交易，由 Core 驗證銀行明示幣別及原單後呼叫。
 * 主要流程：在固定測試組織租約內核對已發布原單鍵、欄位與 TWD 幣別，重讀原意圖及會友／類別。
 * 同一交易以原 RowVersion 更新意圖，並固定建立奉獻預約、奉獻及收費三筆資料。只在完整核對
 * 三筆結果之後才回傳成功；回覆遺失以新租約讀相同主鍵，未重送寫入。
 * 使用邊界與維護：只接收產品 Core 依銀行權威證據產生的候選。原教會、會友、金額、類別及
 * 訂單號全部來自同一筆已保存意圖。合成或外部請求不能直接把銀行回跳當成核准。SDK 與候選
 * 資料由單次同步租約擁有，呼叫前後檢查取消，逾時沿既有連線管理器，先釋放原租約再讀回。
 * 本檔無快取、背景作業或付款傳輸資源。線 C 發布結構前由 metadata 守門拒絕寫入，測試以
 * 合成 SDK 驗原子提交與精確回收路徑，合成證據不代表沙箱付款成功。
 */
using System.Runtime.ExceptionServices;
using System.ServiceModel;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd.Core.OfferingPayments;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessageProducts.GoodShepherd2.Web.Offering;

/// <summary>在已發布的三個原單鍵上原子持久化奉獻款項與付款意圖。</summary>
internal sealed partial class D365OfferingAuthorityStore
{
    private const string BookingTable = "new_dedication_booking";
    private const string DedicationTable = "new_dedication";
    private const string FeeTable = "new_fee";
    private const string OriginalOrder = "new_merchantorderno";
    private const string BookingContact = "new_contact_new_dedication_booking";
    private const string DedicationContact = "new_contact_new_dedication";
    private const string FeeContact = "new_contact_new_fee";
    private const string DedicationBooking = "new_dedication_booking_new_dedication";
    private const string FeeBooking = "new_dedication_booking_new_fee";
    private const string Category = "new_offeringcategoryid";
    private const string Currency = "transactioncurrencyid";

    /// <summary>以已驗的 Unknown 原意圖確認付款，CAS 及三筆入帳須在同一交易提交。</summary>
    /// <param name="expected">Core 已按教會、原單、金額及明示 TWD 比對的精確快照。</param>
    /// <param name="paidAt">驗證銀行結果的付款時間，寫入 UTC。</param>
    /// <param name="cancellationToken">單次操作停止訊號，由呼叫端持有。</param>
    /// <returns>同一原單及三筆入帳完整讀回時為 true。競爭失敗則由呼叫端再讀原單。</returns>
    public Task<bool> TryConfirmCardAsync(OfferingCardOrder expected, DateTimeOffset paidAt,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(expected);
        cancellationToken.ThrowIfCancellationRequested();
        if (expected.State != OfferingCardState.Unknown || paidAt == default ||
            expected.DraftId == Guid.Empty || expected.ChurchId == Guid.Empty || expected.ContactId == Guid.Empty ||
            expected.CategoryId == Guid.Empty || string.IsNullOrWhiteSpace(expected.Version) ||
            expected.MerchantProfile != OfferingEndpoints.Profile ||
            expected.OrderNumber != "GS2O" + expected.DraftId.ToString("N") ||
            expected.Amount is < 1m or > 2_000_000m || decimal.Truncate(expected.Amount) != expected.Amount)
            return Task.FromResult(false);

        var ct = cancellationToken;
        bool attempted = false;
        try
        {
            return Task.FromResult(GoodShepherd2SchedulingCrmLease.Execute(manager,
                D365TenantApplicationAccountLookup.TestOrganizationId, service =>
                {
                    RequireIntentMetadata(service, ct);
                    RequireLedgerMetadata(service, ct);
                    var row = QueryUnique(service, "new_merchantkey", MerchantKey(expected.MerchantProfile,
                        expected.OrderNumber), ct);
                    if (row is null || row.Id != expected.DraftId ||
                        !MatchesReference(row, "new_tenantid", "account", expected.ChurchId) ||
                        !MatchesReference(row, "new_contactid", "contact", expected.ContactId))
                        return false;
                    var current = ProjectCard(row, expected.ChurchId, expected.ContactId);
                    if (current != expected) return false;
                    EnsureActorScope(service, current.ChurchId, current.ContactId, current.CategoryId, ct);
                    Guid twd = ReadTwdCurrency(service, ct);
                    var requests = BuildCardSettlement(current, twd, paidAt);
                    ct.ThrowIfCancellationRequested();
                    attempted = true;
                    if (service.Execute(new ExecuteTransactionRequest { Requests = requests, ReturnResponses = false })
                        is not ExecuteTransactionResponse)
                        throw new InvalidOperationException("The offering settlement transaction was not confirmed.");
                    if (!ReadCardSettlement(service, expected, twd, ct))
                        throw new InvalidOperationException("The committed offering settlement could not be read back.");
                    return true;
                }, ct));
        }
        catch (Exception failure) when (attempted && !ct.IsCancellationRequested)
        {
            if (failure is not FaultException<OrganizationServiceFault> { Detail.ErrorCode: VersionMismatch })
                ExceptionReporting.Report(failure, "GoodShepherd2.OfferingSettlement.Commit", ct);
            try
            {
                var recovered = GoodShepherd2SchedulingCrmLease.Execute(manager,
                    D365TenantApplicationAccountLookup.TestOrganizationId, service =>
                    {
                        RequireIntentMetadata(service, ct);
                        RequireLedgerMetadata(service, ct);
                        EnsureActorScope(service, expected.ChurchId, expected.ContactId, expected.CategoryId, ct);
                        return ReadCardSettlement(service, expected, ReadTwdCurrency(service, ct), ct);
                    }, ct);
                if (recovered) return Task.FromResult(true);
                if (failure is FaultException<OrganizationServiceFault> { Detail.ErrorCode: VersionMismatch })
                    return Task.FromResult(false);
            }
            catch (Exception readbackFailure) when (!ct.IsCancellationRequested)
            {
                ExceptionReporting.Report(readbackFailure, "GoodShepherd2.OfferingSettlement.Readback", ct);
            }
            ExceptionDispatchInfo.Capture(failure).Throw();
            throw;
        }
    }

    /// <summary>使用同一意圖的固定主鍵與三把原單鍵，跨程序重送仍只能建立一組資料列。</summary>
    private static OrganizationRequestCollection BuildCardSettlement(OfferingCardOrder order, Guid twd,
        DateTimeOffset paidAt)
    {
        var (booking, dedication, fee) = BuildLedgerRows(order.ChurchId, order.ContactId, order.CategoryId,
            order.OrderNumber, order.Amount, twd, paidAt, 100000001, 100000001, 100000001);
        var patch = new Entity(IntentTable, order.DraftId)
        {
            RowVersion = order.Version,
            ["new_intentstatus"] = new OptionSetValue(100000002),
            ["new_feeid"] = new EntityReference(FeeTable, fee.Id)
        };
        return
        [
            new CreateRequest { Target = booking },
            new CreateRequest { Target = dedication },
            new CreateRequest { Target = fee },
            new UpdateRequest { Target = patch, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches }
        ];
    }

    /// <summary>生成同一奉獻原號的三筆關聯列。卡付已驗結果與財務代登由各自呼叫端補入來源欄。</summary>
    private static (Entity Booking, Entity Dedication, Entity Fee) BuildLedgerRows(Guid churchId, Guid contactId,
        Guid categoryId, string orderNumber, decimal amount, Guid twd, DateTimeOffset paidAt,
        int feePayWay, int dedicationPayWay, int payStatus)
    {
        Guid bookingId = LedgerId(BookingTable, churchId, orderNumber);
        Guid feeId = LedgerId(FeeTable, churchId, orderNumber);
        var booking = new Entity(BookingTable, bookingId)
        {
            ["new_name"] = orderNumber,
            [OriginalOrder] = orderNumber,
            [BookingContact] = new EntityReference("contact", contactId),
            [Category] = new EntityReference("new_offeringcategory", categoryId),
            [Currency] = new EntityReference("transactioncurrency", twd),
            ["new_dedication_amount"] = new Money(amount),
            ["new_dedication_paid"] = new Money(amount),
            ["new_not_yet_paid"] = new Money(0m),
            ["new_dedication_booking_status"] = new OptionSetValue(100000002)
        };
        var dedication = new Entity(DedicationTable, LedgerId(DedicationTable, churchId, orderNumber))
        {
            ["new_name"] = orderNumber,
            [OriginalOrder] = orderNumber,
            [DedicationContact] = new EntityReference("contact", contactId),
            [DedicationBooking] = new EntityReference(BookingTable, bookingId),
            [Currency] = new EntityReference("transactioncurrency", twd),
            ["new_dedication_amount"] = new Money(amount),
            ["new_dedication_date"] = TaipeiDate(paidAt),
            ["new_pay_way"] = new OptionSetValue(dedicationPayWay)
        };
        var fee = new Entity(FeeTable, feeId)
        {
            ["new_name"] = orderNumber,
            [OriginalOrder] = orderNumber,
            [FeeContact] = new EntityReference("contact", contactId),
            [FeeBooking] = new EntityReference(BookingTable, bookingId),
            [Category] = new EntityReference("new_offeringcategory", categoryId),
            [Currency] = new EntityReference("transactioncurrency", twd),
            ["new_fee_shoud_pay"] = new Money(amount),
            ["new_fee_really_paid"] = new Money(amount),
            ["new_pay_date"] = TaipeiDate(paidAt),
            ["new_pay_status"] = new OptionSetValue(payStatus),
            ["new_pay_way"] = new OptionSetValue(feePayWay),
            ["new_paymentoutcome"] = new OptionSetValue(100000000)
        };
        return (booking, dedication, fee);
    }

    /// <summary>比較原意圖與全部收費關聯；回覆遺失只讀原主鍵與原單，不重新執行交易。</summary>
    private static bool ReadCardSettlement(IOrganizationService service, OfferingCardOrder expected, Guid twd,
        CancellationToken ct)
    {
        var intent = QueryUnique(service, "new_merchantkey", MerchantKey(expected.MerchantProfile,
            expected.OrderNumber), ct);
        if (intent is null || intent.Id != expected.DraftId)
            return false;
        var saved = ProjectCard(intent, expected.ChurchId, expected.ContactId);
        if (saved.State != OfferingCardState.Paid || saved.Version == expected.Version ||
            saved != (expected with { State = OfferingCardState.Paid, Version = saved.Version }))
            return false;

        Guid bookingId = SettlementId(BookingTable, expected);
        Guid feeId = SettlementId(FeeTable, expected);
        if (!MatchesReference(intent, "new_feeid", FeeTable, feeId)) return false;
        var booking = ReadByOrder(service, BookingTable, expected.OrderNumber,
            new ColumnSet(OriginalOrder, BookingContact, Currency, Category, "new_dedication_amount"), ct);
        var dedication = ReadByOrder(service, DedicationTable, expected.OrderNumber,
            new ColumnSet(OriginalOrder, DedicationContact, Currency, DedicationBooking, "new_dedication_amount"), ct);
        var fee = ReadByOrder(service, FeeTable, expected.OrderNumber, new ColumnSet(OriginalOrder, FeeContact,
            Currency, FeeBooking, Category, "new_fee_really_paid", "new_paymentoutcome"), ct);

        return SameSettlementRow(booking, BookingTable, bookingId, BookingContact,
                expected, twd, "new_dedication_amount") &&
            MatchesReference(booking!, Category, "new_offeringcategory", expected.CategoryId) &&
            SameSettlementRow(dedication, DedicationTable, SettlementId(DedicationTable, expected), DedicationContact,
                expected, twd, "new_dedication_amount") &&
            MatchesReference(dedication!, DedicationBooking, BookingTable, bookingId) &&
            SameSettlementRow(fee, FeeTable, feeId, FeeContact, expected, twd, "new_fee_really_paid") &&
            MatchesReference(fee!, FeeBooking, BookingTable, bookingId) &&
            MatchesReference(fee!, Category, "new_offeringcategory", expected.CategoryId) &&
            fee!.GetAttributeValue<OptionSetValue>("new_paymentoutcome") is { Value: 100000000 };
    }

    /// <summary>防止其他付款流程或錯範圍資料因有相同單號而覆蓋本筆結算。</summary>
    private static bool SameSettlementRow(Entity? row, string table, Guid id, string contactField,
        OfferingCardOrder order, Guid twd, string amountField) =>
        row is not null && row.LogicalName == table && row.Id == id &&
        row.GetAttributeValue<string>(OriginalOrder) == order.OrderNumber &&
        MatchesReference(row, contactField, "contact", order.ContactId) &&
        MatchesReference(row, Currency, "transactioncurrency", twd) &&
        row.GetAttributeValue<Money>(amountField)?.Value == order.Amount;

    /// <summary>按三個正式表各自的 Active 唯一鍵讀回，拒絕重複或 SDK 非完整回應。</summary>
    private static Entity? ReadByOrder(IOrganizationService service, string table, string order,
        ColumnSet columns, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var query = new QueryExpression(table) { ColumnSet = columns, TopCount = 2 };
        query.Criteria.AddCondition(OriginalOrder, ConditionOperator.Equal, order);
        var result = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (result is null || result.MoreRecords || result.Entities.Count > 1)
            throw new InvalidOperationException(ContractUnavailable);
        var row = result.Entities.SingleOrDefault();
        if (row is not null && (row.LogicalName != table || row.Id == Guid.Empty ||
            row.GetAttributeValue<string>(OriginalOrder) != order))
            throw new InvalidOperationException(ContractUnavailable);
        return row;
    }

    /// <summary>由本組織權威的唯一有效 TWD 幣別列取得 Lookup，避免沿用使用者／組織預設幣別。</summary>
    private static Guid ReadTwdCurrency(IOrganizationService service, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var query = new QueryExpression("transactioncurrency")
        {
            ColumnSet = new ColumnSet("isocurrencycode", "statecode"),
            TopCount = 2
        };
        query.Criteria.AddCondition("isocurrencycode", ConditionOperator.Equal, "TWD");
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        var result = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (result is not { MoreRecords: false } || result.Entities.Count != 1 ||
            result.Entities[0] is not { LogicalName: "transactioncurrency" } row || row.Id == Guid.Empty ||
            row.GetAttributeValue<string>("isocurrencycode") != "TWD" ||
            row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 })
            throw new InvalidOperationException(ContractUnavailable);
        return row.Id;
    }

    /// <summary>既有 D365 欄是臺北奉獻日期，銀行瞬間先換臺北日曆再寫 DateOnly。</summary>
    private static DateTime TaipeiDate(DateTimeOffset instant)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Taipei Standard Time");
        return DateTime.SpecifyKind(TimeZoneInfo.ConvertTime(instant, zone).Date, DateTimeKind.Unspecified);
    }

    /// <summary>以不含個資顯示值的正式教會／意圖主鍵固定三筆入帳的識別。</summary>
    private static Guid SettlementId(string table, OfferingCardOrder order) =>
        LedgerId(table, order.ChurchId, order.OrderNumber);

    /// <summary>以相同可信原號為卡付或人工代登構造穩定資料庫主鍵。</summary>
    private static Guid LedgerId(string table, Guid churchId, string orderNumber) =>
        DeterministicGuid.Create("gs2.offering.settlement", table, churchId, orderNumber);

    /// <summary>在讀寫前核對三表已發布證據。不可把名稱相似的 Choice、Lookup 或欄位當作同一形狀。</summary>
    private static void RequireLedgerMetadata(IOrganizationService service, CancellationToken ct)
    {
        var booking = ReadLedgerMetadata(service, BookingTable, "new_ak_dedicationbooking_orderno", ct);
        var dedication = ReadLedgerMetadata(service, DedicationTable, "new_ak_dedication_orderno", ct);
        var fee = ReadLedgerMetadata(service, FeeTable, "new_ak_fee_orderno", ct);
        if (!HasLookup(booking, BookingContact, "contact", false) ||
            !HasLookup(booking, Category, "new_offeringcategory", false) ||
            !HasLedgerFields<MoneyAttributeMetadata>(booking, "new_dedication_amount", "new_dedication_paid",
                "new_not_yet_paid") ||
            !HasLedgerChoice(booking, "new_dedication_booking_status", 100000002) ||
            !HasLookup(dedication, DedicationContact, "contact", false) ||
            !HasLookup(dedication, DedicationBooking, BookingTable, false) ||
            !HasLedgerFields<MoneyAttributeMetadata>(dedication, "new_dedication_amount") ||
            !HasLedgerDate(dedication, "new_dedication_date", DateTimeFormat.DateOnly) ||
            !HasLedgerChoice(dedication, "new_pay_way", 100000001) ||
            !HasLookup(fee, FeeContact, "contact", false) || !HasLookup(fee, FeeBooking, BookingTable, false) ||
            !HasLookup(fee, Category, "new_offeringcategory", false) ||
            !HasLedgerFields<MoneyAttributeMetadata>(fee, "new_fee_shoud_pay", "new_fee_really_paid") ||
            !HasLedgerDate(fee, "new_pay_date", DateTimeFormat.DateOnly) ||
            !HasLedgerChoice(fee, "new_pay_status", 100000001) ||
            !HasLedgerChoice(fee, "new_pay_way", 100000001) ||
            !HasLedgerChoice(fee, "new_paymentoutcome", 100000000))
            throw new InvalidOperationException(ContractUnavailable);
    }

    /// <summary>只接受 Published UserOwned 實體、原生並行支援與確切的原單鍵。</summary>
    private static EntityMetadata ReadLedgerMetadata(IOrganizationService service, string table, string key,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var result = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = table,
            EntityFilters = EntityFilters.Entity | EntityFilters.Attributes | EntityFilters.Relationships,
            RetrieveAsIfPublished = false
        }) as RetrieveEntityResponse;
        ct.ThrowIfCancellationRequested();
        var metadata = result?.EntityMetadata;
        if (metadata is not { PrimaryNameAttribute: "new_name", OwnershipType: OwnershipTypes.UserOwned,
                IsOptimisticConcurrencyEnabled: true } ||
            metadata.LogicalName != table || metadata.PrimaryIdAttribute != table + "id" ||
            metadata.Keys?.Count(candidate => candidate.LogicalName == key &&
                candidate.EntityKeyIndexStatus.ToString() == "Active" &&
                candidate.KeyAttributes is [OriginalOrder]) != 1 ||
            !HasString(metadata, OriginalOrder, 40, required: false) ||
            metadata.Attributes?.OfType<LookupAttributeMetadata>().Count(attribute =>
                attribute.LogicalName == Currency && attribute.Targets is ["transactioncurrency"]) != 1)
            throw new InvalidOperationException(ContractUnavailable);
        return metadata;
    }

    /// <summary>逐欄確認型別，不保留 SDK 模型或在別次租約重用 metadata。</summary>
    private static bool HasLedgerFields<T>(EntityMetadata metadata, params string[] fields)
        where T : AttributeMetadata =>
        fields.All(name => metadata.Attributes?.Count(attribute => attribute.LogicalName == name && attribute is T) == 1);

    /// <summary>逐欄核對 UserLocal 格式，避免把日期欄當作權威核銷時間。</summary>
    private static bool HasLedgerDate(EntityMetadata metadata, string field, DateTimeFormat format) =>
        metadata.Attributes?.OfType<DateTimeAttributeMetadata>().Count(attribute =>
            attribute.LogicalName == field && attribute.DateTimeBehavior == DateTimeBehavior.UserLocal &&
            attribute.Format == format) == 1;

    /// <summary>確認既有 Choice 接受要寫入的整數值，欄位型別或選項缺失即停止。</summary>
    private static bool HasLedgerChoice(EntityMetadata metadata, string field, int value) =>
        metadata.Attributes?.OfType<PicklistAttributeMetadata>().Count(attribute =>
            attribute.LogicalName == field &&
            attribute.OptionSet?.Options.Count(option => option.Value == value) == 1) == 1;
}
