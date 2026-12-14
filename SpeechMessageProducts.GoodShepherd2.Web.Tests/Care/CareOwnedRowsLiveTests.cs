/*
檔案整體說明
目的與定位：G2-3 在核定 goodshepherd20 的 F12 g201 以正式交易資料層驗證任務、派送意圖及結果日誌。
主要功能與流程：先驗入口鎖、組織、清冊、教會及 Published 契約，再以全新識別建立兩個合成會友、原小組和三筆關懷列。
同一交易逐筆讀回後反序移除，任一建立或刪除失敗都由 D365 回滾，交易外逐筆確認零殘留。讀回驗證涵蓋原受眾、
操作鍵、選項、時間及日誌重送分類。資料層沿用正式欄位與原鍵產生器，跨包權威與派送流程由第二輪驗證。
使用邊界與維護：本案僅持有三分鐘期限、組態與容器，組織租約由共用入口同步借還，結束依反序釋放。
未知結果保留本輪隨機識別供對帳，禁止重送交易。所有合成識別僅屬本案，清理僅指向同交易成功建立的六個主鍵。
*/
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd.Core.CareTasks;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using SpeechMessageProducts.GoodShepherd2.Web.Care;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Care;

/// <summary>只允許線 B 共用安全入口執行，核對自有表的原子建立、正式讀回及精確清理。</summary>
[Trait("Category", "LiveGS2")]
[Trait("WP", "G2-3")]
public sealed class CareOwnedRowsLiveTests(ITestOutputHelper output)
{
    /// <summary>合成任務使用相異的對象與小組長，驗證正式資料列映射與原操作重播判定。</summary>
    [Fact]
    public async Task TaskDeliveryAndLog_PersistReadAndRemoveWithinOneTransaction()
    {
        var common = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        var owner = File.ReadAllText(Path.Combine(common, "lanes", "gs2", "test-env-d365.lock"));
        Assert.Equal("G2-3", Environment.GetEnvironmentVariable("GS2_D365_READBACK"));
        Assert.StartsWith("lane=B wp=G2-3 start=", owner, StringComparison.Ordinal);
        Assert.Contains(" purpose=LiveGS2-", owner, StringComparison.Ordinal);
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(common, "evidence", "gs2", "G1-7",
            "cx008-g201-handoff", "g201.json")));
        var root = manifest.RootElement;
        Assert.Equal("goodshepherd20", root.GetProperty("organization").GetString());
        Assert.Equal("GoodShepherd2", root.GetProperty("product").GetString());
        Assert.Equal("g201", root.GetProperty("code").GetString());
        Assert.Equal("confirmed", root.GetProperty("creationOutcome").GetString());
        var church = root.GetProperty("records").EnumerateArray().Single(item =>
            item.GetProperty("entity").GetString() == "account").GetProperty("id").GetGuid();
        Assert.NotEqual(Guid.Empty, church);
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var configuration = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var settings = (IDisposable)configuration;
        await using var provider = new ServiceCollection().AddToolUtility(configuration, "GoodShepherd2").BuildServiceProvider();
        var scope = new AttendanceScope(D365CareTaskTransactions.GoodsShepherd20Organization, church);
        GoodShepherd2SchedulingCrmLease.Execute(provider.GetRequiredService<IDataverseConnectionManager>(),
            scope.OrganizationId, sdk =>
            {
                D365CareDetectionSource.VerifyChurch(sdk, church, deadline.Token);
                Assert.Equal("g201", sdk.Retrieve("account", church, new ColumnSet("new_tenantcode"))
                    .GetAttributeValue<string>("new_tenantcode"));
                Assert.Empty(D365CareTaskTransactions.ReadCoreSchemaReadiness(sdk));
                Assert.Empty(D365CareSchemaCapability.ReadOutboxSchemaBlockers(sdk));
                Run(sdk, scope, deadline.Token);
                return true;
            }, deadline.Token);
    }

    /// <summary>只將本輪隨機父列與正式資料層產生的子列納入一次交易。驗證前先確認所有主鍵均已移除。</summary>
    private void Run(IOrganizationService sdk, AttendanceScope scope, CancellationToken ct)
    {
        var tenant = new EntityReference("account", scope.ChurchId);
        var tag = $"B23{Guid.NewGuid():N}";
        Entity Person() => new("contact", Guid.NewGuid()) { ["lastname"] = tag, ["parentcustomerid"] = tenant };
        var member = Person();
        var leader = Person();
        var group = new Entity("new_pastoralnode", Guid.NewGuid()) { ["new_name"] = tag, ["new_code"] = tag, ["new_tenantid"] = tenant };
        var now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var week = DateTime.SpecifyKind(now.UtcDateTime.Date.AddDays(-(int)now.UtcDateTime.DayOfWeek), DateTimeKind.Unspecified);
        var key = new CareTaskKey(scope, member.Id, CareTaskReason.ConsecutiveAbsences, week);
        var worker = new CareWorker(scope, group.Id, leader.Id, CareWorkerRole.GroupLeader);
        var delivery = new CareDeliveryIntent(DeterministicGuid.Create("Gs2.Care.Delivery.v1", key.GetTaskId(), 0),
            key.GetTaskId(), CareEscalationLevel.Group, worker);
        var command = new CareTaskCreate(key, now, now.AddDays(7), delivery);
        var (task, intent) = D365CareTaskTransactions.CreateRows(new D365CareCreateCandidate(command,
            group.Id, "201", "G23-offline", "0000000000000000001"));
        var operation = Guid.NewGuid();
        var expected = new CareTaskSnapshot(task.Target.Id, key, group.Id, leader.Id, CareTaskStatus.Pending,
            delivery.Level, now, command.DueAtUtc, 1);
        var result = new CareResultWrite(expected, worker, D365CareTransactionCandidates.CreateCareLogId(task.Target.Id, operation),
            CareResultCode.Contacted, false, now) { OperationId = operation };
        var log = D365CareTaskTransactions.CreateLogRow(result);
        var originalResult = new D365CareResultCandidate(result, operation);
        Entity[] rows = [member, leader, group, task.Target, intent.Target, log.Target];
        output.WriteLine("G2-3 " + string.Join(",", rows.Select(row => $"{row.LogicalName}:{row.Id:D}")));
        var transaction = new ExecuteTransactionRequest { Requests = [], ReturnResponses = true };
        foreach (var row in rows.Take(3))
            transaction.Requests.Add(new CreateRequest { Target = row });
        transaction.Requests.Add(task);
        transaction.Requests.Add(intent);
        transaction.Requests.Add(log);
        foreach (var row in rows.Skip(3).Take(2))
            transaction.Requests.Add(new RetrieveMultipleRequest { Query = Exact(row, new ColumnSet(row.Attributes.Keys.ToArray())) });
        transaction.Requests.Add(new RetrieveMultipleRequest { Query = D365CareTaskTransactions.ReceiptQuery(originalResult) });
        foreach (var row in rows.Reverse())
            transaction.Requests.Add(new DeleteRequest { Target = row.ToEntityReference() });
        ct.ThrowIfCancellationRequested();
        var response = Assert.IsType<ExecuteTransactionResponse>(sdk.Execute(transaction));
        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            var remaining = sdk.RetrieveMultiple(Exact(row, new ColumnSet(false)));
            Assert.False(remaining.MoreRecords);
            Assert.Empty(remaining.Entities);
        }
        for (int i = 0; i < 3; i++)
        {
            var original = rows[3 + i];
            var read = Assert.IsType<RetrieveMultipleResponse>(response.Responses[rows.Length + i]).EntityCollection;
            Assert.False(read.MoreRecords);
            var actual = Assert.Single(read.Entities);
            Assert.Equal(original.Id, actual.Id);
            Assert.Equal(original.LogicalName, actual.LogicalName);
            foreach (var field in original.Attributes)
            {
                if (field.Value is EntityReference target)
                {
                    var found = Assert.IsType<EntityReference>(actual[field.Key]);
                    Assert.Equal(target.LogicalName, found.LogicalName);
                    Assert.Equal(target.Id, found.Id);
                }
                else Assert.Equal(field.Value, actual[field.Key]);
            }
            if (original == log.Target)
                Assert.True(D365CareTaskTransactions.MatchesReceipt(originalResult, read));
        }
        output.WriteLine("G2-3 g201 自有列 3/3，交易外確認六筆主鍵零殘留。");
    }

    /// <summary>查詢只含原表原主鍵，最多兩筆供偵測衝突。清理後只查主鍵。</summary>
    private static QueryExpression Exact(Entity row, ColumnSet columns)
    {
        var query = new QueryExpression(row.LogicalName) { TopCount = 2, ColumnSet = columns };
        query.Criteria.AddCondition(row.LogicalName + "id", ConditionOperator.Equal, row.Id);
        return query;
    }
}
