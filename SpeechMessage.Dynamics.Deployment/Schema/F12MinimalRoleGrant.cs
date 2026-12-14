/*
 * 檔案整體說明
 *
 * 目的與定位：提供 F12 首次註冊前，僅含 `prvReadnew_f12execute` 的最小 goodshepherd20 測試角色授權流程。
 * 主要流程：呼叫端先核對固定測試組織、三個受限測試主體、唯一 privilege 與根業務單位；本型別在同一
 * SDK 租約中建立新的專用安全角色，將完整 privilege 集合取代為一項 Global Read privilege，
 * 指派執行者及操作者，最後讀回角色完整 privilege 集合及三方有效權限。角色關聯查詢會驗證並接受
 * Dataverse SDK 回傳的 Guid 或 EntityReference Lookup 形狀；拒絕者永不指派。
 * 平台建立新角色時可能帶有預設權限，因此只有對本次新建 RoleId 執行取代，絕不修改既有角色。
 * 成功回傳可供受限清冊保存的識別與回收資料。
 * 信任邊界與隔離：本型別不接受呼叫者提供的角色名稱、Privilege ID、主體 ID 或組織名稱；身份均由固定
 * goodshepherd20 查詢取得。角色只讀取 OrganizationOwned 的 F12 權限標記表，不授予其他實體權限。
 * 生命週期與失敗處理：SDK 服務由外層單次租約擁有，本型別不快取、不保留背景工作。任何新增／指派後
 * 的不一致都按本次已知識別反向移除指派、權限與新角色。每個 SDK 步驟在 operation-local 狀態記錄固定
 * 作業階段與 request 類型，失敗時附於原始例外供受限回執診斷，不替換例外型別或本文。
 * 對 2026-12-15 的特定失敗嘗試，額外受限回收方法只辨識四筆固定 RoleId/BU，先確認所有直接指派
 * 僅屬固定執行者，再依序移除關聯、角色並讀回零殘留；不按名稱廣泛刪除或碰觸其他角色。
 * 驗證方式：部署測試以合成 IOrganizationService 注入錯組織、權限漂移、拒絕者授權、回讀不完整及中途
 * SDK fault，斷言首寫前拒絕、成功時僅一項權限、拒絕者零權限，以及失敗後資源與資料狀態回到基線。
 */
using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Threading;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>在固定測試複本新建單權限 F12 角色，並只授予兩個指定非管理員測試主體。</summary>
internal static class F12MinimalRoleGrant
{
    /// <summary>本次授權失敗作業階段在原始例外上的固定鍵。</summary>
    internal const string FailureOperationDataKey = "SpeechMessage.F12.RoleGrant.Operation";

    /// <summary>本次授權失敗 SDK request 類型在原始例外上的固定鍵。</summary>
    internal const string FailureRequestTypeDataKey = "SpeechMessage.F12.RoleGrant.RequestType";
    /// <summary>最終角色權限集合受限診斷在原始例外上的固定鍵。</summary>
    internal const string ObservedRolePrivilegesDataKey = "SpeechMessage.F12.RoleGrant.ObservedPrivileges";
    internal const string RoleName = "GS2 F12 最小測試讀取";
    internal const string PrivilegeName = "prvReadnew_f12execute";
    internal const string RoleAssignmentRelationship = "systemuserroles_association";
    private static readonly Guid OrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");
    private static readonly Guid AdministratorRoleTemplateId = new("627090ff-40a3-4053-8790-584edc5be201");
    private static readonly FailedRoleCopy[] FailedAttemptRoleCopies =
    [
        new(Guid.Parse("299f2612-72a7-49c1-8a94-17cd14eceb52"), Guid.Parse("f49a8529-c541-e611-babc-00155d006408")),
        new(Guid.Parse("65801270-590a-400d-bba3-625460c4b7be"), Guid.Parse("b74e970c-4f34-e711-80d6-00155d00640b")),
        new(Guid.Parse("1b88d1f6-4a21-41a7-a801-e0bee094e87f"), Guid.Parse("45c65cc2-b361-ea11-8113-00155d006601")),
        new(Guid.Parse("3df8cf1c-dcf9-4bdf-9af4-6d161a701d8f"), Guid.Parse("f49a8529-c541-e611-babc-00155d006408"))
    ];

    /// <summary>成功讀回後的受限回執資料，不含密碼或其他憑證。</summary>
    /// <param name="RoleId">本次新建的專用角色識別。</param>
    /// <param name="BusinessUnitId">角色及三個測試主體所屬根業務單位。</param>
    /// <param name="PrivilegeId">唯一 F12 Read privilege 識別。</param>
    /// <param name="ExecutorId">核定執行者主體識別。</param>
    /// <param name="OperatorId">核定操作者主體識別。</param>
    /// <param name="DeniedPrincipalId">驗證拒絕路徑的主體識別。</param>
    /// <param name="RoleCreated">是否由本次作業新建角色。</param>
    /// <param name="PrivilegeAdded">是否由本次作業新增唯一權限。</param>
    /// <param name="ExecutorAssignmentAdded">是否由本次作業新增執行者關聯。</param>
    /// <param name="OperatorAssignmentAdded">是否由本次作業新增操作者關聯。</param>
    /// <param name="GrantedUtc">成功讀回完成時間。</param>
    internal sealed record Grant(Guid RoleId, Guid BusinessUnitId, Guid PrivilegeId, Guid ExecutorId,
        Guid OperatorId, Guid DeniedPrincipalId, bool RoleCreated, bool PrivilegeAdded,
        bool ExecutorAssignmentAdded, bool OperatorAssignmentAdded, DateTimeOffset GrantedUtc);

    /// <summary>
    /// 核對三個固定測試帳號均為不同、啟用、非系統管理員主體，再建立最小安全角色並驗證最終權限。
    /// 角色及指派為資料異動，呼叫端必須先公告寫入窗口並持有 goodshepherd20 專用作業邊界。
    /// 任一步驟或讀回失敗時只清理本次建立的連結、權限與角色，不碰既有角色或拒絕者。
    /// </summary>
    /// <param name="service">呼叫端獨占持有的 goodshepherd20 SDK 服務。</param>
    /// <param name="ct">呼叫端取消訊號；同步 SDK 呼叫返回後立即檢查。</param>
    /// <param name="callerIdProbe">可選的實機 CallerId 權限探測；允許者回 true，拒絕者必須回 false。</param>
    /// <returns>完整讀回的專用角色與每一項本次建立狀態。</returns>
    internal static Grant Apply(IOrganizationService service, CancellationToken ct,
        Func<Guid, bool>? callerIdProbe = null)
    {
        ArgumentNullException.ThrowIfNull(service);
        RequireOrganization(service, ct);
        var privilege = ReadPrivilege(service, ct);
        var businessUnit = ReadRootBusinessUnit(service, ct);
        var principals = ReadPrincipals(service, businessUnit.Id, privilege.Id, ct);
        var executor = principals.Single(item => item.Name == "gs2f12exec");
        var operatorPrincipal = principals.Single(item => item.Name == "gs2f12op");
        var denied = principals.Single(item => item.Name == "gs2f12deny");
        if (principals.Any(item => item.IsDisabled || item.IsCurrentCaller || item.HasAdministratorRole) ||
            principals.Select(item => item.UserId).Distinct().Count() != 3 ||
            principals.Any(item => item.RoleIds.Count != 0 || item.F12PrivilegeDepth is not null))
            throw Invalid();

        var existingRole = ReadNamedRole(service, businessUnit.Id, ct);
        if (existingRole is not null)
            throw Invalid();
        var roleId = Guid.NewGuid();
        var attempt = new Attempt(roleId, privilege.Id, executor.UserId,
            operatorPrincipal.UserId, denied.UserId);
        try
        {
            ct.ThrowIfCancellationRequested();
            var role = new Entity("role", roleId)
            {
                ["name"] = RoleName,
                ["businessunitid"] = new EntityReference("businessunit", businessUnit.Id)
            };
            attempt.Mark("create-role", "CreateRequest");
            attempt.RoleCreateSubmitted = true;
            if (service.Create(role) != roleId)
                throw Invalid();

            attempt.Mark("read-created-role-privileges", nameof(RetrieveRolePrivilegesRoleRequest));
            _ = ReadRolePrivileges(service, roleId, ct);
            EnsureExactPrivilegeSet(service, roleId, businessUnit.Id, privilege.Id, attempt, ct);

            attempt.ExecutorAssignmentSubmitted = true;
            attempt.ExecutorAssignmentCreated = EnsureRoleAssignment(service, executor.UserId, roleId,
                "assign-executor", attempt, ct);
            attempt.OperatorAssignmentSubmitted = true;
            attempt.OperatorAssignmentCreated = EnsureRoleAssignment(service, operatorPrincipal.UserId, roleId,
                "assign-operator", attempt, ct);

            ct.ThrowIfCancellationRequested();
            attempt.Mark("readback-role-identity", "RetrieveMultiple");
            if (ReadNamedRole(service, businessUnit.Id, ct)?.RoleId != roleId)
                throw Invalid();
            attempt.Mark("readback-role-privileges", nameof(RetrieveRolePrivilegesRoleRequest));
            var finalPrivileges = ReadRolePrivileges(service, roleId, ct);
            attempt.Mark("readback-executor-effective-privileges", nameof(RetrieveUserPrivilegesRequest));
            var finalExecutor = ReadEffectiveF12(service, executor.UserId, privilege.Id, ct);
            attempt.Mark("readback-operator-effective-privileges", nameof(RetrieveUserPrivilegesRequest));
            var finalOperator = ReadEffectiveF12(service, operatorPrincipal.UserId, privilege.Id, ct);
            attempt.Mark("readback-denied-effective-privileges", nameof(RetrieveUserPrivilegesRequest));
            var finalDenied = ReadEffectiveF12(service, denied.UserId, privilege.Id, ct);
            attempt.Mark("readback-executor-role", "RetrieveMultiple");
            var executorRoleAssigned = ReadUserRoleIds(service, executor.UserId, ct).Contains(roleId);
            attempt.Mark("readback-operator-role", "RetrieveMultiple");
            var operatorRoleAssigned = ReadUserRoleIds(service, operatorPrincipal.UserId, ct).Contains(roleId);
            attempt.Mark("readback-denied-role", "RetrieveMultiple");
            var deniedRoleAssigned = ReadUserRoleIds(service, denied.UserId, ct).Contains(roleId);
            attempt.Mark("verify-replaced-role-privileges", nameof(RetrieveRolePrivilegesRoleRequest));
            if (!IsExactPrivilege(finalPrivileges, privilege.Id))
            {
                var matchingPrivileges = finalPrivileges.Where(item => item.PrivilegeId == privilege.Id).ToArray();
                var depths = string.Join("-", matchingPrivileges.Select(item => item.Depth.ToString()).Distinct());
                var failure = Invalid($"final-role-privilege-set-count-{finalPrivileges.Count}-matches-{matchingPrivileges.Length}-depth-{(depths.Length == 0 ? "none" : depths)}");
                failure.Data[ObservedRolePrivilegesDataKey] = new RolePrivilegeReadback(
                    finalPrivileges.Count,
                    finalPrivileges.Take(16).Select(item => new ObservedPrivilege(item.PrivilegeId, item.Depth.ToString())).ToArray());
                throw failure;
            }
            if (finalExecutor != PrivilegeDepth.Global)
                throw Invalid("executor-effective-privilege-mismatch");
            if (finalOperator != PrivilegeDepth.Global)
                throw Invalid("operator-effective-privilege-mismatch");
            if (finalDenied is not null)
                throw Invalid("denied-effective-privilege-present");
            if (!executorRoleAssigned)
                throw Invalid("executor-role-assignment-missing");
            if (!operatorRoleAssigned)
                throw Invalid("operator-role-assignment-missing");
            if (deniedRoleAssigned)
                throw Invalid("denied-role-assignment-present");

            if (callerIdProbe is not null)
            {
                attempt.Mark("callerid-executor-read", "RetrieveMultiple");
                var executorCanRead = callerIdProbe(executor.UserId);
                attempt.Mark("callerid-operator-read", "RetrieveMultiple");
                var operatorCanRead = callerIdProbe(operatorPrincipal.UserId);
                attempt.Mark("callerid-denied-read", "RetrieveMultiple");
                var deniedCanRead = callerIdProbe(denied.UserId);
                if (!executorCanRead || !operatorCanRead || deniedCanRead)
                    throw Invalid();
            }

            return new(roleId, businessUnit.Id, privilege.Id, executor.UserId, operatorPrincipal.UserId,
                denied.UserId, attempt.RoleCreateSubmitted, attempt.PrivilegeAddSubmitted,
                attempt.ExecutorAssignmentCreated, attempt.OperatorAssignmentCreated, DateTimeOffset.UtcNow);
        }
        catch (Exception failure) when (attempt.HasSubmittedMutation)
        {
            AttachFailureContext(failure, attempt);
            try
            {
                Rollback(service, attempt, businessUnit.Id, CancellationToken.None);
            }
            catch (Exception rollbackFailure)
            {
                AttachFailureContext(rollbackFailure, attempt);
                throw new AggregateException("F12 minimal-role grant failed and cleanup requires reconciliation.",
                    failure, rollbackFailure);
            }
            throw;
        }
    }

    /// <summary>在授權成功但回執無法完成時精確撤銷本次新角色，並讀回本次角色及指派均不存在。</summary>
    /// <param name="service">仍由 CLI 獨占持有的 goodshepherd20 SDK 服務。</param>
    /// <param name="grant">本次成功讀回的授權識別，不接受外部組裝資料。</param>
    internal static void RollbackConfirmedGrant(IOrganizationService service, Grant grant)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(grant);
        if (!grant.RoleCreated || !grant.PrivilegeAdded || !grant.ExecutorAssignmentAdded ||
            !grant.OperatorAssignmentAdded || grant.RoleId == Guid.Empty || grant.BusinessUnitId == Guid.Empty)
            throw Invalid();

        var attempt = new Attempt(grant.RoleId, grant.PrivilegeId, grant.ExecutorId,
            grant.OperatorId, grant.DeniedPrincipalId)
        {
            RoleCreateSubmitted = true,
            PrivilegeAddSubmitted = true,
            ExecutorAssignmentSubmitted = true,
            OperatorAssignmentSubmitted = true,
            ExecutorAssignmentCreated = true,
            OperatorAssignmentCreated = true
        };
        Rollback(service, attempt, grant.BusinessUnitId, CancellationToken.None);
    }

    /// <summary>回收已列入清冊的四筆失敗嘗試角色複本，先刪根角色以移除其繼承複本。</summary>
    /// <param name="service">仍由呼叫端獨占持有的 goodshepherd20 SDK 服務。</param>
    /// <param name="ct">呼叫端取消訊號，補償執行由呼叫端提供不可取消 token。</param>
    /// <returns>本次精確移除的角色識別。</returns>
    internal static Guid[] RollbackFailedRoleCopies(IOrganizationService service, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(service);
        RequireOrganization(service, ct);
        var expected = FailedAttemptRoleCopies.ToDictionary(item => item.RoleId);
        var roleQuery = new QueryExpression("role")
        {
            ColumnSet = new ColumnSet("roleid", "name", "businessunitid"),
            TopCount = expected.Count + 1
        };
        roleQuery.Criteria.AddCondition("roleid", ConditionOperator.In,
            expected.Keys.Cast<object>().ToArray());
        ct.ThrowIfCancellationRequested();
        var roleRows = service.RetrieveMultiple(roleQuery);
        if (roleRows.MoreRecords || roleRows.Entities.Count > expected.Count)
            throw Invalid("failed-role-count");
        foreach (var row in roleRows.Entities)
        {
            if (row.Id == Guid.Empty || row.GetAttributeValue<Guid>("roleid") != row.Id)
                throw Invalid("failed-role-id");
            if (!expected.TryGetValue(row.Id, out var copy))
                throw Invalid("failed-role-not-owned");
            if (row.GetAttributeValue<string>("name") != RoleName)
                throw Invalid("failed-role-name");
            if (row.GetAttributeValue<EntityReference>("businessunitid") is not
                    { LogicalName: "businessunit" } businessUnit || businessUnit.Id != copy.BusinessUnitId)
                throw Invalid("failed-role-business-unit");
        }
        if (roleRows.Entities.Select(row => row.Id).Distinct().Count() != roleRows.Entities.Count)
            throw Invalid("failed-role-duplicate");

        var existingIds = roleRows.Entities.Select(row => row.Id).ToHashSet();
        if (existingIds.Count == 0)
        {
            if (ReadFailedRoleAssignments(service, ct).Count != 0)
                throw Invalid();
            return [];
        }
        var assignmentQuery = new QueryExpression("systemuserroles")
        {
            ColumnSet = new ColumnSet("roleid", "systemuserid"),
            TopCount = 16
        };
        assignmentQuery.Criteria.AddCondition("roleid", ConditionOperator.In,
            expected.Keys.Cast<object>().ToArray());
        ct.ThrowIfCancellationRequested();
        var assignments = service.RetrieveMultiple(assignmentQuery);
        if (assignments.MoreRecords || assignments.Entities.Count > 15)
            throw Invalid();
        var assignedRoles = new HashSet<Guid>();
        foreach (var row in assignments.Entities)
        {
            var roleId = ReadRoleReferenceId(row, "roleid", "role");
            var userId = ReadRoleReferenceId(row, "systemuserid", "systemuser");
            if (!expected.ContainsKey(roleId) || userId != Guid.Parse("189ac788-bcf7-f111-8cd5-00155d007916") ||
                !assignedRoles.Add(roleId))
                throw Invalid();
        }

        foreach (var copy in FailedAttemptRoleCopies.Where(item => existingIds.Contains(item.RoleId)))
        {
            ct.ThrowIfCancellationRequested();
            if (assignedRoles.Contains(copy.RoleId))
                service.Disassociate("systemuser", Guid.Parse("189ac788-bcf7-f111-8cd5-00155d007916"),
                    new Relationship(RoleAssignmentRelationship),
                    new EntityReferenceCollection { new("role", copy.RoleId) });
        }

        foreach (var copy in FailedAttemptRoleCopies.Where(item => existingIds.Contains(item.RoleId))
                     .OrderByDescending(item => item.BusinessUnitId == Guid.Parse("f49a8529-c541-e611-babc-00155d006408")))
        {
            ct.ThrowIfCancellationRequested();
            if (ReadFailedRoleCopy(service, copy, ct) is not null)
                service.Delete("role", copy.RoleId);
        }

        if (FailedAttemptRoleCopies.Any(copy => ReadFailedRoleCopy(service, copy, CancellationToken.None) is not null) ||
            ReadFailedRoleAssignments(service, ct).Count != 0)
            throw Invalid();
        return existingIds.Order().ToArray();
    }

    /// <summary>讀回預先列明的失敗角色複本，僅接受原名稱及原業務單位，回覆遺失後可安全續清。</summary>
    private static Entity? ReadFailedRoleCopy(IOrganizationService service, FailedRoleCopy copy, CancellationToken ct)
    {
        var query = new QueryExpression("role")
        {
            ColumnSet = new ColumnSet("roleid", "name", "businessunitid"),
            TopCount = 2
        };
        query.Criteria.AddCondition("roleid", ConditionOperator.Equal, copy.RoleId);
        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        if (rows.MoreRecords || rows.Entities.Count > 1)
            throw Invalid();
        if (rows.Entities.Count == 0)
            return null;
        var row = rows.Entities[0];
        return row.Id == copy.RoleId && row.GetAttributeValue<Guid>("roleid") == copy.RoleId &&
            row.GetAttributeValue<string>("name") == RoleName &&
            row.GetAttributeValue<EntityReference>("businessunitid") is
                { LogicalName: "businessunit" } unit && unit.Id == copy.BusinessUnitId
            ? row : throw Invalid();
    }

    /// <summary>最後確認三個失敗角色識別均無直接使用者關聯。</summary>
    private static List<Entity> ReadFailedRoleAssignments(IOrganizationService service, CancellationToken ct)
    {
        var query = new QueryExpression("systemuserroles")
        {
            ColumnSet = new ColumnSet("roleid", "systemuserid"),
            TopCount = 16
        };
        query.Criteria.AddCondition("roleid", ConditionOperator.In,
            FailedAttemptRoleCopies.Select(item => (object)item.RoleId).ToArray());
        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        if (rows.MoreRecords || rows.Entities.Count > 15)
            throw Invalid();
        return rows.Entities.ToList();
    }

    /// <summary>解析關聯表的直接 GUID 或具名 EntityReference，拒絕空識別與錯誤實體。</summary>
    private static Guid ReadRoleReferenceId(Entity row, string column, string logicalName) =>
        row.Attributes.TryGetValue(column, out var value) switch
        {
            true when value is Guid id && id != Guid.Empty => id,
            true when value is EntityReference reference && reference.LogicalName == logicalName && reference.Id != Guid.Empty => reference.Id,
            _ => throw Invalid()
        };

    /// <summary>以 SDK 的唯一組織識別同時比對固定名稱與 OrganizationId，避免測試複本別名誤導寫入。</summary>
    private static void RequireOrganization(IOrganizationService service, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (service.Execute(new RetrieveCurrentOrganizationRequest()) is not RetrieveCurrentOrganizationResponse
            { Detail: { UniqueName: "goodshepherd20" } details } || details.OrganizationId != OrganizationId)
            throw Invalid();
    }

    /// <summary>讀取三個固定網域測試主體，要求根業務單位、互異識別、完整直接角色及有效 F12 權限。</summary>
    private static Principal[] ReadPrincipals(IOrganizationService service, Guid businessUnitId,
        Guid privilegeId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (service.Execute(new WhoAmIRequest()) is not WhoAmIResponse { UserId: var callerId } || callerId == Guid.Empty)
            throw Invalid();
        var query = new QueryExpression("systemuser")
        {
            ColumnSet = new ColumnSet("systemuserid", "domainname", "isdisabled", "businessunitid"),
            TopCount = 4
        };
        query.Criteria.AddCondition("domainname", ConditionOperator.In,
            "SPEECHMESSAGE\\gs2f12exec", "SPEECHMESSAGE\\gs2f12op", "SPEECHMESSAGE\\gs2f12deny");
        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        if (rows.MoreRecords || rows.Entities.Count != 3)
            throw Invalid();
        var result = new List<Principal>(3);
        foreach (var row in rows.Entities)
        {
            ct.ThrowIfCancellationRequested();
            var domainName = row.GetAttributeValue<string>("domainname");
            var name = domainName?.Split('\\').Last().ToLowerInvariant();
            if (row.LogicalName != "systemuser" || row.Id == Guid.Empty ||
                row.GetAttributeValue<Guid>("systemuserid") != row.Id ||
                row.GetAttributeValue<EntityReference>("businessunitid") is not
                    { LogicalName: "businessunit" } userBusinessUnit || userBusinessUnit.Id != businessUnitId ||
                name is not ("gs2f12exec" or "gs2f12op" or "gs2f12deny") ||
                result.Any(item => item.Name == name))
                throw Invalid();

            var roles = ReadUserRoleIds(service, row.Id, ct);
            var isAdmin = ReadAdministratorRole(service, roles, ct);
            var depth = ReadEffectiveF12(service, row.Id, privilegeId, ct);
            result.Add(new(row.Id, name, row.GetAttributeValue<bool?>("isdisabled") is not false,
                row.Id == callerId, isAdmin, roles, depth));
        }
        return result.ToArray();
    }

    /// <summary>以 role template ID 辨識管理員角色，遇到缺列、重複或分頁截斷即拒絕。</summary>
    private static bool ReadAdministratorRole(IOrganizationService service, HashSet<Guid> roleIds, CancellationToken ct)
    {
        if (roleIds.Count == 0)
            return false;
        var query = new QueryExpression("role")
        {
            ColumnSet = new ColumnSet("roleid", "roletemplateid"),
            TopCount = roleIds.Count + 1
        };
        query.Criteria.AddCondition("roleid", ConditionOperator.In, roleIds.Cast<object>().ToArray());
        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        if (rows.MoreRecords || rows.Entities.Count != roleIds.Count ||
            rows.Entities.Any(row => row.Id == Guid.Empty ||
                row.GetAttributeValue<Guid>("roleid") != row.Id))
            throw Invalid();
        return rows.Entities.Any(row => row.GetAttributeValue<EntityReference>("roletemplateid")?.Id == AdministratorRoleTemplateId);
    }

    /// <summary>唯一查找標記實體所需的 F12 Read privilege，避免相似名稱或多筆結果被當成權限來源。</summary>
    private static (Guid Id, string Name) ReadPrivilege(IOrganizationService service, CancellationToken ct)
    {
        var query = new QueryExpression("privilege") { ColumnSet = new ColumnSet("name"), TopCount = 2 };
        query.Criteria.AddCondition("name", ConditionOperator.Equal, PrivilegeName);
        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        if (rows.MoreRecords || rows.Entities.Count != 1 || rows.Entities[0].Id == Guid.Empty ||
            rows.Entities[0].GetAttributeValue<string>("name") != PrivilegeName)
            throw Invalid();
        return (rows.Entities[0].Id, PrivilegeName);
    }

    /// <summary>確認租戶僅有一個根業務單位，作為三測試主體與新安全角色的共同範圍。</summary>
    private static (Guid Id, string Name) ReadRootBusinessUnit(IOrganizationService service, CancellationToken ct)
    {
        var query = new QueryExpression("businessunit")
        {
            ColumnSet = new ColumnSet("businessunitid", "name", "parentbusinessunitid"),
            TopCount = 2
        };
        query.Criteria.AddCondition("parentbusinessunitid", ConditionOperator.Null);
        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        if (rows.MoreRecords || rows.Entities.Count != 1 || rows.Entities[0].Id == Guid.Empty ||
            rows.Entities[0].GetAttributeValue<Guid>("businessunitid") != rows.Entities[0].Id ||
            rows.Entities[0].GetAttributeValue<EntityReference>("parentbusinessunitid") is not null ||
            string.IsNullOrWhiteSpace(rows.Entities[0].GetAttributeValue<string>("name")))
            throw Invalid();
        return (rows.Entities[0].Id, rows.Entities[0].GetAttributeValue<string>("name")!);
    }

    /// <summary>檢查固定名稱的根 BU 角色，供回滾定位使用；任何同名角色均不接管或重用。</summary>
    private static Role? ReadNamedRole(IOrganizationService service, Guid businessUnitId, CancellationToken ct)
    {
        var query = new QueryExpression("role")
        {
            ColumnSet = new ColumnSet("roleid", "name", "businessunitid", "roletemplateid"),
            TopCount = 2
        };
        query.Criteria.AddCondition("name", ConditionOperator.Equal, RoleName);
        query.Criteria.AddCondition("businessunitid", ConditionOperator.Equal, businessUnitId);
        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        if (rows.MoreRecords || rows.Entities.Count > 1)
            throw Invalid();
        if (rows.Entities.Count == 0)
            return null;
        var row = rows.Entities[0];
        if (row.LogicalName != "role" || row.Id == Guid.Empty ||
            row.GetAttributeValue<Guid>("roleid") != row.Id ||
            row.GetAttributeValue<string>("name") != RoleName ||
            row.GetAttributeValue<EntityReference>("businessunitid") is not { LogicalName: "businessunit" } businessUnit ||
            businessUnit.Id != businessUnitId || row.GetAttributeValue<EntityReference>("roletemplateid") is not null)
            throw Invalid();
        return new(row.Id, businessUnitId);
    }

    /// <summary>讀回完整且有界的角色權限集合，缺回應、超量或重複權限 ID 都視為不完整。</summary>
    private static List<RolePrivilege> ReadRolePrivileges(IOrganizationService service, Guid roleId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (service.Execute(new RetrieveRolePrivilegesRoleRequest { RoleId = roleId }) is not
            RetrieveRolePrivilegesRoleResponse { RolePrivileges: { Length: <= 32_000 } privileges } ||
            privileges.Any(item => item is null || item.PrivilegeId == Guid.Empty) ||
            privileges.Select(item => item.PrivilegeId).Distinct().Count() != privileges.Length)
            throw Invalid();
        return privileges.ToList();
    }

    /// <summary>只接受恰好一項指定 privilege 且深度為 Global 的角色權限集合。</summary>
    private static bool IsExactPrivilege(List<RolePrivilege> privileges, Guid expectedId) =>
        privileges.Count == 1 && privileges.Single() is
            { PrivilegeId: var id, Depth: PrivilegeDepth.Global } && id == expectedId;

    /// <summary>把本次新建角色的權限集合收斂為唯一 F12 Global Read，並逐項讀回確認再開始任何使用者指派。</summary>
    private static void EnsureExactPrivilegeSet(IOrganizationService service, Guid roleId, Guid businessUnitId,
        Guid privilegeId, Attempt attempt, CancellationToken ct)
    {
        attempt.Mark("replace-role-privileges", nameof(ReplacePrivilegesRoleRequest));
        attempt.PrivilegeAddSubmitted = true;
        service.Execute(new ReplacePrivilegesRoleRequest
        {
            RoleId = roleId,
            Privileges = [new RolePrivilege
            {
                PrivilegeId = privilegeId,
                BusinessUnitId = businessUnitId,
                Depth = PrivilegeDepth.Global
            }]
        });

        attempt.Mark("readback-after-role-privilege-replace", nameof(RetrieveRolePrivilegesRoleRequest));
        var currentPrivileges = ReadRolePrivileges(service, roleId, ct);
        foreach (var current in currentPrivileges.Where(item =>
                     item.PrivilegeId != privilegeId || item.Depth != PrivilegeDepth.Global))
        {
            ct.ThrowIfCancellationRequested();
            attempt.Mark("remove-non-f12-role-privilege", nameof(RemovePrivilegeRoleRequest));
            service.Execute(new RemovePrivilegeRoleRequest { RoleId = roleId, PrivilegeId = current.PrivilegeId });
        }

        if (!currentPrivileges.Any(item => item.PrivilegeId == privilegeId && item.Depth == PrivilegeDepth.Global))
        {
            ct.ThrowIfCancellationRequested();
            attempt.Mark("add-f12-read-privilege", nameof(AddPrivilegesRoleRequest));
            service.Execute(new AddPrivilegesRoleRequest
            {
                RoleId = roleId,
                Privileges = [new RolePrivilege
                {
                    PrivilegeId = privilegeId,
                    BusinessUnitId = businessUnitId,
                    Depth = PrivilegeDepth.Global
                }]
            });
        }

        attempt.Mark("verify-replaced-role-privileges", nameof(RetrieveRolePrivilegesRoleRequest));
        var finalPrivileges = ReadRolePrivileges(service, roleId, ct);
        if (!IsExactPrivilege(finalPrivileges, privilegeId))
        {
            var matchingPrivileges = finalPrivileges.Where(item => item.PrivilegeId == privilegeId).ToArray();
            var depths = string.Join("-", matchingPrivileges.Select(item => item.Depth.ToString()).Distinct());
            var failure = Invalid($"final-role-privilege-set-count-{finalPrivileges.Count}-matches-{matchingPrivileges.Length}-depth-{(depths.Length == 0 ? "none" : depths)}");
            failure.Data[ObservedRolePrivilegesDataKey] = new RolePrivilegeReadback(
                finalPrivileges.Count,
                finalPrivileges.Take(16).Select(item => new ObservedPrivilege(item.PrivilegeId, item.Depth.ToString())).ToArray());
            throw failure;
        }
    }

    /// <summary>有界讀取單一使用者全部直接角色關聯，拒絕錯主體、重複或截斷資料。</summary>
    private static HashSet<Guid> ReadUserRoleIds(IOrganizationService service, Guid userId, CancellationToken ct)
    {
        var query = new QueryExpression("systemuserroles")
        {
            ColumnSet = new ColumnSet("roleid", "systemuserid"),
            TopCount = 64
        };
        query.Criteria.AddCondition("systemuserid", ConditionOperator.Equal, userId);
        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        if (rows.MoreRecords)
            throw Invalid("role-assignment-query-truncated");
        foreach (var row in rows.Entities)
        {
            if (row.LogicalName != "systemuserroles")
                throw Invalid("role-assignment-entity-mismatch");
            if (ReadLookupId(row, "systemuserid", "systemuser") != userId)
                throw Invalid("role-assignment-subject-mismatch");
            _ = ReadLookupId(row, "roleid", "role");
        }
        var ids = rows.Entities.Select(row => ReadLookupId(row, "roleid", "role")).ToArray();
        if (ids.Distinct().Count() != ids.Length)
            throw Invalid("duplicate-role-assignment");
        return ids.ToHashSet();
    }

    /// <summary>讀取 Dataverse 查詢可能回傳的 GUID 或 EntityReference Lookup 表示，並驗證目標型別與非空 ID。</summary>
    private static Guid ReadLookupId(Entity row, string attributeName, string expectedLogicalName)
    {
        return row.GetAttributeValue<object>(attributeName) switch
        {
            Guid id when id != Guid.Empty => id,
            EntityReference { Id: var id, LogicalName: var logicalName }
                when id != Guid.Empty && logicalName == expectedLogicalName => id,
            _ => throw Invalid($"lookup-{attributeName}-type-{GetSafeTypeName(row.GetAttributeValue<object>(attributeName))}")
        };
    }

    /// <summary>回執只記錄有限長度的執行期型別名稱，不輸出 Lookup 值或帳號識別。</summary>
    private static string GetSafeTypeName(object? value)
    {
        var typeName = value?.GetType().Name ?? "null";
        return typeName.Length <= 48 ? typeName : typeName[..48];
    }

    /// <summary>讀取主體有效 F12 權限深度，用於證明允許者與拒絕者的最終權限狀態。</summary>
    private static PrivilegeDepth? ReadEffectiveF12(IOrganizationService service, Guid userId, Guid privilegeId,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (service.Execute(new RetrieveUserPrivilegesRequest { UserId = userId }) is not
            RetrieveUserPrivilegesResponse { RolePrivileges: { Length: <= 50_000 } privileges } ||
            privileges.Any(item => item is null || item.PrivilegeId == Guid.Empty))
            throw Invalid();
        var matches = privileges.Where(item => item.PrivilegeId == privilegeId).ToArray();
        if (matches.Length > 1)
            throw Invalid();
        return matches.Length == 0 ? null : matches[0].Depth;
    }

    /// <summary>僅對尚未存在的角色關聯送出 Associate，並立即讀回確認本主體具備該關聯。</summary>
    private static bool EnsureRoleAssignment(IOrganizationService service, Guid userId, Guid roleId,
        string stage, Attempt attempt, CancellationToken ct)
    {
        attempt.Mark(stage + "-preflight", "RetrieveMultiple");
        var existing = ReadUserRoleIds(service, userId, ct);
        if (existing.Contains(roleId))
            return false;
        ct.ThrowIfCancellationRequested();
        attempt.Mark(stage, "AssociateRequest");
        service.Associate("systemuser", userId, new Relationship(RoleAssignmentRelationship),
            new EntityReferenceCollection { new("role", roleId) });
        attempt.Mark(stage + "-readback", "RetrieveMultiple");
        if (!ReadUserRoleIds(service, userId, ct).Contains(roleId))
            throw Invalid();
        return true;
    }

    /// <summary>以未取消的清理 token 反向撤銷本次關聯、權限及新角色，最後讀回零殘留。</summary>
    private static void Rollback(IOrganizationService service, Attempt attempt, Guid businessUnitId, CancellationToken ct)
    {
        attempt.Mark("rollback-read-operator-assignment", "RetrieveMultiple");
        if (attempt.OperatorAssignmentSubmitted && ReadUserRoleIds(service, attempt.OperatorId, ct).Contains(attempt.RoleId))
        {
            attempt.Mark("rollback-disassociate-operator", "DisassociateRequest");
            service.Disassociate("systemuser", attempt.OperatorId, new Relationship(RoleAssignmentRelationship),
                new EntityReferenceCollection { new("role", attempt.RoleId) });
        }
        attempt.Mark("rollback-read-executor-assignment", "RetrieveMultiple");
        if (attempt.ExecutorAssignmentSubmitted && ReadUserRoleIds(service, attempt.ExecutorId, ct).Contains(attempt.RoleId))
        {
            attempt.Mark("rollback-disassociate-executor", "DisassociateRequest");
            service.Disassociate("systemuser", attempt.ExecutorId, new Relationship(RoleAssignmentRelationship),
                new EntityReferenceCollection { new("role", attempt.RoleId) });
        }
        attempt.Mark("rollback-read-created-role", "RetrieveMultiple");
        var exists = ReadRoleById(service, attempt.RoleId, businessUnitId, ct) is not null;
        if (exists && attempt.PrivilegeAddSubmitted && ReadRolePrivileges(service, attempt.RoleId, ct)
                .Any(item => item.PrivilegeId == attempt.PrivilegeId))
        {
            attempt.Mark("rollback-remove-f12-privilege", nameof(RemovePrivilegeRoleRequest));
            service.Execute(new RemovePrivilegeRoleRequest { RoleId = attempt.RoleId, PrivilegeId = attempt.PrivilegeId });
        }
        if (exists && attempt.RoleCreateSubmitted)
        {
            attempt.Mark("rollback-delete-created-role", "DeleteRequest");
            service.Delete("role", attempt.RoleId);
        }

        attempt.Mark("rollback-zero-residual-readback", "RetrieveMultiple");
        if (ReadRoleById(service, attempt.RoleId, businessUnitId, ct) is not null ||
            ReadUserRoleIds(service, attempt.ExecutorId, ct).Contains(attempt.RoleId) ||
            ReadUserRoleIds(service, attempt.OperatorId, ct).Contains(attempt.RoleId) ||
            ReadUserRoleIds(service, attempt.DeniedId, ct).Contains(attempt.RoleId))
            throw Invalid();
    }

    /// <summary>將固定作業階段與 request 類型附於原例外，供受限回執定位故障，不含主體或秘密資料。</summary>
    private static void AttachFailureContext(Exception failure, Attempt attempt)
    {
        failure.Data[FailureOperationDataKey] = attempt.Operation;
        failure.Data[FailureRequestTypeDataKey] = attempt.RequestType;
    }

    /// <summary>以本次預先產生的 RoleId 精確確認回收目標，避免同名併發角色阻止清理己方資源。</summary>
    private static Role? ReadRoleById(IOrganizationService service, Guid roleId, Guid businessUnitId, CancellationToken ct)
    {
        var query = new QueryExpression("role")
        {
            ColumnSet = new ColumnSet("roleid", "name", "businessunitid", "roletemplateid"),
            TopCount = 2
        };
        query.Criteria.AddCondition("roleid", ConditionOperator.Equal, roleId);
        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        if (rows.MoreRecords || rows.Entities.Count > 1)
            throw Invalid();
        if (rows.Entities.Count == 0)
            return null;
        var row = rows.Entities[0];
        if (row.LogicalName != "role" || row.Id != roleId ||
            row.GetAttributeValue<Guid>("roleid") != roleId ||
            row.GetAttributeValue<EntityReference>("businessunitid") is not { LogicalName: "businessunit" } businessUnit ||
            businessUnit.Id != businessUnitId || row.GetAttributeValue<EntityReference>("roletemplateid") is not null)
            throw Invalid();
        return new(roleId, businessUnitId);
    }

    /// <summary>建立不含帳號、組織資料或 privilege 清冊的穩定拒絕例外。</summary>
    private static InvalidDataException Invalid(string reason = "identity-or-readback-mismatch") =>
        new($"F12 minimal security role {reason}.");

    /// <summary>當次查得的固定測試主體與 F12 授權基線，只在一次指派呼叫中存活。</summary>
    private sealed record Principal(Guid UserId, string Name, bool IsDisabled, bool IsCurrentCaller,
        bool HasAdministratorRole, HashSet<Guid> RoleIds, PrivilegeDepth? F12PrivilegeDepth);

    /// <summary>通過固定名稱與根業務單位核對的安全角色。</summary>
    private sealed record Role(Guid RoleId, Guid BusinessUnitId);

    /// <summary>本次失敗角色作業所核實建立的單一 BU 角色複本識別。</summary>
    private sealed record FailedRoleCopy(Guid RoleId, Guid BusinessUnitId);

    /// <summary>受限回執中最多保留前 16 筆角色權限及其總筆數，不保存使用者或組織機密。</summary>
    internal sealed record RolePrivilegeReadback(int TotalCount, ObservedPrivilege[] Privileges);

    /// <summary>單一角色權限的 GUID 與深度摘要，供核對平台實際回讀結果。</summary>
    internal sealed record ObservedPrivilege(Guid PrivilegeId, string Depth);

    /// <summary>當次呼叫的有界補償記錄，標記已送出的變更以涵蓋提交成功但回覆遺失。</summary>
    private sealed class Attempt(Guid roleId, Guid privilegeId, Guid executorId,
        Guid operatorId, Guid deniedId)
    {
        internal Guid RoleId { get; } = roleId;
        internal Guid PrivilegeId { get; } = privilegeId;
        internal Guid ExecutorId { get; } = executorId;
        internal Guid OperatorId { get; } = operatorId;
        internal Guid DeniedId { get; } = deniedId;
        internal string Operation { get; private set; } = "preflight";
        internal string RequestType { get; private set; } = "RetrieveMultiple";
        internal bool RoleCreateSubmitted { get; set; }
        internal bool PrivilegeAddSubmitted { get; set; }
        internal bool ExecutorAssignmentSubmitted { get; set; }
        internal bool OperatorAssignmentSubmitted { get; set; }
        internal bool ExecutorAssignmentCreated { get; set; }
        internal bool OperatorAssignmentCreated { get; set; }
        internal bool HasSubmittedMutation => RoleCreateSubmitted || PrivilegeAddSubmitted ||
            ExecutorAssignmentSubmitted || OperatorAssignmentSubmitted;

        /// <summary>更新單次作業的固定階段與 SDK request 名稱，不保留 request payload。</summary>
        internal void Mark(string operation, string requestType)
        {
            Operation = operation;
            RequestType = requestType;
        }
    }
}
