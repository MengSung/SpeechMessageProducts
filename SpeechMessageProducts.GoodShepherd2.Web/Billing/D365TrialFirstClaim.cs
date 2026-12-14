/*
 * 檔案整體說明
 * 目的與定位：G4-2 到期請款或同工取消首次領件。只有可信排程或具同教會權限的同工通過部署核對並查無同世代占用才進入本檔。
 * 主要流程：讀取同一教會的試用期限、已配發名額和已綁定的原付款意圖，使用三列版本及兩組唯一鍵，
 * 在一次交易新增占用與原單對帳工作。僅建立者讀回完整相同操作才取得一次送出權，既有占用永遠不能重送。
 * 使用邊界與維護：只借呼叫端一次 SDK 租約。時間固定 UTC 秒，取消、衝突、逾時或回覆遺失直接退出，
 * 由租約擁有者排空釋放。無銀行呼叫、全域狀態或重試。合成測試注入提交後斷線、提前與已被接手的讀回。
 */
using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using SpeechMessageProducts.GoodShepherd.Core.Lifecycle;

namespace SpeechMessageProducts.GoodShepherd2.Web.Billing;

/// <summary>首次維護的唯一許可限本次呼叫，無法從持久占用或已完成的工作重建。</summary>
internal sealed partial class D365TrialLifecycleStore
{
    /// <summary>同值版本更新固定帳戶、名額與原意圖，回讀採用更新後版本。任何交易故障一律留給後續原單對帳。</summary>
    private static TrialClaimResult CreateFirstClaim(IOrganizationService sdk, LifecycleScope scope, Entity account,
        long generation, DateTimeOffset now, OrganizationRequestCollection? actorGuards, CancellationToken ct)
    {
        if (account.GetAttributeValue<OptionSetValue>("new_lifecyclestatus")?.Value != 100000002 ||
            account.GetAttributeValue<EntityReference>("new_channelslot") is not { LogicalName: "new_channelslot" } link ||
            link.Id == Guid.Empty) throw new D365TrialLifecycleContractException();
        var end = ReadUtcInstant(account, "new_trialenddate");
        var started = DateTimeOffset.FromUnixTimeSeconds(now.ToUnixTimeSeconds());
        var action = actorGuards == null ? TrialMaintenanceAction.Capture : TrialMaintenanceAction.Cancel;
        if (action == TrialMaintenanceAction.Capture && started < end) return new TrialClaimResult(TrialLifecycleOutcome.NotDue);
        var (trial, slot, intent) = ReadTrialBinding(sdk, scope, account, link, generation, end, ct);
        var claim = new TrialMaintenanceClaim(trial, Guid.NewGuid(), action)
        {
            Generation = generation, OperationId = Guid.NewGuid(), Fence = 1, LeaseExpiresAtUtc = started.AddMinutes(5)
        };
        var operation = claim.OperationId.ToString("D");
        var requests = actorGuards ?? new OrganizationRequestCollection();
        AddGuard(requests, account, TrialGeneration);
        AddGuard(requests, slot, "new_slotstatus");
        AddGuard(requests, intent, TrialGeneration);
        requests.Add(new CreateRequest { Target = new Entity(TrialClaim, claim.ClaimId)
        {
            ["new_name"] = operation, ["new_tenantid"] = account.ToEntityReference(),
            ["new_trialid"] = account.ToEntityReference(), ["new_operationid"] = operation,
            ["new_generation"] = generation.ToString("D19", CultureInfo.InvariantCulture),
            ["new_action"] = new OptionSetValue(action == TrialMaintenanceAction.Capture ? 100000000 : 100000001), ["new_claimstatus"] = new OptionSetValue(Claimed),
            ["new_fence"] = claim.Fence.ToString("D19", CultureInfo.InvariantCulture),
            ["new_claimedon"] = started.UtcDateTime, ["new_leaseexpireson"] = claim.LeaseExpiresAtUtc.UtcDateTime
        } });
        var job = CreateTrialJob(claim, ReconcileKind, claim.LeaseExpiresAtUtc.UtcDateTime);
        requests.Add(job);
        ct.ThrowIfCancellationRequested();
        if (sdk.Execute(new ExecuteTransactionRequest { Requests = requests, ReturnResponses = false })
            is not ExecuteTransactionResponse) throw new D365TrialLifecycleContractException();
        ct.ThrowIfCancellationRequested();
        var saved = ReadOriginalClaim(sdk, scope, scope.TenantId, ct);
        if (saved == null || saved.Value != (claim with { Trial = trial with { Version = saved.Value.Trial.Version } }) ||
            saved.Claim.GetAttributeValue<OptionSetValue>("new_claimstatus")?.Value != Claimed ||
            ReadUtcInstant(saved.Claim, "new_claimedon") != started)
            throw new D365TrialLifecycleContractException();
        var readback = ReadReconcileJob(sdk, saved.Value, ct);
        if (readback.Id != job.Target.Id || readback.GetAttributeValue<OptionSetValue>("new_jobstatus")?.Value != 100000000 ||
            ReadUtcInstant(readback, "new_dueon") != claim.LeaseExpiresAtUtc)
            throw new D365TrialLifecycleContractException();
        return new TrialClaimResult(TrialLifecycleOutcome.Processing, saved.Value, MaySubmit: true);
    }
}
