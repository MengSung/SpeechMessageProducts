/*
檔案整體說明
目的與定位：由線 B 逐包核對 goodshepherd20 已發布欄鍵，辨識部署工具匯出排序與 SDK 原始順序差異。
主要功能與流程：安全入口以工作包選取單一唯讀案例，驗證組織後呼叫正式欄位檢查，回執只列固定缺項及鍵序。
使用邊界與維護：每案自行持有組態、容器、期限，依反向順序釋放。產品租約只涵蓋同步 SDK 操作，不保留跨案連線。
任何鍵或欄型漂移都由產品原規則拒絕。本檔只讀公開結構，沒有業務資料操作，亦不證明角色授權與交易成功。
*/
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using SpeechMessageProducts.GoodShepherd2.Web.Calendar;
using SpeechMessageProducts.GoodShepherd2.Web.Care;
using SpeechMessageProducts.GoodShepherd2.Web.Greeting;
using SpeechMessageProducts.GoodShepherd2.Web.Invoice;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.LaneB;

/// <summary>每個案例從固定測試組織取得實際欄位資訊，核對相應變更單的資料層前置條件。</summary>
[Trait("Category", "LiveGS2")]
[Trait("Kind", "D365Readback")]
public sealed class PublishedContractLiveTests(ITestOutputHelper output)
{
    private static readonly Guid Organization = D365CareSchemaCapability.GoodsShepherd20Organization;

    /// <summary>以原始鍵陣列確認關懷操作索引有效，順序由 SDK 提供，禁止對匯出欄名排序後推定。</summary>
    [Fact, Trait("WP", "G2-3-CR012")]
    public Task CareLogOperation() => VerifyAsync((manager, token) =>
        GoodShepherd2SchedulingCrmLease.Execute(manager, Organization, sdk =>
        {
            var response = (RetrieveEntityResponse)sdk.Execute(new RetrieveEntityRequest
            {
                LogicalName = "new_carelog",
                EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
                RetrieveAsIfPublished = false
            });
            var metadata = response.EntityMetadata;
            var key = metadata.Keys.Single(item => item.LogicalName == "new_ak_carelog_operation");
            output.WriteLine("Published {0} {1}", key.EntityKeyIndexStatus, string.Join(",", key.KeyAttributes));
            Assert.Equal(EntityKeyIndexStatus.Active, key.EntityKeyIndexStatus);
            Assert.True(key.KeyAttributes is ["new_operationid", "new_tenantid"]);
            var operation = metadata.Attributes.Single(field => field.LogicalName == "new_operationid");
            Assert.Equal(36, Assert.IsType<StringAttributeMetadata>(operation).MaxLength);
            Assert.Equal(AttributeRequiredLevel.ApplicationRequired, operation.RequiredLevel.Value);
            return true;
        }, token));

    /// <summary>分開判讀本人偏好與年度、每日額度，後兩者若未齊，仍應保留原拒絕條件。</summary>
    [Fact, Trait("WP", "G2-4-CR004")]
    public Task GreetingPreference() => VerifyAsync((manager, token) =>
    {
        var result = D365GreetingSchemaCapability.Read(manager, Organization, token);
        foreach (var blocker in result.Blockers) output.WriteLine(blocker);
        Assert.True(result.ContactSchemaReady);
    });

    /// <summary>只驗證投影表已發布欄鍵，業務交易與提醒仍需個別驗證。</summary>
    [Fact, Trait("WP", "G3-1-Projection")]
    public Task CalendarProjection() => VerifyAsync((manager, token) =>
    {
        var missing = GoodShepherd2SchedulingCrmLease.Execute(manager, Organization,
            sdk => D365CalendarWriteCapability.FindProjectionGaps(sdk, token), token);
        Assert.True(missing.Count == 0, string.Join(", ", missing));
    });

    /// <summary>行事曆來源、本人、提醒與封鎖日必須一起符合產品條件才能開放派送。</summary>
    [Fact, Trait("WP", "G3-1-CR007")]
    public Task CalendarSources() => VerifyAsync((manager, token) =>
    {
        var missing = GoodShepherd2SchedulingCrmLease.Execute(manager, Organization,
            sdk => D365CalendarWriteCapability.FindMissing(sdk, token), token);
        Assert.True(missing.Count == 0, string.Join(", ", missing));
    });

    /// <summary>帳期三欄和既有帳期條件同時通過才接受，沒有任何發票或扣款服務參與。</summary>
    [Fact, Trait("WP", "G4-5-CR013")]
    public Task BillingPeriod() => VerifyAsync((manager, token) =>
    {
        var result = D365BillingInvoiceStatusSchemaCapability.Read(manager, Organization, token);
        Assert.True(result.IsReady, string.Join(", ", result.Blockers));
    });

    /// <summary>單次容器只服務本案例。同步 SDK 返回後檢查期限，失敗時仍先釋放容器再釋放組態。</summary>
    private static async Task VerifyAsync(Action<IDataverseConnectionManager, CancellationToken> verify)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var configuration = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var configurationOwner = (IDisposable)configuration;
        await using var provider = new ServiceCollection().AddToolUtility(configuration, "GoodShepherd2").BuildServiceProvider();
        verify(provider.GetRequiredService<IDataverseConnectionManager>(), deadline.Token);
        deadline.Token.ThrowIfCancellationRequested();
    }
}
