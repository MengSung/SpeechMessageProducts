/*
檔案整體說明
目的與定位：G2-3 F4 後續工作來源的離線契約測試，保護耐久事件、CareTask 與正式出席間的同案關聯。
主要功能與流程：以既有合成 SDK Entity 建立唯一任務與相鄰牧養節點，注入重複／跨教會列、斷鏈、取消、
錯置任務及出席主體錯誤，斷言缺少唯一原任務、連續父節點或同案出席時拒絕候選。
使用邊界與維護：測試不連線 D365，不執行 F8 或交易，也不證明 Host 已提供耐久事件權威。
合成 Entity 與取消來源由個別測試方法持有，沒有背景工作或外部資源；本測試檔案自身不保有跨案例狀態。
*/
using Microsoft.Xrm.Sdk;
using SpeechMessageProducts.GoodShepherd.Core.CareTasks;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd2.Web.Care;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Care;

/// <summary>以純合成資料保護 F4 後續來源的事件、任務及出席隔離契約。</summary>
public sealed class D365CareFollowUpWorkSourceTests
{
    private readonly AttendanceScope scope = new(D365CareSchemaCapability.GoodsShepherd20Organization, Guid.NewGuid());
    private readonly Guid node = Guid.NewGuid();
    private readonly Guid leader = Guid.NewGuid();

    /// <summary>核對原組長、區長與原事件，重複任務、跨範圍或取消均不可交付候選。</summary>
    [Fact]
    public void OriginalTaskRejectsDuplicateForeignAndCancelledReads()
    {
        var row = D365CareAssignedReaderTests.CreateRow(scope, leader, node, Guid.NewGuid());
        var origin = new CareFollowUpOrigin(scope, Guid.NewGuid(), row.Id, leader);
        var rows = new EntityCollection { Entities = { row } };
        CareTaskSnapshot Read() => D365CareFollowUpWorkSource.Project(rows, origin, node, default);
        Assert.Equal(row.Id, Read().Id);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            D365CareFollowUpWorkSource.Project(rows, origin, node, cancellation.Token));
        rows.Entities.Add(row);
        Assert.Throws<InvalidOperationException>(() => Read());
        rows.Entities.RemoveAt(1);
        row["new_tenantid"] = new EntityReference("account", Guid.NewGuid());
        Assert.Throws<InvalidOperationException>(() => Read());
    }

    /// <summary>區長必須位於原節點直接上層，父鍵換成其他同名節點也應拒絕。</summary>
    [Fact]
    public void NextLeaderRequiresContinuousPath()
    {
        var row = D365CareAssignedReaderTests.CreateRow(scope, leader, node, Guid.NewGuid());
        var area = Guid.NewGuid();
        var recipient = Guid.NewGuid();
        row["original.new_parentnodeid"] = new AliasedValue("new_pastoralnode", "new_parentnodeid",
            new EntityReference("new_pastoralnode", area));
        row["area.new_pastoralnodeid"] = new AliasedValue("new_pastoralnode", "new_pastoralnodeid", area);
        row["area.new_leadercontactid"] = new AliasedValue("new_pastoralnode", "new_leadercontactid",
            new EntityReference("contact", recipient));
        Assert.Equal((recipient, area), D365CareFollowUpWorkSource.Next(row, CareEscalationLevel.Group));
        row.Attributes.Remove("original.new_parentnodeid");
        Assert.Throws<InvalidOperationException>(() => D365CareFollowUpWorkSource.Next(row, CareEscalationLevel.Group));
    }

    /// <summary>同週正式出席須符合任務會友與實際發生時間，其他會友或晚於登錄時間一律拒絕。</summary>
    [Fact]
    public void AttendanceRequiresSameOriginalTaskContactScopeAndActualOccurrence()
    {
        var row = D365CareAssignedReaderTests.CreateRow(scope, leader, node, Guid.NewGuid());
        var origin = new CareFollowUpOrigin(scope, Guid.NewGuid(), row.Id, leader);
        var task = D365CareFollowUpWorkSource.Project(new EntityCollection { Entities = { row } }, origin, node, default);
        var stamp = new DateTimeOffset(2026, 12, 13, 2, 0, 0, TimeSpan.Zero);
        CareConfirmedAttendance Evidence(Guid contact, DateTimeOffset occurred) =>
            new(new AttendanceRecord(Guid.NewGuid(), scope, contact, null, AttendanceMeeting.Sunday,
                new DateTime(2026, 12, 13), stamp), occurred);
        var evidence = Evidence(task.Key.ContactId, stamp);
        Assert.Equal(evidence, D365CareFollowUpWorkSource.Close(origin, task, evidence).Attendance);
        Assert.Throws<InvalidOperationException>(() => D365CareFollowUpWorkSource.Close(origin, task,
            Evidence(Guid.NewGuid(), stamp)));
        Assert.Throws<InvalidOperationException>(() => D365CareFollowUpWorkSource.Close(origin, task,
            Evidence(task.Key.ContactId, stamp.AddMinutes(1))));
        Assert.Throws<InvalidOperationException>(() => D365CareFollowUpWorkSource.Close(
            origin with { TaskId = Guid.NewGuid() }, task, evidence));
        Assert.Throws<InvalidOperationException>(() => D365CareFollowUpWorkSource.Close(
            origin with { Assignee = Guid.NewGuid() }, task, evidence));
        Assert.Throws<InvalidOperationException>(() => D365CareFollowUpWorkSource.Close(
            origin with { Scope = new AttendanceScope(scope.OrganizationId, Guid.NewGuid()) }, task, evidence));
    }
}
