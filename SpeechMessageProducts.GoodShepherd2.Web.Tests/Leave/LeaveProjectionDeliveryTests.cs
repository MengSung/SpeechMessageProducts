/*
 * 檔案整體說明
 * 目的與定位：CR-A-016 雙投遞的離線並行契約。以同一張合成 F4 原列產生兩個候選更新。
 * 主要流程：核對每次更新的四個子欄與原列版本，模擬另一投遞先完成、逾期及原事件查證後重試。
 * 使用邊界與維護：測試時間與列僅屬本例，不連組織或發送事件。實機 CAS 及回滾仍須另取回執。
 */
using Microsoft.Xrm.Sdk;
using SpeechMessageProducts.GoodShepherd2.Web.Leave;
using Xunit;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using static SpeechMessageProducts.GoodShepherd2.Web.Leave.D365LeaveAuthority;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Leave;

/// <summary>兩種投遞共用資料列版本，各自持有工作權，任何一方不得替另一方簽收。</summary>
public sealed class LeaveProjectionDeliveryTests
{
    /// <summary>兩路同讀舊版，只能局部 CAS。舊租約、跨教會及未知結果不能直接補送，對帳後仍須等候重試時點。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Delivery_UsesOwnLeaseAndRequiresReconciliation(bool calendar)
    {
        var now = new DateTime(2026, 12, 14, 1, 0, 0, DateTimeKind.Utc);
        var key = new ProjectionKey(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), calendar);
        var operation = Guid.NewGuid();
        key = key with { Row = DeterministicGuid.Create("gs2.leave.outbox", key.Tenant, operation, 100000001, 100000001) };
        var other = key with { Calendar = !calendar, Event = Guid.NewGuid() };
        var row = new Entity("new_leaveoutbox", key.Row) { RowVersion = "42" };
        row["new_operationid"] = operation.ToString("D");
        row["new_tenantid"] = new EntityReference("account", key.Tenant);
        row["new_leaverequestid"] = new EntityReference("new_leaverequest", key.Request);
        row["new_target"] = row["new_eventkind"] = new OptionSetValue(100000001);
        foreach (var item in new[] { key, other })
        {
            row[item.Prefix + "eventid"] = item.Event.ToString("D");
            row[item.Prefix + "deliverystate"] = "Pending";
        }
        var first = ProjectionUpdate(row, key, ProjectionStep.Claim, null, now);
        var second = ProjectionUpdate(row, other, ProjectionStep.Claim, null, now);
        Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, first.ConcurrencyBehavior);
        Assert.Equal("42", first.Target.RowVersion);
        Assert.Equal(first.Target.RowVersion, second.Target.RowVersion);
        Assert.Equal(4, first.Target.Attributes.Count);
        Assert.All(first.Target.Attributes.Keys, name => Assert.StartsWith(key.Prefix, name, StringComparison.Ordinal));
        Assert.Empty(first.Target.Attributes.Keys.Intersect(second.Target.Attributes.Keys));
        Assert.Throws<LeavePersistenceContractException>(() => ProjectionUpdate(row,
            key with { Tenant = Guid.NewGuid() }, ProjectionStep.Claim, null, now));
        Apply(first.Target);
        var lease = Guid.Parse((string)row[key.Prefix + "leaseid"]);
        Assert.Throws<LeavePersistenceContractException>(() => ProjectionUpdate(row, key,
            ProjectionStep.Delivered, Guid.NewGuid(), now));
        Assert.Throws<LeavePersistenceContractException>(() => ProjectionUpdate(row, key,
            ProjectionStep.Claim, null, now.AddMinutes(2)));
        Assert.Throws<LeavePersistenceContractException>(() => ProjectionUpdate(row, key,
            ProjectionStep.Delivered, lease, now.AddMinutes(2)));
        Apply(ProjectionUpdate(row, key, ProjectionStep.Unknown, lease, now).Target);
        Assert.Throws<LeavePersistenceContractException>(() => ProjectionUpdate(row, key,
            ProjectionStep.Claim, null, now.AddHours(1)));
        Apply(ProjectionUpdate(row, key, ProjectionStep.ConfirmedAbsent, lease, now.AddMinutes(2)).Target);
        Assert.Throws<LeavePersistenceContractException>(() => ProjectionUpdate(row, key,
            ProjectionStep.Claim, null, now.AddMinutes(2)));
        Apply(ProjectionUpdate(row, key, ProjectionStep.Claim, null, now.AddMinutes(4)).Target);
        var renewed = Guid.Parse((string)row[key.Prefix + "leaseid"]);
        Assert.NotEqual(lease, renewed);
        Apply(ProjectionUpdate(row, key, ProjectionStep.Delivered, renewed, now.AddMinutes(4)).Target);
        Assert.Equal("Pending", row[other.Prefix + "deliverystate"]);
        Assert.Throws<LeavePersistenceContractException>(() => ProjectionUpdate(row, key,
            ProjectionStep.Claim, null, now.AddMinutes(5)));

        void Apply(Entity patch)
        {
            Assert.Equal(row.RowVersion, patch.RowVersion);
            foreach (var pair in patch.Attributes)
                if (pair.Value == null) row.Attributes.Remove(pair.Key);
                else row[pair.Key] = pair.Value;
            row.RowVersion = Guid.NewGuid().ToString("N");
        }
    }
}
