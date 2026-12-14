/*
 * 檔案整體說明
 * 目的與定位：G4-2 處理已驗證的永豐試用原單維護終態，不能建立另一張訂單或再次呼叫銀行。
 * 主要流程：比對同命令、商戶、原單、金額及狀態，成功另需明示幣別。以原版本鎖定五列並結束對帳，
 * 轉正同時建立換版與定期扣款意圖；取消保留名額三十天並建立到期清理。拒絕只依原命令更新必要狀態。
 * 使用邊界與維護：只在外層已驗測試組織的單次租約中處理，不持有跨教會狀態。取消、逾時或競爭均不重送，
 * 租約由外層釋放，下一次僅核對原結果。離線合成測試核對交易內容、拒絕矛盾證據與晚到結果，不代表銀行實測。
 */
using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using SpeechMessageProducts.GoodShepherd.Core.Lifecycle;

namespace SpeechMessageProducts.GoodShepherd2.Web.Billing;

/// <summary>所有副作用限同一筆 D365 交易，工作執行權必須在後續另行取得。</summary>
internal sealed partial class D365TrialLifecycleStore
{
    /// <summary>付款結果不得由呼叫端指定。資料端獨立重驗與原單的關聯，拒絕與成功不可互為替代。</summary>
    private static TrialLifecycleOutcome RecordTerminal(IOrganizationService sdk, TrialRows rows, TrialLifecycleOutcome outcome,
        TrialBankEvidence? evidence, DateTimeOffset? retain, CancellationToken ct)
    {
        var claim = rows.Value;
        bool cancel = claim.Action == TrialMaintenanceAction.Cancel;
        bool rejected = outcome == TrialLifecycleOutcome.Rejected;
        var now = DateTimeOffset.UtcNow;
        if (evidence is not { Authenticated: true } || evidence.PaymentProfileId != claim.Trial.PaymentProfileId ||
            evidence.Action != claim.Action || evidence.OrderNumber != claim.Trial.OriginalOrderNumber ||
            evidence.Amount != claim.Trial.Amount || evidence.Currency is not (null or "TWD") ||
            outcome is not (TrialLifecycleOutcome.Applied or TrialLifecycleOutcome.Rejected) ||
            (rejected && evidence is not { State: TrialBankState.ExplicitlyRejected, KnownRejection: true,
                ProviderStatus: "F", ProviderCode: "E0602" or "E0300" }) ||
            (!rejected && (evidence.KnownRejection || evidence.Currency != claim.Trial.Currency ||
                evidence.State != (cancel ? TrialBankState.Cancelled : TrialBankState.Captured) ||
                evidence.ProviderStatus != (cancel ? "1C351" : "1C400"))) ||
            retain.HasValue != (cancel && !rejected) ||
            (retain is { } deadline && (deadline.Offset != TimeSpan.Zero || deadline > now.AddDays(30) ||
                deadline < now.AddDays(30).AddMinutes(-1))))
            throw new D365TrialLifecycleContractException();

        var job = ReadReconcileJob(sdk, claim, ct);
        if (job.GetAttributeValue<OptionSetValue>("new_jobstatus")?.Value != 100000000)
            throw new D365TrialLifecycleContractException();
        var requests = new OrganizationRequestCollection();
        var account = AddGuard(requests, rows.Account, TrialGeneration);
        AddGuard(requests, rows.Slot, "new_slotstatus");
        AddGuard(requests, rows.Intent, TrialGeneration);
        var result = AddGuard(requests, rows.Claim, "new_claimstatus");
        result["new_claimstatus"] = new OptionSetValue(rejected ? 100000003 : 100000002);
        result["new_providerstatus"] = evidence.ProviderStatus;
        result["new_providercode"] = rejected ? evidence.ProviderCode : null;
        var completed = AddGuard(requests, job, "new_jobstatus");
        completed["new_jobstatus"] = new OptionSetValue(100000002);
        completed["new_leaseexpireson"] = null;
        if (rejected)
        {
            // 取消被拒絕時原帳戶維持試用；原占用的唯一鍵保留，禁止另一個命令再送出。
            if (!cancel) account["new_lifecyclestatus"] = new OptionSetValue(100000007);
        }
        else if (retain is { } until)
        {
            account["new_lifecyclestatus"] = new OptionSetValue(100000005);
            account["new_reserveuntil"] = until.UtcDateTime;
            requests.Add(CreateTrialJob(claim, 100000007, until.UtcDateTime));
        }
        else
        {
            account["new_lifecyclestatus"] = new OptionSetValue(100000003);
            requests.Add(CreateTrialJob(claim, 100000008, now.UtcDateTime));
            requests.Add(CreateTrialJob(claim, 100000009, now.UtcDateTime));
        }
        ct.ThrowIfCancellationRequested();
        if (sdk.Execute(new ExecuteTransactionRequest { Requests = requests, ReturnResponses = false })
            is not ExecuteTransactionResponse) throw new D365TrialLifecycleContractException();
        ct.ThrowIfCancellationRequested();
        return outcome;
    }

    /// <summary>用固定種類與原操作建立待處理意圖，兩個唯一鍵同時限制同世代與原操作，不重設既有工作。</summary>
    private static CreateRequest CreateTrialJob(TrialMaintenanceClaim claim, int kind, DateTime due)
    {
        string name = kind switch
        {
            ReconcileKind => "trial-payment-reconcile",
            100000007 => "trial-retention-cleanup",
            100000008 => "trial-menu-swap",
            100000009 => "trial-regular-start",
            _ => throw new D365TrialLifecycleContractException()
        };
        string key = name + "-" + claim.OperationId.ToString("D");
        return new CreateRequest { Target = new Entity(TrialJob, Guid.NewGuid())
        {
            ["new_name"] = key, ["new_jobkey"] = key, ["new_jobkind"] = new OptionSetValue(kind),
            ["new_tenantid"] = new EntityReference("account", claim.Trial.Scope.TenantId),
            ["new_trialid"] = new EntityReference("account", claim.Trial.TrialId),
            ["new_generation"] = claim.Generation.ToString("D19", CultureInfo.InvariantCulture),
            ["new_operationid"] = claim.OperationId.ToString("D"), ["new_dueon"] = due,
            ["new_fence"] = claim.Fence.ToString("D19", CultureInfo.InvariantCulture),
            ["new_jobstatus"] = new OptionSetValue(100000000)
        } };
    }
}
