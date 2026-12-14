/*
 * 檔案整體說明
 * 目的與定位：G4-2 到期清理續作，將 Core 的清理計畫對應到 goodshepherd20 已發布的清理排程與資源進度。
 * 主要功能與流程：依當前試用、原取消占用、原名額與雙鍵排程查證。只有已隔離為清理中的名額可接手過期工作；
 * 名額仍為一般配發時無法從零筆或部分進度推論完整 LINE 清冊，不能自行初始化。已完成步驟僅供原鍵重播。
 * 使用邊界與維護：只允許同案到期試用工作在同一交易取消，不操作銀行、LINE 或釋放名額。帳實證明欠缺即拒絕。
 * 清冊最多 4096 列，僅在本次短期 SDK 租約內建構，對外只交付唯讀純值。所有版本衝突、取消及逾時均退出，
 * 不自行重送；同步呼叫由外層排空後釋放租約。合成測試驗證過期接手、清冊歧義、原案隔離及交易失敗。
 */
using System.Globalization;
using LineMessagingProcessor.Core.ChannelPool;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd.Core.Lifecycle;
using Resource = SpeechMessageProducts.GoodShepherd.Core.Lifecycle.CleanupResource;

namespace SpeechMessageProducts.GoodShepherd2.Web.Billing;

/// <summary>以排程主鍵作為清理領件識別，取消占用與清理工作共用原操作識別，欄標由清理排程單獨遞增。</summary>
internal sealed partial class D365TrialLifecycleStore
{
    /// <summary>交易內需比對的同一組原列。只在 SDK 委派內保留，不讓 Core 持有任何可改寫的資料列。</summary>
    private sealed record CleanupRows(TenantCleanupPlan Plan, Entity Account, Entity Slot, Entity Intent,
        Entity Cancellation, Entity Job, Dictionary<Resource, Entity> Steps);

    /// <summary>未到期及尚在租期的工作均不交付計畫。接手須一次更新全部欄標，任何失敗均不可發布局部計畫。</summary>
    public Task<TenantCleanupClaimResult> ClaimCleanupAsync(LifecycleScope scope, Guid expectedTrialId,
        DateTimeOffset nowUtc, CancellationToken cancellationToken) => Task.FromResult(WithPublishedContract(scope, sdk =>
    {
        if (expectedTrialId != scope.TenantId || nowUtc.Offset != TimeSpan.Zero || nowUtc == default)
            throw new D365TrialLifecycleContractException();
        var rows = ReadCleanup(sdk, scope, nowUtc, cancellationToken);
        if (rows == null) return new TenantCleanupClaimResult(TrialLifecycleOutcome.NotDue);
        if (rows.Plan.LeaseExpiresAtUtc > nowUtc || rows.Plan.LeaseExpiresAtUtc > DateTimeOffset.UtcNow)
            return new TenantCleanupClaimResult(TrialLifecycleOutcome.Processing);

        // 接手須同批保護四列原案及一列工作，超過九百項時不拆分租約或部分接手。
        if (rows.Steps.Count > 895) throw new D365TrialLifecycleContractException();
        long fence = checked(rows.Plan.Fence + 1);
        var expiry = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()).AddMinutes(5);
        if (expiry <= nowUtc) throw new D365TrialLifecycleContractException();
        var requests = CleanupGuards(rows);
        foreach (var row in rows.Steps.Values.Prepend(rows.Job))
        {
            var patch = AddGuard(requests, row, "new_fence");
            patch["new_fence"] = fence.ToString("D19", CultureInfo.InvariantCulture);
            patch["new_leaseexpireson"] = expiry.UtcDateTime;
        }
        CommitCleanup(sdk, requests, expiry, cancellationToken);
        // 守門更新會推進帳戶版本。必須從交易後的原列重組，不能交出舊版或其他接手者的清冊。
        var current = ReadCleanup(sdk, scope, nowUtc, cancellationToken)?.Plan;
        if (current == null || current.ClaimId != rows.Plan.ClaimId || current.OperationId != rows.Plan.OperationId ||
            current.Fence != fence || current.LeaseExpiresAtUtc != expiry || expiry <= DateTimeOffset.UtcNow ||
            current.Trial != (rows.Plan.Trial with { Version = current.Trial.Version }) ||
            !current.Resources.SequenceEqual(rows.Plan.Resources)) throw new D365TrialLifecycleContractException();
        return new TenantCleanupClaimResult(TrialLifecycleOutcome.Processing, current);
    }, cancellationToken, requireTrialJobs: true));

    /// <summary>重讀既有清冊，禁止以呼叫端資源、順序或過期欄標授權。外部宮格與名額釋放仍須獨立帳實證明。</summary>
    public Task<TrialLifecycleOutcome> ProcessResourceAsync(TenantCleanupPlan plan, Resource resource,
        CancellationToken cancellationToken) => Task.FromResult(WithPublishedContract(plan?.Trial?.Scope ?? default, sdk =>
    {
        if (plan?.Trial is not { State: TrialLifecycleState.CleanupPending } trial || trial.Scope.TenantId != trial.TrialId ||
            plan.Resources is not { Count: > 0 and <= 4096 } || plan.LeaseExpiresAtUtc.Offset != TimeSpan.Zero)
            throw new D365TrialLifecycleContractException();
        var now = DateTimeOffset.UtcNow;
        if (plan.LeaseExpiresAtUtc <= now) return TrialLifecycleOutcome.Conflict;
        var rows = ReadCleanup(sdk, trial.Scope, now, cancellationToken);
        if (rows == null || rows.Plan.ClaimId != plan.ClaimId || rows.Plan.Generation != plan.Generation ||
            rows.Plan.OperationId != plan.OperationId || rows.Plan.Fence != plan.Fence ||
            rows.Plan.LeaseExpiresAtUtc != plan.LeaseExpiresAtUtc || rows.Plan.Trial != (trial with { Version = rows.Plan.Trial.Version }) ||
            !rows.Plan.Resources.SequenceEqual(plan.Resources) || !rows.Steps.TryGetValue(resource, out var step))
            return TrialLifecycleOutcome.Conflict;
        if (resource.Kind == CleanupResourceKind.ReleaseSlot) throw new D365TrialLifecycleContractException();
        if (step.GetAttributeValue<OptionSetValue>("new_cleanupstatus").Value == 100000002)
            return TrialLifecycleOutcome.AlreadyApplied;
        if (resource.Kind != CleanupResourceKind.CancelJob ||
            rows.Steps.Any(p => p.Key.Kind == CleanupResourceKind.UnlinkMenu &&
                p.Value.GetAttributeValue<OptionSetValue>("new_cleanupstatus").Value != 100000002))
            throw new D365TrialLifecycleContractException();

        // 只取消同案尚未執行的試用到期工作，不能取消對帳、其他帳期、清理本身或已被工作者接手的排程。
        var job = sdk.Retrieve(TrialJob, resource.ResourceId, new ColumnSet("new_tenantid", "new_trialid", "new_generation",
            "new_operationid", "new_jobkind", "new_jobstatus", "new_leaseexpireson", "statecode", "versionnumber"));
        cancellationToken.ThrowIfCancellationRequested();
        if (job.LogicalName != TrialJob || job.Id != resource.ResourceId || job.Id == plan.ClaimId ||
            !MatchesOperation(job, trial.TrialId, plan.Generation.ToString("D19", CultureInfo.InvariantCulture), plan.OperationId) ||
            job.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
            job.GetAttributeValue<OptionSetValue>("new_jobkind")?.Value != 100000005 ||
            job.GetAttributeValue<OptionSetValue>("new_jobstatus")?.Value != 100000000 || job.Contains("new_leaseexpireson"))
            throw new D365TrialLifecycleContractException();

        // 權威接手與本步都更新原清理工作，只有一方可成功。帳戶與名額的版本也須同時成立。
        var requests = CleanupGuards(rows);
        AddGuard(requests, rows.Job, "new_fence");
        AddGuard(requests, job, "new_jobstatus")["new_jobstatus"] = new OptionSetValue(100000003);
        var completed = AddGuard(requests, step, "new_cleanupstatus");
        completed["new_cleanupstatus"] = new OptionSetValue(100000002);
        completed["new_completedon"] = DateTime.UtcNow;
        CommitCleanup(sdk, requests, plan.LeaseExpiresAtUtc, cancellationToken);
        return TrialLifecycleOutcome.Applied;
    }, cancellationToken, requireTrialJobs: true));

    /// <summary>固定順序鎖定原案。帳戶 CAS 與恢復競爭，名額及意圖 CAS 防止跨世代操作，完成取消的原占用不可被替換。</summary>
    private static OrganizationRequestCollection CleanupGuards(CleanupRows rows)
    {
        var requests = new OrganizationRequestCollection();
        AddGuard(requests, rows.Account, TrialGeneration);
        AddGuard(requests, rows.Slot, "new_slotstatus");
        AddGuard(requests, rows.Intent, TrialGeneration);
        AddGuard(requests, rows.Cancellation, "new_claimstatus");
        return requests;
    }

    /// <summary>送出前最後比較主機時間及取消狀態。傳輸不明只可回到資料端按原鍵讀取，不做第二次提交。</summary>
    private static void CommitCleanup(IOrganizationService sdk, OrganizationRequestCollection requests,
        DateTimeOffset expiry, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (expiry <= DateTimeOffset.UtcNow || sdk.Execute(new ExecuteTransactionRequest
            { Requests = requests, ReturnResponses = false }) is not ExecuteTransactionResponse)
            throw new D365TrialLifecycleContractException();
        ct.ThrowIfCancellationRequested();
    }

    /// <summary>未到期時只讀當前帳戶。到期要求已完成的原取消及隔離名額，舊世代、其他教會和初次清理均不得借用殘留進度。</summary>
    private static CleanupRows? ReadCleanup(IOrganizationService sdk, LifecycleScope scope, DateTimeOffset now, CancellationToken ct)
    {
        Guid id = scope.TenantId;
        var account = sdk.Retrieve("account", id, new ColumnSet("new_product", "new_istenant", "new_istesttenant", "statecode",
            TrialGeneration, "new_lifecyclestatus", "new_channelslot", "new_trialenddate", "new_reserveuntil", "versionnumber"));
        ct.ThrowIfCancellationRequested();
        if (account.LogicalName != "account" || account.Id != id || string.IsNullOrWhiteSpace(account.RowVersion) ||
            account.GetAttributeValue<string>("new_product") != Product ||
            account.GetAttributeValue<OptionSetValue>("new_istenant")?.Value != 100000001 ||
            account.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value != 100000001 ||
            account.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
            account.GetAttributeValue<OptionSetValue>("new_lifecyclestatus")?.Value != 100000005 ||
            account.GetAttributeValue<EntityReference>("new_channelslot") is not { LogicalName: "new_channelslot" } link ||
            link.Id == Guid.Empty) throw new D365TrialLifecycleContractException();
        var version = account.GetAttributeValue<string>(TrialGeneration);
        long generation = ReadPositiveVersion(version);
        var due = ReadUtcInstant(account, "new_reserveuntil");
        if (due > now || due > DateTimeOffset.UtcNow) return null;
        var (trial, slot, intent) = ReadTrialBinding(sdk, scope, account, link, generation,
            ReadUtcInstant(account, "new_trialenddate"), ct, SlotStatus.Cleaning);
        trial = trial with { RetainUntilUtc = due, State = TrialLifecycleState.CleanupPending };

        var (claim, job) = ReadCancellationWork(sdk, id, version!, due, restoring: false, ct);
        var operation = Guid.ParseExact(claim.GetAttributeValue<string>("new_operationid"), "D");
        long fence = ReadPositiveVersion(job.GetAttributeValue<string>("new_fence"));
        var expiry = ReadUtcInstant(job, "new_leaseexpireson");
        if (expiry <= due) throw new D365TrialLifecycleContractException();
        var steps = ReadCleanupSteps(sdk, trial, job, operation, expiry, ct);
        var plan = new TenantCleanupPlan(trial, job.Id, Array.AsReadOnly(steps.Keys.OrderBy(r => r.Kind)
            .ThenBy(r => r.ResourceId).ToArray()))
            { OperationId = operation, Fence = fence, Generation = generation, LeaseExpiresAtUtc = expiry };
        return new CleanupRows(plan, account, slot, intent, claim, job, steps);
    }

    /// <summary>依世代完整讀取，刻意不篩選操作鍵與狀態以辨識混雜資料。正式主鍵與動作鍵都需唯一，保留唯一未釋放的名額。</summary>
    private static Dictionary<Resource, Entity> ReadCleanupSteps(IOrganizationService sdk, TrialLifecycleSnapshot trial,
        Entity job, Guid operation, DateTimeOffset expiry, CancellationToken ct)
    {
        string version = trial.Generation.ToString("D19", CultureInfo.InvariantCulture);
        var query = new QueryExpression(CleanupResource)
        {
            TopCount = 4097, ColumnSet = new ColumnSet("new_tenantid", "new_trialid", "new_generation", "new_operationid",
                "new_fence", "new_leaseexpireson", "new_resourcekind", "new_entitylogicalname", "new_resourceid",
                "new_cleanupstatus", "new_completedon", "statecode", "versionnumber")
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, trial.TrialId);
        query.Criteria.AddCondition("new_trialid", ConditionOperator.Equal, trial.TrialId);
        query.Criteria.AddCondition("new_generation", ConditionOperator.Equal, version);
        var rows = sdk.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is not { MoreRecords: false, Entities.Count: > 0 and <= 4096 }) throw new D365TrialLifecycleContractException();
        var ids = new HashSet<Guid>();
        var steps = new Dictionary<Resource, Entity>();
        int releases = 0;
        foreach (var row in rows.Entities)
        {
            if (row.LogicalName != CleanupResource || !MatchesOperation(row, trial.TrialId, version, operation) ||
                !ids.Add(row.Id) || string.IsNullOrWhiteSpace(row.RowVersion) ||
                row.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
                row.GetAttributeValue<string>("new_fence") != job.GetAttributeValue<string>("new_fence") ||
                ReadUtcInstant(row, "new_leaseexpireson") != expiry ||
                !Guid.TryParseExact(row.GetAttributeValue<string>("new_resourceid"), "D", out var id) ||
                id == Guid.Empty || row.GetAttributeValue<string>("new_resourceid") != id.ToString("D") ||
                row.GetAttributeValue<OptionSetValue>("new_resourcekind")?.Value is not (>= 100000000 and <= 100000004) ||
                row.GetAttributeValue<OptionSetValue>("new_cleanupstatus")?.Value is not (>= 100000000 and <= 100000003))
                throw new D365TrialLifecycleContractException();
            var kind = (CleanupResourceKind)(row.GetAttributeValue<OptionSetValue>("new_resourcekind").Value - 100000000);
            string table = kind switch
            {
                CleanupResourceKind.CancelJob => TrialJob,
                CleanupResourceKind.ReleaseSlot => "new_channelslot",
                _ => MenuSet
            };
            var resource = new Resource(trial.Scope, trial.TrialId, trial.ChannelId, trial.SlotId, kind, id)
                { EntityLogicalName = table };
            bool done = row.GetAttributeValue<OptionSetValue>("new_cleanupstatus").Value == 100000002;
            if (row.GetAttributeValue<string>("new_entitylogicalname") != table || !steps.TryAdd(resource, row) ||
                (done ? ReadUtcInstant(row, "new_completedon") > DateTimeOffset.UtcNow : row.Contains("new_completedon")) ||
                (kind == CleanupResourceKind.CancelJob && id == job.Id))
                throw new D365TrialLifecycleContractException();
            if (kind == CleanupResourceKind.ReleaseSlot && (++releases != 1 || id != trial.SlotId || done))
                throw new D365TrialLifecycleContractException();
        }
        if (releases != 1) throw new D365TrialLifecycleContractException();
        return steps;
    }

    /// <summary>恢復與清理共用同一原取消及工作雙鍵。恢復只接受待執行，接手只接受已開始的工作。</summary>
    private static (Entity Claim, Entity Job) ReadCancellationWork(IOrganizationService sdk, Guid id,
        string version, DateTimeOffset due, bool restoring, CancellationToken ct)
    {
        var claimQuery = new QueryExpression(TrialClaim)
        {
            TopCount = 2, ColumnSet = new ColumnSet("new_tenantid", "new_trialid", "new_generation", "new_operationid",
                "new_action", "new_claimstatus", "new_providerstatus", "statecode", "versionnumber")
        };
        if (restoring) claimQuery.ColumnSet.AddColumns(RestoreEvent, "new_fence");
        claimQuery.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, id);
        claimQuery.Criteria.AddCondition("new_trialid", ConditionOperator.Equal, id);
        claimQuery.Criteria.AddCondition("new_generation", ConditionOperator.Equal, version);
        var claims = sdk.RetrieveMultiple(claimQuery);
        ct.ThrowIfCancellationRequested();
        if (claims is not { MoreRecords: false, Entities.Count: 1 } ||
            claims.Entities[0] is not { LogicalName: TrialClaim } claim ||
            !Guid.TryParseExact(claim.GetAttributeValue<string>("new_operationid"), "D", out var operation) ||
            operation == Guid.Empty || !MatchesOperation(claim, id, version, operation) ||
            claim.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
            claim.GetAttributeValue<OptionSetValue>("new_action")?.Value != 100000001 ||
            claim.GetAttributeValue<OptionSetValue>("new_claimstatus")?.Value != 100000002 ||
            claim.GetAttributeValue<string>("new_providerstatus") != "1C351")
            throw new D365TrialLifecycleContractException();

        string key = "trial-retention-cleanup-" + operation.ToString("D");
        var query = new QueryExpression(TrialJob)
        {
            TopCount = 2, ColumnSet = new ColumnSet("new_tenantid", "new_trialid", "new_generation", "new_operationid",
                "new_jobkey", "new_jobkind", "new_jobstatus", "new_dueon", "new_leaseexpireson", "new_fence", "statecode", "versionnumber")
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, id);
        var either = query.Criteria.AddFilter(LogicalOperator.Or);
        either.AddCondition("new_jobkey", ConditionOperator.Equal, key);
        var sameTrial = either.AddFilter(LogicalOperator.And);
        sameTrial.AddCondition("new_trialid", ConditionOperator.Equal, id);
        sameTrial.AddCondition("new_generation", ConditionOperator.Equal, version);
        sameTrial.AddCondition("new_jobkind", ConditionOperator.Equal, 100000007);
        var jobs = sdk.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (jobs is not { MoreRecords: false, Entities.Count: 1 } || jobs.Entities[0] is not { LogicalName: TrialJob } job ||
            !MatchesOperation(job, id, version, operation) || job.GetAttributeValue<string>("new_jobkey") != key ||
            job.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
            job.GetAttributeValue<OptionSetValue>("new_jobkind")?.Value != 100000007 ||
            job.GetAttributeValue<OptionSetValue>("new_jobstatus")?.Value != (restoring ? 100000000 : 100000001) ||
            ReadUtcInstant(job, "new_dueon") != due) throw new D365TrialLifecycleContractException();
        return (claim, job);
    }
}
