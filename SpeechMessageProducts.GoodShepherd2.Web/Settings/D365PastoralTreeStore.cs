/*
檔案整體說明
目的與定位：在當次已驗組織的租約內，供 G1-6 管理設定及已授權資料讀取器讀取、條件式更新單一教會的正式牧養節點。
主要功能與流程：重驗有效 Contact 的教會歸屬，按教會查詢節點，並逐筆核對實體、
正式識別與父節點查閱。候選完整時交給 Core 驗證重複識別、缺父節點、循環及四層限制。
保留停用節點供管理與歷史路徑查閱。發布前核對兩次世代觀測一致，並以同一租約重驗操作者的教會歸屬，
只輸出編輯版本與節點純值。
寫入先讀牧養設定版本，再讀整樹及驗證候選。設定版本、節點和稽核同筆提交；跨程序安全
需要所有牧養結構寫入走相同世代條件。SDK 不明結果保留給上游查證，不盲目重送。
使用邊界與維護：固定組織與教會來自上游 WhoAmI 與 LIFF、F8。以一次 SDK 查詢讀取，
最多保留一頁 5,000 筆。伺服器標示尚有資料即拒絕發布，避免用不同時間的頁面拼接樹。
本檔借用 SDK 至同步呼叫返回。租約由 Host 歸還，取消不遺棄 SDK，不保留跨請求狀態。
*/
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Access;
using SpeechMessageProducts.GoodShepherd.Core.Pastoral;
using SpeechMessageProducts.GoodShepherd.Core.Settings;
using SpeechMessageProducts.GoodShepherd.Core.TenantSettings;

namespace SpeechMessageProducts.GoodShepherd2.Web.Settings;

/// <summary>從單次已驗組織的查詢建立教會牧養樹，確認完整後才發布脫離 SDK 的純值。</summary>
internal static class D365PastoralTreeStore
{
    /// <summary>F8 管理功能及已發布資料表共同使用的固定識別，不能由請求提供。</summary>
    internal const string EntityName = "new_pastoralnode";
    private const int PageSize = 5000;
    private const int MaximumTransactionRequests = 1000;

    /// <summary>重驗教會歸屬後讀取並驗證整棵樹，任何範圍或拓撲錯誤均中止發布。</summary>
    /// <param name="service">已驗組織租約借出的 SDK。</param>
    /// <param name="organizationId">該次租約剛核對過的組織識別。</param>
    /// <param name="actor">F8 已允許整間教會範圍的當次主體。</param>
    /// <param name="cancellationToken">當次 caller 取消訊號。</param>
    /// <returns>獨立的不可變節點快照。</returns>
    internal static PastoralTreeView Read(IOrganizationService service, Guid organizationId, Actor actor,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        D365TenantSettingsStore.VerifyActor(service, actor);
        cancellationToken.ThrowIfCancellationRequested();
        var result = ReadSnapshot(service, organizationId, actor.TenantId, cancellationToken);

        // 整樹與版本讀取期間可能發生會友轉籍，發布前確認原操作者仍屬於同一教會。
        D365TenantSettingsStore.VerifyActor(service, actor);
        cancellationToken.ThrowIfCancellationRequested();
        return new PastoralTreeView(result.Version, result.Tree.Nodes);
    }

    /// <summary>用同一租約在節點查詢前後比較設定世代；任何版本變動都拒絕發布候選樹。</summary>
    /// <param name="service">僅供當次操作借用，呼叫端先核對組織。</param>
    /// <param name="organizationId">當次已驗證的組織正式識別。</param>
    /// <param name="churchId">當次已授權且核對歸屬的教會。</param>
    /// <param name="cancellationToken">在同步 SDK 呼叫間檢查的原呼叫端取消訊號。</param>
    /// <returns>可供同世代查閱的不可變樹和編輯版本；不保存 SDK 的可變資料列。</returns>
    internal static (PastoralTreeSnapshot Tree, int Version) ReadSnapshot(IOrganizationService service, Guid organizationId,
        Guid churchId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var before = D365TenantSettingsStore.ReadCurrent(service, churchId, SettingKeys.PastoralStructure);
        var tree = ReadTree(service, organizationId, churchId, false, cancellationToken).Tree;
        var after = D365TenantSettingsStore.ReadCurrent(service, churchId, SettingKeys.PastoralStructure);
        cancellationToken.ThrowIfCancellationRequested();
        if (before?.Id != after?.Id || before?.RowVersion != after?.RowVersion ||
            before?.GetAttributeValue<int>("new_settingversion") != after?.GetAttributeValue<int>("new_settingversion"))
            throw new TenantSettingVersionConflictException();

        return (tree, after?.GetAttributeValue<int>("new_settingversion") ?? 0);
    }

    /// <summary>以既有牧養設定列索引及版本序列化整教會樹的新增或搬移，歷史軌跡與節點同筆提交。</summary>
    /// <param name="service">Host 租約驗過組織的借用 SDK。</param>
    /// <param name="organizationId">該次租約確認的權威組織。</param>
    /// <param name="actor">Host 已驗本次新增或搬移權限的操作者。</param>
    /// <param name="nodeId">新節點由伺服器預先配置的識別，或搬移的正式節點識別。</param>
    /// <param name="createName">新增時的名稱，空值代表搬移既有節點。</param>
    /// <param name="parentId">新父節點的正式識別，空值表示根。</param>
    /// <param name="expectedVersion">編輯起點的牧養設定版本，確認無列時為零。</param>
    /// <param name="eventId">伺服器配置的單次事件識別。</param>
    /// <param name="at">本次異動的原始稽核時間。</param>
    /// <param name="cancellationToken">當次合作式取消訊號。</param>
    /// <returns>已確認或原本即相同的教會牧養版本。</returns>
    internal static int Edit(IOrganizationService service, Guid organizationId, Actor actor, Guid nodeId,
        string? createName, Guid? parentId, int expectedVersion, Guid eventId, DateTimeOffset at, CancellationToken cancellationToken)
    {
        if (organizationId == Guid.Empty || actor.Product != GoodShepherd2Product.Name ||
            actor.TenantId == Guid.Empty || actor.ContactId == Guid.Empty || nodeId == Guid.Empty ||
            eventId == Guid.Empty || at.UtcDateTime.Year < 1753)
            throw new ArgumentException("牧養異動的範圍或識別無效。");

        cancellationToken.ThrowIfCancellationRequested();
        D365TenantSettingsStore.VerifyActor(service, actor);
        cancellationToken.ThrowIfCancellationRequested();
        D365TenantSettingsStore.VerifyPublishedKey(service, D365TenantSettingsStore.EntityName,
            "new_ak_tenantsetting", "new_settingkey", requireConcurrency: true);
        cancellationToken.ThrowIfCancellationRequested();
        var revision = D365TenantSettingsStore.ReadCurrent(service, actor.TenantId, SettingKeys.PastoralStructure);
        var current = revision is null ? null : D365TenantSettingsStore.ReadValue(
            revision, organizationId, actor.TenantId, SettingKeys.PastoralStructure);
        if (expectedVersion != (current?.Version ?? 0) || expectedVersion == int.MaxValue)
            throw new TenantSettingVersionConflictException();

        // 自世代讀回起的任何協定內寫入都會在下方交易改變其 RowVersion，令本候選失效。
        var (tree, rows) = ReadTree(service, organizationId, actor.TenantId, true, cancellationToken);
        var church = new AuthorizedChurch(actor.TenantId);
        PastoralTreeSnapshot next;
        try
        {
            next = createName is null
                ? PastoralNodeService.PrepareMove(organizationId, church, tree, nodeId, parentId)
                : PastoralNodeService.PrepareCreate(organizationId, church, tree, nodeId, createName, parentId);
        }
        catch (ArgumentException) { throw new PastoralTreeInputException(); }
        if (ReferenceEquals(next, tree))
            return expectedVersion;
        if (next.Nodes.Count > PageSize)
            throw new InvalidOperationException("牧養樹無法完整讀回。");

        cancellationToken.ThrowIfCancellationRequested();
        D365TenantSettingsStore.VerifyPublishedKey(service, EntityName, "new_ak_pastoralnode", "new_code", requireConcurrency: true);
        cancellationToken.ThrowIfCancellationRequested();
        D365TenantSettingsStore.VerifyPublishedKey(service, "new_auditentry", "new_ak_auditevent", "new_eventid", requireConcurrency: false);
        var candidate = TenantSettingsService.PrepareWrite(organizationId, church, SettingKeys.PastoralStructure,
            ReadRevisionPayload(current), expectedVersion, current);
        var path = next.FindPath(nodeId)!;
        var requests = new OrganizationRequestCollection { D365TenantSettingsStore.PrepareSettingRequest(revision, candidate, out _) };
        if (createName is not null)
        {
            requests.Add(new CreateRequest
            {
                Target = new Entity(EntityName, nodeId)
                {
                    ["new_tenantid"] = new EntityReference("account", actor.TenantId),
                    ["new_name"] = createName,
                    ["new_code"] = nodeId.ToString("N"),
                    ["new_parentnodeid"] = ParentLookup(parentId),
                    ["new_level"] = path.Nodes.Count,
                    ["new_isactive"] = new OptionSetValue(100000001)
                }
            });
        }
        else
        {
            AddMoveRequests(requests, rows, tree, next, nodeId, parentId, cancellationToken);
        }
        requests.Add(SettingsAuditWriter.PreparePastoralChange(actor, eventId, at, nodeId, tree.FindPath(nodeId), path));
        cancellationToken.ThrowIfCancellationRequested();
        if (service.Execute(new ExecuteTransactionRequest { ReturnResponses = false, Requests = requests })
            is not ExecuteTransactionResponse)
            throw new InvalidOperationException("缺少牧養節點交易的確認結果。");
        return candidate.Version;
    }

    /// <summary>保留本版設定的使用者欄位，候選只前進外層版本。JSON 文件只存在本次投影。</summary>
    private static string ReadRevisionPayload(TenantSettingValue? current)
    {
        if (current is null)
            return "{}";
        using var document = JsonDocument.Parse(current.Json, new JsonDocumentOptions { MaxDepth = 16, AllowDuplicateProperties = false });
        return document.RootElement.GetProperty("value").GetRawText();
    }

    /// <summary>搬移保留全部節點的主鍵，只為搬移列與確實變更層級的後代建立條件更新。</summary>
    private static void AddMoveRequests(OrganizationRequestCollection requests, EntityCollection rows,
        PastoralTreeSnapshot before, PastoralTreeSnapshot after, Guid nodeId, Guid? parentId, CancellationToken cancellationToken)
    {
        foreach (var row in rows.Entities)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var oldDepth = before.FindPath(row.Id)!.Nodes.Count;
            var newDepth = after.FindPath(row.Id)!.Nodes.Count;
            if (row.Id != nodeId && oldDepth == newDepth)
                continue;
            if (requests.Count >= MaximumTransactionRequests - 1 || string.IsNullOrWhiteSpace(row.RowVersion))
                throw new InvalidOperationException("牧養搬移交易超過容量或缺少來源版本。");
            var target = new Entity(EntityName, row.Id) { RowVersion = row.RowVersion, ["new_level"] = newDepth };
            if (row.Id == nodeId)
                target["new_parentnodeid"] = ParentLookup(parentId);
            requests.Add(new UpdateRequest { Target = target, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches });
        }
    }

    /// <summary>根節點以空查閱寫入，其餘只使用整樹驗證過的父節點正式識別。</summary>
    private static EntityReference? ParentLookup(Guid? parentId) =>
        parentId is Guid id ? new EntityReference(EntityName, id) : null;

    /// <summary>單頁查詢的 SDK 集合只留在本次操作內供條件更新；對外只使用不可變的已驗樹。</summary>
    private static (PastoralTreeSnapshot Tree, EntityCollection Rows) ReadTree(IOrganizationService service, Guid organizationId,
        Guid churchId, bool includeVersions, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var query = new QueryExpression(EntityName)
        {
            ColumnSet = new ColumnSet("new_name", "new_tenantid", "new_parentnodeid"),
            PageInfo = new PagingInfo { Count = PageSize, PageNumber = 1 }
        };
        if (includeVersions)
            query.ColumnSet.AddColumn("versionnumber");
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, churchId);
        query.AddOrder("new_sortorder", OrderType.Ascending);
        query.AddOrder("new_pastoralnodeid", OrderType.Ascending);
        var rows = service.RetrieveMultiple(query);
        cancellationToken.ThrowIfCancellationRequested();
        if (rows is null || rows.MoreRecords || rows.Entities.Count > PageSize)
            throw new InvalidOperationException("牧養樹查詢未回傳完整結果。");

        var nodes = new List<PastoralNode>(rows.Entities.Count);
        foreach (var row in rows.Entities)
        {
            if (row is not { LogicalName: EntityName } || row.Id == Guid.Empty ||
                row.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account" } church ||
                church.Id != churchId || row.GetAttributeValue<string>("new_name") is not { Length: <= 100 } name ||
                string.IsNullOrWhiteSpace(name))
                throw new InvalidOperationException("牧養節點正式識別、名稱或教會範圍無效。");
            row.Attributes.TryGetValue("new_parentnodeid", out var parent);
            if (parent is not null && parent is not EntityReference { LogicalName: EntityName } ||
                parent is EntityReference { Id: var parentId } && parentId == Guid.Empty)
                throw new InvalidOperationException("牧養父節點查閱無效。");
            nodes.Add(new PastoralNode(row.Id, (parent as EntityReference)?.Id, name));
        }

        try { return (new PastoralTreeSnapshot(organizationId, churchId, nodes), rows); }
        catch (ArgumentException ex) { throw new InvalidOperationException("牧養樹拓撲無效。", ex); }
    }
}
