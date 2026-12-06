/*
檔案整體說明
目的與定位：保護 G4-5 入帳至發票意圖及帳期投影的離線隔離、冪等與原編號查回契約。
主要功能與流程：合成權威帳期、付款證據及共通發票 SQL 唯一鍵，注入不同教會及商店、未驗簽、未入帳、
金額幣別錯配、並行查無、同帳期異賣方、提交後失去回應及錯亂查回。依儲存筆數、原通道號、查寫計數及原帳期投影
確認沒有第二張發票、跨教會覆寫或把未知當拒絕。
使用邊界與維護：各案獨享有限記憶體帳本，不連 D365、金流、財政部或 SQL。並行使用單案屏障同時完成
兩次原來源讀取，等待上限十秒，取消註冊由 using 釋放，兩項任務都等待完成後才返回。替身唯一鍵只用於
驗證呼叫契約及異動結果，正式持久唯一鍵仍由共通 SQL 及線 C 帳期交易實機證明。
*/
using SpeechMessageProducts.GoodShepherd.Core.InvoiceBridge;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.InvoiceBridge;

/// <summary>驗證 G4-5 原帳期辨識、證據閘門、未知查原單與帳期投影。</summary>
public sealed class InvoiceIssueHandlerTests
{
    /// <summary>並行兩筆均先查到無意圖，再由唯一來源交易證明一個意圖、一個帳期結果。</summary>
    [Fact]
    public async Task Invoice_RetrySameCharge_NotDuplicated()
    {
        var organization = Guid.NewGuid();
        var payment = Payment(organization);
        var store = new Ledger(concurrentFirstReads: 2);
        var handler = Handler(organization, store, payment);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var results = await Task.WhenAll(
            handler.HandleAsync(Notice(payment), deadline.Token),
            handler.HandleAsync(Notice(payment), deadline.Token));

        Assert.All(results, result => Assert.Equal(InvoiceBridgeResult.HandedOff, result));
        Assert.Equal(2, store.CreateCalls);
        var invoice = Assert.Single(store.Invoices.Values);
        var projection = Assert.Single(store.Statuses.Values);
        Assert.Equal(payment.Source, projection.Source);
        Assert.Equal(invoice.InvoiceId, projection.InvoiceId);
        Assert.Equal(1, store.StatusChanges);
        Assert.Empty(store.Queries);
    }

    /// <summary>第一筆已保存未知意圖卻遺失回應。重播只查原發票通道號，讀回後沿原帳期更新開立及存證。</summary>
    [Fact]
    public async Task Invoice_UnknownResult_QueryFirst()
    {
        var organization = Guid.NewGuid();
        var payment = Payment(organization);
        var store = new Ledger { InitialState = BillingInvoiceState.Unknown, LoseFirstCreateResponse = true };
        var handler = Handler(organization, store, payment);
        var notice = Notice(payment);

        await Assert.ThrowsAsync<TimeoutException>(() => handler.HandleAsync(notice, default));
        var original = Assert.Single(store.Invoices.Values);
        Assert.Empty(store.Statuses);

        Assert.Equal(InvoiceBridgeResult.HandedOff, await handler.HandleAsync(notice, default));
        var pending = Assert.Single(store.Statuses.Values);
        Assert.Equal(BillingInvoiceState.Unknown, pending.State);
        Assert.Null(pending.InvoiceNumber);

        var issued = original with { State = BillingInvoiceState.Issued, Revision = 2, InvoiceNumber = "AA12345678" };
        store.Query = _ => issued;
        Assert.Equal(InvoiceBridgeResult.HandedOff, await handler.HandleAsync(notice, default));
        Assert.Equal(BillingInvoiceState.Issued, Assert.Single(store.Statuses.Values).State);

        store.Query = _ => issued with { State = BillingInvoiceState.Deposited, Revision = 3 };
        Assert.Equal(InvoiceBridgeResult.HandedOff, await handler.HandleAsync(notice, default));
        var deposited = Assert.Single(store.Statuses.Values);
        Assert.Equal(BillingInvoiceState.Deposited, deposited.State);
        Assert.Equal("AA12345678", deposited.InvoiceNumber);
        Assert.Equal(payment.Source, deposited.Source);
        Assert.Equal(1, store.CreateCalls);
        Assert.Equal(3, store.Queries.Count);
        Assert.All(store.Queries, queried => Assert.Equal(original, queried));
    }

    /// <summary>同一原帳期的兩次並行處理看到異常的賣方切換時，來源唯一交易只保留先提交的一個賣方及意圖。</summary>
    [Fact]
    public async Task Invoice_ConcurrentSellerChangeCannotCreateSecondIntent()
    {
        var organization = Guid.NewGuid();
        var payment = Payment(organization);
        var changedSeller = payment with { SellerId = Guid.NewGuid() };
        var original = Notice(payment);
        var store = new Ledger(concurrentFirstReads: 2);
        var first = Handler(organization, store, payment);
        var second = Handler(organization, store, changedSeller);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var results = await Task.WhenAll(
            first.HandleAsync(original, deadline.Token),
            second.HandleAsync(original, deadline.Token));

        Assert.Contains(InvoiceBridgeResult.HandedOff, results);
        Assert.Contains(InvoiceBridgeResult.Deferred, results);
        var invoice = Assert.Single(store.Invoices.Values);
        var projection = Assert.Single(store.Statuses.Values);
        Assert.Equal(invoice.Intent.SellerId, projection.SellerId);
        Assert.Equal(invoice.InvoiceId, projection.InvoiceId);
    }

    /// <summary>由同一平台賣方並行處理兩個教會，即使帳期 GUID 相同仍產生兩個來源及隔離投影。</summary>
    [Fact]
    public async Task Invoice_ParallelChurchesKeepSeparateSourceAndProjection()
    {
        var organization = Guid.NewGuid();
        var first = Payment(organization);
        var second = Payment(organization);
        second = second with
        {
            Source = second.Source with { BillingPeriodId = first.Source.BillingPeriodId },
            SellerId = first.SellerId
        };

        var store = new Ledger(concurrentFirstReads: 2);
        var handler = Handler(organization, store, first, second);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var results = await Task.WhenAll(
            handler.HandleAsync(Notice(first), deadline.Token),
            handler.HandleAsync(Notice(second), deadline.Token));

        Assert.All(results, result => Assert.Equal(InvoiceBridgeResult.HandedOff, result));
        Assert.NotEqual(first.Source.SourceId, second.Source.SourceId);
        Assert.Equal(2, store.Invoices.Count);
        Assert.Equal(2, store.Statuses.Count);
        Assert.NotEqual(store.Statuses[first.Source].InvoiceId, store.Statuses[second.Source].InvoiceId);
        Assert.Equal(first.Source, store.Statuses[first.Source].Source);
        Assert.Equal(second.Source, store.Statuses[second.Source].Source);
    }

    /// <summary>任何不符組織、教會、事件、商店、原單或付款證據的候選一律不存取發票端。</summary>
    [Theory]
    [InlineData("organization")]
    [InlineData("tenant")]
    [InlineData("evidence-tenant")]
    [InlineData("event")]
    [InlineData("bill")]
    [InlineData("merchant")]
    [InlineData("order")]
    [InlineData("amount")]
    [InlineData("currency")]
    [InlineData("time")]
    [InlineData("unsigned")]
    [InlineData("unsettled")]
    [InlineData("uncommitted")]
    [InlineData("missing-evidence")]
    [InlineData("production-seller")]
    public async Task Invoice_RejectsUnverifiedPaymentBeforeAccessingInvoice(string fault)
    {
        var organization = Guid.NewGuid();
        var payment = Payment(organization);
        var notice = Notice(payment);
        var evidence = payment.Evidence!;
        var candidate = fault switch
        {
            "organization" => payment with { Source = payment.Source with { OrganizationId = Guid.NewGuid() } },
            "tenant" => payment with { Source = payment.Source with { TenantId = Guid.NewGuid() } },
            "evidence-tenant" => payment with { Evidence = evidence with { TenantId = Guid.NewGuid() } },
            "event" => payment with { EventId = Guid.NewGuid() },
            "bill" => payment with { BillId = Guid.NewGuid() },
            "merchant" => payment with { Evidence = evidence with { MerchantId = "foreign-store" } },
            "order" => payment with { Evidence = evidence with { OrderNumber = "another-payment" } },
            "amount" => payment with { Evidence = evidence with { Amount = evidence.Amount + 0.01m } },
            "currency" => payment with { Evidence = evidence with { Currency = "USD" } },
            "time" => payment with { Evidence = evidence with { PaidAtUtc = evidence.PaidAtUtc.AddMinutes(1) } },
            "unsigned" => payment with { Evidence = evidence with { IsVerified = false } },
            "unsettled" => payment with { Evidence = evidence with { IsSettled = false } },
            "uncommitted" => payment with { IsCommitted = false },
            "missing-evidence" => payment with { Evidence = null },
            "production-seller" => payment with { IsTestSeller = false },
            _ => throw new ArgumentOutOfRangeException(nameof(fault))
        };
        var store = new Ledger();
        // 替身故意回傳與查詢邊界不符的資料，保護橋本身的二次比對。
        var handler = new InvoiceIssueHandler(organization, new Authority([candidate], returnFirst: true),
            store, new InvoiceStatusWriter(store));

        Assert.Equal(InvoiceBridgeResult.Deferred, await handler.HandleAsync(notice, default));
        Assert.Equal(0, store.SourceReads);
        Assert.Equal(0, store.CreateCalls);
        Assert.Empty(store.Queries);
        Assert.Empty(store.Statuses);
    }

    /// <summary>查回若錯教會、換原發票通道號、回傳較舊版次或缺正式號碼，保持原未知並禁止新意圖。</summary>
    [Theory]
    [InlineData("tenant")]
    [InlineData("order")]
    [InlineData("invoice")]
    [InlineData("old-revision")]
    [InlineData("same-revision")]
    [InlineData("number")]
    public async Task Invoice_UnknownRejectsUncorrelatedReadback(string fault)
    {
        var organization = Guid.NewGuid();
        var payment = Payment(organization);
        var store = new Ledger { InitialState = BillingInvoiceState.Unknown };
        var handler = Handler(organization, store, payment);
        var notice = Notice(payment);
        await handler.HandleAsync(notice, default);
        var original = Assert.Single(store.Invoices.Values);
        var backfill = original with { State = BillingInvoiceState.Issued, Revision = 2, InvoiceNumber = "AA12345678" };
        store.Query = _ => fault switch
        {
            "tenant" => backfill with
            {
                Intent = backfill.Intent with { Source = backfill.Intent.Source with { TenantId = Guid.NewGuid() } }
            },
            "order" => backfill with { ChannelOrderNumber = "different-channel-order" },
            "invoice" => backfill with { InvoiceId = Guid.NewGuid() },
            "old-revision" => backfill with { Revision = 0 },
            "same-revision" => backfill with { Revision = original.Revision },
            "number" => backfill with { InvoiceNumber = null },
            _ => throw new ArgumentOutOfRangeException(nameof(fault))
        };

        Assert.Equal(InvoiceBridgeResult.Deferred, await handler.HandleAsync(notice, default));
        Assert.Equal(1, store.CreateCalls);
        Assert.Equal(1, store.StatusChanges);
        Assert.Equal(BillingInvoiceState.Unknown, Assert.Single(store.Statuses.Values).State);
        Assert.Equal(original, store.Queries.Last());
    }

    /// <summary>同原帳期重播不同正式應收及付款原單，拒絕用新支付資料覆蓋原發票。</summary>
    [Fact]
    public async Task Invoice_ConflictingPaymentForPeriodDoesNotReplaceIntent()
    {
        var organization = Guid.NewGuid();
        var first = Payment(organization);
        var second = Payment(organization) with { Source = first.Source, SellerId = first.SellerId };
        second = second with { Evidence = second.Evidence! with { TenantId = first.Source.TenantId } };
        var store = new Ledger();
        var handler = Handler(organization, store, first, second);

        Assert.Equal(InvoiceBridgeResult.HandedOff, await handler.HandleAsync(Notice(first), default));
        Assert.Equal(InvoiceBridgeResult.Deferred, await handler.HandleAsync(Notice(second), default));
        Assert.Equal(first.BillId, Assert.Single(store.Invoices.Values).Intent.BillId);
        Assert.Equal(1, store.CreateCalls);
        Assert.Equal(1, store.StatusChanges);
        Assert.Empty(store.Queries);
    }

    /// <summary>建立只用本案組織的已入帳合成輸入，精確付款額和商店依同一原證據取得。</summary>
    private static BillingInvoicePayment Payment(Guid organization)
    {
        var source = new BillingInvoiceSource(organization, Guid.NewGuid(), Guid.NewGuid());
        var order = Guid.NewGuid().ToString("N");
        var paidAt = new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);
        var evidence = new BillingPaymentEvidence(
            source.TenantId, "original-store", order, 1850.25m, "TWD", paidAt, true, true);
        return new BillingInvoicePayment(source, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), true,
            evidence.MerchantId, order, evidence.Amount, evidence.Currency, true, evidence);
    }

    /// <summary>模擬線 A 的已付款通知，不將商店、賣方或帳期資料從通知傳入橋。</summary>
    private static BillingPaidNotice Notice(BillingInvoicePayment payment) => new(
        payment.EventId, payment.Source.TenantId, payment.BillId, payment.OrderNumber,
        payment.Amount, payment.Currency, payment.Evidence!.PaidAtUtc);

    /// <summary>各案共用真實橋邏輯，三個擁有者皆為該案限定的合成依賴。</summary>
    private static InvoiceIssueHandler Handler(Guid organization, Ledger store, params BillingInvoicePayment[] payments) =>
        new(organization, new Authority(payments), store, new InvoiceStatusWriter(store));

    /// <summary>在合成組織及教會範圍查原交易。測試可注入跨範圍資料以驗證橋本身的拒絕。</summary>
    /// <param name="payments">本案固定的已入帳來源清單。</param>
    /// <param name="returnFirst">模擬壞掉的來源，即使查詢不符也回第一個項目。</param>
    private sealed class Authority(BillingInvoicePayment[] payments, bool returnFirst = false) : IBillingInvoiceAuthority
    {
        /// <summary>以帳單及事件識別找到本案條目，普通路徑另檢查完整組織與教會隔離。</summary>
        public Task<BillingInvoicePayment?> ReadAsync(Guid organizationId, Guid tenantId, Guid eventId, Guid billId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var matching = returnFirst ? payments[0] : payments.SingleOrDefault(payment =>
                payment.Source.OrganizationId == organizationId && payment.Source.TenantId == tenantId &&
                payment.EventId == eventId && payment.BillId == billId);
            return Task.FromResult<BillingInvoicePayment?>(matching);
        }
    }

    /// <summary>有限的單案替身，以一把短鎖模擬帳期固定賣方、共通來源唯一鍵及帳期版本交易，無正式資料 I/O。</summary>
    /// <param name="concurrentFirstReads">並行案例強制這麼多次讀取先取得快照再一併放行。</param>
    private sealed class Ledger(int concurrentFirstReads = 0) : IBillingInvoiceLedger, IBillingInvoiceStatusStore
    {
        private readonly object gate = new();
        private readonly TaskCompletionSource<bool> firstReadsReady = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>替身僅保留本案已提交的原意圖。呼叫端在所有並行工作排空後才使用此集合斷言。</summary>
        public Dictionary<BillingInvoiceSource, InvoiceIssueSnapshot> Invoices { get; } = [];

        /// <summary>本案以完整正式來源區分的最終最小投影。</summary>
        public Dictionary<BillingInvoiceSource, BillingInvoiceStatusUpdate> Statuses { get; } = [];

        /// <summary>保留本案有限的原號查回呼叫供隔離斷言。</summary>
        public List<InvoiceIssueSnapshot> Queries { get; } = [];

        /// <summary>觀察拒絕證據時整個發票端未被查閱。</summary>
        public int SourceReads { get; private set; }

        /// <summary>記錄來源唯一交易曾被呼叫幾次，與實際插入數有別。</summary>
        public int CreateCalls { get; private set; }

        /// <summary>計算實際帳期更新，重播同版不增加。</summary>
        public int StatusChanges { get; private set; }

        /// <summary>新建時模擬共通 SQL 讀回的初始狀態，用於未知測試。</summary>
        public BillingInvoiceState InitialState { get; set; }

        /// <summary>模擬共通層交易已提交但第一個回應逾時。</summary>
        public bool LoseFirstCreateResponse { get; set; }

        /// <summary>該案原號查回的合成結果，可回空、正確同案或故障內容。</summary>
        public Func<InvoiceIssueSnapshot, InvoiceIssueSnapshot?>? Query { get; set; }

        /// <summary>並行案例固定兩次都先讀出空值，各自的有限取消註冊使用完成後即釋放。</summary>
        public async Task<InvoiceIssueSnapshot?> FindBySourceAsync(BillingInvoiceSource source,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            InvoiceIssueSnapshot? invoice;
            int arrival;
            lock (gate)
            {
                arrival = ++SourceReads;
                Invoices.TryGetValue(source, out invoice);
            }
            if (arrival <= concurrentFirstReads)
            {
                if (arrival == concurrentFirstReads) firstReadsReady.TrySetResult(true);
                using var registration = cancellationToken.Register(() => firstReadsReady.TrySetCanceled());
                await firstReadsReady.Task.ConfigureAwait(false);
            }
            return invoice;
        }

        /// <summary>同一來源只保存一個快照。可在首次提交後注入逾時，重播應從同來源查回原號。</summary>
        public Task<InvoiceIssueSnapshot> CreateOrReadAsync(BillingInvoiceIntent intent, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (gate)
            {
                CreateCalls++;
                var key = intent.Source;
                if (!Invoices.TryGetValue(key, out var invoice))
                {
                    var id = Guid.NewGuid();
                    invoice = new InvoiceIssueSnapshot(intent, id, "GS" + id.ToString("N"), InitialState, 1);
                    Invoices.Add(key, invoice);
                    if (LoseFirstCreateResponse) throw new TimeoutException("Simulated lost commit response.");
                }
                return Task.FromResult(invoice);
            }
        }

        /// <summary>記錄實際收到的原號，不建立任何意圖或對外呼叫。</summary>
        public Task<InvoiceIssueSnapshot?> ReadOriginalAsync(InvoiceIssueSnapshot original,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (gate)
            {
                Queries.Add(original);
                return Task.FromResult(Query?.Invoke(original));
            }
        }

        /// <summary>使用正式來源及票號比對原投影，只對新版本原子寫入。</summary>
        public Task ApplyAsync(BillingInvoiceStatusUpdate update, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (gate)
            {
                if (Statuses.TryGetValue(update.Source, out var previous))
                {
                    Assert.Equal(previous.InvoiceId, update.InvoiceId);
                    Assert.Equal(previous.SellerId, update.SellerId);
                    if (previous.Revision == update.Revision) Assert.Equal(previous, update);
                    if (previous.Revision >= update.Revision) return Task.CompletedTask;
                }
                Statuses[update.Source] = update;
                StatusChanges++;
                return Task.CompletedTask;
            }
        }
    }
}
