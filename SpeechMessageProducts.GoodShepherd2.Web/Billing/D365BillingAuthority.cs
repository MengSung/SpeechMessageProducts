/*
 * 檔案整體說明
 * 目的與定位：G4-1 Dataverse 權威交易的離線候選入口，限制於固定 goodshepherd20 測試組織。
 * 主要流程：檢查部署組態、帳務教會、產品及測試旗標，借用單次 F4 CRM lease 後才建立操作範圍。
 * 欄位現況：帳務聯絡人只讀投影以 phase 12 已發布的 new_billingcontact、Contact 與教會關聯為依據；
 * `gs2-g4-billing.schema.json` 仍是欄位形狀參考，並非此程式執行時的發布能力證明。候選沒有帳期原時區、
 * F4 耐久工作、付款事件 outbox、未知／不符事件唯一收據及傳輸完成 fence，故相關交易方法明確拒絕。
 * 使用邊界與維護：scope 必須由伺服器既有授權流程建立；每次同步 SDK 呼叫使用固定組織 WhoAmI
 * 並在操作完成或例外時確定 Dispose lease。SDK entity、scope 及操作委派不會逃逸本次呼叫。
 * 失敗與驗證：不完整交易契約一律在送出 ExecuteTransactionRequest 前 fail closed；F10 未接正式
 * 查詢時只回 Unknown；F5 缺少原事件 Channel／綁定世代 fence 時回 Unavailable。SDK fake 測試
 * 只驗離線 fail-closed，不代表欄鍵已發布、銀行結果已查證或 LiveGS2 通過。
 */
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Billing;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Billing;

/// <summary>代表候選 schema 無法保存必要業務狀態，或缺少跨程序原子守門的固定錯誤。</summary>
internal sealed class BillingPersistenceContractException(string message) : InvalidOperationException(message);

/// <summary>
/// G4-1 的 Dataverse 交易候選。共用服務只允許固定測試組織與 JesusTest 商店設定進入，
/// 實際欄位／key 讀回及 F4/F5 同交易能力確認前不支援任何持久寫入。
/// </summary>
internal sealed class D365BillingAuthority : IBillingAuthority
{
    private const string Product = "GoodShepherd2";
    private const int Yes = 100000001;
    private const int TrialLifecycle = 100000002;
    private const int ActiveLifecycle = 100000003;
    private readonly IDataverseConnectionManager manager;
    private readonly SchedulingOptions deployment;
    private readonly string providerCode;
    private readonly string merchantId;

    /// <summary>
    /// 建立固定部署快照。商店識別只來自 Host 組態，不接受匿名 callback 或 F4 payload 改寫。
    /// </summary>
    public D365BillingAuthority(IDataverseConnectionManager manager, SchedulingOptions deployment,
        string providerCode, string merchantId)
    {
        this.manager = manager ?? throw new ArgumentNullException(nameof(manager));
        this.deployment = deployment ?? throw new ArgumentNullException(nameof(deployment));
        this.providerCode = providerCode ?? throw new ArgumentNullException(nameof(providerCode));
        this.merchantId = merchantId ?? throw new ArgumentNullException(nameof(merchantId));
    }

    /// <summary>
    /// 只在固定 goodshepherd20、產品及商店範圍借用短期租約。操作任何不完整資料前置時，
    /// 直接拋出不含教會或商戶識別的固定契約例外，Helper 會 fault 並釋放 lease。
    /// </summary>
    public Task<T> ExecuteAsync<T>(BillingTenantScope scope, Func<IBillingTransaction, T> operation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        cancellationToken.ThrowIfCancellationRequested();
        if (deployment.Product != Product ||
            deployment.OrganizationId != D365TenantApplicationAccountLookup.TestOrganizationId ||
            scope.TenantId == Guid.Empty || scope.ProviderCode != providerCode || scope.MerchantId != merchantId ||
            !IsIdentifier(providerCode) || !IsIdentifier(merchantId))
            throw new InvalidOperationException("The billing deployment scope is invalid.");

        var result = GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId, service =>
        {
            VerifyTenant(service, scope.TenantId);
            var transaction = new D365BillingTransaction(service, scope);
            return operation(transaction);
        }, cancellationToken);
        return Task.FromResult(result);
    }

    /// <summary>
    /// 驗固定 account 主鍵、產品、租戶／測試旗標及允許的生命週期。
    /// 授權仍由 endpoint／F4 在建立 scope 前取得，這項檢查不會將 GUID 升格為使用者權限。
    /// </summary>
    private static void VerifyTenant(IOrganizationService service, Guid tenantId)
    {
        var account = service.Retrieve("account", tenantId,
            new ColumnSet("new_product", "new_istenant", "new_istesttenant", "new_lifecyclestatus", "statecode"));
        if (account is not { LogicalName: "account", Id: var id } || id != tenantId ||
            account.GetAttributeValue<string>("new_product") != Product ||
            account.GetAttributeValue<OptionSetValue>("new_istenant")?.Value != Yes ||
            account.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value != Yes ||
            account.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
            account.GetAttributeValue<OptionSetValue>("new_lifecyclestatus")?.Value is not (TrialLifecycle or ActiveLifecycle))
            throw new InvalidOperationException("The billing tenant is not an active test tenant.");
    }

    /// <summary>限制 Host 的供應商與商戶識別為有界 ASCII token，避免把不可信字串帶入查詢。</summary>
    private static bool IsIdentifier(string value)
    {
        if (value.Length is < 1 or > 64) return false;
        foreach (var character in value)
            if (character is not (>= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_' or '.'))
                return false;
        return true;
    }
}

/// <summary>
/// 以純交易物件保留 Core 契約，但不會虛構候選欄位已發布。
/// 每個尚無完整 schema／atomicity 證據的操作都在 D365 Execute 前拒絕，不能靜默略過。
/// </summary>
internal sealed class D365BillingTransaction(IOrganizationService service, BillingTenantScope scope) : IBillingTransaction
{
    /// <summary>本次 F4／F10 已驗證且固定的教會、供應商及商店 scope。</summary>
    public BillingTenantScope Scope { get; } = scope;

    /// <summary>帳期尚無時區及原商戶單完整讀回欄位；不得把缺欄列冒充查無訂單。</summary>
    public BillingOrder? FindOrder(string orderNo) => throw ContractGap();

    /// <summary>付款狀態缺少可對應 mismatch／unknown 的發布欄鍵與嘗試 transport fence。</summary>
    public bool TryUpdateOrder(BillingOrder updated, long expectedVersion) => throw ContractGap();

    /// <summary>候選 schema 沒有耐久付款事件 outbox 與去重事件 ID。</summary>
    public void StagePaidEvent(BillingPaidEvent message) => throw ContractGap();

    /// <summary>候選 schema 沒有可按原事件 ID 唯一寫入的付款異常收據。</summary>
    public void RecordIncident(BillingIncident incident, bool alert) => throw ContractGap();

    /// <summary>新帳期欄位未保存原時區，無法重建等值的不可變 Core snapshot。</summary>
    public BillingCycleSnapshot? FindCycle(Guid cycleId) => throw ContractGap();

    /// <summary>缺少可讀回原時區的已發布欄位，故拒絕寫入無法往返重建的帳期快照。</summary>
    public void CreateCycle(BillingCycleSnapshot cycle) => throw ContractGap();

    /// <summary>
    /// 讀取當次教會已啟用的帳務聯絡人，最多三位；每一列都要重新驗證 Contact 主鍵、
    /// account 歸屬與啟用狀態。此投影只供已授權的呼叫者或 F4/F5 後續權威使用，
    /// 不會自行授予本人帳單讀取權，也不在呼叫間快取 Contact 資料。
    /// </summary>
    public IReadOnlyList<BillingContact> ReadBillingContacts()
    {
        var query = new QueryExpression("new_billingcontact")
        {
            ColumnSet = new ColumnSet("new_tenantid", "new_contactid", "new_rank", "statecode"),
            TopCount = 4
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, Scope.TenantId);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        query.AddOrder("new_rank", OrderType.Ascending);

        var rows = service.RetrieveMultiple(query).Entities;
        if (rows.Count > 3)
            throw new InvalidOperationException("The billing contact set exceeds its supported limit.");

        var contacts = new List<BillingContact>(rows.Count);
        var seen = new HashSet<Guid>();
        foreach (var row in rows)
        {
            if (row.LogicalName != "new_billingcontact" || row.Id == Guid.Empty ||
                row.GetAttributeValue<EntityReference>("new_tenantid") is not
                    { LogicalName: "account" } tenant || tenant.Id != Scope.TenantId ||
                row.GetAttributeValue<EntityReference>("new_contactid") is not
                    { LogicalName: "contact" } contact || contact.Id == Guid.Empty || !seen.Add(contact.Id) ||
                row.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0)
                throw new InvalidOperationException("The billing contact projection is inconsistent.");

            var contactRow = service.Retrieve("contact", contact.Id,
                new ColumnSet("parentcustomerid", "statecode"));
            if (contactRow is not { LogicalName: "contact", Id: var contactId } || contactId != contact.Id ||
                contactRow.GetAttributeValue<EntityReference>("parentcustomerid") is not
                    { LogicalName: "account" } parent || parent.Id != Scope.TenantId ||
                contactRow.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0)
                throw new InvalidOperationException("A billing contact is outside the active tenant.");

            contacts.Add(new BillingContact(Scope.TenantId, contact.Id, IsBillingContact: true, IsActive: true));
        }

        return contacts.AsReadOnly();
    }

    /// <summary>缺 D1 原事件唯一旗標，不能以非原子讀後寫冒充首次通知取得權。</summary>
    public bool TryMarkTimelineOpened(Guid cycleId) => throw ContractGap();

    /// <summary>候選平台表沒有可與帳期同一原子交易建立及讀回的 F4 工作實體。</summary>
    public void StageJob(BillingJobIntent intent) => throw ContractGap();

    /// <summary>嘗試表缺已發布 key／傳輸關閉 fence 讀回證據，暫不建立扣款嘗試。</summary>
    public void StageAttempt(BillingAttemptIntent intent) => throw ContractGap();

    /// <summary>無可讀回的傳輸結束欄位時一律不能核准重試。</summary>
    public bool IsAttemptTransportClosed(Guid billId, int sequence) => false;

    /// <summary>週期狀態與欠費帳戶投影尚無同交易的列版本契約。</summary>
    public void MarkUnpaidPeriod(BillingMonth period, Guid billId) => throw ContractGap();

    /// <summary>帳期狀態 readback 未足以證明完整連續欠費鏈，拒絕計算或放行恢復。</summary>
    public bool HasUnpaidDelinquency(BillingMonth? period = null) => throw ContractGap();

    /// <summary>account lifecycle 與欠費世代沒有完整發布投影欄位。</summary>
    public BillingDelinquencyState ReadDelinquency() => throw ContractGap();

    /// <summary>欠費狀態更新缺 F4／account 共用 CAS 交易證據。</summary>
    public void SaveDelinquency(BillingDelinquencyState state) => throw ContractGap();

    /// <summary>產生不含資料列、商戶或教會識別的固定診斷例外。</summary>
    private static BillingPersistenceContractException ContractGap() =>
        new("The published G4-1 persistence contract is incomplete.");
}

/// <summary>尚未接核定 F10 provider 查詢時，對任何商戶原單都只能回 Unknown，不建立或重送付款。</summary>
internal sealed class D365BillingOrderQuery : IBillingOrderQuery
{
    /// <summary>目前沒有核定銀行查詢閘道，故不連線供應商並保留原單未知狀態。</summary>
    public Task<BillingProviderEvidence> QueryOriginalAsync(BillingTenantScope scope, string orderNo,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new BillingProviderEvidence(orderNo, BillingProviderOutcome.Unknown,
            SignatureVerified: false, CorrelationVerified: false, Amount: null, Currency: null,
            ProviderStatus: null, ProviderCode: null, ProviderDescription: null));
    }
}

/// <summary>F4/F5 權威尚無短期送出 fence 的可驗證儲存介面，固定拒絕任何 LINE 發送 delegate。</summary>
internal sealed class D365BillingD1RecipientAuthority : IBillingD1RecipientAuthority
{
    /// <summary>缺同事件 Channel 與綁定世代 fence 時回 Unavailable，完全不呼叫 F5 委派。</summary>
    public Task<BillingD1DeliveryOutcome> WithCurrentRecipientAsync(JobScope scope, BillingJobIntent intent,
        Func<BillingD1RecipientProof, CancellationToken, Task<BillingD1DeliveryOutcome>> deliver,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(deliver);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(BillingD1DeliveryOutcome.Unavailable);
    }
}
