/*
檔案整體說明
目的與定位：提供 G2-2 的 D365 區域名冊、F8 請求授權及 F5 區長收件路由，所有資料操作固定於 goodshepherd20。
主要功能與流程：週期區域名冊由當前啟用 List 的已驗牧養路徑推導區域，再以節點的正式 leader Contact 讀回。HTTP 權限先用 F8 `weekly_report` 查整教會讀權，非整教會權限時只對 Contact 正式帶領的 List／牧養節點逐個核 Read 或 Create；LINE 收件人在送出前重驗區長指派、F8、Contact、教會、現行 Channel 及唯一有效綁定。
使用邊界與維護：Host 提供固定組織、D365 manager、ChurchClock、IPastoralTreeReader、List 對照、F8 policy 與 MenuJobChannelAuthority。SDK 租約只在同步讀取中借用，完成後由共用租約 owner 歸還；Contact、Channel 與 LINE userId 只活在單次呼叫，不快取、不記錄、不交給其他教會。`weekly_report` 是依既有用途採用的暫定 F8 功能碼，Published 權限讀回前缺權時必須拒絕。
失敗處理與驗證：固定組織、教會、List、節點、Contact、F8 或 Channel 任一欄位不符即拒絕整次結果；上限、重複 ID、非完整名冊與真正 SDK 故障不轉成空結果。合成 SDK 與 F8 測試只驗離線契約，正式功能仍需已發布欄鍵／權限讀回及 goodshepherd20 LiveGS2。
*/
#nullable enable
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using LineMessagingProcessor.Core.Gateway;
using SpeechMessage.Access;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd.Core.Pastoral;
using SpeechMessageProducts.GoodShepherd.Core.WeeklyRollup;
using SpeechMessageProducts.GoodShepherd2.Web.Daily.Seed;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Weekly;

/// <summary>固定 goodshepherd20 的 F8 與週報功能碼；功能碼採用【暫定】方案，須以 Published 權限列讀回驗證。</summary>
internal sealed class D365WeeklyAccessAuthority : IWeeklyAccessAuthority
{
    internal const string FeatureCode = "weekly_report";
    private const int Yes = 100000001;
    private const int PageLimit = WeeklySnapshot.MaximumGroups;
    private readonly IDataverseConnectionManager manager;
    private readonly SchedulingOptions deployment;
    private readonly IChurchClock clock;
    private readonly IPastoralTreeReader trees;
    private readonly IWeeklyAttendanceListMappingSource mappings;
    private readonly IAccessPolicy accessPolicy;

    /// <summary>建立固定部署的每次請求授權讀取器，不保留 Actor、組織資料或前次 F8 決策。</summary>
    internal D365WeeklyAccessAuthority(IDataverseConnectionManager manager, SchedulingOptions deployment,
        IChurchClock clock, IPastoralTreeReader trees, IWeeklyAttendanceListMappingSource mappings,
        IAccessPolicy accessPolicy)
    {
        ArgumentNullException.ThrowIfNull(manager);
        ArgumentNullException.ThrowIfNull(deployment);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(trees);
        ArgumentNullException.ThrowIfNull(mappings);
        ArgumentNullException.ThrowIfNull(accessPolicy);
        if (deployment.Product != GoodShepherd2Product.Name ||
            deployment.OrganizationId != VerseSeedImporter.TestOrganizationId)
            throw new InvalidOperationException("週報 F8 權限只允許固定 goodshepherd20 測試組織。");
        this.manager = manager;
        this.deployment = deployment;
        this.clock = clock;
        this.trees = trees;
        this.mappings = mappings;
        this.accessPolicy = accessPolicy;
    }

    /// <summary>從當次已驗 LIFF 主體重新查 F8，並只發布其正式帶領 List 與節點的可操作選項。</summary>
    public async Task<WeeklyAccess?> ResolveAsync(WeeklyScope scope, LiffActor actor,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (scope.OrganizationId != deployment.OrganizationId || scope.ChurchId == Guid.Empty ||
            actor is null || actor.TenantId != scope.ChurchId || actor.ContactId == Guid.Empty)
            return null;

        var f8Actor = new Actor(actor.ContactId, actor.TenantId, GoodShepherd2Product.Name);
        var tenantRead = await accessPolicy.AuthorizeAsync(f8Actor, FeatureCode, AccessOperation.Read,
            new DataScope(scope.ChurchId, null, null), cancellationToken).ConfigureAwait(false);
        var canViewChurch = tenantRead.Allowed && tenantRead.Scope == ScopeLevel.Tenant;

        var now = clock.UtcNow.ToUniversalTime();
        var period = WeeklyPeriod.At(scope, clock, now);
        var mappingSnapshot = await mappings.ReadAsync(period, null, cancellationToken).ConfigureAwait(false);
        if (mappingSnapshot.Period != period || mappingSnapshot.Rows.Count > PageLimit)
            throw InvalidAuthority();
        var mappingRows = mappingSnapshot.Rows.ToArray();
        var groupIds = new HashSet<Guid>();
        var listIds = new HashSet<Guid>();
        foreach (var mapping in mappingRows)
            if (mapping is null || mapping.Period != period || mapping.NodeId == Guid.Empty || mapping.ListId == Guid.Empty ||
                !groupIds.Add(mapping.NodeId) || !listIds.Add(mapping.ListId))
                throw InvalidAuthority();

        var tree = await trees.ReadAsync(scope.OrganizationId, scope.ChurchId, cancellationToken).ConfigureAwait(false)
            ?? throw InvalidAuthority();
        var groupPaths = new Dictionary<Guid, PastoralPathSnapshot>();
        var areaPaths = new Dictionary<Guid, PastoralPathSnapshot>();
        foreach (var groupId in groupIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = tree.FindPath(groupId);
            if (path is null || path.OrganizationId != scope.OrganizationId || path.ChurchId != scope.ChurchId ||
                path.Nodes.Count < 2)
                throw InvalidAuthority();
            groupPaths.Add(groupId, path);
            var area = path.Nodes[^2];
            if (!areaPaths.TryAdd(area.Id, path))
            {
                var existing = areaPaths[area.Id];
                if (existing.Nodes[^2] != area) throw InvalidAuthority();
            }
        }

        var groupChoices = canViewChurch
            ? groupPaths.Select(pair => new WeeklyGroupChoice(new WeeklyGroup(scope, pair.Key, pair.Value.Nodes[^2].Id),
                pair.Value.Nodes[^1].Name)).OrderBy(choice => choice.Group.GroupId).ToArray()
            : await ReadGroupChoicesAsync(scope, actor.ContactId, period, mappingRows, groupPaths, f8Actor,
                cancellationToken).ConfigureAwait(false);

        var areaChoices = canViewChurch
            ? areaPaths.Select(pair => new WeeklyAreaChoice(pair.Key, pair.Value.Nodes[^2].Name))
                .OrderBy(choice => choice.Id).ToArray()
            : await ReadAreaChoicesAsync(scope, actor.ContactId, areaPaths, f8Actor, cancellationToken)
                .ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();
        return new WeeklyAccess(scope, actor.ContactId, canViewChurch, Array.AsReadOnly(groupChoices),
            Array.AsReadOnly(areaChoices));
    }

    /// <summary>整批查出正式帶領 List，再以 F8 Group Create 確認每個候選小組。</summary>
    private async Task<WeeklyGroupChoice[]> ReadGroupChoicesAsync(WeeklyScope scope, Guid contactId,
        WeeklyPeriod period, IReadOnlyList<WeeklyAttendanceListMapping> mappings,
        Dictionary<Guid, PastoralPathSnapshot> paths, Actor actor, CancellationToken ct)
    {
        var candidateIds = ReadLeaderNodeIds(scope, contactId, mappings.Select(item => item.NodeId).ToArray(), ct);
        var result = new List<WeeklyGroupChoice>(candidateIds.Count);
        foreach (var nodeId in candidateIds)
        {
            ct.ThrowIfCancellationRequested();
            if (!paths.TryGetValue(nodeId, out var path)) throw InvalidAuthority();
            var decision = await accessPolicy.AuthorizeAsync(actor, FeatureCode, AccessOperation.Create,
                new DataScope(scope.ChurchId, null, nodeId), ct).ConfigureAwait(false);
            if (decision.Allowed && decision.Scope == ScopeLevel.Group)
                result.Add(new WeeklyGroupChoice(new WeeklyGroup(scope, nodeId, path.Nodes[^2].Id),
                    path.Nodes[^1].Name));
        }
        return result.OrderBy(choice => choice.Group.GroupId).ToArray();
    }

    /// <summary>只選正式指定此 Contact 的區節點，再由 F8 Group Read 逐區核准。</summary>
    private async Task<WeeklyAreaChoice[]> ReadAreaChoicesAsync(WeeklyScope scope, Guid contactId,
        Dictionary<Guid, PastoralPathSnapshot> areaPaths, Actor actor, CancellationToken ct)
    {
        var candidateIds = ReadLeaderAreaIds(scope, contactId, areaPaths.Keys.ToArray(), ct);
        var result = new List<WeeklyAreaChoice>(candidateIds.Count);
        foreach (var areaId in candidateIds)
        {
            ct.ThrowIfCancellationRequested();
            if (!areaPaths.TryGetValue(areaId, out var path)) throw InvalidAuthority();
            var decision = await accessPolicy.AuthorizeAsync(actor, FeatureCode, AccessOperation.Read,
                new DataScope(scope.ChurchId, null, areaId), ct).ConfigureAwait(false);
            if (decision.Allowed && decision.Scope == ScopeLevel.Group)
                result.Add(new WeeklyAreaChoice(areaId, path.Nodes[^2].Name));
        }
        return result.OrderBy(choice => choice.Id).ToArray();
    }

    /// <summary>在短租約查同教會啟用 List 中，聯絡人是正式小組長且節點在當前歷史映射內的候選。</summary>
    private IReadOnlySet<Guid> ReadLeaderNodeIds(WeeklyScope scope, Guid contactId, Guid[] mappedNodes,
        CancellationToken ct)
    {
        if (mappedNodes.Length == 0) return new HashSet<Guid>();
        return GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId, service =>
        {
            var query = new QueryExpression("list")
            {
                ColumnSet = new ColumnSet("listid", "new_contact_family_leader_list", "new_pastoralnodeid", "statecode"),
                TopCount = PageLimit + 1
            };
            query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
            query.Criteria.AddCondition("new_contact_family_leader_list", ConditionOperator.Equal, contactId);
            query.Criteria.AddCondition("new_pastoralnodeid", ConditionOperator.In, mappedNodes.Cast<object>().ToArray());
            var link = query.AddLink("new_pastoralnode", "new_pastoralnodeid", "new_pastoralnodeid", JoinOperator.Inner);
            link.Columns = new ColumnSet("new_tenantid", "new_isactive", "statecode");
            link.EntityAlias = "weeklyNode";
            link.LinkCriteria.AddCondition("new_tenantid", ConditionOperator.Equal, scope.ChurchId);
            link.LinkCriteria.AddCondition("new_isactive", ConditionOperator.Equal, Yes);
            link.LinkCriteria.AddCondition("statecode", ConditionOperator.Equal, 0);
            ct.ThrowIfCancellationRequested();
            var rows = service.RetrieveMultiple(query);
            ct.ThrowIfCancellationRequested();
            if (rows is null || rows.MoreRecords || rows.Entities.Count > PageLimit) throw InvalidAuthority();
            var ids = new HashSet<Guid>();
            var lists = new HashSet<Guid>();
            foreach (var row in rows.Entities)
            {
                var node = row?.GetAttributeValue<EntityReference>("new_pastoralnodeid");
                if (row is not { LogicalName: "list" } || row.Id == Guid.Empty || !lists.Add(row.Id) ||
                    row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
                    row.GetAttributeValue<EntityReference>("new_contact_family_leader_list") is not
                        { LogicalName: "contact", Id: var leader } || leader != contactId ||
                    node is not { LogicalName: "new_pastoralnode", Id: var nodeId } || !ids.Add(nodeId) ||
                    Link(row, "weeklyNode", "new_tenantid") is not EntityReference { LogicalName: "account", Id: var tenant } ||
                    tenant != scope.ChurchId || Link(row, "weeklyNode", "new_isactive") is not OptionSetValue { Value: Yes } ||
                    Link(row, "weeklyNode", "statecode") is not OptionSetValue { Value: 0 })
                    throw InvalidAuthority();
            }
            return (IReadOnlySet<Guid>)ids;
        }, ct);
    }

    /// <summary>在同一組織內讀取明確由此 Contact 帶領的候選區域，重複正式 ID 時拒絕完整集合。</summary>
    private IReadOnlySet<Guid> ReadLeaderAreaIds(WeeklyScope scope, Guid contactId, Guid[] areaIds,
        CancellationToken ct)
    {
        if (areaIds.Length == 0) return new HashSet<Guid>();
        return GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId, service =>
        {
            var query = new QueryExpression("new_pastoralnode")
            {
                ColumnSet = new ColumnSet("new_tenantid", "new_leadercontactid", "new_isactive", "statecode"),
                TopCount = PageLimit + 1
            };
            query.Criteria.AddCondition("new_pastoralnodeid", ConditionOperator.In, areaIds.Cast<object>().ToArray());
            query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, scope.ChurchId);
            query.Criteria.AddCondition("new_leadercontactid", ConditionOperator.Equal, contactId);
            query.Criteria.AddCondition("new_isactive", ConditionOperator.Equal, Yes);
            query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
            ct.ThrowIfCancellationRequested();
            var rows = service.RetrieveMultiple(query);
            ct.ThrowIfCancellationRequested();
            if (rows is null || rows.MoreRecords || rows.Entities.Count > PageLimit) throw InvalidAuthority();
            var ids = new HashSet<Guid>();
            foreach (var row in rows.Entities)
                if (row is not { LogicalName: "new_pastoralnode" } || row.Id == Guid.Empty || !ids.Add(row.Id) ||
                    !ReferenceMatches(row, "new_tenantid", "account", scope.ChurchId) ||
                    !ReferenceMatches(row, "new_leadercontactid", "contact", contactId) ||
                    row.GetAttributeValue<OptionSetValue>("new_isactive") is not { Value: Yes } ||
                    row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 })
                    throw InvalidAuthority();
            return (IReadOnlySet<Guid>)ids;
        }, ct);
    }

    /// <summary>安全拒絕錯誤的 aliased lookup，不以 alias 名稱或顯示文字作正式識別。</summary>
    private static object? Link(Entity row, string alias, string field) =>
        row.Attributes.TryGetValue(alias + "." + field, out var value) && value is AliasedValue item ? item.Value : null;

    /// <summary>驗證單一正向 Lookup 的實體種類與正式識別。</summary>
    private static bool ReferenceMatches(Entity row, string field, string logicalName, Guid id) =>
        row.GetAttributeValue<EntityReference>(field) is { LogicalName: var actual, Id: var actualId } &&
        actual == logicalName && actualId == id;

    /// <summary>固定錯誤不包含教會、Contact 或來源列內容。</summary>
    private static InvalidOperationException InvalidAuthority() =>
        new("週報 F8 權限或區域來源不完整，已拒絕發布候選。");
}

/// <summary>GoodShepherd2 F8 Group 權限的產品來源，從正式節點及有效 List leader 關聯建立當次節點樹。</summary>
internal sealed class D365WeeklyAccessGroupSource(SchedulingOptions deployment) : IAccessGroupSource
{
    private const int Yes = 100000001;
    private const int MaximumNodes = 4096;

    /// <summary>在 F8 已驗同一租戶與 Contact 後查其有效帶領節點，歧義或非連續範圍一律拒絕 Group。</summary>
    public AccessGroupSnapshot? Read(IOrganizationService service, Actor actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(service);
        ct.ThrowIfCancellationRequested();
        if (actor is null || deployment.Product != GoodShepherd2Product.Name ||
            deployment.OrganizationId != D365WeeklyDirectories.GoodShepherd20Organization ||
            actor.Product != GoodShepherd2Product.Name || actor.TenantId == Guid.Empty || actor.ContactId == Guid.Empty)
            return null;

        var query = new QueryExpression("new_pastoralnode")
        {
            ColumnSet = new ColumnSet("new_tenantid", "new_parentnodeid", "new_name", "new_isactive",
                "new_leadercontactid", "statecode"),
            TopCount = MaximumNodes + 1
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, actor.TenantId);
        query.Criteria.AddCondition("new_isactive", ConditionOperator.Equal, Yes);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        ct.ThrowIfCancellationRequested();
        var nodeRows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (nodeRows is null || nodeRows.MoreRecords || nodeRows.Entities.Count > MaximumNodes)
            throw InvalidGroupSource();

        var nodes = new List<AccessGroupNode>(nodeRows.Entities.Count);
        var pastoralNodes = new Dictionary<Guid, PastoralNode>(nodeRows.Entities.Count);
        var leaders = new HashSet<Guid>();
        foreach (var row in nodeRows.Entities)
        {
            var parent = row?.GetAttributeValue<EntityReference>("new_parentnodeid");
            if (row is not { LogicalName: "new_pastoralnode" } || row.Id == Guid.Empty ||
                row.GetAttributeValue<EntityReference>("new_tenantid") is not
                    { LogicalName: "account", Id: var tenant } || tenant != actor.TenantId ||
                row.GetAttributeValue<OptionSetValue>("new_isactive") is not { Value: Yes } ||
                row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
                row.GetAttributeValue<string>("new_name") is not { Length: > 0 and <= 100 } name ||
                parent is not null && (parent.LogicalName != "new_pastoralnode" || parent.Id == Guid.Empty) ||
                !pastoralNodes.TryAdd(row.Id, new PastoralNode(row.Id, parent?.Id, name)))
                throw InvalidGroupSource();
            nodes.Add(new AccessGroupNode(row.Id, actor.TenantId, parent?.Id));
            if (row.GetAttributeValue<EntityReference>("new_leadercontactid") is { } leader)
            {
                if (leader.LogicalName != "contact" || leader.Id == Guid.Empty) throw InvalidGroupSource();
                if (leader.Id == actor.ContactId) leaders.Add(row.Id);
            }
        }

        var listQuery = new QueryExpression("list")
        {
            ColumnSet = new ColumnSet("listid", "new_contact_family_leader_list", "new_pastoralnodeid", "statecode"),
            TopCount = MaximumNodes + 1
        };
        listQuery.Criteria.AddCondition("new_contact_family_leader_list", ConditionOperator.Equal, actor.ContactId);
        listQuery.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        var nodeLink = listQuery.AddLink("new_pastoralnode", "new_pastoralnodeid", "new_pastoralnodeid", JoinOperator.Inner);
        nodeLink.Columns = new ColumnSet("new_tenantid", "new_isactive", "statecode");
        nodeLink.EntityAlias = "weeklyGroup";
        nodeLink.LinkCriteria.AddCondition("new_tenantid", ConditionOperator.Equal, actor.TenantId);
        nodeLink.LinkCriteria.AddCondition("new_isactive", ConditionOperator.Equal, Yes);
        nodeLink.LinkCriteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        ct.ThrowIfCancellationRequested();
        var listRows = service.RetrieveMultiple(listQuery);
        ct.ThrowIfCancellationRequested();
        if (listRows is null || listRows.MoreRecords || listRows.Entities.Count > MaximumNodes)
            throw InvalidGroupSource();
        var listIds = new HashSet<Guid>();
        foreach (var row in listRows.Entities)
        {
            if (row is not { LogicalName: "list" } || row.Id == Guid.Empty || !listIds.Add(row.Id) ||
                row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
                row.GetAttributeValue<EntityReference>("new_contact_family_leader_list") is not
                    { LogicalName: "contact", Id: var contact } || contact != actor.ContactId ||
                row.GetAttributeValue<EntityReference>("new_pastoralnodeid") is not
                    { LogicalName: "new_pastoralnode", Id: var nodeId } || !pastoralNodes.ContainsKey(nodeId) ||
                ReadLink(row, "weeklyGroup", "new_tenantid") is not EntityReference { LogicalName: "account", Id: var owner } ||
                owner != actor.TenantId || ReadLink(row, "weeklyGroup", "new_isactive") is not OptionSetValue { Value: Yes } ||
                ReadLink(row, "weeklyGroup", "statecode") is not OptionSetValue { Value: 0 })
                throw InvalidGroupSource();
            leaders.Add(nodeId);
        }

        if (leaders.Count == 0) return null;
        PastoralTreeSnapshot tree;
        try { tree = new PastoralTreeSnapshot(deployment.OrganizationId, actor.TenantId, pastoralNodes.Values.ToArray()); }
        catch (ArgumentException) { throw InvalidGroupSource(); }
        var candidates = leaders.ToArray();
        var roots = candidates.Where(candidate => candidates.All(descendant =>
            tree.FindPath(descendant)?.Nodes.Any(node => node.Id == candidate) == true)).ToArray();
        if (roots.Length != 1) return null;
        ct.ThrowIfCancellationRequested();
        return new AccessGroupSnapshot(actor.ContactId, actor.TenantId, actor.Product, roots[0], Array.AsReadOnly(nodes.ToArray()));
    }

    /// <summary>讀取聯結別名純值，不以尚未命中的 outer projection 認定正式關聯。</summary>
    private static object? ReadLink(Entity row, string alias, string field) =>
        row.Attributes.TryGetValue(alias + "." + field, out var value) && value is AliasedValue item ? item.Value : null;

    /// <summary>固定錯誤不輸出會友、教會或牧養節點資料。</summary>
    private static InvalidOperationException InvalidGroupSource() => new("F8 Group 牧養來源不完整或超出固定範圍。");
}

/// <summary>從已驗 List 歷史映射及當前牧養樹推導正式區長名冊。</summary>
internal sealed class D365WeeklyAreaDirectory(IChurchClock clock, IPastoralTreeReader trees,
    IWeeklyAttendanceListMappingSource mappings, IDataverseConnectionManager manager, SchedulingOptions deployment)
    : IWeeklyAreaDirectory
{
    private const int Yes = 100000001;

    /// <summary>僅回傳同教會有效區節點上明確設定的 leader Contact，超限、缺映射或重複資料拒絕整份名冊。</summary>
    public async Task<IReadOnlyList<WeeklyAreaLeader>> ReadLeadersAsync(WeeklyScope scope, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (scope.OrganizationId != deployment.OrganizationId || scope.ChurchId == Guid.Empty ||
            deployment.Product != GoodShepherd2Product.Name ||
            deployment.OrganizationId != D365WeeklyDirectories.GoodShepherd20Organization)
            throw new ArgumentException("週報區長名冊超出固定 goodshepherd20 範圍。", nameof(scope));

        var period = WeeklyPeriod.At(scope, clock, clock.UtcNow.ToUniversalTime());
        var mapped = await mappings.ReadAsync(period, null, cancellationToken).ConfigureAwait(false);
        if (mapped.Period != period || mapped.Rows.Count > WeeklySnapshot.MaximumGroups)
            throw InvalidDirectory();
        var tree = await trees.ReadAsync(scope.OrganizationId, scope.ChurchId, cancellationToken).ConfigureAwait(false)
            ?? throw InvalidDirectory();
        var areas = new HashSet<Guid>();
        foreach (var item in mapped.Rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = tree.FindPath(item.NodeId);
            if (item.Period != period || path is null || path.Nodes.Count < 2 ||
                path.OrganizationId != scope.OrganizationId || path.ChurchId != scope.ChurchId ||
                path.Nodes[^1].Id != item.NodeId || item.ListId == Guid.Empty)
                throw InvalidDirectory();
            areas.Add(path.Nodes[^2].Id);
        }
        if (areas.Count == 0) return Array.Empty<WeeklyAreaLeader>();

        return GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId, service =>
        {
            var query = new QueryExpression("new_pastoralnode")
            {
                ColumnSet = new ColumnSet("new_tenantid", "new_leadercontactid", "new_isactive", "statecode"),
                TopCount = WeeklySnapshot.MaximumGroups + 1
            };
            query.Criteria.AddCondition("new_pastoralnodeid", ConditionOperator.In, areas.Cast<object>().ToArray());
            query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, scope.ChurchId);
            query.Criteria.AddCondition("new_isactive", ConditionOperator.Equal, Yes);
            query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
            cancellationToken.ThrowIfCancellationRequested();
            var rows = service.RetrieveMultiple(query);
            cancellationToken.ThrowIfCancellationRequested();
            if (rows is null || rows.MoreRecords || rows.Entities.Count > WeeklySnapshot.MaximumGroups)
                throw InvalidDirectory();
            var ids = new HashSet<Guid>();
            var recipients = new HashSet<Guid>();
            var result = new List<WeeklyAreaLeader>(rows.Entities.Count);
            foreach (var row in rows.Entities)
            {
                if (row is not { LogicalName: "new_pastoralnode" } || row.Id == Guid.Empty ||
                    !areas.Contains(row.Id) || !ids.Add(row.Id) ||
                    row.GetAttributeValue<EntityReference>("new_tenantid") is not
                        { LogicalName: "account", Id: var owner } || owner != scope.ChurchId ||
                    row.GetAttributeValue<OptionSetValue>("new_isactive") is not { Value: Yes } ||
                    row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 })
                    throw InvalidDirectory();
                if (row.GetAttributeValue<EntityReference>("new_leadercontactid") is { } contact)
                {
                    if (contact.LogicalName != "contact" || contact.Id == Guid.Empty || !recipients.Add(contact.Id))
                        throw InvalidDirectory();
                    result.Add(new WeeklyAreaLeader(scope, row.Id, contact.Id));
                }
            }
            return (IReadOnlyList<WeeklyAreaLeader>)result.AsReadOnly();
        }, cancellationToken);
    }

    /// <summary>使用不帶個資或來源值的固定診斷拒絕不完整名冊。</summary>
    private static InvalidOperationException InvalidDirectory() => new("週報區長名冊不完整或超出固定範圍。");
}

/// <summary>送訊前重驗現行區長、F8 區域讀權、教會 Contact、Channel 與 LINE 綁定。</summary>
internal sealed class D365WeeklyAreaRecipientAuthority(WeeklyDeployment deployment, IWeeklyAreaDirectory directory,
    IAccessPolicy accessPolicy, MenuJobChannelAuthority channels) : IWeeklyAreaRecipientAuthority
{
    /// <summary>只為名冊中仍具 F8 權限且綁定有效的單一區長建立短期 F5 scope。</summary>
    public async Task<WeeklyLineRecipient?> ResolveAsync(WeeklyAreaLeader leader, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (leader is null || leader.Scope.OrganizationId != deployment.Organization ||
            leader.Scope.ChurchId == Guid.Empty || leader.AreaId == Guid.Empty || leader.ContactId == Guid.Empty)
            return null;

        var current = await directory.ReadLeadersAsync(leader.Scope, cancellationToken).ConfigureAwait(false);
        if (!current.Contains(leader)) return null;
        var actor = new Actor(leader.ContactId, leader.Scope.ChurchId, GoodShepherd2Product.Name);
        var decision = await accessPolicy.AuthorizeAsync(actor, D365WeeklyAccessAuthority.FeatureCode,
            AccessOperation.Read, new DataScope(leader.Scope.ChurchId, null, leader.AreaId), cancellationToken)
            .ConfigureAwait(false);
        if (!decision.Allowed || decision.Scope != ScopeLevel.Group) return null;

        var jobScope = new JobScope(GoodShepherd2Product.Name, deployment.Organization, leader.Scope.ChurchId);
        var channel = channels.ResolveCurrent(jobScope, cancellationToken);
        if (channel is not { } currentChannel) return null;
        var candidate = channels.ReadSwitchCandidate(jobScope, currentChannel, leader.ContactId,
            allowUnbound: false, cancellationToken);
        if (candidate?.Member is not { Enabled: true } member) return null;
        var scope = new PushScope(GoodShepherd2Product.Name, currentChannel.MessagingKey,
            leader.Scope.ChurchId, string.Empty, null);
        return new WeeklyLineRecipient(leader, scope, member.UserId);
    }
}
