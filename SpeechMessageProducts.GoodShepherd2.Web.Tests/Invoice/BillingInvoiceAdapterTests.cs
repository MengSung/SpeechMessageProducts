/*
檔案整體說明
目的與定位：以合成交易及記憶體替身保護好牧人 G4-5 發票交接的原帳期與原賣方隔離。
主要功能與流程：注入異租戶付款、正式賣方與未知狀態，驗證權威拒絕、共通服務建立及原通道號唯讀查回。
使用邊界與維護：每案獨有嚴格替身，實際共通開立服務僅將不可變意圖交給替身。案例結束即釋放引用，
無連線、常駐工作或個人資料。結果只涵蓋離線配接，不代表 SQL、E0、D365 或平台已完成驗收。
*/
using Moq;
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Models;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.InvoiceBridge;
using SpeechMessageProducts.GoodShepherd2.Web.Billing;
using SpeechMessageProducts.GoodShepherd2.Web.Invoice;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Invoice;

/// <summary>每次測試以獨立的組織內合成帳期執行，額外寫入或跨租戶查詢會由嚴格替身立即拒絕。</summary>
public sealed class BillingInvoiceAdapterTests
{
    private readonly SchedulingOptions deployment = new("GoodShepherd2",
        D365BillingInvoiceStatusSchemaCapability.GoodsShepherd20Organization,
        "Server=unused;Database=Synthetic;Integrated Security=true");
    private readonly Mock<IBillingInvoiceOrigin> origin = new(MockBehavior.Strict);
    private readonly Mock<IInvoiceStore> store = new(MockBehavior.Strict);

    /// <summary>即使原事件識別正確，讀到異教會資料時必須停止，且不得以異教會資料查 outbox。</summary>
    [Fact]
    public async Task AuthorityRejectsDifferentTenantBeforeOutbox()
    {
        var binding = CreateBinding();
        var intent = binding.Intent;
        var tenant = Guid.NewGuid();
        var eventId = Guid.NewGuid();
        var outbox = new Mock<IBillingPaidEventOutbox>(MockBehavior.Strict);
        origin.Setup(x => x.ReadPaymentAsync(deployment.OrganizationId, tenant, eventId, intent.BillId, default))
            .ReturnsAsync(new BillingInvoicePayment(intent.Source, eventId, intent.BillId, intent.SellerId, true,
                intent.MerchantId, intent.BillingOrderNumber, intent.Amount, intent.Currency, true,
                new BillingPaymentEvidence(intent.Source.TenantId, intent.MerchantId, intent.BillingOrderNumber,
                    intent.Amount, intent.Currency, DateTimeOffset.UnixEpoch, true, true)));
        var authority = new BillingInvoiceAuthority(deployment, origin.Object, outbox.Object);
        Assert.Null(await authority.ReadAsync(deployment.OrganizationId, tenant, eventId, intent.BillId, default));
        outbox.VerifyNoOtherCalls();
    }

    /// <summary>注入正式平台賣方或同帳期改綁的候選，即使已取得權威回應仍不得建立意圖。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WrongSellerDoesNotInsert(bool production)
    {
        var binding = CreateBinding();
        var seller = production ? binding.Seller with { Environment = InvoicingEnvironment.Production }
            : binding.Seller with { Scope = binding.Seller.Scope with { SellerId = Guid.NewGuid() } };
        origin.Setup(x => x.PinAsync(binding.Intent, default)).ReturnsAsync(binding with { Seller = seller });
        var ledger = new BillingInvoiceLedger(deployment, origin.Object, store.Object);
        await Assert.ThrowsAsync<InvalidOperationException>(() => ledger.CreateOrReadAsync(binding.Intent, default));
        store.VerifyNoOtherCalls();
    }

    /// <summary>以真正共通服務產生通道號，模擬提交後結果未知，再讀原發票時須保留號碼與大端序版次且只建立一次。</summary>
    [Fact]
    public async Task UnknownReusesOriginalInvoiceWithoutAnotherInsert()
    {
        var binding = CreateBinding();
        var scope = binding.Seller.Scope;
        origin.Setup(x => x.PinAsync(binding.Intent, default)).ReturnsAsync(binding);
        store.Setup(x => x.InsertIssueOrReadAsync(scope, It.IsAny<IssueIntent>(), default))
            .Returns((SellerScope _, IssueIntent issue, CancellationToken _) =>
            {
                var saved = issue.Invoice with { State = InvoiceState.Unknown, Version = [0, 0, 0, 0, 0, 0, 1, 0] };
                origin.Setup(x => x.FindAsync(binding.Intent.Source, default))
                    .ReturnsAsync(binding with { InvoiceId = saved.InvoiceId });
                store.Setup(x => x.FindAsync(scope, saved.InvoiceId, default)).ReturnsAsync(saved);
                return Task.FromResult(saved);
            });
        var ledger = new BillingInvoiceLedger(deployment, origin.Object, store.Object);
        var snapshot = await ledger.CreateOrReadAsync(binding.Intent, default);
        Assert.Equal(BillingInvoiceState.Unknown, snapshot.State);
        Assert.Equal(256UL, snapshot.Revision);
        Assert.Equal(snapshot, await ledger.ReadOriginalAsync(snapshot, default));
        Assert.Equal(snapshot, await ledger.FindBySourceAsync(binding.Intent.Source, default));
        store.Verify(x => x.InsertIssueOrReadAsync(scope, It.IsAny<IssueIntent>(), default), Times.Once);
    }

    /// <summary>以每案新識別建立已固定平台賣方與對應買方明細，保留完整三段帳期來源。</summary>
    private BillingInvoiceBinding CreateBinding()
    {
        var source = new BillingInvoiceSource(deployment.OrganizationId, Guid.NewGuid(), Guid.NewGuid());
        var intent = new BillingInvoiceIntent(source, Guid.NewGuid(), Guid.NewGuid(), "merchant", "order", 120, "TWD");
        var seller = new SellerProfile(new SellerScope(intent.SellerId, "GS", SellerKind.Platform, null),
            "12345678", "合成賣方", "test", IssueMode.Managed, InvoicingEnvironment.Test, 1, false);
        var request = new IssueRequest(BillingInvoiceSource.SourceKind, source.SourceId,
            new BuyerInfo(CarrierChoice.Paper, PrintRequested: true), [new InvoiceLine(1, "服務", 1, 120, 120)], 120);
        return new BillingInvoiceBinding(intent, seller, request, null);
    }
}
