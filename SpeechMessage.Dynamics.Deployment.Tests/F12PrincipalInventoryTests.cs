/*
 * 檔案整體說明
 *
 * 目的與定位：保護 F12 首次註冊前的唯讀測試主體盤點入口，避免跨組織查詢、漏列角色或意外寫入。
 * 主要流程：以合成組織服務回傳 goodshepherd20 身分、目前連線者、同名不同 GUID 使用者、多角色聯結、
 * F12 權限候選及安全角色 privilege 清單，透過部署器唯讀查詢核心驗證主體與最小角色候選輸出。
 * 信任與隔離：替身只存在單一測例，不共用使用者或組織狀態。顯示名稱重複時依 systemuserid 保留兩筆，
 * 並將 WhoAmI 使用者標記為 currentCaller。錯組織及錯參數必須在資料輸出或連線前拒絕。
 * 故障注入與決定性斷言：寫入 API 一律擲出；測試還注入錯複本、重複角色聯結、續頁、有效權限或角色權限回應遺失。
 * 斷言涵蓋精確組織、欄位、關聯、租約只回收一次、來源不完整時不發布部分清冊，以及無寫入呼叫。
 * 所有替身均為記憶體物件，測例結束即由 GC 回收，沒有外部連線或清理資料列。
 */
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Organization;
using Microsoft.Xrm.Sdk.Query;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests;

/// <summary>用合成 SDK 驗證 F12 主體盤點的組織、身分、角色與唯讀契約。</summary>
public sealed class F12PrincipalInventoryTests
{
    private static readonly Guid Caller = new("22222222-2222-4222-8222-222222222222");
    private static readonly Guid First = Caller;
    private static readonly Guid Second = new("33333333-3333-4333-8333-333333333333");
    private static readonly Guid Third = new("66666666-6666-4666-8666-666666666666");
    private static readonly Guid MemberRole = new("44444444-4444-4444-8444-444444444444");
    private static readonly Guid OperatorRole = new("55555555-5555-4555-8555-555555555555");
    private static readonly Guid F12ReadPrivilege = new("77777777-7777-4777-8777-777777777777");
    private static readonly Guid BusinessUnit = new("88888888-8888-4888-8888-888888888888");
    private static readonly string[] ExpectedColumns =
        ["accessmode", "domainname", "fullname", "isdisabled", "systemuserid"];
    private static readonly string[] ExpectedRoleColumns = ["businessunitid", "name", "roleid"];

    /// <summary>相同顯示名稱的不同主體均保留，呼叫者標記正確，全部角色聯結存在且租約恰好歸還。</summary>
    [Fact]
    public void Inventory_PreservesDistinctPrincipalsAndAllAssignedRoles()
    {
        var service = new PrincipalService();
        var inventory = DeploymentCli.ReadF12PrincipalInventory(service, default);

        using var document = JsonDocument.Parse(inventory);
        var root = document.RootElement;
        var users = root.GetProperty("principals").EnumerateArray().ToArray();
        Assert.Equal(2, users.Length);
        Assert.Contains(users, user => user.GetProperty("systemuserid").GetGuid() == First);
        Assert.Contains(users, user => user.GetProperty("systemuserid").GetGuid() == Second);
        Assert.All(users.Where(user => user.GetProperty("fullname").GetString() == "測試主體"),
            user => Assert.StartsWith("GS2TEST\\", user.GetProperty("domainname").GetString(), StringComparison.Ordinal));
        var caller = Assert.Single(users.Where(user => user.GetProperty("systemuserid").GetGuid() == First));
        Assert.True(caller.GetProperty("currentCaller").GetBoolean());
        Assert.Equal(2, caller.GetProperty("roles").GetArrayLength());
        Assert.Equal(1, users.Count(user => user.GetProperty("currentCaller").GetBoolean()));
        Assert.Equal(1, service.QueryPages);
        Assert.Equal(0, service.WriteCalls);
    }

    /// <summary>額外旗標及非核定複本在 SDK 租約建立前拒絕。</summary>
    [Theory]
    [InlineData("construction", false)]
    [InlineData("goodshepherd20", true)]
    public void Inventory_RejectsOutOfScopeTargetOrOptions(string organization, bool extraOption)
    {
        var service = new PrincipalService();
        var connector = new PrincipalConnector(service);
        using var output = new StringWriter();
        var args = new[] { "inspect-f12-principals", "--org", organization, "--output", "C:\\outside\\principals.json" };
        if (extraOption)
            args = [.. args, "--apply"];

        Assert.Equal(2, DeploymentCli.Run(args, connector, output, _ => { }));
        Assert.Equal(0, connector.Calls);
        Assert.Equal(0, service.QueryPages);
        Assert.DoesNotContain("systemuserid", output.ToString(), StringComparison.Ordinal);
    }

    /// <summary>錯誤的複本唯一識別或重複使用者角色列都不得輸出部分主體資料。</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Inventory_RejectsInvalidOrganizationOrDuplicateRole(bool wrongCopy, bool duplicateRole)
    {
        var service = new PrincipalService { WrongCopy = wrongCopy, DuplicateRole = duplicateRole };

        Assert.Throws<InvalidDataException>(() => DeploymentCli.ReadF12PrincipalInventory(service, default));
        Assert.Equal(wrongCopy ? 0 : 1, service.QueryPages);
        Assert.Equal(0, service.WriteCalls);
    }

    /// <summary>來源宣告續頁時，清冊必須讀完後才輸出，且保留第二頁不同主體。</summary>
    [Fact]
    public void Inventory_FollowsPagingCookieBeforePublishing()
    {
        var service = new PrincipalService { MoreRecords = true };
        var inventory = DeploymentCli.ReadF12PrincipalInventory(service, default);
        using var document = JsonDocument.Parse(inventory);
        Assert.Equal(3, document.RootElement.GetProperty("principals").GetArrayLength());
        Assert.Equal(2, service.QueryPages);
        Assert.Equal("cursor-1", service.LastCookie);
    }

    /// <summary>專用主體即使只有繼承權限也必須列計，缺回應不可誤作零權限。替身拒絕所有寫入。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Inventory_RequiresEffectivePrivilegeReadbackForTestIdentity(bool missing)
    {
        var service = new PrincipalService { TestSubject = true, MissingPrivileges = missing };
        if (missing)
            Assert.Throws<InvalidDataException>(() => DeploymentCli.ReadF12PrincipalInventory(service, default));
        else
        {
            using var result = JsonDocument.Parse(DeploymentCli.ReadF12PrincipalInventory(service, default));
            var evidence = result.RootElement.GetProperty("qualification");
            var subject = Assert.Single(evidence.GetProperty("subjects").EnumerateArray());
            Assert.Equal(Second, subject.GetProperty("systemuserid").GetGuid());
            Assert.Equal(1, subject.GetProperty("effectiveCount").GetInt32());
            Assert.Equal(F12ReadPrivilege, Assert.Single(subject.GetProperty("matchingPrivilegeIds").EnumerateArray()).GetGuid());
            var matchingRole = Assert.Single(evidence.GetProperty("matchingRoles").EnumerateArray());
            Assert.Equal(OperatorRole, matchingRole.GetProperty("roleId").GetGuid());
            Assert.Equal(1, matchingRole.GetProperty("totalPrivilegeCount").GetInt32());
            Assert.True(matchingRole.GetProperty("isSinglePrivilegeRole").GetBoolean());
            Assert.Equal("Global", Assert.Single(matchingRole.GetProperty("matchingPrivileges").EnumerateArray())
                .GetProperty("depth").GetString());
            var assignment = Assert.Single(evidence.GetProperty("roleAssignments").EnumerateArray());
            Assert.Equal(OperatorRole, assignment.GetProperty("roleId").GetGuid());
            Assert.Equal(Second, assignment.GetProperty("systemUserId").GetGuid());
        }
        Assert.Equal(0, service.WriteCalls);
    }

    /// <summary>任一角色的權限清冊缺失時拒絕發布可能不完整的最小角色結論。</summary>
    [Fact]
    public void Inventory_RejectsMissingRolePrivilegeReadback()
    {
        var service = new PrincipalService { TestSubject = true, MissingRolePrivileges = true };

        Assert.Throws<InvalidDataException>(() => DeploymentCli.ReadF12PrincipalInventory(service, default));
        Assert.Equal(0, service.WriteCalls);
    }

    /// <summary>每次測例各自擁有合成服務，租約關閉時只增加一次回收計數。</summary>
    private sealed class PrincipalConnector(PrincipalService service) : IOrganizationConnector
    {
        internal int Calls { get; private set; }
        internal int Returns { get; private set; }

        /// <summary>借出只屬本測例的記憶體 SDK 服務。</summary>
        public OrganizationLease Connect(string name)
        {
            Assert.Equal("goodshepherd20", name);
            Calls++;
            return new OrganizationLease(service, () => Returns++);
        }
    }

    /// <summary>只支援固定組織核身與主體／角色唯讀聯結，所有資料寫入均拒絕。</summary>
    private sealed class PrincipalService : IOrganizationService
    {
        internal bool TestSubject { get; init; }
        internal bool MissingPrivileges { get; init; }
        internal bool MissingRolePrivileges { get; init; }
        internal bool WrongCopy { get; init; }
        internal bool DuplicateRole { get; init; }
        internal bool MoreRecords { get; init; }
        internal int QueryPages { get; private set; }
        internal int WriteCalls { get; private set; }
        internal int RolePrivilegeReads { get; private set; }
        internal string? LastCookie { get; private set; }

        /// <summary>只接受組織、連線者與指定測試主體的有效權限查詢。</summary>
        public OrganizationResponse Execute(OrganizationRequest request)
        {
            if (request is RetrieveCurrentOrganizationRequest)
                return new RetrieveCurrentOrganizationResponse
                {
                    Results =
                    {
                        ["Detail"] = new OrganizationDetail
                        {
                            UniqueName = "goodshepherd20",
                            OrganizationId = WrongCopy ? Guid.NewGuid() :
                                new Guid("ec4d281b-bbe7-f111-8cce-00155d007916")
                        }
                    }
                };
            if (request is WhoAmIRequest)
                return new WhoAmIResponse { Results = { ["UserId"] = Caller } };
            if (TestSubject && request is RetrieveUserPrivilegesRequest privileges)
            {
                Assert.Equal(Second, privileges.UserId);
                var response = new RetrieveUserPrivilegesResponse();
                if (!MissingPrivileges)
                    response.Results["RolePrivileges"] = new[]
                    {
                        new RolePrivilege { PrivilegeId = F12ReadPrivilege, Depth = PrivilegeDepth.Global }
                    };
                return response;
            }
            if (TestSubject && request is RetrieveRolePrivilegesRoleRequest roleRequest)
            {
                RolePrivilegeReads++;
                if (MissingRolePrivileges && roleRequest.RoleId == OperatorRole)
                    return new RetrieveRolePrivilegesRoleResponse();
                var response = new RetrieveRolePrivilegesRoleResponse();
                response.Results["RolePrivileges"] = roleRequest.RoleId == OperatorRole
                    ? new RolePrivilege[]
                    {
                        new() { PrivilegeId = F12ReadPrivilege, Depth = PrivilegeDepth.Global }
                    }
                    : Array.Empty<RolePrivilege>();
                return response;
            }
            throw new InvalidOperationException("Unexpected SDK request.");
        }

        /// <summary>核對固定最小欄位與角色關聯，分頁 cookie 只在合成的第二頁使用。</summary>
        public EntityCollection RetrieveMultiple(QueryBase query)
        {
            if (TestSubject && query is QueryExpression { EntityName: "privilege" } filter)
            {
                Assert.Equal("%f12%", Assert.Single(Assert.Single(filter.Criteria.Conditions).Values));
                return new EntityCollection([new Entity("privilege", F12ReadPrivilege) { ["name"] = "prvReadnew_f12execute" }]);
            }
            if (TestSubject && query is QueryExpression { EntityName: "role" } roleQuery)
            {
                Assert.Equal(ExpectedRoleColumns, roleQuery.ColumnSet.Columns.Order(StringComparer.Ordinal));
                Assert.Equal(100, roleQuery.PageInfo.Count);
                return new EntityCollection(
                [
                    SecurityRole(MemberRole, "一般測試角色"),
                    SecurityRole(OperatorRole, "F12 單權限角色")
                ]);
            }
            if (TestSubject && query is QueryExpression { EntityName: "systemuserroles" } roleAssignmentQuery)
            {
                Assert.Equal(2, roleAssignmentQuery.ColumnSet.Columns.Count);
                Assert.Contains(roleAssignmentQuery.Criteria.Conditions, condition =>
                    condition.AttributeName == "roleid" && condition.Operator == ConditionOperator.In &&
                    condition.Values.Contains(OperatorRole));
                return new EntityCollection([
                    new Entity("systemuserroles")
                    {
                        ["roleid"] = OperatorRole,
                        ["systemuserid"] = Second
                    }
                ]);
            }
            QueryPages++;
            var read = Assert.IsType<QueryExpression>(query);
            Assert.Equal("systemuser", read.EntityName);
            Assert.Equal(ExpectedColumns, read.ColumnSet.Columns.Order(StringComparer.Ordinal));
            Assert.Contains(read.Criteria.Conditions, condition =>
                condition.AttributeName == "isdisabled" && condition.Operator == ConditionOperator.Equal &&
                condition.Values.SingleOrDefault() is false);
            var assignment = Assert.Single(read.LinkEntities);
            Assert.Equal("systemuserroles", assignment.LinkToEntityName);
            var role = Assert.Single(assignment.LinkEntities);
            Assert.Equal("role", role.LinkToEntityName);
            Assert.Equal(500, read.PageInfo.Count);

            LastCookie = read.PageInfo.PagingCookie;
            if (QueryPages == 1)
            {
                var rows = new System.Collections.Generic.List<Entity>
                {
                    JoinPrincipal(First, "測試主體", "GS2TEST\\member", MemberRole, "F12 測試執行者"),
                    JoinPrincipal(First, "測試主體", "GS2TEST\\member", OperatorRole, "F12 測試操作者"),
                    JoinPrincipal(Second, "測試主體", TestSubject ? "GS2TEST\\gs2f12deny" : "GS2TEST\\operator", MemberRole, "F12 測試拒絕者")
                };
                if (DuplicateRole)
                    rows.Add(JoinPrincipal(First, "測試主體", "GS2TEST\\member", MemberRole, "重複指派"));
                return new EntityCollection(rows)
                {
                    MoreRecords = MoreRecords,
                    PagingCookie = MoreRecords ? "cursor-1" : null
                };
            }

            Assert.Equal(2, read.PageInfo.PageNumber);
            Assert.Equal("cursor-1", read.PageInfo.PagingCookie);
            return new EntityCollection([
                JoinPrincipal(Third, "另一測試主體", "GS2TEST\\third", MemberRole, "F12 測試第三主體")
            ]);
        }

        /// <summary>拒絕未預期的 Retrieve，避免替身替查詢契約背書。</summary>
        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet) =>
            throw new InvalidOperationException("Unexpected SDK read.");

        /// <summary>此唯讀盤點不得建立資料。</summary>
        public Guid Create(Entity entity) { WriteCalls++; throw new InvalidOperationException("Read-only inventory."); }
        /// <summary>此唯讀盤點不得更新資料。</summary>
        public void Update(Entity entity) { WriteCalls++; throw new InvalidOperationException("Read-only inventory."); }
        /// <summary>此唯讀盤點不得刪除資料。</summary>
        public void Delete(string entityName, Guid id) { WriteCalls++; throw new InvalidOperationException("Read-only inventory."); }
        /// <summary>此唯讀盤點不得新增關聯。</summary>
        public void Associate(string entityName, Guid id, Relationship relationship, EntityReferenceCollection relatedEntities)
        { WriteCalls++; throw new InvalidOperationException("Read-only inventory."); }
        /// <summary>此唯讀盤點不得移除關聯。</summary>
        public void Disassociate(string entityName, Guid id, Relationship relationship, EntityReferenceCollection relatedEntities)
        { WriteCalls++; throw new InvalidOperationException("Read-only inventory."); }

        /// <summary>建立帶有正式 SDK 聯結別名的測試使用者列。</summary>
        private static Entity JoinPrincipal(Guid id, string fullName, string domainName,
            Guid roleId, string roleName)
        {
            var row = new Entity("systemuser", id)
            {
                ["systemuserid"] = id,
                ["fullname"] = fullName,
                ["domainname"] = domainName,
                ["isdisabled"] = false,
                ["accessmode"] = new OptionSetValue(0),
                ["assignment.roleid"] = new AliasedValue("systemuserroles", "roleid", roleId),
                ["assignedrole.name"] = new AliasedValue("role", "name", roleName),

                ["assignedrole.roletemplateid"] = new AliasedValue("role", "roletemplateid",
                    new EntityReference("roletemplate", Guid.NewGuid())),
                ["assignedrole.businessunitid"] = new AliasedValue("role", "businessunitid",
                    new EntityReference("businessunit", Guid.NewGuid()))
            };
            return row;
        }

        /// <summary>建立一列含穩定角色與業務單位識別的唯讀安全角色來源。</summary>
        private static Entity SecurityRole(Guid id, string name) => new("role", id)
        {
            ["roleid"] = id,
            ["name"] = name,
            ["businessunitid"] = new EntityReference("businessunit", BusinessUnit)
        };
    }
}
