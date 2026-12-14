/*
檔案整體說明
目的與定位：G2-6 自有奉獻意圖的 goodshepherd20 實機驗收，驗證正式 adapter 同鍵重送與原單查回。
主要流程：安全入口持鎖，案例以已核定 g201 清冊與組織身分重驗測試教會。先經正式查單入口驗已發布結構，
再同交易建立本次專用合成會友與類別。只保存 Prepared 意圖，絕不取得送出權、不連銀行或 LINE。
使用邊界與維護：不讀既有會友，不借用真實身分。合成主鍵寫入受限證據目錄供中斷後核對。
失敗處理與驗證：回覆遺失也以獨立期限重讀三個主鍵，核對標記、原關聯與版本後才同交易反序清理，
任一衝突保留現場。確認零殘留後依序釋放短租約、服務容器、診斷、設定與唯讀鎖，鎖由啟動器回收。
*/
using System.Text.Json;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Access;
using SpeechMessageProducts.GoodShepherd.Core.OfferingPayments;
using SpeechMessageProducts.GoodShepherd2.Web.Offering;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.DependencyInjection;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Offering;

/// <summary>在單次測試範圍保存三個隨機主鍵，禁止跨案例共享 CRM 服務、資料或交易。</summary>
[Trait("Category", "LiveGS2")]
[Trait("WP", "G2-6")]
public sealed class OfferingIntentLiveTests(ITestOutputHelper output)
{
    private const string Product = "GoodShepherd2";
    private const string Intent = "new_gs2offeringintent";

    /// <summary>以正式資料端重送相同業務鍵並按商戶鍵查回，拒絕跨教會查詢，最後斷言三列全數清除。</summary>
    [Fact]
    public async Task PreparedIntent_ReplaysAndCleansOnlyThisRun()
    {
        using var handle = G1ApplicationLiveLock.OpenD365("G2-6");
        var evidence = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SpeechMessage", "evidence", "gs2");
        Guid tenant = ReadManifest(evidence);
        var id = Guid.NewGuid();
        var candidate = new OfferingCardOrder(id, tenant, Guid.NewGuid(), Guid.NewGuid(), 1m, null,
            OfferingEndpoints.Profile, "GS2O" + id.ToString("N"), OfferingCardState.Prepared, "");
        string directory = Path.Combine(evidence, "G2-6", "intent-" + id.ToString("N"));
        T01WebhookProbe.RequireOrdinaryPath(directory);
        Directory.CreateDirectory(directory);
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var ct = deadline.Token;
        var configuration = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var owner = (IDisposable)configuration;
        await using var diagnostics = new ExceptionDiagnostics(directory,
            outputOptions: new ExceptionOutputOptions(writeExceptionLog: false, sendLine: false));
        await using var services = new ServiceCollection().AddToolUtility(configuration, Product).BuildServiceProvider();
        var manager = services.GetRequiredService<IDataverseConnectionManager>();
        var policy = new DataverseAccessPolicy(token => new AccessLease(manager.Acquire(token)), diagnostics, Product);
        var store = new D365OfferingAuthorityStore(manager, policy);
        var org = D365TenantApplicationAccountLookup.TestOrganizationId;
        // 查無本次新單是預期結果。缺表、欄鍵或查閱關聯不符必須在建立合成資料之前拋出。
        Assert.Null(await store.FindCardByOrderAsync(tenant, candidate.MerchantProfile, candidate.OrderNumber, ct));
        var rows = ExpectedRows(candidate);
        GoodShepherd2SchedulingCrmLease.Execute(manager, org, service =>
        {
            VerifyTenant(service, tenant);
            Assert.All(rows, row => Assert.Null(ReadOwned(service, row)));
            return true;
        }, ct);
        using (var file = new FileStream(Path.Combine(directory, "manifest.json"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(file, new { tenant, candidate.ContactId, candidate.CategoryId, candidate.DraftId });
            file.Flush(true);
        }
        int removed = 0;
        try
        {
            GoodShepherd2SchedulingCrmLease.Execute(manager, org, service =>
            {
                VerifyTenant(service, tenant);
                var requests = new OrganizationRequestCollection();
                foreach (var row in rows.Take(2)) requests.Add(new CreateRequest { Target = row });
                service.Execute(new ExecuteTransactionRequest { Requests = requests });
                return true;
            }, ct);
            var first = await store.PrepareCardAsync(candidate, ct);
            Assert.False(string.IsNullOrWhiteSpace(first.Version));
            Assert.Equal(candidate with { Version = first.Version }, first);
            Assert.Equal(first, await store.PrepareCardAsync(candidate, ct));
            Assert.Equal(first, await store.FindCardByOrderAsync(tenant, candidate.MerchantProfile, candidate.OrderNumber, ct));
            Assert.Null(await store.FindCardByOrderAsync(Guid.NewGuid(), candidate.MerchantProfile, candidate.OrderNumber, ct));
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            removed = GoodShepherd2SchedulingCrmLease.Execute(manager, org, service =>
            {
                VerifyTenant(service, tenant);
                var deletes = new OrganizationRequestCollection();
                foreach (var row in rows.Reverse())
                    if (ReadOwned(service, row) is { } target)
                        deletes.Add(new DeleteRequest { Target = target, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches });
                if (deletes.Count > 0) service.Execute(new ExecuteTransactionRequest { Requests = deletes });
                Assert.All(rows, row => Assert.Null(ReadOwned(service, row)));
                return deletes.Count;
            }, cleanup.Token);
        }
        Assert.Equal(3, removed);
        output.WriteLine("Prepared=1 Replay=1 OriginalRead=1 Deleted=3 Remaining=0 BankRequests=0");
    }

    /// <summary>只採用固定 F12 交接清冊中的唯一帳戶，不由命令列選取其他組織或教會。</summary>
    private static Guid ReadManifest(string evidence)
    {
        string path = Path.Combine(evidence, "G1-7", "cx008-g201-handoff", "g201.json");
        T01WebhookProbe.RequireOrdinaryPath(path);
        using var input = File.OpenRead(path);
        Assert.InRange(input.Length, 1, 16384);
        using var json = JsonDocument.Parse(input);
        var root = json.RootElement;
        Assert.True(root.GetProperty("organization").GetString() == "goodshepherd20" &&
            root.GetProperty("product").GetString() == Product && root.GetProperty("code").GetString() == "g201" &&
            root.GetProperty("creationOutcome").GetString() == "confirmed");
        var tenant = Assert.Single(root.GetProperty("records").EnumerateArray(),
            r => r.GetProperty("entity").GetString() == "account").GetProperty("id").GetGuid();
        Assert.NotEqual(Guid.Empty, tenant);
        return tenant;
    }

    /// <summary>在同一短租約重驗組織與啟用中的測試租戶旗標，避免依賴過期清冊。</summary>
    private static void VerifyTenant(IOrganizationService service, Guid tenant)
    {
        var org = ((RetrieveCurrentOrganizationResponse)service.Execute(new RetrieveCurrentOrganizationRequest())).Detail;
        Assert.True(org.UniqueName == "goodshepherd20" && org.OrganizationId == D365TenantApplicationAccountLookup.TestOrganizationId);
        var row = service.Retrieve("account", tenant, new ColumnSet("new_product", "new_istenant", "new_istesttenant", "statecode"));
        Assert.True(row.Id == tenant && row.GetAttributeValue<string>("new_product") == Product &&
            row.GetAttributeValue<OptionSetValue>("new_istenant")?.Value == 100000001 &&
            row.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value == 100000001 &&
            row.GetAttributeValue<OptionSetValue>("statecode")?.Value == 0);
    }

    /// <summary>前兩列是本次合成種子，最後一列只作清理比對，意圖必須由正式 adapter 自行建立。</summary>
    internal static Entity[] ExpectedRows(OfferingCardOrder order)
    {
        var tenant = new EntityReference("account", order.ChurchId);
        string marker = "GS2O-" + order.DraftId.ToString("N");
        return [
            new Entity("contact", order.ContactId) { ["lastname"] = marker, ["parentcustomerid"] = tenant },
            new Entity("new_offeringcategory", order.CategoryId) { ["new_name"] = marker, ["new_accountid"] = tenant },
            new Entity(Intent, order.DraftId)
            {
                ["new_name"] = "Gs2OfferingIntent:" + order.DraftId.ToString("N"), ["new_tenantid"] = tenant,
                ["new_contactid"] = new EntityReference("contact", order.ContactId),
                ["new_offeringcategoryid"] = new EntityReference("new_offeringcategory", order.CategoryId),
                ["new_merchantprofile"] = order.MerchantProfile, ["new_merchantorderno"] = order.OrderNumber,
                ["new_businesskey"] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                    System.Text.Encoding.ASCII.GetBytes($"{order.ChurchId:N}:{order.ContactId:N}:first"))).ToLowerInvariant(),
                ["new_merchantkey"] = order.MerchantProfile + ":" + order.OrderNumber,
                ["new_amount"] = 1, ["new_intentstatus"] = new OptionSetValue(100000000)
            }
        ];
    }

    /// <summary>按固定主鍵有界讀取並核對所有預期欄位。任何異動、付款連結或缺版本都不得產生刪除請求。</summary>
    internal static EntityReference? ReadOwned(IOrganizationService service, Entity expected)
    {
        var query = new QueryExpression(expected.LogicalName) { TopCount = 2, ColumnSet = new ColumnSet(expected.Attributes.Keys.ToArray()) };
        query.ColumnSet.AddColumns("versionnumber", "statecode");
        if (expected.LogicalName == Intent) query.ColumnSet.AddColumns("new_feeid", "new_previousintentid", "new_note");
        query.Criteria.AddCondition(expected.LogicalName + "id", ConditionOperator.Equal, expected.Id);
        var result = service.RetrieveMultiple(query);
        Assert.False(result.MoreRecords);
        if (result.Entities.Count == 0) return null;
        var actual = Assert.Single(result.Entities);
        Assert.True(actual.Id == expected.Id && actual.LogicalName == expected.LogicalName &&
            actual.GetAttributeValue<OptionSetValue>("statecode")?.Value == 0 &&
            !actual.Contains("new_note") && !actual.Contains("new_feeid") && !actual.Contains("new_previousintentid") && !string.IsNullOrWhiteSpace(actual.RowVersion));
        foreach (var (key, value) in expected.Attributes)
            Assert.True(actual.Attributes.TryGetValue(key, out var observed) && (value is EntityReference lookup
                ? observed is EntityReference other && lookup.Id == other.Id && lookup.LogicalName == other.LogicalName
                : value.Equals(observed)));
        return new EntityReference(actual.LogicalName, actual.Id) { RowVersion = actual.RowVersion };
    }

    /// <summary>將正式 F8 的短借用對接測試容器，不保存跨案例的 CRM 服務。</summary>
    private sealed class AccessLease(IClientLease lease) : IAccessDataverseLease
    {
        /// <summary>僅在本次租約存活期間轉交服務，測試不替換權限決定。</summary>
        public IOrganizationService Service => lease.Service;
        /// <summary>未知傳輸狀態不得歸還可重用連線。</summary>
        public void MarkFaulted() => lease.MarkFaulted();
        /// <summary>權限操作結束時由 F8 歸還唯一租約。</summary>
        public void Dispose() => lease.Dispose();
    }
}
