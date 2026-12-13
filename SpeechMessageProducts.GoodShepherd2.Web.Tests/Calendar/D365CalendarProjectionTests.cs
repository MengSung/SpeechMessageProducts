/*
檔案整體說明
目的與定位：G3-1 行事曆投影的 D365 主鍵與替代鍵一致性、業務版次與資料列版本契約測試。
主要流程：以嚴格單案 SDK 替身保存事件，先比較固定 scope 查詢，再檢查一次交易先放來源條件、
後放 Create 或 IfRowVersionMatches Update。用相同 GUID 測同版重送、舊版與停用，並注入來源競爭和傳輸逾時，確認禁止再次送出交易。
使用邊界與維護：合成 SDK 與 Entity 只活在單一測試方法，沒有連線、共享狀態、背景工作、
資料庫清理或由測試擁有的可釋放資源。這些測試不證明來源 F8 撤權、已發布 schema 或 LiveGS2。
*/
using System.ServiceModel;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Calendar;
using SpeechMessageProducts.GoodShepherd2.Web.Calendar;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Calendar;

/// <summary>保護事件投影版本和來源條件與投影同交易的形狀。</summary>
public sealed class D365CalendarProjectionTests
{
    /// <summary>讀回、重送、取消與舊版沿同一目標。更新須用原生 CAS，來源條件不能在交易外提交。</summary>
    [Fact]
    public void Event_CreateReplayCancelAndRejectOlderVersion()
    {
        var tenant = Guid.NewGuid();
        var scope = new CalendarScope(Guid.NewGuid(), tenant, Guid.NewGuid(), "Asia/Taipei");
        var start = new DateTime(2026, 12, 12, 1, 0, 0, DateTimeKind.Utc);
        var end = start.AddHours(1);
        var change = new CalendarEventChange(scope, new CalendarSource(CalendarSourceKind.Manual, Guid.NewGuid()),
            CalendarEventType.Personal, CalendarAudience.Self, "合成事件",
            new LocalDateTimeOfChurch(new DateTime(2026, 12, 12, 9, 0, 0), scope.IanaTimeZoneId),
            new LocalDateTimeOfChurch(new DateTime(2026, 12, 12, 10, 0, 0), scope.IanaTimeZoneId),
            1, CalendarEventStatus.Scheduled);
        var fence = new OrganizationRequest("SyntheticAtomicAuthority");
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        Entity? stored = null;
        int writes = 0;
        sdk.Setup(owner => owner.RetrieveMultiple(It.IsAny<QueryBase>())).Returns((QueryBase request) =>
        {
            var query = Assert.IsType<QueryExpression>(request);
            Assert.Equal(2, query.TopCount);
            Assert.Contains(query.Criteria.Conditions, condition => condition.AttributeName == "new_tenantid" &&
                Equals(Assert.Single(condition.Values), tenant));
            return stored is null ? new EntityCollection() : new EntityCollection([stored]);
        });
        sdk.Setup(owner => owner.Execute(It.IsAny<OrganizationRequest>())).Returns((OrganizationRequest request) =>
        {
            var transaction = Assert.IsType<ExecuteTransactionRequest>(request);
            Assert.Equal(2, transaction.Requests.Count);
            Assert.Same(fence, transaction.Requests[0]);
            Entity row;
            if (writes == 0)
            {
                row = Assert.IsType<CreateRequest>(transaction.Requests[1]).Target;
                Assert.Equal("0000000000000000001", row["new_sourceversion"]);
            }
            else
            {
                var update = Assert.IsType<UpdateRequest>(transaction.Requests[1]);
                Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
                row = update.Target;
                Assert.Equal("10", row.RowVersion);
                Assert.Equal("0000000000000000002", row["new_sourceversion"]);
            }
            Assert.Equal(change.Source.Id.ToString("D"), row["new_sourceid"]);
            Assert.Equal(change.GetEventKey(), row["new_eventkey"]);
            Assert.Equal(change.GetEventId(), row.Id);
            stored = new Entity(row.LogicalName, row.Id) { RowVersion = (++writes * 10).ToString(System.Globalization.CultureInfo.InvariantCulture) };
            foreach (var attribute in row.Attributes)
                stored[attribute.Key] = attribute.Value;
            stored["statecode"] = new OptionSetValue(0);
            return new ExecuteTransactionResponse();
        });

        var interval = (new DateTimeOffset(start), new DateTimeOffset(end));
        Assert.Equal(new CalendarWriteReceipt(CalendarWriteOutcome.Applied, change.GetEventId(), 10),
            D365CalendarProjection.ApplyEvent(sdk.Object, change, interval, [fence], default));
        Assert.Equal(new CalendarWriteReceipt(CalendarWriteOutcome.AlreadyApplied, change.GetEventId(), 10),
            D365CalendarProjection.ApplyEvent(sdk.Object, change, interval, [fence], default));
        Assert.Equal(CalendarWriteOutcome.PayloadConflict,
            D365CalendarProjection.ApplyEvent(sdk.Object, change with { Name = "同版改內容" }, interval, [fence], default).Outcome);

        var cancelled = change with { SourceVersion = 2, Status = CalendarEventStatus.Cancelled, ExpectedRowVersion = 10 };
        Assert.Equal(CalendarWriteOutcome.VersionConflict,
            D365CalendarProjection.ApplyEvent(sdk.Object, cancelled with { ExpectedRowVersion = 8 }, interval, [fence], default).Outcome);
        Assert.Equal(new CalendarWriteReceipt(CalendarWriteOutcome.Applied, change.GetEventId(), 20),
            D365CalendarProjection.ApplyEvent(sdk.Object, cancelled, interval, [fence], default));
        Assert.Equal(CalendarWriteOutcome.StaleSource,
            D365CalendarProjection.ApplyEvent(sdk.Object, change, interval, [fence], default).Outcome);
        Assert.Equal(2, writes);
    }

    /// <summary>封鎖日按同一正規主鍵執行純日期及停用，利用原生 versionnumber 保持舊 SDK 的 CAS，重播無新交易。</summary>
    [Fact]
    public void BlockedDate_CreateDeactivateAndReplaySamePrimaryId()
    {
        var scope = new CalendarScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Asia/Taipei");
        var change = new BlockedDateChange(scope, new CalendarSource(CalendarSourceKind.Manual, Guid.NewGuid()),
            new ChurchDate(2026, 12, 12), new ChurchDate(2026, 12, 13), 1, true);
        var fence = new OrganizationRequest("SyntheticAtomicAuthority");
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        Entity? stored = null;
        long writes = 0;
        sdk.Setup(owner => owner.RetrieveMultiple(It.IsAny<QueryBase>())).Returns((QueryBase request) =>
        {
            var query = Assert.IsType<QueryExpression>(request);
            Assert.Equal("new_blockeddate", query.EntityName);
            Assert.Contains(query.Criteria.Conditions, term => term.AttributeName == "new_tenantid" &&
                Equals(Assert.Single(term.Values), scope.ChurchId));
            var keys = Assert.Single(query.Criteria.Filters);
            Assert.Equal(LogicalOperator.Or, keys.FilterOperator);
            Assert.Equal(2, keys.Conditions.Count);
            Assert.Contains(keys.Conditions, term => term.AttributeName == "new_blockeddateid" &&
                Equals(Assert.Single(term.Values), change.GetBlockedDateId()));
            Assert.Contains(keys.Conditions, term => term.AttributeName == "new_blockeddatekey" &&
                Equals(Assert.Single(term.Values), change.GetBlockedDateId().ToString("D")));
            return stored is null ? new EntityCollection() : new EntityCollection([stored]);
        });
        sdk.Setup(owner => owner.Execute(It.IsAny<OrganizationRequest>())).Returns((OrganizationRequest request) =>
        {
            var transaction = Assert.IsType<ExecuteTransactionRequest>(request);
            Assert.Equal(2, transaction.Requests.Count);
            Assert.Same(fence, transaction.Requests[0]);
            Entity row;
            if (writes == 0)
            {
                row = Assert.IsType<CreateRequest>(transaction.Requests[1]).Target;
                Assert.Equal(0, row.GetAttributeValue<OptionSetValue>("statecode").Value);
            }
            else
            {
                var update = Assert.IsType<UpdateRequest>(transaction.Requests[1]);
                Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
                row = update.Target;
                Assert.Equal("1", row.RowVersion);
                Assert.Equal(1, row.GetAttributeValue<OptionSetValue>("statecode").Value);
            }
            Assert.Equal(change.GetBlockedDateId(), row.Id);
            Assert.Equal(row.Id.ToString("D"), row["new_blockeddatekey"]);
            Assert.Equal(change.StartsOn.ToDateTime(), row.GetAttributeValue<DateTime>("new_startdate"));
            Assert.Equal(change.EndsOn.ToDateTime(), row.GetAttributeValue<DateTime>("new_enddate"));
            stored = new Entity(row.LogicalName, row.Id);
            foreach (var entry in row.Attributes)
                stored[entry.Key] = entry.Value;
            stored["versionnumber"] = ++writes;
            return new ExecuteTransactionResponse();
        });

        Assert.Equal(new CalendarWriteReceipt(CalendarWriteOutcome.Applied, change.GetBlockedDateId(), 1),
            D365CalendarProjection.ApplyBlockedDate(sdk.Object, change, [fence], default));
        var deactivate = change with { Active = false, SourceVersion = 2, ExpectedRowVersion = 1 };
        Assert.Equal(new CalendarWriteReceipt(CalendarWriteOutcome.Applied, change.GetBlockedDateId(), 2),
            D365CalendarProjection.ApplyBlockedDate(sdk.Object, deactivate, [fence], default));
        Assert.Equal(CalendarWriteOutcome.AlreadyApplied,
            D365CalendarProjection.ApplyBlockedDate(sdk.Object, deactivate, [fence], default).Outcome);
        Assert.Equal(CalendarWriteOutcome.StaleSource,
            D365CalendarProjection.ApplyBlockedDate(sdk.Object, change, [fence], default).Outcome);

        // 模擬另一程序留下的衝突。即使傳入新版也不能修補錯鍵或將其他人的投影覆寫。
        var next = change with { SourceVersion = 3 };
        stored!["new_blockeddatekey"] = Guid.NewGuid().ToString("D");
        Assert.Equal(CalendarWriteOutcome.PayloadConflict,
            D365CalendarProjection.ApplyBlockedDate(sdk.Object, next, [fence], default).Outcome);
        stored["new_blockeddatekey"] = change.GetBlockedDateId().ToString("D");
        stored.Id = Guid.NewGuid();
        Assert.Equal(CalendarWriteOutcome.PayloadConflict,
            D365CalendarProjection.ApplyBlockedDate(sdk.Object, next, [fence], default).Outcome);
        stored.Id = change.GetBlockedDateId();
        stored["new_contactid"] = new EntityReference("contact", Guid.NewGuid());
        Assert.Equal(CalendarWriteOutcome.Forbidden,
            D365CalendarProjection.ApplyBlockedDate(sdk.Object, next, [fence], default).Outcome);
        sdk.Setup(owner => owner.RetrieveMultiple(It.IsAny<QueryBase>()))
            .Returns(new EntityCollection([stored, new Entity("new_blockeddate", Guid.NewGuid())]));
        Assert.Throws<InvalidOperationException>(() =>
            D365CalendarProjection.ApplyBlockedDate(sdk.Object, next, [fence], default));
        Assert.Equal(2L, writes);
    }

    /// <summary>明確投影競爭可回列版本衝突；來源條件或傳輸未知仍保留原錯誤。同次都不得再讀或重送交易。</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-1)]
    public void BlockedDate_TransactionFaultNeverResends(int faultIndex)
    {
        var scope = new CalendarScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Asia/Taipei");
        var change = new BlockedDateChange(scope, new CalendarSource(CalendarSourceKind.Manual, Guid.NewGuid()),
            new ChurchDate(2026, 12, 12), new ChurchDate(2026, 12, 13), 1, true);
        var fence = new OrganizationRequest("SyntheticAtomicAuthority");
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        Exception failure = faultIndex < 0
            ? new TimeoutException()
            : new FaultException<OrganizationServiceFault>(new ExecuteTransactionFault
            {
                FaultedRequestIndex = faultIndex,
                ErrorCode = unchecked((int)0x80060892)
            });
        sdk.Setup(owner => owner.RetrieveMultiple(It.IsAny<QueryBase>())).Returns(new EntityCollection());
        sdk.Setup(owner => owner.Execute(It.IsAny<ExecuteTransactionRequest>())).Throws(failure);

        if (faultIndex == 1)
            Assert.Equal(new CalendarWriteReceipt(CalendarWriteOutcome.VersionConflict),
                D365CalendarProjection.ApplyBlockedDate(sdk.Object, change, [fence], default));
        else
            Assert.Same(failure, Record.Exception(() => D365CalendarProjection.ApplyBlockedDate(sdk.Object, change, [fence], default)));

        sdk.Verify(owner => owner.Execute(It.IsAny<ExecuteTransactionRequest>()), Times.Once);
        sdk.Verify(owner => owner.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Once);
    }

    /// <summary>即使呼叫端提供看似有效的日期，缺同交易來源條件也不得接觸任何業務資料列。</summary>
    [Fact]
    public void BlockedDate_WithoutCommitAuthorityDoesNotAccessRows()
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        var scope = new CalendarScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Asia/Taipei");
        var change = new BlockedDateChange(scope, new CalendarSource(CalendarSourceKind.Manual, Guid.NewGuid()),
            new ChurchDate(2026, 12, 12), new ChurchDate(2026, 12, 13), 1, true);

        Assert.Equal(CalendarWriteOutcome.Forbidden,
            D365CalendarProjection.ApplyBlockedDate(sdk.Object, change, [], default).Outcome);
        sdk.VerifyNoOtherCalls();
    }
}
