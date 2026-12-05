/*
檔案整體說明
目的與定位：在 C-038 宮格授權流程中，從同教會既有名單及牧養節點讀取小組帶領關係。
主要功能與流程：只查詢兩種正式帶領 Lookup 任一指向目前會員的有界候選。逐列重驗同教會、啟用狀態、
正式主鍵與兩個帶領人，只有關係可信且已有 F8 有效指派時回傳小組長。來源衝突交由呼叫端的共用告警。
使用邊界與維護：僅接受已驗證部署及教會租約的同步 SDK。沒有寫入、快取、背景工作或自有連線。
查詢前後檢查取消，既已發出的同步 SDK 由呼叫端等待返回。只回傳布林，資料列及會員識別不離開作業，
也不寫入診斷。合成測試驗證 QueryExpression、範圍、衝突、去除授權及讀回上限。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

namespace SpeechMessageProducts.GoodShepherd2.Web.Menus;

/// <summary>將小組長身分限制於現行的同教會名單、牧養帶領關係及有效 F8 指派。</summary>
internal static class MenuGroupLeadership
{
    private const string ListLeader = "new_contact_family_leader_list";
    private const string Node = "new_pastoralnode";
    private const string NodeId = "new_pastoralnodeid";
    private const string NodeLeader = "new_leadercontactid";
    private const string Alias = "node";
    private const int MaximumRows = 256;

    /// <summary>借用已驗證組織的 SDK 查兩種帶領關係。重複、不完整及來源衝突皆拒絕授權。</summary>
    internal static bool Read(IOrganizationService service, Guid churchId, Guid contactId,
        bool hasActiveAssignment, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentOutOfRangeException.ThrowIfEqual(churchId, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(contactId, Guid.Empty);
        ct.ThrowIfCancellationRequested();
        var query = new QueryExpression("list")
        {
            ColumnSet = new ColumnSet(ListLeader, NodeId, "statecode"),
            PageInfo = new PagingInfo { Count = MaximumRows, PageNumber = 1 }
        };
        query.AddOrder("listid", OrderType.Ascending);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        var leaders = query.Criteria.AddFilter(LogicalOperator.Or);
        leaders.AddCondition(ListLeader, ConditionOperator.Equal, contactId);
        leaders.AddCondition(new ConditionExpression(Alias, NodeLeader, ConditionOperator.Equal, contactId));

        var node = query.AddLink(Node, NodeId, NodeId, JoinOperator.Inner);
        node.EntityAlias = Alias;
        node.Columns = new ColumnSet(NodeId, NodeLeader, "new_tenantid", "new_isactive", "statecode");
        node.LinkCriteria.AddCondition("new_tenantid", ConditionOperator.Equal, churchId);
        node.LinkCriteria.AddCondition("new_isactive", ConditionOperator.Equal, 100000001);
        node.LinkCriteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        var result = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (result is null || result.MoreRecords || result.Entities.Count > MaximumRows)
            throw InvalidLeadership();

        var listIds = new HashSet<Guid>();
        var nodeIds = new HashSet<Guid>();
        foreach (var row in result.Entities)
        {
            if (row is not { LogicalName: "list" } || row.Id == Guid.Empty || !listIds.Add(row.Id) ||
                row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
                row.GetAttributeValue<EntityReference>(NodeId) is not { LogicalName: Node, Id: var id } ||
                id == Guid.Empty || !nodeIds.Add(id) || !Equals(ReadNodeValue(row, NodeId), id) ||
                ReadNodeValue(row, "new_tenantid") is not EntityReference { LogicalName: "account", Id: var church } ||
                church != churchId || ReadNodeValue(row, "statecode") is not OptionSetValue { Value: 0 } ||
                ReadNodeValue(row, "new_isactive") is not OptionSetValue { Value: 100000001 } ||
                row.GetAttributeValue<EntityReference>(ListLeader) is not { LogicalName: "contact", Id: var listLeader } ||
                ReadNodeValue(row, NodeLeader) is not EntityReference { LogicalName: "contact", Id: var nodeLeader } ||
                listLeader != contactId || nodeLeader != contactId)
                throw InvalidLeadership();
        }

        return listIds.Count != 0 && hasActiveAssignment;
    }

    /// <summary>只接受指定 join 別名、牧養實體與欄位提供的權威投影。</summary>
    private static object? ReadNodeValue(Entity row, string field) =>
        row.GetAttributeValue<AliasedValue>(Alias + "." + field) is { } projection &&
        projection.EntityLogicalName == Node && projection.AttributeLogicalName == field ? projection.Value : null;

    /// <summary>只交付固定診斷，作業紀錄不包含會員、教會或 SDK 資料列。</summary>
    private static InvalidOperationException InvalidLeadership() =>
        new("The authoritative church group leadership is incomplete or inconsistent.");
}
