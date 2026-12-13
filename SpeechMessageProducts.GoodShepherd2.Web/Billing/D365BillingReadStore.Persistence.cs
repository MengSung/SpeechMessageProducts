/*
 * 檔案整體說明
 *
 * 目的與定位：G4-1 本人帳單摘要及原虛擬帳號的 D365 唯讀 adapter，使用已發布帳期、付款嘗試及帳務聯絡人資料。
 * 主要流程：先以 F8 暫定 billing.account.read Tenant Read 及正式 billing-contact 指派界定本人，
 * 再驗固定 goodshepherd20 組織、測試教會、Contact 歸屬和新鮮 Published metadata。只查指定原帳單
 * 或最新兩期候選，依正式主鍵與帳期鍵檢查重複，將結果投影為純值後再次查權限才發布。
 * 使用邊界與維護：actor 僅來自 F6，資料層重驗教會和啟用 Contact。Metadata／F8／RowVersion
 * 缺失即 fail closed，未知付款不推定成功，不建立、重送或查詢另一張原單。本檔不持有全域快取，
 * 一次操作只借用一個同步 CRM lease，SDK 回覆、租戶與帳單資料於方法返回後釋放。
 * 驗證方式：合成 SDK 覆蓋授權撤銷、跨教會、未綁定帳務聯絡人、重複帳期／嘗試及 UTC 時區日期。
 * 本地成功不代表 CR-A-014 新增欄 Published readback、沙箱付款或 LiveGS2 已完成。
 */
using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Access;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Billing;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Billing;

/// <summary>只讀發布已登入本人仍具 billing-contact 身分的最新帳期。</summary>
internal sealed partial class D365BillingReadStore
{
    private const string ReadFeature = "billing.account.read";
    private const string Product = "GoodShepherd2";
    private const string ContactTable = "contact";
    private const string BillingContactTable = "new_billingcontact";
    private const string PeriodTable = "new_billingperiod";
    private const string AttemptTable = "new_paymentattempt";
    private const int MaximumAttempts = 3;
    private readonly IDataverseConnectionManager? manager;
    private readonly SchedulingOptions? deployment;
    private readonly IAccessPolicy? accessPolicy;


    /// <summary>相容缺少資料端服務的合成測試；操作將 fail closed，不讀取或建立 CRM 資料。</summary>
    public D365BillingReadStore() { }

    /// <summary>組合根提供固定部署、F8 查詢與借用型 Dataverse manager。</summary>
    public D365BillingReadStore(IDataverseConnectionManager manager, SchedulingOptions deployment,
        IAccessPolicy accessPolicy)
    {
        this.manager = manager ?? throw new ArgumentNullException(nameof(manager));
        this.deployment = deployment ?? throw new ArgumentNullException(nameof(deployment));
        this.accessPolicy = accessPolicy ?? throw new ArgumentNullException(nameof(accessPolicy));
    }

    /// <summary>只讀本教會已授權 billing contact 的最新帳期，不依 GET 開帳或建立付款意圖。</summary>
    internal async Task<BillingReadModel?> ReadCurrentAsync(Actor actor, Guid? billId, CancellationToken ct)
        => (await ReadAuthorizedAsync(actor, billId, false, ct).ConfigureAwait(false)).Bill;

    /// <summary>僅按原主鍵取回傳輸已結束且未過期的補繳資料，第二次授權期間到期亦不發布。</summary>
    internal async Task<VirtualAccountReadback?> ReadAccountAsync(Actor actor, Guid billId, CancellationToken ct)
    {
        var result = await ReadAuthorizedAsync(actor, billId, true, ct).ConfigureAwait(false);
        return result.Account is { } account && account.ExpiresAt > DateTimeOffset.UtcNow ? account : null;
    }

    /// <summary>兩種讀取共用本人驗證，帳號只在當次明確請求期間留於區域變數，權限撤銷時捨棄整份候選。</summary>
    private async Task<(BillingReadModel? Bill, VirtualAccountReadback? Account)> ReadAuthorizedAsync(
        Actor actor, Guid? billId, bool includeAccount, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (ct.IsCancellationRequested) ct.ThrowIfCancellationRequested();
        if (!IsValidActor(actor)) throw new UnauthorizedAccessException("The billing actor is invalid.");
        if (!await HasTenantReadAsync(actor, ct).ConfigureAwait(false))
            throw new UnauthorizedAccessException("The billing read permission was denied.");

        var (candidate, account) = ReadInLease(actor, billId, includeAccount, ct);
        ct.ThrowIfCancellationRequested();
        if (!await HasTenantReadAsync(actor, ct).ConfigureAwait(false))
            throw new UnauthorizedAccessException("The billing read permission was denied.");
        if (candidate is not null &&
            (candidate.TenantId != actor.TenantId || candidate.ContactId != actor.ContactId ||
             candidate.BillId == Guid.Empty || billId is Guid expected && candidate.BillId != expected))
            throw new InvalidOperationException("The billing projection is outside the authenticated scope.");
        return (candidate, account);
    }

    /// <summary>單次 lease 驗 WhoAmI，再讀明確授權 contact 的完整帳期候選。</summary>
    private (BillingReadModel? Bill, VirtualAccountReadback? Account) ReadInLease(Actor actor, Guid? billId, bool includeAccount, CancellationToken ct)
    {
        if (manager is null || deployment is null ||
            deployment.Product != GoodShepherd2Product.Name ||
            deployment.OrganizationId != D365TenantApplicationAccountLookup.TestOrganizationId)
            throw ContractGap();
        return GoodShepherd2SchedulingCrmLease.Execute<(BillingReadModel?, VirtualAccountReadback?)>(manager, deployment.OrganizationId, service =>
        {
            D365BillingAuthority.RequirePublishedTenantShape(service);
            D365BillingAuthority.VerifyTenant(service, actor.TenantId);
            D365BillingTransaction.RequirePublishedBillingContactShape(service);
            D365BillingAuthority.RequirePublishedBillingPeriodShape(service);
            D365BillingAuthority.RequirePublishedPaymentAttemptShape(service);
            VerifyBillingContact(service, actor, ct);

            var query = new QueryExpression(PeriodTable)
            {
                ColumnSet = new ColumnSet("new_tenantid", "new_periodkey", "new_amount", "new_currency",
                    "new_dueon", "new_timezoneid", "new_periodstatus"),
                TopCount = billId is null ? 2 : 1
            };
            query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, actor.TenantId);
            if (billId is Guid id)
            {
                if (id == Guid.Empty) throw new ArgumentException("A saved billing record is required.", nameof(billId));
                query.Criteria.AddCondition("new_billingperiodid", ConditionOperator.Equal, id);
            }
            query.AddOrder("new_periodkey", OrderType.Descending);
            ct.ThrowIfCancellationRequested();
            var matches = service.RetrieveMultiple(query);
            ct.ThrowIfCancellationRequested();
            if (matches is null || billId is not null && (matches.MoreRecords || matches.Entities.Count > 1))
                throw ContractGap();
            if (matches.Entities.Count == 0) return (null, null);
            if (billId is null && matches.Entities.Count == 2 &&
                matches.Entities[0].GetAttributeValue<string>("new_periodkey") ==
                matches.Entities[1].GetAttributeValue<string>("new_periodkey"))
                throw ContractGap();

            var period = matches.Entities[0];
            return ProjectPeriod(service, actor, period, includeAccount, ct);
        }, ct);
    }

    /// <summary>只接受固定產品內含非空登入 Contact 與租戶範圍。</summary>
    private static bool IsValidActor(Actor actor) =>
        actor.ContactId != Guid.Empty && actor.TenantId != Guid.Empty && actor.Product == Product;

    /// <summary>F8 授權與帳務聯絡人 assignment 必須同時有效，缺少任一條件均不查帳期。</summary>
    private async Task<bool> HasTenantReadAsync(Actor actor, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (accessPolicy is null) return false;
        var decision = await accessPolicy.AuthorizeAsync(actor, ReadFeature, AccessOperation.Read,
            new DataScope(actor.TenantId, null, null), ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return decision is { Allowed: true, Scope: ScopeLevel.Tenant };
    }

    /// <summary>讀回唯一已啟用 billing-contact assignment，並驗證正式 Contact 主鍵和教會歸屬。</summary>
    private static void VerifyBillingContact(IOrganizationService service, Actor actor, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var assignmentQuery = new QueryExpression(BillingContactTable)
        {
            ColumnSet = new ColumnSet("new_tenantid", "new_contactid", "statecode"),
            TopCount = 2
        };
        assignmentQuery.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, actor.TenantId);
        assignmentQuery.Criteria.AddCondition("new_contactid", ConditionOperator.Equal, actor.ContactId);
        assignmentQuery.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        var assignments = service.RetrieveMultiple(assignmentQuery);
        ct.ThrowIfCancellationRequested();
        if (assignments is not { MoreRecords: false } || assignments.Entities.Count != 1 ||
            assignments.Entities[0] is not { LogicalName: BillingContactTable } assignment || assignment.Id == Guid.Empty ||
            !MatchesReference(assignment, "new_tenantid", "account", actor.TenantId) ||
            !MatchesReference(assignment, "new_contactid", ContactTable, actor.ContactId))
            throw new UnauthorizedAccessException("The current billing contact is unavailable.");

        var contact = service.Retrieve(ContactTable, actor.ContactId,
            new ColumnSet("parentcustomerid", "statecode"));
        ct.ThrowIfCancellationRequested();
        if (contact is not { LogicalName: ContactTable, Id: var id } || id != actor.ContactId ||
            contact.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
            !MatchesReference(contact, "parentcustomerid", "account", actor.TenantId))
            throw new UnauthorizedAccessException("The current billing contact is unavailable.");
    }

    /// <summary>精確核對帳期格式、金額、已保存時區、付款嘗試及狀態關聯後發布本人摘要。</summary>
    private static (BillingReadModel, VirtualAccountReadback?) ProjectPeriod(IOrganizationService service, Actor actor, Entity period, bool includeAccount, CancellationToken ct)
    {
        if (period is not { LogicalName: PeriodTable, Id: var billId } || billId == Guid.Empty ||
            !MatchesReference(period, "new_tenantid", "account", actor.TenantId) ||
            !TryReadPeriodKey(period.GetAttributeValue<string>("new_periodkey"), out var month) ||
            period.GetAttributeValue<int?>("new_amount") is not int amount || amount <= 0 ||
            period.GetAttributeValue<string>("new_currency") is not { Length: 3 } currency ||
            period.GetAttributeValue<DateTime?>("new_dueon") is not { } dueValue ||
            period.GetAttributeValue<string>("new_timezoneid") is not { Length: > 0 and <= 64 } zoneId)
            throw ContractGap();

        DateTimeOffset dueUtc = D365BillingAuthority.ToUtc(dueValue);
        TimeZoneInfo zone;
        try { zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId); }
        catch (TimeZoneNotFoundException) { throw ContractGap(); }
        catch (InvalidTimeZoneException) { throw ContractGap(); }
        DateOnly dueDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(dueUtc, zone).DateTime);

        var attemptQuery = new QueryExpression(AttemptTable)
        {
            ColumnSet = new ColumnSet("new_tenantid", "new_billingperiodid", "new_merchantorderno",
                "new_attemptno", "new_outcome"),
            TopCount = MaximumAttempts + 1
        };
        if (includeAccount)
            attemptQuery.ColumnSet.AddColumns("new_transportstate", "new_transportclosedon", "new_virtualbankcode",
                "new_virtualaccount", "new_virtualaccountexpireson");
        attemptQuery.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, actor.TenantId);
        attemptQuery.Criteria.AddCondition("new_billingperiodid", ConditionOperator.Equal, billId);
        attemptQuery.AddOrder("new_attemptno", OrderType.Descending);
        ct.ThrowIfCancellationRequested();
        var attempts = service.RetrieveMultiple(attemptQuery);
        ct.ThrowIfCancellationRequested();
        if (attempts is null || attempts.MoreRecords || attempts.Entities.Count > MaximumAttempts)
            throw ContractGap();

        Entity? latest = null;
        var sequences = new HashSet<int>();
        var attemptIds = new HashSet<Guid>();
        var orderNumbers = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in attempts.Entities)
        {
            if (row is not { LogicalName: AttemptTable } || row.Id == Guid.Empty || !attemptIds.Add(row.Id) ||
                !MatchesReference(row, "new_tenantid", "account", actor.TenantId) ||
                !MatchesReference(row, "new_billingperiodid", PeriodTable, billId) ||
                row.GetAttributeValue<int?>("new_attemptno") is not int sequence ||
                sequence is < 1 or > MaximumAttempts || !sequences.Add(sequence) ||
                row.GetAttributeValue<string>("new_merchantorderno") is not { Length: > 0 and <= 40 } savedOrder ||
                !IsValidOrderNumber(savedOrder) || !orderNumbers.Add(savedOrder) ||
                row.GetAttributeValue<OptionSetValue>("new_outcome") is not { Value: 100000000 or 100000001 or 100000002 or 100000003 })
                throw ContractGap();
            if (latest is not null && latest.GetAttributeValue<int>("new_attemptno") <= sequence)
                throw ContractGap();
            latest ??= row;
        }

        int periodStatus = period.GetAttributeValue<OptionSetValue>("new_periodstatus")?.Value ?? -1;
        int outcome = latest?.GetAttributeValue<OptionSetValue>("new_outcome")?.Value ?? -1;
        string status = ResolveDisplayStatus(periodStatus, outcome);
        if (periodStatus == 100000002 != (outcome == 100000000))
            throw ContractGap();

        var bill = new BillingReadModel(billId, month, new SpeechMessage.Localization.Money(amount, currency), dueDate, status,
            CanUseVirtualAccount: false, TenantId: actor.TenantId, ContactId: actor.ContactId);
        if (!includeAccount || latest is null || currency != "TWD" || periodStatus is not (100000003 or 100000004) ||
            latest.GetAttributeValue<int>("new_attemptno") != sequences.Count)
            return (bill, null);

        // 任一歷史嘗試仍未知或在途，都可能稍後入帳。拒絕缺號、缺結束時間或過期資料，避免引導重付。
        var now = DateTimeOffset.UtcNow;
        foreach (var attempt in attempts.Entities)
        {
            if (attempt.GetAttributeValue<OptionSetValue>("new_outcome")?.Value != 100000001 ||
                attempt.GetAttributeValue<OptionSetValue>("new_transportstate")?.Value != 100000002 ||
                attempt.GetAttributeValue<DateTime?>("new_transportclosedon") is not { } closed ||
                D365BillingAuthority.ToUtc(closed) > now)
                return (bill, null);
        }
        if (latest.GetAttributeValue<string>("new_virtualbankcode") is not { Length: > 0 and <= 10 } bank ||
            latest.GetAttributeValue<string>("new_virtualaccount") is not { Length: > 0 and <= 32 } number ||
            !bank.All(char.IsAsciiDigit) || !number.All(char.IsAsciiDigit) ||
            latest.GetAttributeValue<DateTime?>("new_virtualaccountexpireson") is not { } expires ||
            D365BillingAuthority.ToUtc(expires) <= now)
            return (bill, null);
        return (bill, new VirtualAccountReadback(billId, bank, number, D365BillingAuthority.ToUtc(expires),
            actor.TenantId, actor.ContactId));
    }

    /// <summary>狀態只映射已發布的六個帳期 Choice 與付款結果，不把未知值變成已失敗。</summary>
    private static string ResolveDisplayStatus(int periodStatus, int attemptOutcome)
    {
        if (periodStatus is < 100000000 or > 100000005) throw ContractGap();
        if (attemptOutcome == 100000000) return "Paid";
        if (attemptOutcome == 100000001) return "KnownRejected";
        if (attemptOutcome is 100000002 or 100000003) return "Unknown";
        if (attemptOutcome == -1 && periodStatus == 100000003) return "Delinquent";
        if (attemptOutcome == -1 && periodStatus == 100000004) return "Suspended";
        return periodStatus switch
        {
            100000000 or 100000001 => "Unknown",
            100000003 => "Delinquent",
            100000004 => "Suspended",
            100000005 => "Voided",
            _ => throw ContractGap()
        };
    }

    /// <summary>只接受已發布欄位契約的有界 ASCII 商戶單號，拒絕控制字元及未驗證 Unicode。</summary>
    private static bool IsValidOrderNumber(string value)
    {
        if (value.Length is < 1 or > 40) return false;
        foreach (var character in value)
        {
            if (character is < (char)0x21 or > (char)0x7E) return false;
        }
        return true;
    }

    /// <summary>帳期 key 固定 yyyy-MM，不依主機語系或日期顯示文字解析。</summary>
    private static bool TryReadPeriodKey(string? value, out string period)
    {
        period = string.Empty;
        if (value is not { Length: 7 } || value[4] != '-' ||
            !int.TryParse(value.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var year) ||
            !int.TryParse(value.AsSpan(5, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var month) ||
            year is < 1 or > 9998 || month is < 1 or > 12)
            return false;
        period = value;
        return true;
    }

    /// <summary>驗證指定帳務範圍內的正式 Lookup，不依 EntityReference 顯示名作授權。</summary>
    private static bool MatchesReference(Entity row, string attribute, string target, Guid id) =>
        row.GetAttributeValue<EntityReference>(attribute) is { LogicalName: var logicalName, Id: var actual } &&
        logicalName == target && actual == id && id != Guid.Empty;

    /// <summary>拒絕未知 metadata、F8 或 schema 欄鍵，不把錯誤降級成查無帳單。</summary>
    private static BillingPersistenceContractException ContractGap() =>
        new("The published G4-1 billing readback contract is incomplete.");
}
