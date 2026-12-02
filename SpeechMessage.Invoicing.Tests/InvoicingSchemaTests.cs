/*
檔案整體說明
目的與定位：保護 E1 SQL 結構在真正的本機 LocalDB 上可重套、精確防止重複且關聯不得跨賣方，並鎖定共通契約名稱。
主要功能與流程：每個測試以獨立夾具建立固定線別的合成庫。故障注入相同來源鍵、相同通道訂單編號、相同賣方發票號及跨賣方外鍵，直接核對 SQL Server 的錯誤碼或已持久列數。反射案例對正式共通組件驗證公開契約存在且無產品名稱。
使用邊界與維護：資料均為合成，沒有外部通道、實機帳密、真實發票或正式字軌。測試程式只等待本案操作，連線、命令與讀取器在每次查詢關閉，最後的 await using 由夾具核對排空、刪庫與資料檔。這些驗收僅證明離線契約。
*/
using System.Data;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using SpeechMessage.Invoicing.Database;
using SpeechMessage.Invoicing.TestSupport;
using Xunit;

namespace SpeechMessage.Invoicing.Tests;

/// <summary>直接測試 SQL 的唯一性及賣方關聯，以及真正核心組件的公開契約。</summary>
public sealed class InvoicingSchemaTests
{
    /// <summary>SQL Server 明確的自訂唯一規則或唯一索引衝突代號。</summary>
    private const int UniqueIndexViolation = 2601;

    /// <summary>SQL Server 明確的主鍵或唯一約束衝突代號。</summary>
    private const int UniqueConstraintViolation = 2627;

    /// <summary>兩個合成賣方，除了穩定識別及故意相異的來源代號，其留存欄位均可相同。</summary>
    private static readonly Guid SellerA = new("11000000-0000-0000-0000-000000000001");

    /// <summary>不信任呼叫端傳入 ID 的隔離反例所使用的另一合成賣方。</summary>
    private static readonly Guid SellerB = new("11000000-0000-0000-0000-000000000002");

    /// <summary>首次套用建立十四張表並登錄其所有目標索引，再於同一合成庫連續套用並同時試兩份連線。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task Schema_Apply_IsIdempotent()
    {
        await using var fixture = await LocalDbFixture.CreateAsync();
        await ApplyAsync(fixture);
        var before = await ReadShapeAsync(fixture);
        Assert.Equal(14, before.Tables);
        Assert.True(before.Objects > before.Tables);
        Assert.True(before.Indexes >= before.Tables);

        await ApplyAsync(fixture);
        Assert.Equal(before, await ReadShapeAsync(fixture));
        await Task.WhenAll(ApplyAsync(fixture), ApplyAsync(fixture));
        Assert.Equal(before, await ReadShapeAsync(fixture));
    }

    /// <summary>
    /// 在同一庫分別注入來源、通道訂單及賣方發票號的重複，
    /// 三個案例只改一個唯一鍵，核對 SQL 例外代碼與實際命中的約束，最後檢查合法記錄數。
    /// </summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task Schema_UniqueIndexes_RejectDuplicates()
    {
        await using var fixture = await LocalDbFixture.CreateAsync();
        await ApplyAsync(fixture);
        await SeedSellersAsync(fixture);
        await InsertInvoiceAsync(fixture, SellerA, "ref-one", "ORDER1", "DEV-1");

        await RejectDuplicateAsync(fixture, SellerA, "ref-one", "ORDER2", "DEV-2", "UQ_EiInvoice_Source");
        await RejectDuplicateAsync(fixture, SellerB, "ref-two", "ORDER1", "DEV-2", "UQ_EiInvoice_ChannelOrderNo");
        await RejectDuplicateAsync(fixture, SellerA, "ref-two", "ORDER2", "DEV-1", "UX_EiInvoice_SellerNumber");

        await InsertInvoiceAsync(fixture, SellerB, "ref-one", "ORDER2", "DEV-1");
        Assert.Equal(2, await CountAsync(fixture, "SELECT COUNT(*) FROM einv.Invoice"));
    }

    /// <summary>直接從系統中繼資料核對十四張表與不可空的 SellerId，非同名欄位或空資料集合無法冒充成功。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task Schema_EveryTable_HasSellerId()
    {
        await using var fixture = await LocalDbFixture.CreateAsync();
        await ApplyAsync(fixture);

        const string query =
            """
            SELECT COUNT(*) FROM sys.tables AS t
            JOIN sys.columns AS c ON c.object_id = t.object_id
            WHERE t.schema_id = SCHEMA_ID(N'einv') AND c.name = N'SellerId' AND c.is_nullable = 0;
            """;
        Assert.Equal(14, await CountAsync(fixture, query));
    }

    /// <summary>
    /// 模擬較早版結構未有賣方地址：重套後可儲存權威設定，舊列保持未設定而且不受其他賣方更新影響。
    /// 合成 LocalDB 由夾具排空及刪除，測試地址只用於本案。
    /// </summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task Schema_SellerAddressUpgrade_PreservesExistingProfiles()
    {
        await using var fixture = await LocalDbFixture.CreateAsync();
        await ApplyAsync(fixture);
        await SeedSellersAsync(fixture);
        await ExecuteAsync(fixture, """
            IF COL_LENGTH(N'einv.SellerProfile', N'Address') IS NOT NULL
                ALTER TABLE einv.SellerProfile DROP COLUMN Address;
            """);
        await ApplyAsync(fixture);

        Assert.Equal(2, await CountAsync(fixture, "SELECT COUNT(*) FROM einv.SellerProfile WHERE Address IS NULL"));
        await ExecuteAsync(fixture,
            "UPDATE einv.SellerProfile SET Address = N'合成地址一號' WHERE SellerId = @seller;",
            new SqlParameter("@seller", SqlDbType.UniqueIdentifier) { Value = SellerA });
        await ApplyAsync(fixture);
        Assert.Equal(1, await CountAsync(fixture, "SELECT COUNT(*) FROM einv.SellerProfile WHERE Address = N'合成地址一號'"));
        Assert.Equal(1, await CountAsync(fixture, "SELECT COUNT(*) FROM einv.SellerProfile WHERE Address IS NULL"));
    }

    /// <summary>
    /// 刻意保持合成庫連線未排空。清理必須回報違規，隨後同名夾具仍能取得鎖並建庫。
    /// 測試在所有結果下都釋放自己的 SQL 連線，連線不會交給其他測試重用。
    /// </summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task Fixture_UndrainedSession_ReportsFailureAndDropsOwnedDatabase()
    {
        await using var fixture = await LocalDbFixture.CreateAsync();
        await using var connection = new SqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(async () => await fixture.DisposeAsync());
        Assert.Contains("Invoicing LocalDB baseline", failure.Message, StringComparison.Ordinal);
        Assert.Contains("SQL residual=False, file residual=0", failure.Message, StringComparison.Ordinal);
        await using var recreated = await LocalDbFixture.CreateAsync();
    }


    /// <summary>注入大小寫與尾端空白不同的三個來源，精確鍵應能保留合法的每筆業務來源。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task Schema_DistinctSourceKeys_PreserveOrdinalIdentity()
    {
        await using var fixture = await LocalDbFixture.CreateAsync();
        await ApplyAsync(fixture);
        await SeedSellersAsync(fixture);
        await InsertInvoiceAsync(fixture, SellerA, "source", "ORDER1", null);
        await InsertInvoiceAsync(fixture, SellerA, "Source", "ORDER2", null);
        await InsertInvoiceAsync(fixture, SellerA, "source ", "ORDER3", null);
        Assert.Equal(3, await CountAsync(fixture, "SELECT COUNT(*) FROM einv.Invoice"));
    }

    /// <summary>將賣方 B 的明細關聯到賣方 A 的發票，外鍵必須拒絕並使目標表維持空。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task Schema_CrossSellerForeignKey_RejectsInvoiceLine()
    {
        await using var fixture = await LocalDbFixture.CreateAsync();
        await ApplyAsync(fixture);
        await SeedSellersAsync(fixture);
        var invoice = await InsertInvoiceAsync(fixture, SellerA, "same-seller-only", "ORDER1", null);
        const string sql =
            """
            INSERT einv.InvoiceLine (InvoiceId, Seq, SellerId, Description, Quantity, UnitPrice, Amount)
            VALUES (@invoice, 1, @seller, N'合成品項', 1, 1, 1);
            """;

        var error = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(fixture, sql,
            new SqlParameter("@invoice", SqlDbType.UniqueIdentifier) { Value = invoice },
            new SqlParameter("@seller", SqlDbType.UniqueIdentifier) { Value = SellerB }));

        Assert.Equal(547, error.Number);
        Assert.Contains("FK_EiInvoiceLine_Invoice", error.Message, StringComparison.Ordinal);
        Assert.Equal(0, await CountAsync(fixture, "SELECT COUNT(*) FROM einv.InvoiceLine"));
    }

    /// <summary>
    /// 預建缺欄位的合成折讓表，使初始化在已建立賣方、發票及明細後失敗，
    /// 驗證交易回滾保留既有表、清除本次已建立的表，而且借入的 SQL 連線仍可使用。
    /// </summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task Schema_Apply_WhenDependencyInvalid_RollsBackNewTables()
    {
        await using var fixture = await LocalDbFixture.CreateAsync();
        await ExecuteAsync(fixture, "EXEC(N'CREATE SCHEMA einv'); CREATE TABLE einv.Allowance (FaultMarker int NULL);");
        await using var connection = new SqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();

        var failure = await Assert.ThrowsAsync<SqlException>(() => InvoicingSchema.ApplyAsync(connection));
        Assert.Contains(failure.Errors.Cast<SqlError>(), item => item.Number is 1750 or 1770 or 1776);

        await using var probe = new SqlCommand(
            "SELECT COUNT(*) FROM sys.tables WHERE schema_id = SCHEMA_ID(N'einv')", connection) { CommandTimeout = 10 };
        Assert.Equal(1, await probe.ExecuteScalarAsync());
        probe.CommandText = "SELECT COUNT(*) FROM sys.tables WHERE schema_id = SCHEMA_ID(N'einv') AND name = N'Allowance'";
        Assert.Equal(1, await probe.ExecuteScalarAsync());
    }

    /// <summary>
    /// 檢查所有 einv 外鍵均顯式從 SellerId 指向父表的 SellerId。
    /// 只憑全域資料列 ID 建置的外鍵會被固定診斷查出，避免未測到的子表可跨賣方寫入。
    /// </summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task Schema_AllForeignKeys_IncludeSellerId()
    {
        await using var fixture = await LocalDbFixture.CreateAsync();
        await ApplyAsync(fixture);

        const string sql =
            """
            SELECT COUNT(*) FROM sys.foreign_keys AS f
            JOIN sys.tables AS t ON f.parent_object_id = t.object_id
            WHERE t.schema_id = SCHEMA_ID(N'einv') AND NOT EXISTS (
                SELECT 1 FROM sys.foreign_key_columns AS fc
                WHERE fc.constraint_object_id = f.object_id
                AND COL_NAME(fc.parent_object_id, fc.parent_column_id) = N'SellerId'
                AND COL_NAME(fc.referenced_object_id, fc.referenced_column_id) = N'SellerId');
            """;
        Assert.Equal(0, await CountAsync(fixture, sql));
    }

    /// <summary>正式組件的公開型別及宣告成員都須產品中立；另外核對 E1 明列契約，避免空組件通過。</summary>
    [Fact]
    public void Contracts_NoProductWords()
    {
        var types = typeof(InvoicingSchema).Assembly.GetExportedTypes();
        var names = types.Select(type => type.Name).ToHashSet(StringComparer.Ordinal);
        string[] expected =
        [
            "InvoiceState", "OperationKind", "OutcomeKind", "ChannelResult", "IssueRequest", "InvoiceSnapshot",
            "InvoiceLine", "BuyerInfo", "CarrierChoice", "SellerScope", "SellerProfile", "IssueMode",
            "IInvoicingService", "IInvoiceChannel", "ChannelCapabilities", "IInvoiceStore", "IOutboxStore",
            "ITrackRangeStore", "ISellerProfileStore", "ISellerResolver", "ISellerCredentialProvider",
            "IInvoicingCallerScope", "IPlatformQueryClient", "IAwardListSource", "IInvoiceSourceLedger"
        ];
        Assert.All(expected, name => Assert.Contains(name, names));
        var forbidden = new Regex("Church|GoodShepherd|GoodButler|GoodGuild|教會|好牧人|好管家|好學會",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
        foreach (var type in types)
        {
            Assert.DoesNotMatch(forbidden, type.FullName ?? type.Name);
            Assert.All(type.GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static |
                BindingFlags.DeclaredOnly), member => Assert.DoesNotMatch(forbidden, member.Name));
        }
    }

    /// <summary>每次以獨立短生命週期連線呼叫真實初始化；併行案例不共享連線。</summary>
    private static async Task ApplyAsync(LocalDbFixture fixture)
    {
        await using var connection = new SqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await InvoicingSchema.ApplyAsync(connection);
    }

    /// <summary>透過 SQL 實際觀察表、所有構件及索引計數，而非推斷程式有執行 DDL。</summary>
    private static async Task<(int Tables, int Objects, int Indexes)> ReadShapeAsync(LocalDbFixture fixture)
    {
        const string sql =
            """
            SELECT (SELECT COUNT(*) FROM sys.tables WHERE schema_id = SCHEMA_ID(N'einv')),
                (SELECT COUNT(*) FROM sys.objects WHERE schema_id = SCHEMA_ID(N'einv')),
                (SELECT COUNT(*) FROM sys.indexes AS i JOIN sys.tables AS t ON i.object_id = t.object_id
                    WHERE t.schema_id = SCHEMA_ID(N'einv') AND i.index_id > 0);
            """;
        await using var connection = new SqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = 10 };
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return (reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2));
    }

    /// <summary>以兩個明顯的合成身分建賣方；沒有來自使用者的設定或正式資料。</summary>
    private static Task SeedSellersAsync(LocalDbFixture fixture)
    {
        const string sql =
            """
            INSERT einv.SellerProfile (SellerId, Product, SellerKind, TaxId, DisplayName, ChannelName, IssueMode, Environment)
            VALUES (@first, 'TESTA', 0, '00000000', N'合成賣方', 'Fake', 0, 0),
                   (@second, 'TESTB', 0, '00000000', N'合成賣方', 'Fake', 0, 0);
            """;
        return ExecuteAsync(fixture, sql,
            new SqlParameter("@first", SqlDbType.UniqueIdentifier) { Value = SellerA },
            new SqlParameter("@second", SqlDbType.UniqueIdentifier) { Value = SellerB });
    }

    /// <summary>只寫入此測試擁有的合成庫；唯一性錯誤直接傳回測試，無資料重試或另外產生識別。</summary>
    private static async Task<Guid> InsertInvoiceAsync(LocalDbFixture fixture, Guid seller, string source,
        string order, string? number)
    {
        const string sql =
            """
            INSERT einv.Invoice (InvoiceId, SellerId, SourceKind, SourceId, ChannelOrderNo, InvoiceNumber,
                State, TotalAmount, CreatedAtUtc)
            VALUES (@id, @seller, N'合成收費', @source, @order, @number, 0, 1, '2026-12-02T00:00:00+00:00');
            """;
        var id = Guid.NewGuid();
        await ExecuteAsync(fixture, sql,
            new SqlParameter("@id", SqlDbType.UniqueIdentifier) { Value = id },
            new SqlParameter("@seller", SqlDbType.UniqueIdentifier) { Value = seller },
            new SqlParameter("@source", SqlDbType.NVarChar, 180) { Value = source },
            new SqlParameter("@order", SqlDbType.VarChar, 50) { Value = order },
            new SqlParameter("@number", SqlDbType.VarChar, 10) { Value = (object?)number ?? DBNull.Value });
        return id;
    }

    /// <summary>確認精準撞到指定約束；其他失敗不得通過防重複測試。</summary>
    private static async Task RejectDuplicateAsync(LocalDbFixture fixture, Guid seller, string source,
        string order, string number, string constraint)
    {
        var error = await Assert.ThrowsAsync<SqlException>(() =>
            InsertInvoiceAsync(fixture, seller, source, order, number));
        Assert.True(error.Number is UniqueIndexViolation or UniqueConstraintViolation);
        Assert.Contains(constraint, error.Message, StringComparison.Ordinal);
    }

    /// <summary>一次本機測試查詢只持有一次獨立連線，回傳 SQL 提供的整數計數。</summary>
    private static async Task<int> CountAsync(LocalDbFixture fixture, string sql)
    {
        await using var connection = new SqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = 10 };
        return (int)(await command.ExecuteScalarAsync() ?? throw new InvalidOperationException("SQL count was missing."));
    }

    /// <summary>在本案夾具內執行固定合成 SQL；即使寫入被拒絕，也先釋放命令與連線。</summary>
    private static async Task ExecuteAsync(LocalDbFixture fixture, string sql, params SqlParameter[] parameters)
    {
        await using var connection = new SqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = 10 };
        command.Parameters.AddRange(parameters);
        await command.ExecuteNonQueryAsync();
    }
}
