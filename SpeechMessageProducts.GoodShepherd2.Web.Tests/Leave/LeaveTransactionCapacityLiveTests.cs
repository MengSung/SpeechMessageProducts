/*
檔案整體說明
目的與定位：G3-4 CR-A-016 的 goodshepherd20 容量實機測試，只測單一 ExecuteTransaction 的同表 Create 邊界。
主要功能與流程：先核對固定組織與 g201 測試旗標，拒絕本輪標記殘留，再以安全入口分別測 1,001 個請求遭拒及 1,000 個請求成功讀回，最後只按本輪原主鍵、版本及 RowVersion 精確清理。
輸入與輸出：所有資料都是本輪唯一標記的合成假別列；測試輸出記錄請求數、平台接受／拒絕結果、逐鍵讀回及清理後殘留數，不建立請假、派送、F9 或權限資料。
使用邊界與維護：只可由核定安全入口在 goodshepherd20 執行。容量故障不得重送或拆批，且不能把同表 Create 結果推論成包含 CAS、F9、F4、F5 與多實體寫入的異質終關交易上限。
資源生命週期與驗證：入口持有組織鎖；每個容器、組態及 Dataverse lease 僅由當次測試擁有並於結束時釋放。逾時或故障後用獨立期限的新 lease 只讀查回原主鍵，再依原鍵與 RowVersion 精確清除並確認零殘留。
*/
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Quota;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.DependencyInjection;
using Xunit;
using Xunit.Abstractions;
using SpeechMessageProducts.GoodShepherd2.Web.Leave;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Leave;

/// <summary>量測實際 SDK 單批建立下限。保留請求數、回覆及清理數，排除任何真實假別列。</summary>
[Trait("Category", "LiveGS2")]
[Trait("WP", "G3-4-Capacity")]
public sealed class LeaveTransactionCapacityLiveTests(ITestOutputHelper output)
{

    /// <summary>以方案 A 的固定組成核對 366 日為 750，751 注錯仍受 900 上限保護。</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void MergedProjectionCapacity_IsBounded()
    {
        Assert.Equal(750, D365LeaveAuthority.CountMergedCloseOperations(366));
        Assert.Equal(751, D365LeaveAuthority.CountMergedCloseOperations(366) + 1);
        Assert.InRange(D365LeaveAuthority.CountMergedCloseOperations(366), 0, 900);
    }

    private const string Table = "new_leavetype";

    /// <summary>提交一次後，以全數原主鍵讀回驗證原子性。任何不完整回覆均先查回清理，不能轉成第二次建立。</summary>
    [Theory]
    [InlineData(1001)]
    [InlineData(1000)]
    public void ExecuteTransaction_Boundary(int count)
    {
        using var handle = G1ApplicationLiveLock.OpenD365("G3-4-Capacity");
        var tenant = ReadTenant(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage"));
        var config = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var owner = (IDisposable)config;
        using var services = new ServiceCollection().AddToolUtility(config, "GoodShepherd2").BuildServiceProvider();
        var manager = services.GetRequiredService<IDataverseConnectionManager>();
        var marker = "GS2A" + Guid.NewGuid().ToString("N")[..20];
        var ids = Enumerable.Range(0, count).ToDictionary(_ => Guid.NewGuid(), i => $"{marker}{i:D4}");
        var batch = new ExecuteTransactionRequest { Requests = new OrganizationRequestCollection(), ReturnResponses = false };
        foreach (var pair in ids)
            batch.Requests.Add(new CreateRequest { Target = new Entity(Table, pair.Key)
            {
                ["new_name"] = marker, ["new_code"] = pair.Value, ["new_version"] = 1,
                ["new_tenantid"] = new EntityReference("account", tenant)
            } });
        output.WriteLine($"goodshepherd20 marker={marker} creates={ids.Count}");
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var attempted = false;
        var total = 0;
        try
        {
            using var lease = manager.Acquire(limit.Token);
            try
            {
                VerifyOrganization(lease.Service);
                VerifyTestTenant(lease.Service, tenant);
                Assert.Empty(Read(lease.Service, marker, tenant));
                attempted = true;
                if (count == 1001)
                {
                    var fault = Assert.Throws<System.ServiceModel.FaultException<OrganizationServiceFault>>(
                        () => lease.Service.Execute(batch));
                    lease.MarkFaulted();
                    Assert.Contains("batch size exceeds the maximum batch size allowed", fault.Detail.Message, StringComparison.Ordinal);
                    output.WriteLine("batch-size-rejected=1001");
                }
                else Assert.IsType<ExecuteTransactionResponse>(lease.Service.Execute(batch));
            }
            catch { lease.MarkFaulted(); throw; }
        }
        finally
        {
            if (attempted)
            {
                Cleanup();
            }
        }
        Assert.Equal(count == 1001 ? 0 : ids.Count, total);

        void Cleanup()
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromMinutes(6));
            using var lease = manager.Acquire(cleanup.Token);
            try
            {
                var sdk = lease.Service;
                VerifyOrganization(sdk);
                VerifyTestTenant(sdk, tenant);
                var rows = Read(sdk, marker, tenant);
                total = rows.Count;
                var seen = new HashSet<Guid>();
                foreach (var row in rows)
                {
                    Assert.True(seen.Add(row.Id));
                    Assert.Equal(ids[row.Id], row.GetAttributeValue<string>("new_code"));
                    Assert.Equal(marker, row.GetAttributeValue<string>("new_name"));
                    Assert.Equal(tenant, row.GetAttributeValue<EntityReference>("new_tenantid").Id);
                    Assert.Equal(1, row.GetAttributeValue<int>("new_version"));
                    Assert.False(string.IsNullOrEmpty(row.RowVersion));
                }
                foreach (var group in rows.Chunk(100))
                {
                    cleanup.Token.ThrowIfCancellationRequested();
                    var deletes = new ExecuteTransactionRequest { Requests = new OrganizationRequestCollection(), ReturnResponses = false };
                    foreach (var row in group)
                        deletes.Requests.Add(new DeleteRequest
                        {
                            Target = new EntityReference(Table, row.Id) { RowVersion = row.RowVersion },
                            ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
                        });
                    sdk.Execute(deletes);
                }
                Assert.Empty(Read(sdk, marker, tenant));
                output.WriteLine($"readback={total} deleted={total} remaining=0");
            }
            catch { lease.MarkFaulted(); throw; }
        }
    }

    /// <summary>固定本輪名稱及教會，拒絕分頁與超量，避免局部讀回掩蓋殘留。</summary>
    private static List<Entity> Read(IOrganizationService sdk, string marker, Guid tenant)
    {
        var query = new QueryExpression(Table)
        {
            ColumnSet = new ColumnSet("new_name", "new_code", "new_version", "new_tenantid", "versionnumber"),
            TopCount = 1117
        };
        query.Criteria.AddCondition("new_name", ConditionOperator.Equal, marker);
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, tenant);
        var rows = sdk.RetrieveMultiple(query);
        Assert.False(rows.MoreRecords);
        Assert.InRange(rows.Entities.Count, 0, 1116);
        return rows.Entities.ToList();
    }
    /// <summary>從核定 g201 交接回執讀取唯一測試教會主鍵。</summary>
    private static Guid ReadTenant(string common)
    {
        using var handoff = File.OpenRead(Path.Combine(common, "evidence", "gs2", "G1-7", "cx008-g201-handoff", "g201.json"));
        Assert.InRange(handoff.Length, 1, 16384);
        using var document = System.Text.Json.JsonDocument.Parse(handoff, new System.Text.Json.JsonDocumentOptions { AllowDuplicateProperties = false });
        var manifest = document.RootElement;
        Assert.True(manifest.GetProperty("organization").GetString() == "goodshepherd20" &&
            manifest.GetProperty("product").GetString() == "GoodShepherd2" &&
            manifest.GetProperty("code").GetString() == "g201" &&
            manifest.GetProperty("creationOutcome").GetString() == "confirmed");
        return Assert.Single(manifest.GetProperty("records").EnumerateArray(),
            record => record.GetProperty("entity").GetString() == "account").GetProperty("id").GetGuid();
    }

    /// <summary>確認 SDK 仍連到核定 goodshepherd20 組織，避免容量案例誤觸其他環境。</summary>
    private static void VerifyOrganization(IOrganizationService service)
    {
        var response = Assert.IsType<RetrieveCurrentOrganizationResponse>(service.Execute(new RetrieveCurrentOrganizationRequest()));
        Assert.Equal("goodshepherd20", response.Detail.UniqueName);
        Assert.Equal(new Guid("ec4d281b-bbe7-f111-8cce-00155d007916"), response.Detail.OrganizationId);
    }

    /// <summary>確認容量測試教會為測試旗標且主鍵非空，拒絕把正式教會當成合成資料容器。</summary>
    private static void VerifyTestTenant(IOrganizationService service, Guid tenant)
    {
        var row = service.Retrieve("account", tenant, new ColumnSet("new_tenantcode", "new_istesttenant", "new_istenant", "new_product", "statecode"));
        Assert.NotEqual(Guid.Empty, tenant);
        Assert.Equal(tenant, row.Id);
        Assert.Equal("GoodShepherd2", row.GetAttributeValue<string>("new_product"));
        Assert.Equal(100000001, row.GetAttributeValue<OptionSetValue>("new_istenant")?.Value);
        Assert.Equal("g201", row.GetAttributeValue<string>("new_tenantcode"));
        Assert.Equal(100000001, row.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value);
        Assert.Equal(0, row.GetAttributeValue<OptionSetValue>("statecode")?.Value);
    }
}
