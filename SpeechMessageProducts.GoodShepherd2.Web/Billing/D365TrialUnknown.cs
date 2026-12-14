/*
 * 檔案整體說明
 * 目的與定位：G4-2 原試用維護的未知結果處理。不得把查詢逾時或銀行缺幣別變成拒絕、轉正或重新請款。
 * 主要流程：重讀同世代的原占用、名額、原意圖及對帳工作，五列逐一以版本防止被接手者覆寫。
 * 同筆交易保留已去敏的短代碼、延後原工作與建立唯一異常。重播不重置已處理通知，沒有可靠代碼不清空舊值。
 * 使用邊界與維護：只借外層單次 SDK 租約，原始文字及未核對資料不落檔，不跨租戶快取。取消或交易錯誤
 * 交外層排空釋放，不重送。合成 SDK 以逾時、異商戶與舊欄標驗證交易邊界，不代表實機讀回。
 */
using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd.Core.Lifecycle;

namespace SpeechMessageProducts.GoodShepherd2.Web.Billing;

/// <summary>未知狀態只能保留原訂單的對帳責任，不進行銀行 I/O 或直接觸發通知。</summary>
internal sealed partial class D365TrialLifecycleStore
{
    /// <summary>拒絕接收其他商戶或操作的回應。使用讀取後的原列版本，任一衝突都由交易整體回滾。</summary>
    private static TrialLifecycleOutcome RecordUnknown(IOrganizationService sdk, TrialMaintenanceClaim claim,
        TrialBankEvidence? evidence, CancellationToken ct)
    {
        var rows = ReadOriginalClaim(sdk, claim.Trial.Scope, claim.Trial.TrialId, ct);
        if (rows == null || rows.Value != claim || evidence != null &&
            (!evidence.Authenticated || evidence.OrderNumber != claim.Trial.OriginalOrderNumber ||
             evidence.Action != claim.Action || evidence.PaymentProfileId != claim.Trial.PaymentProfileId))
            throw new D365TrialLifecycleContractException();
        var job = ReadReconcileJob(sdk, claim, ct);
        // 對帳呼叫不持有其他工作者的租約，不能把處理中的工作退回待執行。
        if (job.GetAttributeValue<OptionSetValue>("new_jobstatus")?.Value != 100000000)
            throw new D365TrialLifecycleContractException();
        var requests = new OrganizationRequestCollection();
        // 同值更新只提交必要欄位，避免把其他欄的讀取副本整列覆蓋。無版本不得降級寫入。
        AddGuard(requests, rows.Account, TrialGeneration);
        AddGuard(requests, rows.Slot, "new_slotstatus");
        AddGuard(requests, rows.Intent, TrialGeneration);
        var patch = AddGuard(requests, rows.Claim, "new_claimstatus");
        patch["new_claimstatus"] = new OptionSetValue(100000001);
        if (SafeCode(evidence?.ProviderStatus)) patch["new_providerstatus"] = evidence!.ProviderStatus;
        if (SafeCode(evidence?.ProviderCode)) patch["new_providercode"] = evidence!.ProviderCode;

        var now = DateTime.UtcNow;
        var next = AddGuard(requests, job, "new_jobstatus");
        next["new_jobstatus"] = new OptionSetValue(100000000);
        next["new_leaseexpireson"] = null;
        var existingDue = ReadUtcInstant(job, "new_dueon").UtcDateTime;
        next["new_dueon"] = existingDue > now.AddMinutes(5) ? existingDue : now.AddMinutes(5);
        StageUnknownIncident(sdk, requests, claim, now, ct);
        ct.ThrowIfCancellationRequested();
        if (sdk.Execute(new ExecuteTransactionRequest { Requests = requests, ReturnResponses = false })
            is not ExecuteTransactionResponse) throw new D365TrialLifecycleContractException();
        ct.ThrowIfCancellationRequested();
        return TrialLifecycleOutcome.Unknown;
    }

    /// <summary>只接受永豐的短英數狀態及代碼，不以任意供應商訊息或卡號作為診斷。</summary>
    private static bool SafeCode(string? code) => code is { Length: >= 1 and <= 16 } &&
        code.All(char.IsAsciiLetterOrDigit) && code.Any(char.IsAsciiLetter);

    /// <summary>只以 SDK 原始版本建立部分更新。傳回同一 patch 供呼叫端補入核准的變更。</summary>
    private static Entity AddGuard(OrganizationRequestCollection requests, Entity row, string field)
    {
        if (row.Id == Guid.Empty || string.IsNullOrWhiteSpace(row.RowVersion) || !row.Contains(field))
            throw new D365TrialLifecycleContractException();
        var patch = new Entity(row.LogicalName, row.Id) { RowVersion = row.RowVersion, [field] = row[field] };
        requests.Add(new UpdateRequest { Target = patch, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches });
        return patch;
    }

    /// <summary>一個占用只建立一次待通知異常。既有列必須與原操作同源，並由唯一鍵裁決並行新增。</summary>
    private static void StageUnknownIncident(IOrganizationService sdk, OrganizationRequestCollection requests,
        TrialMaintenanceClaim claim, DateTime now, CancellationToken ct)
    {
        var tenant = claim.Trial.Scope.TenantId;
        var generation = claim.Generation.ToString("D19", CultureInfo.InvariantCulture);
        int kind = claim.Action == TrialMaintenanceAction.Capture ? 100000000 : 100000001;
        string key = FormattableString.Invariant($"{kind}-{generation}-{claim.OperationId:D}-{claim.ClaimId:D}");
        var query = new QueryExpression(LifecycleIncident)
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_tenantid", "new_trialid", "new_generation", "new_operationid",
                "new_incidentkind", "new_incidentkey", "new_resourcekey", "new_notificationintent", "statecode")
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, tenant);
        query.Criteria.AddCondition("new_incidentkey", ConditionOperator.Equal, key);
        ct.ThrowIfCancellationRequested();
        var result = sdk.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (result is { MoreRecords: false, Entities.Count: 0 })
        {
            var operation = claim.OperationId.ToString("D");
            requests.Add(new CreateRequest { Target = new Entity(LifecycleIncident, Guid.NewGuid())
            {
                ["new_name"] = operation, ["new_tenantid"] = new EntityReference("account", tenant),
                ["new_trialid"] = new EntityReference("account", tenant), ["new_generation"] = generation,
                ["new_operationid"] = operation, ["new_incidentkey"] = key, ["new_incidentkind"] = new OptionSetValue(kind),
                ["new_resourcekey"] = claim.ClaimId.ToString("D"), ["new_incidentstatus"] = "原單維護結果未知",
                ["new_notificationintent"] = new OptionSetValue(100000001), ["new_createdonutc"] = now
            } });
            return;
        }
        if (result is not { MoreRecords: false, Entities.Count: 1 } ||
            result.Entities[0] is not { LogicalName: LifecycleIncident } row ||
            !MatchesOperation(row, tenant, generation, claim.OperationId) ||
            row.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
            row.GetAttributeValue<string>("new_incidentkey") != key ||
            row.GetAttributeValue<OptionSetValue>("new_incidentkind")?.Value != kind ||
            row.GetAttributeValue<string>("new_resourcekey") != claim.ClaimId.ToString("D") ||
            row.GetAttributeValue<OptionSetValue>("new_notificationintent")?.Value is not (100000001 or 100000002))
            throw new D365TrialLifecycleContractException();
    }
}
