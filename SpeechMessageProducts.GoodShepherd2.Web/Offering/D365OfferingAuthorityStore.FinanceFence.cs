/*
 * 檔案整體說明
 *
 * 目的與定位：G2-6 財務交易的【暫定】F8 版本守門，將有效指派、角色、教會級權限及
 * 教會／Contact／類別的現行版本納入同一業務交易。
 * 主要流程：只查本教會的三個正向授權見證，逐欄確認歸屬及版本，並依實體與主鍵排序產生 CAS。
 * 每次只更新專用觸碰欄，撤銷、停用、轉移教會或其他並行修改會使原版本失效、整筆交易回滾。
 * 使用邊界與維護：Published metadata 必須確認原生樂觀並行及選填 String(36)。適用同一
 * goodshepherd20 短期租約及一次交易，不取代共用 F8 入口授權，不保存角色或 SDK 資料。
 * SDK 未回覆時仍由租約 owner 等候原呼叫排空才釋放；沒有背景工作或重試寫入。只用合成或核定
 * 測試教會版本讀回核對撤權競爭，共用層維持原行為。
 */
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Access;
using SpeechMessageProducts.GoodShepherd.Core.OfferingPayments;

namespace SpeechMessageProducts.GoodShepherd2.Web.Offering;

/// <summary>從同一 Dataverse 租約取得財務權限正向見證及範圍列的 CAS。</summary>
internal sealed partial class D365OfferingAuthorityStore
{
    private const string FinanceTouch = "new_gs2offeringtouch";
    private const string AssignmentTable = "new_roleassignment";
    private const string RoleTable = "new_role";
    private const string PermissionTable = "new_rolepermission";
    private const int MaximumFinanceGrants = 256;

    /// <summary>驗證暫定新增欄與原生並行能力，任何一列不能鎖定就拒絕開始業務交易。</summary>
    private static void RequireFinanceFenceMetadata(IOrganizationService service, bool includeCashDraft, CancellationToken ct)
    {
        string[] tables = ["account", "contact", "new_offeringcategory", AssignmentTable, RoleTable, PermissionTable];
        foreach (var table in tables)
            RequireFinanceTouch(service, table, ct);
        if (includeCashDraft) RequireFinanceTouch(service, CashDraftTable, ct);
    }

    /// <summary>確認單一實體的觸碰欄仍保持既有資料結構以外的獨立寫入範圍。</summary>
    private static void RequireFinanceTouch(IOrganizationService service, string table, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var result = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = table,
            EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
            RetrieveAsIfPublished = false
        }) as RetrieveEntityResponse;
        ct.ThrowIfCancellationRequested();
        if (result?.EntityMetadata is not { IsOptimisticConcurrencyEnabled: true } metadata ||
            metadata.LogicalName != table || !HasString(metadata, FinanceTouch, 36, required: false))
            throw new InvalidOperationException(ContractUnavailable);
    }

    /// <summary>取得正向 F8 授權見證及精確教會、操作者、捐獻者、類別版本，空結果代表已無權限。</summary>
    private static OrganizationRequestCollection? BuildFinanceFences(IOrganizationService service, OfferingActor actor,
        string feature, AccessOperation operation, Guid donorId, Guid categoryId, Entity? draft, CancellationToken ct)
    {
        var query = new QueryExpression(AssignmentTable)
        {
            ColumnSet = new ColumnSet("new_contactid", "new_roleid", "statecode", "versionnumber"),
            TopCount = MaximumFinanceGrants + 1
        };
        query.AddOrder("new_roleassignmentid", OrderType.Ascending);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        query.Criteria.AddCondition("new_contactid", ConditionOperator.Equal, actor.ContactId);
        var role = query.AddLink(RoleTable, "new_roleid", "new_roleid");
        role.EntityAlias = "role";
        role.Columns = new ColumnSet("new_roleid", "new_tenantid", "versionnumber", "statecode");
        role.LinkCriteria.AddCondition("new_tenantid", ConditionOperator.Equal, actor.ChurchId);
        role.LinkCriteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        var permission = role.AddLink(PermissionTable, "new_roleid", "new_roleid");
        permission.EntityAlias = "permission";
        permission.Columns = new ColumnSet("new_rolepermissionid", "new_roleid", "versionnumber",
            "statecode", "new_feature", "new_operation", "new_scope");
        permission.LinkCriteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        permission.LinkCriteria.AddCondition("new_feature", ConditionOperator.Equal, feature);
        permission.LinkCriteria.AddCondition("new_operation", ConditionOperator.Equal, 100000000 + (int)operation);
        permission.LinkCriteria.AddCondition("new_scope", ConditionOperator.Equal, 100000000 + (int)ScopeLevel.Tenant);
        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is not { MoreRecords: false } || rows.Entities.Count > MaximumFinanceGrants)
            throw new InvalidOperationException(ContractUnavailable);
        if (rows.Entities.Count == 0) return null;

        var assignmentIds = new HashSet<Guid>();
        var roleIds = new HashSet<Guid>();
        var permissionIds = new HashSet<Guid>();
        foreach (var row in rows.Entities)
        {
            if (row.LogicalName != AssignmentTable || row.Id == Guid.Empty || !assignmentIds.Add(row.Id) ||
                !MatchesReference(row, "new_contactid", "contact", actor.ContactId) ||
                row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
                ReadReceiptLink(row, "role", RoleTable, "new_roleid") is not Guid roleId || !roleIds.Add(roleId) ||
                !MatchesReference(row, "new_roleid", RoleTable, roleId) ||
                !SameReceiptLink(row, "role", RoleTable, "new_tenantid", "account", actor.ChurchId) ||
                ReadReceiptLink(row, "role", RoleTable, "statecode") is not OptionSetValue { Value: 0 } ||
                ReadReceiptLink(row, "permission", PermissionTable, "new_rolepermissionid") is not Guid permissionId ||
                permissionId == Guid.Empty || !permissionIds.Add(permissionId) ||
                !SameReceiptLink(row, "permission", PermissionTable, "new_roleid", RoleTable, roleId) ||
                ReadReceiptLink(row, "permission", PermissionTable, "statecode") is not OptionSetValue { Value: 0 } ||
                ReadReceiptLink(row, "permission", PermissionTable, "new_feature") is not string code || code != feature ||
                ReadReceiptLink(row, "permission", PermissionTable, "new_operation") is not OptionSetValue op ||
                op.Value != 100000000 + (int)operation ||
                ReadReceiptLink(row, "permission", PermissionTable, "new_scope") is not OptionSetValue scope ||
                scope.Value != 100000000 + (int)ScopeLevel.Tenant)
                throw new InvalidOperationException(ContractUnavailable);
        }

        // 一組有效授權即足夠。固定排序選取後把三個正向列的精確版本加入原子交易。
        var grant = rows.Entities[0];
        var grantRole = (Guid)ReadReceiptLink(grant, "role", RoleTable, "new_roleid")!;
        var grantPermission = (Guid)ReadReceiptLink(grant, "permission", PermissionTable, "new_rolepermissionid")!;
        var touched = new List<Entity>
        {
            grant,
            new(RoleTable, grantRole) { RowVersion = JoinedVersion(grant, "role", RoleTable) },
            new(PermissionTable, grantPermission)
            {
                RowVersion = JoinedVersion(grant, "permission", PermissionTable)
            }
        };
        var church = service.Retrieve("account", actor.ChurchId,
            new ColumnSet("new_product", "new_istenant", "new_istesttenant", "statecode", "versionnumber"));
        ct.ThrowIfCancellationRequested();
        if (church is not { LogicalName: "account" } || church.Id != actor.ChurchId ||
            church.GetAttributeValue<string>("new_product") != GoodShepherd2Product.Name ||
            church.GetAttributeValue<OptionSetValue>("new_istenant") is not { Value: 100000001 } ||
            church.GetAttributeValue<OptionSetValue>("new_istesttenant") is not { Value: 100000001 } ||
            church.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 })
            return null;
        touched.Add(church);
        foreach (var contactId in new[] { actor.ContactId, donorId }.Distinct())
        {
            var contact = service.Retrieve("contact", contactId, new ColumnSet("parentcustomerid", "statecode", "versionnumber"));
            ct.ThrowIfCancellationRequested();
            if (contact is not { LogicalName: "contact" } || contact.Id != contactId ||
                !MatchesReference(contact, "parentcustomerid", "account", actor.ChurchId) ||
                (contactId == actor.ContactId && contact.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 }))
                return null;
            touched.Add(contact);
        }
        var category = service.Retrieve("new_offeringcategory", categoryId,
            new ColumnSet("new_accountid", "statecode", "versionnumber"));
        ct.ThrowIfCancellationRequested();
        if (category is not { LogicalName: "new_offeringcategory" } || category.Id != categoryId ||
            !MatchesReference(category, "new_accountid", "account", actor.ChurchId) ||
            (draft is not null && category.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 }))
            return null;
        touched.Add(category);
        if (draft is not null) touched.Add(draft);

        var token = Guid.NewGuid().ToString("D");
        var result = new OrganizationRequestCollection();
        foreach (var source in touched.OrderBy(row => row.LogicalName, StringComparer.Ordinal).ThenBy(row => row.Id))
        {
            var update = new Entity(source.LogicalName, source.Id) { [FinanceTouch] = token };
            result.Add(CompareAndSet(source, update));
        }
        return result;
    }

    /// <summary>聯結列沒有 Entity.RowVersion，使用 SDK 的正 Int64 原生 versionnumber 轉為無文化依賴的 CAS 值。</summary>
    private static string JoinedVersion(Entity row, string alias, string table) =>
        ReadReceiptLink(row, alias, table, "versionnumber") is long number && number > 0
            ? number.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : throw new InvalidOperationException(ContractUnavailable);

    /// <summary>缺正確 SDK 版本不能降級更新，且版本只在單次租約與同一交易中使用。</summary>
    private static UpdateRequest CompareAndSet(Entity source, Entity patch)
    {
        var version = source.RowVersion;
        if (string.IsNullOrWhiteSpace(version) && source.GetAttributeValue<long>("versionnumber") is > 0 and var number)
            version = number.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (string.IsNullOrWhiteSpace(version) || source.LogicalName != patch.LogicalName || source.Id != patch.Id)
            throw new InvalidOperationException(ContractUnavailable);
        patch.RowVersion = version;
        return new UpdateRequest { Target = patch, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches };
    }
}
