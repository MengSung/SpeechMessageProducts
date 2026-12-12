/*
檔案整體說明

目的與定位：離線驗證 G3／G4／G5 的交易驗收夾具，確認清冊每把鍵都有唯一、可辨識的故障注入點。
主要流程：各固定清冊逐鍵、逐表建立合成資料，核對所有 Lookup 同案前置、目標鍵相等與非目標鍵不同，
以及交易內的精確反序清理。另驗雙教會的兩個原主鍵讀回和故障索引的拒絕判定。
使用邊界與維護：只讀版本庫清冊，無 SDK 連線、D365 寫入、鎖與外部服務。一次測試持有自己的純值圖及
SDK 請求模型，返回後即可釋放，不持久化主鍵。這些斷言不是服務端拒絕或實機資源讀回。
*/
using System;
using System.Collections.Generic;
using System.Linq;
using System.ServiceModel;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Dynamics.Deployment.Tests.Live.Gs2;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>確認離線產物覆蓋原清冊，且每個實機故障注入都不會被其他鍵或不相關的查閱拒絕混淆。</summary>
public sealed class PhaseReadbackFixtureTests
{
    /// <summary>每個階段逐鍵驗正向對照及目標鍵衝突，其餘鍵皆須與故障列不同，清理完全反序。</summary>
    [Theory]
    [InlineData("G3-0", 22, 20)]
    [InlineData("G4-0", 7, 8)]
    [InlineData("G5-0", 3, 3)]
    public void DuplicateCasesCoverExactScopeAndDoNotCollideOnOtherKeys(string wp, int tableCount, int keyCount)
    {
        var schema = PhaseReadbackFixtures.Load(wp);
        Assert.Equal(tableCount, schema.Entities.Count);
        Assert.Equal(keyCount, schema.Entities.Sum(table => table.Keys.Count));
        foreach (var table in schema.Entities)
        foreach (var key in table.Keys)
        {
            var fixture = PhaseReadbackFixtures.Duplicate(schema, table.LogicalName, key, "g301");
            AssertLocalIdentities(fixture);
            Assert.Equal(fixture.Rows.Length * 2, fixture.Transaction.Requests.Count);
            var conflict = Assert.IsType<CreateRequest>(fixture.Transaction.Requests[fixture.Observation]).Target;
            var first = Assert.IsType<CreateRequest>(fixture.Transaction.Requests[fixture.Observation - 1]).Target;
            var control = Assert.IsType<CreateRequest>(fixture.Transaction.Requests[fixture.Observation - 2]).Target;
            Assert.All(key.Attributes, field => Assert.Equal(first[field], conflict[field]));
            Assert.Single(key.Attributes.Where(field => !Equals(first[field], control[field])));
            foreach (var other in table.Keys.Where(item => item != key))
            {
                Assert.Contains(other.Attributes, field => !Equals(first[field], conflict[field]));
                Assert.Contains(other.Attributes, field => !Equals(first[field], control[field]));
                Assert.Contains(other.Attributes, field => !Equals(control[field], conflict[field]));
            }
            Assert.Equal(fixture.Rows.Reverse().Select(row => row.Id),
                fixture.Transaction.Requests.OfType<DeleteRequest>().Select(request => request.Target.Id));
        }
    }

    /// <summary>所有表皆有明確必要範圍；失敗列少該查閱，正向列保留同案正式依賴，並保護匿名回答。</summary>
    [Theory]
    [InlineData("G3-0")]
    [InlineData("G4-0")]
    [InlineData("G5-0")]
    public void RequiredScopeCasesOmitOnlyNamedLookupAndPreserveAnonymousAnswer(string wp)
    {
        var schema = PhaseReadbackFixtures.Load(wp);
        foreach (var table in schema.Entities)
        {
            var name = PhaseReadbackFixtures.Scope(table.LogicalName);
            Assert.Contains(table.Fields, item => item.LogicalName == name && item.Type == "lookup" && item.Required);
            var fixture = PhaseReadbackFixtures.MissingScope(schema, table.LogicalName, "g301");
            AssertLocalIdentities(fixture);
            var invalid = Assert.IsType<CreateRequest>(fixture.Transaction.Requests[fixture.Observation]).Target;
            var positive = Assert.IsType<CreateRequest>(fixture.Transaction.Requests[fixture.Observation - 1]).Target;
            Assert.True(positive.Attributes.ContainsKey(name));
            Assert.False(invalid.Attributes.ContainsKey(name));
            Assert.Equal(positive.Attributes.Keys.Where(key => key != name).Order(), invalid.Attributes.Keys.Order());
            if (table.LogicalName == "new_surveyanswer")
                Assert.DoesNotContain(fixture.Rows, row => row.LogicalName == "contact");
        }
    }

    /// <summary>兩方互不共享主鍵；讀回 query 只含兩個本案子列，第一方刪除先於讀回。</summary>
    [Theory]
    [InlineData("G3-0", "new_calendarevent")]
    [InlineData("G4-0", "new_billingperiod")]
    [InlineData("G5-0", "new_survey")]
    public void CleanupMeasuresTheOtherTenantBeforeDeletingIt(string wp, string table)
    {
        var fixture = PhaseReadbackFixtures.Cleanup(PhaseReadbackFixtures.Load(wp), table, ["g301", "g302"]);
        AssertLocalIdentities(fixture);
        var requests = fixture.Transaction.Requests;
        var left = Assert.Single(fixture.Rows.Where(row => row.LogicalName == "account" &&
            row.GetAttributeValue<string>("new_tenantcode") == "g301"));
        var right = Assert.Single(fixture.Rows.Where(row => row.LogicalName == "account" &&
            row.GetAttributeValue<string>("new_tenantcode") == "g302"));
        var affected = fixture.Rows.Where(row => row.LogicalName == table).ToArray();
        Assert.Equal(new[] { left.Id, right.Id }, affected.Select(row => row.GetAttributeValue<EntityReference>("new_tenantid").Id));
        var query = Assert.IsType<QueryExpression>(Assert.IsType<RetrieveMultipleRequest>(requests[fixture.Observation]).Query);
        var condition = Assert.Single(query.Criteria.Conditions);
        Assert.Equal(table + "id", condition.AttributeName);
        Assert.Equal(ConditionOperator.In, condition.Operator);
        Assert.Equal(affected.Select(row => row.Id), condition.Values.Cast<Guid>());
        Assert.Equal(new[] { affected[0].Id, left.Id },
            requests.Take(fixture.Observation).OfType<DeleteRequest>().Select(request => request.Target.Id));
        Assert.Equal(new[] { affected[1].Id, right.Id },
            requests.Skip(fixture.Observation + 1).Cast<DeleteRequest>().Select(request => request.Target.Id));
    }

    /// <summary>注入通用故障或不同索引不得算通過。只有指定欄位與指定索引的缺值可接受。</summary>
    [Theory]
    [InlineData("The new_tenantid field is required.", 4, true)]
    [InlineData("The new_tenantid field is required.", 5, false)]
    [InlineData("The new_name field is required.", 4, false)]
    [InlineData("Invalid Argument.", 4, false)]
    [InlineData("A valid tenant reference is required and cannot be changed.", 4, true)]
    public void MissingScopeFailureRequiresExpectedFieldAndRequest(string text, int actualIndex, bool accepted)
    {
        var fault = new ExecuteTransactionFault { Message = text, FaultedRequestIndex = actualIndex };
        Assert.Equal(accepted, PhaseDataReadbackTests.IsRequiredScopeFault(new FaultException<OrganizationServiceFault>(fault),
            4, "new_tenantid"));
    }

    /// <summary>驗整個圖的有界生命週期，所有實體參照已在同案先建立且主鍵不重複。</summary>
    private static void AssertLocalIdentities(PhaseReadbackFixtures.Fixture fixture)
    {
        Assert.InRange(fixture.Rows.Length, 1, 12);
        Assert.InRange(fixture.Transaction.Requests.Count, 2, 25);
        Assert.Equal(fixture.Rows.Length, fixture.Rows.Select(row => row.Id).Distinct().Count());
        var earlier = new HashSet<(string, Guid)>();
        foreach (var row in fixture.Rows)
        {
            Assert.NotEqual(Guid.Empty, row.Id);
            foreach (var reference in row.Attributes.Values.OfType<EntityReference>())
                Assert.Contains((reference.LogicalName, reference.Id), earlier);
            earlier.Add((row.LogicalName, row.Id));
        }
    }
}
