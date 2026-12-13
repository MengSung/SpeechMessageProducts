/*
檔案整體說明
目的與定位：G4-1 在 goodshepherd20 以 F12 g201 的建立回執核對測試教會，再以產品資料端逐項檢驗已發布欄鍵。
主要流程：讀取系統檢視的定義並核對篩選、欄序及排序，避免未知扣款因檢視異動而漏列。全程只讀組態、
教會旗標、結構及檢視定義，無須取出付款資料或連銀行。
資源生命週期：測試借用線 A 資源鎖，固定組織識別，
由租約核對實際身分；任一條件不符即失敗，依序釋放租約、容器、組態及鎖把手。
*/
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd2.Web.Billing;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Billing;

/// <summary>以實際發布的結構核對 CR-A-014 與扣款追查檢視，僅輸出驗證項目及時間。</summary>
[Trait("Category", "LiveGS2")]
[Trait("WP", "G4-1")]
[Trait("Kind", "D365Readback")]
public sealed class BillingPublishedLiveTests(ITestOutputHelper output)
{
    /// <summary>檢驗產品的八項結構條件及唯一啟用檢視，防止只依部署工具的成功碼判斷帳務可用。</summary>
    [Fact]
    public async Task PublishedBillingContractsAndUnknownPaymentView()
    {
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        using var resource = G1ApplicationLiveLock.Open(Path.Combine(root, "locks", "test-env-d365.lock"), "G4-1");
        var accountId = ReadManifest(root);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var configuration = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var owner = (IDisposable)configuration;
        await using var provider = new ServiceCollection().AddToolUtility(configuration, "GoodShepherd2")
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var manager = provider.GetRequiredService<IDataverseConnectionManager>();
        GoodShepherd2SchedulingCrmLease.Execute(manager, new Guid("ec4d281b-bbe7-f111-8cce-00155d007916"), service =>
        {
            var account = service.Retrieve("account", accountId,
                new ColumnSet("new_tenantcode", "new_product", "new_istenant", "new_istesttenant", "statecode"));
            Assert.Equal(accountId, account.Id);
            Assert.True(account.GetAttributeValue<string>("new_tenantcode") == "g201" &&
                account.GetAttributeValue<string>("new_product") == "GoodShepherd2" &&
                account.GetAttributeValue<OptionSetValue>("new_istenant")?.Value == 100000001 &&
                account.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value == 100000001 &&
                account.GetAttributeValue<OptionSetValue>("statecode")?.Value == 0);
            Action<IOrganizationService>[] gates =
            [
                D365BillingAuthority.RequirePublishedTenantShape,
                D365BillingAuthority.RequirePublishedPaidOutboxShape,
                D365BillingAuthority.RequirePublishedPaymentAttemptShape,
                D365BillingAuthority.RequirePublishedBillingPeriodShape,
                D365BillingAuthority.RequirePublishedBillingCycleShape,
                D365BillingAuthority.RequirePublishedBillingJobShape,
                D365BillingAuthority.RequirePublishedIncidentShape,
                D365BillingTransaction.RequirePublishedBillingContactShape,
                VerifyView
            ];
            foreach (var gate in gates)
            {
                timeout.Token.ThrowIfCancellationRequested();
                gate(service);
                output.WriteLine($"{DateTimeOffset.UtcNow:O} goodshepherd20 g201 {gate.Method.Name} OK");
            }
            return true;
        }, timeout.Token);
    }

    /// <summary>只採用核定路徑中唯一已確認的 Account 主鍵，拒絕空值、不同組織及過大回執。</summary>
    private static Guid ReadManifest(string root)
    {
        using var file = File.OpenRead(Path.Combine(root, "evidence", "gs2", "G1-7", "cx008-g201-handoff", "g201.json"));
        Assert.InRange(file.Length, 1, 16384);
        using var document = JsonDocument.Parse(file);
        var manifest = document.RootElement;
        Assert.True(manifest.GetProperty("organization").GetString() == "goodshepherd20" &&
            manifest.GetProperty("product").GetString() == "GoodShepherd2" &&
            manifest.GetProperty("code").GetString() == "g201" &&
            manifest.GetProperty("creationOutcome").GetString() == "confirmed");
        var account = Assert.Single(manifest.GetProperty("records").EnumerateArray(),
            record => record.GetProperty("entity").GetString() == "account");
        Guid id = account.GetProperty("id").GetGuid();
        Assert.NotEqual(Guid.Empty, id);
        return id;
    }

    /// <summary>只取兩筆以辨識同名衝突，核對系統檢視的 FetchXML 與畫面實際欄位，不執行該查詢。</summary>
    private static void VerifyView(IOrganizationService service)
    {
        var query = new QueryExpression("savedquery") { TopCount = 2, ColumnSet = new ColumnSet("fetchxml", "layoutxml") };
        query.Criteria.AddCondition("name", ConditionOperator.Equal, "結果未知的扣款（必須追查）");
        query.Criteria.AddCondition("returnedtypecode", ConditionOperator.Equal, "new_paymentattempt");
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        query.Criteria.AddCondition("querytype", ConditionOperator.Equal, 0);
        var view = Assert.Single(service.RetrieveMultiple(query).Entities);
        var fetch = XElement.Parse(view.GetAttributeValue<string>("fetchxml"));
        var entity = Assert.Single(fetch.Elements("entity"));
        Assert.Equal("new_paymentattempt", (string?)entity.Attribute("name"));
        Assert.Empty(entity.Descendants("link-entity"));
        var condition = Assert.Single(entity.Descendants("condition"));
        Assert.Equal("new_outcome", (string?)condition.Attribute("attribute"));
        Assert.Equal("in", (string?)condition.Attribute("operator"));
        Assert.Equal((string[])["100000002", "100000003"], condition.Elements("value").Select(v => v.Value).Order());
        var order = Assert.Single(entity.Elements("order"));
        Assert.Equal("new_lastqueriedon", (string?)order.Attribute("attribute"));
        Assert.False((bool?)order.Attribute("descending") ?? false);
        var layout = XElement.Parse(view.GetAttributeValue<string>("layoutxml"));
        string[] columns = ["new_tenantid", "new_billingperiodid", "new_attemptno", "new_merchantorderno",
            "new_outcome", "new_lastqueriedon"];
        Assert.Equal(columns, layout.Descendants("cell").Select(cell => (string?)cell.Attribute("name")));
        Assert.All(columns, column => Assert.Contains(entity.Elements("attribute"), field => (string?)field.Attribute("name") == column));
    }
}
