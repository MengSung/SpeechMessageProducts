/*
檔案整體說明
目的與定位：驗證 G1-7 到期草稿工作的測試教會隔離、到期邊界及條件更新。
主要功能與流程：以固定時鐘、合成 SDK 及獨占租約驗證草稿及審核中的到期標記。注入終態、異教會、未到期、
缺版本及重複正式 ID，確認整批無寫入。成功案例檢查 SDK 交易內容及租約歸還，
空批次及模擬版本競爭確認沒有多餘寫入或自行重試。
使用邊界與維護：每案持有獨立的 SDK 和時鐘，無外部連線或背景程序，實機另驗 SDK 並行契約。
*/
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Members;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Members;

/// <summary>鎖定到期標記只寫入當次權威範圍內的完整候選。</summary>
public sealed class DraftPurgeJobTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 0, 0, 0, TimeSpan.Zero);

    /// <summary>草稿與審核中在到期整點可標記。終態、異教會、未到期、重複資料及無列版本全部拒絕。</summary>
    [Theory]
    [InlineData("expired")]
    [InlineData("pending")]
    [InlineData("approved")]
    [InlineData("organization")]
    [InlineData("foreign-product")]
    [InlineData("foreign")]
    [InlineData("too-early")]
    [InlineData("duplicate")]
    [InlineData("no-version")]
    [InlineData("not-test")]
    [InlineData("empty")]
    [InlineData("conflict")]
    public async Task Draft_Expired_Marked(string scenario)
    {
        var organization = Guid.NewGuid();
        var church = Guid.NewGuid();
        var draft = Guid.NewGuid();
        var organizationScope = scenario is "organization" or "foreign-product";
        var shouldMark = scenario is "expired" or "pending" or "organization";
        var conflict = new InvalidOperationException("模擬列版本已變更。");
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(x => x.Execute(It.IsAny<WhoAmIRequest>())).Returns(new WhoAmIResponse
        {
            Results = new ParameterCollection
            {
                ["OrganizationId"] = organization, ["UserId"] = Guid.NewGuid(), ["BusinessUnitId"] = Guid.NewGuid()
            }
        });
        sdk.Setup(x => x.Retrieve("account", church, It.IsAny<ColumnSet>())).Returns(new Entity("account", church)
        {
            ["new_istenant"] = new OptionSetValue(100000001),
            ["new_istesttenant"] = new OptionSetValue(scenario == "not-test" ? 100000000 : 100000001),
            ["new_product"] = "GoodShepherd2",
            ["statecode"] = new OptionSetValue(0)
        });
        var row = new Entity("new_memberdraft", draft)
        {
            RowVersion = scenario == "no-version" ? null : "372",
            ["new_tenantid"] = new EntityReference("account", scenario == "foreign" ? Guid.NewGuid() : church),
            ["new_draftstatus"] = new OptionSetValue(scenario switch
            {
                "pending" => 100000001,
                "approved" => 100000003,
                _ => 100000000
            }),
            ["statecode"] = new OptionSetValue(0),
            ["new_expireson"] = scenario == "too-early" ? Now.UtcDateTime.AddSeconds(1) : Now.UtcDateTime
        };
        if (organizationScope)
        {
            row["church.accountid"] = new AliasedValue("account", "accountid", church);
            row["church.new_istenant"] = new AliasedValue("account", "new_istenant", new OptionSetValue(100000001));
            row["church.new_istesttenant"] = new AliasedValue("account", "new_istesttenant", new OptionSetValue(100000001));
            row["church.new_product"] = new AliasedValue("account", "new_product",
                scenario == "foreign-product" ? "GoodButler" : "GoodShepherd2");
            row["church.statecode"] = new AliasedValue("account", "statecode", new OptionSetValue(0));
        }

        sdk.Setup(x => x.RetrieveMultiple(It.IsAny<QueryExpression>())).Returns<QueryBase>(request =>
        {
            var query = Assert.IsType<QueryExpression>(request);
            Assert.Equal("new_memberdraft", query.EntityName);
            if (organizationScope)
            {
                var linked = Assert.Single(query.LinkEntities);
                Assert.Equal("account", linked.LinkToEntityName);
                Assert.Contains(linked.LinkCriteria.Conditions, condition => condition.AttributeName == "new_product" &&
                    Equals(Assert.Single(condition.Values), "GoodShepherd2"));
            }
            else
                Assert.Contains(query.Criteria.Conditions, condition => condition.AttributeName == "new_tenantid" &&
                    Assert.Single(condition.Values).Equals(church));
            var status = Assert.Single(query.Criteria.Conditions, condition => condition.AttributeName == "new_draftstatus");
            Assert.Equal(ConditionOperator.In, status.Operator);
            Assert.Collection(status.Values, value => Assert.Equal(100000000, value),
                value => Assert.Equal(100000001, value));
            Assert.False(query.ColumnSet.AllColumns);
            Assert.DoesNotContain("new_payload", query.ColumnSet.Columns);
            Assert.DoesNotContain("new_lineuserid", query.ColumnSet.Columns);
            return new EntityCollection(scenario switch { "duplicate" => [row, row], "empty" => [], _ => [row] });
        });
        if (shouldMark || scenario == "conflict")
            sdk.Setup(x => x.Execute(It.IsAny<ExecuteTransactionRequest>())).Returns<OrganizationRequest>(request =>
            {
                var update = Assert.IsType<UpdateRequest>(Assert.Single(
                    Assert.IsType<ExecuteTransactionRequest>(request).Requests));
                Assert.Equal(draft, update.Target.Id);
                Assert.Equal("372", update.Target.RowVersion);
                Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
                Assert.Equal(100000004, update.Target.GetAttributeValue<OptionSetValue>("new_draftstatus").Value);
                Assert.Single(update.Target.Attributes);
                if (scenario == "conflict")
                    throw conflict;
                return new ExecuteTransactionResponse();
            });
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(x => x.Service).Returns(sdk.Object);
        lease.Setup(x => x.MarkFaulted());
        lease.Setup(x => x.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(x => x.Acquire(default)).Returns(lease.Object);
        var job = new DraftPurgeJob(manager.Object, organization, new FixedClock());
        var scope = new JobScope("GoodShepherd2", organization, organizationScope ? null : church);

        if (shouldMark || scenario == "empty")
            await job.ExecuteAsync(scope, "{}", default);
        else
        {
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(async () => await job.ExecuteAsync(scope, "{}", default));
            if (scenario == "conflict")
                Assert.Same(conflict, failure);
        }
        sdk.Verify(x => x.Execute(It.IsAny<ExecuteTransactionRequest>()), shouldMark || scenario == "conflict" ? Times.Once() : Times.Never());
        sdk.Verify(x => x.RetrieveMultiple(It.IsAny<QueryExpression>()), scenario == "not-test" ? Times.Never() : Times.Once());
        lease.Verify(x => x.MarkFaulted(), shouldMark || scenario == "empty" ? Times.Never() : Times.Once());
        lease.Verify(x => x.Dispose(), Times.Once());
        sdk.Verify(x => x.Retrieve("account", church, It.IsAny<ColumnSet>()),
            organizationScope ? Times.Never() : Times.Once());
    }

    /// <summary>各測試使用固定的 UTC 瞬間，不建立計時器。</summary>
    private sealed class FixedClock : TimeProvider
    {
        /// <summary>回傳案例約定的到期邊界。</summary>
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
