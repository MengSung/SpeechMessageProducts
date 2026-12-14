/*
 * 檔案整體說明
 * 目的與定位：G4-2 清理與換版的異常持久化。只接受 Core 產生的計畫與有限種類的異常，經原資料端的固定
 * goodshepherd20 組織、Published 與租約守門後核對測試教會、世代、原操作與資源歸屬。
 * 主要流程：每個操作與原工作主鍵只建一張異常列，通知只是待處理意圖，不授予清理、換版、發訊或付款權。
 * 故障即便與接手同時發生也只會留下原操作的診斷，不更新工作列。每次查詢最多兩筆以識別歧義，
 * 使用邊界與維護：取消或傳輸不明時交回呼叫端，後續依唯一鍵讀回，不在故障連線上重送。外層擁有並釋放 SDK 租約，
 * 無跨呼叫快取或背景處理。離線測試覆蓋失權、跨教會、回覆遺失與通知已完成的重播。
 */
using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd.Core.Lifecycle;

namespace SpeechMessageProducts.GoodShepherd2.Web.Billing;

/// <summary>以原始工作列識別持久化故障，不將例外文字、外部要求或使用者資料帶入通知。</summary>
internal sealed partial class D365TrialLifecycleStore
{
    /// <summary>從互斥的兩種權威計畫取得工作範圍，所有資料列都只在本次已驗證的連線內使用。</summary>
    private Task RecordIncident(TenantCleanupPlan? cleanup, TrialMenuSwapPlan? swap, LifecycleAnomaly anomaly,
        CancellationToken token)
    {
        var scope = swap?.Scope ?? cleanup?.Trial?.Scope ?? default;
        WithPublishedContract(scope, sdk =>
        {
            var tenant = scope.TenantId;
            var operation = swap?.OperationId ?? cleanup!.OperationId;
            var generation = swap?.Generation ?? cleanup!.Generation;
            var fence = swap?.Fence ?? cleanup!.Fence;
            var expiry = swap?.LeaseExpiresAtUtc ?? cleanup!.LeaseExpiresAtUtc;
            if (anomaly is not { ResourceId: Guid resource } || resource == Guid.Empty ||
                anomaly.Scope != scope || anomaly.TrialId != tenant || (swap?.TrialId ?? cleanup!.Trial.TrialId) != tenant ||
                generation <= 0 || fence <= 0 || operation == Guid.Empty || expiry == default || expiry.Offset != TimeSpan.Zero)
                throw new D365TrialLifecycleContractException();

            string version = generation.ToString("D19", CultureInfo.InvariantCulture);
            var query = new QueryExpression(swap == null ? CleanupResource : MenuSwap)
            {
                TopCount = 2,
                ColumnSet = new ColumnSet("new_tenantid", "new_trialid", "new_generation", "new_operationid",
                    "new_fence", "new_leaseexpireson", "statecode")
            };
            query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, tenant);
            query.Criteria.AddCondition("new_trialid", ConditionOperator.Equal, tenant);
            query.Criteria.AddCondition("new_generation", ConditionOperator.Equal, version);
            query.Criteria.AddCondition("new_operationid", ConditionOperator.Equal, operation.ToString("D"));
            if (swap != null)
            {
                if (anomaly.Kind != LifecycleAnomalyKind.MenuSwapFailed || resource != swap.TrialMenuSetId ||
                    swap.SwapId == Guid.Empty || swap.ChannelId == Guid.Empty || swap.ActiveMenuSetId == Guid.Empty ||
                    swap.ActiveMenuSetId == resource)
                    throw new D365TrialLifecycleContractException();
                query.Criteria.AddCondition(MenuSwap + "id", ConditionOperator.Equal, swap.SwapId);
                query.ColumnSet.AddColumns("new_originalchannelid", "new_originalmenusetid", "new_targetmenusetid");
            }
            else
            {
                // 同一宮格可能先解除再刪除，不能只以 GUID 任選一個動作。
                if (cleanup!.ClaimId == Guid.Empty || cleanup.Trial.Generation != generation ||
                    cleanup.Trial.State != TrialLifecycleState.CleanupPending ||
                    anomaly.Kind != LifecycleAnomalyKind.CleanupFailed ||
                    cleanup.Resources is not { Count: > 0 and <= 4096 })
                    throw new D365TrialLifecycleContractException();
                query.Criteria.AddCondition("new_resourceid", ConditionOperator.Equal, resource.ToString("D"));
                query.ColumnSet.AddColumns("new_resourceid", "new_entitylogicalname", "new_resourcekind");
            }

            var account = sdk.Retrieve("account", tenant,
                new ColumnSet(TrialGeneration, "new_product", "new_istenant", "new_istesttenant", "statecode"));
            token.ThrowIfCancellationRequested();
            if (account.LogicalName != "account" || account.Id != tenant || account.GetAttributeValue<string>(TrialGeneration) != version ||
                account.GetAttributeValue<string>("new_product") != Product ||
                account.GetAttributeValue<OptionSetValue>("new_istenant")?.Value != 100000001 ||
                account.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value != 100000001 ||
                account.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0)
                throw new D365TrialLifecycleContractException();

            var rows = sdk.RetrieveMultiple(query);
            token.ThrowIfCancellationRequested();
            if (rows is not { MoreRecords: false, Entities.Count: 1 } || rows.Entities[0] is not { } work ||
                work.LogicalName != query.EntityName || !MatchesOperation(work, tenant, version, operation) ||
                work.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
                work.GetAttributeValue<string>("new_fence") != fence.ToString("D19", CultureInfo.InvariantCulture) ||
                work.GetAttributeValue<DateTime>("new_leaseexpireson") != expiry.UtcDateTime)
                throw new D365TrialLifecycleContractException();

            if (swap != null)
            {
                if (work.Id != swap.SwapId || !Links(work, "new_originalchannelid", LineChannel, swap.ChannelId) ||
                    !Links(work, "new_originalmenusetid", MenuSet, resource) ||
                    !Links(work, "new_targetmenusetid", MenuSet, swap.ActiveMenuSetId))
                    throw new D365TrialLifecycleContractException();
            }
            else if (work.GetAttributeValue<string>("new_resourceid") != resource.ToString("D") ||
                cleanup!.Resources.Count(r => r.Scope == scope && r.TrialId == tenant && r.ResourceId == resource &&
                    r.SlotId == cleanup.Trial.SlotId && r.ChannelId == cleanup.Trial.ChannelId &&
                    !string.IsNullOrWhiteSpace(r.EntityLogicalName) &&
                    r.EntityLogicalName == work.GetAttributeValue<string>("new_entitylogicalname") &&
                    Enum.IsDefined(r.Kind) && work.GetAttributeValue<OptionSetValue>("new_resourcekind")?.Value ==
                        100000000 + (int)r.Kind) != 1)
                throw new D365TrialLifecycleContractException();

            PersistIncident(sdk, tenant, version, operation, work.Id, resource, swap == null ? 100000002 : 100000003,
                expiry, token);
            return true;
        }, token);
        return Task.CompletedTask;
    }

    /// <summary>要求目標實體和主鍵同時吻合，防止跨表同值識別被誤認為原資源。</summary>
    private static bool Links(Entity row, string field, string table, Guid id) =>
        row.GetAttributeValue<EntityReference>(field) is { } link && link.LogicalName == table && link.Id == id;

    /// <summary>兩個帳戶查閱都必須指向目前測試教會。世代與操作鍵逐字核對，拒絕舊格式與空主鍵。</summary>
    private static bool MatchesOperation(Entity row, Guid tenant, string version, Guid operation) =>
        row.Id != Guid.Empty && Links(row, "new_tenantid", "account", tenant) && Links(row, "new_trialid", "account", tenant) &&
        row.GetAttributeValue<string>("new_generation") == version &&
        row.GetAttributeValue<string>("new_operationid") == operation.ToString("D");

    /// <summary>唯一鍵裁決跨程序競爭。只在有效租期新增，既有紀錄僅讀回，不以更新重設已完成通知。</summary>
    private static void PersistIncident(IOrganizationService sdk, Guid tenant, string version, Guid operation,
        Guid workId, Guid resource, int kind, DateTimeOffset expiry, CancellationToken token)
    {
        string key = FormattableString.Invariant($"{kind}-{version}-{operation:D}-{workId:D}");
        var query = new QueryExpression(LifecycleIncident)
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_tenantid", "new_trialid", "new_generation", "new_operationid",
                "new_incidentkey", "new_incidentkind", "new_resourcekey", "new_notificationintent", "new_createdonutc")
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, tenant);
        query.Criteria.AddCondition("new_incidentkey", ConditionOperator.Equal, key);
        token.ThrowIfCancellationRequested();
        var rows = sdk.RetrieveMultiple(query);
        token.ThrowIfCancellationRequested();
        Guid? created = null;
        if (rows is { MoreRecords: false, Entities.Count: 0 })
        {
            var now = DateTime.UtcNow;
            if (now >= expiry.UtcDateTime) throw new D365TrialLifecycleContractException();
            var row = new Entity(LifecycleIncident, Guid.NewGuid())
            {
                ["new_name"] = operation.ToString("D"), ["new_tenantid"] = new EntityReference("account", tenant),
                ["new_trialid"] = new EntityReference("account", tenant), ["new_generation"] = version,
                ["new_operationid"] = operation.ToString("D"), ["new_incidentkey"] = key,
                ["new_incidentkind"] = new OptionSetValue(kind), ["new_resourcekey"] = resource.ToString("D"),
                ["new_incidentstatus"] = "待依原操作核對", ["new_notificationintent"] = new OptionSetValue(100000001),
                ["new_createdonutc"] = now
            };
            created = sdk.Create(row);
            token.ThrowIfCancellationRequested();
            if (created != row.Id) throw new D365TrialLifecycleContractException();
            rows = sdk.RetrieveMultiple(query);
            token.ThrowIfCancellationRequested();
        }
        if (rows is not { MoreRecords: false, Entities.Count: 1 } ||
            rows.Entities[0] is not { LogicalName: LifecycleIncident } saved || (created.HasValue && saved.Id != created) ||
            !MatchesOperation(saved, tenant, version, operation) || saved.GetAttributeValue<string>("new_incidentkey") != key ||
            saved.GetAttributeValue<OptionSetValue>("new_incidentkind")?.Value != kind ||
            saved.GetAttributeValue<string>("new_resourcekey") != resource.ToString("D") ||
            saved.GetAttributeValue<DateTime>("new_createdonutc") == default ||
            saved.GetAttributeValue<OptionSetValue>("new_notificationintent")?.Value is not (100000001 or 100000002))
            throw new D365TrialLifecycleContractException();
    }
}
