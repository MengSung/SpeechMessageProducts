/*
 * 檔案整體說明
 * 目的與定位：G4-2 原單維護排程只讀邊界。既有 D1 至 D12 的五種帳務工作不充當試用工作。
 * 主要流程：先確認 CR-A-021 完整選項、兩個稽核欄及時間語意，再查當前教會操作與世代兩鍵聯集，
 * 必須只命中同一有效對帳工作，才可交還原占用。失敗、終結或過期工作都不會得到新的付款送出權。
 * 使用邊界與維護：只使用外層已驗組織的當次 SDK 租約；查詢至多兩列，在 I/O 邊界處理取消，隨外層釋放。
 * 不持有跨請求資料、不派送工作、不查銀行。離線測試注入不同世代、欄標、遺失租約及命令衝突。
 */
using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd.Core.Lifecycle;

namespace SpeechMessageProducts.GoodShepherd2.Web.Billing;

/// <summary>排程識別只能由同一試用的權威原操作推導，不依客戶端工作本文重建。</summary>
internal sealed partial class D365TrialLifecycleStore
{
    private const int ReconcileKind = 100000006;

    /// <summary>未完整發布或額外混入其他選項都拒絕。舊列可無租約，處理中則由逐列檢查要求期限。</summary>
    private static bool HasTrialJobs(EntityMetadata job) =>
        HasRequiredChoice(job, "new_jobkind", Enumerable.Range(100000000, 10).ToArray()) &&
        HasUniqueAttributes(job, ["new_jobkind", "new_fence", "new_leaseexpireson"]) &&
        job.Attributes.Single(field => field.LogicalName == "new_fence") is StringAttributeMetadata
            { MaxLength: 19, IsAuditEnabled.Value: true, RequiredLevel.Value: AttributeRequiredLevel.None } &&
        job.Attributes.Single(field => field.LogicalName == "new_leaseexpireson") is DateTimeAttributeMetadata
            { Format: DateTimeFormat.DateAndTime, IsAuditEnabled.Value: true, RequiredLevel.Value: AttributeRequiredLevel.None } expiry &&
        expiry.DateTimeBehavior?.Value == DateTimeBehavior.UserLocal;

    /// <summary>工作鍵與世代鍵必須同指一列，未命中不得補建或送出。處理中工作即使逾期也只能原單對帳。</summary>
    private static Entity ReadReconcileJob(IOrganizationService sdk, TrialMaintenanceClaim claim, CancellationToken ct)
    {
        Guid tenant = claim.Trial.Scope.TenantId;
        string version = claim.Generation.ToString("D19", CultureInfo.InvariantCulture);
        string key = "trial-payment-reconcile-" + claim.OperationId.ToString("D");
        var query = new QueryExpression(TrialJob)
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_trialid", "new_tenantid", "new_generation", "new_operationid",
                "new_jobkey", "new_jobkind", "new_fence", "new_jobstatus", "new_dueon", "new_leaseexpireson",
                "statecode", "versionnumber")
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, tenant);
        var either = query.Criteria.AddFilter(LogicalOperator.Or);
        either.AddCondition("new_jobkey", ConditionOperator.Equal, key);
        var scope = either.AddFilter(LogicalOperator.And);
        scope.AddCondition("new_trialid", ConditionOperator.Equal, tenant);
        scope.AddCondition("new_generation", ConditionOperator.Equal, version);
        scope.AddCondition("new_jobkind", ConditionOperator.Equal, ReconcileKind);
        ct.ThrowIfCancellationRequested();
        var rows = sdk.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is not { MoreRecords: false, Entities.Count: 1 } ||
            rows.Entities[0] is not { LogicalName: TrialJob } job || string.IsNullOrWhiteSpace(job.RowVersion) ||
            !MatchesOperation(job, tenant, version, claim.OperationId) ||
            job.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
            job.GetAttributeValue<string>("new_jobkey") != key ||
            job.GetAttributeValue<OptionSetValue>("new_jobkind")?.Value != ReconcileKind ||
            ReadPositiveVersion(job.GetAttributeValue<string>("new_fence")) != claim.Fence ||
            job.GetAttributeValue<OptionSetValue>("new_jobstatus")?.Value is not (100000000 or 100000001))
            throw new D365TrialLifecycleContractException();
        var due = ReadUtcInstant(job, "new_dueon");
        if (due < claim.LeaseExpiresAtUtc ||
            (job.GetAttributeValue<OptionSetValue>("new_jobstatus").Value == 100000001 &&
                ReadUtcInstant(job, "new_leaseexpireson") <= due))
            throw new D365TrialLifecycleContractException();
        return job;
    }
}
