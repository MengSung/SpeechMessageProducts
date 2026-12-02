/*
檔案整體說明
目的與定位：驗證 E6 中獎名單比對與每日收費帳冊對帳的隔離、完整發布及冪等契約。
主要流程：以 LocalDB 建立合成賣方與發票，使用可注入的非同步來源執行中獎及對帳服務，再直接檢查資料庫持久結果。
使用邊界與維護：測試不連財政部、不使用真實字軌或個資；LocalDbFixture 是測試資料庫唯一擁有者，來源列舉器由 await foreach 消費並在完成、故障或取消時釋放。斷言包含跨賣方不可見、故障不部分發布、不同名單類型不互相覆寫、SourceId 不以明文保存及重試不重複寫入。
驗證方式：以 EiSql 分類執行；測試結束前所有 SQL 與來源工作均完成，夾具回收合成資料庫。
*/
using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Database;
using SpeechMessage.Invoicing.Models;
using SpeechMessage.Invoicing.Services;
using SpeechMessage.Invoicing.TestSupport;
using Xunit;

namespace SpeechMessage.Invoicing.Tests.E6;

/// <summary>以合成 LocalDB 驗證 E0504 與收費來源的完整、隔離且可重試發布。</summary>
public sealed class AwardAndReconciliationTests
{
    /// <summary>只讓同賣方同號碼名單發票取得獎項，並保留紙本 Y 的處理旗標。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task Award_E0504_MatchesOwnInvoicesOnly_PaperTypeFlagged()
    {
        await using var db = await LocalDbFixture.CreateAsync();
        var seller = NewSeller();
        var other = NewSeller("GB");
        await InitializeAsync(db, seller, other);
        await InsertInvoiceAsync(db, seller, "AA00000001", "src-a", DateTimeOffset.UtcNow);
        await InsertInvoiceAsync(db, other, "AA00000002", "src-b", DateTimeOffset.UtcNow);
        var source = new FakeAwardSource([new("11502", "AA00000001", 'Y'), new("11502", "AA00000002", 'A')]);

        var result = await new AwardMatchService(source, new SqlAwardAndReconciliationStore(db.ConnectionString))
            .ImportAsync(seller.Scope, "11502", default);

        Assert.Equal(1, result.MatchedCount);
        Assert.Equal(1, result.RequiresSellerHandlingCount);
        Assert.Equal('Y', await ReadAwardTypeAsync(db, seller.Scope.SellerId, "11502", "AA00000001"));
        Assert.Null(await ReadAwardTypeAsync(db, other.Scope.SellerId, "11502", "AA00000002"));
    }

    /// <summary>來源中途失敗時，候選不得發布；同一業務鍵的異類型名單不得覆寫既有資料。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task Award_FailurePublishesNothingAndDifferentTypeCannotOverwrite()
    {
        await using var db = await LocalDbFixture.CreateAsync();
        var seller = NewSeller();
        await InitializeAsync(db, seller);
        await InsertInvoiceAsync(db, seller, "AA00000001", "src-a", DateTimeOffset.UtcNow);
        var store = new SqlAwardAndReconciliationStore(db.ConnectionString);
        var failed = new FakeAwardSource([new("11502", "AA00000001", 'A')], failAfterFirst: true);
        await Assert.ThrowsAsync<IOException>(() => new AwardMatchService(failed, store)
            .ImportAsync(seller.Scope, "11502", default));
        Assert.Equal(0, await CountAwardsAsync(db));

        await new AwardMatchService(new FakeAwardSource([new("11502", "AA00000001", 'A')]), store)
            .ImportAsync(seller.Scope, "11502", default);
        await Assert.ThrowsAsync<SqlException>(() => new AwardMatchService(
            new FakeAwardSource([new("11502", "AA00000001", 'Y')]), store).ImportAsync(seller.Scope, "11502", default));
        Assert.Equal('A', await ReadAwardTypeAsync(db, seller.Scope.SellerId, "11502", "AA00000001"));
    }

    /// <summary>帳冊缺發票與發票缺帳冊各形成差異；雜湊參照不含來源明文且重試由唯一鍵去重。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task Recon_MissingAndExtra_CreateDifferences()
    {
        await using var db = await LocalDbFixture.CreateAsync();
        var seller = NewSeller();
        await InitializeAsync(db, seller);
        var now = new DateTimeOffset(2026, 12, 2, 4, 0, 0, TimeSpan.Zero);
        await InsertInvoiceAsync(db, seller, "AA00000001", "ledger-match", now);
        await InsertInvoiceAsync(db, seller, "AA00000002", "invoice-only", now);
        var sourceId = "ledger-sensitive-reference";
        var ledger = new FakeLedger([new("test", "ledger-match", 10), new("test", sourceId, 20)]);
        var service = new ReconciliationService(ledger, new SqlAwardAndReconciliationStore(db.ConnectionString));

        var first = await service.ReconcileAsync(seller.Scope, new DateOnly(2026, 12, 2), default);
        var second = await service.ReconcileAsync(seller.Scope, new DateOnly(2026, 12, 2), default);

        Assert.Equal(1, first.MissingCount);
        Assert.Equal(1, first.ExtraCount);
        Assert.Equal(first, second);
        Assert.Equal(2, await CountReconAsync(db));
        var stored = await ReadReconAsync(db, seller.Scope.SellerId);
        Assert.All(stored, row => Assert.Matches("^[0-9A-F]{64}$", row.Reference));
        Assert.DoesNotContain(stored, row => row.Reference.Contains(sourceId, StringComparison.Ordinal));
    }

    /// <summary>測試專用賣方設定，不帶任何正式身份、秘密或通道連線。</summary>
    private static SellerProfile NewSeller(string product = "GS")
    {
        var scope = new SellerScope(Guid.NewGuid(), product, SellerKind.Platform, null);
        return new SellerProfile(scope, "00000000", "合成賣方", "Fake", IssueMode.Managed,
            InvoicingEnvironment.Test, 0, false);
    }

    /// <summary>套用共用結構並登錄獨立合成賣方，由測試呼叫端持有短連線。</summary>
    private static async Task InitializeAsync(LocalDbFixture db, params SellerProfile[] sellers)
    {
        await using var connection = new SqlConnection(db.ConnectionString);
        await connection.OpenAsync();
        await InvoicingSchema.ApplyAsync(connection);
        foreach (var seller in sellers)
        {
            await using var command = new SqlCommand("""
                INSERT einv.SellerProfile
                    (SellerId, Product, SellerKind, TenantId, TaxId, DisplayName, ChannelName, IssueMode, Environment, TransmissionEnabled)
                VALUES (@seller, @product, @kind, @tenant, '00000000', N'合成賣方', 'Fake', 0, 0, 0);
                """, connection);
            command.Parameters.Add("@seller", SqlDbType.UniqueIdentifier).Value = seller.Scope.SellerId;
            command.Parameters.Add("@product", SqlDbType.VarChar, 32).Value = seller.Scope.Product;
            command.Parameters.Add("@kind", SqlDbType.TinyInt).Value = (byte)seller.Scope.Kind;
            command.Parameters.Add("@tenant", SqlDbType.UniqueIdentifier).Value = (object?)seller.Scope.TenantId ?? DBNull.Value;
            await command.ExecuteNonQueryAsync();
        }
    }

    /// <summary>寫入具穩定號碼與來源鍵的合成發票，日期以 UTC 建立供臺灣日界測試。</summary>
    private static async Task InsertInvoiceAsync(LocalDbFixture db, SellerProfile seller, string number, string source,
        DateTimeOffset createdAt)
    {
        await using var connection = new SqlConnection(db.ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand("""
            INSERT einv.Invoice (InvoiceId, SellerId, SourceKind, SourceId, ChannelOrderNo, InvoiceNumber, State,
                TotalAmount, CreatedAtUtc)
            VALUES (@id, @seller, N'test', @source, @order, @number, 5, 10, @created);
            """, connection);
        command.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = Guid.NewGuid();
        command.Parameters.Add("@seller", SqlDbType.UniqueIdentifier).Value = seller.Scope.SellerId;
        command.Parameters.Add("@source", SqlDbType.NVarChar, 180).Value = source;
        command.Parameters.Add("@order", SqlDbType.VarChar, 50).Value = Guid.NewGuid().ToString("N");
        command.Parameters.Add("@number", SqlDbType.VarChar, 10).Value = number;
        command.Parameters.Add("@created", SqlDbType.DateTimeOffset).Value = createdAt;
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>在獨立連線中讀取名單結果，不將原始號碼寫入測試輸出。</summary>
    private static async Task<char?> ReadAwardTypeAsync(LocalDbFixture db, Guid seller, string period, string number)
    {
        await using var connection = new SqlConnection(db.ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand("SELECT AwardListType FROM einv.AwardRecord WHERE SellerId=@s AND YearMonth=@m AND InvoiceNumber=@n", connection);
        command.Parameters.Add("@s", SqlDbType.UniqueIdentifier).Value = seller;
        command.Parameters.Add("@m", SqlDbType.Char, 5).Value = period;
        command.Parameters.Add("@n", SqlDbType.VarChar, 10).Value = number;
        var value = await command.ExecuteScalarAsync();
        return value is null ? null : Convert.ToChar(value, CultureInfo.InvariantCulture);
    }

    /// <summary>取得合成資料庫中獎列數，確認故障注入未留下部分發布。</summary>
    private static Task<int> CountAwardsAsync(LocalDbFixture db) => CountAsync(db, "SELECT COUNT(*) FROM einv.AwardRecord");
    /// <summary>取得合成資料庫對帳列數以驗證唯一鍵冪等。</summary>
    private static Task<int> CountReconAsync(LocalDbFixture db) => CountAsync(db, "SELECT COUNT(*) FROM einv.ReconItem");
    private static async Task<int> CountAsync(LocalDbFixture db, string sql)
    {
        await using var connection = new SqlConnection(db.ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        return Convert.ToInt32(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
    }

    private static async Task<(string Reference, byte Kind)[]> ReadReconAsync(LocalDbFixture db, Guid seller)
    {
        await using var connection = new SqlConnection(db.ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand("SELECT SourceReference, DifferenceKind FROM einv.ReconItem WHERE SellerId=@s", connection);
        command.Parameters.Add("@s", SqlDbType.UniqueIdentifier).Value = seller;
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<(string, byte)>();
        while (await reader.ReadAsync()) rows.Add((reader.GetString(0), reader.GetByte(1)));
        return rows.ToArray();
    }

    /// <summary>逐筆提供固定候選，並可在已產生第一筆後注入來源故障。</summary>
    private sealed class FakeAwardSource(AwardListEntry[] entries, bool failAfterFirst = false) : IAwardListSource
    {
        public async IAsyncEnumerable<AwardListEntry> ReadAsync(SellerScope scope, string yearMonth,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            for (var index = 0; index < entries.Length; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                yield return entries[index];
                await Task.Yield();
                if (failAfterFirst) throw new IOException("Injected source failure.");
            }
        }
    }

    /// <summary>回傳合成帳冊項目，來源識別只供測試服務計算不可逆參照。</summary>
    private sealed class FakeLedger(InvoiceSourceEntry[] entries) : IInvoiceSourceLedger
    {
        public async IAsyncEnumerable<InvoiceSourceEntry> ReadAsync(SellerScope scope, DateOnly businessDate,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return entry;
                await Task.Yield();
            }
        }
    }
}
