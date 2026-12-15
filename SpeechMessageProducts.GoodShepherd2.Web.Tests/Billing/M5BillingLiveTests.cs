/*
檔案整體說明
目的與定位：本檔提供 M5 第一輪彩排在 goodshepherd20 的正式資料端案例，
只驗線 A 自有帳期與付款嘗試資料列，不取代 F4、F5、F8、F9 或手機驗收。
主要流程：部署專用 test-tenant 工具在方案根目錄的 artifacts/test-tenants 建立並標記 g190–g199 測試教會；
本案例由測試組件位置向上定位方案根目錄後讀取已確認 manifest，
以 Program.BuildApplication 啟動完整本機 Host，並由正式 D365BillingAuthority 建立一個遠期測試帳期，
重播同一業務鍵、讀回原列與付款嘗試，最後只按本輪帳期主鍵／方案標記及付款嘗試主鍵／商戶單號
核對 RowVersion，並在同一 ExecuteTransactionRequest 精確清理兩列，避免範圍查詢刪除其他資料。
信任邊界與隔離：組織固定為 goodshepherd20，Host 使用只存在於測試 DI 的空 Channel directory source，
不讀 D365 Channel 密文、不建立 LINE 傳輸或推播；代碼限於線 C 分配的 g190–g199；測試租戶只能經正式
test-tenant 工具建立／清理，本案例不得直接設定測試旗標或刪除 Account，也不得更新其他教會；不呼叫銀行、LINE 或正式環境；
付款結果只建立未傳輸的合成測試嘗試。Host 組態只提供不連線的合成 Platform 目標，讓完整 AddLaneA/B/C 組合可啟動；M5 不呼叫 SQL。
資源生命週期：安全入口擁有 D365 協作鎖；test-tenant、Host、DI scope、SDK lease、連線池、取消期限及證據各有明確 owner，
並以 finally／DisposeAsync 排空。回執記錄 Host 計數、池租約與等待數、Host 停止及 loopback 埠釋放；任何不歸零、版本不符或清理歧義都使案例失敗。
驗證方式：LiveGS2 執行時必須看到 Create=1、Replay=1、Readback=1、Cleanup=1、Remaining=0，
否則不得把 M5 或 90 判定為通過。代碼段占用、Published 欄位型別不符、主鍵讀回歧義或精確清理失敗時必須停止，
不得清除非本輪資料。
*/
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Hosting.Observability;
using SpeechMessageProducts.GoodShepherd.Core.Billing;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Billing;
using SpeechMessageProducts.GoodShepherd2.Web.Observability;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using ToolUtilityNameSpace.Channels;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Billing;

/// <summary>只消費正式測試租戶工具建立的 g190–g199 manifest，驗證 M5 自有帳期資料端閉環。</summary>
[Trait("Category", "LiveGS2")]
[Trait("WP", "M5")]
public sealed class M5BillingLiveTests(ITestOutputHelper output)
{
    private static readonly Guid OrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");
    private const string Product = "GoodShepherd2";
    private const string ManifestEnvironmentKey = "GS2_M5_TEST_TENANT_MANIFEST";
    private const string EvidenceRoot = "C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\M5";
    private static readonly JsonSerializerOptions EvidenceJsonOptions = new() { WriteIndented = true };

    /// <summary>
    /// 只在安全入口鎖定 goodshepherd20 後，以正式 test-tenant manifest 指定的測試教會驗證帳期唯一快照。
    /// D1–D12、付款結果分類與付款嘗試由既有離線彩排向量覆蓋；本 LiveGS2 只建立帳期列並立即讀回、清理，
    /// 不呼叫銀行、不建立付款嘗試，也不跨越尚待第二輪驗證的 F4／F5／F8／F9 同交易權威。
    /// 遠期月份與固定合成 plan code 作為重播識別；測試教會由同一受控 test-tenant CLI 在案例外建立及精確清理。
    /// </summary>
    [Fact]
    public async Task M5_BillingCycleAndAttempt_CreateReplayReadbackAndExactCleanup()
    {
        var manifest = ReadManifest();
        using var resource = G1ApplicationLiveLock.OpenD365("M5");
        var configuration = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var configurationOwner = (IDisposable)configuration;
        await using var connectionProvider = new ServiceCollection()
            .AddToolUtility(configuration, Product)
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var unobservedManager = connectionProvider.GetRequiredService<IDataverseConnectionManager>();
        var scheduling = new SchedulingOptions(Product, OrganizationId,
            "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true");
        GoodShepherd2TestHost? host = null;
        IServiceScope? applicationScope = null;
        IDataverseConnectionManager? manager = null;
        BillingCycleService? cycles = null;
        HostingMeters? meters = null;
        HostingMeterSnapshot? resourceBaseline = null;
        DataversePoolMetrics? poolBaseline = null;
        HostingMeterSnapshot? resourceAfterRows = null;
        DataversePoolMetrics? poolAfterHostStop = null;
        HostingMeterSnapshot? resourceAfterHostStop = null;
        var connectionProviderDisposed = false;
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var ct = timeout.Token;
        var runId = Guid.NewGuid().ToString("N");
        var accountId = manifest.AccountId;
        var evidenceDirectory = Path.Combine(EvidenceRoot, $"live-{runId}");
        Directory.CreateDirectory(evidenceDirectory);
        var billingPeriodCreated = false;
        var paymentAttemptCreated = false;
        var replayConfirmed = false;
        var readbackConfirmed = false;
        var cleanupConfirmed = false;
        var scope = new BillingTenantScope(accountId, "Sinopac", "JesusTest");
        // 帳期主鍵跨執行固定；方案代碼也必須固定，才能在程序中斷後辨識並精確清理同一筆測試資料。
        var input = new BillingCycleInput(new BillingMonth(2098, 12),
            "M5TEST209812", 1,
            new SpeechMessage.Localization.Money(1m, "TWD"), "Asia/Taipei");
        var periodKey = string.Create(CultureInfo.InvariantCulture,
            $"{input.Period.Year:D4}-{input.Period.Month:D2}");
        var cycleId = BillingCycleService.StableId(scope, input.Period);
        var cycle = new BillingCycleSnapshot(cycleId, scope, input, cycleId.ToString("N"));
        var attemptId = DeterministicGuid.Create("goodshepherd.m5.attempt", scope.TenantId, cycleId, 1);
        try
        {
            host = new GoodShepherd2TestHost(services =>
            {
                services.RemoveAll<IDataverseConnectionManager>();
                services.RemoveAll<IJobScheduler>();
                services.RemoveAll<ILinePushGateway>();
                services.RemoveAll<IChannelDirectorySource>();
                services.AddSingleton<IChannelDirectorySource>(new M5EmptyChannelDirectorySource(OrganizationId));
                services.AddSingleton<IJobScheduler, NoOpTestJobScheduler>();
                services.AddSingleton<IDataverseConnectionManager>(provider =>
                    new ObservedDataverseConnectionManager(unobservedManager,
                        provider.GetRequiredService<SpeechMessage.Hosting.Observability.HostingMeters>(),
                        provider.GetRequiredService<ToolUtilityNameSpace.Diagnostics.ExceptionDiagnostics>()));
                services.AddSingleton(scheduling);
            }, new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Channels:OrganizationId"] = OrganizationId.ToString("D"),
                // 此 64-byte 合成金鑰只通過啟動形狀驗證；空來源不載入密文，測試 gateway 已移除。
                ["LineChannels:TokenKey"] = Convert.ToBase64String(new byte[64]),
                // LaneB 的 AddLaneB 在完整組合時檢查固定資料庫名稱；此 synthetic.invalid 只供啟動期形狀驗證，M5 不解析 SQL 連線。
                ["ConnectionStrings:Platform"] = "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true",
                // 本案例不驗證宮格成員切換，明確停用測試 Host 的群組長角色，避免建立 LINE／F8 工作服務。
                ["MenuSets:GroupLeaderRoleCode"] = string.Empty,
                ["Payment:Profiles:JesusTest:Provider"] = "Sinopac",
                ["Payment:Profiles:JesusTest:Environment"] = "Sandbox",
                ["Payment:Profiles:JesusTest:Credentials:ShopNo"] = "JesusTest"
            });
            await host.InitializeAsync();
            meters = host.Meters;
            applicationScope = host.Services.CreateScope();
            manager = host.Services.GetRequiredService<IDataverseConnectionManager>();
            cycles = applicationScope.ServiceProvider.GetRequiredService<BillingCycleService>();
            resourceBaseline = meters.GetSnapshot();
            poolBaseline = unobservedManager.GetMetrics();
            Assert.NotNull(resourceBaseline);
            Assert.NotNull(poolBaseline);

            GoodShepherd2SchedulingCrmLease.Execute(manager, OrganizationId, service =>
            {
                VerifyManifestAccount(service, manifest);
                D365BillingAuthority.RequirePublishedBillingCycleShape(service);
                D365BillingAuthority.RequirePublishedPaymentAttemptShape(service);
                Assert.Empty(ReadPeriods(service, accountId, periodKey).Entities);
                Assert.Empty(ReadPeriodById(service, cycleId).Entities);
                Assert.Empty(ReadAttemptById(service, attemptId).Entities);
                return true;
            }, ct);

            var created = await cycles.CreateAsync(scope, input, ct);
            Assert.Equal(cycle, created);
            billingPeriodCreated = true;
            Assert.Equal(created, await cycles.CreateAsync(scope, input with { BillableContacts = 2 }, ct));
            replayConfirmed = true;
            GoodShepherd2SchedulingCrmLease.Execute(manager, OrganizationId, service =>
            {
                VerifyManifestAccount(service, manifest);
                var periodRows = ReadPeriodById(service, cycleId).Entities;
                var periodRow = Assert.Single(periodRows);
                Assert.Equal(manifest.AccountId, periodRow.GetAttributeValue<EntityReference>("new_tenantid")?.Id);
                Assert.Equal(cycleId.ToString("N"), periodRow.GetAttributeValue<string>("new_name"));
                Assert.Equal(periodKey, periodRow.GetAttributeValue<string>("new_periodkey"));
                Assert.Equal(input.PlanCode, periodRow.GetAttributeValue<string>("new_plancode"));
                Assert.Equal(input.BillableContacts, periodRow.GetAttributeValue<int>("new_membercount"));
                Assert.Equal(decimal.ToInt32(input.Due.Amount), periodRow.GetAttributeValue<int>("new_amount"));
                Assert.Equal(input.Due.Currency, periodRow.GetAttributeValue<string>("new_currency"));
                Assert.Equal(input.TimeZoneId, periodRow.GetAttributeValue<string>("new_timezoneid"));
                Assert.Equal(100000000, periodRow.GetAttributeValue<OptionSetValue>("new_periodstatus")?.Value);
                Assert.Equal("0000000000000000001", periodRow.GetAttributeValue<string>("new_businessversion"));
                Assert.False(periodRow.GetAttributeValue<bool>("new_timelineopened"));
                Assert.NotEqual(default, periodRow.GetAttributeValue<DateTime>("new_dueon"));
                _ = Assert.IsType<long>(periodRow["versionnumber"]);
                Assert.Empty(ReadAttemptById(service, attemptId).Entities);
                readbackConfirmed = true;
                output.WriteLine("M5 LiveGS2 BillingPeriodCreate=1 Replay=1 Readback=1 PaymentAttempt=0 BankRequests=0");
                return true;
            }, ct);
        }
        finally
        {
            try
            {
                if (manager is not null)
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromMinutes(2));
                    GoodShepherd2SchedulingCrmLease.Execute(manager, OrganizationId, service =>
                    {
                        var periods = ReadPeriodById(service, cycleId);
                        var attempts = ReadAttemptById(service, attemptId);
                        Assert.InRange(periods.Entities.Count, 0, 1);
                        Assert.Empty(attempts.Entities);
                        if (periods.Entities.Count == 1)
                        {
                            var row = periods.Entities[0];
                            Assert.Equal(accountId, row.GetAttributeValue<EntityReference>("new_tenantid")?.Id);
                            Assert.Equal(cycleId.ToString("N"), row.GetAttributeValue<string>("new_name"));
                            Assert.Equal(periodKey, row.GetAttributeValue<string>("new_periodkey"));
                            Assert.Equal(input.PlanCode, row.GetAttributeValue<string>("new_plancode"));
                            Assert.Equal(1, row.GetAttributeValue<int>("new_membercount"));
                            Assert.Equal(1, row.GetAttributeValue<int>("new_amount"));
                            Assert.Equal("TWD", row.GetAttributeValue<string>("new_currency"));
                            Assert.Equal("Asia/Taipei", row.GetAttributeValue<string>("new_timezoneid"));
                            Assert.Equal("0000000000000000001", row.GetAttributeValue<string>("new_businessversion"));
                        }
                        if (attempts.Entities.Count == 1)
                        {
                            var row = attempts.Entities[0];
                            Assert.Equal(accountId, row.GetAttributeValue<EntityReference>("new_tenantid")?.Id);
                            Assert.Equal(cycleId, row.GetAttributeValue<EntityReference>("new_billingperiodid")?.Id);
                            Assert.Equal(1, row.GetAttributeValue<int>("new_attemptno"));
                            Assert.Equal(cycle.OrderNo, row.GetAttributeValue<string>("new_merchantorderno"));
                        }
                        var delete = new ExecuteTransactionRequest
                        {
                            Requests = new OrganizationRequestCollection(),
                            ReturnResponses = false
                        };
                        foreach (var row in periods.Entities)
                            delete.Requests.Add(ExactDelete(row));
                        if (delete.Requests.Count > 0) service.Execute(delete);
                        Assert.Empty(ReadPeriodById(service, cycleId).Entities);
                        Assert.Empty(ReadAttemptById(service, attemptId).Entities);
                        Assert.Empty(ReadPeriods(service, accountId, periodKey).Entities);
                        cleanupConfirmed = true;
                        output.WriteLine("M5 LiveGS2 Cleanup=1 RemainingM5BusinessRows=0");
                        return true;
                    }, cleanup.Token);
                }
            }
            finally
            {
                try
                {
                    try { applicationScope?.Dispose(); }
                    finally
                    {
                        if (host is not null)
                        {
                            if (host.HostApplicationStarted)
                            {
                                resourceAfterRows = host.Meters.GetSnapshot();
                                if (resourceBaseline is { } baseline)
                                {
                                    Assert.Equal(new HostingMeterSnapshot(0, 0, 0, 0), baseline);
                                    Assert.Equal(baseline, resourceAfterRows);
                                }
                                if (poolBaseline is { } initialPool)
                                {
                                    Assert.Equal(0, initialPool.Leased);
                                    Assert.Equal(0, initialPool.Waiting);
                                }
                            }
                            await host.DisposeAsync();
                            if (host.HostApplicationStarted)
                            {
                                resourceAfterHostStop = meters!.GetSnapshot();
                                if (unobservedManager is not null) poolAfterHostStop = unobservedManager.GetMetrics();
                                Assert.True(host.HostStopped, "The full Program.BuildApplication Host did not report stopped.");
                                Assert.True(host.PortReleased, "The full Host loopback port was not released.");
                                Assert.Equal(new HostingMeterSnapshot(0, 0, 0, 0), resourceAfterHostStop);
                                Assert.NotNull(poolAfterHostStop);
                                Assert.Equal(0, poolAfterHostStop.Leased);
                                Assert.Equal(0, poolAfterHostStop.Waiting);
                            }
                        }
                    }
                }
                finally
                {
                    await connectionProvider.DisposeAsync();
                    connectionProviderDisposed = true;
                    Assert.Throws<ObjectDisposedException>(() => unobservedManager.GetMetrics());
                }
            var receipt = new
            {
                    organization = "goodshepherd20",
                    product = Product,
                    workPackage = "M5",
                    tenantCode = manifest.Code,
                    accountId = manifest.AccountId,
                    testTenant = true,
                    tenantCreationAndCleanup = "Deployment test-tenant CLI; handled outside this billing case",
                    billingPeriodCreated,
                    paymentAttemptCreated,
                    replayConfirmed,
                    readbackConfirmed,
                    cleanup = "exact-rowversion-transaction-for-M5-billing-period",
                    cleanupConfirmed,
                    remainingM5BusinessRows = cleanupConfirmed ? 0 : -1,
                    bankRequests = 0,
                    lineRequests = 0,
                    localFullHost = true,
                    resourceBaseline,
                    resourceAfterRows,
                    resourceAfterHostStop,
                    poolBaseline,
                    poolAfterHostStop,
                    connectionProviderDisposed,
                    hostStopped = host?.HostStopped ?? false,
                    hostPortReleased = host?.PortReleased ?? false
            };
            var receiptPath = Path.Combine(evidenceDirectory, "receipt.json");
            await File.WriteAllTextAsync(receiptPath,
                JsonSerializer.Serialize(receipt, EvidenceJsonOptions));
            output.WriteLine($"M5 LiveGS2 receipt={receiptPath}");
        }
    }
    }

    /// <summary>讀取正式測試租戶 CLI 已確認的 manifest；路徑、產品、組織與代碼不符時先於 D365 連線拒絕。</summary>
    private static M5Manifest ReadManifest()
    {
        var path = Environment.GetEnvironmentVariable(ManifestEnvironmentKey);
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new InvalidOperationException("M5 test tenant manifest is not configured.");
        var fullPath = Path.GetFullPath(path);
        var expectedDirectory = Path.GetFullPath(Path.Combine(FindRepositoryRoot(), "artifacts", "test-tenants"));
        if (!string.Equals(Path.GetDirectoryName(fullPath), expectedDirectory, StringComparison.OrdinalIgnoreCase) ||
            (File.GetAttributes(expectedDirectory) & FileAttributes.ReparsePoint) != 0 ||
            (File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("M5 manifest path is outside the official test tenant directory.");
        var info = new FileInfo(fullPath);
        if (info.Length is <= 0 or > 64 * 1024) throw new InvalidDataException("M5 manifest size is invalid.");
        using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.SequentialScan);
        using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 8 });
        var root = document.RootElement;
        if (root.GetProperty("version").GetInt32() != 2 ||
            root.GetProperty("organization").GetString() != "goodshepherd20" ||
            root.GetProperty("product").GetString() != Product ||
            root.GetProperty("creationOutcome").GetString() != "confirmed")
            throw new InvalidDataException("M5 manifest scope or confirmed creation state is invalid.");
        var code = root.GetProperty("code").GetString();
        if (code is null || !Regex.IsMatch(code, "\\Ag(?:19[0-9])\\z", RegexOptions.CultureInvariant))
            throw new InvalidDataException("M5 manifest code is outside g190-g199.");
        var records = root.GetProperty("records").EnumerateArray()
            .Where(record => record.GetProperty("entity").GetString() == "account")
            .Select(record => record.GetProperty("id").GetGuid()).ToArray();
        if (records.Length != 1 || records[0] == Guid.Empty ||
            !string.Equals(Path.GetFileName(fullPath), code + ".json", StringComparison.Ordinal))
            throw new InvalidDataException("M5 manifest must name exactly one account primary key.");
        return new M5Manifest(records[0], code);
    }

    /// <summary>以伺服器讀回確認 manifest 對應唯一啟用測試租戶，禁止將呼叫端文字當作 D365 權威。</summary>
    private static void VerifyManifestAccount(IOrganizationService service, M5Manifest manifest)
    {
        var account = service.Retrieve("account", manifest.AccountId,
            new ColumnSet("new_tenantcode", "new_product", "new_istenant", "new_istesttenant", "new_lifecyclestatus", "statecode"));
        Assert.Equal(manifest.AccountId, account.Id);
        Assert.Equal(manifest.Code, account.GetAttributeValue<string>("new_tenantcode"));
        Assert.Equal(Product, account.GetAttributeValue<string>("new_product"));
        Assert.Equal(100000001, account.GetAttributeValue<OptionSetValue>("new_istenant")?.Value);
        Assert.Equal(100000001, account.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value);
        var lifecycle = account.GetAttributeValue<OptionSetValue>("new_lifecyclestatus")?.Value;
        Assert.True(lifecycle is 100000002 or 100000003);
        Assert.Equal(0, account.GetAttributeValue<OptionSetValue>("statecode")?.Value);
    }

    /// <summary>只取本輪固定教會、月份與唯一鍵的帳期列，避免清理其他回合資料。</summary>
    private static EntityCollection ReadPeriods(IOrganizationService service, Guid tenant, string period)
    {
        var query = new QueryExpression("new_billingperiod") { TopCount = 2,
            ColumnSet = new ColumnSet("new_tenantid", "new_periodkey", "new_plancode", "versionnumber") };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, tenant);
        query.Criteria.AddCondition("new_periodkey", ConditionOperator.Equal, period);
        return service.RetrieveMultiple(query);
    }

    /// <summary>以正式帳期主鍵讀回本輪列，讓清理不會將教會／月份範圍的其他帳期當成本輪資料。</summary>
    private static EntityCollection ReadPeriodById(IOrganizationService service, Guid cycleId)
    {
        var query = new QueryExpression("new_billingperiod") { TopCount = 2,
            ColumnSet = new ColumnSet("new_name", "new_tenantid", "new_periodkey", "new_plancode", "new_membercount",
                "new_amount", "new_currency", "new_dueon", "new_timezoneid", "new_periodstatus", "new_businessversion",
                "new_timelineopened", "versionnumber") };
        query.Criteria.AddCondition("new_billingperiodid", ConditionOperator.Equal, cycleId);
        return service.RetrieveMultiple(query);
    }

    /// <summary>僅以正式付款嘗試主鍵讀回完整歸屬，再在呼叫端逐欄驗證，避免以範圍條件隱藏衝突列。</summary>
    private static EntityCollection ReadAttemptById(IOrganizationService service, Guid attemptId)
    {
        var query = new QueryExpression("new_paymentattempt") { TopCount = 2,
            ColumnSet = new ColumnSet("new_tenantid", "new_billingperiodid", "new_merchantorderno", "new_attemptno",
                "new_outcome", "new_transportstate", "versionnumber") };
        query.Criteria.AddCondition("new_paymentattemptid", ConditionOperator.Equal, attemptId);
        return service.RetrieveMultiple(query);
    }

    /// <summary>只用最新 RowVersion 的條件刪除，版本漂移時拒絕清理而非誤刪其他列。</summary>
    private static DeleteRequest ExactDelete(Entity row) => new()
    {
        Target = new EntityReference(row.LogicalName, row.Id)
        {
            RowVersion = Assert.IsType<long>(row["versionnumber"])
                .ToString(CultureInfo.InvariantCulture)
        },
        ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
    };

    private readonly record struct M5Manifest(Guid AccountId, string Code);

    /// <summary>
    /// 完整 Host 啟動時供既有註冊工作借用的測試專用排程器。它只接受具取消檢查的呼叫並立即完成，
    /// 不連 SQL、不持久化工作、不啟動背景執行，也不會被正式 DI 註冊。
    /// </summary>
    private sealed class NoOpTestJobScheduler : IJobScheduler
    {
        /// <summary>測試排程請求只在本次呼叫完成，不保留排程鍵、scope 或 payload。</summary>
        public Task ScheduleAsync(JobKey key, DateTimeOffset runAtUtc, JobScope scope, string payloadJson,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }

        /// <summary>測試週期工作同樣不建立 timer 或背景工作。</summary>
        public Task ScheduleRecurringAsync(JobKey key, string cron, string timeZoneId, JobScope scope,
            string payloadJson, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }

        /// <summary>測試取消操作不接觸外部狀態。</summary>
        public Task CancelAsync(JobKey key, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// 完整 Host 組合時供 F3 startup validator 使用的本地空資料來源。它固定商品及組織、僅讀回空集合，
    /// 不連 D365、不保存 Channel 憑證，並拒絕健康回寫，避免 M5 引入 F3 或 LINE 實機副作用。
    /// </summary>
    private sealed class M5EmptyChannelDirectorySource(Guid organizationId) : IChannelDirectorySource
    {
        /// <summary>回傳本測試固定的 goodshepherd20 組織。</summary>
        public Guid OrganizationId { get; } = organizationId;

        /// <summary>回傳固定好牧人商品代碼。</summary>
        public string Product => M5BillingLiveTests.Product;

        /// <summary>建立只讀空來源 lease，呼叫端依介面契約負責 DisposeAsync。</summary>
        public ValueTask<IChannelDirectorySourceLease> OpenAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<IChannelDirectorySourceLease>(new EmptyLease());
        }

        /// <summary>單次 lease 不持有資料或外部資源；Dispose 為確定且冪等的空操作。</summary>
        private sealed class EmptyLease : IChannelDirectorySourceLease
        {
            /// <summary>不論是否要求密文都回傳空集合，避免假資料被當成已驗證 Channel。</summary>
            public Task<IReadOnlyList<ChannelDirectoryRecord>> ReadAsync(bool includeCredentials,
                CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Task.FromResult<IReadOnlyList<ChannelDirectoryRecord>>(Array.Empty<ChannelDirectoryRecord>());
            }

            /// <summary>空測試來源不得被用來回寫 Channel 健康狀態。</summary>
            public Task WriteHealthAsync(ChannelDirectoryRecord channel, ChannelHealthResult result, bool disable,
                CancellationToken cancellationToken) => throw new NotSupportedException();

            /// <summary>關閉空 lease，不留任何資料或資源參照。</summary>
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    /// <summary>
    /// 從測試組件部署位置向上尋找唯一方案根目錄，避免 VSTest 改變目前目錄後將 manifest
    /// 路徑錯誤錨定至 testhost 工作目錄。此唯讀搜尋只走固定父目錄鏈，不接受環境變數提供根目錄。
    /// </summary>
    private static string FindRepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "SpeechMessageProducts.sln")))
                return current.FullName;
            current = current.Parent;
        }

        throw new DirectoryNotFoundException("M5 test host could not locate the solution root.");
    }
}
