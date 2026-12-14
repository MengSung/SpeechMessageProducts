/*
 * 檔案整體說明
 *
 * 目的與定位：G2-6 奉獻資料端的 Dataverse 邊界，負責在固定 goodshepherd20 環境中承接付款原單及財務操作。
 * 目前 CR-A-010 仍是【暫定】且新意圖／代登旁表未發布，本類先以 RetrieveAsIfPublished=false 做嚴格結構守門。
 *
 * 主要流程：每次操作借用一個短期 Dataverse lease、驗證 WhoAmI 所屬組織，再檢查 CR-A-010 提案要求的已發布欄位、
 * Lookup 唯一目標與子端／目標端相同關聯身份及兩把 Active key。付款意圖使用教會／Contact／前一筆已付款原案的 SHA-256 冪等鍵及資料庫唯一鍵；
 * current draft 以有界分頁驗完整唯一前案鏈，原單回讀與 Prepared→Unknown 送出權重新核對教會、Contact、原商店單及 RowVersion。
 *
 * 使用邊界與維護：呼叫端身分僅作候選範圍，資料層必須重新核對教會與 Contact。任何未知付款只允許沿原訂單讀回，
 * 不可改單或重建。代登草稿依同教會及 canonical operation ID Active 複合鍵讀回，
 * 財務寫入在相同 SDK 交易以權限列 RowVersion 守門，新增欄未 Published 前不可寫入。
 * 本類不保存 Entity、身分、權限、Token、銀行回應或 SDK lease；每次同步操作於結束、取消或故障時確定歸還 lease。
 *
 * 失敗處理與驗證：缺表、欄型／Lookup 目標不符、非 Active key、錯組織、取消與 SDK 故障均拒絕並讓 lease helper 淘汰故障租約；
 * 意圖建立與信用卡確認若回覆遺失，僅以相同原鍵讀回，不重建商戶訂單。信用卡入帳另驗三表主鍵、
 * 已發布 Lookup、原單唯一鍵及 TWD。代登與核銷使用暫定 F8 交易欄，待線 C 發布讀回。
 * 測試只使用合成 SDK 證明 fail-closed 與資源釋放，不能代替 schema 發布讀回、LiveGS2 或銀行實機結果。
 */
using SpeechMessage.Access;
using System.Security.Cryptography;
using System.ServiceModel;
using System.Text;
using SpeechMessageProducts.GoodShepherd.Core.OfferingPayments;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Offering;

/// <summary>尚待 CR-A-010 欄鍵及 F8 原子守門讀回的奉獻權威 adapter。</summary>
internal sealed partial class D365OfferingAuthorityStore(IDataverseConnectionManager manager, IAccessPolicy accessPolicy,
    TimeProvider? clock = null) :
    IOfferingAuthorityStore, IOfferingCurrentDraft, IOfferingCashDrafts, IOfferingCallbackOrderLookup
{
    private const string IntentTable = "new_gs2offeringintent";
    private const string CashDraftTable = "new_gs2offeringcashdraft";
    private const string ContractUnavailable = "The published offering persistence contract is unavailable.";
    private const int VersionMismatch = unchecked((int)0x80060882);
    private const int IntentPageSize = 500;
    private const int MaximumIntentHistoryRows = 10000;

    /// <summary>驗證候選後依教會、會友及已付款前案的持久鍵建立或讀回唯一意圖。</summary>
    public Task<OfferingCardOrder> PrepareCardAsync(OfferingCardOrder candidate, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        cancellationToken.ThrowIfCancellationRequested();
        ValidateCandidate(candidate);
        string businessKey = BusinessKey(candidate.ChurchId, candidate.ContactId, candidate.PreviousSettledDraftId);
        string merchantKey = MerchantKey(candidate.MerchantProfile, candidate.OrderNumber);
        bool metadataValidated = false;

        try
        {
            var saved = GoodShepherd2SchedulingCrmLease.Execute(manager,
                D365TenantApplicationAccountLookup.TestOrganizationId, service =>
                {
                    RequireIntentMetadata(service, cancellationToken);
                    metadataValidated = true;
                    EnsureActorScope(service, candidate.ChurchId, candidate.ContactId, candidate.CategoryId,
                        cancellationToken);
                    var existing = ReadUnique(service, "new_businesskey", businessKey, cancellationToken);
                    if (existing is not null) return ProjectCard(existing, candidate.ChurchId, candidate.ContactId);

                    var intent = new Microsoft.Xrm.Sdk.Entity(IntentTable, candidate.DraftId)
                    {
                        ["new_name"] = "Gs2OfferingIntent:" + candidate.DraftId.ToString("N"),
                        ["new_tenantid"] = new Microsoft.Xrm.Sdk.EntityReference("account", candidate.ChurchId),
                        ["new_contactid"] = new Microsoft.Xrm.Sdk.EntityReference("contact", candidate.ContactId),
                        ["new_offeringcategoryid"] = new Microsoft.Xrm.Sdk.EntityReference("new_offeringcategory", candidate.CategoryId),
                        ["new_businesskey"] = businessKey,
                        ["new_merchantkey"] = merchantKey,
                        ["new_merchantprofile"] = candidate.MerchantProfile,
                        ["new_merchantorderno"] = candidate.OrderNumber,
                        ["new_amount"] = checked((int)candidate.Amount),
                        ["new_intentstatus"] = new Microsoft.Xrm.Sdk.OptionSetValue(100000000)
                    };
                    if (candidate.Note is not null) intent["new_note"] = candidate.Note;
                    if (candidate.PreviousSettledDraftId is Guid previous)
                        intent["new_previousintentid"] = new Microsoft.Xrm.Sdk.EntityReference(IntentTable, previous);

                    var requests = new Microsoft.Xrm.Sdk.OrganizationRequestCollection
                    {
                        new Microsoft.Xrm.Sdk.Messages.CreateRequest { Target = intent }
                    };
                    cancellationToken.ThrowIfCancellationRequested();
                    if (service.Execute(new Microsoft.Xrm.Sdk.Messages.ExecuteTransactionRequest
                        { Requests = requests, ReturnResponses = false }) is not Microsoft.Xrm.Sdk.Messages.ExecuteTransactionResponse)
                        throw new InvalidOperationException("The offering intent transaction was not confirmed.");

                    var committed = ReadUnique(service, "new_businesskey", businessKey, cancellationToken);
                    return committed is null ? throw new InvalidOperationException(ContractUnavailable)
                        : ProjectCard(committed, candidate.ChurchId, candidate.ContactId);
                }, cancellationToken);
            return Task.FromResult(EnsureSameIntent(saved, candidate));
        }
        catch (Exception operationFailure)
        {
            if (cancellationToken.IsCancellationRequested || !metadataValidated)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(operationFailure).Throw();
            try
            {
                var recovered = GoodShepherd2SchedulingCrmLease.Execute(manager,
                    D365TenantApplicationAccountLookup.TestOrganizationId, service =>
                    {
                        RequireIntentMetadata(service, cancellationToken);
                        return ReadUnique(service, "new_businesskey", businessKey, cancellationToken) is { } row
                            ? ProjectCard(row, candidate.ChurchId, candidate.ContactId)
                            : null;
                    }, cancellationToken);
                if (recovered is not null) return Task.FromResult(EnsureSameIntent(recovered, candidate));
            }
            catch (Exception readbackFailure)
            {
                ToolUtilityNameSpace.Diagnostics.ExceptionReporting.Report(readbackFailure,
                    "GoodShepherd2.OfferingIntent.ReadbackAfterUnknown", CancellationToken.None);
            }
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(operationFailure).Throw();
            throw;
        }
    }

    /// <summary>只讀取當次已驗證教會與 Contact 擁有的唯一付款原單。</summary>
    public Task<OfferingCardOrder?> FindCardByDraftAsync(OfferingActor actor, Guid draftId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        cancellationToken.ThrowIfCancellationRequested();
        if (actor.ChurchId == Guid.Empty || actor.ContactId == Guid.Empty || draftId == Guid.Empty)
            return Task.FromResult<OfferingCardOrder?>(null);
        var result = GoodShepherd2SchedulingCrmLease.Execute(manager,
            D365TenantApplicationAccountLookup.TestOrganizationId, service =>
            {
                RequireIntentMetadata(service, cancellationToken);
                var row = service.Retrieve(IntentTable, draftId, IntentColumns());
                cancellationToken.ThrowIfCancellationRequested();
                if (row is null || row.LogicalName != IntentTable || row.Id != draftId ||
                    !MatchesReference(row, "new_tenantid", "account", actor.ChurchId) ||
                    !MatchesReference(row, "new_contactid", "contact", actor.ContactId)) return null;
                var category = row.GetAttributeValue<Microsoft.Xrm.Sdk.EntityReference>("new_offeringcategoryid");
                if (category is not { LogicalName: "new_offeringcategory" } || category.Id == Guid.Empty) return null;
                EnsureActorScope(service, actor.ChurchId, actor.ContactId, category.Id, cancellationToken);
                return ProjectCard(row, actor.ChurchId, actor.ContactId);
            }, cancellationToken);
        return Task.FromResult(result);
    }

    /// <summary>未知付款只可沿已驗 profile 與原訂單查詢，無已發布鍵時拒絕查找。</summary>
    public Task<OfferingCardOrder?> FindCardByOrderAsync(Guid churchId, string merchantProfile, string orderNumber,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (churchId == Guid.Empty || merchantProfile != OfferingEndpoints.Profile ||
            !OfferingCallbackHandler.IsCanonicalOrder(orderNumber)) return Task.FromResult<OfferingCardOrder?>(null);
        var row = GoodShepherd2SchedulingCrmLease.Execute(manager,
            D365TenantApplicationAccountLookup.TestOrganizationId, service =>
            {
                RequireIntentMetadata(service, cancellationToken);
                var result = QueryUnique(service, "new_merchantkey", MerchantKey(merchantProfile, orderNumber), cancellationToken);
                if (result is null || !MatchesReference(result, "new_tenantid", "account", churchId) ||
                    result.GetAttributeValue<string>("new_merchantprofile") != merchantProfile ||
                    result.GetAttributeValue<string>("new_merchantorderno") != orderNumber) return null;
                var contact = result.GetAttributeValue<Microsoft.Xrm.Sdk.EntityReference>("new_contactid");
                var category = result.GetAttributeValue<Microsoft.Xrm.Sdk.EntityReference>("new_offeringcategoryid");
                if (contact is not { LogicalName: "contact" } || contact.Id == Guid.Empty ||
                    category is not { LogicalName: "new_offeringcategory" } || category.Id == Guid.Empty) return null;
                EnsureActorScope(service, churchId, contact.Id, category.Id, cancellationToken);
                return ProjectCard(result, churchId, contact.Id);
            }, cancellationToken);
        return Task.FromResult(row);
    }

    /// <summary>以銀行已驗證原商戶鍵唯一讀回意圖；匿名 request 不提供教會或會友權威。</summary>
    public Task<OfferingCardOrder?> FindCallbackOrderAsync(string merchantProfile, string orderNumber,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (merchantProfile != OfferingEndpoints.Profile || !OfferingCallbackHandler.IsCanonicalOrder(orderNumber))
            return Task.FromResult<OfferingCardOrder?>(null);

        var result = GoodShepherd2SchedulingCrmLease.Execute(manager,
            D365TenantApplicationAccountLookup.TestOrganizationId, service =>
            {
                RequireIntentMetadata(service, cancellationToken);
                var row = QueryUnique(service, "new_merchantkey", MerchantKey(merchantProfile, orderNumber), cancellationToken);
                if (row is null || row.GetAttributeValue<string>("new_merchantprofile") != merchantProfile ||
                    row.GetAttributeValue<string>("new_merchantorderno") != orderNumber ||
                    row.GetAttributeValue<Microsoft.Xrm.Sdk.OptionSetValue>("new_intentstatus") is not { Value: 100000001 })
                    return null;
                var tenant = row.GetAttributeValue<Microsoft.Xrm.Sdk.EntityReference>("new_tenantid");
                var contact = row.GetAttributeValue<Microsoft.Xrm.Sdk.EntityReference>("new_contactid");
                var category = row.GetAttributeValue<Microsoft.Xrm.Sdk.EntityReference>("new_offeringcategoryid");
                if (tenant is not { LogicalName: "account" } || tenant.Id == Guid.Empty ||
                    contact is not { LogicalName: "contact" } || contact.Id == Guid.Empty ||
                    category is not { LogicalName: "new_offeringcategory" } || category.Id == Guid.Empty) return null;
                EnsureActorScope(service, tenant.Id, contact.Id, category.Id, cancellationToken);
                return ProjectCard(row, tenant.Id, contact.Id);
            }, cancellationToken);
        return Task.FromResult(result);
    }

    /// <summary>缺已發布 RowVersion CAS 欄鍵或同一原單約束時，不授予銀行建單權。</summary>
    public Task<OfferingCardOrder?> TryBeginCardAsync(OfferingCardOrder expected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(expected);
        cancellationToken.ThrowIfCancellationRequested();
        var updated = GoodShepherd2SchedulingCrmLease.Execute(manager,
            D365TenantApplicationAccountLookup.TestOrganizationId, service =>
            {
                RequireIntentMetadata(service, cancellationToken);
                var current = service.Retrieve(IntentTable, expected.DraftId, IntentColumns());
                if (current is null || current.RowVersion is not { Length: > 0 } version ||
                    ProjectCard(current, expected.ChurchId, expected.ContactId) != expected ||
                    current.GetAttributeValue<Microsoft.Xrm.Sdk.OptionSetValue>("new_intentstatus") is not { Value: 100000000 })
                    return null;
                var patch = new Microsoft.Xrm.Sdk.Entity(IntentTable, current.Id)
                {
                    RowVersion = version,
                    ["new_intentstatus"] = new Microsoft.Xrm.Sdk.OptionSetValue(100000001)
                };
                Microsoft.Xrm.Sdk.OrganizationResponse response;
                try
                {
                    response = service.Execute(new Microsoft.Xrm.Sdk.Messages.UpdateRequest
                    {
                        Target = patch,
                        ConcurrencyBehavior = Microsoft.Xrm.Sdk.ConcurrencyBehavior.IfRowVersionMatches
                    });
                }
                catch (FaultException<Microsoft.Xrm.Sdk.OrganizationServiceFault> conflict) when
                    (conflict.Detail.ErrorCode == VersionMismatch)
                {
                    return null;
                }
                cancellationToken.ThrowIfCancellationRequested();
                if (response is not Microsoft.Xrm.Sdk.Messages.UpdateResponse)
                    throw new InvalidOperationException("The offering intent dispatch compare-and-set was not confirmed.");
                var saved = service.Retrieve(IntentTable, current.Id, IntentColumns());
                return saved is null ? throw new InvalidOperationException(ContractUnavailable)
                    : ProjectCard(saved, expected.ChurchId, expected.ContactId);
            }, cancellationToken);
        return Task.FromResult(updated);
    }

    /// <summary>每次依當前 F8 操作權重新判斷，不保留登入或角色快照。</summary>
    public async Task<OfferingAccess> ReadAccessAsync(OfferingActor actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        cancellationToken.ThrowIfCancellationRequested();
        var subject = new Actor(actor.ContactId, actor.ChurchId, GoodShepherd2Product.Name);
        var scope = new DataScope(actor.ChurchId, null, null);
        var finance = await accessPolicy.AuthorizeAsync(subject, "offerings.cash", AccessOperation.Create, scope,
            cancellationToken).ConfigureAwait(false);
        if (finance is { Allowed: true, Scope: ScopeLevel.Tenant }) return OfferingAccess.Finance;
        var reconciliation = await accessPolicy.AuthorizeAsync(subject, OfferingEndpoints.ReconciliationFeature,
            AccessOperation.Update, scope, cancellationToken).ConfigureAwait(false);
        if (reconciliation is { Allowed: true, Scope: ScopeLevel.Tenant }) return OfferingAccess.Finance;
        var statistics = await accessPolicy.AuthorizeAsync(subject, "offerings.statistics", AccessOperation.Read, scope,
            cancellationToken).ConfigureAwait(false);
        return statistics is { Allowed: true, Scope: ScopeLevel.Tenant }
            ? OfferingAccess.Statistics : OfferingAccess.None;
    }

    /// <summary>沿原付款意圖的上一筆已付款鏈找出唯一末端，範圍外、分叉或不完整鏈均拒絕發布。</summary>
    public Task<Guid?> FindAsync(OfferingActor actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ct.ThrowIfCancellationRequested();
        if (actor.ChurchId == Guid.Empty || actor.ContactId == Guid.Empty) return Task.FromResult<Guid?>(null);
        var latest = GoodShepherd2SchedulingCrmLease.Execute(manager,
            D365TenantApplicationAccountLookup.TestOrganizationId,
            service => ReadLatestCardIntent(service, actor, ct), ct);
        return Task.FromResult<Guid?>(latest?.DraftId);
    }

    /// <summary>讀取 CR-A-010 原代登草稿，並重新驗證操作者、捐獻者、教會及類別關聯。</summary>
    public Task<OfferingCashEntry?> ReadAsync(OfferingActor actor, Guid id, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ct.ThrowIfCancellationRequested();
        if (actor.ChurchId == Guid.Empty || actor.ContactId == Guid.Empty || id == Guid.Empty)
            return Task.FromResult<OfferingCashEntry?>(null);
        var entry = GoodShepherd2SchedulingCrmLease.Execute(manager,
            D365TenantApplicationAccountLookup.TestOrganizationId, service =>
            {
                RequireCashDraftMetadata(service, ct);
                var row = FindCashDraft(service, actor.ChurchId, id, ct);
                if (row is not { LogicalName: CashDraftTable } || row.Id == Guid.Empty ||
                    row.GetAttributeValue<string>("new_operationid") != id.ToString("D") ||
                    !MatchesReference(row, "new_tenantid", "account", actor.ChurchId) ||
                    !MatchesReference(row, "new_actorcontactid", "contact", actor.ContactId) ||
                    row.GetAttributeValue<Microsoft.Xrm.Sdk.OptionSetValue>("statecode") is not { Value: 0 } ||
                    row.GetAttributeValue<string>("new_operationid") is not { Length: 36 } operation ||
                    !Guid.TryParseExact(operation, "D", out Guid operationId) ||
                    operation != operationId.ToString("D") || operationId == Guid.Empty ||
                    row.GetAttributeValue<int?>("new_amount") is not > 0 ||
                    row.GetAttributeValue<Microsoft.Xrm.Sdk.EntityReference>("new_donorcontactid") is not
                        { LogicalName: "contact", Id: var donorId } || donorId == Guid.Empty ||
                    row.GetAttributeValue<Microsoft.Xrm.Sdk.EntityReference>("new_offeringcategoryid") is not
                        { LogicalName: "new_offeringcategory", Id: var categoryId } || categoryId == Guid.Empty)
                    return null;

                int methodValue = row.GetAttributeValue<Microsoft.Xrm.Sdk.OptionSetValue>("new_method")?.Value ?? -1;
                var method = methodValue switch
                {
                    100000000 => OfferingMethod.Cash,
                    100000001 => OfferingMethod.Atm,
                    100000002 => OfferingMethod.Transfer,
                    100000003 => OfferingMethod.Cheque,
                    _ => (OfferingMethod?)null
                };
                if (method is null) return null;
                EnsureActorScope(service, actor.ChurchId, actor.ContactId, categoryId, ct);
                var donor = service.Retrieve("contact", donorId,
                    new Microsoft.Xrm.Sdk.Query.ColumnSet("parentcustomerid", "statecode"));
                ct.ThrowIfCancellationRequested();
                if (donor is not { LogicalName: "contact" } || donor.Id != donorId ||
                    donor.GetAttributeValue<Microsoft.Xrm.Sdk.OptionSetValue>("statecode") is not { Value: 0 } ||
                    !MatchesReference(donor, "parentcustomerid", "account", actor.ChurchId)) return null;

                return new OfferingCashEntry(actor, operationId, donorId, categoryId,
                    row.GetAttributeValue<int>("new_amount"), row.GetAttributeValue<string>("new_note"), method.Value);
            }, ct);
        return Task.FromResult<OfferingCashEntry?>(entry);
    }

    /// <summary>在同教會範圍依正式 operation 讀原草稿；代登共用同一查詢及欄位投影。</summary>
    private static Microsoft.Xrm.Sdk.Entity? FindCashDraft(Microsoft.Xrm.Sdk.IOrganizationService service,
        Guid churchId, Guid operationId, CancellationToken ct)
    {
        var query = new Microsoft.Xrm.Sdk.Query.QueryExpression(CashDraftTable)
        {
            ColumnSet = CashDraftColumns(),
            TopCount = 2
        };
        query.Criteria.AddCondition("new_tenantid", Microsoft.Xrm.Sdk.Query.ConditionOperator.Equal,
            churchId);
        query.Criteria.AddCondition("new_operationid", Microsoft.Xrm.Sdk.Query.ConditionOperator.Equal,
            operationId.ToString("D"));
        var matches = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (matches is null || matches.MoreRecords || matches.Entities.Count > 1)
            throw new InvalidOperationException("The cash draft operation key is not unique.");
        return matches.Entities.SingleOrDefault();
    }

    /// <summary>檢查 metadata 回應是否含同一已發布實體與啟用中的原單唯一鍵。</summary>
    private static void RequireIntentMetadata(Microsoft.Xrm.Sdk.IOrganizationService service, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var request = new Microsoft.Xrm.Sdk.Messages.RetrieveEntityRequest
        {
            LogicalName = IntentTable,
            EntityFilters = Microsoft.Xrm.Sdk.Metadata.EntityFilters.Entity |
                Microsoft.Xrm.Sdk.Metadata.EntityFilters.Attributes | Microsoft.Xrm.Sdk.Metadata.EntityFilters.Relationships,
            RetrieveAsIfPublished = false
        };
        var response = service.Execute(request) as Microsoft.Xrm.Sdk.Messages.RetrieveEntityResponse;
        ct.ThrowIfCancellationRequested();
        var metadata = response?.EntityMetadata;
        if (metadata is not { LogicalName: IntentTable, PrimaryIdAttribute: "new_gs2offeringintentid",
                PrimaryNameAttribute: "new_name",
                OwnershipType: Microsoft.Xrm.Sdk.Metadata.OwnershipTypes.UserOwned,
                IsAuditEnabled.Value: true, IsOptimisticConcurrencyEnabled: true } ||
            metadata.Keys?.Any(key => key is { LogicalName: "new_ak_gs2offeringintent_business" } &&
                key.EntityKeyIndexStatus.ToString() == "Active" &&
                key.KeyAttributes is { Length: 1 } attributes && attributes[0] == "new_businesskey") != true ||
            metadata.Keys?.Any(key => key is { LogicalName: "new_ak_gs2offeringintent_merchant" } &&
                key.EntityKeyIndexStatus.ToString() == "Active" &&
                key.KeyAttributes is { Length: 1 } attributes && attributes[0] == "new_merchantkey") != true ||
            !HasString(metadata, "new_name", 100, required: true) ||
            !HasLookup(metadata, "new_tenantid", "account", required: true) ||
            !HasLookup(metadata, "new_contactid", "contact", required: true) ||
            !HasLookup(metadata, "new_offeringcategoryid", "new_offeringcategory", required: true) ||
            !HasLookup(metadata, "new_previousintentid", IntentTable, required: false) ||
            !HasString(metadata, "new_businesskey", 64, required: true) ||
            !HasString(metadata, "new_merchantkey", 128, required: true) ||
            !HasString(metadata, "new_merchantprofile", 64, required: true) ||
            !HasString(metadata, "new_merchantorderno", 40, required: true) ||
            !HasInteger(metadata, "new_amount", required: true) ||
            !HasString(metadata, "new_note", 120, required: false) ||
            !HasIntentStatus(metadata) ||
            !HasLookup(metadata, "new_feeid", "new_fee", required: false))
            throw new InvalidOperationException(ContractUnavailable);

        RequirePublishedLookupRelationships(service, metadata, ct,
            ("new_tenantid", "account"),
            ("new_contactid", "contact"),
            ("new_offeringcategoryid", "new_offeringcategory"),
            ("new_previousintentid", IntentTable),
            ("new_feeid", "new_fee"));
    }

    /// <summary>按伺服器教會／會友範圍完整讀取有界意圖歷史，驗證單一無分叉的已付款前案鏈。</summary>
    private static OfferingCardOrder? ReadLatestCardIntent(Microsoft.Xrm.Sdk.IOrganizationService service,
        OfferingActor actor, CancellationToken ct)
    {
        RequireIntentMetadata(service, ct);
        var query = new Microsoft.Xrm.Sdk.Query.QueryExpression(IntentTable)
        {
            ColumnSet = IntentColumns(),
            PageInfo = new Microsoft.Xrm.Sdk.Query.PagingInfo { Count = IntentPageSize, PageNumber = 1 }
        };
        query.Criteria.AddCondition("new_tenantid", Microsoft.Xrm.Sdk.Query.ConditionOperator.Equal, actor.ChurchId);
        query.Criteria.AddCondition("new_contactid", Microsoft.Xrm.Sdk.Query.ConditionOperator.Equal, actor.ContactId);

        var rows = new List<OfferingCardOrder>();
        var identities = new HashSet<Guid>();
        var businessKeys = new HashSet<string>(StringComparer.Ordinal);
        do
        {
            ct.ThrowIfCancellationRequested();
            var page = service.RetrieveMultiple(query);
            ct.ThrowIfCancellationRequested();
            if (page is null || page.Entities.Any(row => row is not { LogicalName: IntentTable } ||
                    !MatchesReference(row, "new_tenantid", "account", actor.ChurchId) ||
                    !MatchesReference(row, "new_contactid", "contact", actor.ContactId)))
                throw new InvalidOperationException("The offering intent history contains an out-of-scope row.");
            if (rows.Count + page.Entities.Count > MaximumIntentHistoryRows)
                throw new InvalidOperationException("The offering intent history exceeds its supported bound.");

            foreach (var row in page.Entities)
            {
                var order = ProjectCard(row, actor.ChurchId, actor.ContactId);
                if (!identities.Add(order.DraftId) || !businessKeys.Add(
                    BusinessKey(order.ChurchId, order.ContactId, order.PreviousSettledDraftId)))
                    throw new InvalidOperationException("The offering intent history contains a duplicate identity or key.");
                rows.Add(order);
            }

            if (!page.MoreRecords) break;
            if (query.PageInfo.PageNumber >= MaximumIntentHistoryRows / IntentPageSize)
                throw new InvalidOperationException("The offering intent history could not be read completely.");
            query.PageInfo.PageNumber++;
            query.PageInfo.PagingCookie = page.PagingCookie;
        } while (true);

        if (rows.Count == 0) return null;
        var byId = rows.ToDictionary(row => row.DraftId);
        var children = new Dictionary<Guid, OfferingCardOrder>();
        OfferingCardOrder? root = null;
        foreach (var order in rows)
        {
            if (order.PreviousSettledDraftId is not Guid previousId)
            {
                if (root is not null) throw new OfferingIntentConflictException();
                root = order;
                continue;
            }

            if (!byId.TryGetValue(previousId, out var previous) || previous.State != OfferingCardState.Paid ||
                !children.TryAdd(previousId, order))
                throw new OfferingIntentConflictException();
        }

        if (root is null) throw new OfferingIntentConflictException();
        var visited = new HashSet<Guid> { root.DraftId };
        var latest = root;
        while (children.TryGetValue(latest.DraftId, out var child))
        {
            if (!visited.Add(child.DraftId)) throw new OfferingIntentConflictException();
            latest = child;
        }
        if (visited.Count != rows.Count) throw new OfferingIntentConflictException();

        EnsureActorScope(service, actor.ChurchId, actor.ContactId, latest.CategoryId, ct);
        return latest;
    }

    /// <summary>驗證代登旁表的正式主鍵、UserOwned／稽核、欄型及 operation＋tenant 欄序的 Active key。</summary>
    private static void RequireCashDraftMetadata(Microsoft.Xrm.Sdk.IOrganizationService service, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var request = new Microsoft.Xrm.Sdk.Messages.RetrieveEntityRequest
        {
            LogicalName = CashDraftTable,
            EntityFilters = Microsoft.Xrm.Sdk.Metadata.EntityFilters.Entity |
                Microsoft.Xrm.Sdk.Metadata.EntityFilters.Attributes | Microsoft.Xrm.Sdk.Metadata.EntityFilters.Relationships,
            RetrieveAsIfPublished = false
        };
        var response = service.Execute(request) as Microsoft.Xrm.Sdk.Messages.RetrieveEntityResponse;
        ct.ThrowIfCancellationRequested();
        var metadata = response?.EntityMetadata;
        if (metadata is not { LogicalName: CashDraftTable, PrimaryIdAttribute: "new_gs2offeringcashdraftid",
                PrimaryNameAttribute: "new_name",
                OwnershipType: Microsoft.Xrm.Sdk.Metadata.OwnershipTypes.UserOwned, IsAuditEnabled.Value: true } ||
            metadata.Keys?.Count(key => key is { LogicalName: "new_ak_gs2offeringcashdraft_operation" } &&
                key.EntityKeyIndexStatus.ToString() == "Active" &&
                key.KeyAttributes is { Length: 2 } attributes &&
                attributes[0] == "new_operationid" && attributes[1] == "new_tenantid") != 1 ||
            !HasString(metadata, "new_name", 100, required: true) ||
            !HasLookup(metadata, "new_tenantid", "account", required: true) ||
            !HasLookup(metadata, "new_actorcontactid", "contact", required: true) ||
            !HasLookup(metadata, "new_donorcontactid", "contact", required: true) ||
            !HasLookup(metadata, "new_offeringcategoryid", "new_offeringcategory", required: true) ||
            !HasString(metadata, "new_operationid", 36, required: true) ||
            !HasInteger(metadata, "new_amount", required: true) ||
            !HasString(metadata, "new_note", 120, required: false) || !HasCashMethod(metadata))
            throw new InvalidOperationException(ContractUnavailable);

        RequirePublishedLookupRelationships(service, metadata, ct,
            ("new_tenantid", "account"),
            ("new_actorcontactid", "contact"),
            ("new_donorcontactid", "contact"),
            ("new_offeringcategoryid", "new_offeringcategory"));
    }

    /// <summary>同一短期 SDK lease 內比對 Lookup 欄、子端 ManyToOne 與目標端 OneToMany 的正式身份。</summary>
    private static void RequirePublishedLookupRelationships(Microsoft.Xrm.Sdk.IOrganizationService service,
        Microsoft.Xrm.Sdk.Metadata.EntityMetadata child, CancellationToken ct,
        params (string Attribute, string Parent)[] requirements)
    {
        var parents = new Dictionary<string, Microsoft.Xrm.Sdk.Metadata.EntityMetadata>(StringComparer.Ordinal);
        foreach (var requirement in requirements)
        {
            var parent = requirement.Parent == child.LogicalName
                ? child
                : parents.TryGetValue(requirement.Parent, out var cached)
                    ? cached
                    : ReadRelationshipMetadata(service, requirement.Parent, ct);
            if (requirement.Parent != child.LogicalName)
                parents.TryAdd(requirement.Parent, parent);

            var childRelationships = child.ManyToOneRelationships?.Where(relationship =>
                relationship?.ReferencingEntity == child.LogicalName &&
                relationship.ReferencingAttribute == requirement.Attribute).Take(2).ToArray();
            var parentRelationships = parent.OneToManyRelationships?.Where(relationship =>
                relationship?.ReferencingEntity == child.LogicalName &&
                relationship.ReferencingAttribute == requirement.Attribute).Take(2).ToArray();
            if (childRelationships is not [{ } childRelationship] ||
                parentRelationships is not [{ } parentRelationship] ||
                childRelationship.MetadataId is not { } relationshipId || relationshipId == Guid.Empty ||
                parentRelationship.MetadataId != relationshipId ||
                string.IsNullOrWhiteSpace(childRelationship.SchemaName) ||
                childRelationship.SchemaName != parentRelationship.SchemaName ||
                childRelationship.ReferencedEntity != requirement.Parent ||
                parentRelationship.ReferencedEntity != requirement.Parent ||
                string.IsNullOrWhiteSpace(parent.PrimaryIdAttribute) ||
                childRelationship.ReferencedAttribute != parent.PrimaryIdAttribute ||
                parentRelationship.ReferencedAttribute != parent.PrimaryIdAttribute)
                throw new InvalidOperationException(ContractUnavailable);
        }
    }

    /// <summary>每次操作即時讀取唯一目標端的 Published relationships，不跨 lease 快取組織 metadata。</summary>
    private static Microsoft.Xrm.Sdk.Metadata.EntityMetadata ReadRelationshipMetadata(
        Microsoft.Xrm.Sdk.IOrganizationService service, string logicalName, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var response = service.Execute(new Microsoft.Xrm.Sdk.Messages.RetrieveEntityRequest
        {
            LogicalName = logicalName,
            EntityFilters = Microsoft.Xrm.Sdk.Metadata.EntityFilters.Entity |
                Microsoft.Xrm.Sdk.Metadata.EntityFilters.Relationships,
            RetrieveAsIfPublished = false
        }) as Microsoft.Xrm.Sdk.Messages.RetrieveEntityResponse;
        ct.ThrowIfCancellationRequested();
        if (response?.EntityMetadata is not { } metadata || metadata.LogicalName != logicalName ||
            string.IsNullOrWhiteSpace(metadata.PrimaryIdAttribute))
            throw new InvalidOperationException(ContractUnavailable);
        return metadata;
    }

    /// <summary>確認字串欄位名稱、字數上限及 RequiredLevel 與 CR-A-010 候選相同。</summary>
    private static bool HasString(Microsoft.Xrm.Sdk.Metadata.EntityMetadata metadata, string name, int length,
        bool required) => metadata.Attributes?.OfType<Microsoft.Xrm.Sdk.Metadata.StringAttributeMetadata>().Count(attribute =>
            attribute.LogicalName == name && attribute.MaxLength == length && HasRequiredLevel(attribute, required)) == 1;

    /// <summary>確認 lookup 欄位名稱、唯一目標與 RequiredLevel 均符合候選。</summary>
    private static bool HasLookup(Microsoft.Xrm.Sdk.Metadata.EntityMetadata metadata, string name, string target,
        bool required) => metadata.Attributes?.OfType<Microsoft.Xrm.Sdk.Metadata.LookupAttributeMetadata>().Count(attribute =>
            attribute.LogicalName == name && attribute.Targets is { Length: 1 } targets && targets[0] == target &&
            HasRequiredLevel(attribute, required)) == 1;

    /// <summary>確認 TWD 整數金額採 Whole Number 欄位且必填。</summary>
    private static bool HasInteger(Microsoft.Xrm.Sdk.Metadata.EntityMetadata metadata, string name, bool required) =>
        metadata.Attributes?.OfType<Microsoft.Xrm.Sdk.Metadata.IntegerAttributeMetadata>().Count(attribute =>
            attribute.LogicalName == name && HasRequiredLevel(attribute, required)) == 1;

    /// <summary>確認付款狀態是必填的三態單選欄位，且選項值與 CR-A-010 完全相同。</summary>
    private static bool HasIntentStatus(Microsoft.Xrm.Sdk.Metadata.EntityMetadata metadata)
    {
        var attributes = metadata.Attributes?.OfType<Microsoft.Xrm.Sdk.Metadata.PicklistAttributeMetadata>()
            .Where(attribute => attribute.LogicalName == "new_intentstatus" && HasRequiredLevel(attribute, required: true))
            .ToArray();
        if (attributes is not { Length: 1 } || attributes[0].OptionSet?.Options is not { } options) return false;
        var values = options.Select(option => option?.Value).ToArray();
        return values.Length == 3 && values.All(value => value.HasValue) &&
            values.Select(value => value!.Value).ToHashSet().SetEquals([100000000, 100000001, 100000002]);
    }

    /// <summary>確認代登付款形式只有 CR-A-010 指定的 Cash／ATM／Transfer／Cheque 四個值。</summary>
    private static bool HasCashMethod(Microsoft.Xrm.Sdk.Metadata.EntityMetadata metadata)
    {
        var attributes = metadata.Attributes?.OfType<Microsoft.Xrm.Sdk.Metadata.PicklistAttributeMetadata>()
            .Where(attribute => attribute.LogicalName == "new_method" && HasRequiredLevel(attribute, required: true))
            .ToArray();
        if (attributes is not { Length: 1 } || attributes[0].OptionSet?.Options is not { } options) return false;
        var values = options.Select(option => option?.Value).ToArray();
        return values.Length == 4 && values.All(value => value.HasValue) &&
            values.Select(value => value!.Value).ToHashSet().SetEquals([100000000, 100000001, 100000002, 100000003]);
    }

    /// <summary>精確區分必填欄位與選填欄位，避免發布後的不同 RequiredLevel 被誤認相容。</summary>
    private static bool HasRequiredLevel(Microsoft.Xrm.Sdk.Metadata.AttributeMetadata attribute, bool required) =>
        attribute.RequiredLevel?.Value == (required
            ? Microsoft.Xrm.Sdk.Metadata.AttributeRequiredLevel.ApplicationRequired
            : Microsoft.Xrm.Sdk.Metadata.AttributeRequiredLevel.None);

    /// <summary>驗證伺服器候選只含 CR-A-010 支援的識別、金額、商店及狀態。</summary>
    private static void ValidateCandidate(OfferingCardOrder candidate)
    {
        if (candidate.DraftId == Guid.Empty || candidate.ChurchId == Guid.Empty || candidate.ContactId == Guid.Empty ||
            candidate.CategoryId == Guid.Empty || candidate.MerchantProfile != OfferingEndpoints.Profile ||
            !OfferingCallbackHandler.IsCanonicalOrder(candidate.OrderNumber) ||
            candidate.OrderNumber != "GS2O" + candidate.DraftId.ToString("N") ||
            candidate.Amount is <= 0 or > int.MaxValue || decimal.Truncate(candidate.Amount) != candidate.Amount ||
            candidate.State != OfferingCardState.Prepared || candidate.Version.Length != 0 ||
            candidate.Note is { Length: > 120 } || candidate.PreviousSettledDraftId == Guid.Empty)
            throw new InvalidOperationException("The offering intent candidate is invalid.");
    }

    /// <summary>在短期 lease 內重驗帳戶、Contact 與類別的同教會關聯，避免信任呼叫端 GUID。</summary>
    private static void EnsureActorScope(Microsoft.Xrm.Sdk.IOrganizationService service, Guid churchId,
        Guid contactId, Guid categoryId, CancellationToken ct)
    {
        var contact = service.Retrieve("contact", contactId, new Microsoft.Xrm.Sdk.Query.ColumnSet("parentcustomerid", "statecode"));
        ct.ThrowIfCancellationRequested();
        if (contact is not { LogicalName: "contact" } || contact.Id != contactId ||
            contact.GetAttributeValue<Microsoft.Xrm.Sdk.OptionSetValue>("statecode") is not { Value: 0 } ||
            !MatchesReference(contact, "parentcustomerid", "account", churchId))
            throw new InvalidOperationException("The offering Contact is outside the requested church.");
        var account = service.Retrieve("account", churchId,
            new Microsoft.Xrm.Sdk.Query.ColumnSet("new_product", "new_istenant", "new_istesttenant", "statecode"));
        ct.ThrowIfCancellationRequested();
        if (account is not { LogicalName: "account" } || account.Id != churchId ||
            account.GetAttributeValue<string>("new_product") != "GoodShepherd2" ||
            account.GetAttributeValue<Microsoft.Xrm.Sdk.OptionSetValue>("new_istenant") is not { Value: 100000001 } ||
            account.GetAttributeValue<Microsoft.Xrm.Sdk.OptionSetValue>("new_istesttenant") is not { Value: 100000001 } ||
            account.GetAttributeValue<Microsoft.Xrm.Sdk.OptionSetValue>("statecode") is not { Value: 0 })
            throw new InvalidOperationException("The offering church is not an active test tenant.");
        var category = service.Retrieve("new_offeringcategory", categoryId,
            new Microsoft.Xrm.Sdk.Query.ColumnSet("new_accountid", "statecode"));
        ct.ThrowIfCancellationRequested();
        if (category is not { LogicalName: "new_offeringcategory" } || category.Id != categoryId ||
            category.GetAttributeValue<Microsoft.Xrm.Sdk.OptionSetValue>("statecode") is not { Value: 0 } ||
            !MatchesReference(category, "new_accountid", "account", churchId))
            throw new InvalidOperationException("The offering category is outside the active church.");
    }

    /// <summary>以同一 Alternate Key 執行有界唯一讀回，重複列或未發布鍵均拒絕。</summary>
    private static Microsoft.Xrm.Sdk.Entity? ReadUnique(Microsoft.Xrm.Sdk.IOrganizationService service,
        string key, string value, CancellationToken ct) => QueryUnique(service, key, value, ct);

    /// <summary>按業務鍵或商戶鍵最多讀兩筆，以資料庫主鍵驗證唯一後才交付投影。</summary>
    private static Microsoft.Xrm.Sdk.Entity? QueryUnique(Microsoft.Xrm.Sdk.IOrganizationService service,
        string key, string value, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var query = new Microsoft.Xrm.Sdk.Query.QueryExpression(IntentTable)
        {
            ColumnSet = IntentColumns(),
            TopCount = 2
        };
        query.Criteria.AddCondition(key, Microsoft.Xrm.Sdk.Query.ConditionOperator.Equal, value);
        var result = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (result is null || result.MoreRecords || result.Entities.Count > 1)
            throw new InvalidOperationException("The offering intent key is not unique.");
        if (result.Entities.Count == 0) return null;
        var row = result.Entities[0];
        return row is { LogicalName: IntentTable } && row.Id != Guid.Empty ? row :
            throw new InvalidOperationException("The offering intent projection is invalid.");
    }

    /// <summary>建立不含可變顯示資料或秘密的固定付款意圖冪等鍵。</summary>
    private static string BusinessKey(Guid churchId, Guid contactId, Guid? previousId)
    {
        var source = Encoding.ASCII.GetBytes($"{churchId:N}:{contactId:N}:{previousId?.ToString("N") ?? "first"}");
        return Convert.ToHexString(SHA256.HashData(source)).ToLowerInvariant();
    }

    /// <summary>將固定 profile 與 canonical 訂單號組合為不含秘密的唯一回跳索引。</summary>
    private static string MerchantKey(string profile, string orderNumber) => profile + ":" + orderNumber;

    /// <summary>將完整原列投影為不含 SDK 參照的奉獻付款快照。</summary>
    private static OfferingCardOrder ProjectCard(Microsoft.Xrm.Sdk.Entity row, Guid churchId, Guid contactId)
    {
        var category = row.GetAttributeValue<Microsoft.Xrm.Sdk.EntityReference>("new_offeringcategoryid");
        var status = row.GetAttributeValue<Microsoft.Xrm.Sdk.OptionSetValue>("new_intentstatus")?.Value;
        var previous = row.GetAttributeValue<Microsoft.Xrm.Sdk.EntityReference>("new_previousintentid");
        var fee = row.GetAttributeValue<Microsoft.Xrm.Sdk.EntityReference>("new_feeid");
        var amount = row.GetAttributeValue<int?>("new_amount");
        if (row is not { LogicalName: IntentTable } || row.Id == Guid.Empty || row.RowVersion is not { Length: > 0 } version ||
            row.GetAttributeValue<string>("new_name") != "Gs2OfferingIntent:" + row.Id.ToString("N") ||
            !MatchesReference(row, "new_tenantid", "account", churchId) ||
            !MatchesReference(row, "new_contactid", "contact", contactId) || category is not
                { LogicalName: "new_offeringcategory", Id: var categoryId } || categoryId == Guid.Empty ||
            amount is not > 0 || status is not (100000000 or 100000001 or 100000002) ||
            row.GetAttributeValue<string>("new_businesskey") != BusinessKey(churchId, contactId, previous?.Id) ||
            row.GetAttributeValue<string>("new_merchantprofile") != OfferingEndpoints.Profile ||
            row.GetAttributeValue<string>("new_merchantorderno") != "GS2O" + row.Id.ToString("N") ||
            row.GetAttributeValue<string>("new_merchantkey") != MerchantKey(OfferingEndpoints.Profile,
                row.GetAttributeValue<string>("new_merchantorderno")!) ||
            previous is not null && (previous.LogicalName != IntentTable || previous.Id == Guid.Empty) ||
            status == 100000002 && (fee is not { LogicalName: "new_fee" } || fee.Id == Guid.Empty) ||
            fee is not null && (fee.LogicalName != "new_fee" || fee.Id == Guid.Empty) ||
            row.GetAttributeValue<string>("new_note") is { Length: > 120 })
            throw new InvalidOperationException("The persisted offering intent is incomplete or out of scope.");
        return new OfferingCardOrder(row.Id, churchId, contactId, category.Id, amount.Value,
            row.GetAttributeValue<string>("new_note"), OfferingEndpoints.Profile,
            row.GetAttributeValue<string>("new_merchantorderno")!, status.Value switch
            {
                100000000 => OfferingCardState.Prepared,
                100000001 => OfferingCardState.Unknown,
                100000002 => OfferingCardState.Paid,
                _ => throw new InvalidOperationException("The offering state is unsupported.")
            }, version, previous?.Id);
    }

    /// <summary>拒絕與已持久化意圖內容不同的冪等重送，並固定重用原訂單號與主鍵。</summary>
    private static OfferingCardOrder EnsureSameIntent(OfferingCardOrder saved, OfferingCardOrder candidate)
    {
        if (saved.ChurchId != candidate.ChurchId || saved.ContactId != candidate.ContactId ||
            saved.CategoryId != candidate.CategoryId || saved.Amount != candidate.Amount || saved.Note != candidate.Note ||
            saved.PreviousSettledDraftId != candidate.PreviousSettledDraftId || saved.MerchantProfile != candidate.MerchantProfile)
            throw new OfferingIntentConflictException();
        return saved;
    }

    /// <summary>讀取唯一教會及會友 Lookup，並拒絕實體或主鍵型別不符。</summary>
    private static bool MatchesReference(Microsoft.Xrm.Sdk.Entity row, string name, string logicalName, Guid id) =>
        row.GetAttributeValue<Microsoft.Xrm.Sdk.EntityReference>(name) is { } reference &&
        reference.LogicalName == logicalName && reference.Id == id && id != Guid.Empty;

    /// <summary>每次意圖查詢只投影必要欄位，避免把 SDK Entity 或未使用個資逸出資料層。</summary>
    private static Microsoft.Xrm.Sdk.Query.ColumnSet IntentColumns() => new(
        "new_name", "new_tenantid", "new_contactid", "new_offeringcategoryid", "new_previousintentid", "new_businesskey",
        "new_merchantkey", "new_merchantprofile", "new_merchantorderno", "new_amount", "new_note",
        "new_intentstatus", "new_feeid");

    /// <summary>將代登資料投影限制在 CR-A-010 欄位，不讀取稽核、付款憑證或其他教會資料。</summary>
    private static Microsoft.Xrm.Sdk.Query.ColumnSet CashDraftColumns() => new(
        "new_tenantid", "new_actorcontactid", "new_donorcontactid", "new_offeringcategoryid",
        "new_operationid", "new_amount", "new_note", "new_method", "statecode", "versionnumber");

}
