/*
檔案整體說明
目的與定位：G1-9 公告管理清單與指定小組選項，供管理中心取得正式目標及提交所需列版本。
主要功能與流程：F8 教會級 Read 才讀公告，教會級 Create 才讀小組選項。由固定組織的當次 SDK 租約
核對有效會友、同教會公告或牧養節點，依正式主鍵穩定分頁及檢查頁內唯一性。發布與下架可沿原版本
送回，指定小組在提交時再次核對歸屬。分頁每次替換畫面，API 只交當頁摘要純值。
使用邊界與維護：操作者及教會來自 F6，分頁無跨請求狀態。副本有固定上限，取消時等待 SDK 返回，
先歸還租約才發布結果。拒絕缺欄、重複或範圍不符的頁面，合成測試驗證同名可共存、版本及租約排空。
*/
using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Access;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd.Core.Bulletin;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;

namespace SpeechMessageProducts.GoodShepherd2.Web.Bulletin;

/// <summary>同一公告管理服務的當次教會讀取。分頁輸入只選資料頁。</summary>
internal sealed partial class BulletinAdministration
{
    private const int PageSize = 50;
    // Dataverse 9.1 簡易分頁支援至五萬列。超過範圍以故障表達，避免回報已讀完。
    internal const int MaximumDirectoryPage = 1000;
    private const string PastoralNode = "new_pastoralnode";
    private const string NodeId = "new_pastoralnodeid";

    /// <summary>確認 F8 教會級讀取權，借用單次租約交付有正式列版本的公告摘要。</summary>
    internal async Task<BulletinDirectoryPage<BulletinDirectoryEntry>> ReadDirectoryAsync(
        LiffActor liff, int page, CancellationToken ct)
    {
        var actor = await AuthorizeOperationAsync(liff, AccessOperation.Read, ct).ConfigureAwait(false);
        return GoodShepherd2SchedulingCrmLease.Execute(manager, organization, service =>
        {
            var query = DirectoryQuery(EntityName, "new_bulletinid", page, "createdon", OrderType.Descending, "new_tenantid", "new_name",
                "new_audience", "new_audiencelistid", "new_publishon", "new_expireson", StatusField, "statecode", "versionnumber");
            query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, actor.TenantId);
            return ReadDirectoryPage(service, actor, query, row =>
            {
                var version = VerifyAnnouncementRow(row, actor.TenantId);
                var bulletin = Project(row, actor.TenantId);
                return new BulletinDirectoryEntry(bulletin.Id, bulletin.Title, bulletin.Status, bulletin.Audience,
                    bulletin.GroupId, bulletin.PublishedAt, bulletin.ExpiresAt, version);
            }, ct);
        }, ct);
    }

    /// <summary>只向可建立本教會公告的會友列出同教會的有效小組，使用單次聯結避免逐筆租約。</summary>
    internal async Task<BulletinDirectoryPage<BulletinGroupOption>> ReadGroupOptionsAsync(
        LiffActor liff, int page, CancellationToken ct)
    {
        var actor = await AuthorizeOperationAsync(liff, AccessOperation.Create, ct).ConfigureAwait(false);
        return GoodShepherd2SchedulingCrmLease.Execute(manager, organization, service =>
        {
            var query = DirectoryQuery("list", "listid", page, "listname", OrderType.Ascending, "listname", "statecode", NodeId);
            var node = query.AddLink(PastoralNode, NodeId, NodeId, JoinOperator.Inner);
            node.EntityAlias = "node";
            node.Columns = new ColumnSet(NodeId, "new_tenantid", "statecode", "new_isactive");
            node.LinkCriteria.AddCondition("new_tenantid", ConditionOperator.Equal, actor.TenantId);
            node.LinkCriteria.AddCondition("statecode", ConditionOperator.Equal, 0);
            node.LinkCriteria.AddCondition("new_isactive", ConditionOperator.Equal, 100000001);
            return ReadDirectoryPage(service, actor, query, row => ProjectGroup(row, actor.TenantId), ct);
        }, ct);
    }

    /// <summary>先依建立時間或小組名稱排序，再以不可重複的正式主鍵細分，並限制簡易分頁，避免傳遞 SDK 分頁狀態給瀏覽器。</summary>
    private static QueryExpression DirectoryQuery(string table, string primaryKey, int page,
        string sortColumn, OrderType sortOrder, params string[] columns)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(page, MaximumDirectoryPage);
        var query = new QueryExpression(table)
        {
            ColumnSet = new ColumnSet(columns),
            PageInfo = new PagingInfo { Count = PageSize, PageNumber = page }
        };
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        query.AddOrder(sortColumn, sortOrder);
        query.AddOrder(primaryKey, OrderType.Ascending);
        return query;
    }

    /// <summary>形成完整當頁純值，逐筆驗正式主鍵並在回應前重驗本次會友，錯誤與取消均捨棄候選。</summary>
    private static BulletinDirectoryPage<T> ReadDirectoryPage<T>(IOrganizationService service, Actor actor,
        QueryExpression query, Func<Entity, T> project, CancellationToken ct)
    {
        D365BulletinReader.VerifyChurchMember(service, actor.TenantId, actor.ContactId, ct);
        var result = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (result is null || result.Entities.Count > PageSize ||
            result.MoreRecords && (result.Entities.Count == 0 || query.PageInfo.PageNumber == MaximumDirectoryPage))
            throw InvalidState();

        var items = new T[result.Entities.Count];
        var seen = new HashSet<Guid>(result.Entities.Count);
        for (var index = 0; index < items.Length; index++)
        {
            var row = result.Entities[index];
            if (row is null || row.LogicalName != query.EntityName || row.Id == Guid.Empty || !seen.Add(row.Id))
                throw InvalidState();
            items[index] = project(row);
        }

        D365BulletinReader.VerifyChurchMember(service, actor.TenantId, actor.ContactId, ct);
        return new BulletinDirectoryPage<T>(Array.AsReadOnly(items), result.MoreRecords);
    }

    /// <summary>確認小組及聯結牧養節點具有正確正式識別、有效狀態和同一教會，才交付名稱。</summary>
    private static BulletinGroupOption ProjectGroup(Entity row, Guid church)
    {
        if (row.GetAttributeValue<string>("listname") is not { Length: >= 1 and <= 128 } name ||
            string.IsNullOrWhiteSpace(name) ||
            row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
            row.GetAttributeValue<EntityReference>(NodeId) is not { LogicalName: PastoralNode, Id: var node } ||
            node == Guid.Empty || ProjectNode(row, NodeId) is not Guid joined || joined != node ||
            ProjectNode(row, "statecode") is not OptionSetValue { Value: 0 } ||
            ProjectNode(row, "new_isactive") is not OptionSetValue { Value: 100000001 } ||
            ProjectNode(row, "new_tenantid") is not EntityReference { LogicalName: "account", Id: var owner } ||
            owner != church)
            throw InvalidState();
        return new BulletinGroupOption(row.Id, name);
    }

    /// <summary>驗證聯結欄的原表及原屬性，無法證明來源時不採信該值。</summary>
    private static object? ProjectNode(Entity row, string attribute) =>
        row.GetAttributeValue<AliasedValue>("node." + attribute) is { EntityLogicalName: PastoralNode } value &&
        value.AttributeLogicalName == attribute ? value.Value : null;

    /// <summary>核對公告範圍及版本。舊 SDK 可能只填 versionnumber，兩種回傳俱全時要求精確一致。</summary>
    private static string VerifyAnnouncementRow(Entity row, Guid church)
    {
        if (row.LogicalName != EntityName || row.Id == Guid.Empty ||
            row.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account", Id: var owner } ||
            owner != church || row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 })
            throw InvalidState();

        var number = row.GetAttributeValue<long?>("versionnumber");
        if (number <= 0)
            throw InvalidState();
        var version = number?.ToString(CultureInfo.InvariantCulture) ?? row.RowVersion;
        if (version is null || !IsVersion(version) || row.RowVersion is { } sdkVersion && sdkVersion != version)
            throw InvalidState();
        return version;
    }
}

/// <summary>單次當頁的正式投影。呼叫端整頁替換，HasMore 指示是否可讀下一頁。</summary>
internal sealed record BulletinDirectoryPage<T>(IReadOnlyList<T> Items, bool HasMore);

/// <summary>公告管理摘要與原列版本。正文、操作者及教會資料均留在正式來源。</summary>
internal sealed record BulletinDirectoryEntry(Guid Id, string Title, BulletinStatus Status, BulletinAudience Audience,
    Guid? GroupId, DateTimeOffset? PublishedAt, DateTimeOffset? ExpiresAt, string Version);

/// <summary>經驗證的本教會小組選項。正式小組主鍵即使同名仍唯一。</summary>
internal sealed record BulletinGroupOption(Guid Id, string Name);
