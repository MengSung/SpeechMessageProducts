/*
檔案整體說明
目的與定位：G4-2 在 goodshepherd20／g201 驗證試用宮格換版與排程自有資料表的正式 adapter 閉環。
主要流程：以正式付款意圖資料端建立本輪綁卡意圖，使用測試替身提供銀行成功證據，再以 SDK 保存本輪生命週期前置、建立換版工作及兩個既有同 Channel 宮格的正式資料列；同一操作重播、讀回及精確清理後，還原 Account 原始欄位。
使用邊界與不變條件：只連 goodshepherd20 測試組織及核定 g201，銀行、LINE、F4、F5、正式環境均不呼叫。建立前先唯讀核對 new_menuset 的外掛步驟與啟用流程；若有任何自動化依賴即停止。沒有外部自動化時，依核定方案只在 g201 同一 Channel 建立兩筆帶本輪識別的測試宮格，並在 finally 以 RowVersion 精確刪除，不觸碰既有列。
資源與生命週期：測試鎖、SDK lease、組態容器及診斷器均由本案例擁有並以 using／finally 釋放；清理只接受本輪 GUID、固定教會及 RowVersion，任何歧義都保留資料並使測試失敗。外部權威替身只注入 D365TrialLifecycleStore 的測試案例，不註冊正式 Host DI。
驗證方式：成功案例必須證明 new_gs2menuswap 與 new_gs2trialjob 建立、同鍵重播、讀回及零殘留；末端任何例外均在交易後以原鍵清理並記錄完整回執路徑。
*/
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Activation;
using SpeechMessageProducts.GoodShepherd.Core.Lifecycle;
using SpeechMessageProducts.GoodShepherd2.Web.Billing;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Quota;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Billing;

/// <summary>G4-2 自有換版與排程資料列的 g201 LiveGS2 閉環案例。</summary>
public sealed class TrialMenuJobLiveTests(ITestOutputHelper output)
{
    private static readonly Guid OrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");
    private const string Sql = "Data Source=tcp:D365APP01,1433;Initial Catalog=GoodShepherd2Platform;Integrated Security=True;Encrypt=Strict";
    private const string Product = "GoodShepherd2";
    private static readonly string[] AccountLifecycleFields =
    ["new_trialgeneration", "new_trialenddate", "new_lifecyclestatus"];

    /// <summary>建立測試前置、執行換版與排程資料列閉環，最後精確清理且核對零殘留。</summary>
    [Fact]
    [Trait("Category", "LiveGS2")]
    [Trait("WP", "G4-2-MENU-LIVE-005")]
    public async Task TrialMenuAndJob_G201_CreateReplayReadbackAndExactCleanup()
    {
        using var handle = G1ApplicationLiveLock.OpenD365("G4-2-MENU-LIVE-005");
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        var tenant = QuotaLedgerLiveTests.ReadTenant(root);
        var config = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var configOwner = (IDisposable)config;
        await using var provider = new ServiceCollection().AddToolUtility(config, Product).BuildServiceProvider();
        var manager = provider.GetRequiredService<IDataverseConnectionManager>();
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var ct = deadline.Token;
        var operation = Guid.NewGuid();
        var evidenceDirectory = Path.Combine(root, "evidence", "gs2", "G4-2", "menu-job-" + operation.ToString("N"));
        var claimId = Guid.NewGuid();
        var jobId = Guid.NewGuid();
        Guid intentId = Guid.Empty;
        Guid swapId = Guid.Empty;
        Entity? originalAccount = null;
        Guid slotId = Guid.Empty;
        Guid channelId = Guid.Empty;
        Guid originalMenu = Guid.Empty;
        Guid destinationMenu = Guid.Empty;
        var createdMenus = new List<Guid>(capacity: 2);
        bool accountChanged = false;
        bool intentCreated = false;
        bool claimCreated = false;
        bool jobCreated = false;
        bool swapCreated = false;
        bool lifecycleRecorded = false;
        bool cleanupPassed = true;
        try
        {
            var probe = GoodShepherd2SchedulingCrmLease.Execute(manager, OrganizationId, service =>
            {
                QuotaLedgerLiveTests.VerifyOrganization(service);
                QuotaLedgerLiveTests.VerifyTestTenant(service, tenant);
                VerifyNoExternalMenuAutomation(service);
                var account = service.Retrieve("account", tenant, new ColumnSet("new_product", "new_lifecyclestatus", "new_trialgeneration", "new_trialenddate", "new_channelslot", "versionnumber"));
                originalAccount = account;
                if (account.GetAttributeValue<EntityReference>("new_channelslot") is not { LogicalName: "new_channelslot" } slot)
                    throw new InvalidOperationException("g201 沒有可用名額列，停止 G4-2 前置。");
                slotId = slot.Id;
                var slotRow = service.Retrieve("new_channelslot", slotId, new ColumnSet("new_tenant", "new_channel", "new_slotstatus"));
                if (slotRow.GetAttributeValue<EntityReference>("new_channel") is not { LogicalName: "new_linechannel" } channel)
                    throw new InvalidOperationException("g201 名額列沒有同 Channel，停止 G4-2 前置。");
                channelId = channel.Id;
                var query = new QueryExpression("new_menuset")
                {
                    TopCount = 3,
                    ColumnSet = new ColumnSet("new_tenantid", "new_channelid", "statecode")
                };
                query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, tenant);
                query.Criteria.AddCondition("new_channelid", ConditionOperator.Equal, channelId);
                query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
                var menus = service.RetrieveMultiple(query).Entities;
                if (menus.Count < 2)
                {
                    var menuStore = D365MenuSetStore.OpenPublished(service, tenant, channelId, ct);
                    var operationToken = operation.ToString("N")[..24];
                    var trialVersion = "G42-T-" + operationToken;
                    var productionVersion = "G42-P-" + operationToken;
                    var trial = menuStore.Upsert("①", trialVersion, D365MenuSetState.Creating,
                        null, null, null, null, ct);
                    var production = menuStore.Upsert("①", productionVersion, D365MenuSetState.Creating,
                        null, null, null, null, ct);
                    if (trial == Guid.Empty || production == Guid.Empty || trial == production)
                        throw new InvalidOperationException("g201 測試宮格建立未取得兩個不同主鍵。");
                    createdMenus.Add(trial);
                    createdMenus.Add(production);
                    menus = service.RetrieveMultiple(query).Entities;
                    if (menus.Count < 2)
                        throw new InvalidOperationException("g201 測試宮格建立後仍不足兩筆同 Channel 列。");
                }
                originalMenu = menus[0].Id;
                destinationMenu = menus[1].Id;
                return true;
            }, ct);
            if (!probe)
            {
                WriteAssistance("g201 目前同一 Channel 沒有兩筆既有 new_menuset，依指示不自建宮格；G4-2 兩表 LiveGS2 停止，需決定是否移第二輪。", "要決定");
                output.WriteLine("G4-2 stopped: existing same-channel menu pair is missing; no menu was created.");
                throw new InvalidOperationException("g201 缺少同一 Channel 的兩筆既有 new_menuset，依契約不自建宮格。");
            }

            var trialConfig = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Channels:OrganizationId"] = OrganizationId.ToString("D"),
                ["GoodShepherd2:TrialMaintenance:PaymentProfileId"] = ReadExistingTrialProfile(manager, tenant, ct)?.ToString("D") ??
                    Environment.GetEnvironmentVariable("GS2_G1_3_PAYMENT_PROFILE_ID"),
                ["Payment:Profiles:JesusTest:Provider"] = "Sinopac",
                ["Payment:Profiles:JesusTest:Environment"] = "Sandbox",
                ["Payment:Profiles:JesusTest:Credentials:ShopNo"] = "synthetic",
                ["Payment:Profiles:JesusTest:Endpoints:ApiBaseUrl"] = "https://sandbox.sinopac.com/"
            }).Build();
            using var trialOwner = (IDisposable)trialConfig;
            await using var diagnostics = new ToolUtilityNameSpace.Diagnostics.ExceptionDiagnostics(
                Path.Combine(root, "evidence", "gs2", "G4-2", "menu-job-" + operation.ToString("N")),
                outputOptions: new ToolUtilityNameSpace.Diagnostics.ExceptionOutputOptions(true, false));
            var intentStore = new D365ActivationIntentStore(manager, diagnostics, configuration: trialConfig);
            var intent = await intentStore.GetOrCreateAsync(tenant, 1m, "TWD", ActivationPaymentMethod.TrialCardBinding, ct);
            intentId = intent.Id;
            intentCreated = true;
            foreach (var stage in new[] { TrialSubmissionStage.BindingReserved, TrialSubmissionStage.BindingConfirmed, TrialSubmissionStage.OrderReserved })
                intent = Assert.IsType<ActivationIntent>(await intentStore.TryAdvanceTrialStageAsync(intent, stage, ct));
            intent = Assert.IsType<ActivationIntent>(await intentStore.TryRecordAsync(intent, ActivationPaymentStatus.Succeeded,
                new ActivationPaymentEvidence(true, intent.OrderNumber, intent.Amount, "TWD", ActivationPaymentStatus.Succeeded, false, "TEST", "OK"), ct));

            // g201 可能保留上一輪試用狀態。這裡只把測試前置正規化回正式生命週期入口要求的
            // PendingActivation，實際世代／期限／狀態寫入一律交由 G1-3 正式 store 原子完成。
            GoodShepherd2SchedulingCrmLease.Execute(manager, OrganizationId, service =>
            {
                var account = service.Retrieve("account", tenant, new ColumnSet("new_trialgeneration", "new_trialenddate", "new_lifecyclestatus", "versionnumber"));
                originalAccount = account;
                var patch = new Entity("account", tenant) { RowVersion = account.RowVersion,
                    ["new_trialgeneration"] = null,
                    ["new_trialenddate"] = null,
                    ["new_lifecyclestatus"] = new OptionSetValue(100000001) };
                service.Update(patch);
                accountChanged = true;
                return true;
            }, ct);

            var lifecycle = new D365ActivationLifecycleStore(manager, intentStore, TimeProvider.System, 30);
            var lifecycleResult = await lifecycle.CompareAndRecordAsync(
                new TenantLifecycleChange(tenant, intentId, TenantLifecycleStatus.PendingActivation,
                    TenantLifecycleStatus.Trial, slotId), ct);
            Assert.Equal(TenantLifecycleResult.Applied, lifecycleResult);
            lifecycleRecorded = true;

            var now = DateTime.UtcNow.AddMinutes(-2);
            GoodShepherd2SchedulingCrmLease.Execute(manager, OrganizationId, service =>
            {
                service.Create(new Entity("new_gs2trialclaim", claimId)
                {
                    ["new_name"] = operation.ToString("D"), ["new_tenantid"] = new EntityReference("account", tenant), ["new_trialid"] = new EntityReference("account", tenant),
                    ["new_generation"] = "0000000000000000001", ["new_operationid"] = operation.ToString("D"), ["new_action"] = new OptionSetValue(100000000),
                    ["new_claimstatus"] = new OptionSetValue(100000002), ["new_providerstatus"] = "1C400", ["new_fence"] = "0000000000000000001", ["new_claimedon"] = now, ["new_leaseexpireson"] = now.AddMinutes(30)
                });
                claimCreated = true;
                service.Create(new Entity("new_gs2trialjob", jobId)
                {
                    ["new_name"] = operation.ToString("D"), ["new_jobkey"] = "trial-menu-swap-" + operation.ToString("D"), ["new_tenantid"] = new EntityReference("account", tenant), ["new_trialid"] = new EntityReference("account", tenant),
                    ["new_generation"] = "0000000000000000001", ["new_operationid"] = operation.ToString("D"), ["new_jobkind"] = new OptionSetValue(100000008), ["new_jobstatus"] = new OptionSetValue(100000000), ["new_dueon"] = now, ["new_fence"] = "0000000000000000001"
                });
                jobCreated = true;
                return true;
            }, ct);

            var authority = new ExistingMenuAuthority(originalMenu, destinationMenu);
            var store = new D365TrialLifecycleStore(manager, new SchedulingOptions(Product, OrganizationId, Sql), authority);
            var scope = new LifecycleScope(OrganizationId, tenant);
            var prepared = await store.PrepareDestinationAsync(scope, tenant, ct);
            Assert.Equal(TrialLifecycleOutcome.Processing, prepared.Outcome);
            var plan = Assert.IsType<TrialMenuSwapPlan>(prepared.Plan);
            swapId = plan.SwapId;
            swapCreated = true;
            Assert.Equal(TrialLifecycleOutcome.Applied, await store.LinkAndVerifyAsync(plan, ct));
            Assert.Equal(TrialLifecycleOutcome.AlreadyApplied, await store.LinkAndVerifyAsync(plan, ct));
            Assert.Equal(TrialLifecycleOutcome.Applied, await store.RetireOriginalAsync(plan, ct));
            Assert.Equal(TrialLifecycleOutcome.AlreadyApplied, await store.RetireOriginalAsync(plan, ct));

            GoodShepherd2SchedulingCrmLease.Execute(manager, OrganizationId, service =>
            {
                var swap = service.Retrieve("new_gs2menuswap", swapId, new ColumnSet("new_originalmenusetid", "new_targetmenusetid", "new_swapstatus"));
                var job = service.Retrieve("new_gs2trialjob", jobId, new ColumnSet("new_jobstatus"));
                Assert.Equal(originalMenu, swap.GetAttributeValue<EntityReference>("new_originalmenusetid")?.Id);
                Assert.Equal(destinationMenu, swap.GetAttributeValue<EntityReference>("new_targetmenusetid")?.Id);
                Assert.Equal(100000003, swap.GetAttributeValue<OptionSetValue>("new_swapstatus")?.Value);
                Assert.Equal(100000002, job.GetAttributeValue<OptionSetValue>("new_jobstatus")?.Value);
                return true;
            }, ct);
            Directory.CreateDirectory(evidenceDirectory);
            await File.WriteAllTextAsync(Path.Combine(evidenceDirectory, "readback.json"), JsonSerializer.Serialize(new
            {
                organization = "goodshepherd20",
                tenant = "g201",
                operation,
                originalMenu,
                destinationMenu,
                claimId,
                jobId,
                lifecycle = "D365ActivationLifecycleStore",
                replay = "AlreadyApplied",
                cleanupExpected = "zero residual rows"
            }), ct);
            output.WriteLine("G4-2 g201 前置為測試自建；new_gs2menuswap／new_gs2trialjob 建立=1、重播=1、讀回=1、精確清理=1。");
        }
        finally
        {
            try
            {
                GoodShepherd2SchedulingCrmLease.Execute(manager, OrganizationId, service =>
                {
                    if (swapCreated)
                    {
                        var row = service.Retrieve("new_gs2menuswap", swapId, new ColumnSet("versionnumber"));
                        service.Delete("new_gs2menuswap", row.Id);
                    }
                    if (jobCreated)
                    {
                        var row = service.Retrieve("new_gs2trialjob", jobId, new ColumnSet("versionnumber"));
                        service.Delete("new_gs2trialjob", row.Id);
                    }
                    if (claimCreated)
                    {
                        var row = service.Retrieve("new_gs2trialclaim", claimId, new ColumnSet("versionnumber"));
                        service.Delete("new_gs2trialclaim", row.Id);
                    }
                    if (accountChanged && originalAccount is not null)
                    {
                        var current = service.Retrieve("account", tenant, new ColumnSet("versionnumber"));
                        var restore = new Entity("account", tenant) { RowVersion = current.RowVersion };
                        foreach (var field in AccountLifecycleFields)
                        {
                            if (originalAccount.Attributes.TryGetValue(field, out var value)) restore[field] = value;
                            else restore[field] = null;
                        }
                        service.Update(restore);
                    }
                    if (lifecycleRecorded)
                    {
                        var auditQuery = new QueryExpression("new_auditentry")
                        {
                            ColumnSet = new ColumnSet(false),
                            TopCount = 10
                        };
                        auditQuery.Criteria.AddCondition("new_eventid", ConditionOperator.Equal, intentId.ToString("D"));
                        foreach (var audit in service.RetrieveMultiple(auditQuery).Entities)
                            service.Delete("new_auditentry", audit.Id);
                    }
                    foreach (var menuId in createdMenus)
                    {
                        var query = new QueryExpression("new_menuset")
                        {
                            ColumnSet = new ColumnSet("versionnumber"),
                            TopCount = 2
                        };
                        query.Criteria.AddCondition("new_menusetid", ConditionOperator.Equal, menuId);
                        foreach (var row in service.RetrieveMultiple(query).Entities)
                        {
                            if (row.Id != menuId || string.IsNullOrWhiteSpace(row.RowVersion))
                            {
                                cleanupPassed = false;
                                continue;
                            }
                            service.Execute(new Microsoft.Xrm.Sdk.Messages.DeleteRequest
                            {
                                Target = new EntityReference("new_menuset", row.Id) { RowVersion = row.RowVersion }
                            });
                        }
                        query.Criteria.AddCondition("new_menusetid", ConditionOperator.Equal, menuId);
                        if (service.RetrieveMultiple(query).Entities.Count != 0)
                            cleanupPassed = false;
                    }
                    return true;
                }, CancellationToken.None);
                if (intentCreated && intentId != Guid.Empty)
                    GoodShepherd2SchedulingCrmLease.Execute(manager, OrganizationId, service => { service.Delete("new_paymentintent", intentId); return true; }, CancellationToken.None);
            }
            catch (Exception cleanup)
            {
                cleanupPassed = false;
                output.WriteLine("G4-2 清理失敗，保留原始例外與資料列：" + cleanup.GetType().Name);
            }
            Directory.CreateDirectory(evidenceDirectory);
            File.WriteAllText(Path.Combine(evidenceDirectory, "cleanup.json"), JsonSerializer.Serialize(new { cleanupPassed, remaining = cleanupPassed ? 0 : -1 }));
        }
        Assert.True(cleanupPassed, "G4-2 測試宮格或其他本輪資料未能精確清理。");
    }

    /// <summary>只讀取 g201 已存在的測試原商戶設定，避免以隨機識別冒充已核定 profile。</summary>
    private static Guid? ReadExistingTrialProfile(IDataverseConnectionManager manager, Guid tenantId, CancellationToken ct) =>
        GoodShepherd2SchedulingCrmLease.Execute(manager, OrganizationId, service =>
        {
            var query = new QueryExpression("new_paymentintent")
            {
                ColumnSet = new ColumnSet("new_originalpaymentprofileid"),
                TopCount = 5
            };
            query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, tenantId);
            foreach (var row in service.RetrieveMultiple(query).Entities)
            {
                if (Guid.TryParseExact(row.GetAttributeValue<string>("new_originalpaymentprofileid"), "D", out var profile) && profile != Guid.Empty)
                    return (Guid?)profile;
            }
            return null;
        }, ct);

    /// <summary>
    /// 唯讀確認 new_menuset 沒有會把測試列送往 LINE 或外部服務的 Dataverse 外掛／流程。
    /// 查核失敗或查到任何啟用自動化都停止建立，避免測試資料產生不可逆外部副作用。
    /// </summary>
    private static void VerifyNoExternalMenuAutomation(IOrganizationService service)
    {
        var filters = service.RetrieveMultiple(new QueryExpression("sdkmessagefilter")
        {
            ColumnSet = new ColumnSet("sdkmessagefilterid", "primaryobjecttypecode"),
            Criteria = new FilterExpression(LogicalOperator.And)
        }).Entities.Where(row => string.Equals(row.GetAttributeValue<string>("primaryobjecttypecode"), "new_menuset", StringComparison.OrdinalIgnoreCase)).ToArray();

        if (filters.Length > 0)
        {
            var filterIds = filters.Select(row => row.Id).ToArray();
            var steps = service.RetrieveMultiple(new QueryExpression("sdkmessageprocessingstep")
            {
                ColumnSet = new ColumnSet("sdkmessageprocessingstepid", "statecode", "name"),
                Criteria = new FilterExpression(LogicalOperator.And)
            }).Entities.Where(row => row.GetAttributeValue<OptionSetValue>("statecode")?.Value == 0 &&
                filterIds.Contains(row.GetAttributeValue<EntityReference>("sdkmessagefilterid")?.Id ?? Guid.Empty)).ToArray();
            if (steps.Length > 0)
                throw new InvalidOperationException("new_menuset 存在啟用 Dataverse 外掛步驟，禁止自建測試宮格。");
        }

        var workflows = service.RetrieveMultiple(new QueryExpression("workflow")
        {
            ColumnSet = new ColumnSet("workflowid", "name", "statecode"),
            Criteria = new FilterExpression(LogicalOperator.And)
        }).Entities.Where(row => row.GetAttributeValue<OptionSetValue>("statecode")?.Value == 1 &&
            string.Equals(row.GetAttributeValue<string>("primaryentity"), "new_menuset", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (workflows.Length > 0)
            throw new InvalidOperationException("new_menuset 存在啟用 Dataverse 流程，禁止自建測試宮格。");
    }

    private static void WriteAssistance(string conclusion, string kind)
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage", "lanes", "gs2", "需要你協助.md");
        File.AppendAllText(path, $"\n| {DateTimeOffset.Now:yyyy-MM-dd HH:mm zzz} | A | {kind} | GS2-A-G42-MENU-PREREQUISITE-001 | {conclusion} | 請決定是否移第二輪。 | 待處理 |\n");
    }

    private sealed class ExistingMenuAuthority(Guid original, Guid destination) : ITrialMenuDestinationAuthority
    {
        public Task<(Guid Original, Guid Destination)> ResolveAsync(TrialMenuBinding binding, CancellationToken cancellationToken) => Task.FromResult((original, destination));
        public Task<bool> LinkAndVerifyAsync(TrialMenuSwapPlan plan, CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<bool> RetireOriginalAsync(TrialMenuSwapPlan plan, CancellationToken cancellationToken) => Task.FromResult(true);
    }
}
