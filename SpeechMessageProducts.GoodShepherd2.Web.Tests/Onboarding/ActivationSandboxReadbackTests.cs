/*
檔案整體說明
D365 協作鎖由安全入口建立及回收，本案例僅唯讀借用線 A 當包的把手。
目的與定位：G1-3 新沙箱交易完成後，以線 A 專用鎖及當輪 F12 清冊驗收 goodshepherd20 付款意圖。
主要功能與流程：依情境限定當輪教會、意圖、金額及 UTC 下界，核對教會鍵與商戶單鍵讀回同一版本，
再按主鍵比對建立、最後查單時間與已保存的供應商診斷。這段只負責 D365 端，銀行驗簽及畫面另須同輪回執。
使用邊界與維護：不建單、不查銀行、不改狀態、不刪除付款證據。原清冊擁有者依流程精確清理。
失敗處理與驗證：缺清冊、錯組織、過期、意圖或版次不符皆拒絕，失敗訊息不展開訂單或供應商原文。
每案持鎖至租約、容器、診斷與組態依序釋放。離線案例注入舊列、缺欄及異教會驗證讀回條件。
*/
using System.Globalization;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd.Core.Activation;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.DependencyInjection;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>用合成列隔離驗證清冊和診斷，僅比對結果，沒有外部資源。</summary>
public sealed class ActivationSandboxReceiptTests
{
    /// <summary>同一教會同一輪的明確拒絕必須留存代碼與原文，且讀回期間不可換版本。</summary>
    [Theory]
    [InlineData("valid")]
    [InlineData("old")]
    [InlineData("foreign")]
    [InlineData("version")]
    [InlineData("missingCode")]
    [InlineData("missingMessage")]
    [InlineData("missingQuery")]
    [InlineData("future")]
    [InlineData("unknown")]
    public void ReceiptRejectsUnrelatedOrIncompleteRows(string fault)
    {
        var start = DateTime.UnixEpoch.AddDays(1);
        var id = Guid.NewGuid();
        var tenant = Guid.NewGuid();
        var intent = new ActivationIntent(id, tenant, id.ToString("N"), 499m, "TWD",
            fault == "unknown" ? ActivationPaymentStatus.Unknown : ActivationPaymentStatus.Failed,
            "3", ActivationPaymentMethod.DirectPayment);
        var row = new Entity("new_paymentintent", id)
        {
            ["new_tenantid"] = new EntityReference("account", fault == "foreign" ? Guid.NewGuid() : tenant),
            ["versionnumber"] = fault == "version" ? 4L : 3L,
            ["createdon"] = fault == "old" ? start.AddSeconds(-1) : start,
            ["new_lastqueriedon"] = fault == "future" ? start.AddMinutes(3) : start.AddSeconds(2),
            ["new_providerstatus"] = "synthetic",
            ["new_providercode"] = "synthetic-code",
            ["new_providermessage"] = "合成拒絕"
        };
        if (fault == "missingCode") row.Attributes.Remove("new_providercode");
        if (fault == "missingMessage") row.Attributes.Remove("new_providermessage");
        if (fault == "missingQuery") row.Attributes.Remove("new_lastqueriedon");
        Assert.Equal(fault == "valid", ActivationSandboxReadbackTests.Matches(row, intent, ActivationPaymentStatus.Failed,
            start, start.AddMinutes(1), "synthetic", "synthetic-code"));
    }
}

/// <summary>各情境以獨立工作包篩選，成功案例需待正式幣別證據到位才執行，拒絕與取消可先獨立讀回。</summary>
[Trait("Category", "LiveGS2")]
[Trait("Kind", "D365Readback")]
public sealed class ActivationSandboxReadbackTests
{
    /// <summary>只驗已由付款服務判定成功的原單；缺幣別停在未知時本案不能通過。</summary>
    [Fact, Trait("WP", "G1-3-Success")]
    public Task Activation_SandboxSuccess() => VerifyAsync("SUCCESS", ActivationPaymentStatus.Succeeded);

    /// <summary>核對同一新單的失敗終態、指定已知拒絕碼、原文與查詢時間。</summary>
    [Fact, Trait("WP", "G1-3-Failure")]
    public Task Activation_SandboxFailure() => VerifyAsync("FAILURE", ActivationPaymentStatus.Failed);

    /// <summary>僅接受原單權威查詢的取消碼，離開頁面及逾時都不能完成本案。</summary>
    [Fact, Trait("WP", "G1-3-Cancel")]
    public Task Activation_SandboxCancel() => VerifyAsync("CANCEL", ActivationPaymentStatus.Cancelled);

    /// <summary>清冊須在最近一日開始，先驗固定測試組織與教會，再使用正式資料端執行兩條獨立的替代鍵查詢。</summary>
    private static async Task VerifyAsync(string scenario, ActivationPaymentStatus expected)
    {
        string? Read(string field) => Environment.GetEnvironmentVariable($"GS2_G1_3_SANDBOX_{scenario}_{field}");
        var code = Read("CODE");
        var status = expected switch
        {
            ActivationPaymentStatus.Cancelled => "1C351",
            ActivationPaymentStatus.Succeeded => "1C400",
            _ => Read("STATUS")
        };
        string? decline = expected == ActivationPaymentStatus.Failed ? Read("DECLINE") : null;
        if (code is not ['g', '1', >= '0' and <= '9', >= '0' and <= '9'] || code == "g100" ||
            !Guid.TryParseExact(Read("ACCOUNT"), "D", out var tenant) || tenant == Guid.Empty ||
            !Guid.TryParseExact(Read("INTENT"), "D", out var id) || id == Guid.Empty ||
            !int.TryParse(Read("AMOUNT"), NumberStyles.None, CultureInfo.InvariantCulture, out var amount) ||
            !ActivationService.IsValidAmount(amount) || string.IsNullOrWhiteSpace(status) ||
            (expected == ActivationPaymentStatus.Failed && (string.IsNullOrWhiteSpace(decline) || status is "1C351" or "1C400")) ||
            !DateTime.TryParseExact(Read("STARTED_UTC"), "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var start) ||
            start < DateTime.UtcNow.AddDays(-1) || start > DateTime.UtcNow)
            throw new InvalidOperationException("缺少本輪沙箱測試清冊或預期結果。");

        string common = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        using var resourceLock = G1ApplicationLiveLock.OpenD365(scenario switch
        {
            "SUCCESS" => "G1-3-Success",
            "FAILURE" => "G1-3-Failure",
            "CANCEL" => "G1-3-Cancel",
            _ => throw new InvalidDataException("Unknown sandbox receipt scope.")
        });
        var configuration = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var configurationOwner = (IDisposable)configuration;
        string proof = Path.Combine(common, "evidence", "gs2", "G1-3", Guid.NewGuid().ToString("N"), "Logs");
        await using var diagnostics = new ExceptionDiagnostics(proof,
            outputOptions: new ExceptionOutputOptions(writeExceptionLog: true, sendLine: false));
        await using var services = new ServiceCollection().AddToolUtility(configuration, "GoodShepherd2").BuildServiceProvider();
        var manager = services.GetRequiredService<IDataverseConnectionManager>();
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        using (var lease = manager.Acquire(deadline.Token))
        {
            var sdk = lease.Service;
            var current = (RetrieveCurrentOrganizationResponse)sdk.Execute(new RetrieveCurrentOrganizationRequest());
            if (current.Detail?.UniqueName != "goodshepherd20" ||
                current.Detail.OrganizationId != D365TenantApplicationAccountLookup.TestOrganizationId)
                throw new InvalidOperationException("沙箱讀回組織不符。");
            deadline.Token.ThrowIfCancellationRequested();
            var account = sdk.Retrieve("account", tenant, new ColumnSet("new_tenantcode"));
            Assert.True(account.Id == tenant && account.GetAttributeValue<string>("new_tenantcode") == code);
        }
        var store = new D365ActivationIntentStore(manager, diagnostics);
        var intent = await store.FindByTenantAsync(tenant, deadline.Token);
        Assert.NotNull(intent);
        Assert.True(intent.Id == id && intent.TenantId == tenant && intent.Amount == amount &&
            intent.Method == ActivationPaymentMethod.DirectPayment && intent.OrderNumber == id.ToString("N"));
        var byOrder = await store.FindByOrderAsync(intent.OrderNumber, deadline.Token);
        Assert.True(intent == byOrder);
        using var reader = manager.Acquire(deadline.Token);
        var row = reader.Service.Retrieve("new_paymentintent", id, new ColumnSet("new_tenantid", "versionnumber",
            "createdon", "new_lastqueriedon", "new_providerstatus", "new_providercode", "new_providermessage"));
        deadline.Token.ThrowIfCancellationRequested();
        Assert.True(Matches(row, intent, expected, start, DateTime.UtcNow, status, decline));
    }

    /// <summary>用相同資料列版本把直接讀回的銀行診斷與原意圖綁定，避免將其他輪或更新中的資料拼在一起。</summary>
    internal static bool Matches(Entity row, ActivationIntent intent, ActivationPaymentStatus expected, DateTime start,
        DateTime end, string status, string? decline)
    {
        var created = row.GetAttributeValue<DateTime>("createdon");
        var queried = row.GetAttributeValue<DateTime>("new_lastqueriedon");
        return row.LogicalName == "new_paymentintent" && row.Id == intent.Id && intent.Status == expected &&
            row.GetAttributeValue<EntityReference>("new_tenantid") is { LogicalName: "account" } owner &&
            owner.Id == intent.TenantId && row.TryGetAttributeValue<long>("versionnumber", out var version) &&
            version.ToString(CultureInfo.InvariantCulture) == intent.Version &&
            created >= start && created <= queried && queried <= end &&
            row.GetAttributeValue<string>("new_providerstatus") == status &&
            (expected != ActivationPaymentStatus.Failed ||
                (!string.IsNullOrWhiteSpace(decline) && row.GetAttributeValue<string>("new_providercode") == decline &&
                 !string.IsNullOrWhiteSpace(row.GetAttributeValue<string>("new_providermessage"))));
    }
}
