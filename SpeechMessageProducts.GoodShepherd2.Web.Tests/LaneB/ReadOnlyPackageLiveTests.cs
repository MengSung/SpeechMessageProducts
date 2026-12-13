/*
檔案整體說明
目的與定位：驗證線 B G1-9 公開受眾公告與 G5-4 到期保留批次的正式唯讀路徑。
主要功能與流程：安全入口按工作包各自選案，從既有 F12 清冊取得唯一 g201，核對組織、產品、教會與啟用旗標。
呼叫產品查詢後只輸出筆數，成功零筆也須完整通過 SDK 查詢與資料形狀檢查。錯誤範圍、逾時或截斷均令測試失敗。
使用邊界與維護：僅限 goodshepherd20，沒有會員冒用、公告發布、過期更新或 LINE 操作。每案自行持有三分鐘期限、
組態及 DI 容器，等待同步 SDK 歸還租約，再逆序釋放容器、組態與期限。手機及排程實際執行另由第二輪驗收。
*/
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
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
[Trait("Kind", "D365Readback")]
public sealed class ReadOnlyPackageLiveTests(ITestOutputHelper output)
{
    /// <summary>限全教會已發布公告，包含空結果與完整受眾檢查，拒絕超量或重複主鍵。</summary>
    [Fact, Trait("WP", "G1-9-Read")]
    public Task Bulletin() => VerifyAsync(D365BulletinReader.CountPublishedForEveryone, 256);

    /// <summary>走正式到期清單的歸屬、期限及版本檢查，最多六十四筆，呼叫端只取得筆數。</summary>
    [Fact, Trait("WP", "G5-4-Read")]
    public Task Retention() => VerifyAsync(DraftPurgeJob.CountExpired, 64);

    /// <summary>用已確認清冊與同租約 Account 讀回限制範圍，查詢及清理完畢才交付結果。</summary>
    private async Task VerifyAsync(Func<IOrganizationService, Guid, DateTime, CancellationToken, int> read, int limit)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var token = deadline.Token;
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
                return read(sdk, church, DateTime.UtcNow, token);
            }, token);
        token.ThrowIfCancellationRequested();
        Assert.InRange(count, 0, limit);
        output.WriteLine("goodshepherd20 g201 read-only count={0}", count);
    }
}
