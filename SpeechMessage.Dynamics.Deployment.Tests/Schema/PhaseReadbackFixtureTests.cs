/*
檔案整體說明

目的與定位：離線驗證 G3／G4／G5 的交易驗收夾具，確認清冊每把鍵都有唯一、可辨識的故障注入點。
主要流程：反射檢查所有資料測項的寫入分類，避免唯讀篩選誤選交易。各固定清冊逐鍵、逐表建立合成資料，核對所有 Lookup 同案前置、目標鍵相等與非目標鍵不同，
以及交易內的精確反序清理。缺範圍案例另核對每把完整鍵皆能區分正向與故障列。另驗雙教會的兩個原主鍵讀回、故障索引及場地雙交易的同時段鍵。
使用邊界與維護：只讀版本庫清冊，無 SDK 連線、D365 寫入、鎖與外部服務。一次測試持有自己的純值圖及
SDK 請求模型，返回後即可釋放，不持久化主鍵。這些斷言不是服務端拒絕或實機資源讀回。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.ServiceModel;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Dynamics.Deployment.Tests.Live.Gs2;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>確認離線產物覆蓋原清冊，且每個實機故障注入都不會被其他鍵或不相關的查閱拒絕混淆。</summary>
public sealed class PhaseReadbackFixtureTests
{
    /// <summary>
    /// 逐一核對包含清理的交易測項。類別層級若另貼唯讀標籤，VSTest 也能選中它，
    /// 因此同時檢查兩層的有效分類，且不建立實機測試物件或呼叫 SDK。
    /// </summary>
    [Fact]
    public void PhaseTransactionsRequireExclusiveWriteClassification()
    {
        var suite = typeof(PhaseDataReadbackTests);
        var tests = suite.GetMethods().Where(method => method.IsDefined(typeof(FactAttribute), true)).ToArray();
        Assert.NotEmpty(tests);
        foreach (var test in tests)
        {
            var traits = suite.CustomAttributes.Concat(test.CustomAttributes)
                .Where(attribute => attribute.AttributeType == typeof(TraitAttribute));
            var kinds = traits.Where(attribute => Equals(attribute.ConstructorArguments[0].Value, "Kind"))
                .Select(attribute => attribute.ConstructorArguments[1].Value);
            Assert.Equal("D365WriteReadback", Assert.Single(kinds));
            Assert.Contains(traits, attribute => Equals(attribute.ConstructorArguments[0].Value, "Category")
                && Equals(attribute.ConstructorArguments[1].Value, "LiveGS2"));
        }
    }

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
            // 缺少範圍的故障列必須避開正向列的完整鍵，才能將指定索引的拒絕歸因於查閱欄。
            foreach (var key in table.Keys.Where(key => !key.Attributes.Contains(name)))
                Assert.Contains(key.Attributes, field => !Equals(positive[field], invalid[field]));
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

    /// <summary>兩個候選分享教會與場地且只有一格重疊；不存在共用主鍵或自清交易，讓鍵由服務端仲裁。</summary>
    [Fact]
    public void VenueRace_CandidatesShareOnlyOneSlotKey()
    {
        var fixture = PhaseReadbackFixtures.OverlappingBookings("g301");
        Assert.Collection(fixture.Foundation, row => Assert.Equal("account", row.LogicalName),
            row => Assert.Equal("new_venue", row.LogicalName));
        Assert.Equal(8, fixture.Foundation.Concat(fixture.Left).Concat(fixture.Right).Select(row => row.Id).Distinct().Count());
        var venue = fixture.Foundation[1].Id;
        var tenant = fixture.Foundation[0].Id;
        foreach (var rows in new[] { fixture.Left, fixture.Right })
        {
            Assert.Collection(rows, row => Assert.Equal("new_venuebooking", row.LogicalName),
                row => Assert.Equal("new_venueslotlock", row.LogicalName),
                row => Assert.Equal("new_venueslotlock", row.LogicalName));
            Assert.Equal(tenant, rows[0].GetAttributeValue<EntityReference>("new_tenantid").Id);
            Assert.All(rows, row => Assert.Equal(venue, row.GetAttributeValue<EntityReference>("new_venueid").Id));
            Assert.All(rows.Skip(1), row => Assert.Equal(rows[0].Id, row.GetAttributeValue<EntityReference>("new_bookingid").Id));
        }
        Assert.Equal(fixture.Right[0].GetAttributeValue<DateTime>("new_starton").AddMinutes(30),
            fixture.Left[0].GetAttributeValue<DateTime>("new_endon"));
        Assert.Equal("203101010830", Assert.Single(fixture.Left.Skip(1).Select(row => row.GetAttributeValue<string>("new_slotkey"))
            .Intersect(fixture.Right.Skip(1).Select(row => row.GetAttributeValue<string>("new_slotkey")), StringComparer.Ordinal)));
    }

    /// <summary>注入完整、被調換主鍵及遺失訊息的回覆。本地模型僅據原本請求與完整正式主鍵接受提交。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void VenueRace_RequiresAllOriginalCreateResponses(bool wrongId)
    {
        var rows = PhaseReadbackFixtures.OverlappingBookings("g301").Left;
        var sends = 0;
        var result = VenueSlotRace.Send(request =>
        {
            sends++;
            var transaction = Assert.IsType<ExecuteTransactionRequest>(request);
            Assert.True(transaction.ReturnResponses);
            Assert.Equal(rows.Select(row => row.Id), transaction.Requests.Cast<CreateRequest>().Select(item => item.Target.Id));
            return CreateReply(rows, wrongId);
        }, rows, 2);

        Assert.Equal(1, sends);
        Assert.Equal(wrongId ? VenueSlotRace.Result.Unknown : VenueSlotRace.Result.Committed, result);
    }

    /// <summary>注入同格交易拒絕、不同索引與連線逾時。只有同格拒絕可搭配另一方確認成功。</summary>
    [Fact]
    public void VenueRace_NeverTreatsWrongRequestOrLostReplyAsExpectedConflict()
    {
        var rows = PhaseReadbackFixtures.OverlappingBookings("g301").Right;
        var fault = new FaultException<OrganizationServiceFault>(
            new ExecuteTransactionFault { ErrorCode = unchecked((int)0x80060892), FaultedRequestIndex = 1 });
        var loss = VenueSlotRace.Send(_ => throw fault, rows, 1);
        Assert.Equal(VenueSlotRace.Result.OverlapRejected, loss);
        Assert.Equal(0, VenueSlotRace.Winner(VenueSlotRace.Result.Committed, loss));
        Assert.Equal(1, VenueSlotRace.Winner(loss, VenueSlotRace.Result.Committed));
        Assert.Throws<FaultException<OrganizationServiceFault>>(() => VenueSlotRace.Send(_ => throw fault, rows, 2));
        Assert.Throws<TimeoutException>(() => VenueSlotRace.Send(_ => throw new TimeoutException(), rows, 1));
        Assert.Throws<InvalidDataException>(() => VenueSlotRace.Winner(VenueSlotRace.Result.Unknown, loss));
        Assert.Throws<InvalidDataException>(() => VenueSlotRace.Winner(VenueSlotRace.Result.Committed, VenueSlotRace.Result.Committed));
        Assert.Throws<InvalidDataException>(() => VenueSlotRace.Winner(loss, loss));
    }

    /// <summary>兩個假傳輸各自阻塞到對方已送達，證明共用派送器可重疊且兩方完成後才交還。</summary>
    [Fact]
    public async Task VenueRace_SendsBothContendersAndDrainsBeforeReturning()
    {
        var fixture = PhaseReadbackFixtures.OverlappingBookings("g301");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var transport = new Barrier(2);
        var completed = 0;
        var outcomes = await VenueSlotRace.RunPairAsync(fixture, request => Respond(request, fixture.Left, true),
            request => Respond(request, fixture.Right, false), TimeSpan.FromSeconds(5), deadline.Token);

        Assert.Equal(2, completed);
        Assert.Equal(0, VenueSlotRace.Winner(outcomes[0], outcomes[1]));

        OrganizationResponse Respond(OrganizationRequest request, Entity[] rows, bool wins)
        {
            var actual = Assert.IsType<ExecuteTransactionRequest>(request).Requests.Cast<CreateRequest>();
            Assert.Equal(rows.Select(row => row.Id), actual.Select(create => create.Target.Id));
            Assert.True(transport.SignalAndWait(TimeSpan.FromSeconds(5), deadline.Token));
            Interlocked.Increment(ref completed);
            if (!wins)
                throw new FaultException<OrganizationServiceFault>(
                    new ExecuteTransactionFault { ErrorCode = unchecked((int)0x80060892), FaultedRequestIndex = 1 });
            return CreateReply(rows);
        }
    }

    /// <summary>依傳入順序建立合成交易回覆，可注入錯主鍵而不改動原本候選。</summary>
    private static ExecuteTransactionResponse CreateReply(Entity[] rows, bool wrongId = false)
    {
        var responses = new OrganizationResponseCollection();
        for (var index = 0; index < rows.Length; index++)
        {
            var created = new CreateResponse();
            created.Results["id"] = wrongId && index == 0 ? rows[1].Id : rows[index].Id;
            responses.Add(created);
        }
        return new ExecuteTransactionResponse { Results = { ["Responses"] = responses } };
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
