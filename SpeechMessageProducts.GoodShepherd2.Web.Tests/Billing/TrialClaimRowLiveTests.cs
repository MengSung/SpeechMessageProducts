/*
檔案整體說明
目的與定位：只在 goodshepherd20 核定的 g201 測試教會，驗證 G4-2 正式試用領件資料層能寫入與重播同一列。
主要功能與流程：由安全入口獨占測試窗口，從已核准清冊解析 Account，重驗組織與教會旗標。使用本輪獨有的世代、
領件與操作識別建立合成列，再以相同輸入模擬回覆遺失，獨立 SDK 查詢驗證唯一結果與兩個 Account 關聯。
使用邊界與維護：不改 Account 或任何實際付款、排程與宮格，不授權銀行操作。只驗自有領件儲存，不代表完整生命週期驗收。
資源生命週期與驗證：每次查核獨立借還短租約；即使建立回覆遺失也在 finally 核對主鍵、操作、教會、世代與版本，
寫入前持久化本輪識別，按 RowVersion 刪除本輪唯一列並重查零殘留。不以時間區間或名稱廣泛清理；容器及設定先於操作鎖反序釋放。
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

/// <summary>以原操作重送檢查雙鍵冪等性，使用獨立查詢核對領件列，禁止觸發付款或清理既有試用。</summary>
public sealed class TrialClaimRowLiveTests(ITestOutputHelper output)
{
    /// <summary>獨立驗證已發布欄鍵，保留 SDK 原始欄序。缺少交易權威所拋的例外不得掩蓋結構差異。</summary>
    [Fact]
    [Trait("Category", "LiveGS2")]
    [Trait("Kind", "D365Readback")]
    [Trait("WP", "G4-2-Schema")]
    public void VerifyPublishedContract()
    {
        using var handle = G1ApplicationLiveLock.OpenD365("G4-2-Schema");
        var config = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var configOwner = (IDisposable)config;
        using var provider = new ServiceCollection().AddToolUtility(config, "GoodShepherd2").BuildServiceProvider();
        var manager = provider.GetRequiredService<IDataverseConnectionManager>();
        GoodShepherd2SchedulingCrmLease.Execute(manager, new Guid("ec4d281b-bbe7-f111-8cce-00155d007916"), service =>
        {
            QuotaLedgerLiveTests.VerifyOrganization(service);
            foreach (string table in (ReadOnlySpan<string>)["new_gs2trialclaim", "new_gs2cleanupresource",
                "new_gs2menuswap", "new_gs2trialjob", "new_gs2lifecycleincident"])
            {
                var metadata = ((RetrieveEntityResponse)service.Execute(new RetrieveEntityRequest
                {
                    LogicalName = table, RetrieveAsIfPublished = false,
                    EntityFilters = Microsoft.Xrm.Sdk.Metadata.EntityFilters.All
                })).EntityMetadata;
                foreach (var key in metadata.Keys)
                    output.WriteLine($"{key.LogicalName} {key.EntityKeyIndexStatus} {string.Join(",", key.KeyAttributes)}");
            }
            D365TrialLifecycleStore.RequirePublishedContract(service);
            return true;
        }, CancellationToken.None);
    }

    /// <summary>同一組隨機識別只允許首次建立；若重播另生一筆或清理有殘留，本輪必須失敗。</summary>
    [Fact]
    [Trait("Category", "LiveGS2")]
    [Trait("WP", "G4-2-Claim")]
    public void Claim_CreateReplayAndCleanExactRow()
    {
        using var handle = G1ApplicationLiveLock.OpenD365("G4-2-Claim");
        var tenant = QuotaLedgerLiveTests.ReadTenant(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)
            + Path.DirectorySeparatorChar + "SpeechMessage");
        var config = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var configOwner = (IDisposable)config;
        using var provider = new ServiceCollection().AddToolUtility(config, "GoodShepherd2").BuildServiceProvider();
        var manager = provider.GetRequiredService<IDataverseConnectionManager>();
        Guid org = new("ec4d281b-bbe7-f111-8cce-00155d007916");
        var store = new D365TrialLifecycleStore(manager, new SchedulingOptions("GoodShepherd2", org,
            "Data Source=tcp:D365APP01,1433;Initial Catalog=GoodShepherd2Platform;Integrated Security=True;Encrypt=Strict"));
        var claim = Guid.NewGuid();
        var operation = Guid.NewGuid();
        long generation = Random.Shared.NextInt64(1L << 60, long.MaxValue);
        var instant = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        const string table = "new_gs2trialclaim";

        (Guid, bool) Persist() => store.PersistClaimRow(new LifecycleScope(org, tenant), tenant, generation,
            claim, operation, TrialMaintenanceAction.Cancel, instant, CancellationToken.None);

        int Check(bool cleanup) => GoodShepherd2SchedulingCrmLease.Execute(manager, org, service =>
        {
            QuotaLedgerLiveTests.VerifyOrganization(service);
            QuotaLedgerLiveTests.VerifyTestTenant(service, tenant);
            var query = new QueryExpression(table)
            {
                TopCount = 2,
                ColumnSet = new ColumnSet("new_tenantid", "new_trialid", "new_generation", "new_operationid",
                    "new_action", "new_claimstatus", "versionnumber"),
                Criteria = new FilterExpression(LogicalOperator.And)
            };
            query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, tenant);
            var identity = query.Criteria.AddFilter(LogicalOperator.Or);
            identity.AddCondition(table + "id", ConditionOperator.Equal, claim);
            identity.AddCondition("new_operationid", ConditionOperator.Equal, operation.ToString("D"));
            var rows = service.RetrieveMultiple(query).Entities;
            if (rows.Count == 0) return 0;
            var row = Assert.Single(rows);
            Assert.Equal(claim, row.Id);
            Assert.Equal(operation.ToString("D"), row.GetAttributeValue<string>("new_operationid"));
            Assert.Equal(generation.ToString("D19", CultureInfo.InvariantCulture), row.GetAttributeValue<string>("new_generation"));
            Assert.Equal(new EntityReference("account", tenant), row.GetAttributeValue<EntityReference>("new_tenantid"));
            Assert.Equal(new EntityReference("account", tenant), row.GetAttributeValue<EntityReference>("new_trialid"));
            Assert.Equal(100000001, row.GetAttributeValue<OptionSetValue>("new_action").Value);
            Assert.Equal(100000000, row.GetAttributeValue<OptionSetValue>("new_claimstatus").Value);
            if (!cleanup) return 1;
            Assert.False(string.IsNullOrWhiteSpace(row.RowVersion));
            service.Execute(new DeleteRequest
            {
                Target = new EntityReference(table, claim) { RowVersion = row.RowVersion },
                ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
            });
            Assert.Empty(service.RetrieveMultiple(query).Entities);
            return 1;
        }, CancellationToken.None);

        Assert.Equal(0, Check(false));
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SpeechMessage", "evidence", "gs2", "G4-2", "claim-" + operation.ToString("N"));
        T01WebhookProbe.RequireOrdinaryPath(directory);
        Directory.CreateDirectory(directory);
        // 先將原鍵保存到本機，讓程序中斷或清理失聯時可精確對帳，禁止另建替代交易。
        void Save(string file, object value)
        {
            var path = Path.Combine(directory, file);
            T01WebhookProbe.RequireOrdinaryPath(path);
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            System.Text.Json.JsonSerializer.Serialize(stream, value);
            stream.Flush(flushToDisk: true);
        }
        Save("intent.json", new { org, tenant, claim, operation, generation, instant });
        int deleted;
        try
        {
            Assert.Equal((claim, true), Persist());
            Assert.Equal((claim, false), Persist());
            Assert.Equal(1, Check(false));
        }
        finally
        {
            deleted = Check(true);
            Save("cleanup.json", new { claim, deleted, remaining = 0 });
        }
        Assert.Equal(1, deleted);
        output.WriteLine("goodshepherd20 g201 G4-2 claim created=1 replay=1 read=1 deleted=1 remaining=0 BankRequests=0");
    }
}
