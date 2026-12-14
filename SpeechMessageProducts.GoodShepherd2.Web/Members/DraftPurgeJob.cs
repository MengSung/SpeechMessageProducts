/*
檔案整體說明
目的與定位：供 G1-7 的 F4 註冊草稿保留流程使用。此處只將到期的草稿標為已過期，
保留原記錄及關聯供查證。後續不可逆清理由核定的保留規則決定。
主要功能與流程：確認固定組織及測試教會，以一個 UTC 時點讀取有上限的草稿及審核中批次。
唯讀盤點要求指定主鍵存在，僅返回已驗批次筆數。F4 每十五分鐘以組織鍵處理一批。整批歸屬、狀態、期限及正式主鍵均有效後，才以各列原版本在單一交易標記。
使用邊界與維護：只接受 F4 核定組織與可選的伺服器教會範圍，從 Account 核對產品及測試旗標，不從 payload 取得識別。每次只借用一個
經 WhoAmI 驗證的 SDK 租約，查詢不讀姓名、電話、LINE 身分或內容。同步 SDK 於返回前排空，
若版本衝突或傳輸結果未明，保留原例外交 F4，下次重新查詢；沒有內部重試、連線或背景程序。
本機合成測試檢查列版本、教會隔離及租約歸還，實機另依 D365 停寫放行後驗證。
*/
using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Members;

/// <summary>Host 啟動時向既有 F4 登記單一固定組織的週期工作。排程儲存及停止由 F4 擁有。</summary>
internal sealed class DraftExpiryRegistration(SchedulingOptions deployment, IJobScheduler scheduler) : IHostedService
{
    /// <summary>使用固定組織鍵登記週期，處理仍留在資料庫的最早到期批次。</summary>
    public Task StartAsync(CancellationToken cancellationToken) => scheduler.ScheduleRecurringAsync(
        new JobKey(deployment.Product, DraftPurgeJob.HandlerName, "retention"), "*/15 * * * *", "Asia/Taipei",
        new JobScope(deployment.Product, deployment.OrganizationId, null), "{}", cancellationToken);

    /// <summary>本服務只有登記職責，執行及排空由既有 F4 管理。</summary>
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>F4 的有界到期轉移，借用 Host 的 SDK 管理器及時鐘。</summary>
internal sealed class DraftPurgeJob(IDataverseConnectionManager manager, Guid organization, TimeProvider clock)
    : IScheduledJobHandler
{
    private const string DraftEntity = "new_memberdraft";
    private const int DraftStatus = 100000000;
    private const int PendingReviewStatus = 100000001;
    private const int ExpiredStatus = 100000004;
    private const int Yes = 100000001;
    private const int MaximumBatch = 64;

    /// <summary>固定工作名稱，供 Host 登記與 F4 解析同一處理器。</summary>
    internal const string HandlerName = "member-draft-expiry";

    /// <summary>F4 依這個名稱定位處理器。</summary>
    public string Name => HandlerName;

    /// <summary>每次重驗固定範圍及測試旗標，最多提交一批到期草稿，完整歸還租約後才返回。</summary>
    public Task ExecuteAsync(JobScope scope, string payloadJson, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (scope.Product != GoodShepherd2Product.Name || scope.OrganizationId != organization ||
            organization == Guid.Empty || scope.TenantId == Guid.Empty ||
            !string.Equals(payloadJson, "{}", StringComparison.Ordinal))
            throw new InvalidOperationException("草稿到期工作範圍無效。");

        var now = clock.GetUtcNow().UtcDateTime;
        GoodShepherd2SchedulingCrmLease.Execute(manager, organization,
            service => MarkExpired(service, scope.TenantId, now, ct), ct);
        return Task.CompletedTask;
    }

    /// <summary>查詢最早到期的草稿及審核中案件，整批驗證後用原列版本標記。已決定的案件保留其審核結果。</summary>
    private static int MarkExpired(IOrganizationService service, Guid? church, DateTime now, CancellationToken ct)
    {
        var updates = ReadExpiredBatch(service, church, now, ct);
        if (updates.Count == 0)
            return 0;

        ct.ThrowIfCancellationRequested();
        if (service.Execute(new ExecuteTransactionRequest { Requests = updates, ReturnResponses = false })
            is not ExecuteTransactionResponse)
            throw new InvalidOperationException("草稿到期交易缺少確認結果。");
        return updates.Count;
    }

    /// <summary>保留盤點只計同一測試教會的到期候選，重用正式批次全部驗證，指定主鍵必須在驗證後批次內。</summary>
    internal static int CountExpired(IOrganizationService service, Guid church, DateTime now, Guid requiredId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (church == Guid.Empty || now.Kind != DateTimeKind.Utc)
            throw InvalidScope();
        var batch = ReadExpiredBatch(service, church, now, ct);
        if (!batch.OfType<UpdateRequest>().Any(request => request.Target.Id == requiredId))
            throw InvalidScope();
        return batch.Count;
    }

    /// <summary>唯讀取得並驗完整批次。只有排程入口可將已驗條件更新交給 SDK 執行。</summary>
    private static OrganizationRequestCollection ReadExpiredBatch(IOrganizationService service, Guid? church,
        DateTime now, CancellationToken ct)
    {
        if (church is Guid churchId)
        {
            var account = service.Retrieve("account", churchId,
                new ColumnSet("new_istenant", "new_istesttenant", "new_product", "statecode"));
            ct.ThrowIfCancellationRequested();
            if (account is not { LogicalName: "account" } || account.Id != churchId ||
                account.GetAttributeValue<OptionSetValue>("new_istenant") is not { Value: Yes } ||
                account.GetAttributeValue<OptionSetValue>("new_istesttenant") is not { Value: Yes } ||
                account.GetAttributeValue<string>("new_product") != GoodShepherd2Product.Name ||
                account.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 })
                throw InvalidScope();
        }

        var query = new QueryExpression(DraftEntity)
        {
            TopCount = MaximumBatch,
            ColumnSet = new ColumnSet("new_tenantid", "new_draftstatus", "new_expireson", "statecode", "versionnumber")
        };
        if (church is Guid tenantId)
            query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, tenantId);
        else
            AddTestChurchJoin(query);
        query.Criteria.AddCondition("new_draftstatus", ConditionOperator.In, DraftStatus, PendingReviewStatus);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        query.Criteria.AddCondition("new_expireson", ConditionOperator.LessEqual, now);
        query.AddOrder("new_expireson", OrderType.Ascending);
        query.AddOrder("new_memberdraftid", OrderType.Ascending);

        var result = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (result is null || result.MoreRecords || result.Entities.Count > MaximumBatch)
            throw InvalidScope();

        var ids = new HashSet<Guid>();
        var updates = new OrganizationRequestCollection();
        foreach (var row in result.Entities)
        {
            ct.ThrowIfCancellationRequested();
            if (row is not { LogicalName: DraftEntity } || row.Id == Guid.Empty || !ids.Add(row.Id) ||
                row.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account", Id: var owner } ||
                owner == Guid.Empty || (church is Guid expected ? owner != expected : !IsTestChurch(row, owner)) ||
                row.GetAttributeValue<OptionSetValue>("new_draftstatus") is not { Value: DraftStatus or PendingReviewStatus } ||
                row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
                row.GetAttributeValue<DateTime?>("new_expireson") is not { Kind: DateTimeKind.Utc } expiry || expiry > now ||
                row.RowVersion is not { Length: >= 1 and <= 20 } version || version[0] == '0' ||
                !ulong.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out _))
                throw InvalidScope();

            updates.Add(new UpdateRequest
            {
                Target = new Entity(DraftEntity, row.Id)
                {
                    RowVersion = version,
                    ["new_draftstatus"] = new OptionSetValue(ExpiredStatus)
                },
                ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
            });
        }

        return updates;
    }

    /// <summary>只取啟用的本產品測試教會。唯一 Account 聯結使每筆草稿只對應一個候選。</summary>
    private static void AddTestChurchJoin(QueryExpression query)
    {
        var church = query.AddLink("account", "new_tenantid", "accountid", JoinOperator.Inner);
        church.EntityAlias = "church";
        church.Columns = new ColumnSet("accountid", "new_istenant", "new_istesttenant", "new_product", "statecode");
        church.LinkCriteria.AddCondition("new_istenant", ConditionOperator.Equal, Yes);
        church.LinkCriteria.AddCondition("new_istesttenant", ConditionOperator.Equal, Yes);
        church.LinkCriteria.AddCondition("new_product", ConditionOperator.Equal, GoodShepherd2Product.Name);
        church.LinkCriteria.AddCondition("statecode", ConditionOperator.Equal, 0);
    }

    /// <summary>逐列核對 Account 聯結的正式識別、產品及測試資格，任何越界候選使本批停止。</summary>
    private static bool IsTestChurch(Entity row, Guid owner) =>
        Equals(ChurchValue(row, "accountid"), owner) &&
        ChurchValue(row, "new_istenant") is OptionSetValue { Value: Yes } &&
        ChurchValue(row, "new_istesttenant") is OptionSetValue { Value: Yes } &&
        Equals(ChurchValue(row, "new_product"), GoodShepherd2Product.Name) &&
        ChurchValue(row, "statecode") is OptionSetValue { Value: 0 };

    /// <summary>聯結值必須來自 Account 的同名欄位，避免把錯誤別名解讀為已確認的教會。</summary>
    private static object? ChurchValue(Entity row, string field) =>
        row.GetAttributeValue<AliasedValue>($"church.{field}") is { EntityLogicalName: "account" } value &&
        value.AttributeLogicalName == field ? value.Value : null;

    /// <summary>使用固定錯誤，避免診斷帶出教會或草稿識別。</summary>
    private static InvalidOperationException InvalidScope() => new("無法確認到期草稿的完整權威範圍。");
}
