/*
檔案整體說明
目的與定位：供 G1-6 的 F8 角色撤權交易核對指定正式指派以外，是否仍有本教會有效的管理員指派。
主要功能與流程：讀取有上限的完整候選，逐筆檢查會友、角色、教會、管理員旗標及正式指派身分。
只有同教會且仍有效的替代指派才能通過。重複主鍵、關聯衝突或查詢不完整會停止撤權準備。
使用邊界與維護：呼叫端已授權教會及驗證目標是該教會的有效管理指派，並持有固定組織的 SDK 租約。
本查詢不寫入、不鎖定資料列，只供撤權交易準備，提交前須透過同教會並行控制重驗候選所依賴的版本。
同步 SDK 呼叫先排空再處理取消；結果集合只活在當次呼叫，不保留資料、快取或背景工作。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

namespace SpeechMessageProducts.GoodShepherd2.Web.Settings;

/// <summary>業務規則拒絕移除最後一筆有效管理指派，可由受保護入口回傳固定衝突結果。</summary>
internal sealed class LastChurchAdministratorException()
    : InvalidOperationException("教會必須保留至少一位有效管理員。");

/// <summary>提供角色撤權交易用的管理員讀回，呼叫端必須將並行控制納入實際提交。</summary>
internal static class RoleRevocationGuard
{
    private const int MaximumAssignments = 1000;
    private const int Administrator = 100000001;

    /// <summary>
    /// 已核對本教會有效管理指派的正式 ID 後，確認扣除該筆仍有有效指派。即使已找到替代者，
    /// 也要驗證整個結果，以免重複或不完整的來源放行。只借用原組織租約，呼叫端負責歸還。
    /// </summary>
    internal static void RequireRemainingAdministrator(IOrganizationService service, Guid churchId,
        Guid targetAssignmentId, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(churchId, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(targetAssignmentId, Guid.Empty);
        ct.ThrowIfCancellationRequested();

        var query = new QueryExpression(D365RoleDirectory.AssignmentEntityName)
        {
            ColumnSet = new ColumnSet("new_roleid", "new_contactid", "statecode"),
            TopCount = MaximumAssignments + 1
        };
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        var role = query.AddLink(D365RoleDirectory.EntityName, "new_roleid", "new_roleid", JoinOperator.Inner);
        role.EntityAlias = "role";
        role.Columns = new ColumnSet("new_roleid", "new_tenantid", "new_isadmin", "statecode");
        role.LinkCriteria.AddCondition("new_tenantid", ConditionOperator.Equal, churchId);
        role.LinkCriteria.AddCondition("new_isadmin", ConditionOperator.Equal, Administrator);
        role.LinkCriteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        var member = query.AddLink("contact", "new_contactid", "contactid", JoinOperator.Inner);
        member.EntityAlias = "member";
        member.Columns = new ColumnSet("contactid", "parentcustomerid", "statecode");
        member.LinkCriteria.AddCondition("parentcustomerid", ConditionOperator.Equal, churchId);
        member.LinkCriteria.AddCondition("statecode", ConditionOperator.Equal, 0);

        var candidates = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (candidates is null || candidates.MoreRecords || candidates.Entities.Count > MaximumAssignments)
            throw InvalidRoster();

        var ids = new HashSet<Guid>();
        var assignments = new HashSet<(Guid Contact, Guid Role)>();
        foreach (var row in candidates.Entities)
        {
            if (row is not { LogicalName: D365RoleDirectory.AssignmentEntityName } || row.Id == Guid.Empty || !ids.Add(row.Id) ||
                row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
                Joined(row, "role", D365RoleDirectory.EntityName, "new_roleid") is not Guid roleId ||
                Joined(row, "member", "contact", "contactid") is not Guid contactId ||
                !Matches(row.GetAttributeValue<EntityReference>("new_roleid"), D365RoleDirectory.EntityName, roleId) ||
                !Matches(row.GetAttributeValue<EntityReference>("new_contactid"), "contact", contactId) ||
                !Matches(Joined(row, "role", D365RoleDirectory.EntityName, "new_tenantid"), "account", churchId) ||
                !Matches(Joined(row, "member", "contact", "parentcustomerid"), "account", churchId) ||
                Joined(row, "role", D365RoleDirectory.EntityName, "statecode") is not OptionSetValue { Value: 0 } ||
                Joined(row, "role", D365RoleDirectory.EntityName, "new_isadmin") is not OptionSetValue { Value: Administrator } ||
                Joined(row, "member", "contact", "statecode") is not OptionSetValue { Value: 0 } ||
                !assignments.Add((contactId, roleId)))
                throw InvalidRoster();
        }

        ct.ThrowIfCancellationRequested();
        if (!ids.Remove(targetAssignmentId))
            throw InvalidRoster();
        if (ids.Count == 0)
            throw new LastChurchAdministratorException();
    }

    /// <summary>驗證聯結欄的正式實體及屬性，條件式查詢本身不能證明回傳資料的來源。</summary>
    private static object? Joined(Entity row, string alias, string entity, string field) =>
        row.GetAttributeValue<AliasedValue>($"{alias}.{field}") is { } value &&
        value.EntityLogicalName == entity && value.AttributeLogicalName == field ? value.Value : null;

    /// <summary>查閱需包含預期實體及精確非空主鍵，避免以顯示值或其他實體的同 ID 授權。</summary>
    private static bool Matches(object? candidate, string entity, Guid id) =>
        id != Guid.Empty && candidate is EntityReference reference && reference.LogicalName == entity && reference.Id == id;

    /// <summary>來源異常使用固定訊息，不帶出教會、角色或會友識別。</summary>
    private static InvalidOperationException InvalidRoster() => new("無法確認完整有效的教會管理員指派。");
}
