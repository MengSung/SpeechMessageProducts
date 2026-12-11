/*
檔案整體說明
目的與定位：提供 G2-2 歷史出席 List 對照與排程教會名冊的 Dataverse 唯讀資料端，
供週報查詢轉接及既有 F4 工作使用。
主要功能與流程：每次呼叫都借用固定 goodshepherd20 SDK 租約，確認教會是啟用中的
GoodShepherd2 測試教會，再逐列確認 List、牧養節點、教會及啟用狀態。完整有界的
候選驗證成功後才回傳 Core 純值，不把 SDK Entity 或租約交出呼叫範圍。
使用邊界與維護：租約由共用 Dataverse manager 擁有，本類不快取教會、List、Contact、
使用者、SDK 或牧養樹。List 的牧養節點 Lookup 目前作為其歷史歸屬依據【暫定】，
Published schema 沒有有效期間欄位可重建舊歸屬，因此只接受週期開始前已建立且之後
未修改的 List。若 List 在該週或之後有變更，資料端拒絕把目前 Lookup 冒充為歷史映射。
失敗處理與驗證：組織錯誤、教會非測試範圍、查詢超限、跨教會 Lookup、重複主鍵或
重複映射均拒絕整份結果；取消在同步 SDK 租約返回後傳遞。合成 SDK 測試驗證固定
範圍、完整名冊、重複拒絕及歷史映射不完整時 fail closed，不等同 D365 實機讀回。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Scheduling;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.WeeklyRollup;
using SpeechMessageProducts.GoodShepherd2.Web.Daily.Seed;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Weekly;

/// <summary>以固定 goodshepherd20 連線讀取已核對教會的週報排程名冊與 List 歷史映射。</summary>
internal sealed class D365WeeklyDirectories : IWeeklyTenantDirectory, IWeeklyAttendanceListMappingSource
{
    /// <summary>核定 goodshepherd20 測試組織的唯一 SDK 組織 GUID。</summary>
    internal static readonly Guid GoodShepherd20Organization = VerseSeedImporter.TestOrganizationId;

    private const int Yes = 100000001;
    private const int MaximumChurches = WeeklySnapshot.MaximumGroups;
    private const int MaximumMappings = WeeklySnapshot.MaximumGroups;
    private const int PageSize = MaximumMappings + 1;
    private readonly IDataverseConnectionManager manager;
    private readonly SchedulingOptions deployment;
    private readonly IChurchClock clock;

    /// <summary>建立只連至核定測試組織的唯讀週報來源。</summary>
    /// <param name="manager">由 Host 擁有的 Dataverse 連線管理器，本類只借用短期租約。</param>
    /// <param name="deployment">固定 GoodShepherd2 部署設定。</param>
    /// <param name="clock">Host 擁有的教會時鐘，用來計算台北週起點的 UTC 界線。</param>
    /// <exception cref="InvalidOperationException">部署產品或組織不是核定 goodshepherd20。</exception>
    internal D365WeeklyDirectories(IDataverseConnectionManager manager, SchedulingOptions deployment, IChurchClock clock)
    {
        ArgumentNullException.ThrowIfNull(manager);
        ArgumentNullException.ThrowIfNull(deployment);
        ArgumentNullException.ThrowIfNull(clock);
        if (deployment.Product != GoodShepherd2Product.Name ||
            deployment.OrganizationId != VerseSeedImporter.TestOrganizationId)
            throw new InvalidOperationException("週報資料來源必須固定於核定 goodshepherd20 測試組織。");
        this.manager = manager;
        this.deployment = deployment;
        this.clock = clock;
    }

    /// <summary>讀取固定組織內啟用的 GoodShepherd2 測試教會，完整名冊超限時拒絕發布。</summary>
    /// <param name="organization">F4 交付的組織範圍，必須與 Host 固定部署一致。</param>
    /// <param name="cancellationToken">當次排程工作取消訊號。</param>
    /// <returns>依正式 Account ID 排序且與 SDK Entity 分離的教會純值。</returns>
    public Task<IReadOnlyList<WeeklyScope>> ReadAsync(Guid organization, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (organization == Guid.Empty || organization != deployment.OrganizationId)
            throw new ArgumentException("週報名冊請求與固定部署組織不符。", nameof(organization));

        var churches = GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId, service =>
        {
            var query = new QueryExpression("account")
            {
                ColumnSet = new ColumnSet("accountid", "new_product", "new_istenant", "new_istesttenant", "statecode"),
                TopCount = MaximumChurches + 1
            };
            query.Criteria.AddCondition("new_product", ConditionOperator.Equal, GoodShepherd2Product.Name);
            query.Criteria.AddCondition("new_istenant", ConditionOperator.Equal, Yes);
            query.Criteria.AddCondition("new_istesttenant", ConditionOperator.Equal, Yes);
            query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
            query.AddOrder("accountid", OrderType.Ascending);
            var result = service.RetrieveMultiple(query);
            cancellationToken.ThrowIfCancellationRequested();
            if (result is null || result.MoreRecords || result.Entities.Count > MaximumChurches)
                throw InvalidDirectory();

            var ids = new HashSet<Guid>();
            var candidate = new List<WeeklyScope>(result.Entities.Count);
            foreach (var row in result.Entities)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (row is not { LogicalName: "account" } || row.Id == Guid.Empty || !ids.Add(row.Id) ||
                    row.GetAttributeValue<string>("new_product") != GoodShepherd2Product.Name ||
                    row.GetAttributeValue<OptionSetValue>("new_istenant") is not { Value: Yes } ||
                    row.GetAttributeValue<OptionSetValue>("new_istesttenant") is not { Value: Yes } ||
                    row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 })
                    throw InvalidDirectory();
                candidate.Add(new WeeklyScope(deployment.OrganizationId, row.Id));
            }

            return (IReadOnlyList<WeeklyScope>)candidate.AsReadOnly();
        }, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(churches);
    }

    /// <summary>取得本週可核對的牧養節點與 List 對照，選定節點必須恰有一個 List。</summary>
    /// <param name="period">固定組織、已授權教會及台北星期日週鍵。</param>
    /// <param name="nodeId">選填正式牧養節點；提供時只回該節點的唯一映射。</param>
    /// <param name="cancellationToken">原始呼叫端取消訊號。</param>
    /// <returns>完整且有界的唯讀映射快照。</returns>
    public Task<WeeklyAttendanceListMappingSnapshot> ReadAsync(WeeklyPeriod period, Guid? nodeId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (period.Scope.OrganizationId != deployment.OrganizationId || period.Scope.ChurchId == Guid.Empty ||
            period.LocalSunday.Kind != DateTimeKind.Unspecified || period.LocalSunday.TimeOfDay != TimeSpan.Zero ||
            period.LocalSunday.DayOfWeek != DayOfWeek.Sunday || nodeId == Guid.Empty)
            throw new ArgumentException("週報 List 對照範圍或台北週鍵無效。", nameof(period));

        var result = GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId,
            service => ReadMappings(service, period, nodeId, clock, cancellationToken), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(result);
    }

    /// <summary>同一租約內確認測試教會後讀取 List 與目前節點關聯，任何不完整候選均整批拒絕。</summary>
    private static WeeklyAttendanceListMappingSnapshot ReadMappings(IOrganizationService service, WeeklyPeriod period,
        Guid? selectedNodeId, IChurchClock clock, CancellationToken cancellationToken)
    {
        VerifyChurch(service, period.Scope.ChurchId, cancellationToken);
        var weekStartUtc = clock.ToUtc(new LocalDateTimeOfChurch(period.LocalSunday, "Asia/Taipei"));
        var query = new QueryExpression("list")
        {
            ColumnSet = new ColumnSet("listid", "new_pastoralnodeid", "statecode", "createdon", "modifiedon"),
            TopCount = PageSize
        };
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        query.Criteria.AddCondition("new_pastoralnodeid", ConditionOperator.NotNull);
        if (selectedNodeId is Guid nodeId)
            query.Criteria.AddCondition("new_pastoralnodeid", ConditionOperator.Equal, nodeId);
        var node = query.AddLink("new_pastoralnode", "new_pastoralnodeid", "new_pastoralnodeid", JoinOperator.Inner);
        node.EntityAlias = "weeklyNode";
        node.Columns = new ColumnSet("new_tenantid", "new_isactive", "statecode");
        node.LinkCriteria.AddCondition("new_tenantid", ConditionOperator.Equal, period.Scope.ChurchId);
        node.LinkCriteria.AddCondition("new_isactive", ConditionOperator.Equal, Yes);
        node.LinkCriteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        query.AddOrder("listid", OrderType.Ascending);

        var result = service.RetrieveMultiple(query);
        cancellationToken.ThrowIfCancellationRequested();
        if (result is null || result.MoreRecords || result.Entities.Count > MaximumMappings ||
            result.Entities.Count == 0 || selectedNodeId.HasValue && result.Entities.Count != 1)
            throw InvalidMapping();

        var lists = new HashSet<Guid>();
        var nodes = new HashSet<Guid>();
        var mappings = new List<WeeklyAttendanceListMapping>(result.Entities.Count);
        foreach (var row in result.Entities)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var reference = row?.GetAttributeValue<EntityReference>("new_pastoralnodeid");
            var createdOn = row?.GetAttributeValue<DateTime?>("createdon");
            var modifiedOn = row?.GetAttributeValue<DateTime?>("modifiedon");
            var projectedTenant = row?.GetAttributeValue<AliasedValue>("weeklyNode.new_tenantid")?.Value as EntityReference;
            var projectedActive = row?.GetAttributeValue<AliasedValue>("weeklyNode.new_isactive")?.Value as OptionSetValue;
            var projectedState = row?.GetAttributeValue<AliasedValue>("weeklyNode.statecode")?.Value as OptionSetValue;
            if (row is not { LogicalName: "list" } || row.Id == Guid.Empty || !lists.Add(row.Id) ||
                row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
                reference is not { LogicalName: "new_pastoralnode", Id: var pastoralNodeId } || pastoralNodeId == Guid.Empty ||
                selectedNodeId is Guid selected && pastoralNodeId != selected || !nodes.Add(pastoralNodeId) ||
                createdOn is not { } created || modifiedOn is not { } modified ||
                created.Kind == DateTimeKind.Local || modified.Kind == DateTimeKind.Local ||
                DateTime.SpecifyKind(created, DateTimeKind.Utc) >= weekStartUtc ||
                DateTime.SpecifyKind(modified, DateTimeKind.Utc) >= weekStartUtc ||
                projectedTenant is not { LogicalName: "account", Id: var tenantId } || tenantId != period.Scope.ChurchId ||
                projectedActive?.Value != Yes || projectedState?.Value != 0)
                throw InvalidMapping();
            mappings.Add(new WeeklyAttendanceListMapping(period, row.Id, pastoralNodeId));
        }

        return new WeeklyAttendanceListMappingSnapshot(period, selectedNodeId, mappings.AsReadOnly());
    }

    /// <summary>拒絕非啟用、非測試或跨產品教會，避免排程及映射取得其他租戶資料。</summary>
    private static void VerifyChurch(IOrganizationService service, Guid churchId, CancellationToken cancellationToken)
    {
        var church = service.Retrieve("account", churchId,
            new ColumnSet("new_product", "new_istenant", "new_istesttenant", "statecode"));
        cancellationToken.ThrowIfCancellationRequested();
        if (church is not { LogicalName: "account" } || church.Id != churchId ||
            church.GetAttributeValue<string>("new_product") != GoodShepherd2Product.Name ||
            church.GetAttributeValue<OptionSetValue>("new_istenant") is not { Value: Yes } ||
            church.GetAttributeValue<OptionSetValue>("new_istesttenant") is not { Value: Yes } ||
            church.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 })
            throw InvalidMapping();
    }

    /// <summary>使用固定訊息拒絕不完整名冊，避免診斷內容洩漏教會或節點識別。</summary>
    private static InvalidOperationException InvalidDirectory() => new("週報測試教會名冊不完整或超出固定範圍。");

    /// <summary>使用固定訊息拒絕缺漏或歧義的歷史映射，不輸出原始 D365 資料。</summary>
    private static InvalidOperationException InvalidMapping() => new("週報歷史 List 對照不完整或超出固定範圍。");
}
