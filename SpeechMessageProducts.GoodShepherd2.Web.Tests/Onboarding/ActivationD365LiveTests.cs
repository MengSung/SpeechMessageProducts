/*
 * 檔案整體說明
可用 G1-3-D365 單獨選取資料列驗收，避免同包其他外部流程。D365 協作鎖由安全入口建立及回收，本案例僅唯讀借用線 A 當包的把手。
 * 目的與定位：以 G1-3 產品轉接器驗收已發布的付款意圖與條件式更新，只限 goodshepherd20。
 * 主要流程：先驗線 A 專用 D365 鎖、F12 核定教會代碼與正式 account ID，並確認該教會沒有既有意圖。
 * 兩種啟用方式同時爭用同一用途鍵，只保存一張原單。依勝出的付款方式首次保留未知。試用另驗 CR-A-008 的原子綁卡保留。
 * CR-A-008 專項固定兩筆競爭操作都使用試用，並以合成階段前置證據驗證四個階段和正式列版本。
 * 兩種案例都寫一次合成查詢嘗試並驗 UTC；完全不連銀行，階段確認只代表模擬前置而不代表銀行成功或扣款。
 * 使用邊界與維護：不連銀行、不配名額、不變更帳戶或 F12 旗標。呼叫端擁有 F12 教會及清理清冊，案例只清理自己的意圖。
 * 容器管理 SDK 池，並行工作結束後才以獨立期限借用租約、核對列及 RowVersion 清理。新建回覆失去時，
 * 只檢查通過零基線的專用教會、固定合成金額及未入帳狀態。任何歧義停止刪除並保留失敗供後續讀回。
 * 驗證只回報固定階段與數量，診斷關閉 LINE，不輸出帳密、原單或教會內容。
 */
using System.Runtime.ExceptionServices;
using System.ServiceModel;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Extensions.DependencyInjection;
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
        VerifyOriginalIntentAsync(verifyTrialStages: false);

    /// <summary>使用獨立 F12 清冊驗 CR-A-008。兩個接受方均選試用，確認四個階段、原單、舊版本拒絕及零殘留。</summary>
    [Fact]
    public Task PaymentIntent_D365_TrialSubmissionStageReadbackCleanup() =>
        VerifyOriginalIntentAsync(verifyTrialStages: true);

    /// <summary>固定探測方式後執行原條件更新與精確清理。所有銀行結果以合成階段前置證據替代。</summary>
    private async Task VerifyOriginalIntentAsync(bool verifyTrialStages)
    {
        string common = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        using var resourceLock = G1ApplicationLiveLock.OpenD365("G1-3", "G1-3-D365");
        var configuration = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var configurationOwner = (IDisposable)configuration;
        string proof = Path.Combine(common, "evidence", "gs2", "G1-3", Guid.NewGuid().ToString("N"), "Logs");
        await using var diagnostics = new ExceptionDiagnostics(proof,
            outputOptions: new ExceptionOutputOptions(writeExceptionLog: true, sendLine: false));
        await using var services = new ServiceCollection().AddToolUtility(configuration, Product).BuildServiceProvider();
        var manager = services.GetRequiredService<IDataverseConnectionManager>();
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        string? code = Environment.GetEnvironmentVariable("GS2_G1_3_F12_CODE");
        string? fixtureId = Environment.GetEnvironmentVariable("GS2_G1_3_F12_ACCOUNT");
        if (code is not { Length: 4 } || code[0] != 'g' || code[1] != '1' ||
            !char.IsAsciiDigit(code[2]) || !char.IsAsciiDigit(code[3]) || code == "g100" ||
            !Guid.TryParseExact(fixtureId, "D", out Guid tenant) || tenant == Guid.Empty)
            throw new InvalidOperationException("A coordinated F12 test account is required.");

        ActivationIntent? original = null;
        ExceptionDispatchInfo? failure = null;
        string stage = "baseline";
        bool isolatedBaseline = false;
        try
        {
            using (var lease = manager.Acquire(deadline.Token))
            {
                VerifyFixture(lease.Service, tenant, code, deadline.Token);
                Assert.Empty(ReadRows(lease.Service, tenant).Entities);
                isolatedBaseline = true;
            }
            stage = "concurrent-create";
            var store = new D365ActivationIntentStore(manager, diagnostics);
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

    /// <summary>驗證正式組織及 F12 帳戶用途，拒絕以同名教會、錯組織、非線 A 或未加測試旗標的帳戶作驗收。</summary>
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
