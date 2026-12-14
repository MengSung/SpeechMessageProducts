/*
 * 檔案整體說明
 * 目的與定位：G4-2 取消與恢復的交易內同工權限重驗。HTTP 端仍先經 F8，不信任請求提供角色或範圍。
 * 主要功能與流程：以當次租約讀回同教會有效 Contact、唯一在職資料與教會級更新授權，
 * 將指派、角色及權限的原始版本與身分列一起加入業務交易。任何列被撤銷、重複或跨租戶均不准取得送出權。
 * 使用邊界與維護：資料只在外層單次 SDK 委派內有效，每次查詢最多兩列。只寫同值守門欄，不改授權內容。
 * 取消、缺版本或併行衝突直接失敗，租約由呼叫端排空釋放。以停用、錯誤教會與權限漂移進行離線驗證。
 */
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Access;
using SpeechMessageProducts.GoodShepherd.Core.Lifecycle;

namespace SpeechMessageProducts.GoodShepherd2.Web.Billing;

/// <summary>僅在取消與保留期恢復入口核對目前同工，不將申請人或付款人自動視為可管理教會的同工。</summary>
internal sealed partial class D365TrialLifecycleStore
{
    /// <summary>對同一會友要求唯一的有效在職記錄，另驗會友尚未停用且仍在同一教會。</summary>
    private static (Entity Staff, Entity Contact)? ReadTrialStaff(IOrganizationService sdk, LifecycleScope scope,
        Guid actorId, CancellationToken ct)
    {
        if (actorId == Guid.Empty) return null;
        var query = new QueryExpression("new_staffprofile")
        {
            TopCount = 2, ColumnSet = new ColumnSet("new_tenantid", "new_contactid", "new_isemployee", "statecode", "versionnumber")
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, scope.TenantId);
        query.Criteria.AddCondition("new_contactid", ConditionOperator.Equal, actorId);
        var result = sdk.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (result is not { MoreRecords: false, Entities.Count: 1 } ||
            result.Entities[0] is not { LogicalName: "new_staffprofile" } staff || staff.Id == Guid.Empty ||
            !Links(staff, "new_tenantid", "account", scope.TenantId) || !Links(staff, "new_contactid", "contact", actorId) ||
            staff.GetAttributeValue<OptionSetValue>("new_isemployee")?.Value != 100000001 ||
            staff.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 || string.IsNullOrWhiteSpace(staff.RowVersion))
            return null;
        var person = sdk.Retrieve("contact", actorId, new ColumnSet("parentcustomerid", "statecode", "versionnumber"));
        ct.ThrowIfCancellationRequested();
        if (person.LogicalName != "contact" || person.Id != actorId || string.IsNullOrWhiteSpace(person.RowVersion) ||
            !Links(person, "parentcustomerid", "account", scope.TenantId) ||
            person.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0) return null;
        return (staff, person);
    }

    /// <summary>以固定功能、Update 及教會範圍找出正向權限，逐列按主鍵讀回。多條候選不推定為同一授權。</summary>
    private static OrganizationRequestCollection ReadTrialGrant(IOrganizationService sdk, LifecycleScope scope,
        Guid actorId, CancellationToken ct)
    {
        const string feature = "billing_lifecycle_manage";
        const int operation = 100000000 + (int)AccessOperation.Update;
        const int tenantLevel = 100000000 + (int)ScopeLevel.Tenant;
        var actor = ReadTrialStaff(sdk, scope, actorId, ct) ?? throw new D365TrialLifecycleContractException();
        var query = new QueryExpression("new_roleassignment")
        {
            TopCount = 2, ColumnSet = new ColumnSet("new_contactid", "new_roleid", "statecode", "versionnumber")
        };
        query.Criteria.AddCondition("new_contactid", ConditionOperator.Equal, actorId);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        var roleLink = query.AddLink("new_role", "new_roleid", "new_roleid");
        roleLink.LinkCriteria.AddCondition("new_tenantid", ConditionOperator.Equal, scope.TenantId);
        roleLink.LinkCriteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        var grantLink = roleLink.AddLink("new_rolepermission", "new_roleid", "new_roleid");
        grantLink.EntityAlias = "grant";
        grantLink.Columns = new ColumnSet("new_rolepermissionid");
        grantLink.LinkCriteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        grantLink.LinkCriteria.AddCondition("new_feature", ConditionOperator.Equal, feature);
        grantLink.LinkCriteria.AddCondition("new_operation", ConditionOperator.Equal, operation);
        grantLink.LinkCriteria.AddCondition("new_scope", ConditionOperator.Equal, tenantLevel);
        var result = sdk.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (result is not { MoreRecords: false, Entities.Count: 1 } ||
            result.Entities[0] is not { LogicalName: "new_roleassignment" } assignment ||
            !Links(assignment, "new_contactid", "contact", actorId) ||
            assignment.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
            assignment.GetAttributeValue<EntityReference>("new_roleid") is not { LogicalName: "new_role", Id: var roleId } ||
            assignment.GetAttributeValue<AliasedValue>("grant.new_rolepermissionid") is not
                { EntityLogicalName: "new_rolepermission", AttributeLogicalName: "new_rolepermissionid", Value: Guid grantId } ||
            grantId == Guid.Empty || roleId == Guid.Empty) throw new D365TrialLifecycleContractException();
        var role = sdk.Retrieve("new_role", roleId, new ColumnSet("new_tenantid", "statecode", "versionnumber"));
        ct.ThrowIfCancellationRequested();
        var grant = sdk.Retrieve("new_rolepermission", grantId,
            new ColumnSet("new_roleid", "new_feature", "new_operation", "new_scope", "statecode", "versionnumber"));
        ct.ThrowIfCancellationRequested();
        if (role.LogicalName != "new_role" || role.Id != roleId || !Links(role, "new_tenantid", "account", scope.TenantId) ||
            role.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
            grant.LogicalName != "new_rolepermission" || grant.Id != grantId || !Links(grant, "new_roleid", "new_role", roleId) ||
            grant.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 || grant.GetAttributeValue<string>("new_feature") != feature ||
            grant.GetAttributeValue<OptionSetValue>("new_operation")?.Value != operation ||
            grant.GetAttributeValue<OptionSetValue>("new_scope")?.Value != tenantLevel)
            throw new D365TrialLifecycleContractException();
        var guards = new OrganizationRequestCollection();
        AddGuard(guards, actor.Contact, "parentcustomerid");
        AddGuard(guards, actor.Staff, "new_isemployee");
        AddGuard(guards, assignment, "new_contactid");
        AddGuard(guards, role, "new_tenantid");
        AddGuard(guards, grant, "new_feature");
        return guards;
    }
}
