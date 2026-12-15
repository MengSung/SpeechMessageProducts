/*
檔案整體說明
目的與定位：本檔提供 M5 第一輪彩排在 goodshepherd20 的正式資料端案例，
只驗線 A 自有帳期與付款嘗試資料列，不取代 F4、F5、F8、F9 或手機驗收。
主要流程：先讀取測試程序明確注入的 F12 manifest，核對組織、g190–g199 代碼範圍、
測試旗標及 Account 主鍵，再以正式 D365BillingAuthority 建立一個遠期測試帳期，
重播同一業務鍵、讀回原列與付款嘗試，最後用主鍵、教會、業務鍵及 RowVersion 精確清理。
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
    /// 遠期月份與伺服器產生的 plan code 讓重跑不會碰到既有帳期。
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
            Assert.Empty(ReadAttempts(service, cycleId, cycle.OrderNo, attemptId).Entities);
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
                Assert.Single(ReadPeriods(service, manifest.AccountId, input.Period.ToString()).Entities);
                Assert.Single(ReadAttempts(service, cycleId, cycle.OrderNo, attemptId).Entities);
                output.WriteLine("M5 LiveGS2 Create=1 Replay=1 Readback=1 BankRequests=0");
                return true;
            }, ct);
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            GoodShepherd2SchedulingCrmLease.Execute(manager, OrganizationId, service =>
            {
                var periods = ReadPeriods(service, manifest.AccountId, input.Period.ToString());
                var attempts = ReadAttempts(service, cycleId, cycle.OrderNo, attemptId);
                foreach (var row in attempts.Entities.Concat(periods.Entities))
                    service.Execute(ExactDelete(row));
                Assert.Empty(ReadPeriods(service, manifest.AccountId, input.Period.ToString()).Entities);
                Assert.Empty(ReadAttempts(service, cycleId, cycle.OrderNo, attemptId).Entities);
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

    /// <summary>以帳期主鍵、商戶單號與嘗試主鍵交集限制付款嘗試讀回及清理。</summary>
    private static EntityCollection ReadAttempts(IOrganizationService service, Guid cycleId, string orderNo, Guid attemptId)
    {
        var query = new QueryExpression("new_paymentattempt") { TopCount = 2,
            ColumnSet = new ColumnSet("new_billingperiodid", "new_merchantorderno", "versionnumber") };
        query.Criteria = new FilterExpression(LogicalOperator.And);
        query.Criteria.AddCondition("new_paymentattemptid", ConditionOperator.Equal, attemptId);
        query.Criteria.AddCondition("new_billingperiodid", ConditionOperator.Equal, cycleId);
        query.Criteria.AddCondition("new_merchantorderno", ConditionOperator.Equal, orderNo);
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
