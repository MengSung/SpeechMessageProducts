/*
 * 檔案整體說明
 * CR-A-015 八把鍵依 goodshepherd20 SDK 逐一讀回的原始欄序比對，不排序收到的鍵，也不忽略租戶欄。
 * 依 CR-A-015 驗換版雙鍵、排程雙鍵、租戶異常鍵及每個查閱欄的稽核，任一不符即拒絕。
 * 目的與定位：G4-2 D365 試用生命週期四個 Core port 的隔離候選，依 CR-A-015 僅限 goodshepherd20 測試組織。
 * 到期占用以三列版本與雙鍵保護，提交後才讀回首次權限，任何不確定結果只可查原單。
 * 已驗原單終態以同交易保存帳戶、占用、名額、原意圖及排程，僅新增後續意圖，不在交易內扣款或操作宮格。
 * 主要流程：每次呼叫先檢查呼叫端取消、固定產品及組織設定，再借用單次 SDK lease 驗證 WhoAmI 與組織唯一名稱；
 * 接著以 RetrieveAsIfPublished=false 取得六個生命週期實體與 Channel／MenuSet Lookup 目標的新鮮 metadata，
 * 核對試用世代欄、UserOwned／Audit／樂觀並行、Active alternate key，以及 Lookup 子端 ManyToOne 和目標端 OneToMany 的同一關聯身份。任一缺少或形狀不符即在業務列 I/O 前拒絕。
 * 適用範圍與不變條件：內部占用列儲存只以同教會的伺服器主鍵、世代與操作鍵建立及核對原列，不更新帳戶、
 * 發出付款許可或改寫既有狀態。已占用的到期請款只按原操作與對帳工作讀回，不給重送權。待查原單須有已發布的不可變商戶與世代綁定。未知結果與排程重查、異常以同交易保存。雙鍵不一致、逾時及衝突皆不重送。清理及換版異常另由同類別的異常檔核對原工作後只新增紀錄。其餘流程仍欠同交易 F8、
 * account RowVersion CAS、原商戶單及排程復原契約，通過 metadata 後仍須拒絕，不可用低階資料列代替權威判定。
 * 使用邊界與維護：manager 由 Host 擁有，本類只借用並確定釋放一次 lease；任何 SDK 身分或 metadata 故障淘汰該 lease。
 * 同步 SDK 操作在返回前完整排空，呼叫端取消於 SDK 邊界前後傳遞。SDK 資料只留在當次委派，無 cache、timer、背景工作或跨租戶狀態。
 * 驗證方式：合成 SDK 測試移除或扭曲每項 Published metadata，斷言任何 mismatch 都早於業務列讀寫；此離線候選不代表實機發布讀回。
 */
using System.Globalization;
using Microsoft.Xrm.Sdk.Query;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Lifecycle;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Billing;

/// <summary>表示 CR-A-015 尚無完整發布讀回與可安全映射的生命週期欄位契約。</summary>
internal sealed class D365TrialLifecycleContractException : InvalidOperationException
{
    /// <summary>固定且不包含教會、試用、付款或 SDK 欄位資料的錯誤訊息。</summary>
    internal const string SafeMessage = "G4-2 權威資料契約尚未完成發布讀回；操作已拒絕。";

    /// <summary>建立可安全分類的固定契約錯誤。</summary>
    internal D365TrialLifecycleContractException() : base(SafeMessage) { }
}

/// <summary>依 CR-A-015 保存及核對單筆占用資料，並保留原資源異常，未具備交易權威的方法拒絕執行。</summary>
internal sealed partial class D365TrialLifecycleStore : ITrialMaintenanceStore, IRetentionStore,
    ITenantCleanupAuthority, ITrialMenuSwapAuthority
{
    private const string Product = "GoodShepherd2";
    private const string TrialClaim = "new_gs2trialclaim";
    private const string CleanupResource = "new_gs2cleanupresource";
    private const string MenuSwap = "new_gs2menuswap";
    private const string TrialJob = "new_gs2trialjob";
    private const string LifecycleIncident = "new_gs2lifecycleincident";
    private const string LineChannel = "new_linechannel";
    private const string MenuSet = "new_menuset";
    private const string TrialGeneration = "new_trialgeneration";
    private const int Claimed = 100000000;
    private readonly IDataverseConnectionManager manager;
    private readonly SchedulingOptions deployment;

    /// <summary>保存 Host 的固定測試部署快照與借用型連線管理器，不接收 request 權限或 SDK service。</summary>
    public D365TrialLifecycleStore(IDataverseConnectionManager manager, SchedulingOptions deployment)
    {
        this.manager = manager ?? throw new ArgumentNullException(nameof(manager));
        this.deployment = deployment ?? throw new ArgumentNullException(nameof(deployment));
    }

    /// <summary>到期首次占用與對帳同交易建立，僅讀回同一新操作才允許首次送出。缺首次授權、取消權限或排程契約都不得授予送出權。</summary>
    public Task<TrialClaimResult> ClaimAsync(LifecycleScope scope, TrialMaintenanceAction action, Guid? actorId,
        DateTimeOffset nowUtc, CancellationToken cancellationToken) =>
        Task.FromResult(WithPublishedContract(scope, sdk =>
        {
            if (action != TrialMaintenanceAction.Capture || actorId.HasValue || nowUtc.Offset != TimeSpan.Zero ||
                nowUtc == default) throw new D365TrialLifecycleContractException();
            TrialClaimResult? initial = null;
            var claim = ReadOriginalClaim(sdk, scope, scope.TenantId, null, out _, cancellationToken,
                (account, generation) => initial = CreateFirstClaim(sdk, scope, account, generation, nowUtc, cancellationToken))?.Value;
            if (initial != null) return initial;
            if (claim == null) return new TrialClaimResult(TrialLifecycleOutcome.Conflict);
            if (claim.Action != action) return new TrialClaimResult(TrialLifecycleOutcome.Conflict);
            if (nowUtc < claim.Trial.TrialEndsAtUtc) return new TrialClaimResult(TrialLifecycleOutcome.NotDue);
            ReadReconcileJob(sdk, claim, cancellationToken);
            return new TrialClaimResult(TrialLifecycleOutcome.Processing, claim, MaySubmit: false);
        }, cancellationToken, requireTrialJobs: true));

    /// <summary>依當前試用世代讀回原占用及商戶綁定。過期租約僅供對帳，不能作為重新送出授權。</summary>
    public Task<TrialMaintenanceClaim?> ReadPendingClaimAsync(LifecycleScope scope, Guid trialId,
        CancellationToken cancellationToken) => Task.FromResult(WithPublishedContract(scope,
            sdk =>
            {
                var current = ReadOriginalClaim(sdk, scope, trialId, cancellationToken)?.Value;
                if (current != null) ReadReconcileJob(sdk, current, cancellationToken);
                return current;
            }, cancellationToken, requireTrialJobs: true));

    /// <summary>只保存與原占用一致的結果。晚到回覆沿原操作回傳終態，不改寫已完成工作。</summary>
    public Task<TrialLifecycleOutcome> RecordAsync(TrialMaintenanceClaim claim, TrialLifecycleOutcome outcome,
        TrialBankEvidence? evidence, DateTimeOffset? retainUntilUtc, CancellationToken cancellationToken) =>
        Task.FromResult(WithPublishedContract(claim.Trial.Scope, sdk =>
        {
            var rows = ReadOriginalClaim(sdk, claim.Trial.Scope, claim.Trial.TrialId, claim, out var saved, cancellationToken);
            if (saved.HasValue) return saved.Value;
            // 未知結果的同值 CAS 會推進帳戶版本。只准相同待查操作沿用新版本，其餘業務欄、租約與欄標須完全相同。
            if (rows == null || (rows.Value != claim &&
                (rows.Claim.GetAttributeValue<OptionSetValue>("new_claimstatus")?.Value != 100000001 ||
                 string.IsNullOrWhiteSpace(claim.Trial.Version) ||
                 rows.Value != (claim with { Trial = claim.Trial with { Version = rows.Value.Trial.Version } }))))
                throw new D365TrialLifecycleContractException();
            return outcome == TrialLifecycleOutcome.Unknown && !retainUntilUtc.HasValue
                ? RecordUnknown(sdk, rows, evidence, cancellationToken)
                : RecordTerminal(sdk, rows, outcome, evidence, retainUntilUtc, cancellationToken);
        }, cancellationToken, requireTrialJobs: true));

    /// <summary>先驗同教會有效同工才讀保留快照，不授予恢復操作。</summary>
    public Task<TrialLifecycleSnapshot?> ReadAsync(LifecycleScope scope, Guid actorId,
        CancellationToken cancellationToken) => Task.FromResult(WithPublishedContract(scope,
            sdk => ReadRetainedSnapshot(sdk, scope, actorId, cancellationToken), cancellationToken));

    /// <summary>在恢復條件、F8 權限及原名額同交易 CAS 未有發布契約時拒絕任何更新。</summary>
    public Task<TrialLifecycleOutcome> TryRestoreAsync(TrialLifecycleSnapshot expected, Guid actorId,
        DateTimeOffset nowUtc, CancellationToken cancellationToken) =>
        Reject<TrialLifecycleOutcome>(expected?.Scope ?? default, cancellationToken);

    /// <summary>清理 claim 及完整資源清冊未有發布欄鍵讀回時拒絕清理或名額釋放。</summary>
    public Task<TenantCleanupClaimResult> ClaimCleanupAsync(LifecycleScope scope, Guid expectedTrialId,
        DateTimeOffset nowUtc, CancellationToken cancellationToken) => Reject<TenantCleanupClaimResult>(scope, cancellationToken);

    /// <summary>逐資源唯一鍵、狀態、owner 與 fencing 尚未核准前拒絕執行外部或 Dataverse 清理。</summary>
    public Task<TrialLifecycleOutcome> ProcessResourceAsync(TenantCleanupPlan plan, CleanupResource resource,
        CancellationToken cancellationToken) => Reject<TrialLifecycleOutcome>(plan?.Trial.Scope ?? default, cancellationToken);

    /// <summary>依原資源、操作及試用世代記錄清理失敗，絕不更改接手者的進度。</summary>
    public Task RecordCleanupFailureAsync(TenantCleanupPlan plan, LifecycleAnomaly anomaly,
        CancellationToken cancellationToken) => RecordIncident(plan, null, anomaly, cancellationToken);

    /// <summary>換版 saga 及其 Active key 未完成發布讀回前拒絕建立或取得續作權。</summary>
    public Task<TrialMenuSwapClaim> PrepareDestinationAsync(LifecycleScope scope, Guid trialId,
        CancellationToken cancellationToken) => Reject<TrialMenuSwapClaim>(scope, cancellationToken);

    /// <summary>LINE 權限、目的地及同世代 stage fence 未有可驗證契約時拒絕連結或驗證宮格。</summary>
    public Task<TrialLifecycleOutcome> LinkAndVerifyAsync(TrialMenuSwapPlan plan,
        CancellationToken cancellationToken) => Reject<TrialLifecycleOutcome>(plan?.Scope ?? default, cancellationToken);

    /// <summary>未能證明原宮格與已連結目的地仍屬同世代時拒絕退役來源宮格。</summary>
    public Task<TrialLifecycleOutcome> RetireOriginalAsync(TrialMenuSwapPlan plan,
        CancellationToken cancellationToken) => Reject<TrialLifecycleOutcome>(plan?.Scope ?? default, cancellationToken);

    /// <summary>核對原換版工作與宮格後保存異常，重播沿用原通知狀態。</summary>
    public Task RecordSwapFailureAsync(TrialMenuSwapPlan plan, LifecycleAnomaly anomaly,
        CancellationToken cancellationToken) => RecordIncident(null, plan, anomaly, cancellationToken);

    /// <summary>以固定部署及新鮮 metadata 驗證組織邊界；任何缺口都不觸碰業務列，SDK lease 由同一呼叫釋放。</summary>
    private Task<T> Reject<T>(LifecycleScope scope, CancellationToken cancellationToken)
    {
        EnsurePublishedContract(scope, cancellationToken);
        return Task.FromException<T>(new D365TrialLifecycleContractException());
    }

    /// <summary>
    /// 持久化一筆伺服器配置的初始占用，僅供已核定測試組織內部資料層使用，絕不從 HTTP 或工作本文直接繫結。
    /// 兩個 Lookup 同指當前教會。初始 fence 固定為一、租約一分鐘，UTC 精度到秒，重入必須沿用首次的全部值。
    /// Created 只表示本次建列並核對成功，不能作為銀行送出權。若傳輸失敗，呼叫端只能沿原主鍵與兩把替代鍵對帳。
    /// </summary>
    internal (Guid ClaimId, bool Created) PersistClaimRow(LifecycleScope scope, Guid trialId, long generation,
        Guid claimId, Guid operationId, TrialMaintenanceAction action, DateTimeOffset claimedAtUtc,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!scope.IsValid || scope.OrganizationId != deployment.OrganizationId || trialId != scope.TenantId ||
            generation <= 0 || claimId == Guid.Empty || operationId == Guid.Empty ||
            action is not (TrialMaintenanceAction.Capture or TrialMaintenanceAction.Cancel) ||
            claimedAtUtc.Offset != TimeSpan.Zero || claimedAtUtc.Year < 1753 ||
            claimedAtUtc > DateTimeOffset.MaxValue.AddMinutes(-1))
            throw new D365TrialLifecycleContractException();

        var claimed = DateTimeOffset.FromUnixTimeSeconds(claimedAtUtc.ToUnixTimeSeconds()).UtcDateTime;
        string version = generation.ToString("D19", CultureInfo.InvariantCulture);
        string operation = operationId.ToString("D");
        int command = action == TrialMaintenanceAction.Capture ? 100000000 : 100000001;
        var expires = claimed.AddMinutes(1);
        const string firstFence = "0000000000000000001";
        return WithPublishedContract(scope, service =>
        {
            // 一次查兩鍵的聯集，避免只依世代鍵誤收其他命令，或只依操作鍵略過另一世代。
            var query = new QueryExpression(TrialClaim)
            {
                TopCount = 2,
                ColumnSet = new ColumnSet("new_tenantid", "new_trialid", "new_generation", "new_operationid",
                    "new_action", "new_claimstatus", "new_fence", "new_claimedon", "new_leaseexpireson")
            };
            query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, scope.TenantId);
            var either = query.Criteria.AddFilter(LogicalOperator.Or);
            either.AddCondition("new_operationid", ConditionOperator.Equal, operation);
            var sameTrial = either.AddFilter(LogicalOperator.And);
            sameTrial.AddCondition("new_trialid", ConditionOperator.Equal, trialId);
            sameTrial.AddCondition("new_generation", ConditionOperator.Equal, version);

            var rows = service.RetrieveMultiple(query);
            cancellationToken.ThrowIfCancellationRequested();
            bool created = rows is { MoreRecords: false, Entities.Count: 0 };
            if (created)
            {
                // 由兩個 Active key 裁定跨程序競爭，不能以 Upsert 覆蓋另一方的命令、租約或終態。
                var candidate = new Entity(TrialClaim, claimId)
                {
                    ["new_name"] = operation,
                    ["new_tenantid"] = new EntityReference("account", scope.TenantId),
                    ["new_trialid"] = new EntityReference("account", trialId),
                    ["new_generation"] = version,
                    ["new_operationid"] = operation,
                    ["new_action"] = new OptionSetValue(command),
                    ["new_claimstatus"] = new OptionSetValue(Claimed),
                    ["new_fence"] = firstFence,
                    ["new_claimedon"] = claimed,
                    ["new_leaseexpireson"] = expires
                };
                cancellationToken.ThrowIfCancellationRequested();
                if (service.Create(candidate) != claimId) throw new D365TrialLifecycleContractException();
                cancellationToken.ThrowIfCancellationRequested();
                rows = service.RetrieveMultiple(query);
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (rows is not { MoreRecords: false, Entities.Count: 1 } ||
                rows.Entities[0] is not { LogicalName: TrialClaim } row || row.Id != claimId ||
                row.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account" } tenant ||
                tenant.Id != scope.TenantId ||
                row.GetAttributeValue<EntityReference>("new_trialid") is not { LogicalName: "account" } trial ||
                trial.Id != trialId || row.GetAttributeValue<string>("new_generation") != version ||
                row.GetAttributeValue<string>("new_operationid") != operation ||
                row.GetAttributeValue<OptionSetValue>("new_action")?.Value != command ||
                row.GetAttributeValue<OptionSetValue>("new_claimstatus")?.Value != Claimed ||
                row.GetAttributeValue<string>("new_fence") != firstFence ||
                row.GetAttributeValue<DateTime>("new_claimedon") != claimed ||
                row.GetAttributeValue<DateTime>("new_leaseexpireson") != expires)
                throw new D365TrialLifecycleContractException();
            return (claimId, created);
        }, cancellationToken);
    }

    /// <summary>未開放的權威方法只走同一份組織及中繼資料核對，禁止透過此路徑存取業務列。</summary>
    private void EnsurePublishedContract(LifecycleScope scope, CancellationToken cancellationToken) =>
        WithPublishedContract(scope, static _ => true, cancellationToken);

    /// <summary>在同一短效租約內驗證固定部署、組織、六表及兩類 Lookup 後執行委派，只回傳脫離 SDK 的純值。</summary>
    private T WithPublishedContract<T>(LifecycleScope scope, Func<IOrganizationService, T> operation,
        CancellationToken cancellationToken, bool requireTrialJobs = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!scope.IsValid || scope.OrganizationId != deployment.OrganizationId || deployment.Product != Product ||
            deployment.OrganizationId != D365TenantApplicationAccountLookup.TestOrganizationId)
            throw new InvalidOperationException("The G4-2 deployment scope is invalid.");

        return GoodShepherd2SchedulingCrmLease.Execute<T>(manager, deployment.OrganizationId, service =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (service.Execute(new RetrieveCurrentOrganizationRequest()) is not RetrieveCurrentOrganizationResponse organization ||
                organization.Detail is not { UniqueName: "goodshepherd20" } detail ||
                detail.OrganizationId != D365TenantApplicationAccountLookup.TestOrganizationId)
                throw new InvalidOperationException("The G4-2 organization identity is invalid.");

            RequirePublishedContract(service, requireTrialJobs);
            cancellationToken.ThrowIfCancellationRequested();
            return operation(service);
        }, cancellationToken);
    }

    /// <summary>要求明確的非 AsIfPublished metadata、正式主鍵、Active keys 與每個 Lookup 雙端關聯身份。</summary>
    internal static void RequirePublishedContract(IOrganizationService service, bool requireTrialJobs = false)
    {
        var account = ReadMetadata(service, "account");
        var claim = ReadMetadata(service, TrialClaim);
        var cleanup = ReadMetadata(service, CleanupResource);
        var swap = ReadMetadata(service, MenuSwap);
        var job = ReadMetadata(service, TrialJob);
        var incident = ReadMetadata(service, LifecycleIncident);
        var lineChannel = ReadMetadata(service, LineChannel);
        var menuSet = ReadMetadata(service, MenuSet);

        if (account.PrimaryIdAttribute != "accountid" || !HasString19(account, TrialGeneration, required: false) ||
            account.IsOptimisticConcurrencyEnabled != true || lineChannel.PrimaryIdAttribute != "new_linechannelid" ||
            menuSet.PrimaryIdAttribute != "new_menusetid")
            throw new D365TrialLifecycleContractException();

        RequireTable(claim, TrialClaim,
            ("new_ak_gs2trialclaim_scope", ["new_generation", "new_tenantid", "new_trialid"]),
            ("new_ak_gs2trialclaim_operation", ["new_operationid", "new_tenantid"]));
        RequireTable(cleanup, CleanupResource,
            ("new_ak_gs2cleanupresource_resource", ["new_entitylogicalname", "new_generation", "new_resourceid", "new_resourcekind", "new_tenantid", "new_trialid"]));
        RequireTable(swap, MenuSwap,
            ("new_ak_gs2menuswap_trialgeneration", ["new_generation", "new_tenantid", "new_trialid"]),
            ("new_ak_gs2menuswap_operation", ["new_operationid", "new_tenantid"]));
        RequireSupportTable(job, TrialJob,
            ["new_generation", "new_jobkind", "new_tenantid", "new_trialid"]);
        if (requireTrialJobs && !HasTrialJobs(job)) throw new D365TrialLifecycleContractException();
        RequireSupportTable(incident, LifecycleIncident, ["new_incidentkey", "new_tenantid"]);

        RequireLookupRelationship(claim, account, "new_tenantid");
        RequireLookupRelationship(claim, account, "new_trialid");
        RequireLookupRelationship(cleanup, account, "new_tenantid");
        RequireLookupRelationship(cleanup, account, "new_trialid");
        RequireLookupRelationship(swap, account, "new_tenantid");
        RequireLookupRelationship(swap, account, "new_trialid");
        RequireLookupRelationship(swap, lineChannel, "new_originalchannelid");
        RequireLookupRelationship(swap, lineChannel, "new_targetchannelid");
        RequireLookupRelationship(swap, menuSet, "new_originalmenusetid");
        RequireLookupRelationship(swap, menuSet, "new_targetmenusetid");
        RequireLookupRelationship(job, account, "new_tenantid");
        RequireLookupRelationship(job, account, "new_trialid");
        RequireLookupRelationship(incident, account, "new_tenantid");
        RequireLookupRelationship(incident, account, "new_trialid");
    }

    /// <summary>核對 Lookup 的子端與目標端以同一非空 metadata ID、SchemaName 及完整端點描述外鍵。</summary>
    private static void RequireLookupRelationship(EntityMetadata referencingEntity, EntityMetadata referencedEntity,
        string referencingAttribute)
    {
        var childRelationships = referencingEntity.ManyToOneRelationships?.Where(relationship =>
            relationship?.ReferencingEntity == referencingEntity.LogicalName &&
            relationship.ReferencingAttribute == referencingAttribute).Take(2).ToArray();
        var parentRelationships = referencedEntity.OneToManyRelationships?.Where(relationship =>
            relationship?.ReferencingEntity == referencingEntity.LogicalName &&
            relationship.ReferencingAttribute == referencingAttribute).Take(2).ToArray();
        if (childRelationships is not [{ } childRelationship] ||
            parentRelationships is not [{ } parentRelationship] ||
            childRelationship.MetadataId is not { } relationshipId || relationshipId == Guid.Empty ||
            parentRelationship.MetadataId != relationshipId ||
            string.IsNullOrWhiteSpace(childRelationship.SchemaName) ||
            childRelationship.SchemaName != parentRelationship.SchemaName ||
            childRelationship.ReferencedEntity != referencedEntity.LogicalName ||
            parentRelationship.ReferencedEntity != referencedEntity.LogicalName ||
            string.IsNullOrWhiteSpace(referencedEntity.PrimaryIdAttribute) ||
            childRelationship.ReferencedAttribute != referencedEntity.PrimaryIdAttribute ||
            parentRelationship.ReferencedAttribute != referencedEntity.PrimaryIdAttribute ||
            childRelationship.ReferencingEntity != referencingEntity.LogicalName ||
            parentRelationship.ReferencingEntity != referencingEntity.LogicalName ||
            childRelationship.ReferencingAttribute != referencingAttribute ||
            parentRelationship.ReferencingAttribute != referencingAttribute)
            throw new D365TrialLifecycleContractException();
    }

    /// <summary>只讀取發布 metadata；response 缺失、LogicalName 不一致或候選要求 AsIfPublished 都拒絕。</summary>
    private static EntityMetadata ReadMetadata(IOrganizationService service, string logicalName)
    {
        var response = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = logicalName,
            EntityFilters = EntityFilters.Entity | EntityFilters.Attributes | EntityFilters.Relationships,
            RetrieveAsIfPublished = false
        }) as RetrieveEntityResponse;
        if (response?.EntityMetadata is not { } metadata || metadata.LogicalName != logicalName)
            throw new D365TrialLifecycleContractException();
        return metadata;
    }

    /// <summary>檢查 UserOwned、Audit、RowVersion 能力與唯一且 Active 的精確 key 欄序。</summary>
    private static void RequireTable(EntityMetadata metadata, string logicalName,
        params (string KeyName, string[] Fields)[] keys)
    {
        var keyFields = keys.SelectMany(key => key.Fields).Distinct(StringComparer.Ordinal).ToArray();
        bool hasAllKeys = keys.Length > 0 && keys.All(key => HasActiveKey(metadata, key.KeyName, key.Fields));
        if (metadata.PrimaryIdAttribute != logicalName + "id" || metadata.PrimaryNameAttribute != "new_name" ||
            metadata.OwnershipType != OwnershipTypes.UserOwned || metadata.IsAuditEnabled?.Value != true ||
            metadata.IsOptimisticConcurrencyEnabled != true || !hasAllKeys ||
            !HasUniqueAttributes(metadata, keyFields) || !HasRequiredString(metadata, "new_name", 100) ||
            !HasRequiredSupportAccountLookup(metadata, "new_tenantid") ||
            !HasRequiredSupportAccountLookup(metadata, "new_trialid") ||
            !HasString19(metadata, "new_generation", required: true) || !HasGuidString(metadata, "new_operationid", required: true) ||
            !HasString19(metadata, "new_fence", required: true) ||
            !HasRequiredUserLocalDateTime(metadata, "new_leaseexpireson") ||
            !HasKindSpecificFields(metadata, logicalName))
            throw new D365TrialLifecycleContractException();
    }

    /// <summary>逐表驗證 claim、清理與換版的唯一原單狀態欄，防止 metadata gate 只驗鍵而放過欠缺續作資料。</summary>
    private static bool HasKindSpecificFields(EntityMetadata metadata, string logicalName) => logicalName switch
    {
        TrialClaim => HasRequiredChoice(metadata, "new_action", [100000000, 100000001]) &&
            HasRequiredChoice(metadata, "new_claimstatus", [100000000, 100000001, 100000002, 100000003, 100000004]) &&
            HasRequiredUserLocalDateTime(metadata, "new_claimedon"),
        CleanupResource => HasRequiredString(metadata, "new_entitylogicalname", 128) &&
            HasGuidString(metadata, "new_resourceid", required: true) &&
            HasRequiredChoice(metadata, "new_resourcekind", [100000000, 100000001, 100000002, 100000003, 100000004]) &&
            HasRequiredChoice(metadata, "new_cleanupstatus", [100000000, 100000001, 100000002, 100000003]),
        MenuSwap => HasRequiredLookup(metadata, "new_originalchannelid", "new_linechannel") &&
            HasRequiredLookup(metadata, "new_targetchannelid", "new_linechannel") &&
            HasRequiredLookup(metadata, "new_originalmenusetid", "new_menuset") &&
            HasRequiredLookup(metadata, "new_targetmenusetid", "new_menuset") &&
            HasRequiredUserLocalDateTime(metadata, "new_preparedon") &&
            HasRequiredChoice(metadata, "new_swapstatus", [100000000, 100000001, 100000002, 100000003, 100000004]),
        _ => false
    };

    /// <summary>一張正式實體的 key 必須唯一命名、Active 且欄序與候選讀回逐字相同。</summary>
    private static bool HasActiveKey(EntityMetadata metadata, string keyName, string[] fields)
    {
        var keys = metadata.Keys?.Where(candidate => candidate.LogicalName == keyName).Take(2).ToArray();
        return keys is [var key] && key.EntityKeyIndexStatus == EntityKeyIndexStatus.Active &&
            key.KeyAttributes.SequenceEqual(fields, StringComparer.Ordinal);
    }

    /// <summary>驗證 CR-A-015 兩個暫定續作實體的識別、隔離欄位、型別與精確 Active key 欄序。</summary>
    private static void RequireSupportTable(EntityMetadata metadata, string logicalName, string[] keyFields)
    {
        string keyName = logicalName == TrialJob
            ? "new_ak_gs2trialjob_scope" : "new_ak_gs2lifecycleincident_key";
        bool validCommonFields = HasRequiredSupportAccountLookup(metadata, "new_tenantid") &&
            HasRequiredSupportAccountLookup(metadata, "new_trialid") && HasString19(metadata, "new_generation", required: true) &&
            HasGuidString(metadata, "new_operationid", required: true);
        bool validSpecificFields = logicalName == TrialJob
            ? HasActiveKey(metadata, "new_ak_gs2trialjob_jobkey", ["new_jobkey", "new_tenantid"]) &&
                HasRequiredString(metadata, "new_jobkey", 100) &&
                (HasRequiredChoice(metadata, "new_jobkind", [100000000, 100000001, 100000002, 100000003, 100000004]) ||
                    HasTrialJobs(metadata)) &&
                HasRequiredUserLocalDateTime(metadata, "new_dueon") &&
                HasRequiredChoice(metadata, "new_jobstatus", [100000000, 100000001, 100000002, 100000003, 100000004])
            : HasRequiredString(metadata, "new_incidentkey", 128) &&
                HasRequiredChoice(metadata, "new_incidentkind", [100000000, 100000001, 100000002, 100000003, 100000004]) &&
                HasRequiredString(metadata, "new_resourcekey", 160) &&
                HasRequiredString(metadata, "new_incidentstatus", 400) &&
                HasRequiredChoice(metadata, "new_notificationintent", [100000000, 100000001, 100000002]) &&
                HasRequiredUserLocalDateTime(metadata, "new_createdonutc");
        bool validName = HasRequiredString(metadata, "new_name", 100);

        if (metadata.PrimaryIdAttribute != logicalName + "id" || metadata.PrimaryNameAttribute != "new_name" ||
            metadata.OwnershipType != OwnershipTypes.UserOwned || metadata.IsAuditEnabled?.Value != true ||
            metadata.IsOptimisticConcurrencyEnabled != true || !validName || !validCommonFields || !validSpecificFields ||
            !HasActiveKey(metadata, keyName, keyFields))
            throw new D365TrialLifecycleContractException();
    }

    /// <summary>每一正式 key 欄位都必須恰有一份 Published attribute 定義，不能依缺值或同名欄位猜測。</summary>
    private static bool HasUniqueAttributes(EntityMetadata metadata, string[] fieldNames) =>
        fieldNames.All(field => metadata.Attributes?.Count(attribute => attribute.LogicalName == field) == 1);

    /// <summary>驗證 String(19) 業務世代／Fence；帳戶欄可選填，Durable 支援表欄必須 ApplicationRequired。</summary>
    private static bool HasString19(EntityMetadata metadata, string field, bool required) =>
        metadata.Attributes?.OfType<StringAttributeMetadata>().Count(attribute => attribute.LogicalName == field &&
            attribute.MaxLength == 19 && (!required ||
                attribute.RequiredLevel?.Value == AttributeRequiredLevel.ApplicationRequired)) == 1;

    /// <summary>GUID 欄位只能是 String(36) 標準 D 格式容量，並符合固定必填狀態。</summary>
    private static bool HasGuidString(EntityMetadata metadata, string field, bool required) =>
        metadata.Attributes?.OfType<StringAttributeMetadata>().Count(attribute => attribute.LogicalName == field &&
            attribute.MaxLength == 36 && attribute.RequiredLevel?.Value ==
                (required ? AttributeRequiredLevel.ApplicationRequired : AttributeRequiredLevel.None)) == 1;

    /// <summary>必要字串欄位須以唯一的 String metadata 讀回。</summary>
    private static bool HasRequiredString(EntityMetadata metadata, string field, int minimumLength) =>
        metadata.Attributes?.OfType<StringAttributeMetadata>()
            .Where(attribute => attribute.LogicalName == field)
            .Select(attribute => attribute.RequiredLevel?.Value == AttributeRequiredLevel.ApplicationRequired &&
                attribute.MaxLength >= minimumLength)
            .ToArray() is [true];

    /// <summary>Lookup 必須唯一指向候選正式實體，且 Published RequiredLevel 為 ApplicationRequired。</summary>
    private static bool HasRequiredLookup(EntityMetadata metadata, string field, string target) =>
        metadata.Attributes?.OfType<LookupAttributeMetadata>()
            .Where(attribute => attribute.LogicalName == field)
            .Select(attribute => attribute.RequiredLevel?.Value == AttributeRequiredLevel.ApplicationRequired &&
                attribute.IsAuditEnabled?.Value == true && attribute.Targets is { Length: 1 } targets && targets[0] == target)
            .ToArray() is [true];

    /// <summary>必要 UTC 時點欄位須使用 UserLocal／DateAndTime，避免把日期或時區語意猜成 UTC。</summary>
    private static bool HasRequiredUserLocalDateTime(EntityMetadata metadata, string field) =>
        metadata.Attributes?.OfType<DateTimeAttributeMetadata>()
            .Where(attribute => attribute.LogicalName == field)
            .Select(attribute => attribute.RequiredLevel?.Value == AttributeRequiredLevel.ApplicationRequired &&
                attribute.Format == DateTimeFormat.DateAndTime && attribute.DateTimeBehavior?.Value == DateTimeBehavior.UserLocal)
            .ToArray() is [true];

    /// <summary>必要 Choice 欄必須具有完全相符的候選整數集合；LCID 標籤仍須由線 C 發布讀回核對。</summary>
    private static bool HasRequiredChoice(EntityMetadata metadata, string field, int[] expectedValues)
    {
        var choices = metadata.Attributes?.OfType<PicklistAttributeMetadata>()
            .Where(attribute => attribute.LogicalName == field).ToArray();
        return choices is [var choice] &&
            choice.RequiredLevel?.Value == AttributeRequiredLevel.ApplicationRequired &&
            choice.OptionSet?.Options is { } options &&
            options.Select(option => option.Value ?? int.MinValue).Order().SequenceEqual(expectedValues.Order());
    }

    /// <summary>續作實體的 Account Lookup 必須唯一、必填且只指向 account。</summary>
    private static bool HasRequiredSupportAccountLookup(EntityMetadata metadata, string field) =>
        HasRequiredLookup(metadata, field, "account");
}
