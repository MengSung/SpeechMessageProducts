/*
 * 檔案整體說明
 * 目的與定位：G4-2 限 goodshepherd20 的 g201，驗正式清理權威的異常保存與重播，不執行資源刪除工作。
 * 主要流程：先驗已發布結構、測試教會與當前世代；只建立本輪隨機資源的工作列，呼叫兩次正式介面，
 * 核對同一事件的唯一主鍵及版本。原世代非空不覆寫，空值才用本輪隨機世代與工作列同交易建立。
 * 使用邊界與維護：寫入前持久化原鍵，回覆遺失也按教會、世代、主鍵與操作查證；最後在獨立期限內
 * 反序 CAS 刪除本輪兩列並同交易還原暫填的空世代，讀回零筆及原值，租約、容器與組態均在釋放測試鎖前排空。不送銀行、LINE 或排程。
 * 僅證明清理異常路徑，不能代替四介面完整實機驗收或跨包權威。
 */
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Lifecycle;
using SpeechMessageProducts.GoodShepherd2.Web.Billing;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Quota;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Billing;

/// <summary>以獨立短租約查證唯一異常列，測試本身只負責建立前置工作及精確回收。</summary>
public sealed class TrialCleanupIncidentLiveTests(ITestOutputHelper output)
{
    /// <summary>重送相同原資源異常，任何重複建立、原工作遭更新或殘留均令本案失敗。</summary>
    [Fact]
    [Trait("Category", "LiveGS2")]
    [Trait("WP", "G4-2-Incident")]
    public async Task CleanupIncident_ReplayAndExactCleanup()
    {
        using var handle = G1ApplicationLiveLock.OpenD365("G4-2-Incident");
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        Guid tenant = QuotaLedgerLiveTests.ReadTenant(root);
        Guid org = new("ec4d281b-bbe7-f111-8cce-00155d007916");
        var config = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var configOwner = (IDisposable)config;
        await using var provider = new ServiceCollection().AddToolUtility(config, "GoodShepherd2").BuildServiceProvider();
        var manager = provider.GetRequiredService<IDataverseConnectionManager>();
        var store = new D365TrialLifecycleStore(manager, new SchedulingOptions("GoodShepherd2", org,
            "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true"));
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = deadline.Token;
        var before = GoodShepherd2SchedulingCrmLease.Execute(manager, org, sdk =>
        {
            QuotaLedgerLiveTests.VerifyOrganization(sdk);
            QuotaLedgerLiveTests.VerifyTestTenant(sdk, tenant);
            D365TrialLifecycleStore.RequirePublishedContract(sdk);
            return ReadAccount(sdk);
        }, ct);
        var text = before.Generation ?? Random.Shared.NextInt64(1L << 60, long.MaxValue)
            .ToString("D19", CultureInfo.InvariantCulture);
        Assert.True(long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long generation) &&
            generation > 0 && generation.ToString("D19", CultureInfo.InvariantCulture) == text,
            "g201 缺可確認的試用世代，建立前停止。");
        const string work = "new_gs2cleanupresource", incident = "new_gs2lifecycleincident";
        var operation = Guid.NewGuid();
        var id = Guid.NewGuid();
        var scope = new LifecycleScope(org, tenant);
        var now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var trial = new TrialLifecycleSnapshot(scope, tenant, Guid.NewGuid(), Guid.NewGuid(), "SYNTHETIC",
            1m, "TWD", now.AddDays(-2), now.AddDays(-1), "1", TrialLifecycleState.CleanupPending) { Generation = generation };
        var resource = new CleanupResource(scope, tenant, trial.ChannelId, trial.SlotId, CleanupResourceKind.CancelJob,
            Guid.NewGuid()) { EntityLogicalName = "new_gs2trialjob" };
        var plan = new TenantCleanupPlan(trial, Guid.NewGuid(), [resource])
            { Generation = generation, OperationId = operation, Fence = 1, LeaseExpiresAtUtc = now.AddMinutes(4) };
        var anomaly = new LifecycleAnomaly(scope, tenant, LifecycleAnomalyKind.CleanupFailed, resource.ResourceId);
        var folder = Path.Combine(root, "evidence", "gs2", "G4-2", "incident-" + operation.ToString("N"));
        T01WebhookProbe.RequireOrdinaryPath(folder);
        Directory.CreateDirectory(folder);
        Save("intent.json", new { org, tenant, id, operation, generation, resource.ResourceId,
            restoreNull = before.Generation == null, before.Version });

        // 空世代只能由本輪工作列的原子建立暫填。清理時同時要求該列、隨機世代及帳戶當下版本吻合。
        (string? Generation, string Version) ReadAccount(IOrganizationService sdk)
        {
            var row = sdk.Retrieve("account", tenant, new ColumnSet("new_trialgeneration", "versionnumber"));
            Assert.True(row.LogicalName == "account" && row.Id == tenant && !string.IsNullOrWhiteSpace(row.RowVersion));
            return (row.GetAttributeValue<string>("new_trialgeneration"), row.RowVersion!);
        }

        UpdateRequest SetGeneration(string version, string? value) => new()
        {
            Target = new Entity("account", tenant) { RowVersion = version, ["new_trialgeneration"] = value },
            ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
        };

        void Save(string file, object value)
        {
            var path = Path.Combine(folder, file);
            T01WebhookProbe.RequireOrdinaryPath(path);
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            System.Text.Json.JsonSerializer.Serialize(stream, value);
            stream.Flush(true);
        }

        (Guid Id, string? Version)[] Read(IOrganizationService sdk)
        {
            QuotaLedgerLiveTests.VerifyOrganization(sdk);
            QuotaLedgerLiveTests.VerifyTestTenant(sdk, tenant);
            var rows = new List<(Guid, string?)>();
            foreach (string table in new[] { work, incident })
            {
                var query = new QueryExpression(table)
                {
                    TopCount = 2,
                    ColumnSet = new ColumnSet("new_generation", "new_trialid", "new_operationid", "new_tenantid",
                        "versionnumber", table == work ? "new_resourceid" : "new_resourcekey")
                };
                query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, tenant);
                query.Criteria.AddCondition("new_operationid", ConditionOperator.Equal, operation.ToString("D"));
                var result = sdk.RetrieveMultiple(query);
                Assert.False(result.MoreRecords);
                if (result.Entities.Count == 0) continue;
                var row = Assert.Single(result.Entities);
                Assert.Equal(table, row.LogicalName);
                Assert.True(row.Id != Guid.Empty && !string.IsNullOrWhiteSpace(row.RowVersion));
                if (table == work) Assert.Equal(id, row.Id);
                else Assert.Single(rows);
                Assert.Equal(text, row["new_generation"]);
                Assert.Equal(operation.ToString("D"), row["new_operationid"]);
                Assert.Equal(new EntityReference("account", tenant), row["new_tenantid"]);
                Assert.Equal(new EntityReference("account", tenant), row["new_trialid"]);
                Assert.Equal(resource.ResourceId.ToString("D"), row[table == work ? "new_resourceid" : "new_resourcekey"]);
                rows.Add((row.Id, row.RowVersion));
            }
            return rows.ToArray();
        }

        Assert.Empty(GoodShepherd2SchedulingCrmLease.Execute(manager, org, Read, ct));
        try
        {
            var original = GoodShepherd2SchedulingCrmLease.Execute(manager, org, sdk =>
            {
                QuotaLedgerLiveTests.VerifyOrganization(sdk);
                QuotaLedgerLiveTests.VerifyTestTenant(sdk, tenant);
                var setup = new OrganizationRequestCollection();
                if (before.Generation == null) setup.Add(SetGeneration(before.Version, text));
                setup.Add(new CreateRequest { Target = new Entity(work, id)
                {
                    ["new_name"] = "GS2-G42-" + operation.ToString("N"),
                    ["new_trialid"] = new EntityReference("account", tenant),
                    ["new_tenantid"] = new EntityReference("account", tenant),
                    ["new_operationid"] = operation.ToString("D"), ["new_generation"] = text,
                    ["new_fence"] = "0000000000000000001", ["new_leaseexpireson"] = plan.LeaseExpiresAtUtc.UtcDateTime,
                    ["new_resourceid"] = resource.ResourceId.ToString("D"), ["new_entitylogicalname"] = resource.EntityLogicalName,
                    ["new_resourcekind"] = new OptionSetValue(100000001), ["new_cleanupstatus"] = new OptionSetValue(100000001)
                } });
                ct.ThrowIfCancellationRequested();
                Assert.IsType<ExecuteTransactionResponse>(sdk.Execute(new ExecuteTransactionRequest { Requests = setup }));
                Assert.Equal(text, ReadAccount(sdk).Generation);
                return Assert.Single(Read(sdk));
            }, ct);
            await store.RecordCleanupFailureAsync(plan, anomaly, ct);
            var first = GoodShepherd2SchedulingCrmLease.Execute(manager, org, Read, ct);
            Assert.Equal(2, first.Length);
            Assert.Equal(original, first[0]);
            await store.RecordCleanupFailureAsync(plan, anomaly, ct);
            Assert.Equal(first, GoodShepherd2SchedulingCrmLease.Execute(manager, org, Read, ct));
            Save("readback.json", first.Select(r => new { r.Id, r.Version }));
        }
        finally
        {
            using var drain = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            int removed = GoodShepherd2SchedulingCrmLease.Execute(manager, org, sdk =>
            {
                var rows = Read(sdk);
                var deletes = new OrganizationRequestCollection();
                for (int i = rows.Length - 1; i >= 0; i--)
                    deletes.Add(new DeleteRequest
                    {
                        Target = new EntityReference(i == 0 ? work : incident, rows[i].Id) { RowVersion = rows[i].Version },
                        ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
                    });
                if (before.Generation == null && rows.Length > 0)
                {
                    var current = ReadAccount(sdk);
                    Assert.Equal(text, current.Generation);
                    deletes.Add(SetGeneration(current.Version, null));
                }
                if (deletes.Count > 0)
                    Assert.IsType<ExecuteTransactionResponse>(sdk.Execute(new ExecuteTransactionRequest { Requests = deletes }));
                Assert.Empty(Read(sdk));
                Assert.Equal(before.Generation, ReadAccount(sdk).Generation);
                return rows.Length;
            }, drain.Token);
            Save("cleanup.json", new { removed, remaining = 0, originalGenerationVerified = true });
        }
        output.WriteLine("G4-2 清理異常原鍵重播通過，兩列已清理，零殘留。");
    }
}
