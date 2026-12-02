/*
檔案整體說明
目的與定位：驗證 E6 發票查詢、時間軸與待處理清單的發布邊界，使用純記憶體替身隔離 SQL 與財政部平台。
主要功能與流程：測試同名不同 InvoiceId 的合法保留、精確重複 InvoiceId 的 fail-closed、持久時間軸證據排序及空證據表示、待辦清單穩定排序、游標不完整拒絕與 sentinel 分頁；LocalDB 案例驗證 SQL 賣方隔離與資料投影。
使用邊界與維護：記憶體替身與 LocalDbFixture 都只使用合成資料，不連財政部、不驗證正式環境。LocalDbFixture 是合成資料庫唯一建立及刪除 owner；測試 helper 各自釋放連線與命令，回收前等待所有 query task 完成。測試斷言服務只在完整候選驗證後回傳且跨賣方不可見；新增讀取契約時應同步補足重複身分、取消及故障不發布案例。
*/
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Models;
using SpeechMessage.Invoicing.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using SpeechMessage.Invoicing.Database;
using SpeechMessage.Invoicing.TestSupport;
using Xunit;

namespace SpeechMessage.Invoicing.Tests.E6;

/// <summary>守護 E6 讀取服務不得合併合法同名資料、不得發布重複主鍵，且不得捏造沒有持久證據的事件。</summary>
public sealed class InvoiceReadServicesTests
{
    private static readonly SellerScope Scope = new(Guid.NewGuid(), "test-product", SellerKind.Platform, null);

    /// <summary>相同顯示文字但不同資料庫 ID 是不同發票，查詢頁必須完整保留兩列。</summary>
    [Fact]
    public async Task List_SameNameDifferentIds_BothReturned()
    {
        var first = Row(Guid.NewGuid(), "同名來源", DateTimeOffset.Parse("2026-12-01T01:00:00Z", CultureInfo.InvariantCulture));
        var second = Row(Guid.NewGuid(), "同名來源", DateTimeOffset.Parse("2026-12-01T02:00:00Z", CultureInfo.InvariantCulture));
        var service = new InvoiceQueryService(new FakeStore([second, first]), NullLogger<InvoiceQueryService>.Instance);

        var result = await service.ListAsync(Scope, new InvoiceQuery(null, null, 10), CancellationToken.None);

        Assert.Equal(2, result.Items.Count);
        Assert.Equal(new[] { second.InvoiceId, first.InvoiceId }, result.Items.Select(item => item.InvoiceId));
    }

    /// <summary>注入同批重複穩定主鍵，確認服務拒絕整個候選，不以去重操作隱藏衝突。</summary>
    [Fact]
    public async Task List_DuplicateStableId_FailsClosedAndAlerts()
    {
        var duplicateId = Guid.NewGuid();
        var logger = new DuplicateWarningProbe();
        var service = new InvoiceQueryService(new FakeStore([Row(duplicateId, "A", DateTimeOffset.UtcNow), Row(duplicateId, "B", DateTimeOffset.UtcNow)]), logger);

        await Assert.ThrowsAsync<InvalidDataException>(() => service.ListAsync(
            Scope, new InvoiceQuery(null, null, 10), CancellationToken.None));
        Assert.Equal(1, logger.Warnings);
    }

    /// <summary>只有完整時間與主鍵游標可定位下一頁，半套 caller 游標不得觸及讀取 store。</summary>
    [Fact]
    public async Task List_IncompleteCursor_IsRejectedBeforeStoreAccess()
    {
        var store = new FakeStore([]);
        var service = new InvoiceQueryService(store, NullLogger<InvoiceQueryService>.Instance);

        await Assert.ThrowsAsync<ArgumentException>(() => service.ListAsync(
            Scope, new InvoiceQuery(DateTimeOffset.UtcNow, null, 10), CancellationToken.None));
        Assert.Equal(0, store.InvoiceListCalls);
    }

    /// <summary>只有 AuditEvent 持久證據與發票持久建立時間可進時間軸；空事件證據明確呈現，不補造流程步驟。</summary>
    [Fact]
    public async Task Timeline_ShowsEveryStepWithEvidence()
    {
        var invoiceId = Guid.NewGuid();
        var service = new InvoiceTimelineService(new FakeStore([], [
            new InvoiceTimelineEvidence(Guid.NewGuid(), invoiceId, "Issued", DateTimeOffset.Parse("2026-12-01T03:00:00Z", CultureInfo.InvariantCulture), "evidence-1"),
            new InvoiceTimelineEvidence(Guid.NewGuid(), invoiceId, "Validated", DateTimeOffset.Parse("2026-12-01T02:00:00Z", CultureInfo.InvariantCulture), "evidence-2")
        ]));

        var timeline = await service.GetAsync(Scope, invoiceId, CancellationToken.None);

        Assert.True(timeline.HasEvidence);
        Assert.Collection(timeline.Events,
            item => Assert.Equal("Validated", item.EventKind),
            item => Assert.Equal("Issued", item.EventKind));

        var empty = await new InvoiceTimelineService(new FakeStore([])).GetAsync(
            Scope, Guid.NewGuid(), CancellationToken.None);
        Assert.False(empty.HasEvidence);
        Assert.Empty(empty.Events);
    }

    /// <summary>待辦清單的排序使用 UTC 時間和資料庫待辦 ID，不依顯示名稱合併列。</summary>
    [Fact]
    public async Task PendingWork_ReturnsStableOrderedRows()
    {
        var older = Pending(Guid.NewGuid(), "同名", DateTimeOffset.Parse("2026-12-01T01:00:00Z", CultureInfo.InvariantCulture));
        var newer = Pending(Guid.NewGuid(), "同名", DateTimeOffset.Parse("2026-12-01T02:00:00Z", CultureInfo.InvariantCulture));
        var service = new PendingWorkService(new FakeStore([], pending: [newer, older]));

        var result = await service.ListAsync(Scope, new PendingWorkQuery(null, null, null, null, 10), CancellationToken.None);

        Assert.Equal(new[] { newer.WorkItemId, older.WorkItemId }, result.Items.Select(item => item.WorkItemId));
    }

    /// <summary>分頁 store 額外回傳的 sentinel 只決定是否有下一頁，不得洩漏到目前頁或錯置游標。</summary>
    [Fact]
    public async Task List_ExtraCandidateSetsContinuationWithoutPublishingSentinel()
    {
        var first = Row(Guid.NewGuid(), "A", DateTimeOffset.Parse("2026-12-01T03:00:00Z", CultureInfo.InvariantCulture));
        var second = Row(Guid.NewGuid(), "B", DateTimeOffset.Parse("2026-12-01T02:00:00Z", CultureInfo.InvariantCulture));
        var sentinel = Row(Guid.NewGuid(), "C", DateTimeOffset.Parse("2026-12-01T01:00:00Z", CultureInfo.InvariantCulture));
        var service = new InvoiceQueryService(new FakeStore([sentinel, first, second]), NullLogger<InvoiceQueryService>.Instance);

        var page = await service.ListAsync(Scope, new InvoiceQuery(null, null, 2), CancellationToken.None);

        Assert.Equal(new[] { first.InvoiceId, second.InvoiceId }, page.Items.Select(item => item.InvoiceId));
        Assert.Equal(second.CreatedAtUtc, page.NextBeforeCreatedAtUtc);
        Assert.Equal(second.InvoiceId, page.NextBeforeInvoiceId);
    }

    /// <summary>在合成 LocalDB 驗證完整 seller scope、keyset 分頁、時間軸持久證據及待辦投影；不得接觸正式平台。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task List_OtherSeller_NotVisible()
    {
        await using var db = await LocalDbFixture.CreateAsync();
        await using (var schemaConnection = new SqlConnection(db.ConnectionString))
        {
            await schemaConnection.OpenAsync();
            await InvoicingSchema.ApplyAsync(schemaConnection);
        }
        var sellerId = Guid.NewGuid();
        var otherSellerId = Guid.NewGuid();
        var scope = new SellerScope(sellerId, "E6READ", SellerKind.Platform, null);
        var otherScope = new SellerScope(otherSellerId, "E6OTHER", SellerKind.Platform, null);
        await SeedSellerAsync(db, scope);
        await SeedSellerAsync(db, otherScope);
        var firstId = Guid.Parse("ffffffff-0000-0000-0000-000000000001");
        var secondId = Guid.Parse("00000000-0000-0000-0000-000000000002");
        var otherId = Guid.NewGuid();
        await SeedInvoiceAsync(db, firstId, sellerId, "source-1", 5, "2026-12-01T03:00:00+00:00");
        await SeedInvoiceAsync(db, secondId, sellerId, "source-2", 6, "2026-12-01T03:00:00+00:00");
        await SeedInvoiceAsync(db, otherId, otherSellerId, "source-1", 5, "2026-12-01T04:00:00+00:00");
        var eventId = Guid.NewGuid();
        await ExecuteAsync(db, """
            INSERT einv.AuditEvent (EventId, SellerId, InvoiceId, EventKind, EvidenceReference, OccurredAtUtc)
            VALUES (@event, @seller, @invoice, 'IssuedAccepted', 'safe-ref', '2026-12-01T03:30:00+00:00');
            """, new SqlParameter("@event", SqlDbType.UniqueIdentifier) { Value = eventId },
            new SqlParameter("@seller", SqlDbType.UniqueIdentifier) { Value = sellerId },
            new SqlParameter("@invoice", SqlDbType.UniqueIdentifier) { Value = firstId });

        await ExecuteAsync(db, """
            INSERT einv.TrackRange (TrackRangeId, SellerId, YearMonth, TrackPrefix, BeginNo, EndNo, NextNo, Environment)
            VALUES (NEWID(), @seller, '11512', 'ZZ', 1, 10, 1, 0),
                   (NEWID(), @seller, '11510', 'ZZ', 1, 100, 1, 0),
                   (NEWID(), @seller, '11512', 'ZX', 1, 100, 1, 1),
                   (NEWID(), @other,  '11512', 'ZZ', 1, 100, 1, 0);
            """, new SqlParameter("@seller", SqlDbType.UniqueIdentifier) { Value = sellerId },
            new SqlParameter("@other", SqlDbType.UniqueIdentifier) { Value = otherSellerId });
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero));
        var store = new SqlInvoiceQueryStore(db.ConnectionString, clock);
        var health = await store.GetHealthCountsAsync(scope, CancellationToken.None);
        Assert.Equal(10, health.TrackNumbersRemaining);
        var service = new InvoiceQueryService(store, NullLogger<InvoiceQueryService>.Instance);
        var firstPage = await service.ListAsync(scope, new InvoiceQuery(null, null, 1), CancellationToken.None);
        Assert.Equal(2, firstPage.TotalCount);
        Assert.Single(firstPage.Items);
        Assert.Equal(firstId, firstPage.Items[0].InvoiceId);
        Assert.NotNull(firstPage.NextBeforeCreatedAtUtc);
        Assert.Equal(firstId, firstPage.NextBeforeInvoiceId);

        var sameTimePage = await service.ListAsync(scope, new InvoiceQuery(null, null, 2), CancellationToken.None);
        Assert.Equal(new[] { firstId, secondId }, sameTimePage.Items.Select(item => item.InvoiceId));
        var secondPage = await service.ListAsync(scope,
            new InvoiceQuery(firstPage.NextBeforeCreatedAtUtc, firstPage.NextBeforeInvoiceId, 1), CancellationToken.None);
        Assert.Single(secondPage.Items);
        Assert.Equal(secondId, secondPage.Items[0].InvoiceId);
        Assert.Null(secondPage.NextBeforeInvoiceId);

        var otherPage = await service.ListAsync(otherScope, new InvoiceQuery(null, null, 10), CancellationToken.None);
        Assert.Single(otherPage.Items);
        Assert.Equal(otherId, otherPage.Items[0].InvoiceId);

        var timeline = await new InvoiceTimelineService(store).GetAsync(scope, firstId, CancellationToken.None);
        Assert.Collection(timeline.Events, item => Assert.Equal("InvoiceCreated", item.EventKind), item => Assert.Equal("IssuedAccepted", item.EventKind));
        Assert.Equal("safe-ref", timeline.Events[1].EvidenceReference);

        var pending = await new PendingWorkService(store).ListAsync(scope,
            new PendingWorkQuery(null, null, null, null, 10), CancellationToken.None);
        Assert.Equal(2, pending.TotalCount);
        Assert.Equal(new[] { firstId, secondId }, pending.Items.Select(item => item.WorkItemId));
    }

    private static InvoiceListItem Row(Guid id, string sourceKind, DateTimeOffset createdAt) =>
        new(id, sourceKind, InvoiceState.Unknown, createdAt, null, 100m);

    private static PendingWorkItem Pending(Guid id, string title, DateTimeOffset createdAt) =>
        new(id, null, PendingWorkKind.ReconciliationDifference, title, createdAt, null);

    /// <summary>在本測試合成資料庫加入 seller profile，其他租戶與產品不共用此資料。</summary>
    private static Task SeedSellerAsync(LocalDbFixture db, SellerScope scope) => ExecuteAsync(db, """
        INSERT einv.SellerProfile (SellerId, Product, SellerKind, TaxId, DisplayName, ChannelName, IssueMode, Environment)
        VALUES (@seller, @product, @kind, '00000000', N'合成賣方', 'Fake', 0, 0);
        """, new SqlParameter("@seller", SqlDbType.UniqueIdentifier) { Value = scope.SellerId },
        new SqlParameter("@product", SqlDbType.VarChar, 32) { Value = scope.Product },
        new SqlParameter("@kind", SqlDbType.TinyInt) { Value = (byte)scope.Kind });

    /// <summary>寫入一筆不含買受人或秘密的合成發票列，使用不同來源 ID 保留真實穩定發票列。</summary>
    private static Task SeedInvoiceAsync(LocalDbFixture db, Guid invoiceId, Guid sellerId, string sourceId,
        byte state, string createdAtUtc) => ExecuteAsync(db, """
        INSERT einv.Invoice (InvoiceId, SellerId, SourceKind, SourceId, ChannelOrderNo, State, TotalAmount, CreatedAtUtc)
        VALUES (@invoice, @seller, N'Synthetic', @source, @order, @state, 100, @created);
        """, new SqlParameter("@invoice", SqlDbType.UniqueIdentifier) { Value = invoiceId },
        new SqlParameter("@seller", SqlDbType.UniqueIdentifier) { Value = sellerId },
        new SqlParameter("@source", SqlDbType.NVarChar, 180) { Value = sourceId },
        new SqlParameter("@order", SqlDbType.VarChar, 50) { Value = "E6" + invoiceId.ToString("N")[..20] },
        new SqlParameter("@state", SqlDbType.TinyInt) { Value = state },
        new SqlParameter("@created", SqlDbType.DateTimeOffset) { Value = DateTimeOffset.Parse(createdAtUtc, CultureInfo.InvariantCulture) });

    /// <summary>每次 seed 各自擁有並釋放 LocalDB 連線與命令，失敗不留下測試外副作用。</summary>
    private static async Task ExecuteAsync(LocalDbFixture db, string sql, params SqlParameter[] parameters)
    {
        await using var connection = new SqlConnection(db.ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = 10 };
        command.Parameters.AddRange(parameters);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>固定時刻以核驗當期字軌，不建立計時器。</summary>
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    /// <summary>只計算本案的固定重複警示代碼，不保留訊息、例外或資料列。</summary>
    private sealed class DuplicateWarningProbe : ILogger<InvoiceQueryService>
    {
        public int Warnings { get; private set; }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Warning;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel) && eventId.Id == 6101) Warnings++;
        }
    }

    private sealed class FakeStore(
        IReadOnlyList<InvoiceListItem> invoices,
        IReadOnlyList<InvoiceTimelineEvidence>? evidence = null,
        IReadOnlyList<PendingWorkItem>? pending = null) : IInvoiceReadStore
    {
        public int InvoiceListCalls { get; private set; }

        public Task<InvoicePage> ListInvoicesAsync(SellerScope scope, InvoiceQuery query, CancellationToken cancellationToken) =>
            CountInvoiceList();

        private Task<InvoicePage> CountInvoiceList()
        {
            InvoiceListCalls++;
            return Task.FromResult(new InvoicePage(invoices, invoices.Count));
        }

        public Task<IReadOnlyList<InvoiceTimelineEvidence>> GetTimelineEvidenceAsync(SellerScope scope, Guid invoiceId, CancellationToken cancellationToken) =>
            Task.FromResult(evidence ?? Array.Empty<InvoiceTimelineEvidence>());

        public Task<PendingWorkPage> ListPendingWorkAsync(SellerScope scope, PendingWorkQuery query, CancellationToken cancellationToken) =>
            Task.FromResult(new PendingWorkPage(pending ?? Array.Empty<PendingWorkItem>(), (pending ?? Array.Empty<PendingWorkItem>()).Count));

        public Task<InvoiceHealthCounts> GetHealthCountsAsync(SellerScope scope, CancellationToken cancellationToken) =>
            Task.FromResult(new InvoiceHealthCounts(0, null, 0, 0, 0, null, null));
    }
}
