/*
檔案整體說明
目的與定位：G4-1 在 goodshepherd20 以 F12 g201 的建立回執核對測試教會，再以產品資料端逐項檢驗已發布欄鍵。
主要流程：讀取系統檢視的定義並核對篩選、欄序及排序，避免未知扣款因檢視異動而漏列。唯讀案例檢驗結構、檢視及 g201 欠費投影可讀性，不輸出帳戶內容。
獨立寫入案例以隨機方案識別空白遠期帳期，重送後核對原列並以版次條件精確清理，D5 另以獨立月份驗證首次未傳輸意圖及同鍵重播，清理僅接受本輪未送銀行的原鍵與列版本。
並行案例另用獨立月份與兩個短期租約，兩個候選都讀到空帳期後才提交，驗證唯一勝出及失敗者讀回同一快照。
資源生命週期：測試借用線 A 資源鎖，固定組織識別，
由租約核對實際身分；任一條件不符即失敗，依序釋放租約、容器、組態及鎖把手。
*/
using System.ServiceModel;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using SpeechMessageProducts.GoodShepherd.Core.Billing;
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
public sealed class BillingPublishedLiveTests(ITestOutputHelper output)
{
    /// <summary>檢驗產品的九項結構條件及唯一啟用檢視，防止只依部署工具的成功碼判斷帳務可用。</summary>
    [Fact]
    [Trait("Kind", "D365Readback")]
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
                D365BillingAuthority.RequireDelinquencyShape,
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
            var transaction = new D365BillingTransaction(service, new BillingTenantScope(accountId, "Sinopac", "JesusTest"));
            _ = transaction.ReadDelinquency();
            _ = transaction.HasUnpaidDelinquency();
            output.WriteLine("goodshepherd20 g201 DelinquencyReadback OK");
            return true;
        }, timeout.Token);
    }

    /// <summary>
    /// 只在 F12 原主鍵與測試旗標一致且指定月份空白時建立。重送不同人數須讀回首次快照。
    /// 清理另用獨立時限，即使建立回應遺失也只接受本輪隨機標記與初始版次。
    /// </summary>
    [Fact]
    public Task BillingCycle_CreateReplayAndExactCleanup() => VerifyCycleAsync(concurrent: false);

    /// <summary>
    /// 固定兩筆相同原鍵的新增在空白讀回後競爭，僅接受一次建立與一次明確重複鍵。
    /// 兩個租約都結束才允許讀回、清理及釋放屏障，不啟動排程或銀行要求。
    /// </summary>
    [Fact]
    [Trait("WP", "G4-1-Race")]
    public Task BillingCycle_ConcurrentWritersReadSameOriginal() => VerifyCycleAsync(concurrent: true);

    /// <summary>依案例分配獨立遠期月份，保留原主鍵及隨機方案識別，清理只作用於同一版本的初始列。</summary>
    private async Task VerifyCycleAsync(bool concurrent)
    {
        int month = concurrent ? 9 : 11;
        string period = concurrent ? "2098-09" : "2098-11";
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        using var resource = G1ApplicationLiveLock.Open(Path.Combine(root, "locks", "test-env-d365.lock"), "G4-1");
        var organization = new Guid("ec4d281b-bbe7-f111-8cce-00155d007916");
        var scope = new BillingTenantScope(ReadManifest(root), "Sinopac", "JesusTest");
        var input = new BillingCycleInput(new BillingMonth(2098, month), Guid.NewGuid().ToString("N"), 1,
            new SpeechMessage.Localization.Money(1m, "TWD"), "Asia/Taipei");
        Guid id = BillingCycleService.StableId(scope, input.Period);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var configuration = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var owner = (IDisposable)configuration;
        await using var provider = new ServiceCollection().AddToolUtility(configuration, "GoodShepherd2")
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var manager = provider.GetRequiredService<IDataverseConnectionManager>();
        // 本案例只透過租約使用 D365，排程連線採不可路由的測試值，避免啟動 SQL 或背景工作。
        var deployment = new SchedulingOptions("GoodShepherd2", organization,
            "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true");
        var authority = new D365BillingAuthority(manager, deployment, scope.ProviderCode, scope.MerchantId);
        var cycles = new BillingCycleService(authority);
        GoodShepherd2SchedulingCrmLease.Execute(manager, organization, service =>
        {
            D365BillingAuthority.VerifyTenant(service, scope.TenantId);
            Assert.Equal("g201", service.Retrieve("account", scope.TenantId,
                new ColumnSet("new_tenantcode")).GetAttributeValue<string>("new_tenantcode"));
            Assert.Empty(ReadPeriod(service, scope.TenantId, period));
            return true;
        }, timeout.Token);
        var receipt = Path.Combine(root, "evidence", "gs2", "G4-1", $"cycle-{input.PlanCode}.json");
        await File.WriteAllTextAsync(receipt, JsonSerializer.Serialize(new { organization, scope.TenantId, id,
            input.PlanCode, input.Period }), timeout.Token);
        try
        {
            if (concurrent)
            {
                using var barrier = new Barrier(2);
                var results = await Task.WhenAll(CompeteAsync(), CompeteAsync());
                Assert.Single(results, created => created);
                output.WriteLine("Writers=2 DuplicateKey=1");

                Task<bool> CompeteAsync() => Task.Run(async () =>
                {
                    try
                    {
                        return await authority.ExecuteAsync(scope, transaction =>
                        {
                            Assert.Null(transaction.FindCycle(id));
                            transaction.CreateCycle(new BillingCycleSnapshot(id, scope, input, id.ToString("N")));
                            if (!barrier.SignalAndWait(TimeSpan.FromSeconds(45), timeout.Token))
                                throw new TimeoutException("帳期競爭未取得第二個獨立租約。");
                            return true;
                        }, timeout.Token);
                    }
                    catch (FaultException<OrganizationServiceFault> fault) when
                        (fault.Detail.ErrorCode is unchecked((int)0x80060892) or unchecked((int)0x80040237))
                    {
                        // 單一 Create 才允許辨識重複鍵。逾時或其他錯誤交由測試失敗路徑處理。
                        return false;
                    }
                }, timeout.Token);
            }
            var snapshot = concurrent
                ? await authority.ExecuteAsync(scope, transaction => transaction.FindCycle(id)
                    ?? throw new InvalidOperationException("競爭後缺少原帳期。"), timeout.Token)
                : await cycles.CreateAsync(scope, input, timeout.Token);
            Assert.Equal(id, snapshot.Id);
            Assert.Equal(input, snapshot.Input);
            Assert.Equal(snapshot, await cycles.CreateAsync(scope, input with { BillableContacts = 2 }, timeout.Token));
            output.WriteLine($"goodshepherd20 g201 Create=1 Replay=1 BillingPeriod={id:D} BankRequests=0");
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            GoodShepherd2SchedulingCrmLease.Execute(manager, organization, service =>
            {
                D365BillingAuthority.VerifyTenant(service, scope.TenantId);
                var rows = ReadPeriod(service, scope.TenantId, period);
                if (rows.Count == 0)
                    return false;
                var row = Assert.Single(rows);
                Assert.Equal(id, row.Id);
                Assert.Equal(scope.TenantId, row.GetAttributeValue<EntityReference>("new_tenantid").Id);
                Assert.Equal(input.PlanCode, row.GetAttributeValue<string>("new_plancode"));
                Assert.Equal("0000000000000000001", row.GetAttributeValue<string>("new_businessversion"));
                Assert.False(Assert.IsType<bool>(row["new_timelineopened"]));
                Assert.Equal(100000000, row.GetAttributeValue<OptionSetValue>("new_periodstatus").Value);
                var version = Assert.IsType<long>(row["versionnumber"]).ToString(System.Globalization.CultureInfo.InvariantCulture);
                service.Execute(new DeleteRequest
                {
                    Target = new EntityReference("new_billingperiod", id) { RowVersion = version },
                    ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
                });
                Assert.Empty(ReadPeriod(service, scope.TenantId, period));
                output.WriteLine($"Cleanup=1 Remaining=0 BillingPeriod={id:D}");
                return true;
            }, cleanup.Token);
        }
    }

    /// <summary>
    /// 獨立驗證 D5，預置已開帳的遠期測試快照，沒有 F4 排程、收件人或銀行用戶端。
    /// 先確認兩表皆空，按同一識別重送，最後以獨立時限核對未傳輸狀態並同交易精確回收。
    /// </summary>
    [Fact]
    [Trait("WP", "G4-1-D5")]
    public async Task Day5_StageOnceAndCleanOriginalIntent()
    {
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        using var resource = G1ApplicationLiveLock.Open(Path.Combine(root, "locks", "test-env-d365.lock"), "G4-1");
        var organization = new Guid("ec4d281b-bbe7-f111-8cce-00155d007916");
        var scope = new BillingTenantScope(ReadManifest(root), "Sinopac", "JesusTest");
        var input = new BillingCycleInput(new BillingMonth(2098, 10), Guid.NewGuid().ToString("N"), 1,
            new SpeechMessage.Localization.Money(1m, "TWD"), "Asia/Taipei");
        Guid id = BillingCycleService.StableId(scope, input.Period);
        var cycle = new BillingCycleSnapshot(id, scope, input, id.ToString("N"));
        var attemptId = DeterministicGuid.Create("goodshepherd.billing.attempt", scope.TenantId, id, 1);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var configuration = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var owner = (IDisposable)configuration;
        await using var provider = new ServiceCollection().AddToolUtility(configuration, "GoodShepherd2")
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var manager = provider.GetRequiredService<IDataverseConnectionManager>();
        var deployment = new SchedulingOptions("GoodShepherd2", organization,
            "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true");
        var authority = new D365BillingAuthority(manager, deployment, scope.ProviderCode, scope.MerchantId);
        GoodShepherd2SchedulingCrmLease.Execute(manager, organization, service =>
        {
            D365BillingAuthority.VerifyTenant(service, scope.TenantId);
            Assert.Equal("g201", service.Retrieve("account", scope.TenantId,
                new ColumnSet("new_tenantcode")).GetAttributeValue<string>("new_tenantcode"));
            D365BillingAuthority.RequirePublishedBillingCycleShape(service);
            D365BillingAuthority.RequirePublishedPaymentAttemptShape(service);
            Assert.Empty(ReadPeriod(service, scope.TenantId, "2098-10"));
            Assert.Empty(ReadAttempts(service, cycle, attemptId));
            return true;
        }, timeout.Token);
        await File.WriteAllTextAsync(Path.Combine(root, "evidence", "gs2", "G4-1", $"d5-{input.PlanCode}.json"),
            JsonSerializer.Serialize(new { organization, scope.TenantId, id, attemptId, input.PlanCode, input.Period }), timeout.Token);
        try
        {
            GoodShepherd2SchedulingCrmLease.Execute(manager, organization, service =>
            {
                D365BillingAuthority.VerifyTenant(service, scope.TenantId);
                var create = D365BillingAuthority.CreateBillingPeriodRequest(cycle);
                create.Target["new_timelineopened"] = true;
                Assert.Equal(id, service.Create(create.Target));
                return true;
            }, timeout.Token);
            var expected = await authority.ExecuteAsync(scope, tx =>
            {
                var first = ((IBillingScheduledOrder)tx).FindScheduledOrder(cycle);
                Assert.Equal(0, first.Attempts);
                var next = first with { Attempts = 1, LastAttemptDay = 5, Version = 2 };
                Assert.True(tx.TryUpdateOrder(next, first.Version));
                var cutoff = D365BillingAuthority.ToUtc(D365BillingAuthority.BillingTimelineDueAt(cycle, BillingTimelineStage.Day12));
                tx.StageAttempt(new BillingAttemptIntent(attemptId, scope, id, cycle.OrderNo, 1, "REGULAR", cutoff));
                return next;
            }, timeout.Token);
            Assert.Equal(expected, await authority.ExecuteAsync(scope,
                tx => ((IBillingScheduledOrder)tx).FindScheduledOrder(cycle), timeout.Token));
            output.WriteLine($"g201 D5 Intent=1 Replay=1 Period={id:D} Attempt={attemptId:D} BankRequests=0");
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            GoodShepherd2SchedulingCrmLease.Execute(manager, organization, service =>
            {
                D365BillingAuthority.VerifyTenant(service, scope.TenantId);
                var periods = ReadPeriod(service, scope.TenantId, "2098-10");
                var attempts = ReadAttempts(service, cycle, attemptId);
                if (periods.Count == 0 && attempts.Count == 0)
                    return false;
                var period = Assert.Single(periods);
                Assert.Equal(id, period.Id);
                Assert.Equal(input.PlanCode, period.GetAttributeValue<string>("new_plancode"));
                Assert.Equal(scope.TenantId, period.GetAttributeValue<EntityReference>("new_tenantid").Id);
                Assert.True(Assert.IsType<bool>(period["new_timelineopened"]));
                Assert.Equal(D365BillingAuthority.FormatD19(1 + attempts.Count), period.GetAttributeValue<string>("new_businessversion"));
                Assert.Equal(100000000 + attempts.Count, period.GetAttributeValue<OptionSetValue>("new_periodstatus").Value);
                var deletes = new OrganizationRequestCollection();
                if (attempts.Count > 0)
                {
                    var attempt = Assert.Single(attempts);
                    Assert.Equal(attemptId, attempt.Id);
                    Assert.Equal(scope.TenantId, attempt.GetAttributeValue<EntityReference>("new_tenantid").Id);
                    Assert.Equal(id, attempt.GetAttributeValue<EntityReference>("new_billingperiodid").Id);
                    Assert.Equal(cycle.OrderNo, attempt.GetAttributeValue<string>("new_merchantorderno"));
                    Assert.Equal(1, attempt.GetAttributeValue<int>("new_attemptno"));
                    Assert.Equal(100000002, attempt.GetAttributeValue<OptionSetValue>("new_outcome").Value);
                    Assert.Equal(100000000, attempt.GetAttributeValue<OptionSetValue>("new_transportstate").Value);
                    Assert.False(attempt.Contains("new_attemptedon") || attempt.Contains("new_transportclosedon"));
                    deletes.Add(ExactDelete(attempt));
                }
                deletes.Add(ExactDelete(period));
                service.Execute(new ExecuteTransactionRequest { Requests = deletes, ReturnResponses = false });
                Assert.Empty(ReadPeriod(service, scope.TenantId, "2098-10"));
                Assert.Empty(ReadAttempts(service, cycle, attemptId));
                output.WriteLine($"D5 Cleanup={deletes.Count} Remaining=0");
                return true;
            }, cleanup.Token);
        }
    }

    /// <summary>同時核對原單、帳期與主鍵，任何衝突都拒絕建立或清理。</summary>
    private static DataCollection<Entity> ReadAttempts(IOrganizationService service, BillingCycleSnapshot cycle, Guid attemptId)
    {
        var query = new QueryExpression("new_paymentattempt")
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_tenantid", "new_billingperiodid", "new_merchantorderno", "new_attemptno",
                "new_outcome", "new_transportstate", "new_attemptedon", "new_transportclosedon", "versionnumber"),
            Criteria = new FilterExpression(LogicalOperator.Or)
        };
        query.Criteria.AddCondition("new_billingperiodid", ConditionOperator.Equal, cycle.Id);
        query.Criteria.AddCondition("new_merchantorderno", ConditionOperator.Equal, cycle.OrderNo);
        query.Criteria.AddCondition("new_paymentattemptid", ConditionOperator.Equal, attemptId);
        return service.RetrieveMultiple(query).Entities;
    }

    /// <summary>只使用剛讀回的原列版次，傳輸啟動或任何同步修改均使整批回收回滾。</summary>
    private static DeleteRequest ExactDelete(Entity row)
    {
        var version = Assert.IsType<long>(row["versionnumber"]).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return new DeleteRequest
        {
            Target = new EntityReference(row.LogicalName, row.Id) { RowVersion = version },
            ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
        };
    }

    /// <summary>按教會及固定月份查兩筆即可辨識唯一鍵衝突，清理前須另外驗證主鍵、當次標記及原狀態。</summary>
    private static DataCollection<Entity> ReadPeriod(IOrganizationService service, Guid tenant, string period = "2098-11")
    {
        var query = new QueryExpression("new_billingperiod")
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_tenantid", "new_plancode", "new_businessversion", "new_timelineopened",
                "new_periodstatus", "versionnumber")
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, tenant);
        query.Criteria.AddCondition("new_periodkey", ConditionOperator.Equal, period);
        return service.RetrieveMultiple(query).Entities;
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
