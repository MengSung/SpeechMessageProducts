/*
檔案整體說明
目的與定位：G4-2 與 G4-4 的 goodshepherd20 Published readiness 實機測試，依安全測試入口指定工作包執行。
主要功能與流程：正式 D365 adapter 取得非 AsIfPublished metadata，先驗必要欄位及 Active key，G4-2 核對原商戶欄、工作選項及教會的合成測試前置條件，禁止呼叫可寫入的領件入口；G4-4 僅對其核定測試 scope 執行唯讀查詢。
輸入與輸出：輸入只來自測試組織的 Published 結構及協作目錄核定測試教會主鍵；輸出限固定 readiness 結論，不記錄帳戶或連線設定。
使用邊界與維護：每案持有單一 goodshepherd20 鎖，不建立試用、清理、快照、渠道或付款列，也不呼叫 F4、F5、LINE 或銀行；缺欄鍵時不得執行業務列 I/O。
資源生命週期與驗證：每個 Host 設定、服務容器與 Dataverse lease 僅由案例持有並在 using 範圍結束時釋放；失敗時 lease 標記故障後歸還。readiness 缺口回執不能冒稱自有表 LiveGS2 寫入／讀回／清理通過。
*/
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Dashboard;
using SpeechMessageProducts.GoodShepherd2.Web.Billing;
using SpeechMessageProducts.GoodShepherd2.Web.Dashboard;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Quota;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Billing;

/// <summary>只驗證已發布契約守門。缺欄鍵時保持無業務列副作用。</summary>
public sealed class LifecycleReadinessLiveTests(ITestOutputHelper output)
{
    private static readonly Guid OrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");
    private const string Sql = "Data Source=tcp:D365APP01,1433;Initial Catalog=GoodShepherd2Platform;Integrated Security=True;Encrypt=Strict";

    /// <summary>核對 CR-A-020／021 新增契約與測試教會前置。輸出僅限存在性與筆數上界，不呼叫首次領件或外部服務。</summary>
    [Fact]
    [Trait("Category", "LiveGS2")]
    [Trait("Kind", "D365Readback")]
    [Trait("WP", "G4-2-D365")]
    public async Task TrialLifecycle_VerifyPublishedBindingAndJobPrerequisites()
    {
        using var handle = G1ApplicationLiveLock.OpenD365("G4-2-D365");
        var account = QuotaLedgerLiveTests.ReadTenant(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage"));
        var config = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var configOwner = (IDisposable)config;
        await using var provider = new ServiceCollection().AddToolUtility(config, "GoodShepherd2").BuildServiceProvider();
        var manager = provider.GetRequiredService<IDataverseConnectionManager>();
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var ct = deadline.Token;
        var prerequisites = GoodShepherd2SchedulingCrmLease.Execute(manager, OrganizationId, service =>
        {
            QuotaLedgerLiveTests.VerifyOrganization(service);
            D365TrialLifecycleStore.RequirePublishedContract(service, requireTrialJobs: true);
            D365TrialLifecycleStore.RequireOriginalBindingSchema(service, ct);
            QuotaLedgerLiveTests.VerifyTestTenant(service, account);
            var row = service.Retrieve("account", account, new ColumnSet("new_trialgeneration", "new_channelslot",
                "new_trialenddate", "new_lifecyclestatus"));
            ct.ThrowIfCancellationRequested();
            Assert.Equal(account, row.Id);
            var query = new QueryExpression("new_paymentintent") { TopCount = 2, ColumnSet = new ColumnSet(false) };
            query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, account);
            query.Criteria.AddCondition("new_purpose", ConditionOperator.Equal, 100000000);
            var orders = service.RetrieveMultiple(query);
            ct.ThrowIfCancellationRequested();
            return new
            {
                slot = row.GetAttributeValue<EntityReference>("new_channelslot") is { LogicalName: "new_channelslot" },
                generation = row.Contains("new_trialgeneration"), end = row.Contains("new_trialenddate"),
                trial = row.GetAttributeValue<OptionSetValue>("new_lifecyclestatus")?.Value == 100000002,
                intentCountCappedAtTwo = orders.Entities.Count
            };
        }, ct);
        output.WriteLine(System.Text.Json.JsonSerializer.Serialize(prerequisites));
    }

    /// <summary>G4-4 快照讀取驗核現行 published shape 後只讀查詢固定測試 scope，不執行任何業務寫入。</summary>
    [Fact]
    [Trait("Category", "LiveGS2")]
    [Trait("WP", "G4-4-D365")]
    public async Task DashboardSnapshot_ReadsTestScopeWithoutWriting()
    {
        using var handle = G1ApplicationLiveLock.OpenD365("G4-4-D365");
        var tenant = QuotaLedgerLiveTests.ReadTenant(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage"));
        var config = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var configOwner = (IDisposable)config;
        using var provider = new ServiceCollection().AddToolUtility(config, "GoodShepherd2").BuildServiceProvider();
        var manager = provider.GetRequiredService<IDataverseConnectionManager>();
        var schedule = new SchedulingOptions("GoodShepherd2", OrganizationId, Sql);
        var bindingId = Guid.NewGuid();
        var scope = new DashboardScope("GoodShepherd2", OrganizationId, tenant);
        var authority = new D365DashboardDataAuthority(manager, schedule, new DashboardDataBinding(tenant, bindingId));
        var current = await authority.ReadLatestAsync(scope, CancellationToken.None);
        Assert.Null(current);
        output.WriteLine("G4-4 Published snapshot schema verified; no existing snapshot row for the test scope.");
    }
}
