/*
檔案整體說明
目的與定位：G2-1 以測試組織實際 SDK 回應驗證 CR-B-014 代禱及代登資料層的已發布結構契約。
主要功能與流程：沿用固定產品連線及 WhoAmI 組織驗證，直接讀取視窗鍵原始順序，再執行兩個產品守門。
使用邊界與維護：只取公開結構，沒有業務查詢、資料寫入、LINE 操作或外部告警。回執僅輸出鍵欄及固定差異。
單次有界租約在同步 SDK 回來後歸還或淘汰，測試擁有容器及組態，反序釋放。此驗證只涵蓋資料層前置條件。
*/
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using SpeechMessageProducts.GoodShepherd2.Web.Daily;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Daily;

/// <summary>透過安全入口單獨選取已發布結構唯讀測試，保留實際鍵順序供核對。</summary>
[Trait("Category", "LiveGS2")]
[Trait("WP", "G2-1-CR014")]
[Trait("Kind", "D365Readback")]
public sealed class DailySchemaLiveTests(ITestOutputHelper output)
{
    /// <summary>任一已發布欄鍵或父關聯不符就失敗，拒絕以匯出排序或合成欄位替代產品守門。</summary>
    [Fact]
    public async Task PrayerAndProxy_PublishedSchemaMatchesWriters()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var configuration = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var configurationOwner = (IDisposable)configuration;
        await using var provider = new ServiceCollection().AddToolUtility(configuration, "GoodShepherd2").BuildServiceProvider();
        var manager = provider.GetRequiredService<IDataverseConnectionManager>();
        var organization = D365PrayerSubmissionSchemaCapability.GoodsShepherd20Organization;
        var result = GoodShepherd2SchedulingCrmLease.Execute(manager, organization, sdk =>
        {
            var window = (RetrieveEntityResponse)sdk.Execute(new RetrieveEntityRequest
            {
                LogicalName = "new_gs2prayerwindow",
                EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
                RetrieveAsIfPublished = false
            });
            var key = window.EntityMetadata.Keys.Single(item => item.LogicalName == "new_ak_gs2prayerwindow_contact");
            output.WriteLine("Published {0} {1}", key.EntityKeyIndexStatus, string.Join(",", key.KeyAttributes));
            var prayer = D365PrayerSubmissionSchemaCapability.Read(sdk, organization);
            foreach (var blocker in prayer.Blockers) output.WriteLine(blocker);
            D365ProxyAttendanceSchemaCapability.Verify(sdk, deadline.Token);
            return prayer.IsReady;
        }, deadline.Token);
        Assert.True(result);
    }
}
