/*
檔案整體說明
目的與定位：G2-3 關懷任務清單的離線 SDK 投影測試，保護本人指派、原小組與正式業務鍵。
主要功能與流程：以合成 Entity 模擬跨年觸發週、同名對象與目前帶領關係，逐一注入跨租戶、改派、
重複主鍵、資料截斷與版本錯置，斷言整批拒絕且成功時只留下分離的值快照。
使用邊界與維護：各案例自行建立並釋放操作區域資料，沒有真實連線、共用可變狀態、背景工作或長期保留。
測試驗證查詢與投影契約，資料庫實際授權與讀回由 goodshepherd20 專用測試另驗。
*/
using Microsoft.Xrm.Sdk;
using SpeechMessageProducts.GoodShepherd.Core.CareTasks;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd2.Web.Care;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Care;

/// <summary>每個案例獨享教會與受指派者，避免測試順序掩蓋跨範圍誤讀。</summary>
public sealed class D365CareAssignedReaderTests
{
    private readonly AttendanceScope scope = new(D365CareSchemaCapability.GoodsShepherd20Organization, Guid.NewGuid());
    private readonly Guid leader = Guid.NewGuid();
    private readonly Guid node = Guid.NewGuid();
    private readonly Guid group = Guid.NewGuid();

    /// <summary>跨年第一週仍還原原星期日，兩位同名會友分開保留，修改來源不影響已發布快照。</summary>
    [Fact]
    public void Read_YearBoundaryAndSameDisplayNames_PreservesDistinctKeys()
    {
        var first = Row();
        var rows = new EntityCollection { Entities = { first, Row() } };
        var result = D365CareAssignedReader.Project(rows, scope, leader, node, 2, default);
        first["versionnumber"] = 100L;
        Assert.Equal(2, result!.Count);
        Assert.NotEqual(result[0].Key.ContactId, result[1].Key.ContactId);
        Assert.Equal(new DateTime(2025, 12, 28), result[0].Key.TriggerWeek);
        Assert.Equal(group, result[0].GroupId);
        Assert.Equal(42L, result[0].Version);
    }

    /// <summary>尾列缺欄、非正式鍵、重複及超限均不可發布前段；撤權或改派應傳回拒絕。</summary>
    [Theory]
    [InlineData("duplicate")]
    [InlineData("limit")]
    [InlineData("partial")]
    [InlineData("version")]
    [InlineData("week")]
    [InlineData("identity")]
    [InlineData("closed")]
    [InlineData("church")]
    [InlineData("assignee")]
    [InlineData("node")]
    [InlineData("leader")]
    public void Read_InvalidTail_RejectsWholeList(string fault)
    {
        var first = Row();
        var last = fault == "duplicate" ? first : Row();
        var rows = new EntityCollection { Entities = { first, last }, MoreRecords = fault == "partial" };
        switch (fault)
        {
            case "version": last.RowVersion = "43"; break;
            case "week": last["new_triggerweek"] = "2025-W53"; break;
            case "identity": last.Id = Guid.NewGuid(); break;
            case "closed": last["new_taskstatus"] = new OptionSetValue(100000002); break;
            case "church": last["new_tenantid"] = new EntityReference("account", Guid.NewGuid()); break;
            case "assignee": last["new_assigneecontactid"] = new EntityReference("contact", Guid.NewGuid()); break;
            case "node": last["new_originalgroupid"] = new EntityReference("new_pastoralnode", Guid.NewGuid()); break;
            case "leader": last.Attributes.Remove("team.new_contact_family_leader_list"); break;
        }
        IReadOnlyList<CareTaskSnapshot>? Read() =>
            D365CareAssignedReader.Project(rows, scope, leader, node, fault == "limit" ? 1 : 2, default);
        if (fault is "node" or "leader" or "assignee" or "church") Assert.Null(Read());
        else Assert.Throws<InvalidOperationException>(() => Read());
    }

    /// <summary>升級後只接受原路徑的現任領袖，缺父鍵或牧者仍具上層時不得發布。</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Read_Escalated_RequiresContinuousCurrentAssignment(int level)
    {
        var row = Row();
        row["new_escalationlevel"] = level;
        row["new_taskstatus"] = new OptionSetValue((int)CareTaskStatus.Escalated);
        row.Attributes.Remove("original.new_leadercontactid");
        row.Attributes.Remove("team.new_contact_family_leader_list");
        var current = Guid.NewGuid();
        Link("original", "area", current);
        if (level == 2)
        {
            current = Guid.NewGuid();
            Link("area", "pastor", current);
            row.Attributes.Remove("new_dueon");
        }
        var alias = level == 1 ? "area" : "pastor";
        row[alias + ".new_leadercontactid"] = new AliasedValue("new_pastoralnode", "new_leadercontactid",
            new EntityReference("contact", leader));
        var rows = new EntityCollection { Entities = { row } };
        Assert.Single(D365CareAssignedReader.Project(rows, scope, leader, current, 1, default)!);
        Assert.Null(D365CareAssignedReader.Project(rows, scope, leader, node, 1, default));
        if (level == 2)
        {
            Link("pastor", "upper", Guid.NewGuid());
            Assert.Null(D365CareAssignedReader.Project(rows, scope, leader, current, 1, default));
            row.Attributes.Remove("pastor.new_parentnodeid");
        }
        row.Attributes.Remove("original.new_parentnodeid");
        Assert.Null(D365CareAssignedReader.Project(rows, scope, leader, current, 1, default));

        void Link(string child, string parent, Guid parentId)
        {
            row[child + ".new_parentnodeid"] = new AliasedValue("new_pastoralnode", "new_parentnodeid",
                new EntityReference("new_pastoralnode", parentId));
            row[parent + ".new_pastoralnodeid"] = new AliasedValue("new_pastoralnode", "new_pastoralnodeid", parentId);
        }
    }

    /// <summary>清單不顯示已結案列；指定原任務的重送對帳才可讀同一筆終態，禁止跨任務使用。</summary>
    [Fact]
    public void Read_ClosedTask_OnlyForRequestedIdentity()
    {
        var row = Row();
        row["new_taskstatus"] = new OptionSetValue((int)CareTaskStatus.Closed);
        row.Attributes.Remove("new_dueon");
        var rows = new EntityCollection { Entities = { row } };
        var result = D365CareAssignedReader.Project(rows, scope, leader, node, 1, default, row.Id);
        Assert.Equal(CareTaskStatus.Closed, Assert.Single(result!).Status);
        Assert.Throws<InvalidOperationException>(() =>
            D365CareAssignedReader.Project(rows, scope, leader, node, 1, default, Guid.NewGuid()));
        var query = D365CareAssignedReader.Query(scope, leader, 1, row.Id);
        Assert.Equal(row.Id, query.Criteria.Conditions.Single(c => c.AttributeName == "new_caretaskid").Values.Single());
        Assert.DoesNotContain(query.Criteria.Conditions, c => c.AttributeName == "new_taskstatus");
    }

    /// <summary>以正式 Core 鍵及獨立的 List、牧養節點建立單筆可變的合成 SDK 回應。</summary>
    private Entity Row() => CreateRow(scope, leader, node, group);

    /// <summary>供交易入口測試以同一組正式範圍建立獨立任務列，不共享實體參考。</summary>
    internal static Entity CreateRow(AttendanceScope scope, Guid leader, Guid node, Guid group)
    {
        var key = new CareTaskKey(scope, Guid.NewGuid(), CareTaskReason.ConsecutiveAbsences, new DateTime(2025, 12, 28));
        var row = new Entity("new_caretask", key.GetTaskId())
        {
            RowVersion = "42",
            ["versionnumber"] = 42L,
            ["statecode"] = new OptionSetValue(0),
            ["new_tenantid"] = new EntityReference("account", scope.ChurchId),
            ["new_contactid"] = new EntityReference("contact", key.ContactId) { Name = "同名" },
            ["new_assigneecontactid"] = new EntityReference("contact", leader),
            ["new_originalgroupid"] = new EntityReference("new_pastoralnode", node),
            ["new_triggerweek"] = key.GetStorageWeek(),
            ["new_reason"] = new OptionSetValue((int)key.Reason),
            ["new_taskstatus"] = new OptionSetValue(100000000),
            ["new_escalationlevel"] = 0,
            ["createdon"] = DateTime.UnixEpoch,
            ["new_dueon"] = DateTime.UnixEpoch.AddDays(7)
        };
        row["person.contactid"] = new AliasedValue("contact", "contactid", key.ContactId);
        row["person.new_cell_list_contact"] = new AliasedValue("contact", "new_cell_list_contact", new EntityReference("list", group));
        row["team.listid"] = new AliasedValue("list", "listid", group);
        row["team.new_pastoralnodeid"] = new AliasedValue("list", "new_pastoralnodeid", new EntityReference("new_pastoralnode", node));
        row["team.new_contact_family_leader_list"] = new AliasedValue("list", "new_contact_family_leader_list", new EntityReference("contact", leader));
        row["original.new_pastoralnodeid"] = new AliasedValue("new_pastoralnode", "new_pastoralnodeid", node);
        row["original.new_leadercontactid"] = new AliasedValue("new_pastoralnode", "new_leadercontactid", new EntityReference("contact", leader));
        return row;
    }
}
