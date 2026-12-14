/*
檔案整體說明
目的與定位：好牧人 G4-5 依帳務權威讀回、原同交易事件與已固定平台賣方，配接共通開立服務。
主要功能與流程：按組織、教會、原帳單與事件重驗付款，再由持久來源固定賣方與明細。共通服務持久化後
按同賣方正式主鍵讀回原通道號及 SQL 版次，遇到不明只准唯讀，禁止換賣方重送或自行補造買方。
使用邊界與維護：呼叫只借用本次不可變資料到等待完成。每次建立短命固定賣方解析器，無共享資料或背景工作。
連線、交易與排空由注入的資料端負責。取消與異常向原事件傳回，離線以嚴格替身驗證隔離與重播。
*/
using System.Buffers.Binary;
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Models;
using SpeechMessage.Invoicing.Services;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Billing;
using SpeechMessageProducts.GoodShepherd.Core.InvoiceBridge;
using SpeechMessageProducts.GoodShepherd2.Web.Billing;

namespace SpeechMessageProducts.GoodShepherd2.Web.Invoice;

/// <summary>已核驗帳期與共通來源的不可變關聯。買方及賣方只在本次作業中借用，診斷禁止展開。</summary>
internal sealed record BillingInvoiceBinding(BillingInvoiceIntent Intent, SellerProfile Seller, IssueRequest Request, Guid? InvoiceId)
{
    /// <summary>避免預設文字化輸出付款、買方及賣方資訊。</summary>
    public override string ToString() => nameof(BillingInvoiceBinding);
}

/// <summary>只有可證明原付款同交易、權威買方明細與跨程序唯一賣方的 Host 才能提供此來源。</summary>
internal interface IBillingInvoiceOrigin
{
    /// <summary>依四鍵查已提交付款與驗簽入帳回執，禁止從回跳或通知補值。</summary>
    Task<BillingInvoicePayment?> ReadPaymentAsync(Guid organizationId, Guid tenantId, Guid eventId, Guid billId, CancellationToken cancellationToken);

    /// <summary>在授權範圍查原帳期及共通來源唯一索引，僅確定不存在可回空，查詢不明必須拋錯。</summary>
    Task<BillingInvoiceBinding?> FindAsync(BillingInvoiceSource source, CancellationToken cancellationToken);

    /// <summary>重驗原入帳與 E0 測試字軌後，依資料庫唯一帳期原子固定賣方、買方及明細，再查共通來源。競爭時回原值。</summary>
    Task<BillingInvoiceBinding> PinAsync(BillingInvoiceIntent intent, CancellationToken cancellationToken);
}

/// <summary>逐筆核對權威付款與線 A 原 outbox。原事件仍由 publisher 負責確認，讀取不更改投遞狀態。</summary>
internal sealed class BillingInvoiceAuthority(SchedulingOptions deployment, IBillingInvoiceOrigin origin,
    IBillingPaidEventOutbox outbox) : IBillingInvoiceAuthority
{
    /// <summary>只讀取固定部署中完整四鍵相符的交易，驗簽與入帳證據缺漏時保留原事件。</summary>
    public async Task<BillingInvoicePayment?> ReadAsync(Guid organizationId, Guid tenantId, Guid eventId,
        Guid billId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (deployment.Product != "GoodShepherd2" || deployment.OrganizationId != organizationId ||
            organizationId != D365BillingInvoiceStatusSchemaCapability.GoodsShepherd20Organization ||
            tenantId == Guid.Empty || eventId == Guid.Empty || billId == Guid.Empty)
            return null;
        var payment = await origin.ReadPaymentAsync(organizationId, tenantId, eventId, billId, cancellationToken).ConfigureAwait(false);
        if (payment is not { IsCommitted: true, IsTestSeller: true } || payment.Source.OrganizationId != organizationId ||
            payment.Source.TenantId != tenantId || payment.EventId != eventId || payment.BillId != billId ||
            payment.Evidence is not { IsVerified: true, IsSettled: true } evidence || evidence.TenantId != tenantId ||
            evidence.MerchantId != payment.MerchantId || evidence.OrderNumber != payment.OrderNumber ||
            evidence.Amount != payment.Amount || evidence.Currency != payment.Currency || evidence.PaidAtUtc.Offset != TimeSpan.Zero)
            return null;
        var expected = new BillingPaidEvent(eventId, tenantId, billId, payment.OrderNumber, payment.Amount,
            payment.Currency, evidence.PaidAtUtc);
        var entry = await outbox.ReadAsync(expected, cancellationToken).ConfigureAwait(false);
        return entry?.Message == expected ? payment : null;
    }
}

/// <summary>接入共通服務與交易儲存，僅接受固定測試平台賣方。SQL 唯一來源索引負責同賣方併行收斂。</summary>
internal sealed class BillingInvoiceLedger(SchedulingOptions deployment, IBillingInvoiceOrigin origin,
    IInvoiceStore store) : IBillingInvoiceLedger
{
    /// <summary>按帳期讀既有意圖，無法確認已知主鍵時阻止回到建立分支。</summary>
    public async Task<InvoiceIssueSnapshot?> FindBySourceAsync(BillingInvoiceSource source, CancellationToken cancellationToken)
    {
        Guard(source, cancellationToken);
        var binding = await origin.FindAsync(source, cancellationToken).ConfigureAwait(false);
        if (binding is null) return null;
        Validate(binding, source);
        return binding.InvoiceId is Guid id ? await ReadAsync(binding, id, cancellationToken).ConfigureAwait(false) : null;
    }

    /// <summary>先以持久帳期固定唯一賣方及明細，才允許共通服務建立原意圖。提交失聯交由原事件重查。</summary>
    public async Task<InvoiceIssueSnapshot> CreateOrReadAsync(BillingInvoiceIntent intent, CancellationToken cancellationToken)
    {
        Guard(intent.Source, cancellationToken);
        var binding = await origin.PinAsync(intent, cancellationToken).ConfigureAwait(false);
        Validate(binding, intent.Source);
        if (binding.Intent != intent) throw Conflict();
        if (binding.InvoiceId is Guid id) return await ReadAsync(binding, id, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var seller = new PinnedSeller(binding.Seller);
        var service = new InvoicingService(seller, seller, store, TimeProvider.System);
        var result = await service.RequestIssueAsync(binding.Request, cancellationToken).ConfigureAwait(false);
        var saved = await ReadAsync(binding, result.InvoiceId ?? throw Conflict(), cancellationToken).ConfigureAwait(false);
        return saved.ChannelOrderNumber == result.ChannelOrderNo ? saved : throw Conflict();
    }

    /// <summary>未知結果只重讀相同帳期，已知識別或通道號有異時中止，不建立或排程新意圖。</summary>
    public async Task<InvoiceIssueSnapshot?> ReadOriginalAsync(InvoiceIssueSnapshot original, CancellationToken cancellationToken)
    {
        var saved = await FindBySourceAsync(original.Intent.Source, cancellationToken).ConfigureAwait(false);
        if (saved is not null && (saved.Intent != original.Intent || saved.InvoiceId != original.InvoiceId ||
            saved.ChannelOrderNumber != original.ChannelOrderNumber)) throw Conflict();
        return saved;
    }

    /// <summary>入庫前檢查固定產品與測試組織，避免跨部署借用平台賣方。</summary>
    private void Guard(BillingInvoiceSource source, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (deployment.Product != "GoodShepherd2" || deployment.OrganizationId != source.OrganizationId ||
            source.OrganizationId != D365BillingInvoiceStatusSchemaCapability.GoodsShepherd20Organization ||
            source.TenantId == Guid.Empty || source.BillingPeriodId == Guid.Empty) throw Conflict();
    }

    /// <summary>核對共通產品代碼 GS、平台測試身分、帳期來源與精確金額；禁止賣方變更造成二次開立。</summary>
    private static void Validate(BillingInvoiceBinding binding, BillingInvoiceSource source)
    {
        var intent = binding.Intent;
        if (intent.Source != source || intent.SellerId == Guid.Empty || intent.BillId == Guid.Empty ||
            intent.Currency != "TWD" || intent.Amount <= 0 || binding.Seller.Scope.SellerId != intent.SellerId ||
            binding.Seller is not { Environment: InvoicingEnvironment.Test, Mode: IssueMode.Managed,
                Scope: { Product: "GS", Kind: SellerKind.Platform, TenantId: null } } ||
            binding.Request.SourceKind != BillingInvoiceSource.SourceKind || binding.Request.SourceId != source.SourceId ||
            binding.Request.TotalAmount != intent.Amount) throw Conflict();
    }

    /// <summary>回讀原發票與完整買方明細，將 SQL 八位元組版本按大端序投影，未知列舉禁止發布。</summary>
    private async Task<InvoiceIssueSnapshot> ReadAsync(BillingInvoiceBinding binding, Guid id, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (id == Guid.Empty) throw Conflict();
        var row = await store.FindAsync(binding.Seller.Scope, id, cancellationToken).ConfigureAwait(false) ?? throw Conflict();
        if (row.Scope != binding.Seller.Scope || row.InvoiceId != id || row.Version.IsDefaultOrEmpty ||
            row.Version.Length != sizeof(ulong) || string.IsNullOrWhiteSpace(row.ChannelOrderNo) ||
            (row.Request with { Lines = binding.Request.Lines }) != binding.Request ||
            !row.Request.Lines.SequenceEqual(binding.Request.Lines)) throw Conflict();
        var state = row.State switch
        {
            InvoiceState.Ready or InvoiceState.Sending => BillingInvoiceState.Pending,
            InvoiceState.Unknown => BillingInvoiceState.Unknown,
            InvoiceState.Issued when row.IssuedAtUtc.HasValue => BillingInvoiceState.Issued,
            InvoiceState.Deposited when row.IssuedAtUtc.HasValue && row.DepositedAtUtc.HasValue => BillingInvoiceState.Deposited,
            InvoiceState.NeedsFix => BillingInvoiceState.NeedsFix,
            InvoiceState.ManualReview => BillingInvoiceState.ManualReview,
            _ => throw Conflict()
        };
        return new InvoiceIssueSnapshot(binding.Intent, id, row.ChannelOrderNo, state,
            BinaryPrimitives.ReadUInt64BigEndian(row.Version.AsSpan()), row.InvoiceNumber);
    }

    /// <summary>固定錯誤避免洩漏原帳務或其他教會是否已有意圖。</summary>
    private static InvalidOperationException Conflict() => new("發票原帳期或賣方證據不一致。");

    /// <summary>單次解析固定已驗證賣方，避免檢查後組態輪替使共通服務改向其他賣方。</summary>
    private sealed class PinnedSeller(SellerProfile seller) : IInvoicingCallerScope, ISellerResolver
    {
        /// <summary>只供本次服務驗證平台身分，沿用原呼叫取消。</summary>
        public ValueTask<InvoicingCaller?> GetVerifiedCallerAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<InvoicingCaller?>(new InvoicingCaller("GS", SellerKind.Platform, null));
        }

        /// <summary>拒絕任何產品及租戶漂移，解析結果生命週期限於此次建立。</summary>
        public Task<SellerProfile?> ResolveAsync(InvoicingCaller caller, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<SellerProfile?>(caller == new InvoicingCaller("GS", SellerKind.Platform, null) ? seller : null);
        }
    }
}
