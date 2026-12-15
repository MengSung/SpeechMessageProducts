/*
檔案整體說明
目的與定位：本檔提供 M5 第一輪彩排在 goodshepherd20 的正式資料端案例，
只驗線 A 自有帳期與付款嘗試資料列，不取代 F4、F5、F8、F9 或手機驗收。
主要流程：先讀取測試程序明確注入的 F12 manifest，核對組織、g190–g199 代碼範圍、
測試旗標及 Account 主鍵，再以正式 D365BillingAuthority 建立一個遠期測試帳期，
重播同一業務鍵、讀回原列與付款嘗試，最後只按本輪帳期主鍵／方案標記及付款嘗試主鍵／商戶單號
核對 RowVersion，並在同一 ExecuteTransactionRequest 精確清理兩列，避免範圍查詢刪除其他資料。
信任邊界與隔離：manifest 路徑必須位於 ProgramData 的 M5 證據目錄，呼叫端不能用本文
選擇組織或教會；所有資料都固定在 goodshepherd20 與 manifest 指定教會，不能讀取或改動其他教會。
測試程序不讀 User Secrets 以外的測試值，不呼叫銀行、LINE 或正式環境；付款結果只建立未傳輸的合成測試嘗試。
資源生命週期：安全入口擁有 D365 協作鎖，SDK lease、組態、服務容器、取消期限及檔案讀取均由本案例
以 using／finally 擁有並釋放。任何回應遺失、版本不符或清理歧義都使案例失敗並保留證據，避免不確定列被刪除。
驗證方式：LiveGS2 執行時必須看到 Create=1、Replay=1、Readback=1、Cleanup=1、Remaining=0，
否則不得把 M5 或 90 判定為通過。缺少 F12 manifest 時在任何 D365 I/O 前拒絕。
*/
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd.Core.Billing;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Billing;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Billing;

/// <summary>以 F12 核准的彩排教會驗證 M5 帳期資料端的建立、重播、讀回及精確清理。</summary>
[Trait("Category", "LiveGS2")]
[Trait("WP", "M5")]
public sealed class M5BillingLiveTests(ITestOutputHelper output)
{
    private static readonly Guid OrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");
    private const string Product = "GoodShepherd2";
    private const string ManifestEnvironmentKey = "GS2_M5_F12_MANIFEST";
    private const string EvidenceRoot = "C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\M5";

    /// <summary>
    /// 只在 F12 已交付且標記為測試教會時執行 M5 自有資料端閉環。
    /// 遠期月份與本輪 plan code 作為額外所有權核對；資料列仍以穩定帳期主鍵識別，
    /// 若既有或競爭資料不符合本輪全部欄位，測試必須停止且不可刪除該列。
    /// </summary>
    [Fact]
    public async Task M5_BillingCycleAndAttempt_CreateReplayReadbackAndExactCleanup()
    {
        using var resource = G1ApplicationLiveLock.OpenD365("M5");
        var manifest = ReadManifest();
        var configuration = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var configurationOwner = (IDisposable)configuration;
        await using var provider = new ServiceCollection()
            .AddToolUtility(configuration, Product)
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var manager = provider.GetRequiredService<IDataverseConnectionManager>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var ct = timeout.Token;
        var scope = new BillingTenantScope(manifest.AccountId, "Sinopac", "JesusTest");
        var input = new BillingCycleInput(new BillingMonth(2098, 12),
            Guid.NewGuid().ToString("N"), 1,
            new SpeechMessage.Localization.Money(1m, "TWD"), "Asia/Taipei");
        var cycleId = BillingCycleService.StableId(scope, input.Period);
        var cycle = new BillingCycleSnapshot(cycleId, scope, input, cycleId.ToString("N"));
        var attemptId = DeterministicGuid.Create("goodshepherd.m5.attempt", scope.TenantId, cycleId, 1);
        var deployment = new SchedulingOptions(Product, OrganizationId,
            "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true");
        var authority = new D365BillingAuthority(manager, deployment, scope.ProviderCode, scope.MerchantId);
        var cycles = new BillingCycleService(authority);

        GoodShepherd2SchedulingCrmLease.Execute(manager, OrganizationId, service =>
        {
            VerifyManifestAccount(service, manifest);
            D365BillingAuthority.RequirePublishedBillingCycleShape(service);
            D365BillingAuthority.RequirePublishedPaymentAttemptShape(service);
            Assert.Empty(ReadPeriods(service, manifest.AccountId, input.Period.ToString()).Entities);
            Assert.Empty(ReadPeriodById(service, cycleId).Entities);
            Assert.Empty(ReadAttemptById(service, attemptId).Entities);
            return true;
        }, ct);

        try
        {
            var created = await cycles.CreateAsync(scope, input, ct);
            Assert.Equal(cycle, created);
            Assert.Equal(created, await cycles.CreateAsync(scope, input with { BillableContacts = 2 }, ct));
            await authority.ExecuteAsync(scope, transaction =>
            {
                var current = ((IBillingScheduledOrder)transaction).FindScheduledOrder(cycle);
                transaction.StageAttempt(new BillingAttemptIntent(attemptId, scope, cycleId,
                    cycle.OrderNo, 1, "REGULAR", DateTimeOffset.UtcNow));
                return true;
            }, ct);

            GoodShepherd2SchedulingCrmLease.Execute(manager, OrganizationId, service =>
            {
                VerifyManifestAccount(service, manifest);
                var periodRows = ReadPeriodById(service, cycleId).Entities;
                var periodRow = Assert.Single(periodRows);
                Assert.Equal(manifest.AccountId, periodRow.GetAttributeValue<EntityReference>("new_tenantid")?.Id);
                Assert.Equal(cycleId.ToString("N"), periodRow.GetAttributeValue<string>("new_name"));
                Assert.Equal(input.Period.ToString(), periodRow.GetAttributeValue<string>("new_periodkey"));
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
                var attemptRows = ReadAttemptById(service, attemptId).Entities;
                var attemptRow = Assert.Single(attemptRows);
                Assert.Equal(manifest.AccountId, attemptRow.GetAttributeValue<EntityReference>("new_tenantid")?.Id);
                Assert.Equal(cycleId, attemptRow.GetAttributeValue<EntityReference>("new_billingperiodid")?.Id);
                Assert.Equal(1, attemptRow.GetAttributeValue<int>("new_attemptno"));
                Assert.Equal(cycle.OrderNo, attemptRow.GetAttributeValue<string>("new_merchantorderno"));
                Assert.Equal(100000002, attemptRow.GetAttributeValue<OptionSetValue>("new_outcome")?.Value);
                Assert.Equal(100000000, attemptRow.GetAttributeValue<OptionSetValue>("new_transportstate")?.Value);
                _ = Assert.IsType<long>(attemptRow["versionnumber"]);
                output.WriteLine("M5 LiveGS2 Create=1 Replay=1 Readback=1 BankRequests=0");
                return true;
            }, ct);
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            GoodShepherd2SchedulingCrmLease.Execute(manager, OrganizationId, service =>
            {
                var periods = ReadPeriodById(service, cycleId);
                var attempts = ReadAttemptById(service, attemptId);
                Assert.InRange(periods.Entities.Count, 0, 1);
                Assert.InRange(attempts.Entities.Count, 0, 1);
                if (periods.Entities.Count == 1)
                {
                    var row = periods.Entities[0];
                    Assert.Equal(manifest.AccountId, row.GetAttributeValue<EntityReference>("new_tenantid")?.Id);
                    Assert.Equal(cycleId.ToString("N"), row.GetAttributeValue<string>("new_name"));
                    Assert.Equal(input.Period.ToString(), row.GetAttributeValue<string>("new_periodkey"));
                    Assert.Equal(input.PlanCode, row.GetAttributeValue<string>("new_plancode"));
                }
                if (attempts.Entities.Count == 1)
                {
                    var row = attempts.Entities[0];
                    Assert.Equal(manifest.AccountId, row.GetAttributeValue<EntityReference>("new_tenantid")?.Id);
                    Assert.Equal(cycleId, row.GetAttributeValue<EntityReference>("new_billingperiodid")?.Id);
                    Assert.Equal(1, row.GetAttributeValue<int>("new_attemptno"));
                    Assert.Equal(cycle.OrderNo, row.GetAttributeValue<string>("new_merchantorderno"));
                }
                var cleanup = new ExecuteTransactionRequest
                {
                    Requests = new OrganizationRequestCollection(),
                    ReturnResponses = false
                };
                foreach (var row in attempts.Entities.Concat(periods.Entities))
                    cleanup.Requests.Add(ExactDelete(row));
                if (cleanup.Requests.Count > 0) service.Execute(cleanup);
                Assert.Empty(ReadPeriodById(service, cycleId).Entities);
                Assert.Empty(ReadAttemptById(service, attemptId).Entities);
                Assert.Empty(ReadPeriods(service, manifest.AccountId, input.Period.ToString()).Entities);
                output.WriteLine("M5 LiveGS2 Cleanup=1 Remaining=0");
                return true;
            }, cleanup.Token);
        }
    }

    /// <summary>讀取受控 F12 manifest，任何路徑、組織、代碼或測試旗標不符都在 D365 I/O 前拒絕。</summary>
    private static M5Manifest ReadManifest()
    {
        var path = Environment.GetEnvironmentVariable(ManifestEnvironmentKey);
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
            !path.StartsWith(EvidenceRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("M5 F12 manifest is not configured under the permitted evidence root.");
        using var stream = File.OpenRead(path);
        using var document = JsonDocument.Parse(stream);
        var root = document.RootElement;
        if (!string.Equals(root.GetProperty("organization").GetString(), "goodshepherd20", StringComparison.Ordinal) ||
            !string.Equals(root.GetProperty("product").GetString(), Product, StringComparison.Ordinal) ||
            root.GetProperty("testTenant").GetBoolean() is false)
            throw new InvalidDataException("M5 F12 manifest organization or test flag is invalid.");
        var code = root.GetProperty("code").GetString();
        if (code is null || !code.StartsWith('g') || !int.TryParse(code[1..], out var number) || number is < 190 or > 199)
            throw new InvalidDataException("M5 F12 manifest code must be within g190-g199.");
        var accountId = root.GetProperty("accountId").GetGuid();
        if (accountId == Guid.Empty) throw new InvalidDataException("M5 F12 manifest accountId is empty.");
        return new M5Manifest(accountId, code);
    }

    /// <summary>以伺服器讀回的固定欄位確認 manifest 沒有把呼叫端輸入當成權威。</summary>
    private static void VerifyManifestAccount(IOrganizationService service, M5Manifest manifest)
    {
        var account = service.Retrieve("account", manifest.AccountId,
            new ColumnSet("new_tenantcode", "new_product", "new_istesttenant", "statecode"));
        Assert.Equal(manifest.AccountId, account.Id);
        Assert.Equal(manifest.Code, account.GetAttributeValue<string>("new_tenantcode"));
        Assert.Equal(Product, account.GetAttributeValue<string>("new_product"));
        Assert.Equal(100000001, account.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value);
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
}
