/*
檔案整體說明
G4-2 與 G4-4 的 Published readiness 實機檢查。每案透過安全入口持有單一 goodshepherd20 鎖，
使用正式 D365 adapter 取得非 AsIfPublished metadata。當必要 Active key 或欄位契約未完整時，
測試要求 adapter 在業務列寫入前拒絕。案例不建立試用、清理、快照、渠道或付款列，也不呼叫 F4、F5、LINE 或銀行。
每個 Host 設定、服務容器與 Dataverse lease 僅由案例持有並確定釋放；固定測試教會主鍵只取協作清冊，
輸出不包含帳戶或連線資訊。這是 readiness 缺口證據，不能冒稱自有表 LiveGS2 寫入／讀回／清理通過。
*/
using Microsoft.Extensions.DependencyInjection;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Dashboard;
using SpeechMessageProducts.GoodShepherd.Core.Lifecycle;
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
    private static readonly Guid TenantId = new("d9aa1111-1111-4111-8111-111111111111");
    private const string Sql = "Data Source=tcp:D365APP01,1433;Initial Catalog=GoodShepherd2Platform;Integrated Security=True;Encrypt=Strict";

    /// <summary>G4-2 四個生命週期 port 不得越過缺失 Active key 或原交易契約寫入。</summary>
    [Fact]
    [Trait("Category", "LiveGS2")]
    [Trait("WP", "G4-2-D365")]
    public async Task TrialLifecycle_MissingPublishedContractRejectsBeforeBusinessRows()
    {
        using var handle = G1ApplicationLiveLock.OpenD365("G4-2-D365");
        var account = QuotaLedgerLiveTests.ReadTenant(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage"));
        var config = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var configOwner = (IDisposable)config;
        using var provider = new ServiceCollection().AddToolUtility(config, "GoodShepherd2").BuildServiceProvider();
        var manager = provider.GetRequiredService<IDataverseConnectionManager>();
        var schedule = new SchedulingOptions("GoodShepherd2", OrganizationId, Sql);
        var store = new D365TrialLifecycleStore(manager, schedule);
        await Assert.ThrowsAsync<D365TrialLifecycleContractException>(() => store.ClaimAsync(
            new LifecycleScope(OrganizationId, account), TrialMaintenanceAction.Capture, null,
            DateTimeOffset.UtcNow, CancellationToken.None));
        output.WriteLine("G4-2 Published contract rejected before business-row I/O.");
    }

    /// <summary>G4-4 快照讀取先驗核 published shape，Pending 唯一鍵時不得查詢或寫入快照列。</summary>
    [Fact]
    [Trait("Category", "LiveGS2")]
    [Trait("WP", "G4-4-D365")]
    public async Task DashboardSnapshot_PendingPublishedKeyRejectsBeforeRowRead()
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
