/*
檔案整體說明
目的與定位：G2-6 現金代登草稿讀取資料端的 goodshepherd20 LiveGS2 驗收案例。
主要流程：安全入口持有 D365 協作鎖；測試依已核定 g201 清冊重驗教會，建立帶本輪唯一標記的合成操作者、捐獻者、類別與現金草稿，透過正式 D365OfferingAuthorityStore.ReadAsync 讀回及重讀，最後按原主鍵與 RowVersion 原子清理。
信任與隔離：操作者及捐獻者是本測試新建的合成 Contact，不讀取或修改既有個人資料；兩次讀取都受測試教會、草稿主鍵和同教會 Lookup 約束。這只驗證儲存 adapter 的資料投影，不授予 F8 權限，也不呼叫財務入帳、銀行或 LINE。
資源生命週期：每個案例獨自擁有設定、DI 容器、診斷器、SDK 租約、逾時 token、清理 token 和標記清冊；SDK 租約由 GoodShepherd2SchedulingCrmLease 在同步工作後確定 Dispose，案例結束時反序清理所有本輪列並斷言零殘留。超時或欄值不符時不刪除不明列，保留清冊供人工核對。
失敗處理與驗證：以資料庫唯一鍵確認草稿操作鍵未被占用，故障發生時仍以原操作鍵讀回；正向讀回、同鍵重讀、錯教會拒絕、精確刪除及零殘留為決定性斷言。此結果不代表 F8 財務授權或代登入帳流程已驗收。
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

/// <summary>使用獨立隨機主鍵驗證正式代登草稿查詢不跨教會洩漏，並由本測試唯一擁有清理責任。</summary>
[Trait("Category", "LiveGS2")]
[Trait("WP", "G2-6")]
public sealed class OfferingCashDraftLiveTests(ITestOutputHelper output)
{
    private const string Product = "GoodShepherd2";
    private const string CashDraft = "new_gs2offeringcashdraft";

    /// <summary>以正式 adapter 讀取合成現金草稿，重複查回同一資料後精確清理四筆本輪列。</summary>
    [Fact]
    public async Task CashDraft_ReadsOnlyTheCurrentChurchAndCleansOnlyThisRun()
    {
        using var handle = G1ApplicationLiveLock.OpenD365("G2-6");
        var evidence = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SpeechMessage", "evidence", "gs2");
        Guid tenant = ReadManifest(evidence);
        Guid actorId = Guid.NewGuid();
        Guid donorId = Guid.NewGuid();
        Guid categoryId = Guid.NewGuid();
        Guid draftRowId = Guid.NewGuid();
        Guid operationId = Guid.NewGuid();
        var actor = new OfferingActor(tenant, actorId);
        string marker = "GS2C-" + operationId.ToString("N");
        string directory = Path.Combine(evidence, "G2-6", "cash-read-" + operationId.ToString("N"));
        T01WebhookProbe.RequireOrdinaryPath(directory);
        Directory.CreateDirectory(directory);
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        CancellationToken ct = deadline.Token;
        var configuration = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var owner = (IDisposable)configuration;
        await using var diagnostics = new ExceptionDiagnostics(directory,
            outputOptions: new ExceptionOutputOptions(writeExceptionLog: false, sendLine: false));
        await using var services = new ServiceCollection().AddToolUtility(configuration, Product).BuildServiceProvider();
        var manager = services.GetRequiredService<IDataverseConnectionManager>();
        var policy = new DataverseAccessPolicy(token => new AccessLease(manager.Acquire(token)), diagnostics, Product);
        var store = new D365OfferingAuthorityStore(manager, policy);
        var org = D365TenantApplicationAccountLookup.TestOrganizationId;
        var rows = ExpectedRows(tenant, actorId, donorId, categoryId, draftRowId, operationId, marker);
        WriteManifest(directory, tenant, actorId, donorId, categoryId, draftRowId, operationId, marker);
        int removed = 0;

        try
        {
            GoodShepherd2SchedulingCrmLease.Execute(manager, org, service =>
            {
                VerifyTenant(service, tenant);
                foreach (var row in rows) Assert.Null(ReadOwned(service, row));
                Assert.Null(ReadCashDraftByOperation(service, tenant, operationId));
                var requests = new OrganizationRequestCollection();
                foreach (var row in rows) requests.Add(new CreateRequest { Target = row });
                Assert.IsType<ExecuteTransactionResponse>(service.Execute(new ExecuteTransactionRequest
                {
                    Requests = requests,
                    ReturnResponses = false
                }));
                return true;
            }, ct);

            var expected = new OfferingCashEntry(actor, operationId, donorId, categoryId, 1m, null, OfferingMethod.Cash);
            Assert.Equal(expected, await store.ReadAsync(actor, operationId, ct));
            Assert.Equal(expected, await store.ReadAsync(actor, operationId, ct));
            Assert.Null(await store.ReadAsync(new OfferingActor(Guid.NewGuid(), actorId), operationId, ct));
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            removed = GoodShepherd2SchedulingCrmLease.Execute(manager, org, service =>
            {
                VerifyTenant(service, tenant);
                var deletes = new OrganizationRequestCollection();
                foreach (var row in rows.Reverse())
                {
                    if (ReadOwned(service, row) is { } target)
                        deletes.Add(new DeleteRequest { Target = target, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches });
                }
                if (deletes.Count > 0)
                    service.Execute(new ExecuteTransactionRequest { Requests = deletes, ReturnResponses = false });
                foreach (var row in rows) Assert.Null(ReadOwned(service, row));
                Assert.Null(ReadCashDraftByOperation(service, tenant, operationId));
                return deletes.Count;
            }, cleanup.Token);
        }

        Assert.Equal(4, removed);
        output.WriteLine("CashDraftRead=1 RepeatRead=1 WrongChurch=Rejected Deleted=4 Remaining=0 BankRequests=0");
    }

    /// <summary>只採用核定 g201 測試教會清冊，不接受命令列或測試案例自行指定其他組織。</summary>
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
        Guid tenant = Assert.Single(root.GetProperty("records").EnumerateArray(),
            record => record.GetProperty("entity").GetString() == "account").GetProperty("id").GetGuid();
        Assert.NotEqual(Guid.Empty, tenant);
        return tenant;
    }

    /// <summary>在唯一租約內驗證目標組織與啟用測試教會旗標，避免使用過期或錯環境清冊。</summary>
    private static void VerifyTenant(IOrganizationService service, Guid tenant)
    {
        var org = ((RetrieveCurrentOrganizationResponse)service.Execute(new RetrieveCurrentOrganizationRequest())).Detail;
        Assert.True(org.UniqueName == "goodshepherd20" && org.OrganizationId == D365TenantApplicationAccountLookup.TestOrganizationId);
        var row = service.Retrieve("account", tenant,
            new ColumnSet("new_product", "new_istenant", "new_istesttenant", "statecode"));
        Assert.True(row.Id == tenant && row.GetAttributeValue<string>("new_product") == Product &&
            row.GetAttributeValue<OptionSetValue>("new_istenant")?.Value == 100000001 &&
            row.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value == 100000001 &&
            row.GetAttributeValue<OptionSetValue>("statecode")?.Value == 0);
    }

    /// <summary>建立只含必要欄位的本輪 fixture；正式代登草稿由 adapter 讀取，測試不呼叫財務入帳。</summary>
    private static Entity[] ExpectedRows(Guid tenant, Guid actorId, Guid donorId, Guid categoryId,
        Guid rowId, Guid operationId, string marker)
    {
        var account = new EntityReference("account", tenant);
        return
        [
            new Entity("contact", actorId) { ["lastname"] = marker + "-actor", ["parentcustomerid"] = account },
            new Entity("contact", donorId) { ["lastname"] = marker + "-donor", ["parentcustomerid"] = account },
            new Entity("new_offeringcategory", categoryId) { ["new_name"] = marker, ["new_accountid"] = account },
            new Entity(CashDraft, rowId)
            {
                ["new_name"] = "Gs2CashDraft:" + operationId.ToString("N"),
                ["new_tenantid"] = account,
                ["new_actorcontactid"] = new EntityReference("contact", actorId),
                ["new_donorcontactid"] = new EntityReference("contact", donorId),
                ["new_offeringcategoryid"] = new EntityReference("new_offeringcategory", categoryId),
                ["new_operationid"] = operationId.ToString("D"),
                ["new_amount"] = 1,
                ["new_method"] = new OptionSetValue(100000000)
            }
        ];
    }

    /// <summary>只以固定路徑建立非敏感清理清冊，供中斷後精確辨識本輪合成列。</summary>
    private static void WriteManifest(string directory, Guid tenant, Guid actor, Guid donor, Guid category,
        Guid row, Guid operation, string marker)
    {
        string path = Path.Combine(directory, "manifest.json");
        T01WebhookProbe.RequireOrdinaryPath(path);
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(stream, new { organization = "goodshepherd20", tenant, actor, donor, category, row, operation, marker });
        stream.Flush(true);
    }

    /// <summary>按教會及 operation key 查最多兩列；重複鍵或分頁表示資料衝突，不能作為乾淨基線。</summary>
    private static Entity? ReadCashDraftByOperation(IOrganizationService service, Guid tenant, Guid operation)
    {
        var query = new QueryExpression(CashDraft) { TopCount = 2, ColumnSet = new ColumnSet("new_operationid") };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, tenant);
        query.Criteria.AddCondition("new_operationid", ConditionOperator.Equal, operation.ToString("D"));
        var result = service.RetrieveMultiple(query);
        Assert.False(result.MoreRecords);
        Assert.InRange(result.Entities.Count, 0, 1);
        return result.Entities.SingleOrDefault();
    }

    /// <summary>讀回並比對所有本輪標記與必要欄值；版本缺失或任一欄差異時拒絕清理。</summary>
    private static EntityReference? ReadOwned(IOrganizationService service, Entity expected)
    {
        var query = new QueryExpression(expected.LogicalName)
        {
            TopCount = 2,
            ColumnSet = new ColumnSet(expected.Attributes.Keys.ToArray())
        };
        query.ColumnSet.AddColumns("versionnumber", "statecode");
        query.Criteria.AddCondition(expected.LogicalName + "id", ConditionOperator.Equal, expected.Id);
        var result = service.RetrieveMultiple(query);
        Assert.False(result.MoreRecords);
        if (result.Entities.Count == 0) return null;
        var actual = Assert.Single(result.Entities);
        Assert.True(actual.Id == expected.Id && actual.LogicalName == expected.LogicalName &&
            actual.GetAttributeValue<OptionSetValue>("statecode")?.Value == 0 && !string.IsNullOrWhiteSpace(actual.RowVersion));
        foreach (var (name, value) in expected.Attributes)
        {
            Assert.True(actual.Attributes.TryGetValue(name, out var observed) && (value is EntityReference lookup
                ? observed is EntityReference actualLookup && actualLookup.LogicalName == lookup.LogicalName && actualLookup.Id == lookup.Id
                : value.Equals(observed)));
        }
        return new EntityReference(actual.LogicalName, actual.Id) { RowVersion = actual.RowVersion };
    }

    /// <summary>本測試借用短期 Dataverse lease；每次作業結束後由外層 manager 歸還唯一連線。</summary>
    private sealed class AccessLease(IClientLease lease) : IAccessDataverseLease
    {
        /// <summary>僅於 lease 有效期間轉交 SDK 服務，不跨案例保存。</summary>
        public IOrganizationService Service => lease.Service;
        /// <summary>未知傳輸故障不得把 SDK lease 交給另一作業重用。</summary>
        public void MarkFaulted() => lease.MarkFaulted();
        /// <summary>由本測試唯一 owner 釋放借用的 SDK lease。</summary>
        public void Dispose() => lease.Dispose();
    }
}
