/*
 * 檔案整體說明
可用具名工作包篩選一般 F12 案例或使用者核定的 g201 專用案例，避免同包其他外部流程。D365 協作鎖由安全入口建立及回收，本案例僅借用本輪鎖把手。
 * 目的與定位：以正式 D365ActivationIntentStore 驗收已發布付款意圖資料列、條件式更新、舊版拒絕與精確清理，只限 goodshepherd20。
 * 主要流程：一般案例驗線 A 的 F12 教會代碼與 account ID；g201 案例只查詢該唯一代碼及 GoodShepherd2 測試教會旗標，不接受呼叫端提供帳戶主鍵。兩者都先確認原付款意圖為零。
 * 兩種啟用方式同時爭用同一用途鍵，只保存一張原單。依勝出的付款方式首次保留未知。試用另驗 CR-A-008 的原子綁卡保留。
 * CR-A-008 專項固定兩筆競爭操作都使用試用，並以合成階段前置證據驗證四個階段和正式列版本。
 * 本輪臨時商戶識別只用於合成試用意圖，與真實 profile 隔離，僅活到本案清理，不可用於銀行維護。
 * 兩種案例都寫一次合成查詢嘗試並驗 UTC；完全不連銀行，階段確認只代表模擬前置而不代表銀行成功或扣款。
 * 使用邊界與維護：不連銀行、不配名額、不變更帳戶或 F12 旗標。g201 是唯一固定替代代碼，解析結果必須恰有一筆啟用且標記測試的 GoodShepherd2 帳戶；測試只清理自身付款意圖。
 * 容器管理 SDK 池，並行工作結束後才以獨立期限借用租約、核對列及 RowVersion 清理。新建回覆失去時，
 * 只檢查通過零基線的專用教會、固定合成金額及未入帳狀態。任何歧義停止刪除並保留失敗供後續讀回。
 * 帳戶重複、既有意圖、欄位漂移或讀回不明都使案例在資料列寫入前拒絕；清理使用原主鍵及 RowVersion，清理歧義時保留資料並失敗。鎖、SDK 容器、診斷與期限由單次測試持有並確定釋放。
 * 驗證只回報固定階段與數量，診斷關閉 LINE，不輸出帳密、原單或教會內容。離線與 LiveGS2 回執分別記錄，不混作同一類證據。
 */
using System.Runtime.ExceptionServices;
using System.ServiceModel;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd.Core.Activation;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.DependencyInjection;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>驗證 F12 專用測試教會有一個可恢復的正式付款意圖，並讀回本次測試零殘留。</summary>
[Trait("Category", "LiveGS2")]
[Trait("WP", "G1-3")]
[Trait("WP", "G1-3-D365")]
public sealed class ActivationD365LiveTests(ITestOutputHelper output)
{
    private const string Product = "GoodShepherd2";
    private const string Table = "new_paymentintent";
    private const int Amount = 73191;

    /// <summary>實機只做付款意圖資料列驗證。供應商未知結果使用合成證據，無任何金流或啟用副作用。</summary>
    [Fact]
    public Task PaymentIntent_D365_OriginalOrderReadbackCleanup() =>
        VerifyOriginalIntentAsync(output, verifyTrialStages: false, useG201Fixture: false);

    /// <summary>使用獨立 F12 清冊驗 CR-A-008。兩個接受方均選試用，確認四個階段、原單、舊版本拒絕及零殘留。</summary>
    [Fact]
    public Task PaymentIntent_D365_TrialSubmissionStageReadbackCleanup() =>
        VerifyOriginalIntentAsync(output, verifyTrialStages: true, useG201Fixture: false);

    /// <summary>由具名 g201 測試呼叫，固定教會代碼且不讀取呼叫端提供的帳戶主鍵。</summary>
    internal static Task VerifyG201IntentAsync(ITestOutputHelper output) =>
        VerifyOriginalIntentAsync(output, verifyTrialStages: false, useG201Fixture: true);

    /// <summary>固定探測方式後執行原條件更新與精確清理。所有銀行結果以合成階段前置證據替代。</summary>
    private static async Task VerifyOriginalIntentAsync(ITestOutputHelper output, bool verifyTrialStages, bool useG201Fixture)
    {
        string common = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        using var resourceLock = G1ApplicationLiveLock.OpenD365("G1-3",
            useG201Fixture ? "G1-3-G201" : "G1-3-D365");
        var configuration = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var configurationOwner = (IDisposable)configuration;
        string proof = Path.Combine(common, "evidence", "gs2", "G1-3", Guid.NewGuid().ToString("N"), "Logs");
        await using var diagnostics = new ExceptionDiagnostics(proof,
            outputOptions: new ExceptionOutputOptions(writeExceptionLog: true, sendLine: false));
        await using var services = new ServiceCollection().AddToolUtility(configuration, Product).BuildServiceProvider();
        var manager = services.GetRequiredService<IDataverseConnectionManager>();
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        string code = useG201Fixture ? "g201" : Environment.GetEnvironmentVariable("GS2_G1_3_F12_CODE") ?? string.Empty;
        string? fixtureId = useG201Fixture ? null : Environment.GetEnvironmentVariable("GS2_G1_3_F12_ACCOUNT");
        Guid tenant = Guid.Empty;
        if (!useG201Fixture && (code is not { Length: 4 } || code[0] != 'g' || code[1] != '1' ||
            !char.IsAsciiDigit(code[2]) || !char.IsAsciiDigit(code[3]) || code == "g100" ||
            !Guid.TryParseExact(fixtureId, "D", out tenant) || tenant == Guid.Empty))
            throw new InvalidOperationException("A coordinated F12 test account is required.");

        ActivationIntent? original = null;
        ExceptionDispatchInfo? failure = null;
        string stage = "baseline";
        bool isolatedBaseline = false;
        try
        {
            using (var lease = manager.Acquire(deadline.Token))
            {
                if (useG201Fixture) tenant = ResolveG201Fixture(lease.Service, deadline.Token);
                VerifyFixture(lease.Service, tenant, code, deadline.Token);
                Assert.Empty(ReadRows(lease.Service, tenant).Entities);
                isolatedBaseline = true;
            }
            stage = "concurrent-create";
            // 不載入實際付款設定。原商戶 GUID 每輪不同，僅存於精確清理的測試列，不建立銀行客戶端。
            var trialConfig = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Channels:OrganizationId"] = D365TenantApplicationAccountLookup.TestOrganizationId.ToString("D"),
                ["GoodShepherd2:TrialMaintenance:PaymentProfileId"] = Guid.NewGuid().ToString("D"),
                ["Payment:Profiles:JesusTest:Provider"] = "Sinopac",
                ["Payment:Profiles:JesusTest:Environment"] = "Sandbox",
                ["Payment:Profiles:JesusTest:Credentials:ShopNo"] = "synthetic",
                ["Payment:Profiles:JesusTest:Endpoints:ApiBaseUrl"] = "https://sandbox.sinopac.com/"
            }).Build();
            using var trialOwner = (IDisposable)trialConfig;
            var store = new D365ActivationIntentStore(manager, diagnostics, configuration: trialConfig);
            var trial = Task.Run(() => store.GetOrCreateAsync(tenant, Amount, "TWD",
                ActivationPaymentMethod.TrialCardBinding, deadline.Token), deadline.Token);
            var concurrentMethod = verifyTrialStages ? ActivationPaymentMethod.TrialCardBinding : ActivationPaymentMethod.DirectPayment;
            var concurrent = Task.Run(() => store.GetOrCreateAsync(tenant, Amount, "TWD",
                concurrentMethod, deadline.Token), deadline.Token);
            var results = await Task.WhenAll(trial, concurrent);
            original = results[0];
            Assert.Equal(original, results[1]);
            stage = "read-by-order";
            Assert.Equal(original, await store.FindByOrderAsync(original.OrderNumber, deadline.Token));
            stage = "reserve-original";
            bool isTrial = original.Method == ActivationPaymentMethod.TrialCardBinding;
            if (verifyTrialStages) Assert.True(isTrial);
            Assert.Equal(isTrial ? TrialSubmissionStage.NotSubmitted : null, original.TrialStage);
            var reserved = Assert.IsType<ActivationIntent>(await (isTrial
                ? store.TryAdvanceTrialStageAsync(original, TrialSubmissionStage.BindingReserved, deadline.Token)
                : store.TryRecordAsync(original, ActivationPaymentStatus.Unknown, null, deadline.Token)));
            Assert.NotEqual(original.Version, reserved.Version);
            Assert.Equal(isTrial ? TrialSubmissionStage.BindingReserved : null, reserved.TrialStage);
            Assert.Null(await (isTrial
                ? store.TryAdvanceTrialStageAsync(original, TrialSubmissionStage.BindingReserved, deadline.Token)
                : store.TryRecordAsync(original, ActivationPaymentStatus.Unknown, null, deadline.Token)));
            if (verifyTrialStages)
            {
                stage = "trial-stage-readback";
                // 此專項用合成驗證替代銀行回覆，只驗資料列及條件寫入，不查或建立銀行交易。
                reserved = await VerifyRemainingTrialStagesAsync(store, reserved, deadline.Token);
            }
            stage = "record-original-query";
            var checkedAfter = DateTime.UtcNow.AddSeconds(-1);
            var queryEvidence = new ActivationPaymentEvidence(false, null, null, null,
                ActivationPaymentStatus.Unknown, false) { IsOriginalOrderQuery = true };
            var checkedOrder = Assert.IsType<ActivationIntent>(await store.TryRecordAsync(reserved,
                ActivationPaymentStatus.Unknown, queryEvidence, deadline.Token));
            Assert.NotEqual(reserved.Version, checkedOrder.Version);
            Assert.Equal(reserved with { Version = checkedOrder.Version }, checkedOrder);
            stage = "verify-query-time";
            using var readLease = manager.Acquire(deadline.Token);
            var row = Assert.Single(ReadRows(readLease.Service, tenant).Entities);
            Assert.Equal(original.Id, row.Id);
            if (verifyTrialStages)
                Assert.Equal((int)TrialSubmissionStage.OrderReserved,
                    row.GetAttributeValue<OptionSetValue>("new_trialsubmissionstage")?.Value);
            var queried = row.GetAttributeValue<DateTime>("new_lastqueriedon");
            Assert.InRange(queried, checkedAfter, DateTime.UtcNow.AddSeconds(1));
        }
        catch (Exception exception)
        {
            _ = diagnostics.Report(exception, "G1-3.Live.Intent." + stage, notify: false);
            string fault = exception is FaultException<OrganizationServiceFault> { Detail: { } sdkFault }
                ? ", SDK 0x" + unchecked((uint)sdkFault.ErrorCode).ToString("X8", System.Globalization.CultureInfo.InvariantCulture)
                : string.Empty;
            failure = ExceptionDispatchInfo.Capture(new InvalidOperationException(
                "G1-3 payment intent acceptance failed at " + stage + " (" + exception.GetType().Name + fault + ")."));
        }
        try
        {
            if (isolatedBaseline)
            {
                Cleanup(manager, tenant, code, original?.Id);
                output.WriteLine("G1-3 isolated test payment intent cleanup verified.");
            }
        }
        catch (Exception exception)
        {
            _ = diagnostics.Report(exception, "G1-3.Live.Intent.Cleanup", notify: false);
            throw new InvalidOperationException("G1-3 payment intent cleanup requires follow-up (" + exception.GetType().Name + ").");
        }
        failure?.Throw();
        output.WriteLine("G1-3 goodshepherd20 verified: one original order, immutable activation mode, conditional update, original query time, zero residual payment intents.");
        if (verifyTrialStages)
            output.WriteLine("CR-A-008 verified: four durable trial stages, unchanged original order, stale version refused, synthetic bank evidence only.");
    }

    /// <summary>以合成成功綁卡前置推進後兩段，逐次從同一正式原單讀回新版本，不以資料儲存證據宣稱銀行結果。</summary>
    private static async Task<ActivationIntent> VerifyRemainingTrialStagesAsync(D365ActivationIntentStore store,
        ActivationIntent reserved, CancellationToken ct)
    {
        foreach (var next in new[] { TrialSubmissionStage.BindingConfirmed, TrialSubmissionStage.OrderReserved })
        {
            var updated = Assert.IsType<ActivationIntent>(await store.TryAdvanceTrialStageAsync(reserved, next, ct));
            Assert.NotEqual(reserved.Version, updated.Version);
            Assert.Equal(reserved with { Version = updated.Version, TrialStage = next }, updated);
            Assert.Null(await store.TryAdvanceTrialStageAsync(reserved, next, ct));
            Assert.Equal(updated, await store.FindByOrderAsync(reserved.OrderNumber, ct));
            reserved = updated;
        }
        return reserved;
    }

    /// <summary>驗證正式組織及具名測試帳戶用途，拒絕錯組織、錯代碼、非測試或停用帳戶。</summary>
    private static void VerifyFixture(IOrganizationService sdk, Guid tenant, string code, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var organization = Assert.IsType<RetrieveCurrentOrganizationResponse>(sdk.Execute(new RetrieveCurrentOrganizationRequest()));
        Assert.Equal("goodshepherd20", organization.Detail?.UniqueName);
        Assert.Equal(D365TenantApplicationAccountLookup.TestOrganizationId, organization.Detail?.OrganizationId);
        ct.ThrowIfCancellationRequested();
        var row = sdk.Retrieve("account", tenant, new ColumnSet("new_tenantcode", "new_product", "new_istenant", "new_istesttenant", "statecode"));
        Assert.Equal("account", row.LogicalName);
        Assert.Equal(tenant, row.Id);
        Assert.Equal(code, row.GetAttributeValue<string>("new_tenantcode"));
        Assert.Equal(Product, row.GetAttributeValue<string>("new_product"));
        Assert.Equal(100000001, row.GetAttributeValue<OptionSetValue>("new_istenant")?.Value);
        Assert.Equal(100000001, row.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value);
        Assert.Equal(0, row.GetAttributeValue<OptionSetValue>("statecode")?.Value);
    }

    /// <summary>由 SDK 在已核身的 goodshepherd20 中按唯一 g201 代碼解析帳戶，拒絕重複、缺漏或分頁結果。</summary>
    private static Guid ResolveG201Fixture(IOrganizationService sdk, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var organization = Assert.IsType<RetrieveCurrentOrganizationResponse>(
            sdk.Execute(new RetrieveCurrentOrganizationRequest()));
        if (organization.Detail is not { UniqueName: "goodshepherd20" } detail ||
            detail.OrganizationId != D365TenantApplicationAccountLookup.TestOrganizationId)
            throw new InvalidOperationException("The g201 fixture can only be resolved in the approved test organization.");
        ct.ThrowIfCancellationRequested();
        var query = new QueryExpression("account")
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_tenantcode", "new_product", "new_istenant", "new_istesttenant", "statecode")
        };
        query.Criteria.AddCondition("new_tenantcode", ConditionOperator.Equal, "g201");
        query.Criteria.AddCondition("new_product", ConditionOperator.Equal, Product);
        query.Criteria.AddCondition("new_istenant", ConditionOperator.Equal, 100000001);
        query.Criteria.AddCondition("new_istesttenant", ConditionOperator.Equal, 100000001);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        var rows = sdk.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is not { MoreRecords: false } || rows.Entities.Count != 1 ||
            rows.Entities[0] is not { LogicalName: "account", Id: var id } || id == Guid.Empty ||
            rows.Entities[0].GetAttributeValue<string>("new_tenantcode") != "g201")
            throw new InvalidOperationException("The approved g201 test account is not unique and active.");
        return id;
    }

    /// <summary>只讀專用教會的啟用用途。最多兩列且不能有分頁，一旦超過唯一性界限即停止。</summary>
    private static EntityCollection ReadRows(IOrganizationService sdk, Guid tenant)
    {
        var query = new QueryExpression(Table)
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_tenantid", "new_product", "new_purpose", "new_merchantorderno",
                "new_amount", "new_intentstatus", "new_lastqueriedon", "new_trialsubmissionstage", "versionnumber")
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, tenant);
        query.Criteria.AddCondition("new_purpose", ConditionOperator.Equal, 100000000);
        var rows = sdk.RetrieveMultiple(query);
        Assert.False(rows.MoreRecords);
        Assert.InRange(rows.Entities.Count, 0, 1);
        return rows;
    }

    /// <summary>重新驗範圍，僅以本次原意圖的版本刪除未入帳資料列。曾回覆遺失時仍用專用教會和預先約定金額辨別。</summary>
    private static void Cleanup(IDataverseConnectionManager manager, Guid tenant, string code, Guid? expectedId)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        using var lease = manager.Acquire(deadline.Token);
        try
        {
            var sdk = lease.Service;
            VerifyFixture(sdk, tenant, code, deadline.Token);
            var row = ReadRows(sdk, tenant).Entities.SingleOrDefault();
            if (row is null) return;
            var parent = row.GetAttributeValue<EntityReference>("new_tenantid");
            if (row.Id == Guid.Empty || row.LogicalName != Table || expectedId is { } expected && row.Id != expected ||
                parent is not { LogicalName: "account" } || parent.Id != tenant ||
                row.GetAttributeValue<string>("new_product") != Product ||
                row.GetAttributeValue<OptionSetValue>("new_purpose")?.Value != 100000000 ||
                row.GetAttributeValue<string>("new_merchantorderno") != row.Id.ToString("N") ||
                row.GetAttributeValue<int>("new_amount") != Amount ||
                row.GetAttributeValue<OptionSetValue>("new_intentstatus")?.Value is not (100000000 or 100000001) ||
                string.IsNullOrWhiteSpace(row.RowVersion))
                throw new InvalidDataException("The payment intent is outside this test cleanup scope.");
            deadline.Token.ThrowIfCancellationRequested();
            sdk.Execute(new DeleteRequest
            {
                Target = new EntityReference(Table, row.Id) { RowVersion = row.RowVersion },
                ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
            });
            Assert.Empty(ReadRows(sdk, tenant).Entities);
        }
        catch
        {
            lease.MarkFaulted();
            throw;
        }
    }
}

/// <summary>以獨立安全入口篩選，只在 goodshepherd20 執行核定 g201 的正式付款意圖資料列閉環。</summary>
[Trait("Category", "LiveGS2")]
[Trait("WP", "G1-3-G201")]
public sealed class ActivationG201PaymentIntentLiveTests(ITestOutputHelper output)
{
    /// <summary>使用正式 adapter 建立並讀回付款意圖、拒絕舊版條件更新，最後以原主鍵及 RowVersion 精確清理。</summary>
    [Fact]
    public Task PaymentIntent_G201_WriteReadbackOldVersionRejectCleanup() =>
        ActivationD365LiveTests.VerifyG201IntentAsync(output);
}
