/*
檔案整體說明
目的與定位：G4-5 Host 組合及財政部正式端點拒絕的離線驗收。
主要功能與流程：以合成記憶體設定呼叫真正組合方法，逐一注入正式端點的等價 DNS、非 TLS、
URL 帶入本機識別、缺 E0 與無權威擁有者，核對啟動拒絕及停用時沒有服務註冊。
使用邊界與維護：每案獨立 Web builder，清除外部設定載入；不 Build/Start，不連 D365、SQL 或財政部，
不讀使用者秘密，沒有常駐資源。證據限定組合根，不代表任何實機開立或 E0 回執。
*/
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Billing;
using SpeechMessageProducts.GoodShepherd.Core.InvoiceBridge;
using SpeechMessageProducts.GoodShepherd2.Web.Invoice;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Invoice;

/// <summary>確認正式平台在功能停用時亦不接受，缺測試授權時禁止啟用開立接點。</summary>
public sealed class InvoiceHostingTests
{
    /// <summary>兩個正式主機與 TLS、URL 認證及代理式位置異常均在建立服務前拒絕。</summary>
    [Theory]
    [InlineData("https://www-vc.einvoice.nat.gov.tw")]
    [InlineData("https://EINVOICE.NAT.GOV.TW./")]
    [InlineData("http://test-issuer.invalid/")]
    [InlineData("https://caller@test-issuer.invalid/")]
    [InlineData("https://test-issuer.invalid:9443/")]
    [InlineData("https://test-issuer.invalid/?mode=live")]
    public void Invoice_ProductionEndpoint_Refused(string endpoint)
    {
        var builder = Builder(new Dictionary<string, string?>
        {
            ["Invoicing:GoodShepherd2:Enabled"] = "false",
            ["Invoicing:GoodShepherd2:TestEndpoint"] = endpoint
        });
        Assert.Throws<InvalidOperationException>(() => InvoiceHosting.Add(builder));
        Assert.DoesNotContain(builder.Services, item => item.ServiceType == typeof(InvoiceIssueHandler));
    }

    /// <summary>核定文檔的 E0 與字軌守門不能缺省，跳過空權威服務也不能新開意圖。</summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Invoice_CannotEnableWithoutAllTestOwners(bool e0, bool testNumberRangesOnly)
    {
        var builder = Builder(new Dictionary<string, string?>
        {
            ["Invoicing:GoodShepherd2:Enabled"] = "true",
            ["Invoicing:GoodShepherd2:TestEndpoint"] = "https://test-issuer.invalid/",
            ["Invoicing:GoodShepherd2:E0Verified"] = e0.ToString(),
            ["Invoicing:GoodShepherd2:TestNumberRangesOnly"] = testNumberRangesOnly.ToString()
        });
        Assert.Throws<InvalidOperationException>(() => InvoiceHosting.Add(builder));
        Assert.DoesNotContain(builder.Services, item => item.ServiceType == typeof(InvoiceIssueHandler));
    }

    /// <summary>未啟用的普通測試 Host 沒有會消耗原付款意圖的發票橋。</summary>
    [Fact]
    public void Invoice_DisabledDoesNotCreateInvoiceHandler()
    {
        var builder = Builder([]);
        InvoiceHosting.Add(builder);
        Assert.DoesNotContain(builder.Services, item => item.ServiceType == typeof(InvoiceIssueHandler));
        Assert.DoesNotContain(builder.Services, item => item.ServiceType == typeof(BillingPaidEventConsumer));
    }

    /// <summary>測試平台與三個權威 owner 齊備時，Host 必須解析已付款事件消費入口。</summary>
    [Fact]
    public async Task Invoice_RegistersBillingPaidEventConsumerWhenAllOwnersAreAvailable()
    {
        var organization = Guid.NewGuid();
        var tenant = Guid.NewGuid();
        var eventId = Guid.NewGuid();
        var billId = Guid.NewGuid();
        var sellerId = Guid.NewGuid();
        var billingPeriodId = Guid.NewGuid();
        var paidAt = new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
        var source = new BillingInvoiceSource(organization, tenant, billingPeriodId);
        const string merchantId = "synthetic-merchant";
        const string orderNumber = "synthetic-order-001";
        const decimal amount = 1250m;
        var payment = new BillingInvoicePayment(source, eventId, billId, sellerId, true, merchantId,
            orderNumber, amount, "TWD", true,
            new BillingPaymentEvidence(tenant, merchantId, orderNumber, amount, "TWD", paidAt, true, true));
        var intent = new BillingInvoiceIntent(source, sellerId, billId, merchantId, orderNumber, amount, "TWD");
        var snapshot = new InvoiceIssueSnapshot(intent, Guid.NewGuid(), "synthetic-channel-order",
            BillingInvoiceState.Pending, 1);
        var authority = new Mock<IBillingInvoiceAuthority>(MockBehavior.Strict);
        authority.Setup(owner => owner.ReadAsync(organization, tenant, eventId, billId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(payment);
        var ledger = new Mock<IBillingInvoiceLedger>(MockBehavior.Strict);
        ledger.Setup(owner => owner.FindBySourceAsync(source, It.IsAny<CancellationToken>())).ReturnsAsync(snapshot);
        var status = new Mock<IBillingInvoiceStatusStore>(MockBehavior.Strict);
        status.Setup(owner => owner.ApplyAsync(It.IsAny<BillingInvoiceStatusUpdate>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        var builder = Builder(new Dictionary<string, string?>
        {
            ["Invoicing:GoodShepherd2:Enabled"] = "true",
            ["Invoicing:GoodShepherd2:TestEndpoint"] = "https://test-issuer.invalid/",
            ["Invoicing:GoodShepherd2:E0Verified"] = "true",
            ["Invoicing:GoodShepherd2:TestNumberRangesOnly"] = "true"
        });
        builder.Services.AddSingleton(new SchedulingOptions("GoodShepherd2", organization,
            "Server=unused;Database=Synthetic;Integrated Security=true"));
        builder.Services.AddSingleton(authority.Object);
        builder.Services.AddSingleton(ledger.Object);
        builder.Services.AddSingleton(status.Object);

        LaneBComposition.AddLaneB(builder);

        using var provider = builder.Services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var consumer = scope.ServiceProvider.GetRequiredService<BillingPaidEventConsumer>();
        var publisherConsumer = scope.ServiceProvider.GetRequiredService<
            SpeechMessageProducts.GoodShepherd2.Web.Billing.BillingPaidEventConsumer>();
        Assert.IsType<InvoiceIssueHandler>(scope.ServiceProvider.GetRequiredService<InvoiceIssueHandler>());

        var result = await publisherConsumer(new BillingPaidEvent(eventId, tenant, billId, orderNumber,
            amount, "TWD", paidAt), CancellationToken.None);

        Assert.Equal(InvoiceBridgeResult.HandedOff, result);
        Assert.IsType<BillingPaidEventConsumer>(consumer);
        authority.Verify(owner => owner.ReadAsync(organization, tenant, eventId, billId,
            It.IsAny<CancellationToken>()), Times.Once);
        ledger.Verify(owner => owner.FindBySourceAsync(source, It.IsAny<CancellationToken>()), Times.Once);
        status.Verify(owner => owner.ApplyAsync(It.Is<BillingInvoiceStatusUpdate>(update =>
            update.Source == source && update.SellerId == sellerId && update.InvoiceId == snapshot.InvoiceId &&
            update.State == BillingInvoiceState.Pending && update.Revision == 1 && update.InvoiceNumber == null),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>每案擁有無外部設定的 builder，沒有啟動實際主機或裝載秘密。</summary>
    private static WebApplicationBuilder Builder(Dictionary<string, string?> settings)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(settings);
        return builder;
    }
}
