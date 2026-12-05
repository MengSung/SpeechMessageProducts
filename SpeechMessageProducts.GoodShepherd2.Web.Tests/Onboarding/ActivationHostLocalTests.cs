/*
 * 檔案整體說明
 * 目的與定位：驗證好牧人測試 Host 內的啟用服務只使用案例自己的付款意圖及金流替身，並隔離不同申請人的啟用資格。
 * 主要功能與流程：以正式 Program 啟動各自容器及 loopback 主機，驗證啟用頁資產、本人報價與提交。付款測試以合成案件及 SDK 替代鍵綁定教會，覆蓋逾時、付款頁關聯、固定銀行來源與同號查詢。相同教會在兩個主機的資料互不影響。 已驗拒絕及取消回覆只記錄一次，再查只回已保存終態。
 * 使用邊界與維護：替身只保留自身案例的合成收據，無外部金流、D365 寫入或機器秘密。
 * 資源與驗證：程序相容診斷入口同時間只容許一個主機；停止並釋放第一個主機後才啟動第二個。核對原單回呼僅交付該主機的已保存方式和成功意圖，並透過真實 HTTP 測試匿名、教會 audience、其他申請人及未核准案件皆無法取得啟用資格。
 * 試用回跳只注入本案額度替身，不接跨程序部署目錄。
 */
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Payments.Abstractions;
using SpeechMessage.Payments.Models;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Activation;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using ToolUtilityNameSpace.Channels;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>以真實 Host 組裝驗證付款依賴由各測試容器個別擁有。</summary>
[Collection("F2Host")]
public sealed class ActivationHostLocalTests
{
    /// <summary>真實 Host 發布不含案件內容的靜態啟用頁與固定程式，兩者不進瀏覽器 HTTP 快取。</summary>
    [Fact]
    public async Task ActivationPage_ServesStaticAssetsWithoutCaching()
    {
        await using var host = new GoodShepherd2TestHost();
        await host.InitializeAsync();
        using var page = await host.GetAsync("/liff/apply/activate.html");
        using var script = await host.GetAsync("/liff/apply/activate.js");

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("text/html", page.Content.Headers.ContentType?.MediaType);
        Assert.Contains("src=\"/liff/apply/activate.js\"", await page.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, script.StatusCode);
        Assert.All(new[] { page, script }, asset =>
        {
            Assert.True(asset.Headers.CacheControl?.NoStore);
            Assert.Equal("no-referrer", Assert.Single(asset.Headers.GetValues("Referrer-Policy")));
        });
    }

    /// <summary>真實 Host 的啟用入口先驗 SpeechMessage 身分。其他申請人和未核准案件不能取得啟用資格。</summary>
    [Fact]
    public async Task ActivationEligibility_RequiresApprovedCaseAndVerifiedApplicant()
    {
        var applicationId = Guid.NewGuid();
        var reviewerId = Guid.NewGuid();
        var store = new Mock<IReviewStore>(MockBehavior.Strict);
        var status = ApplicationStatus.Approved;
        store.Setup(s => s.FindByIdAsync("GoodShepherd2", applicationId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => Application(applicationId, reviewerId, status));
        await using var host = new GoodShepherd2TestHost(services => services.AddSingleton(store.Object),
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["ThreeProducts:Line:SpeechMessageLogin:ChannelId"] = "2012805181"
            });
        await host.InitializeAsync();

        string path = $"/api/onboarding/activate/{applicationId:D}";
        using var anonymous = await host.GetAsync(path);
        using var church = await host.GetAsync(path, bearer: true, token: "synthetic-church-token");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, church.StatusCode);
        Assert.Empty(store.Invocations);

        using var foreign = await host.GetAsync(path, bearer: true, token: "synthetic-apply-token-b");
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        using var own = await host.GetAsync(path, bearer: true, token: "synthetic-apply-token-a");
        Assert.Equal(HttpStatusCode.NoContent, own.StatusCode);
        Assert.True(own.Headers.CacheControl?.NoStore);
        status = ApplicationStatus.Submitted;
        using var pending = await host.GetAsync(path, bearer: true, token: "synthetic-apply-token-a");
        Assert.Equal(HttpStatusCode.NotFound, pending.StatusCode);
    }

    /// <summary>真實 Host 只向已核准的本人交付伺服器金額。請求夾帶價格無效，缺少或失真的直接付款金額不能出現在選項。</summary>
    [Theory]
    [InlineData("1", "1")]
    [InlineData("499", "499")]
    [InlineData("2000000", "2000000")]
    [InlineData("2000001", null)]
    [InlineData("2147483648", null)]
    [InlineData("0", null)]
    [InlineData("499.50", null)]
    [InlineData(null, null)]
    [InlineData("499.501", null)]
    [InlineData("499.50000000000000000000000000001", null)]
    public async Task ActivationQuote_RequiresApplicantAndUsesServerPricing(string? directPrice, string? expectedPrice)
    {
        Guid applicationId = Guid.NewGuid();
        Guid reviewerId = Guid.NewGuid();
        var store = new Mock<IReviewStore>(MockBehavior.Strict);
        store.Setup(item => item.FindByIdAsync("GoodShepherd2", applicationId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Application(applicationId, reviewerId, ApplicationStatus.Approved));
        await using var host = new GoodShepherd2TestHost(services => services.AddSingleton(store.Object),
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["ThreeProducts:Line:SpeechMessageLogin:ChannelId"] = "2012805181",
                ["GoodShepherd2:Onboarding:Activation:DirectAmountTwd"] = directPrice
            });
        await host.InitializeAsync();
        string path = $"/api/onboarding/activate/{applicationId:D}/quote?amount=0.01";

        using var anonymous = await host.GetAsync(path);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Empty(store.Invocations);
        using var foreign = await host.GetAsync(path, bearer: true, token: "synthetic-apply-token-b");
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        using var own = await host.GetAsync(path, bearer: true, token: "synthetic-apply-token-a");
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        Assert.True(own.Headers.CacheControl?.NoStore);

        using var body = JsonDocument.Parse(await own.Content.ReadAsStringAsync());
        var root = body.RootElement;
        Assert.Equal("TWD", root.GetProperty("currency").GetString());
        var trial = root.GetProperty("trial");
        Assert.Equal(30, trial.GetProperty("days").GetInt32());
        Assert.True(trial.GetProperty("requiresCardBinding").GetBoolean());
        Assert.Equal(1m, trial.GetProperty("amount").GetDecimal());
        var direct = root.GetProperty("direct");
        if (expectedPrice is not null)
            Assert.Equal(decimal.Parse(expectedPrice, System.Globalization.CultureInfo.InvariantCulture),
                direct.GetProperty("amount").GetDecimal());
        else Assert.Equal(JsonValueKind.Null, direct.ValueKind);
        Assert.Equal(3, root.EnumerateObject().Count());
    }

    /// <summary>走 Kestrel 實際核身、Lookup 與付款服務。首次建立逾時後只查原單，未明時不配發，確認後與回呼重送共用一張 F3 申請。</summary>
    [Theory]
    [InlineData(true, false, null, false, null)]
    [InlineData(false, false, null, false, null)]
    [InlineData(true, true, null, false, null)]
    [InlineData(false, true, null, false, null)]
    [InlineData(true, false, "https://sandbox.sinopac.test/card", true, null)]
    [InlineData(false, false, "https://sandbox.sinopac.test/pay", true, null)]
    [InlineData(false, false, "https://another-provider.test/pay", false, null)]
    [InlineData(false, false, "http://sandbox.sinopac.test/pay", false, null)]
    [InlineData(false, false, "https://sandbox.sinopac.test/pay", false, "signature")]
    [InlineData(false, false, "https://sandbox.sinopac.test/pay", false, "order")]
    public async Task ActivationSubmit_UsesApprovedTenantAndServerPrice_ResumesOriginalOrder(
        bool trial, bool confirmByQuery, string? checkoutUrl, bool releaseCheckout, string? invalidEvidence)
    {
        Guid applicationId = Guid.NewGuid();
        Guid tenantId = Guid.NewGuid();
        const string order = "synthetic-activation-order";
        const string applicantToken = "synthetic-apply-token-a";
        decimal amount = trial ? 1m : 499m;
        var method = trial ? ActivationPaymentMethod.TrialCardBinding : ActivationPaymentMethod.DirectPayment;
        var review = new Mock<IReviewStore>(MockBehavior.Strict);
        review.Setup(item => item.FindByIdAsync("GoodShepherd2", applicationId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Application(applicationId, Guid.NewGuid(), ApplicationStatus.Approved));
        Entity? allocation = null;
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(item => item.Execute(It.IsAny<RetrieveRequest>())).Returns((OrganizationRequest request) =>
        {
            var key = Assert.Single(Assert.IsType<RetrieveRequest>(request).Target.KeyAttributes);
            Assert.Equal("new_applicationid", key.Key);
            var application = Assert.IsType<EntityReference>(key.Value);
            Assert.Equal("new_tenantapplication", application.LogicalName);
            Assert.Equal(applicationId, application.Id);
            var account = new Entity("account", tenantId)
            {
                ["new_applicationid"] = application,
                ["new_product"] = "GoodShepherd2",
                ["new_istenant"] = new OptionSetValue(100000001),
                ["new_istesttenant"] = new OptionSetValue(100000001),
                ["statecode"] = new OptionSetValue(0),
                ["new_lifecyclestatus"] = new OptionSetValue(allocation is null ? 100000001 : 100000004)
            };
            return new RetrieveResponse { Results = { ["Entity"] = account } };
        });
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        int released = 0;
        manager.Setup(item => item.Acquire(It.IsAny<CancellationToken>())).Returns(() =>
        {
            var lease = new Mock<IClientLease>(MockBehavior.Strict);
            lease.SetupGet(item => item.Service).Returns(sdk.Object);
            lease.Setup(item => item.Dispose()).Callback(() => Interlocked.Increment(ref released));
            return lease.Object;
        });
        var store = new Mock<IActivationIntentStore>(MockBehavior.Strict);
        var pending = new ActivationIntent(Guid.NewGuid(), tenantId, order, amount, "TWD", ActivationPaymentStatus.Pending, "1", method);
        var held = pending with { Status = ActivationPaymentStatus.Unknown, Version = "2" };
        var paid = held with { Status = ActivationPaymentStatus.Succeeded, Version = "3" };
        var evidence = new ActivationPaymentEvidence(true, order, amount, "TWD", ActivationPaymentStatus.Succeeded, false);
        var accepted = evidence with
        {
            Status = ActivationPaymentStatus.Pending,
            Authenticated = invalidEvidence != "signature",
            OrderNumber = invalidEvidence == "order" ? "synthetic-other-order" : order
        };
        ActivationIntent current = pending;
        store.Setup(item => item.FindByTenantAsync(tenantId, It.IsAny<CancellationToken>())).ReturnsAsync(() => current);
        store.Setup(item => item.GetOrCreateAsync(tenantId, amount, "TWD", method, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => current);
        var otherMethod = trial ? ActivationPaymentMethod.DirectPayment : ActivationPaymentMethod.TrialCardBinding;
        store.Setup(item => item.GetOrCreateAsync(tenantId, trial ? 499m : 1m, "TWD", otherMethod, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => current);
        store.Setup(item => item.TryRecordAsync(pending, ActivationPaymentStatus.Unknown, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => current = held);
        store.Setup(item => item.TryRecordAsync(held, ActivationPaymentStatus.Unknown, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(held);
        // 查原單逾時也保存查詢嘗試，證據仍未驗證，不能推進到終態。
        var queryTimeout = new ActivationPaymentEvidence(false, null, null, null, ActivationPaymentStatus.Unknown, false)
        {
            IsOriginalOrderQuery = true
        };
        store.Setup(item => item.TryRecordAsync(held, ActivationPaymentStatus.Unknown, queryTimeout, It.IsAny<CancellationToken>()))
            .ReturnsAsync(held);
        store.Setup(item => item.TryRecordAsync(held, ActivationPaymentStatus.Unknown, accepted, It.IsAny<CancellationToken>()))
            .ReturnsAsync(held);
        var queryConfirmed = evidence with { IsOriginalOrderQuery = true };
        store.Setup(item => item.TryRecordAsync(held, ActivationPaymentStatus.Succeeded, queryConfirmed, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => current = paid);
        store.Setup(item => item.FindByOrderAsync(order, It.IsAny<CancellationToken>())).ReturnsAsync(() => current);
        var gateway = new Mock<IActivationPaymentGateway>(MockBehavior.Strict);
        var create = gateway.Setup(item => item.CreateAsync(held, It.IsAny<CancellationToken>()));
        if (checkoutUrl is null) create.ThrowsAsync(new TimeoutException());
        else create.ReturnsAsync(accepted with { CheckoutUrl = new Uri(checkoutUrl) });
        if (confirmByQuery)
            gateway.Setup(item => item.QueryAsync(held, It.IsAny<CancellationToken>())).ReturnsAsync(evidence);
        else
            gateway.Setup(item => item.QueryAsync(held, It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException());
        if (confirmByQuery)
        {
            sdk.Setup(item => item.Retrieve("account", tenantId, It.IsAny<ColumnSet>()))
                .Returns(new Entity("account", tenantId)
                {
                    ["new_product"] = "GoodShepherd2", ["new_istenant"] = new OptionSetValue(100000001),
                    ["new_istesttenant"] = new OptionSetValue(100000001), ["statecode"] = new OptionSetValue(0)
                });
            sdk.Setup(item => item.RetrieveMultiple(It.IsAny<QueryExpression>())).Returns((QueryBase request) =>
            {
                var query = Assert.IsType<QueryExpression>(request);
                Assert.Equal("new_slotrequest", query.EntityName);
                var key = Assert.Single(query.Criteria.Conditions, item => item.AttributeName == "new_correlationid");
                Assert.Equal(paid.Id.ToString("D"), Assert.Single(key.Values));
                return allocation is null ? new EntityCollection() : new EntityCollection([allocation]);
            });
            sdk.Setup(item => item.Create(It.IsAny<Entity>())).Returns((Entity row) =>
            {
                Assert.Null(allocation);
                Assert.Equal("new_slotrequest", row.LogicalName);
                Assert.Equal(tenantId, row.GetAttributeValue<EntityReference>("new_tenant").Id);
                Assert.Equal(paid.Id.ToString("D"), row.GetAttributeValue<string>("new_correlationid"));
                allocation = row;
                allocation["new_result"] = new OptionSetValue(100000001);
                return row.Id;
            });
        }
        await using var host = new GoodShepherd2TestHost(services =>
        {
            services.AddSingleton(review.Object);
            services.AddSingleton(manager.Object);
            services.AddSingleton(store.Object);
            services.AddSingleton(gateway.Object);
            services.AddSingleton<ActivationService>();
            services.AddSingleton(provider => new ActivationCallbackHandler(provider.GetRequiredService<ActivationService>(),
                new ActivationSlotRequest(manager.Object, provider.GetRequiredService<ExceptionDiagnostics>()),
                Mock.Of<ITenantLifecycleService>(MockBehavior.Strict),
                new TrialExpiryJob(Guid.NewGuid(), Mock.Of<IJobScheduler>(MockBehavior.Strict), NullLogger<TrialExpiryJob>.Instance),
                manager.Object, Mock.Of<IMenuSetService>(MockBehavior.Strict)));
        }, new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["ThreeProducts:Line:SpeechMessageLogin:ChannelId"] = "2012805181",
            ["GoodShepherd2:Onboarding:Activation:DirectAmountTwd"] = "499",
            ["GoodShepherd2:Onboarding:Activation:CheckoutOrigin"] = "https://sandbox.sinopac.test"
        });
        await host.InitializeAsync();
        string prefix = $"/api/onboarding/activate/{applicationId:D}/payment/";
        string path = prefix + (trial ? "trial" : "direct") + $"?amount=0.01&tenantId={Guid.NewGuid():D}";

        using var anonymous = await PostActivationAsync(host, path);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Empty(review.Invocations);
        using var otherApplicant = await PostActivationAsync(host, path, "synthetic-apply-token-b");
        Assert.Equal(HttpStatusCode.NotFound, otherApplicant.StatusCode);
        using var unsupported = await PostActivationAsync(host, prefix + "other", applicantToken);
        Assert.Equal(HttpStatusCode.BadRequest, unsupported.StatusCode);
        Assert.Empty(manager.Invocations);
        Assert.Empty(store.Invocations);

        using var response = await PostActivationAsync(host, path, applicantToken);
        using var repeated = await PostActivationAsync(host, prefix + (trial ? "direct" : "trial"), applicantToken);
        foreach (var result in new[] { response, repeated })
        {
            bool hasCheckout = releaseCheckout && ReferenceEquals(result, response);
            Assert.Equal(hasCheckout || confirmByQuery ? HttpStatusCode.OK : HttpStatusCode.Accepted, result.StatusCode);
            Assert.True(result.Headers.CacheControl?.NoStore);
            using var body = JsonDocument.Parse(await result.Content.ReadAsStringAsync());
            if (hasCheckout)
            {
                Assert.Equal(2, body.RootElement.EnumerateObject().Count());
                Assert.Equal("checkout", body.RootElement.GetProperty("status").GetString());
                Assert.Equal(checkoutUrl, body.RootElement.GetProperty("checkoutUrl").GetString());
                continue;
            }
            var property = Assert.Single(body.RootElement.EnumerateObject());
            Assert.Equal("status", property.Name);
            Assert.Equal(confirmByQuery ? "waitingForSlot" : "processing", property.Value.GetString());
        }
        string quotePath = $"/api/onboarding/activate/{applicationId:D}/quote";
        using var foreignQuote = await host.GetAsync(quotePath, bearer: true, token: "synthetic-apply-token-b");
        Assert.Equal(HttpStatusCode.NotFound, foreignQuote.StatusCode);
        using var reopened = await host.GetAsync(quotePath, bearer: true, token: applicantToken);
        Assert.Equal(HttpStatusCode.OK, reopened.StatusCode);
        Assert.True(reopened.Headers.CacheControl?.NoStore);
        using var quote = JsonDocument.Parse(await reopened.Content.ReadAsStringAsync());
        Assert.Equal(confirmByQuery ? "waitingForSlot" : "processing", quote.RootElement.GetProperty("paymentStatus").GetString());
        Assert.Equal(JsonValueKind.Null, quote.RootElement.GetProperty("trial").ValueKind);
        Assert.Equal(JsonValueKind.Null, quote.RootElement.GetProperty("direct").ValueKind);
        Assert.Equal(4, quote.RootElement.EnumerateObject().Count());
        string statusPath = $"/api/onboarding/activate/{applicationId:D}/payment-status";
        using var foreignStatus = await PostActivationAsync(host, statusPath, "synthetic-apply-token-b");
        Assert.Equal(HttpStatusCode.NotFound, foreignStatus.StatusCode);
        using var updatedStatus = await PostActivationAsync(host, statusPath, applicantToken);
        Assert.Equal(confirmByQuery ? HttpStatusCode.OK : HttpStatusCode.Accepted, updatedStatus.StatusCode);
        Assert.True(updatedStatus.Headers.CacheControl?.NoStore);
        using var statusBody = JsonDocument.Parse(await updatedStatus.Content.ReadAsStringAsync());
        var clientStatus = Assert.Single(statusBody.RootElement.EnumerateObject());
        Assert.Equal("status", clientStatus.Name);
        Assert.Equal(confirmByQuery ? "waitingForSlot" : "processing", clientStatus.Value.GetString());
        store.Verify(item => item.FindByTenantAsync(tenantId, It.IsAny<CancellationToken>()), Times.Exactly(2));
        store.Verify(item => item.GetOrCreateAsync(It.IsAny<Guid>(), It.IsAny<decimal>(), It.IsAny<string>(),
            It.IsAny<ActivationPaymentMethod>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
        if (confirmByQuery)
        {
            Assert.NotNull(allocation);
            var callback = await host.Services.GetRequiredService<ActivationCallbackHandler>()
                .HandleConfirmedAsync(evidence, CancellationToken.None);
            Assert.NotNull(callback);
            Assert.Equal(paid, callback.Payment);
            Assert.Equal(allocation.Id, callback.Slot.RequestId);
            Assert.Equal(TenantLifecycleStatus.PendingSlot, callback.LifecycleStatus);
        }
        sdk.Verify(item => item.Create(It.IsAny<Entity>()), confirmByQuery ? Times.Once() : Times.Never());
        gateway.Verify(item => item.CreateAsync(held, It.IsAny<CancellationToken>()), Times.Once);
        gateway.Verify(item => item.QueryAsync(held, It.IsAny<CancellationToken>()),
            Times.Exactly(confirmByQuery ? 1 : releaseCheckout ? 2 : 3));
        gateway.VerifyNoOtherCalls();
        Assert.Equal(confirmByQuery ? 8 : 4, released);
        await host.DisposeAsync();
        Assert.True(host.PortReleased);
    }

    /// <summary>
    /// 以真實核身與查單 API 將合成已驗拒絕或取消保存在同一原單。第二次只讀終態，非本人零查單。
    /// 嚴格替身只允許一次付款記錄，任何建單、配發或 SDK 寫入會失敗。停止後須歸還租約與動態埠。
    /// </summary>
    [Theory]
    [InlineData(ActivationPaymentStatus.Failed, "declined", "synthetic-known-rejection")]
    [InlineData(ActivationPaymentStatus.Cancelled, "cancelled", null)]
    public async Task ActivationStatus_HostLocal_VerifiedTerminalOutcomeIsReadBackWithoutNewOrder(
        ActivationPaymentStatus terminal, string expectedStatus, string? rejectionCode)
    {
        Guid applicationId = Guid.NewGuid();
        Guid tenantId = Guid.NewGuid();
        Guid intentId = Guid.NewGuid();
        var original = new ActivationIntent(intentId, tenantId, intentId.ToString("N"), 499m, "TWD",
            ActivationPaymentStatus.Unknown, "1", ActivationPaymentMethod.DirectPayment);
        var saved = original with { Status = terminal, Version = "2" };
        var evidence = new ActivationPaymentEvidence(true, original.OrderNumber, original.Amount, original.Currency,
            terminal, rejectionCode is not null, ProviderStatus: "synthetic-" + expectedStatus, ProviderCode: rejectionCode,
            ProviderMessage: "Synthetic evidence retained only by the test store.");
        var review = new Mock<IReviewStore>(MockBehavior.Strict);
        review.Setup(item => item.FindByIdAsync("GoodShepherd2", applicationId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Application(applicationId, Guid.NewGuid(), ApplicationStatus.Approved));
        var lookup = new EntityReference("new_tenantapplication", applicationId);
        var account = new Entity("account", tenantId)
        {
            ["new_applicationid"] = lookup, ["new_product"] = "GoodShepherd2",
            ["new_istenant"] = new OptionSetValue(100000001), ["new_istesttenant"] = new OptionSetValue(100000001),
            ["statecode"] = new OptionSetValue(0)
        };
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(item => item.Execute(It.Is<RetrieveRequest>(request =>
                request.Target.KeyAttributes.ContainsKey("new_applicationid") &&
                Equals(request.Target.KeyAttributes["new_applicationid"], lookup))))
            .Returns(new RetrieveResponse { Results = { ["Entity"] = account } });
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(item => item.Service).Returns(sdk.Object);
        lease.Setup(item => item.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(item => item.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);
        var gateway = new Mock<IActivationPaymentGateway>(MockBehavior.Strict);
        gateway.Setup(item => item.QueryAsync(original, It.IsAny<CancellationToken>())).ReturnsAsync(evidence);
        var store = new Mock<IActivationIntentStore>(MockBehavior.Strict);
        ActivationIntent current = original;
        store.Setup(item => item.FindByTenantAsync(tenantId, It.IsAny<CancellationToken>())).ReturnsAsync(() => current);
        var recorded = evidence with { IsOriginalOrderQuery = true };
        store.Setup(item => item.TryRecordAsync(original, terminal, recorded, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => current = saved);

        await using var host = new GoodShepherd2TestHost(services =>
        {
            services.AddSingleton(review.Object);
            services.AddSingleton(manager.Object);
            services.AddSingleton(store.Object);
            services.AddSingleton(gateway.Object);
            services.AddSingleton<ActivationService>();
        }, new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["ThreeProducts:Line:SpeechMessageLogin:ChannelId"] = "2012805181"
        });
        await host.InitializeAsync();
        string path = $"/api/onboarding/activate/{applicationId:D}/payment-status";
        using var foreign = await PostActivationAsync(host, path, "synthetic-apply-token-b");
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Empty(gateway.Invocations);
        Assert.Empty(store.Invocations);
        Assert.Empty(manager.Invocations);

        for (int attempt = 0; attempt < 2; attempt++)
        {
            using var response = await PostActivationAsync(host, path, "synthetic-apply-token-a");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var status = Assert.Single(body.RootElement.EnumerateObject());
            Assert.Equal("status", status.Name);
            Assert.Equal(expectedStatus, status.Value.GetString());
        }

        Assert.Equal(saved, current);
        gateway.Verify(item => item.QueryAsync(original, It.IsAny<CancellationToken>()), Times.Once);
        gateway.VerifyNoOtherCalls();
        store.Verify(item => item.TryRecordAsync(original, terminal, recorded, It.IsAny<CancellationToken>()), Times.Once);
        store.Verify(item => item.FindByTenantAsync(tenantId, It.IsAny<CancellationToken>()), Times.Exactly(2));
        store.VerifyNoOtherCalls();
        lease.Verify(item => item.Dispose(), Times.Exactly(2));
        await host.DisposeAsync();
        Assert.True(host.HostStopped);
        Assert.True(host.PortReleased);
        Assert.False(Directory.Exists(host.ContentRootPath));
    }

    /// <summary>以真實核身、正式案件 Lookup 及固定報價進入綁卡流程，外人不得借用其他教會的銀行頁。</summary>
    [Fact]
    public async Task ActivationSubmit_AuthorizedTrialUsesStageFlowAndOnlyReleasesFirstCheckout()
    {
        var applicationId = Guid.NewGuid();
        var intentId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var stage = new TrialStartStore(new ActivationIntent(intentId, tenantId, intentId.ToString("N"), 1m,
            "TWD", ActivationPaymentStatus.Pending, "1", ActivationPaymentMethod.TrialCardBinding)
                { TrialStage = TrialSubmissionStage.NotSubmitted });
        var review = new Mock<IReviewStore>(MockBehavior.Strict);
        review.Setup(x => x.FindByIdAsync("GoodShepherd2", applicationId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Application(applicationId, Guid.NewGuid(), ApplicationStatus.Approved));
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        var applicationRef = new EntityReference("new_tenantapplication", applicationId);
        var account = new Entity("account", tenantId)
        {
            ["new_applicationid"] = applicationRef, ["new_product"] = "GoodShepherd2",
            ["new_istenant"] = new OptionSetValue(100000001), ["new_istesttenant"] = new OptionSetValue(100000001),
            ["statecode"] = new OptionSetValue(0)
        };
        sdk.Setup(x => x.Execute(It.Is<RetrieveRequest>(r => r.Target.KeyAttributes["new_applicationid"].Equals(applicationRef))))
            .Returns(new RetrieveResponse { Results = { ["Entity"] = account } });
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(x => x.Service).Returns(sdk.Object);
        lease.Setup(x => x.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(x => x.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);
        var bank = new Mock<IPaymentGateway>(MockBehavior.Strict);
        bank.Setup(x => x.CreateCardBindAsync(It.Is<CardBindRequest>(r => r.BindNo == intentId.ToString("N")),
            It.IsAny<CancellationToken>())).ReturnsAsync(new CardBindResult
            {
                Status = PaymentStatus.Pending, BindNo = intentId.ToString("N"), PaymentPageUrl = "https://sandbox.sinopac.test/bind"
            });
        await using var host = new GoodShepherd2TestHost(services =>
        {
            services.AddSingleton(review.Object);
            services.AddSingleton(manager.Object);
            services.RemoveAll<ILinePushGateway>();
            var directory = new Mock<IChannelDirectorySource>(MockBehavior.Strict);
            var directoryLease = new Mock<IChannelDirectorySourceLease>(MockBehavior.Strict);
            directoryLease.Setup(x => x.ReadAsync(It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(Array.Empty<ChannelDirectoryRecord>());
            directoryLease.Setup(x => x.DisposeAsync()).Returns(ValueTask.CompletedTask);
            directory.SetupGet(x => x.OrganizationId).Returns(D365TenantApplicationAccountLookup.TestOrganizationId);
            directory.SetupGet(x => x.Product).Returns("GoodShepherd2");
            directory.Setup(x => x.OpenAsync(It.IsAny<CancellationToken>()))
                .Returns(() => ValueTask.FromResult(directoryLease.Object));
            services.AddSingleton(directory.Object);
            services.AddSingleton<IActivationTrialStageStore>(stage);
            services.AddSingleton<IActivationBankQueryCapacity>(_ => new OfflineActivationBankQueryCapacity(2));
            services.AddSingleton(bank.Object);
        }, new Dictionary<string, string?>
        {
            ["ThreeProducts:Line:SpeechMessageLogin:ChannelId"] = "2012805181",
            ["Channels:OrganizationId"] = D365TenantApplicationAccountLookup.TestOrganizationId.ToString("D"),
            ["LineChannels:TokenKey"] = Convert.ToBase64String(new byte[64]),
            ["GoodShepherd2:Onboarding:Activation:CheckoutOrigin"] = "https://sandbox.sinopac.test/",
            ["GoodShepherd2:Onboarding:CardReturn:Profile"] = "synthetic-trial",
            ["GoodShepherd2:Onboarding:CardReturn:TrialReturnUrl"] = "https://gs2-test.speechmessage.com.tw" + ActivationCardReturn.Route,
            ["GoodShepherd2:Onboarding:CardReturn:RequestsPerMinute"] = "4",
            ["GoodShepherd2:Onboarding:CardReturn:ConcurrentQueries"] = "2",
            ["GoodShepherd2:Onboarding:CardReturn:TimeoutMilliseconds"] = "2000",
            ["Payment:Profiles:synthetic-trial:Provider"] = "Sinopac",
            ["Payment:Profiles:synthetic-trial:Environment"] = "Sandbox",
            ["Payment:Profiles:synthetic-trial:Credentials:ShopNo"] = "synthetic-shop",
            ["Payment:Profiles:synthetic-trial:Endpoints:ApiBaseUrl"] = "https://sandbox.sinopac.com/QPay.WebAPI/api/"
        });
        await host.InitializeAsync();

        string path = $"/api/onboarding/activate/{applicationId:D}/payment/trial";
        using var denied = await PostActivationAsync(host, path, "synthetic-apply-token-b");
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        Assert.Empty(manager.Invocations);
        using var first = await PostActivationAsync(host, path, "synthetic-apply-token-a");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.True(first.Headers.CacheControl?.NoStore);
        using var body = JsonDocument.Parse(await first.Content.ReadAsStringAsync());
        Assert.Equal("https://sandbox.sinopac.test/bind", body.RootElement.GetProperty("checkoutUrl").GetString());
        using var repeated = await PostActivationAsync(host, path, "synthetic-apply-token-a");
        Assert.Equal(HttpStatusCode.Accepted, repeated.StatusCode);
        Assert.DoesNotContain("checkoutUrl", await repeated.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Single(bank.Invocations);
        lease.Verify(x => x.Dispose(), Times.Exactly(2));
    }

    /// <summary>保存這個案例唯一原意圖，真實 Host 連續呼叫後只能保留一次。沒有網路或背景資源。</summary>
    private sealed class TrialStartStore(ActivationIntent current) : IActivationTrialStageStore
    {
        /// <summary>固定同一教會及伺服器報價，回傳現有試用階段。</summary>
        public Task<ActivationIntent> GetOrCreateAsync(Guid tenantId, decimal amount, string currency,
            ActivationPaymentMethod method, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal((current.TenantId, current.Amount, current.Currency, current.Method), (tenantId, amount, currency, method));
            return Task.FromResult(current);
        }

        /// <summary>只接受第一次綁卡保留，案件的付款狀態維持未知。</summary>
        public Task<ActivationIntent?> TryAdvanceTrialStageAsync(ActivationIntent expected, TrialSubmissionStage stage,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal(current, expected);
            Assert.Equal(TrialSubmissionStage.BindingReserved, stage);
            current = expected with { Status = ActivationPaymentStatus.Unknown, TrialStage = stage, Version = "2" };
            return Task.FromResult<ActivationIntent?>(current);
        }

        /// <summary>此案例無銀行回跳，試用開啟不應查其他訂單。</summary>
        public Task<ActivationIntent?> FindByOrderAsync(string order, CancellationToken ct) =>
            throw new InvalidOperationException("Unexpected order lookup.");

        /// <summary>此案例只建立綁卡頁，不記錄任何付款證據。</summary>
        public Task<ActivationIntent?> TryRecordAsync(ActivationIntent expected, ActivationPaymentStatus status,
            ActivationPaymentEvidence? evidence, CancellationToken ct) =>
            throw new InvalidOperationException("Unexpected payment write.");
    }

    /// <summary>以真實 HTTP 測試付款入口，只替換核發權杖與後端資源。</summary>
    private static async Task<HttpResponseMessage> PostActivationAsync(GoodShepherd2TestHost host, string path, string? token = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await host.SendAsync(request);
    }

    /// <summary>建立已核准或待審的合成案件；申請人與營運人員皆由測試指定的固定權威資料提供。</summary>
    private static TenantApplication Application(Guid applicationId, Guid reviewer, ApplicationStatus status)
    {
        var submittedAt = new DateTime(2026, 12, 4, 2, 0, 0, DateTimeKind.Utc);
        const string caseNumber = "GS2-TEST-ACTIVATION";
        const string taxId = "12345678";
        bool approved = status == ApplicationStatus.Approved;
        return new TenantApplication(applicationId, "GoodShepherd2", Guid.NewGuid(), caseNumber, "合成教會", null, null,
            taxId, null, "合成申請人", "0000000000", null, "synthetic-a", status,
            new VerificationChecklist(approved, approved, approved), new ApplicationConsent("v1", submittedAt),
            OpenGuard.Create(status, caseNumber, taxId, null), "1", approved ? reviewer : null,
            approved ? new DateTimeOffset(submittedAt.AddHours(1)) : null, reviewVersion: 1);
    }

    /// <summary>同教會的兩個隔離主機使用自己的資料與假付款結果，未知時維持原訂單。</summary>
    [Fact]
    public async Task Activation_SequentialHosts_IsolatePaymentIntentAndReleaseResources()
    {
        Guid tenantId = Guid.NewGuid();
        const ActivationPaymentMethod trial = ActivationPaymentMethod.TrialCardBinding;
        const ActivationPaymentMethod direct = ActivationPaymentMethod.DirectPayment;
        await using var pendingHost = CreateHost(tenantId, "order-a", ActivationPaymentStatus.Unknown, trial, out var pendingGateway);
        await using var successfulHost = CreateHost(tenantId, "order-b", ActivationPaymentStatus.Succeeded, direct, out var successfulGateway);
        await AssertHostResultAsync(pendingHost, tenantId, ActivationPaymentStatus.Unknown, trial, "order-a", "order-b");
        await AssertHostResultAsync(successfulHost, tenantId, ActivationPaymentStatus.Succeeded, direct, "order-b", "order-a");
        pendingGateway.Verify(g => g.QueryAsync(It.Is<ActivationIntent>(x => x.OrderNumber == "order-a" && x.Method == trial),
            CancellationToken.None), Times.Once);
        successfulGateway.Verify(g => g.QueryAsync(It.Is<ActivationIntent>(x => x.OrderNumber == "order-b" && x.Method == direct),
            CancellationToken.None), Times.Once);
        pendingGateway.VerifyNoOtherCalls();
        successfulGateway.VerifyNoOtherCalls();
    }

    /// <summary>透過真實 Program 查付款及套用合成回呼，再確認主機停止、動態埠可重綁且暫存根已刪除。</summary>
    private static async Task AssertHostResultAsync(GoodShepherd2TestHost host, Guid tenant, ActivationPaymentStatus expected,
        ActivationPaymentMethod method, string ownOrder, string otherOrder)
    {
        await host.InitializeAsync();
        var activation = host.Services.GetRequiredService<ActivationService>();
        Assert.Equal(expected, await activation.ProcessAsync(tenant, 1m, "TWD", method, CancellationToken.None));
        var foreign = new ActivationPaymentEvidence(true, otherOrder, 1m, "TWD", ActivationPaymentStatus.Succeeded, false);
        Assert.Null(await activation.RecordConfirmedPaymentAsync(foreign, CancellationToken.None));
        var confirmed = await activation.RecordConfirmedPaymentAsync(foreign with { OrderNumber = ownOrder }, CancellationToken.None);
        Assert.NotNull(confirmed);
        Assert.Equal(tenant, confirmed.TenantId);
        Assert.Equal(ownOrder, confirmed.OrderNumber);
        Assert.Equal(method, confirmed.Method);
        Assert.Equal(ActivationPaymentStatus.Succeeded, confirmed.Status);
        await host.DisposeAsync();
        Assert.True(host.HostStopped);
        Assert.True(host.PortReleased);
        Assert.False(Directory.Exists(host.ContentRootPath));
    }

    /// <summary>只匯入指定教會及訂單的合成未知意圖，並回傳該主機自己設定的查詢結果。</summary>
    private static GoodShepherd2TestHost CreateHost(Guid tenant, string order, ActivationPaymentStatus status, ActivationPaymentMethod method,
        out Mock<IActivationPaymentGateway> gateway)
    {
        var ownedGateway = new Mock<IActivationPaymentGateway>(MockBehavior.Strict);
        gateway = ownedGateway;
        var store = new Mock<IActivationIntentStore>(MockBehavior.Strict);
        var intent = new ActivationIntent(Guid.NewGuid(), tenant, order, 1m, "TWD", ActivationPaymentStatus.Unknown, "1", method);
        ActivationIntent current = intent;
        var result = new ActivationPaymentEvidence(true, order, 1m, "TWD", status, false);
        store.Setup(s => s.GetOrCreateAsync(tenant, 1m, "TWD", method, CancellationToken.None)).ReturnsAsync(intent);
        store.Setup(s => s.FindByOrderAsync(It.IsAny<string>(), CancellationToken.None))
            .ReturnsAsync((string requestedOrder, CancellationToken _) => requestedOrder == order ? current : null);
        var recordedQuery = result with { IsOriginalOrderQuery = true };
        store.Setup(s => s.TryRecordAsync(intent, status, recordedQuery, CancellationToken.None))
            .ReturnsAsync(() => current = intent with { Status = status, Version = "2" });
        if (status == ActivationPaymentStatus.Unknown)
        {
            var confirmed = result with { Status = ActivationPaymentStatus.Succeeded };
            store.Setup(s => s.TryRecordAsync(It.Is<ActivationIntent>(row => row.Version == "2" && row.OrderNumber == order),
                    ActivationPaymentStatus.Succeeded, confirmed, CancellationToken.None))
                .ReturnsAsync(() => current = current with { Status = ActivationPaymentStatus.Succeeded, Version = "3" });
        }
        ownedGateway.Setup(g => g.QueryAsync(intent, CancellationToken.None)).ReturnsAsync(result);
        return new GoodShepherd2TestHost(services =>
        {
            services.AddSingleton(store.Object);
            services.AddSingleton(ownedGateway.Object);
            services.AddSingleton<ActivationService>();
        });
    }
}
