/*
檔案整體說明
目的與定位：保護 G1-6 LiveGS2 使用的 g201 臨時管理員角色指派租約。
主要功能與流程：以合成 Dataverse SDK 驗證只在指定教會 Contact 與核定 admin role 同時有效時，
建立帶本輪識別的角色指派；既有有效指派只借用、不取得刪除權；清理僅刪本輪建立且逐欄吻合的列。
使用邊界與維護：helper 僅供 LiveGS2 測試使用，呼叫端必須先持 test-env-d365.lock 並由 F12 清冊核對教會、
Contact 與角色。測試不連線 D365、不保存登入資料；每個合成 SDK 與列集合只由單一測試擁有。
失敗與驗證：錯教會、停用角色、非 admin 角色、重複或狀態不明的指派均拒絕建立／刪除；
Create 結果不明只依原 AssignmentId 查回，不能換鍵重建。合成測試斷言唯一 Create、精確 Delete 與零殘留。
*/
using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Settings;

/// <summary>保護 LiveGS2 臨時 admin 指派的範圍、原鍵恢復與精確回收契約。</summary>
public sealed class F12AdminRoleAssignmentLeaseTests
{
    /// <summary>符合清冊的 Contact 與 admin role 可建立一筆有本輪名稱的 assignment，並讀回相同正式識別。</summary>
    [Fact]
    public void Ensure_CreatesAndReadsBackOnlyThisRoundAssignment()
    {
        var fixture = new Fixture();

        var assignment = F12AdminRoleAssignmentLease.Ensure(fixture.Service.Object, fixture.ChurchId,
            fixture.ContactId, fixture.RoleId, Guid.NewGuid(), "GS2B-G16-test-123-admin");

        Assert.True(assignment.CreatedByThisRound);
        Assert.Equal(fixture.ContactId, assignment.ContactId);
        Assert.Equal(fixture.RoleId, assignment.RoleId);
        var row = Assert.Single(fixture.Assignments);
        Assert.Equal(assignment.AssignmentId, row.Id);
        Assert.Equal(assignment.Name, row.GetAttributeValue<string>("new_name"));
        Assert.Equal(fixture.ContactId, row.GetAttributeValue<EntityReference>("new_contactid")!.Id);
        Assert.Equal(fixture.RoleId, row.GetAttributeValue<EntityReference>("new_roleid")!.Id);
        Assert.Equal(1, fixture.CreateCount);
    }

    /// <summary>已存在的有效 assignment 可供本輪讀取，但該列不會被標成自有或由測試刪除。</summary>
    [Fact]
    public void Ensure_ReusesExistingAssignmentWithoutClaimingCleanupOwnership()
    {
        var fixture = new Fixture();
        fixture.AddAssignment("existing-admin-assignment");

        var assignment = F12AdminRoleAssignmentLease.Ensure(fixture.Service.Object, fixture.ChurchId,
            fixture.ContactId, fixture.RoleId, Guid.NewGuid(), "GS2B-G16-test-123-admin");

        Assert.False(assignment.CreatedByThisRound);
        Assert.Single(fixture.Assignments);
        Assert.Equal(0, fixture.CreateCount);
        F12AdminRoleAssignmentLease.Cleanup(fixture.Service.Object, assignment);
        Assert.Single(fixture.Assignments);
        Assert.Equal(0, fixture.DeleteCount);
    }

    /// <summary>清理只刪除本輪記錄的 assignment 主鍵、Contact、Role、名稱與啟用狀態全數相符的列。</summary>
    [Fact]
    public void Cleanup_DeletesExactOwnedRowAndPreservesChangedRow()
    {
        var fixture = new Fixture();
        var assignment = F12AdminRoleAssignmentLease.Ensure(fixture.Service.Object, fixture.ChurchId,
            fixture.ContactId, fixture.RoleId, Guid.NewGuid(), "GS2B-G16-test-123-admin");

        F12AdminRoleAssignmentLease.Cleanup(fixture.Service.Object, assignment);

        Assert.Empty(fixture.Assignments);
        Assert.Equal(1, fixture.DeleteCount);

        var changed = F12AdminRoleAssignmentLease.Ensure(fixture.Service.Object, fixture.ChurchId,
            fixture.ContactId, fixture.RoleId, Guid.NewGuid(), "GS2B-G16-test-456-admin");
        var changedRow = fixture.Assignments.Single(row => row.Id == changed.AssignmentId);
        changedRow["new_name"] = "changed-by-other-operation";

        Assert.Throws<InvalidOperationException>(() =>
            F12AdminRoleAssignmentLease.Cleanup(fixture.Service.Object, changed));
        Assert.Contains(fixture.Assignments, row => row.Id == changed.AssignmentId);
    }

    /// <summary>不符教會、角色狀態或 admin 標記時，在 Create 前拒絕並保持資料列集合原樣。</summary>
    [Theory]
    [InlineData("foreign-contact")]
    [InlineData("disabled-role")]
    [InlineData("non-admin-role")]
    public void Ensure_RejectsInvalidAuthorityBeforeCreate(string scenario)
    {
        var fixture = new Fixture(scenario);

        Assert.Throws<InvalidOperationException>(() => F12AdminRoleAssignmentLease.Ensure(
            fixture.Service.Object, fixture.ChurchId, fixture.ContactId, fixture.RoleId, Guid.NewGuid(),
            "GS2B-G16-test-123-admin"));

        Assert.Empty(fixture.Assignments);
        Assert.Equal(0, fixture.CreateCount);
    }

    /// <summary>每個案例持有獨立的 account、Contact、role 與 assignment 集合，並模擬 SDK 請求的實際 CRUD 效果。</summary>
    private sealed class Fixture
    {
        private readonly List<Entity> rows = [];

        /// <summary>使用有效測試資料或明確錯誤向量建立合成 SDK。</summary>
        internal Fixture(string scenario = "valid")
        {
            ChurchId = Guid.NewGuid();
            ContactId = Guid.NewGuid();
            RoleId = Guid.NewGuid();
            var contactChurch = scenario == "foreign-contact" ? Guid.NewGuid() : ChurchId;
            rows.Add(new Entity("contact", ContactId)
            {
                ["parentcustomerid"] = new EntityReference("account", contactChurch),
                ["statecode"] = new OptionSetValue(0)
            });
            rows.Add(new Entity("new_role", RoleId)
            {
                ["new_code"] = "admin",
                ["new_isadmin"] = new OptionSetValue(scenario == "non-admin-role" ? 100000000 : 100000001),
                ["new_tenantid"] = new EntityReference("account", ChurchId),
                ["statecode"] = new OptionSetValue(scenario == "disabled-role" ? 1 : 0)
            });
            rows.Add(new Entity("account", ChurchId)
            {
                ["new_tenantcode"] = "g201",
                ["new_product"] = "GoodShepherd2",
                ["new_istenant"] = new OptionSetValue(100000001),
                ["new_istesttenant"] = new OptionSetValue(100000001),
                ["statecode"] = new OptionSetValue(0)
            });

            Service = new Mock<IOrganizationService>(MockBehavior.Strict);
            Service.Setup(sdk => sdk.Retrieve(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<ColumnSet>()))
                .Returns<string, Guid, ColumnSet>((logicalName, id, _) =>
                    rows.SingleOrDefault(row => row.LogicalName == logicalName && row.Id == id) ??
                    throw new InvalidOperationException("合成 SDK 找不到指定 Primary ID。"));
            Service.Setup(sdk => sdk.RetrieveMultiple(It.IsAny<QueryBase>()))
                .Returns<QueryBase>(query => ReadRows(Assert.IsType<QueryExpression>(query)));
            Service.Setup(sdk => sdk.Execute(It.IsAny<OrganizationRequest>()))
                .Returns<OrganizationRequest>(Execute);
        }

        /// <summary>本案例的唯一 church、Contact 與 role 識別。</summary>
        internal Guid ChurchId { get; }

        /// <summary>本案例 F12 操作者 Contact。</summary>
        internal Guid ContactId { get; }

        /// <summary>本案例核定 admin role。</summary>
        internal Guid RoleId { get; }

        /// <summary>只提供給測試的合成 SDK。</summary>
        internal Mock<IOrganizationService> Service { get; }

        /// <summary>目前的 assignment 列投影。</summary>
        internal Entity[] Assignments => rows.Where(row => row.LogicalName == "new_roleassignment").ToArray();

        /// <summary>本案例已執行的 Create 數量。</summary>
        internal int CreateCount { get; private set; }

        /// <summary>本案例已執行的 Delete 數量。</summary>
        internal int DeleteCount { get; private set; }

        /// <summary>建立一筆既有角色指派，供不自有與清理隔離測試使用。</summary>
        internal Entity AddAssignment(string name)
        {
            var assignment = Assignment(Guid.NewGuid(), name, ContactId, RoleId);
            rows.Add(assignment);
            return assignment;
        }

        /// <summary>依 QueryExpression 的 entity、主鍵及等值條件回覆有界列集合。</summary>
        private EntityCollection ReadRows(QueryExpression query)
        {
            IEnumerable<Entity> result = rows.Where(row => row.LogicalName == query.EntityName);
            foreach (var condition in query.Criteria.Conditions)
            {
                if (condition.Operator != ConditionOperator.Equal || condition.Values.Count != 1)
                    throw new InvalidOperationException("合成 SDK 不接受未預期的查詢條件。");
                var expected = condition.Values[0];
                result = result.Where(row => Matches(row, condition.AttributeName, expected));
            }
            var selected = result.Take(query.TopCount ?? int.MaxValue).ToArray();
            return new EntityCollection(selected);
        }

        /// <summary>只執行測試所需的 Create 與 Delete，不允許未知 D365 操作。</summary>
        private OrganizationResponse Execute(OrganizationRequest request) => request switch
        {
            CreateRequest { Target: { LogicalName: "new_roleassignment" } target } => Create(target),
            DeleteRequest { Target: { LogicalName: "new_roleassignment", Id: var id } } => Delete(id),
            _ => throw new InvalidOperationException("合成 SDK 收到未預期的寫入要求。")
        };

        /// <summary>模擬正式 assignment Create 並回報同一 D365 主鍵。</summary>
        private CreateResponse Create(Entity target)
        {
            CreateCount++;
            rows.Add(target);
            return new CreateResponse { Results = new ParameterCollection { ["id"] = target.Id } };
        }

        /// <summary>模擬按精確 assignment 主鍵刪除列。</summary>
        private DeleteResponse Delete(Guid id)
        {
            DeleteCount++;
            rows.RemoveAll(row => row.LogicalName == "new_roleassignment" && row.Id == id);
            return new DeleteResponse();
        }

        /// <summary>以型別和值均吻合的方式比較 SDK Lookup、Choice 與純值欄位。</summary>
        private static bool Matches(Entity row, string field, object expected)
        {
            if (field == "new_roleassignmentid" && expected is Guid assignmentId)
                return row.LogicalName == "new_roleassignment" && row.Id == assignmentId;
            if (!row.Attributes.TryGetValue(field, out var actual))
                return false;
            return (actual, expected) switch
            {
                (EntityReference reference, Guid id) => reference.Id == id,
                (OptionSetValue option, int value) => option.Value == value,
                _ => Equals(actual, expected)
            };
        }

        /// <summary>建立合成 assignment 欄位，與正式 roleassignment logical names 一致。</summary>
        private static Entity Assignment(Guid id, string name, Guid contactId, Guid roleId) =>
            new("new_roleassignment", id)
            {
                ["new_name"] = name,
                ["new_contactid"] = new EntityReference("contact", contactId),
                ["new_roleid"] = new EntityReference("new_role", roleId),
                ["statecode"] = new OptionSetValue(0)
            };
    }
}

/// <summary>只供 g201 LiveGS2 使用的短期 admin assignment；不擁有既有列的刪除權。</summary>
internal sealed record F12AdminRoleAssignmentLease(Guid AssignmentId, Guid ContactId, Guid RoleId,
    string Name, bool CreatedByThisRound)
{
    /// <summary>以 D365 權威欄位重驗後，才可建立或回收 F12 角色指派。</summary>
    internal static F12AdminRoleAssignmentLease Ensure(IOrganizationService service, Guid churchId,
        Guid contactId, Guid roleId, Guid assignmentId, string name)
    {
        ArgumentNullException.ThrowIfNull(service);
        if (churchId == Guid.Empty || contactId == Guid.Empty || roleId == Guid.Empty || assignmentId == Guid.Empty ||
            name is not { Length: >= 20 and <= 180 } || !name.StartsWith("GS2B-G16-", StringComparison.Ordinal) ||
            name.Any(character => char.IsWhiteSpace(character) || char.IsControl(character)))
            throw new ArgumentException("g201 admin assignment intent is invalid.");

        var account = service.Retrieve("account", churchId,
            new ColumnSet("new_tenantcode", "new_product", "new_istenant", "new_istesttenant", "statecode"));
        if (account is not { LogicalName: "account" } || account.Id != churchId ||
            account.GetAttributeValue<string>("new_tenantcode") != "g201" ||
            account.GetAttributeValue<string>("new_product") != "GoodShepherd2" ||
            account.GetAttributeValue<OptionSetValue>("new_istenant") is not { Value: 100000001 } ||
            account.GetAttributeValue<OptionSetValue>("new_istesttenant") is not { Value: 100000001 } ||
            account.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 })
            throw new InvalidOperationException("g201 is not the active GoodShepherd2 F12 test church.");

        var contact = service.Retrieve("contact", contactId, new ColumnSet("parentcustomerid", "statecode"));
        if (contact is not { LogicalName: "contact" } || contact.Id != contactId ||
            contact.GetAttributeValue<EntityReference>("parentcustomerid") is not
                { LogicalName: "account", Id: var owner } || owner != churchId ||
            contact.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 })
            throw new InvalidOperationException("g201 F12 Contact is not active in the authorized test church.");

        var role = service.Retrieve("new_role", roleId,
            new ColumnSet("new_code", "new_isadmin", "new_tenantid", "statecode"));
        if (role is not { LogicalName: "new_role" } || role.Id != roleId ||
            role.GetAttributeValue<string>("new_code") != "admin" ||
            role.GetAttributeValue<OptionSetValue>("new_isadmin") is not { Value: 100000001 } ||
            role.GetAttributeValue<EntityReference>("new_tenantid") is not
                { LogicalName: "account", Id: var roleOwner } || roleOwner != churchId ||
            role.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 })
            throw new InvalidOperationException("The g201 role is not the active administrator role.");

        var existingRows = ReadAssignments(service, contactId, roleId);
        if (existingRows.Count == 1)
        {
            var existing = existingRows[0];
            if (existing.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
                existing.GetAttributeValue<EntityReference>("new_contactid") is not
                    { LogicalName: "contact", Id: var assignedContact } || assignedContact != contactId ||
                existing.GetAttributeValue<EntityReference>("new_roleid") is not
                    { LogicalName: "new_role", Id: var assignedRole } || assignedRole != roleId)
                throw new InvalidOperationException("The existing g201 admin assignment is inactive or inconsistent.");
            return new F12AdminRoleAssignmentLease(existing.Id, contactId, roleId,
                existing.GetAttributeValue<string>("new_name") ?? string.Empty, false);
        }
        if (existingRows.Count != 0)
            throw new InvalidOperationException("The g201 F12 Contact has duplicate admin assignment rows.");

        var candidate = new Entity("new_roleassignment", assignmentId)
        {
            ["new_name"] = name,
            ["new_contactid"] = new EntityReference("contact", contactId),
            ["new_roleid"] = new EntityReference("new_role", roleId),
            ["statecode"] = new OptionSetValue(0)
        };
        try
        {
            var response = service.Execute(new CreateRequest { Target = candidate });
            if (response is not CreateResponse create ||
                create.Results.TryGetValue("id", out var createdId) && createdId is Guid returnedId && returnedId != assignmentId)
                throw new InvalidOperationException("D365 did not confirm the temporary g201 admin assignment key.");
        }
        catch (Exception createFailure) when (createFailure is not OperationCanceledException)
        {
            Entity? recovered;
            try
            {
                recovered = ReadById(service, assignmentId);
            }
            catch (Exception readFailure)
            {
                throw new InvalidOperationException("The temporary g201 admin assignment result is unknown; preserve its original intent.",
                    new AggregateException(createFailure, readFailure));
            }
            if (!MatchesOwnedAssignment(recovered, assignmentId, contactId, roleId, name))
                throw new InvalidOperationException("The temporary g201 admin assignment result is unknown; preserve its original intent.",
                    createFailure);
        }

        var confirmed = ReadById(service, assignmentId);
        if (!MatchesOwnedAssignment(confirmed, assignmentId, contactId, roleId, name))
            throw new InvalidOperationException("The temporary g201 admin assignment was not read back by its original key.");
        return new F12AdminRoleAssignmentLease(assignmentId, contactId, roleId, name, true);
    }

    /// <summary>只刪本輪建立且所有權欄位及狀態仍完全吻合的指派。</summary>
    internal static void Cleanup(IOrganizationService service, F12AdminRoleAssignmentLease lease)
    {
        ArgumentNullException.ThrowIfNull(service);
        if (!lease.CreatedByThisRound)
            return;

        var existing = ReadById(service, lease.AssignmentId);
        if (existing is null)
            return;
        if (!MatchesOwnedAssignment(existing, lease.AssignmentId, lease.ContactId, lease.RoleId, lease.Name))
            throw new InvalidOperationException("The g201 admin assignment no longer matches this round and was preserved.");

        service.Execute(new DeleteRequest { Target = new EntityReference("new_roleassignment", lease.AssignmentId) });
        if (ReadById(service, lease.AssignmentId) is not null)
            throw new InvalidOperationException("The temporary g201 admin assignment remains after exact deletion.");
    }

    /// <summary>依 Contact 與 Role 的正式鍵投影最多兩列，拒絕截斷、錯表或重複。</summary>
    private static DataCollection<Entity> ReadAssignments(IOrganizationService service, Guid contactId, Guid roleId)
    {
        var query = new QueryExpression("new_roleassignment")
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_name", "new_contactid", "new_roleid", "statecode")
        };
        query.Criteria.AddCondition("new_contactid", ConditionOperator.Equal, contactId);
        query.Criteria.AddCondition("new_roleid", ConditionOperator.Equal, roleId);
        var result = service.RetrieveMultiple(query);
        if (result is null || result.MoreRecords || result.Entities.Count > 1 ||
            result.Entities.Any(row => row is not { LogicalName: "new_roleassignment" } || row.Id == Guid.Empty))
            throw new InvalidOperationException("The g201 admin assignment lookup is incomplete or duplicated.");
        return result.Entities;
    }

    /// <summary>依預先保存的正式主鍵讀回原列，供未知 Create 與精確刪除續辦。</summary>
    private static Entity? ReadById(IOrganizationService service, Guid assignmentId)
    {
        var query = new QueryExpression("new_roleassignment")
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_name", "new_contactid", "new_roleid", "statecode")
        };
        query.Criteria.AddCondition("new_roleassignmentid", ConditionOperator.Equal, assignmentId);
        var result = service.RetrieveMultiple(query);
        if (result is null || result.MoreRecords || result.Entities.Count > 1 ||
            result.Entities.Any(row => row is not { LogicalName: "new_roleassignment" } || row.Id == Guid.Empty))
            throw new InvalidOperationException("The original g201 admin assignment readback is incomplete.");
        return result.Entities.SingleOrDefault();
    }

    /// <summary>同時核對本輪 ID、名稱、F12 Contact、核定 Role 及啟用狀態。</summary>
    private static bool MatchesOwnedAssignment(Entity? row, Guid assignmentId, Guid contactId, Guid roleId, string name) =>
        row is { LogicalName: "new_roleassignment", Id: var id } && id == assignmentId &&
        row.GetAttributeValue<string>("new_name") == name &&
        row.GetAttributeValue<EntityReference>("new_contactid") is { LogicalName: "contact", Id: var assignedContact } &&
        assignedContact == contactId &&
        row.GetAttributeValue<EntityReference>("new_roleid") is { LogicalName: "new_role", Id: var assignedRole } &&
        assignedRole == roleId && row.GetAttributeValue<OptionSetValue>("statecode") is { Value: 0 };
}
