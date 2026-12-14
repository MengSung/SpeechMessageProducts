/*
檔案整體說明
目的與定位：驗證線 B G1-9 公開受眾公告與 G5-4 到期保留批次的正式唯讀路徑。
主要功能與流程：安全入口按工作包各自選案，從既有 F12 清冊取得唯一 g201，核對組織、產品、教會與啟用旗標。
正式讀取端須確認本輪主鍵。僅由寫入案例建立短效測試公告或合成到期草稿，拒絕零筆或僅有他筆。
使用邊界與維護：限定 goodshepherd20，核對入口持鎖者。三分鐘期限，於單一租約內核對主鍵、名稱及教會後
依版本清理，即使取消仍查證零殘留。保留測試主鍵供例外對帳，排空後逆序釋放容器及組態。沒有排程或 LINE 操作。
*/
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Microsoft.Xrm.Sdk.Messages;
using SpeechMessageProducts.GoodShepherd2.Web.Bulletin;
using SpeechMessageProducts.GoodShepherd2.Web.Care;
using SpeechMessageProducts.GoodShepherd2.Web.Members;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.LaneB;

/// <summary>只檢查正式查詢產生的有界計數，任何 SDK 或清冊錯誤均直接保留失敗。</summary>
[Trait("Category", "LiveGS2")]
public sealed class ReadOnlyPackageLiveTests(ITestOutputHelper output)
{
    /// <summary>限全教會已發布公告，要求本輪主鍵並驗完整受眾，拒絕超量或重複主鍵。</summary>
    [Fact, Trait("WP", "G1-9-Positive")]
    public Task Bulletin() => VerifyAsync("G1-9-Positive", D365BulletinReader.CountPublishedForEveryone, 256);

    /// <summary>走正式到期清單的歸屬、期限及版本檢查，最多六十四筆，呼叫端只取得筆數。</summary>
    [Fact, Trait("WP", "G5-4-Positive")]
    public Task Retention() => VerifyAsync("G5-4-Positive", DraftPurgeJob.CountExpired, 64);

    /// <summary>用已確認清冊與同租約 Account 讀回限制範圍，查詢及清理完畢才交付結果。</summary>
    private async Task VerifyAsync(string package, Func<IOrganizationService, Guid, DateTime, Guid, CancellationToken, int> read, int limit)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var token = deadline.Token;
        var common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        Assert.Equal(package, Environment.GetEnvironmentVariable("GS2_D365_READBACK"));
        var held = File.ReadAllText(Path.Combine(common, "SpeechMessage", "lanes", "gs2", "test-env-d365.lock"));
        Assert.StartsWith($"lane=B wp={package} start=", held, StringComparison.Ordinal);
        Assert.Contains(" purpose=LiveGS2-", held, StringComparison.Ordinal);
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SpeechMessage", "evidence", "gs2", "G1-7", "cx008-g201-handoff", "g201.json");
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(path));
        var root = manifest.RootElement;
        Assert.Equal("goodshepherd20", root.GetProperty("organization").GetString());
        Assert.Equal("GoodShepherd2", root.GetProperty("product").GetString());
        Assert.Equal("g201", root.GetProperty("code").GetString());
        Assert.Equal("confirmed", root.GetProperty("creationOutcome").GetString());
        var church = root.GetProperty("records").EnumerateArray().Single(r =>
            r.GetProperty("entity").GetString() == "account").GetProperty("id").GetGuid();
        Assert.NotEqual(Guid.Empty, church);

        var configuration = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var owner = (IDisposable)configuration;
        await using var provider = new ServiceCollection().AddToolUtility(configuration, "GoodShepherd2").BuildServiceProvider();
        var count = GoodShepherd2SchedulingCrmLease.Execute(provider.GetRequiredService<IDataverseConnectionManager>(),
            D365CareSchemaCapability.GoodsShepherd20Organization, sdk =>
            {
                var row = sdk.Retrieve("account", church,
                    new ColumnSet("new_tenantcode", "new_product", "new_istenant", "new_istesttenant", "statecode"));
                token.ThrowIfCancellationRequested();
                Assert.True(row.LogicalName == "account" && row.Id == church &&
                    row.GetAttributeValue<string>("new_tenantcode") == "g201" &&
                    row.GetAttributeValue<string>("new_product") == "GoodShepherd2" &&
                    row.GetAttributeValue<OptionSetValue>("new_istenant")?.Value == 100000001 &&
                    row.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value == 100000001 &&
                    row.GetAttributeValue<OptionSetValue>("statecode")?.Value == 0);
                var now = DateTime.UtcNow;
                var id = Guid.NewGuid();
                var name = $"GS2-B-{id:N}";
                var seed = package == "G1-9-Positive"
                    ? new Entity("new_bulletin", id)
                    {
                        ["new_code"] = id.ToString("D"),
                        ["new_audience"] = new OptionSetValue(100000000),
                        ["new_bulletinstatus"] = new OptionSetValue(100000001),
                        ["new_publishon"] = now.AddMinutes(-2),
                        ["new_expireson"] = now.AddMinutes(5)
                    }
                    : new Entity("new_memberdraft", id)
                    {
                        ["new_lineuserid"] = name,
                        ["new_draftstatus"] = new OptionSetValue(100000000),
                        ["new_expireson"] = now.AddMinutes(-2)
                    };
                seed["new_name"] = name;
                seed["new_tenantid"] = row.ToEntityReference();
                var query = new QueryExpression(seed.LogicalName)
                {
                    ColumnSet = new ColumnSet("new_name", "new_tenantid", "versionnumber"),
                    TopCount = 2
                };
                query.Criteria.AddCondition(seed.LogicalName + "id", ConditionOperator.Equal, id);
                Assert.Empty(sdk.RetrieveMultiple(query).Entities);
                output.WriteLine("g201 {0} intent={1:D}", seed.LogicalName, id);
                token.ThrowIfCancellationRequested();
                try
                {
                    Assert.Equal(id, sdk.Create(seed));
                    return read(sdk, church, now, id, token);
                }
                finally
                {
                    // 即使建立回覆遺失也依原主鍵對帳，禁止用名稱或教會批次清除。
                    var owned = Assert.Single(sdk.RetrieveMultiple(query).Entities);
                    Assert.Equal(id, owned.Id);
                    Assert.Equal(name, owned.GetAttributeValue<string>("new_name"));
                    Assert.True(owned.GetAttributeValue<EntityReference>("new_tenantid") is
                        { LogicalName: "account", Id: var tenant } && tenant == church);
                    Assert.False(string.IsNullOrEmpty(owned.RowVersion));
                    sdk.Execute(new DeleteRequest
                    {
                        Target = new EntityReference(seed.LogicalName, id) { RowVersion = owned.RowVersion },
                        ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
                    });
                    Assert.Empty(sdk.RetrieveMultiple(query).Entities);
                    output.WriteLine("exact cleanup=1 residual=0");
                }
            }, token);
        token.ThrowIfCancellationRequested();
        Assert.InRange(count, 1, limit);
        output.WriteLine("goodshepherd20 g201 required-id=1 count={0}", count);
    }
}
