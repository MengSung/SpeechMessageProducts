/*
 * 檔案整體說明
 *
 * 目的與定位：G2-6 奉獻核銷查找及年度收據的 Dataverse 讀取邊界。只使用既有收費單、
 * 奉獻預約、類別與會友的已發布關聯，金額取自正式收費列。
 * 主要流程：先驗 F8，再在固定測試組織以教會、原費用識別或 UTC 期間查詢。用同一 SDK 回覆
 * 驗證費用、預約、類別與會友關聯，確認核銷人及時間成對，並檢查 TWD 費額和發布集合識別。
 * 使用邊界與維護：年度讀取以有界順序分頁，取消、重複、跨教會、缺漏或超量均不發布部分結果。
 * 會友識別只交同次 Core 授權流程，Core 在回應前重新驗財務權限。短期借用租約由共用 helper
 * 在成功、取消或故障時歸還；本檔不快取／保存 SDK 資料、輸入的使用者身分或年度明細。
 */
using System.Collections.ObjectModel;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Access;
using SpeechMessageProducts.GoodShepherd.Core.OfferingPayments;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;

namespace SpeechMessageProducts.GoodShepherd2.Web.Offering;

/// <summary>讀取同教會的奉獻費用及其權威核銷欄位。</summary>
internal sealed partial class D365OfferingAuthorityStore
{
    private const string ReceiptAmount = "new_fee_really_paid";
    private const string ReconciledOn = "new_reconciledon";
    private const string ReconciledBy = "new_reconciledbycontactid";
    private const int ReceiptPageSize = 500;
    private const int MaximumReceiptRows = 10000;

    /// <summary>先確認當次 F8 財務更新能力，再查同一教會的費用與核銷原版本。</summary>
    public async Task<OfferingFeeForReconciliation?> FindFeeForReconciliationAsync(OfferingActor actor, Guid feeId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (feeId == Guid.Empty || !await AllowsOfferingAsync(actor, OfferingEndpoints.ReconciliationFeature,
                AccessOperation.Update, cancellationToken).ConfigureAwait(false))
            return null;

        var ct = cancellationToken;
        var result = GoodShepherd2SchedulingCrmLease.Execute(manager,
            D365TenantApplicationAccountLookup.TestOrganizationId, service =>
            {
                var twd = RequireReceiptSchema(service, ct);
                var row = FindReceiptRow(service, actor.ChurchId, feeId, twd, ct);
                if (row is null) return null;
                var projection = ProjectReceipt(row, actor.ChurchId, twd);
                if (row.Id != feeId || string.IsNullOrWhiteSpace(row.RowVersion))
                    throw new InvalidOperationException(ContractUnavailable);
                return new OfferingFeeForReconciliation(row.Id, actor.ChurchId, projection.ReconciledAt is not null,
                    row.RowVersion);
            }, ct);

        return await AllowsOfferingAsync(actor, OfferingEndpoints.ReconciliationFeature, AccessOperation.Update, ct)
            .ConfigureAwait(false) ? result : null;
    }

    /// <summary>依權威收費單讀完整年度資料，重新授權後才將當次候選交給 Core 投影。</summary>
    public async Task<IReadOnlyList<OfferingReceiptRow>> ReadReconciledFeesAsync(OfferingActor actor,
        DateTimeOffset fromInclusiveUtc, DateTimeOffset beforeExclusiveUtc, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (beforeExclusiveUtc <= fromInclusiveUtc || beforeExclusiveUtc - fromInclusiveUtc > TimeSpan.FromDays(367))
            throw new ArgumentOutOfRangeException(nameof(beforeExclusiveUtc));
        var ct = cancellationToken;
        if (!await AllowsOfferingAsync(actor, OfferingEndpoints.StatisticsFeature, AccessOperation.Read, ct)
                .ConfigureAwait(false))
            throw new UnauthorizedAccessException("The current offering receipt scope is unavailable.");

        var receipts = GoodShepherd2SchedulingCrmLease.Execute(manager,
            D365TenantApplicationAccountLookup.TestOrganizationId, service =>
                ReadReceipts(service, actor.ChurchId, fromInclusiveUtc, beforeExclusiveUtc, ct), ct);
        if (!await AllowsOfferingAsync(actor, OfferingEndpoints.StatisticsFeature, AccessOperation.Read, ct)
                .ConfigureAwait(false))
            throw new UnauthorizedAccessException("The current offering receipt scope is unavailable.");
        return receipts;
    }

    /// <summary>資料端使用與端點相同的精確能力；一般財務角色名稱不會擴張租戶範圍。</summary>
    private async Task<bool> AllowsOfferingAsync(OfferingActor actor, string feature, AccessOperation operation,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (actor.ChurchId == Guid.Empty || actor.ContactId == Guid.Empty) return false;
        var permission = await accessPolicy.AuthorizeAsync(
            new Actor(actor.ContactId, actor.ChurchId, GoodShepherd2Product.Name), feature, operation,
            new DataScope(actor.ChurchId, null, null), ct).ConfigureAwait(false);
        return permission is { Allowed: true, Scope: ScopeLevel.Tenant };
    }

    /// <summary>先驗已發布核銷時間、核銷人與收費 Lookup，再定位本組織 TWD。</summary>
    private static Guid RequireReceiptSchema(IOrganizationService service, CancellationToken ct)
    {
        var booking = ReadLedgerMetadata(service, BookingTable, "new_ak_dedicationbooking_orderno", ct);
        var fee = ReadLedgerMetadata(service, FeeTable, "new_ak_fee_orderno", ct);
        if (!HasLookup(booking, BookingContact, "contact", false) ||
            !HasLookup(booking, Category, "new_offeringcategory", false) ||
            !HasLookup(booking, ReconciledBy, "contact", false) ||
            !HasLedgerDate(booking, ReconciledOn, DateTimeFormat.DateAndTime) ||
            !HasLookup(fee, FeeContact, "contact", false) || !HasLookup(fee, FeeBooking, BookingTable, false) ||
            !HasLookup(fee, Category, "new_offeringcategory", false) ||
            !HasLedgerFields<MoneyAttributeMetadata>(fee, "new_fee_really_paid"))
            throw new InvalidOperationException(ContractUnavailable);

        return ReadTwdCurrency(service, ct);
    }

    /// <summary>按當次教會及正式原費用主鍵取得單筆投影，永遠不返回其他教會的候選。</summary>
    private static Entity? FindReceiptRow(IOrganizationService service, Guid churchId, Guid feeId, Guid twd,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var query = BuildReceiptQuery(churchId, twd);
        query.TopCount = 2;
        query.Criteria.AddCondition("new_feeid", ConditionOperator.Equal, feeId);
        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is not { MoreRecords: false } || rows.Entities.Count > 1)
            throw new InvalidOperationException(ContractUnavailable);
        return rows.Entities.SingleOrDefault();
    }

    /// <summary>用一筆關聯查詢約束費用、帳戶、類別與會友。投影逐列再驗查詢範圍。</summary>
    private static QueryExpression BuildReceiptQuery(Guid churchId, Guid twd)
    {
        var query = new QueryExpression(FeeTable)
        {
            ColumnSet = new ColumnSet(FeeContact, FeeBooking, Category, Currency, OriginalOrder, ReceiptAmount, "versionnumber")
        };
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        query.Criteria.AddCondition(Currency, ConditionOperator.Equal, twd);
        var booking = query.AddLink(BookingTable, FeeBooking, BookingTable + "id");
        booking.EntityAlias = "booking";
        booking.Columns = new ColumnSet(BookingTable + "id", BookingContact, Category, ReconciledBy, ReconciledOn);
        booking.LinkCriteria.AddCondition("statecode", ConditionOperator.Equal, 0);

        var contact = query.AddLink("contact", FeeContact, "contactid");
        contact.EntityAlias = "donor";
        contact.Columns = new ColumnSet("contactid", "parentcustomerid", "statecode");
        contact.LinkCriteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        contact.LinkCriteria.AddCondition("parentcustomerid", ConditionOperator.Equal, churchId);
        var account = contact.AddLink("account", "parentcustomerid", "accountid");
        account.EntityAlias = "church";
        account.Columns = new ColumnSet("accountid");
        account.LinkCriteria.AddCondition("accountid", ConditionOperator.Equal, churchId);
        account.LinkCriteria.AddCondition("new_product", ConditionOperator.Equal, GoodShepherd2Product.Name);
        account.LinkCriteria.AddCondition("new_istenant", ConditionOperator.Equal, 100000001);
        account.LinkCriteria.AddCondition("new_istesttenant", ConditionOperator.Equal, 100000001);
        account.LinkCriteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        var category = query.AddLink("new_offeringcategory", Category, "new_offeringcategoryid");
        category.EntityAlias = "category";
        category.Columns = new ColumnSet("new_offeringcategoryid", "new_accountid");
        category.LinkCriteria.AddCondition("new_accountid", ConditionOperator.Equal, churchId);
        return query;
    }

    /// <summary>以排序後的已核銷時間範圍及資料庫主鍵取有界完整集合，分頁候選不逃出該次租約。</summary>
    private static ReadOnlyCollection<OfferingReceiptRow> ReadReceipts(IOrganizationService service, Guid churchId,
        DateTimeOffset from, DateTimeOffset until, CancellationToken ct)
    {
        var twd = RequireReceiptSchema(service, ct);
        var query = BuildReceiptQuery(churchId, twd);
        var booking = query.LinkEntities[0];
        booking.LinkCriteria.AddCondition(ReconciledOn, ConditionOperator.GreaterEqual, from.UtcDateTime);
        booking.LinkCriteria.AddCondition(ReconciledOn, ConditionOperator.LessThan, until.UtcDateTime);
        query.AddOrder("new_feeid", OrderType.Ascending);
        query.PageInfo = new PagingInfo { Count = ReceiptPageSize, PageNumber = 1 };
        var rows = new List<OfferingReceiptRow>();
        var ids = new HashSet<Guid>();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var page = service.RetrieveMultiple(query);
            ct.ThrowIfCancellationRequested();
            if (page is null || page.Entities.Count > ReceiptPageSize ||
                rows.Count + page.Entities.Count > MaximumReceiptRows)
                throw new InvalidOperationException(ContractUnavailable);

            foreach (var row in page.Entities)
            {
                var receipt = ProjectReceipt(row, churchId, twd);
                if (receipt.ReconciledAt is not { } at || at < from || at >= until || !ids.Add(row.Id))
                    throw new InvalidOperationException(ContractUnavailable);
                rows.Add(new OfferingReceiptRow(row.Id, churchId, receipt.ContactId, receipt.CategoryId, receipt.Amount, at));
            }
            if (!page.MoreRecords) return rows.AsReadOnly();
            if (string.IsNullOrEmpty(page.PagingCookie) ||
                query.PageInfo.PageNumber >= MaximumReceiptRows / ReceiptPageSize)
                throw new InvalidOperationException(ContractUnavailable);
            query.PageInfo.PageNumber++;
            query.PageInfo.PagingCookie = page.PagingCookie;
        }
    }

    /// <summary>只接受驗證過的費用、預約、類別、會友及金額；不憑顯示名稱推導關係。</summary>
    private static (Guid ContactId, Guid CategoryId, decimal Amount, DateTimeOffset? ReconciledAt) ProjectReceipt(
        Entity row, Guid churchId, Guid twd)
    {
        if (row.LogicalName != FeeTable || row.Id == Guid.Empty || !MatchesReference(row, Currency, "transactioncurrency", twd) ||
            row.GetAttributeValue<Money>(ReceiptAmount) is not { Value: > 0 } money ||
            ReadReceiptLink(row, "booking", BookingTable, BookingTable + "id") is not Guid bookingId ||
            !MatchesReference(row, FeeBooking, BookingTable, bookingId) ||
            ReadReceiptLink(row, "donor", "contact", "contactid") is not Guid contactId ||
            !MatchesReference(row, FeeContact, "contact", contactId) ||
            !SameReceiptLink(row, "booking", BookingTable, BookingContact, "contact", contactId) ||
            !SameReceiptLink(row, "donor", "contact", "parentcustomerid", "account", churchId) ||
            ReadReceiptLink(row, "church", "account", "accountid") is not Guid accountId || accountId != churchId ||
            ReadReceiptLink(row, "category", "new_offeringcategory", "new_offeringcategoryid") is not Guid categoryId ||
            !MatchesReference(row, Category, "new_offeringcategory", categoryId) ||
            !SameReceiptLink(row, "booking", BookingTable, Category, "new_offeringcategory", categoryId) ||
            !SameReceiptLink(row, "category", "new_offeringcategory", "new_accountid", "account", churchId))
            throw new InvalidOperationException(ContractUnavailable);

        var instant = ReadReceiptLink(row, "booking", BookingTable, ReconciledOn);
        var by = ReadReceiptLink(row, "booking", BookingTable, ReconciledBy);
        if (instant is null && by is null) return (contactId, categoryId, money.Value, null);
        if (instant is not DateTime at || at == default || at.Kind == DateTimeKind.Local ||
            by is not EntityReference { LogicalName: "contact" } person || person.Id == Guid.Empty)
            throw new InvalidOperationException(ContractUnavailable);
        return (contactId, categoryId, money.Value, new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)));
    }

    /// <summary>驗證 SDK alias 所指實體及欄名，拒絕拼錯或擷取自其他連接層的資料。</summary>
    private static object? ReadReceiptLink(Entity row, string alias, string table, string field)
    {
        if (!row.Attributes.TryGetValue(alias + "." + field, out var value)) return null;
        if (value is not AliasedValue result || result.EntityLogicalName != table || result.AttributeLogicalName != field)
            throw new InvalidOperationException(ContractUnavailable);
        return result.Value;
    }

    /// <summary>比較當次連接結果中的正式 Lookup 與預期父列。</summary>
    private static bool SameReceiptLink(Entity row, string alias, string table, string field, string target, Guid id) =>
        id != Guid.Empty && ReadReceiptLink(row, alias, table, field) is EntityReference reference &&
        reference.Id == id && reference.LogicalName == target;
}
