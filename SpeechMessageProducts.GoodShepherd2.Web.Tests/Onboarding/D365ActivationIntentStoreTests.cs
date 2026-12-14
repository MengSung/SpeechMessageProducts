/*
 * 檔案整體說明
 * CR-A-020 以合成商戶及已發布欄型驗證新試用意圖初次建立即固定原商戶、世代，未就緒不得建立。
 * 目的與定位：驗證 G1-3 付款意圖將 產品、教會與原始訂單的權威條件交給 Dataverse。
 * 主要流程：以合成 SDK 回傳已核定的組織和測試教會，模擬正式替代鍵、Create 及 RowVersion 比對。
 * 失敗與驗證：注入空教會、跨教會讀回、另一組織、另一產品勝者、唯一鍵競爭與 CAS 衝突，驗證只用同一原單、零覆寫且不返回錯誤範圍。明確拒絕與取消不依賴本地幣別，成功則必須有明示 TWD。CR-A-008 另驗階段空值不補推、跨階段拒絕、原單與條件更新只前進一次。
 * 資源與隔離：測試個別擁有 SDK 替身、診斷與租約計數，不連遠端。每次操作結束歸還租約，診斷由 xUnit 結束時清理。
 */
using System.ServiceModel;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Extensions.Configuration;
using Microsoft.Xrm.Sdk.Organization;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessageProducts.GoodShepherd.Core.Activation;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>核對 Dataverse 的正式意圖身分、欄位映射與不覆寫的付款進度。</summary>
public sealed class D365ActivationIntentStoreTests : IAsyncLifetime, IAsyncDisposable
{
    private readonly Guid tenant = Guid.NewGuid();
    private readonly Mock<IOrganizationService> sdk = new(MockBehavior.Strict);
    private readonly Mock<IDataverseConnectionManager> manager = new(MockBehavior.Strict);
    private readonly ExceptionDiagnostics diagnostics = new(
        Path.Combine(Path.GetTempPath(), "gs2-payment-intent-" + Guid.NewGuid().ToString("N")),
        outputOptions: new(false, false));
    private int borrowed;
    private int released;

    /// <summary>各操作借用獨立租約，替身只接受已發布測試組織及正式 account 識別，不建立外部連線。</summary>
    public Task InitializeAsync()
    {
        SetOrganization(D365TenantApplicationAccountLookup.TestOrganizationId);
        sdk.Setup(service => service.Retrieve("account", tenant, It.IsAny<ColumnSet>()))
            .Returns(() => new Entity("account", tenant)
            {
                ["new_product"] = "GoodShepherd2",
                ["statecode"] = new OptionSetValue(0),
                ["new_istenant"] = new OptionSetValue(100000001),
                ["new_istesttenant"] = new OptionSetValue(100000001)
            });
        manager.Setup(item => item.Acquire(It.IsAny<CancellationToken>())).Returns(() =>
        {
            Interlocked.Increment(ref borrowed);
            var lease = new Mock<IClientLease>(MockBehavior.Strict);
            lease.SetupGet(item => item.Service).Returns(sdk.Object);
            lease.Setup(item => item.MarkFaulted());
            lease.Setup(item => item.Dispose()).Callback(() => Interlocked.Increment(ref released));
            return lease.Object;
        });
        return Task.CompletedTask;
    }

    /// <summary>先停止測試診斷 owner，再核對每一次 SDK 借用均已歸還。</summary>
    async Task IAsyncLifetime.DisposeAsync()
    {
        await DisposeAsync();
        Assert.Equal(borrowed, released);
    }

    /// <summary>xUnit 與 .NET 共用同一診斷 owner 的確定性清理入口。</summary>
    public ValueTask DisposeAsync() => diagnostics.DisposeAsync();

    /// <summary>單例測試內的合成 Host 設定與 SDK 欄位，無外部商戶或網路。故障只改一項以驗證建立前拒絕。</summary>
    private IConfigurationRoot OriginalBinding(Guid profile, string fault)
    {
        var metadata = new EntityMetadata { LogicalName = "new_paymentintent" };
        StringAttributeMetadata Field(string name, int size) => new()
        {
            LogicalName = name, MaxLength = size,
            RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.None),
            IsAuditEnabled = new BooleanManagedProperty(fault != "audit")
        };
        typeof(EntityMetadata).GetProperty(nameof(metadata.Attributes))!.SetValue(metadata, new AttributeMetadata[]
        {
            Field("new_originalpaymentprofileid", 36), Field("new_trialgeneration", fault == "length" ? 18 : 19)
        });
        sdk.Setup(s => s.Execute(It.Is<RetrieveEntityRequest>(r => r.LogicalName == "new_paymentintent" &&
            !r.RetrieveAsIfPublished))).Returns(new RetrieveEntityResponse { Results = { ["EntityMetadata"] = metadata } });
        return new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Channels:OrganizationId"] = D365TenantApplicationAccountLookup.TestOrganizationId.ToString("D"),
            ["GoodShepherd2:TrialMaintenance:PaymentProfileId"] = profile.ToString("D"),
            ["Payment:Profiles:JesusTest:Provider"] = "Sinopac",
            ["Payment:Profiles:JesusTest:Environment"] = fault == "profile" ? "invalid" : "Sandbox",
            ["Payment:Profiles:JesusTest:Credentials:ShopNo"] = "synthetic",
            ["Payment:Profiles:JesusTest:Endpoints:ApiBaseUrl"] = "https://sandbox.sinopac.com/"
        }).Build();
    }

    /// <summary>任一商戶或發布契約不符時，不可建立無法回溯的試用意圖，也不得更新歷史列。</summary>
    [Theory]
    [InlineData("audit")]
    [InlineData("length")]
    [InlineData("profile")]
    public async Task TrialBinding_RejectsIncompleteAuthorityBeforeCreate(string fault)
    {
        var config = OriginalBinding(Guid.NewGuid(), fault);
        using var owner = (IDisposable)config;
        sdk.Setup(s => s.Execute(It.IsAny<RetrieveRequest>())).Returns(() => Read(null));
        var store = new D365ActivationIntentStore(manager.Object, diagnostics, configuration: config);
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => store.GetOrCreateAsync(tenant, 1m, "TWD",
            ActivationPaymentMethod.TrialCardBinding, default));
        sdk.Verify(s => s.Create(It.IsAny<Entity>()), Times.Never);
        sdk.Verify(s => s.Execute(It.IsAny<UpdateRequest>()), Times.Never);
    }

    /// <summary>合成 Create 後讀回，驗證兩次不同報價只保留第一張正式訂單及付款方式。</summary>
    [Fact]
    public async Task Intent_CreateAndReadback_PreservesFirstOrderAndTerms()
    {
        var profile = Guid.NewGuid();
        var config = OriginalBinding(profile, string.Empty);
        using var owner = (IDisposable)config;
        Entity? row = null;
        sdk.Setup(service => service.Execute(It.IsAny<RetrieveRequest>())).Returns((OrganizationRequest request) =>
        {
            VerifyTenantKey(Assert.IsType<RetrieveRequest>(request));
            return Read(row);
        });
        sdk.Setup(service => service.Create(It.IsAny<Entity>())).Returns((Entity candidate) =>
        {
            Assert.Equal(profile.ToString("D"), candidate["new_originalpaymentprofileid"]);
            Assert.Equal("0000000000000000001", candidate["new_trialgeneration"]);
            Assert.NotEqual(Guid.Empty, candidate.Id);
            Assert.Equal("new_paymentintent", candidate.LogicalName);
            Assert.Equal(tenant, candidate.GetAttributeValue<EntityReference>("new_tenantid").Id);
            Assert.Equal(1, candidate.GetAttributeValue<int>("new_amount"));
            Assert.Equal(100000000, candidate.GetAttributeValue<OptionSetValue>("new_activationmode").Value);
            Assert.Equal(100000000, candidate.GetAttributeValue<OptionSetValue>("new_trialsubmissionstage").Value);
            var order = candidate.GetAttributeValue<string>("new_merchantorderno");
            Assert.True(Guid.TryParseExact(order, "N", out var orderId) && orderId == candidate.Id);
            candidate.RowVersion = "7";
            row = candidate;
            return candidate.Id;
        });
        sdk.Setup(s => s.Retrieve("new_paymentintent", It.IsAny<Guid>(), It.IsAny<ColumnSet>())).Returns(() => row!);
        var store = new D365ActivationIntentStore(manager.Object, diagnostics, configuration: config);
        var original = await store.GetOrCreateAsync(tenant, 1m, "TWD", ActivationPaymentMethod.TrialCardBinding, default);
        config["GoodShepherd2:TrialMaintenance:PaymentProfileId"] = Guid.NewGuid().ToString("D");
        var replay = await store.GetOrCreateAsync(tenant, 100m, "TWD", ActivationPaymentMethod.DirectPayment, default);
        Assert.Equal(original, replay);
        Assert.Equal("7", original.Version);
        Assert.Equal(ActivationPaymentStatus.Pending, original.Status);
        Assert.Equal(TrialSubmissionStage.NotSubmitted, original.TrialStage);
        sdk.Verify(service => service.Create(It.IsAny<Entity>()), Times.Once);
        sdk.Verify(service => service.Execute(It.IsAny<UpdateRequest>()), Times.Never);
    }

    /// <summary>三段前進使用同一原單及最新版本。跳段、舊快照與歷史空值皆不得送出更新。</summary>
    [Fact]
    public async Task TrialStage_OnlyAdvancesFromExactAuthoritativeSnapshot()
    {
        var row = IntentRow();
        row["new_activationmode"] = new OptionSetValue(100000000);
        sdk.Setup(service => service.Execute(It.IsAny<RetrieveRequest>())).Returns((OrganizationRequest request) =>
        {
            var query = Assert.IsType<RetrieveRequest>(request);
            VerifyTenantKey(query);
            Assert.Contains("new_trialsubmissionstage", query.ColumnSet.Columns);
            return Read(row);
        });
        sdk.Setup(service => service.Execute(It.IsAny<UpdateRequest>())).Returns((OrganizationRequest request) =>
        {
            var update = Assert.IsType<UpdateRequest>(request);
            Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
            Assert.Equal(row.Id, update.Target.Id);
            Assert.Equal(row.RowVersion, update.Target.RowVersion);
            Assert.DoesNotContain("new_merchantorderno", update.Target.Attributes.Keys);
            row["new_trialsubmissionstage"] = update.Target["new_trialsubmissionstage"];
            if (update.Target.Attributes.TryGetValue("new_intentstatus", out var status))
                row["new_intentstatus"] = status;
            row.RowVersion = (int.Parse(row.RowVersion, System.Globalization.CultureInfo.InvariantCulture) + 1)
                .ToString(System.Globalization.CultureInfo.InvariantCulture);
            return new UpdateResponse();
        });
        var store = CreateStore();
        var historical = Assert.IsType<ActivationIntent>(await store.FindByTenantAsync(tenant, default));
        Assert.Null(historical.TrialStage);
        Assert.Null(await store.TryAdvanceTrialStageAsync(historical, TrialSubmissionStage.BindingReserved, default));
        row["new_trialsubmissionstage"] = new OptionSetValue(100000000);
        var initial = Assert.IsType<ActivationIntent>(await store.FindByTenantAsync(tenant, default));
        Assert.Null(await store.TryAdvanceTrialStageAsync(initial, TrialSubmissionStage.OrderReserved, default));
        Assert.Null(await store.TryRecordAsync(initial, ActivationPaymentStatus.Unknown, null, default));
        var reserved = Assert.IsType<ActivationIntent>(await store.TryAdvanceTrialStageAsync(initial, TrialSubmissionStage.BindingReserved, default));
        Assert.Equal(ActivationPaymentStatus.Unknown, reserved.Status);
        Assert.Null(await store.TryAdvanceTrialStageAsync(initial, TrialSubmissionStage.BindingReserved, default));
        var confirmed = Assert.IsType<ActivationIntent>(await store.TryAdvanceTrialStageAsync(reserved, TrialSubmissionStage.BindingConfirmed, default));
        var order = Assert.IsType<ActivationIntent>(await store.TryAdvanceTrialStageAsync(confirmed, TrialSubmissionStage.OrderReserved, default));
        Assert.Equal(TrialSubmissionStage.OrderReserved, order.TrialStage);
        Assert.Equal(initial.OrderNumber, order.OrderNumber);
        Assert.Equal(initial.Id, order.Id);
        Assert.Equal("10", order.Version);
        sdk.Verify(service => service.Execute(It.IsAny<UpdateRequest>()), Times.Exactly(3));
    }

    /// <summary>模擬原訂單保留已提交但 SDK 回覆遺失。新儲存實例只能讀回，不能再次取得送單權。</summary>
    [Fact]
    public async Task TrialStage_LostOrderReservationResponseCannotWinAgainAfterRestart()
    {
        var row = IntentRow();
        row["new_activationmode"] = new OptionSetValue(100000000);
        row["new_intentstatus"] = new OptionSetValue(100000001);
        row["new_trialsubmissionstage"] = new OptionSetValue(100000002);
        sdk.Setup(service => service.Execute(It.IsAny<RetrieveRequest>())).Returns(() => Read(row));
        var lost = new TimeoutException("Synthetic SDK response lost after commit.");
        sdk.Setup(service => service.Execute(It.IsAny<UpdateRequest>())).Returns((OrganizationRequest request) =>
        {
            var target = Assert.IsType<UpdateRequest>(request).Target;
            Assert.Equal("7", target.RowVersion);
            Assert.Equal("new_trialsubmissionstage", Assert.Single(target.Attributes).Key);
            row["new_trialsubmissionstage"] = target["new_trialsubmissionstage"];
            row.RowVersion = "8";
            throw lost;
        });
        var store = CreateStore();
        var before = Assert.IsType<ActivationIntent>(await store.FindByTenantAsync(tenant, default));
        Assert.Same(lost, await Assert.ThrowsAsync<TimeoutException>(() =>
            store.TryAdvanceTrialStageAsync(before, TrialSubmissionStage.OrderReserved, default)));

        var restarted = CreateStore();
        var persisted = Assert.IsType<ActivationIntent>(await restarted.FindByOrderAsync(before.OrderNumber, default));
        Assert.Equal(before with { TrialStage = TrialSubmissionStage.OrderReserved, Version = "8" }, persisted);
        Assert.Null(await restarted.TryAdvanceTrialStageAsync(before, TrialSubmissionStage.OrderReserved, default));
        Assert.Null(await restarted.TryAdvanceTrialStageAsync(persisted, TrialSubmissionStage.OrderReserved, default));
        sdk.Verify(service => service.Execute(It.IsAny<UpdateRequest>()), Times.Once);
        sdk.Verify(service => service.Create(It.IsAny<Entity>()), Times.Never);
    }

    /// <summary>兩個操作同時以同版本保留原訂單。替身原子拒絕第二筆，只有一個呼叫獲得可送單的讀回。</summary>
    [Fact]
    public async Task TrialStage_ConcurrentOrderReservationHasOneWinner()
    {
        var row = IntentRow();
        row["new_activationmode"] = new OptionSetValue(100000000);
        row["new_intentstatus"] = new OptionSetValue(100000001);
        row["new_trialsubmissionstage"] = new OptionSetValue(100000002);
        var reserved = IntentRow();
        reserved.Id = row.Id;
        reserved["new_merchantorderno"] = row["new_merchantorderno"];
        reserved["new_activationmode"] = row["new_activationmode"];
        reserved["new_intentstatus"] = row["new_intentstatus"];
        reserved["new_trialsubmissionstage"] = new OptionSetValue(100000003);
        reserved.RowVersion = "8";
        Entity current = row;
        sdk.Setup(service => service.Execute(It.IsAny<RetrieveRequest>())).Returns(() => Read(Volatile.Read(ref current)));
        using var arrived = new Barrier(2);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        sdk.Setup(service => service.Execute(It.IsAny<UpdateRequest>())).Returns((OrganizationRequest request) =>
        {
            var update = Assert.IsType<UpdateRequest>(request);
            Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
            Assert.Equal(row.Id, update.Target.Id);
            Assert.Equal("7", update.Target.RowVersion);
            Assert.Equal(100000003, update.Target.GetAttributeValue<OptionSetValue>("new_trialsubmissionstage").Value);
            arrived.SignalAndWait(timeout.Token);
            return ReferenceEquals(Interlocked.CompareExchange(ref current, reserved, row), row)
                ? new UpdateResponse() : throw Fault(0x80060882);
        });
        var first = CreateStore();
        var second = CreateStore();
        var expected = Assert.IsType<ActivationIntent>(await first.FindByTenantAsync(tenant, timeout.Token));

        var attempts = await Task.WhenAll(
            Task.Run(() => first.TryAdvanceTrialStageAsync(expected, TrialSubmissionStage.OrderReserved, timeout.Token), timeout.Token),
            Task.Run(() => second.TryAdvanceTrialStageAsync(expected, TrialSubmissionStage.OrderReserved, timeout.Token), timeout.Token));

        var winner = Assert.Single(attempts.OfType<ActivationIntent>());
        Assert.Equal(expected with { TrialStage = TrialSubmissionStage.OrderReserved, Version = "8" }, winner);
        Assert.Equal(winner, await second.FindByOrderAsync(expected.OrderNumber, timeout.Token));
        sdk.Verify(service => service.Execute(It.IsAny<UpdateRequest>()), Times.Exactly(2));
        sdk.Verify(service => service.Create(It.IsAny<Entity>()), Times.Never);
    }

    /// <summary>模擬另一操作先取得同教會鍵，確認重試直接讀回勝出的原單且不更新任何欄位。</summary>
    [Theory]
    [InlineData(0x80060892u)]
    [InlineData(0x80040237u)]
    public async Task Intent_DuplicateCreate_ReadsWinningOrderOnly(uint duplicateCode)
    {
        int lookupCount = 0;
        var saved = IntentRow();
        sdk.Setup(service => service.Execute(It.IsAny<RetrieveRequest>())).Returns((OrganizationRequest request) =>
        {
            VerifyTenantKey(Assert.IsType<RetrieveRequest>(request));
            return Read(++lookupCount == 1 ? null : saved);
        });
        sdk.Setup(service => service.Create(It.IsAny<Entity>())).Throws(Fault(duplicateCode));
        var intent = await CreateStore().GetOrCreateAsync(tenant, 2m, "TWD", ActivationPaymentMethod.DirectPayment, default);
        Assert.Equal(saved.Id, intent.Id);
        Assert.Equal(saved.GetAttributeValue<string>("new_merchantorderno"), intent.OrderNumber);
        sdk.Verify(service => service.Execute(It.IsAny<UpdateRequest>()), Times.Never);
    }

    /// <summary>回呼候選經原單和固定產品查找，若 SDK 回傳另一產品資料則拒絕，未送出任何更新。</summary>
    [Fact]
    public async Task Intent_OrderLookup_RejectsWrongProduct()
    {
        var row = IntentRow();
        row["new_product"] = "GoodButler";
        string order = row.GetAttributeValue<string>("new_merchantorderno");
        sdk.Setup(service => service.Execute(It.IsAny<RetrieveRequest>())).Returns((OrganizationRequest request) =>
        {
            var key = Assert.IsType<RetrieveRequest>(request).Target.KeyAttributes;
            Assert.Equal(2, key.Count);
            Assert.Equal("GoodShepherd2", key["new_product"]);
            Assert.Equal(order, key["new_merchantorderno"]);
            return Read(row);
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => CreateStore().FindByOrderAsync(order, default));
        sdk.Verify(service => service.Execute(It.IsAny<UpdateRequest>()), Times.Never);
    }

    /// <summary>模擬原列改版的權威例外，只使用正式 ID 與 RowVersion 送一次精確狀態更新，回空值讓服務讀回勝者。</summary>
    [Fact]
    public async Task Intent_CasConflict_DoesNotReplaceOrderOrReplayWrite()
    {
        var row = IntentRow();
        sdk.Setup(service => service.Execute(It.IsAny<RetrieveRequest>())).Returns(Read(row));
        sdk.Setup(service => service.Execute(It.IsAny<UpdateRequest>())).Returns((OrganizationRequest request) =>
        {
            var update = Assert.IsType<UpdateRequest>(request);
            Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
            Assert.Equal(row.Id, update.Target.Id);
            Assert.Equal("7", update.Target.RowVersion);
            Assert.Equal("new_intentstatus", Assert.Single(update.Target.Attributes).Key);
            Assert.Equal(100000001, update.Target.GetAttributeValue<OptionSetValue>("new_intentstatus").Value);
            throw Fault(0x80060882);
        });
        var store = CreateStore();
        var intent = Assert.IsType<ActivationIntent>(await store.FindByTenantAsync(tenant, default));
        Assert.Null(await store.TryRecordAsync(intent, ActivationPaymentStatus.Unknown, null, default));
        sdk.Verify(service => service.Execute(It.IsAny<UpdateRequest>()), Times.Once);
        sdk.Verify(service => service.Create(It.IsAny<Entity>()), Times.Never);
    }

    /// <summary>模擬相同原單查詢後確認取消，保存 UTC 與銀行原文。未標示查詢的回覆及終態降級均不得寫入。</summary>
    [Fact]
    public async Task Intent_CancelRequiresOriginalQuery_PersistsUtcAndDoesNotRegress()
    {
        var row = IntentRow();
        row["new_intentstatus"] = new OptionSetValue(100000001);
        sdk.Setup(service => service.Execute(It.IsAny<RetrieveRequest>())).Returns(() => Read(row));
        var observed = new DateTimeOffset(2026, 12, 5, 9, 28, 0, TimeSpan.FromHours(8));
        var clock = new Mock<TimeProvider>(MockBehavior.Strict);
        clock.Setup(provider => provider.GetUtcNow()).Returns(observed.ToUniversalTime());
        sdk.Setup(service => service.Execute(It.IsAny<UpdateRequest>())).Returns((OrganizationRequest request) =>
        {
            var target = Assert.IsType<UpdateRequest>(request).Target;
            Assert.Equal(row.Id, target.Id);
            Assert.Equal("7", target.RowVersion);
            Assert.Equal(observed.UtcDateTime, target.GetAttributeValue<DateTime>("new_lastqueriedon"));
            Assert.Equal(DateTimeKind.Utc, target.GetAttributeValue<DateTime>("new_lastqueriedon").Kind);
            Assert.Equal("Payment cancelled", target.GetAttributeValue<string>("new_providermessage"));
            Assert.False(target.Attributes.ContainsKey("new_amount"));
            Assert.Equal(100000004, target.GetAttributeValue<OptionSetValue>("new_intentstatus").Value);
            row["new_intentstatus"] = target["new_intentstatus"];
            row.RowVersion = "8";
            return new UpdateResponse();
        });
        var store = new D365ActivationIntentStore(manager.Object, diagnostics, clock.Object);
        var intent = Assert.IsType<ActivationIntent>(await store.FindByTenantAsync(tenant, default));
        var cancellation = new ActivationPaymentEvidence(true, intent.OrderNumber, intent.Amount, null,
            ActivationPaymentStatus.Cancelled, false, "cancelled", "Cancel", "Payment cancelled");

        Assert.Null(await store.TryRecordAsync(intent, ActivationPaymentStatus.Cancelled, cancellation, default));
        var saved = Assert.IsType<ActivationIntent>(await store.TryRecordAsync(intent, ActivationPaymentStatus.Cancelled,
            cancellation with { IsOriginalOrderQuery = true }, default));
        Assert.Equal("8", saved.Version);
        Assert.Equal(ActivationPaymentStatus.Cancelled, saved.Status);
        Assert.Null(await store.TryRecordAsync(saved, ActivationPaymentStatus.Unknown, null, default));
        sdk.Verify(service => service.Execute(It.IsAny<UpdateRequest>()), Times.Once);
    }

    /// <summary>明確拒絕依已驗原單與已知拒絕碼保存，不要求銀行回報幣別，也不推進成功狀態。</summary>
    [Fact]
    public async Task Intent_KnownRejectionWithoutCurrencyCanBeRecorded()
    {
        var row = IntentRow();
        row["new_intentstatus"] = new OptionSetValue(100000001);
        sdk.Setup(service => service.Execute(It.IsAny<RetrieveRequest>())).Returns(() => Read(row));
        sdk.Setup(service => service.Execute(It.IsAny<UpdateRequest>())).Returns((OrganizationRequest request) =>
        {
            var target = Assert.IsType<UpdateRequest>(request).Target;
            Assert.Equal(100000003, target.GetAttributeValue<OptionSetValue>("new_intentstatus").Value);
            Assert.Equal("E0602", target.GetAttributeValue<string>("new_providercode"));
            Assert.False(target.Attributes.ContainsKey("new_currency"));
            row["new_intentstatus"] = target["new_intentstatus"];
            row.RowVersion = "8";
            return new UpdateResponse();
        });
        var store = CreateStore();
        var intent = Assert.IsType<ActivationIntent>(await store.FindByTenantAsync(tenant, default));
        var rejection = new ActivationPaymentEvidence(true, intent.OrderNumber, intent.Amount, null,
            ActivationPaymentStatus.Failed, true, "F", "E0602", "Known rejection");

        var saved = Assert.IsType<ActivationIntent>(await store.TryRecordAsync(intent, ActivationPaymentStatus.Failed,
            rejection, default));

        Assert.Equal(ActivationPaymentStatus.Failed, saved.Status);
        Assert.Null(await store.TryRecordAsync(saved, ActivationPaymentStatus.Unknown, null, default));
        sdk.Verify(service => service.Execute(It.IsAny<UpdateRequest>()), Times.Once);
    }

    /// <summary>拒絕分類缺供應商代碼時，即使呼叫端標記 KnownRejection 也不得保存終態。</summary>
    [Fact]
    public async Task Intent_RejectionWithoutProviderCodeCannotBeRecorded()
    {
        var row = IntentRow();
        row["new_intentstatus"] = new OptionSetValue(100000001);
        sdk.Setup(service => service.Execute(It.IsAny<RetrieveRequest>())).Returns(() => Read(row));
        var store = CreateStore();
        var intent = Assert.IsType<ActivationIntent>(await store.FindByTenantAsync(tenant, default));
        var incomplete = new ActivationPaymentEvidence(true, intent.OrderNumber, intent.Amount, null,
            ActivationPaymentStatus.Failed, true, "F", null, "Known rejection");

        Assert.Null(await store.TryRecordAsync(intent, ActivationPaymentStatus.Failed, incomplete, default));
        sdk.Verify(service => service.Execute(It.IsAny<UpdateRequest>()), Times.Never);
    }

    /// <summary>在未知查詢中注入異筆原單或含敏感字樣的回應。只保存可驗的原單診斷，未知狀態與 UTC 仍可寫入。</summary>
    [Theory]
    [InlineData(true, "Bank is processing", "Bank is processing")]
    [InlineData(false, "Bank is processing", null)]
    [InlineData(true, "PayToken=synthetic-only", null)]
    [InlineData(true, "CVV: 000", null)]
    [InlineData(true, "checkout https://sandbox.example.test/secret", null)]
    public async Task Intent_UnknownDiagnostics_RequireOriginalOrderAndSafeText(bool sameOrder, string message, string? savedMessage)
    {
        var row = IntentRow();
        row["new_intentstatus"] = new OptionSetValue(100000001);
        sdk.Setup(service => service.Execute(It.IsAny<RetrieveRequest>())).Returns(() => Read(row));
        sdk.Setup(service => service.Execute(It.IsAny<UpdateRequest>())).Returns((OrganizationRequest request) =>
        {
            var target = Assert.IsType<UpdateRequest>(request).Target;
            Assert.Equal(savedMessage, target.GetAttributeValue<string>("new_providermessage"));
            Assert.Equal(sameOrder ? "Pending" : null, target.GetAttributeValue<string>("new_providerstatus"));
            Assert.Equal(100000001, target.GetAttributeValue<OptionSetValue>("new_intentstatus").Value);
            Assert.Contains("new_lastqueriedon", target.Attributes.Keys);
            row.RowVersion = "8";
            return new UpdateResponse();
        });
        var store = CreateStore();
        var intent = Assert.IsType<ActivationIntent>(await store.FindByTenantAsync(tenant, default));
        var query = new ActivationPaymentEvidence(true, sameOrder ? intent.OrderNumber : Guid.NewGuid().ToString("N"),
            null, null, ActivationPaymentStatus.Unknown, false, "Pending", null, message) { IsOriginalOrderQuery = true };
        var saved = Assert.IsType<ActivationIntent>(await store.TryRecordAsync(intent, ActivationPaymentStatus.Unknown, query, default));
        Assert.Equal("8", saved.Version);
    }

    /// <summary>注入不同組織的正式識別，驗證不取得付款列、不建立訂單。</summary>
    [Fact]
    public async Task Intent_WrongOrganization_StopsBeforeDataAccess()
    {
        SetOrganization(Guid.NewGuid());
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreateStore().GetOrCreateAsync(tenant, 1m, "TWD", ActivationPaymentMethod.DirectPayment, default));
        sdk.Verify(service => service.Execute(It.IsAny<RetrieveRequest>()), Times.Never);
        sdk.Verify(service => service.Create(It.IsAny<Entity>()), Times.Never);
    }

    /// <summary>
    /// 在 Host 實際使用的付款意圖 writer 注入空教會或錯誤帳戶主鍵。
    /// 建立、狀態更新與試用階段更新都必須在讀取付款意圖前拒絕，並歸還各自租約。
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Intent_InvalidTenantAuthority_RejectsEveryWrite(bool emptyTenant)
    {
        var requestedTenant = emptyTenant ? Guid.Empty : tenant;
        if (!emptyTenant)
        {
            sdk.Setup(service => service.Retrieve("account", tenant, It.IsAny<ColumnSet>()))
                .Returns(new Entity("account", Guid.NewGuid())
                {
                    ["new_product"] = "GoodShepherd2",
                    ["statecode"] = new OptionSetValue(0),
                    ["new_istenant"] = new OptionSetValue(100000001),
                    ["new_istesttenant"] = new OptionSetValue(100000001)
                });
        }

        var candidate = IntentRow();
        var snapshot = new ActivationIntent(candidate.Id, requestedTenant, candidate.Id.ToString("N"),
            1m, "TWD", ActivationPaymentStatus.Unknown, "7", ActivationPaymentMethod.TrialCardBinding)
        {
            TrialStage = TrialSubmissionStage.BindingConfirmed
        };
        var store = CreateStore();

        var createError = await Record.ExceptionAsync(() => store.GetOrCreateAsync(requestedTenant, 1m, "TWD",
            ActivationPaymentMethod.TrialCardBinding, default));
        var statusError = await Record.ExceptionAsync(() =>
            store.TryRecordAsync(snapshot, ActivationPaymentStatus.Unknown, null, default));
        var stageError = await Record.ExceptionAsync(() =>
            store.TryAdvanceTrialStageAsync(snapshot, TrialSubmissionStage.OrderReserved, default));

        var errorType = emptyTenant ? typeof(ArgumentException) : typeof(InvalidOperationException);
        Assert.IsType(errorType, createError);
        Assert.IsType(errorType, statusError);
        Assert.IsType(errorType, stageError);
        sdk.Verify(service => service.Retrieve("account", requestedTenant, It.IsAny<ColumnSet>()),
            emptyTenant ? Times.Never() : Times.Exactly(3));
        sdk.Verify(service => service.Execute(It.IsAny<RetrieveRequest>()), Times.Never);
        sdk.Verify(service => service.Create(It.IsAny<Entity>()), Times.Never);
        sdk.Verify(service => service.Update(It.IsAny<Entity>()), Times.Never);
        sdk.Verify(service => service.Execute(It.IsAny<UpdateRequest>()), Times.Never);
        Assert.Equal(3, borrowed);
        Assert.Equal(borrowed, released);
    }

    /// <summary>
    /// 正確的教會替代鍵收到缺教會或另一教會的付款列時，必須拒絕寫入且不得交付該列。
    /// 僅使用本案例的 SDK 替身，三個寫入入口各自歸還租約。
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Intent_InvalidTenantReadback_RejectsEveryWrite(bool missingTenant)
    {
        var returnedRow = IntentRow();
        if (missingTenant)
            returnedRow.Attributes.Remove("new_tenantid");
        else
            returnedRow["new_tenantid"] = new EntityReference("account", Guid.NewGuid());
        returnedRow["new_activationmode"] = new OptionSetValue(100000000);
        returnedRow["new_intentstatus"] = new OptionSetValue(100000001);
        returnedRow["new_trialsubmissionstage"] = new OptionSetValue(100000002);
        sdk.Setup(service => service.Execute(It.IsAny<RetrieveRequest>())).Returns((OrganizationRequest request) =>
        {
            VerifyTenantKey(Assert.IsType<RetrieveRequest>(request));
            return Read(returnedRow);
        });
        var snapshot = new ActivationIntent(returnedRow.Id, tenant, returnedRow.Id.ToString("N"),
            1m, "TWD", ActivationPaymentStatus.Unknown, "7", ActivationPaymentMethod.TrialCardBinding)
        {
            TrialStage = TrialSubmissionStage.BindingConfirmed
        };
        var store = CreateStore();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.GetOrCreateAsync(tenant, 1m, "TWD", ActivationPaymentMethod.TrialCardBinding, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.TryRecordAsync(snapshot, ActivationPaymentStatus.Unknown, null, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.TryAdvanceTrialStageAsync(snapshot, TrialSubmissionStage.OrderReserved, default));

        sdk.Verify(service => service.Execute(It.IsAny<RetrieveRequest>()), Times.Exactly(3));
        sdk.Verify(service => service.Create(It.IsAny<Entity>()), Times.Never);
        sdk.Verify(service => service.Update(It.IsAny<Entity>()), Times.Never);
        sdk.Verify(service => service.Execute(It.IsAny<UpdateRequest>()), Times.Never);
        Assert.Equal(3, borrowed);
        Assert.Equal(borrowed, released);
    }

    /// <summary>建立短期資料層，被借用的診斷與租約管理器仍由案例管理。</summary>
    private D365ActivationIntentStore CreateStore() => new(manager.Object, diagnostics);

    /// <summary>組織名稱保持相同，藉由獨立 ID 識別測試複本，避免名稱相同時越界。</summary>
    private void SetOrganization(Guid id)
    {
        var response = new RetrieveCurrentOrganizationResponse();
        response.Results["Detail"] = new OrganizationDetail { UniqueName = "goodshepherd20", OrganizationId = id };
        sdk.Setup(service => service.Execute(It.IsAny<RetrieveCurrentOrganizationRequest>())).Returns(response);
    }

    /// <summary>建立已確認替代鍵和查閱的純合成資料列，使用和正式 SDK 相同的資料型別。</summary>
    private Entity IntentRow()
    {
        Guid id = Guid.NewGuid();
        return new Entity("new_paymentintent", id)
        {
            RowVersion = "7",
            ["new_tenantid"] = new EntityReference("account", tenant),
            ["new_product"] = "GoodShepherd2",
            ["new_purpose"] = new OptionSetValue(100000000),
            ["new_merchantorderno"] = id.ToString("N"),
            ["new_amount"] = 1,
            ["new_activationmode"] = new OptionSetValue(100000001),
            ["new_intentstatus"] = new OptionSetValue(100000000)
        };
    }

    /// <summary>核對 SDK 查找使用兩個正式鍵欄，而非使用者提供的教會名稱或資料列位置。</summary>
    private void VerifyTenantKey(RetrieveRequest query)
    {
        Assert.Equal("new_paymentintent", query.Target.LogicalName);
        Assert.Equal(2, query.Target.KeyAttributes.Count);
        var reference = Assert.IsType<EntityReference>(query.Target.KeyAttributes["new_tenantid"]);
        Assert.Equal("account", reference.LogicalName);
        Assert.Equal(tenant, reference.Id);
        Assert.Equal(100000000, Assert.IsType<OptionSetValue>(query.Target.KeyAttributes["new_purpose"]).Value);
    }

    /// <summary>模擬替代鍵真正查無，與空白或型別不符的 SDK 成功結果區分。</summary>
    private static RetrieveResponse Read(Entity? row)
    {
        if (row is null) throw Fault(0x80060891);
        var readback = new RetrieveResponse();
        readback.Results["Entity"] = row;
        return readback;
    }

    /// <summary>產生固定合成故障，只提供可判斷衝突的代碼而不帶任何供應商資料。</summary>
    private static FaultException<OrganizationServiceFault> Fault(uint code) =>
        new(new OrganizationServiceFault { ErrorCode = unchecked((int)code) }, "Synthetic D365 fault.");
}
