/*
檔案整體說明
目的與定位：F4好牧人2.0排程的scoped執行前權威驗證器，只放行固定產品、部署組織與當次仍可執行的租戶，不保存角色、token或登入身分。
主要功能與流程：先拒絕不符的JobScope，再以同一短期CRM租約WhoAmI核對組織。租戶工作只讀一個account的new_istenant、statecode、new_istesttenant及new_lifecyclestatus，並讀已發布choice metadata映射舊七值或phase 12九值的繁中狀態。一般工作只允許計畫中的五種狀態；固定測試清理工作只可按原試用GUID／JobKey／本文處理「保留中」；唯一的billing-timeline-execution 工作可在測試租戶處理「欠費」／「暫停」，但仍須原工作GUID與lease owner本文相符並在D365讀回有效RowVersion claim。已結束及不明狀態仍拒絕。null租戶只允許已驗同組織的明確組織級工作。
使用邊界與維護：租戶旗標依平台00-core清單，只接受OptionSetValue的「是」100000001，不把bool、裸整數或未知選項當權威資料。每次工作向CRM已發布metadata確認選項數和值標籤的精確集合；缺少1028繁中label、重複值、未知label或欄位未部署屬系統故障，拋固定安全例外交核心重試與共用告警。保留期清理例外同時要求固定handler名稱、本文中的原試用GUID等於JobKey業務鍵，以及該帳戶為測試租戶；後續清理服務仍須以權威CAS確認原試用世代與期限。所有query、列、metadata及集合只在單次呼叫存活，沒有授權或schema cache。資料庫ID是account唯一身分，重複列拒絕而非去重。SDK同步操作與取消由CrmLease完整排空、fault及歸還；真正故障保留給核心或主機共用診斷，預期拒絕只記不含識別值的資訊。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using System.Text.Json;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Billing;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Scheduling;

/// <summary>單次工作scope的無狀態重驗器；任何成功結果只供當次handler使用，不形成權限快照cache。</summary>
/// <param name="manager">既有Host擁有的固定產品manager，只借用短期lease。</param>
/// <param name="options">啟動部署快照；組織GUID仍須每次以WhoAmI驗證。</param>
/// <param name="logger">共用Host記錄器，只接收固定拒絕原因，不傳租戶或組織識別。</param>
internal sealed class GoodShepherd2ScheduledJobScopeValidator(
    IDataverseConnectionManager manager, SchedulingOptions options,
    ILogger<GoodShepherd2ScheduledJobScopeValidator> logger) : IScheduledJobExecutionScopeValidator
{
    /// <summary>無使用者資料的固定訊息委派；避免逐次建立logger格式剖析狀態或記錄權威列。</summary>
    private static readonly Action<ILogger, string, Exception?> LogSkipped = LoggerMessage.Define<string>(
        LogLevel.Information, new EventId(4001, "SchedulingScopeRejected"), "Scheduled job skipped: {Reason}.");

    /// <summary>逐次驗產品、WhoAmI及租戶；同步SDK不拆為逃離租約的背景工作，失敗不轉成false。</summary>
    /// <param name="scope">持久化工作中的未重新授權純值，不可直接信任。</param>
    /// <param name="ct">執行worker原取消訊號；借入SDK返回且租約釋放後才傳遞。</param>
    /// <returns>所有查詢與歸還成功且當次狀態允許時為true，其餘預期拒絕為false。</returns>
    public Task<bool> CanExecuteAsync(JobScope scope, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ct.ThrowIfCancellationRequested();
        if (!string.Equals(options.Product, GoodShepherd2Product.Name, StringComparison.Ordinal) ||
            !string.Equals(scope.Product, GoodShepherd2Product.Name, StringComparison.Ordinal) ||
            options.OrganizationId == Guid.Empty || scope.OrganizationId != options.OrganizationId ||
            scope.TenantId == Guid.Empty)
            return Task.FromResult(Reject("DeploymentScopeMismatch"));
        var result = GoodShepherd2SchedulingCrmLease.Execute(manager, options.OrganizationId,
            service => scope.TenantId is not { } tenantId || CheckTenant(service, tenantId, null, null, false, ct), ct);
        return Task.FromResult(result);
    }

    /// <summary>只為一個具名保留期清理工作提供原始工作識別，其餘情境沿用一般scope守門。</summary>
    /// <param name="key">F4持久化的工作鍵，不接受呼叫端自選名稱或業務鍵。</param>
    /// <param name="scope">F4持久化的固定產品、組織與租戶範圍。</param>
    /// <param name="payloadJson">排程器已驗長度與深度的JSON本文，必須是原試用GUID純字串。</param>
    /// <param name="ct">F4當次取消訊號；同步SDK操作必須完成後才能釋放租約。</param>
    /// <returns>固定作用域與當前權威生命週期符合政策時才允許handler執行。</returns>
    public Task<bool> CanExecuteAsync(JobKey key, JobScope scope, string payloadJson, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(scope);
        ct.ThrowIfCancellationRequested();
        if (!string.Equals(options.Product, GoodShepherd2Product.Name, StringComparison.Ordinal) ||
            !string.Equals(key.Product, GoodShepherd2Product.Name, StringComparison.Ordinal) ||
            !string.Equals(scope.Product, GoodShepherd2Product.Name, StringComparison.Ordinal) ||
            options.OrganizationId == Guid.Empty || scope.OrganizationId != options.OrganizationId ||
            scope.TenantId is not { } tenantId || tenantId == Guid.Empty)
            return Task.FromResult(Reject("DeploymentScopeMismatch"));

        var billingTimelineRecovery = IsBillingTimelineExecution(key, payloadJson);
        var retentionTrialId = ReadRetentionTrialId(key, payloadJson);
        var result = GoodShepherd2SchedulingCrmLease.Execute(manager, options.OrganizationId,
            service => CheckTenant(service, tenantId, key, retentionTrialId, billingTimelineRecovery, ct), ct);
        return Task.FromResult(result);
    }

    /// <summary>只查指定權威ID，完整檢查回應型別與列身分，不以default補缺欄或以名字合併。</summary>
    private bool CheckTenant(IOrganizationService service, Guid tenantId, JobKey? key, Guid? retentionTrialId,
        bool billingTimelineRecovery, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var query = new QueryExpression("account")
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("accountid", "new_istenant", "new_istesttenant", "statecode", "new_lifecyclestatus")
        };
        query.Criteria.AddCondition("accountid", ConditionOperator.Equal, tenantId);
        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is null || rows.MoreRecords || rows.Entities.Count > 1)
            throw new InvalidOperationException("Scheduling tenant identity projection is invalid.");
        if (rows.Entities.Count == 0) return Reject("TenantMissing");
        var row = rows.Entities[0];
        if (!string.Equals(row.LogicalName, "account", StringComparison.Ordinal) || row.Id != tenantId ||
            !row.Attributes.TryGetValue("new_istenant", out var tenant) ||
            tenant is not OptionSetValue { Value: 100000001 } ||
            !row.Attributes.TryGetValue("statecode", out var state) || state is not OptionSetValue { Value: 0 } ||
            !row.Attributes.TryGetValue("new_lifecyclestatus", out var status) || status is not OptionSetValue lifecycle)
            return Reject("TenantDisabledOrIncomplete");
        var isTestTenant = row.Attributes.TryGetValue("new_istesttenant", out var testTenant) &&
            testTenant is OptionSetValue { Value: 100000001 };
        return CheckLifecycle(service, lifecycle.Value, key, retentionTrialId, isTestTenant,
            billingTimelineRecovery, ct);
    }

    /// <summary>只以已發布schema讀取舊七值或phase 12精確九值的標籤與值；欠費／暫停僅對已驗原 F4 durable 帳務 claim 開放。</summary>
    private bool CheckLifecycle(IOrganizationService service, int lifecycle, JobKey? key, Guid? retentionTrialId,
        bool isTestTenant, bool billingTimelineRecovery, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var response = service.Execute(new RetrieveAttributeRequest
        {
            EntityLogicalName = "account", LogicalName = "new_lifecyclestatus", RetrieveAsIfPublished = false
        });
        ct.ThrowIfCancellationRequested();
        if (response is not RetrieveAttributeResponse { AttributeMetadata: PicklistAttributeMetadata metadata } ||
            !string.Equals(metadata.LogicalName, "new_lifecyclestatus", StringComparison.Ordinal) ||
            metadata.OptionSet?.Options is not { Count: 7 or 9 } choices)
            throw new InvalidOperationException("Scheduling published lifecycle metadata is unavailable.");

        // 舊版保持七個狀態；phase 12 只允許在舊七值上增加欠費與暫停兩個標籤。未知或任意第八值不會被接受。
        var values = new HashSet<int>();
        var labels = new HashSet<string>(StringComparer.Ordinal);
        string? current = null;
        foreach (var choice in choices)
        {
            var localized = choice.Label?.LocalizedLabels.Where(value => value.LanguageCode == 1028).Take(2).ToArray();
            var knownLabel = localized is { Length: 1 } &&
                (localized[0].Label is "申請中" or "待啟用" or "試用中" or "進行中" or "待配發名額" or "保留中" or "已結束" ||
                 choices.Count == 9 && localized[0].Label is ("欠費" or "暫停"));
            if (choice.Value is not { } value || localized is not { Length: 1 } ||
                !knownLabel ||
                !values.Add(value) || !labels.Add(localized[0].Label))
                throw new InvalidOperationException("Scheduling published lifecycle metadata is ambiguous.");
            if (value == lifecycle) current = localized[0].Label;
        }
        if (current is "申請中" or "待啟用" or "試用中" or "進行中" or "待配發名額") return true;
        if (billingTimelineRecovery && isTestTenant && current is ("欠費" or "暫停")) return true;
        if (current == "保留中" && IsRetentionCleanup(key, retentionTrialId, isTestTenant)) return true;
        return Reject("TenantRetainedEndedOrLifecycleUnknown");
    }

    /// <summary>只解析固定的JSON字串本文；空值、額外空白或非標準GUID均不產生清理例外。</summary>
    private static Guid? ReadRetentionTrialId(JobKey key, string? payloadJson)
    {
        if (!string.Equals(key.Name, "trial-retention-cleanup", StringComparison.Ordinal) ||
            payloadJson is not { Length: 38 } || payloadJson[0] != '"' || payloadJson[^1] != '"' ||
            !Guid.TryParseExact(payloadJson.AsSpan(1, 36), "D", out var trialId) || trialId == Guid.Empty ||
            !string.Equals(key.BusinessKey, trialId.ToString("N"), StringComparison.Ordinal))
            return null;
        return trialId;
    }

    /// <summary>只允許原耐久 F4 工作鍵及其原 GUID／lease owner本文進入帳務專屬欠費恢復範圍。</summary>
    private static bool IsBillingTimelineExecution(JobKey key, string? payloadJson)
    {
        if (!string.Equals(key.Name, BillingTimelineJobHosting.ExecutionHandlerName, StringComparison.Ordinal) ||
            !Guid.TryParseExact(key.BusinessKey, "N", out var jobId) || jobId == Guid.Empty ||
            payloadJson is not { Length: > 0 and <= 128 })
            return false;
        try
        {
            var payload = JsonSerializer.Deserialize<BillingTimelineJobPayload>(payloadJson);
            return payload.JobId == jobId && payload.LeaseOwner != Guid.Empty &&
                string.Equals(payloadJson, JsonSerializer.Serialize(payload), StringComparison.Ordinal);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>保留狀態只有核定測試租戶的原試用清理工作可通過；handler稍後仍須驗證權威世代、期限與資源清冊。</summary>
    private static bool IsRetentionCleanup(JobKey? key, Guid? trialId, bool isTestTenant) =>
        isTestTenant && trialId is { } expectedTrialId && expectedTrialId != Guid.Empty &&
        key is { Product: GoodShepherd2Product.Name, Name: "trial-retention-cleanup" } &&
        string.Equals(key.BusinessKey, expectedTrialId.ToString("N"), StringComparison.Ordinal);

    /// <summary>預期拒絕只記固定理由，不記產品輸入、資料列、GUID、角色或任何秘密。</summary>
    private bool Reject(string reason)
    {
        LogSkipped(logger, reason, null);
        return false;
    }
}
