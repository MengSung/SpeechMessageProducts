/*
 * 檔案整體說明
 *
 * 目的與定位：提供 F12 首次註冊前的 goodshepherd20 使用者與安全角色唯讀盤點，支援核定的
 * 執行者、操作者及拒絕者資格查核。此入口不授權、不建立使用者、不新增角色，也不讀取登入憑證。
 * 主要流程：固定命令只接受 goodshepherd20，先以 SDK 核實複本識別，再取得 WhoAmI，分頁讀取
 * 啟用的 systemuser 及其 systemuserroles、role 關聯，按 systemuserid 合併但保留所有不同主體。
 * 對指定測試主體另讀含繼承的有效權限，以及每個安全角色的完整 privilege 清單，只輸出與 F12
 * 權限候選相符的角色及其權限總數，並查出每個候選角色的完整直接使用者關聯，供確認最小角色候選及
 * 發生回滾故障時精確判定受影響主體。
 * 若不存在可安全重用的既有角色，此唯讀命令只回報候選與權限數，建立角色及指派由另一個明確
 * 寫入窗口命令執行；盤點本身不改動任何安全設定。
 * 結果包含受限身分與安全角色資訊，只能寫入核准的 ACL 封閉資料夾，不得輸出至一般日誌。
 * 信任與隔離：組織名稱不能取代 SDK 唯一識別；目前連線主體會明確標記且不得被選為候選。
 * 使用者顯示名稱只供受限核對，不用作身分鍵；同名而 systemuserid 不同的使用者一律保留。
 * 分頁、角色數、角色權限數與角色指派數均有上限，資料不完整、重複權威識別或組織不符時不輸出部分清冊。
 * 生命週期與失敗處理：SDK 租約由 CLI 持有並於輸出前歸還。本檔不建立快取、背景工作、
 * 重試或長期狀態；原始資料只存在當次有界集合，錯誤輸出不回顯主體名稱或執行權資料。
 * 驗證方式：合成 SDK 測試核對租約回收、唯讀操作、組織固定、同名主體保留、角色聯結、
 * 目前連線使用者排除、分頁完整性及角色關聯完整性。這些測試不代表實機使用者或角色已讀回。
 */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using System.Threading;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

namespace SpeechMessage.Dynamics.Deployment;

internal static partial class DeploymentCli
{
    private const string F12PrincipalInventoryCommand = "inspect-f12-principals";
    private static readonly Guid F12PrincipalInventoryOrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");
    private const int F12PrincipalInventoryPageSize = 500;
    private const int F12PrincipalInventoryMaximumRows = 10_000;
    private const int F12PrincipalInventoryMaximumPages = 20;
    private const int F12RoleInventoryPageSize = 100;
    private const int F12RoleInventoryMaximumRows = 512;
    private const int F12RoleInventoryMaximumPages = 6;
    private const int F12RoleAssignmentPageSize = 1_000;
    private const int F12RoleAssignmentMaximumRows = 10_000;
    private const int F12RoleAssignmentMaximumPages = 10;
    internal const string F12PrincipalInventoryEvidenceRoot = @"C:\ProgramData\SpeechMessage\lanes\gs2\restricted-f12-20261214";

    /// <summary>固定唯讀命令先核實組織，再借用一次 SDK 租約完成盤點並輸出完整結果。</summary>
    /// <param name="args">只接受命令與固定測試組織參數。</param>
    /// <param name="target">已通過部署器白名單的組織。</param>
    /// <param name="connector">由共同組合根提供的一次性組織租約來源。</param>
    /// <param name="output">呼叫端擁有的受限清冊輸出串流。</param>
    /// <param name="report">租約歸還後呼叫的共用故障回報器。</param>
    /// <param name="ct">由呼叫端管理的取消權。</param>
    /// <returns>成功回傳零，參數拒絕回傳二，執行失敗回傳一，呼叫端取消回傳一百三十。</returns>
    private static int RunF12PrincipalInventory(string[] args, OrganizationDefinition target,
        IOrganizationConnector connector, TextWriter output, Action<Exception> report, CancellationToken ct)
    {
        if (target.Kind != "test" || target.Name != "goodshepherd20" ||
            args.Length != 5 || args[0] != F12PrincipalInventoryCommand ||
            args[1] != "--org" || args[2] != "goodshepherd20" ||
            args[3] != "--output" || !TryValidateEvidencePath(args[4], out var outputPath))
        {
            output.WriteLine("F12 principal inventory requires goodshepherd20 and a protected evidence path.");
            return 2;
        }

        try
        {
            ct.ThrowIfCancellationRequested();
            string inventory;
            using (var lease = connector.Connect(target.Name))
                inventory = ReadF12PrincipalInventory(lease.Service, ct);
            ct.ThrowIfCancellationRequested();

            var bytes = new System.Text.UTF8Encoding(false).GetBytes(inventory + Environment.NewLine);
            using (var stream = new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(true);
            }

            var sha256 = Convert.ToHexString(SHA256.HashData(bytes));
            using var document = JsonDocument.Parse(inventory);
            var root = document.RootElement;
            output.WriteLine(JsonSerializer.Serialize(new
            {
                organization = "goodshepherd20",
                activePrincipalCount = root.GetProperty("activePrincipalCount").GetInt32(),
                joinedRows = root.GetProperty("returnedJoinedRows").GetInt32(),
                currentCallerPresent = root.GetProperty("principals").EnumerateArray()
                    .Count(principal => principal.GetProperty("currentCaller").GetBoolean()),
                path = outputPath,
                sha256
            }));
            return 0;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            output.WriteLine("F12 principal inventory cancelled.");
            return 130;
        }
        catch (Exception exception)
        {
            if (exception is System.ServiceModel.FaultException<OrganizationServiceFault> fault)
                SaveProtectedFault(outputPath, fault);
            try { report(exception); }
            catch { try { Console.Error.WriteLine("F12 principal inventory diagnostic reporting failed."); } catch { } }
            output.WriteLine($"F12 principal inventory failed ({exception.GetType().Name}).");
            return 1;
        }
    }

    /// <summary>只接受固定受保護資料夾中的新檔名，並驗證無連結路徑與封閉的 Windows ACL。</summary>
    internal static bool TryValidateEvidencePath(string candidate, out string fullPath)
    {
        fullPath = string.Empty;
        if (!OperatingSystem.IsWindows() || !Path.IsPathFullyQualified(candidate))
            return false;
        var root = Path.GetFullPath(F12PrincipalInventoryEvidenceRoot);
        var path = Path.GetFullPath(candidate);
        if (!string.Equals(Path.GetDirectoryName(path), root, StringComparison.OrdinalIgnoreCase) ||
            !System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(path),
                @"\A(?:principals|f12-role-grant|clock-authority)-[0-9]{8}-[0-9]{6}\.json\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant))
            return false;

        var current = new DirectoryInfo(root);
        if (!current.Exists)
            return false;
        for (var item = current; item is not null; item = item.Parent)
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0)
                return false;

        var security = current.GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
        if (!security.AreAccessRulesProtected)
            return false;

        using var identity = WindowsIdentity.GetCurrent();
        var currentUser = identity.User;
        if (currentUser is null)
            return false;
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            system.Value, administrators.Value, currentUser.Value
        };
        var fullControl = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType != AccessControlType.Allow)
                continue;
            var sid = ((SecurityIdentifier)rule.IdentityReference).Value;
            if (!allowed.Contains(sid))
                return false;
            if ((rule.FileSystemRights & FileSystemRights.FullControl) == FileSystemRights.FullControl)
                fullControl.Add(sid);
        }
        if (allowed.Any(sid => !fullControl.Contains(sid)))
            return false;
        fullPath = path;
        return true;
    }

    /// <summary>限本輪受保護資料夾保存 SDK fault 原始錯誤欄位，供離線診斷而不送至一般日誌。</summary>
    private static void SaveProtectedFault(string outputPath,
        System.ServiceModel.FaultException<OrganizationServiceFault> fault)
    {
        var faultPath = Path.ChangeExtension(outputPath, ".fault.json");
        var detail = JsonSerializer.Serialize(new
        {
            exceptionType = fault.GetType().FullName,
            errorCode = fault.Detail.ErrorCode,
            message = fault.Detail.Message,
            traceText = fault.Detail.TraceText,
            timestampUtc = DateTimeOffset.UtcNow
        });
        var bytes = new System.Text.UTF8Encoding(false).GetBytes(detail + Environment.NewLine);
        using var stream = new FileStream(faultPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(bytes);
        stream.Flush(true);
    }

    /// <summary>以有界左聯結讀取啟用主體及其全部角色，不會丟棄同名但識別不同的使用者。</summary>
    /// <param name="service">本次命令獨占租約借出的組織服務。</param>
    /// <param name="ct">呼叫端管理的取消權。</param>
    /// <returns>包含完整使用者與角色列的 JSON 受限清冊。</returns>
    internal static string ReadF12PrincipalInventory(IOrganizationService service, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var organization = service.Execute(new RetrieveCurrentOrganizationRequest()) as RetrieveCurrentOrganizationResponse;
        if (organization?.Detail is not { UniqueName: "goodshepherd20" } detail ||
            detail.OrganizationId != F12PrincipalInventoryOrganizationId)
            throw new InvalidDataException("F12 principal inventory requires the approved organization identity.");

        var callerId = (service.Execute(new WhoAmIRequest()) as WhoAmIResponse)?.UserId ?? Guid.Empty;
        if (callerId == Guid.Empty)
            throw new InvalidDataException("F12 principal inventory could not verify the current caller.");

        var query = new QueryExpression("systemuser")
        {
            ColumnSet = new ColumnSet("systemuserid", "fullname", "domainname", "isdisabled", "accessmode"),
            PageInfo = new PagingInfo { PageNumber = 1, Count = F12PrincipalInventoryPageSize },
            Orders = { new OrderExpression("systemuserid", OrderType.Ascending) }
        };
        query.Criteria.AddCondition("isdisabled", ConditionOperator.Equal, false);
        var assignment = query.AddLink("systemuserroles", "systemuserid", "systemuserid", JoinOperator.LeftOuter);
        assignment.EntityAlias = "assignment";
        assignment.Columns = new ColumnSet("roleid");
        var role = assignment.AddLink("role", "roleid", "roleid", JoinOperator.LeftOuter);
        role.EntityAlias = "assignedrole";
        role.Columns = new ColumnSet("name", "roletemplateid", "businessunitid");

        var principals = new Dictionary<Guid, PrincipalRow>();
        var totalRows = 0;
        string? cookie = null;
        for (var page = 1; page <= F12PrincipalInventoryMaximumPages; page++)
        {
            ct.ThrowIfCancellationRequested();
            query.PageInfo.PageNumber = page;
            query.PageInfo.PagingCookie = cookie;
            var batch = service.RetrieveMultiple(query);
            totalRows += batch.Entities.Count;
            if (totalRows > F12PrincipalInventoryMaximumRows)
                throw new InvalidDataException("F12 principal inventory exceeded its row limit.");

            foreach (var row in batch.Entities)
            {
                var id = row.Id;
                if (id == Guid.Empty || id != row.GetAttributeValue<Guid>("systemuserid") ||
                    row.GetAttributeValue<bool?>("isdisabled") is not false)
                    throw new InvalidDataException("F12 principal inventory encountered an invalid user row.");
                if (!principals.TryGetValue(id, out var principal))
                {
                    principal = new PrincipalRow(id,
                        RequireText(row, "fullname", 256),
                        RequireText(row, "domainname", 256),
                        row.GetAttributeValue<OptionSetValue>("accessmode")?.Value,
                        id == callerId);
                    principals.Add(id, principal);
                }
                else if (principal.FullName != RequireText(row, "fullname", 256) ||
                         principal.DomainName != RequireText(row, "domainname", 256))
                    throw new InvalidDataException("F12 principal inventory observed inconsistent user identity rows.");

                var roleId = AliasValue<Guid>(row, "assignment.roleid");
                if (roleId is null)
                    continue;
                if (roleId == Guid.Empty)
                    throw new InvalidDataException("F12 principal inventory encountered an invalid role assignment.");

                var roleName = AliasReference<string>(row, "assignedrole.name");
                var roleTemplateId = AliasReference<EntityReference>(row, "assignedrole.roletemplateid")?.Id;
                var businessUnit = AliasReference<EntityReference>(row, "assignedrole.businessunitid")?.Id;
                if (string.IsNullOrWhiteSpace(roleName) ||
                    principals[id].Roles.Any(existing => existing.RoleId == roleId))
                    throw new InvalidDataException("F12 principal inventory encountered an invalid or duplicate role row.");
                principals[id].Roles.Add(new RoleRow(roleId.Value, roleName, roleTemplateId, businessUnit, true));
            }

            if (!batch.MoreRecords)
                return JsonSerializer.Serialize(new
                {
                    organization = "goodshepherd20",
                    organizationId = F12PrincipalInventoryOrganizationId,
                    observedUtc = DateTimeOffset.UtcNow,
                    currentCallerId = callerId,
                    qualification = ReadQualification(service, principals.Values, ct),
                    activePrincipalCount = principals.Count,
                    returnedJoinedRows = totalRows,
                    principals = principals.Values.OrderBy(item => item.DomainName, StringComparer.Ordinal)
                        .ThenBy(item => item.Id).Select(item => new
                        {
                            systemuserid = item.Id,
                            fullname = item.FullName,
                            domainname = item.DomainName,
                            accessmode = item.AccessMode,
                            currentCaller = item.IsCurrentCaller,
                            roles = item.Roles.OrderBy(value => value.Name, StringComparer.Ordinal)
                                .ThenBy(value => value.RoleId).Select(value => new
                                {
                                    roleid = value.RoleId,
                                    name = value.Name,
                                    roletemplateid = value.RoleTemplateId,
                                    businessunitid = value.BusinessUnitId,
                                    active = value.IsActive
                                })
                        })
                });
            if (string.IsNullOrWhiteSpace(batch.PagingCookie))
                throw new InvalidDataException("F12 principal inventory paging continuation was incomplete.");
            cookie = batch.PagingCookie;
            if (page == F12PrincipalInventoryMaximumPages)
                throw new InvalidDataException("F12 principal inventory exceeded its page limit.");
        }
        throw new InvalidDataException("F12 principal inventory did not complete its bounded query.");
    }

    /// <summary>
    /// 僅查三個專用名稱對應的啟用主體。名稱只縮小盤點範圍，不授予任何權限。
    /// 有效權限包含團隊來源，僅保留總數及與 F12 具名候選的交集。另以有界角色查詢確認
    /// 哪些既有角色實際包含該權限，並以總 privilege 數辨識單權限最小角色候選。
    /// 任何回應不完整、重複權威識別或角色數超限都中斷整份清冊。沿用外層單次租約，無跨次保留。
    /// </summary>
    private static object? ReadQualification(IOrganizationService service, IEnumerable<PrincipalRow> principals,
        CancellationToken ct)
    {
        var targets = principals.Where(item => item.DomainName.Split('\\')[^1].ToLowerInvariant()
            is "gs2f12exec" or "gs2f12op" or "gs2f12deny").ToArray();
        if (targets.Length == 0)
            return null;
        if (targets.Any(item => item.IsCurrentCaller) ||
            targets.Select(item => item.DomainName.Split('\\')[^1]).Distinct(StringComparer.OrdinalIgnoreCase).Count() != targets.Length)
            throw new InvalidDataException("F12 test principal is ambiguous or is the current caller.");

        ct.ThrowIfCancellationRequested();
        var query = new QueryExpression("privilege") { ColumnSet = new ColumnSet("name"), TopCount = 101 };
        query.Criteria.AddCondition("name", ConditionOperator.Like, "%f12%");
        var rows = service.RetrieveMultiple(query);
        if (rows.MoreRecords || rows.Entities.Count > 100 || rows.Entities.Any(row => row.Id == Guid.Empty))
            throw new InvalidDataException("F12 privilege inventory is incomplete.");
        var candidates = rows.Entities.ToDictionary(row => row.Id, row => RequireText(row, "name", 128));
        var matchingRoles = ReadF12RolePrivilegeCandidates(service, candidates, ct, out var matchingRoleIds);
        var roleAssignments = ReadF12RoleAssignments(service, matchingRoleIds, ct);
        var subjects = new List<object>();
        foreach (var target in targets)
        {
            ct.ThrowIfCancellationRequested();
            var response = service.Execute(new RetrieveUserPrivilegesRequest { UserId = target.Id });
            if (response is not RetrieveUserPrivilegesResponse { RolePrivileges: { } privileges } ||
                privileges.Length > F12PrincipalInventoryMaximumRows ||
                privileges.Any(item => item is null || item.PrivilegeId == Guid.Empty))
                throw new InvalidDataException("F12 effective privileges were not returned in full.");
            var effective = privileges.Select(item => item.PrivilegeId).ToHashSet();
            subjects.Add(new
            {
                systemuserid = target.Id,
                effectiveCount = effective.Count,
                matchingPrivilegeIds = candidates.Keys.Where(effective.Contains).Order().ToArray()
            });
        }
        return new { candidates, matchingRoles, roleAssignments, subjects };
    }

    /// <summary>
    /// 逐一讀取 goodshepherd20 安全角色的完整權限集合，只回傳包含 F12 候選權限的角色。
    /// 角色總數、頁數及每角色權限數均有硬上限，任何不完整回應或重複權限 ID 都拒絕整份結果。
    /// 方法僅送 RetrieveMultiple 與 RetrieveRolePrivilegesRoleRequest，絕不修改角色或指派。
    /// </summary>
    /// <param name="service">本次唯讀盤點獨占的組織服務。</param>
    /// <param name="candidates">已核實的 F12 privilege ID 與名稱對照。</param>
    /// <param name="ct">呼叫端管理的取消訊號。</param>
    /// <param name="matchingRoleIds">同一完整讀回中找到的 F12 角色識別。</param>
    /// <returns>包含 F12 權限的角色、其權限總數與相關權限深度。</returns>
    private static object[] ReadF12RolePrivilegeCandidates(IOrganizationService service,
        Dictionary<Guid, string> candidates, CancellationToken ct, out Guid[] matchingRoleIds)
    {
        var query = new QueryExpression("role")
        {
            ColumnSet = new ColumnSet("roleid", "name", "businessunitid"),
            PageInfo = new PagingInfo { PageNumber = 1, Count = F12RoleInventoryPageSize },
            Orders = { new OrderExpression("roleid", OrderType.Ascending) }
        };
        var roles = new List<Entity>();
        string? cookie = null;
        for (var page = 1; page <= F12RoleInventoryMaximumPages; page++)
        {
            ct.ThrowIfCancellationRequested();
            query.PageInfo.PageNumber = page;
            query.PageInfo.PagingCookie = cookie;
            var batch = service.RetrieveMultiple(query);
            if (batch.Entities.Any(row => row.Id == Guid.Empty ||
                    row.GetAttributeValue<Guid>("roleid") != row.Id) ||
                roles.Count + batch.Entities.Count > F12RoleInventoryMaximumRows)
                throw new InvalidDataException("F12 security role inventory is invalid or exceeded its row limit.");
            roles.AddRange(batch.Entities);
            if (!batch.MoreRecords)
                break;
            if (string.IsNullOrWhiteSpace(batch.PagingCookie) || page == F12RoleInventoryMaximumPages)
                throw new InvalidDataException("F12 security role inventory paging was incomplete.");
            cookie = batch.PagingCookie;
        }

        var seenRoles = new HashSet<Guid>();
        var matchingRoles = new List<object>();
        var matchingIds = new List<Guid>();
        foreach (var role in roles)
        {
            ct.ThrowIfCancellationRequested();
            if (!seenRoles.Add(role.Id) || role.GetAttributeValue<EntityReference>("businessunitid") is not
                    { LogicalName: "businessunit" } businessUnit || businessUnit.Id == Guid.Empty)
                throw new InvalidDataException("F12 security role identity was incomplete or duplicated.");

            var roleName = RequireText(role, "name", 256);
            if (service.Execute(new RetrieveRolePrivilegesRoleRequest { RoleId = role.Id }) is not
                    RetrieveRolePrivilegesRoleResponse { RolePrivileges: { } privileges } ||
                privileges.Length > F12PrincipalInventoryMaximumRows ||
                privileges.Any(item => item is null || item.PrivilegeId == Guid.Empty) ||
                privileges.Select(item => item.PrivilegeId).Distinct().Count() != privileges.Length)
                throw new InvalidDataException("F12 security role privilege readback was incomplete or duplicated.");

            var matches = privileges.Where(item => candidates.ContainsKey(item.PrivilegeId))
                .Select(item => new
                {
                    privilegeId = item.PrivilegeId,
                    name = candidates[item.PrivilegeId],
                    depth = item.Depth.ToString()
                }).OrderBy(item => item.name, StringComparer.Ordinal).ToArray();
            if (matches.Length == 0)
                continue;

            matchingIds.Add(role.Id);
            matchingRoles.Add(new
            {
                roleId = role.Id,
                name = roleName,
                businessUnitId = businessUnit.Id,
                totalPrivilegeCount = privileges.Length,
                isSinglePrivilegeRole = privileges.Length == 1 && matches.Length == 1,
                matchingPrivileges = matches
            });
        }
        matchingRoleIds = matchingIds.ToArray();
        return matchingRoles.ToArray();
    }

    /// <summary>唯讀列出每個 F12 候選角色的全部直接使用者關聯，支援失敗後核對精確回收範圍。</summary>
    private static object[] ReadF12RoleAssignments(IOrganizationService service, Guid[] roleIds,
        CancellationToken ct)
    {
        if (roleIds.Length == 0)
            return [];
        if (roleIds.Length > F12RoleInventoryMaximumRows || roleIds.Any(id => id == Guid.Empty) ||
            roleIds.Distinct().Count() != roleIds.Length)
            throw new InvalidDataException("F12 role assignment scope is invalid or exceeded its row limit.");

        var query = new QueryExpression("systemuserroles")
        {
            ColumnSet = new ColumnSet("roleid", "systemuserid"),
            PageInfo = new PagingInfo { PageNumber = 1, Count = F12RoleAssignmentPageSize },
            Orders = { new OrderExpression("roleid", OrderType.Ascending), new OrderExpression("systemuserid", OrderType.Ascending) }
        };
        query.Criteria.AddCondition("roleid", ConditionOperator.In, roleIds.Cast<object>().ToArray());
        var assignments = new List<object>();
        var seen = new HashSet<(Guid RoleId, Guid UserId)>();
        string? cookie = null;
        for (var page = 1; page <= F12RoleAssignmentMaximumPages; page++)
        {
            ct.ThrowIfCancellationRequested();
            query.PageInfo.PageNumber = page;
            query.PageInfo.PagingCookie = cookie;
            var batch = service.RetrieveMultiple(query);
            if (assignments.Count + batch.Entities.Count > F12RoleAssignmentMaximumRows)
                throw new InvalidDataException("F12 role assignment inventory exceeded its row limit.");
            foreach (var row in batch.Entities)
            {
                var roleId = ReadAssignmentReferenceId(row, "roleid", "role");
                var userId = ReadAssignmentReferenceId(row, "systemuserid", "systemuser");
                if (!roleIds.Contains(roleId) || !seen.Add((roleId, userId)))
                    throw new InvalidDataException("F12 role assignment inventory is incomplete or duplicated.");
                assignments.Add(new { roleId, systemUserId = userId });
            }
            if (!batch.MoreRecords)
                return assignments.ToArray();
            if (string.IsNullOrWhiteSpace(batch.PagingCookie) || page == F12RoleAssignmentMaximumPages)
                throw new InvalidDataException("F12 role assignment paging was incomplete.");
            cookie = batch.PagingCookie;
        }
        throw new InvalidDataException("F12 role assignment inventory did not complete.");
    }

    /// <summary>讀取 intersect 關聯的 GUID 或明確參照形狀，拒絕空值及非預期實體。</summary>
    private static Guid ReadAssignmentReferenceId(Entity row, string column, string logicalName) =>
        row.Attributes.TryGetValue(column, out var value) switch
        {
            true when value is Guid id && id != Guid.Empty => id,
            true when value is EntityReference reference && reference.LogicalName == logicalName && reference.Id != Guid.Empty => reference.Id,
            _ => throw new InvalidDataException("F12 role assignment identity was missing or malformed.")
        };

    /// <summary>取得已聯結的型別化欄位；缺值、錯型別及空主鍵均視為不完整來源。</summary>
    private static T? AliasReference<T>(Entity row, string name) where T : class
    {
        if (!row.Attributes.TryGetValue(name, out var raw))
            return null;
        return raw is AliasedValue { Value: null } ? null :
            raw is AliasedValue { Value: T value } ? value :
            throw new InvalidDataException("F12 principal inventory encountered an invalid joined value.");
    }

    /// <summary>取得外部聯結的純值識別，拒絕不可解析的 SDK 欄位形狀。</summary>
    private static T? AliasValue<T>(Entity row, string name) where T : struct
    {
        if (!row.Attributes.TryGetValue(name, out var raw))
            return null;
        return raw is AliasedValue { Value: null } ? null :
            raw is AliasedValue { Value: T value } ? value :
            throw new InvalidDataException("F12 principal inventory encountered an invalid joined value.");
    }

    /// <summary>要求非空、修剪後且有界的識別文字，避免輸出缺少主體識別的部分清冊。</summary>
    private static string RequireText(Entity row, string name, int maximumLength)
    {
        var value = row.GetAttributeValue<string>(name);
        return value is { Length: > 0 } && value.Length <= maximumLength && value == value.Trim() &&
            !value.Any(char.IsControl) ? value : throw new InvalidDataException("F12 principal inventory encountered an invalid user identity.");
    }

    private sealed class PrincipalRow(Guid id, string fullName, string domainName, int? accessMode, bool isCurrentCaller)
    {
        internal Guid Id { get; } = id;
        internal string FullName { get; } = fullName;
        internal string DomainName { get; } = domainName;
        internal int? AccessMode { get; } = accessMode;
        internal bool IsCurrentCaller { get; } = isCurrentCaller;
        internal List<RoleRow> Roles { get; } = [];
    }

    private sealed record RoleRow(Guid RoleId, string Name, Guid? RoleTemplateId, Guid? BusinessUnitId, bool IsActive);
}
