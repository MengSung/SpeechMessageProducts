/*
檔案整體說明
目的與定位：電子發票核心的 SQL 意圖、外部登錄與同賣方工作讀取入口。
主要功能與流程：以固定欄位寫入已驗證賣方的新發票，將明細以單一 SQL 批次寫入。Managed 模式在同一交易另寫入原始操作與 Outbox。唯一鍵競爭先回滾，再以完整賣方與來源鍵取得既有意圖。查詢資料轉為不可變快照。
使用邊界與維護：連線設定只由組合根提供，本實例不保留 SqlConnection、交易、買方、會話、取消註冊或通道秘密。每次作業獨立連線、固定逾時與先釋放資料讀取器再釋放命令的順序；未提交交易會回滾。資料庫唯一性跨程序，所有讀寫以可信賣方判定，診斷不可輸出原始唯一鍵或買方。用 LocalDB 驗證並行、回滾及同名不同來源各自保留。
*/
using System.Collections.Immutable;
using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Models;

namespace SpeechMessage.Invoicing.Database;

/// <summary>產品 SQL 內的共通發票儲存。組合根選定資料庫，本類負責每次短生命週期的連線與交易。</summary>
/// <param name="connectionString">組合根從授權設定取得的連線資訊，禁止從 HTTP 或發票資料提供。</param>
public sealed class SqlInvoiceStore(string connectionString) : IInvoiceStore
{
    /// <summary>發票列的固定映射順序，後續查詢可重用同一份投影而不降低賣方限制。</summary>
    private const string InvoiceColumns = """
        InvoiceId, ChannelOrderNo, State, SourceKind, SourceId, CarrierChoice, BuyerName, BuyerTaxId,
        BuyerEmail, CarrierCode, DonateCode, PrintRequested, TotalAmount, SalesAmount, FreeTaxSalesAmount,
        ZeroTaxSalesAmount, TaxAmount, DiscountAmount, TaxType, TaxRate, CreatedAtUtc, InvoiceNumber,
        RandomCode, IssuedAtUtc, DepositedAtUtc, DepositDueAtUtc, RowVersion
        """;

    /// <summary>在同一交易插入開立意圖、明細、原始操作與單一工作，來源競爭者讀回相同結果。</summary>
    /// <param name="scope">伺服器解析的完整賣方範圍。</param>
    /// <param name="intent">已驗證的不可變候選及同一操作冪等鍵。</param>
    /// <param name="cancellationToken">有限生命週期的 SQL 作業取消訊號。</param>
    /// <returns>本次成功的意圖或原始存在的同賣方意圖。</returns>
    public Task<InvoiceSnapshot> InsertIssueOrReadAsync(SellerScope scope, IssueIntent intent,
        CancellationToken cancellationToken) => WriteAsync(scope, intent.Invoice, intent, cancellationToken);

    /// <summary>原子登錄外部票號及明細，不新增送件；不同來源使用同票號由持久層拒絕。</summary>
    /// <param name="scope">伺服器解析的完整賣方範圍。</param>
    /// <param name="invoice">本次欲登錄的外部開立快照。</param>
    /// <param name="cancellationToken">有限生命週期的 SQL 作業取消訊號。</param>
    /// <returns>本次登錄或同來源同票號的原快照。</returns>
    public Task<InvoiceSnapshot> RegisterExternalAsync(SellerScope scope, InvoiceSnapshot invoice,
        CancellationToken cancellationToken) => WriteAsync(scope, invoice, null, cancellationToken);

    /// <summary>同一賣方以穩定 ID 讀取不可變發票及明細，跨賣方 ID 不披露是否存在。</summary>
    /// <param name="scope">伺服器解析的完整賣方範圍。</param>
    /// <param name="invoiceId">伺服器發布過的持久發票識別。</param>
    /// <param name="cancellationToken">取消後先關閉讀取器與連線。</param>
    /// <returns>同賣方已存在發票或空值。</returns>
    public async Task<InvoiceSnapshot?> FindAsync(SellerScope scope, Guid invoiceId,
        CancellationToken cancellationToken)
    {
        using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return await ReadInvoiceAsync(connection, scope, invoiceId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>依同一賣方與唯一操作讀取附有原發票的固定工作快照。</summary>
    /// <param name="scope">伺服器解析的完整賣方範圍。</param>
    /// <param name="operationId">原始操作主鍵。</param>
    /// <param name="cancellationToken">取消後先關閉讀取器與連線。</param>
    /// <returns>同賣方原操作與發票，找不到時回傳空值。</returns>
    public async Task<ChannelOperation?> FindOperationAsync(SellerScope scope, Guid operationId,
        CancellationToken cancellationToken)
    {
        using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandTimeout = 15;
        command.CommandText = """
            SELECT InvoiceId, IdempotencyKey, Kind, AllowanceId FROM einv.InvoiceOperation
            WHERE SellerId = @seller AND OperationId = @operation;
            """;
        Add(command, "@seller", SqlDbType.UniqueIdentifier, scope.SellerId);
        Add(command, "@operation", SqlDbType.UniqueIdentifier, operationId);

        Guid invoiceId;
        string operationKey;
        OperationKind kind;
        Guid? allowanceId;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) return null;
            invoiceId = reader.GetGuid(0);
            operationKey = reader.GetString(1);
            kind = (OperationKind)reader.GetByte(2);
            allowanceId = reader.IsDBNull(3) ? null : reader.GetGuid(3);
        }

        var invoice = await ReadInvoiceAsync(connection, scope, invoiceId, cancellationToken).ConfigureAwait(false);
        return invoice is null ? null : new ChannelOperation(operationId, operationKey, kind, invoice, allowanceId);
    }

    /// <summary>將外部與 Managed 共用的寫入限制放在同一交易邊界，完成後才公布結果。</summary>
    private async Task<InvoiceSnapshot> WriteAsync(SellerScope scope, InvoiceSnapshot invoice, IssueIntent? intent,
        CancellationToken cancellationToken)
    {
        if (invoice.Scope != scope || scope.SellerId == Guid.Empty)
        {
            throw new UnauthorizedAccessException("An authorized invoice seller scope is required.");
        }

        // 1205 明確表示伺服器已回滾整筆交易，才可有限重跑相同候選。逾時或其他提交不確定的錯誤不可重跑。
        for (var retry = 0; ; retry++)
        {
            try
            {
                return await WriteOnceAsync(scope, invoice, intent, cancellationToken).ConfigureAwait(false);
            }
            catch (SqlException error) when (error.Number == 1205 && retry < 3)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
        }
    }

    /// <summary>每輪寫入使用新連線與新交易；先釋放所有 SQL 資源才回到重試或讀回流程。</summary>
    private async Task<InvoiceSnapshot> WriteOnceAsync(SellerScope scope, InvoiceSnapshot invoice, IssueIntent? intent,
        CancellationToken cancellationToken)
    {
        using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false))
        {
            try
            {
                using var command = CreateInsertCommand(connection, transaction, invoice, intent);
                var version = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as byte[];
                if (version is null)
                {
                    throw new InvalidOperationException("The authorized seller's invoicing settings have changed.");
                }

                await InsertDetailsAsync(command, invoice, intent, cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return invoice with { Version = ImmutableArray.CreateRange(version) };
            }
            catch (SqlException conflict) when (conflict.Number is 2601 or 2627)
            {
                // 只有來源約束證明可能是相同意圖；其他約束直接傳回不含原值的衝突。
                if (!conflict.Message.Contains("'UQ_EiInvoice_Source'", StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("The invoice identifier conflicts with an existing operation.");
                }

                // 先離開交易及釋放寫鎖，再以完全相同的賣方、來源和位元組長度讀回。
            }
        }

        var existing = await FindSourceAsync(connection, scope, invoice.Request, cancellationToken).ConfigureAwait(false);
        if (existing is not null && (intent is not null || existing.InvoiceNumber == invoice.InvoiceNumber))
        {
            return existing;
        }

        throw new InvalidOperationException("The invoice identifier conflicts with an existing operation.");
    }

    /// <summary>為短交易固定參數型別與長度，並在同賣方設定仍有效時才寫入。</summary>
    private static SqlCommand CreateInsertCommand(SqlConnection connection, SqlTransaction transaction,
        InvoiceSnapshot invoice, IssueIntent? intent)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandTimeout = 15;
        command.CommandText = """
            INSERT einv.Invoice (InvoiceId, SellerId, SourceKind, SourceId, ChannelOrderNo, InvoiceNumber, State,
                BuyerKind, BuyerName, BuyerTaxId, BuyerEmail, CarrierChoice, CarrierCode, DonateCode, PrintRequested,
                SalesAmount, FreeTaxSalesAmount, ZeroTaxSalesAmount, TaxAmount, DiscountAmount,
                TotalAmount, TaxType, TaxRate, CreatedAtUtc, IssuedAtUtc)
            OUTPUT inserted.RowVersion
            SELECT @invoice, s.SellerId, @sourceKind, @sourceId, @orderNumber, @invoiceNumber, @state,
                @buyerKind, @buyerName, @buyerTaxId, @buyerEmail, @carrierChoice, @carrierCode, @donate, @print,
                @sales, @free, @zero, @tax, @discount, @total, @taxType, @taxRate, @created, @issued
            FROM einv.SellerProfile AS s WITH (HOLDLOCK)
            WHERE s.SellerId = @seller AND s.Product = @product AND s.SellerKind = @sellerKind
              AND (s.TenantId = @tenant OR (s.TenantId IS NULL AND @tenant IS NULL))
              AND ((@epoch IS NOT NULL AND s.IssueMode = 0 AND s.CredentialEpoch = @epoch)
                OR (@epoch IS NULL AND s.IssueMode IN (1, 2)));
            """;
        var input = invoice.Request;
        var buyer = input.Buyer;
        Add(command, "@seller", SqlDbType.UniqueIdentifier, invoice.Scope.SellerId);
        Add(command, "@product", SqlDbType.VarChar, invoice.Scope.Product, 32);
        Add(command, "@tenant", SqlDbType.UniqueIdentifier, invoice.Scope.TenantId);
        Add(command, "@sellerKind", SqlDbType.TinyInt, (byte)invoice.Scope.Kind);
        Add(command, "@epoch", SqlDbType.BigInt, intent?.CredentialEpoch);
        Add(command, "@invoice", SqlDbType.UniqueIdentifier, invoice.InvoiceId);
        Add(command, "@sourceKind", SqlDbType.NVarChar, input.SourceKind, 64);
        Add(command, "@sourceId", SqlDbType.NVarChar, input.SourceId, 180);
        Add(command, "@orderNumber", SqlDbType.VarChar, invoice.ChannelOrderNo, 50);
        Add(command, "@invoiceNumber", SqlDbType.VarChar, invoice.InvoiceNumber, 10);
        Add(command, "@state", SqlDbType.TinyInt, (byte)invoice.State);
        Add(command, "@buyerKind", SqlDbType.TinyInt, (byte)(buyer.Choice == CarrierChoice.CompanyTaxId ? 1 : 0));
        Add(command, "@buyerName", SqlDbType.NVarChar, buyer.Name, 120);
        Add(command, "@buyerTaxId", SqlDbType.Char, EmptyAsNull(buyer.TaxId), 8);
        Add(command, "@buyerEmail", SqlDbType.NVarChar, buyer.Email, 254);
        Add(command, "@carrierChoice", SqlDbType.TinyInt, (byte)buyer.Choice);
        Add(command, "@carrierCode", SqlDbType.NVarChar, EmptyAsNull(buyer.CarrierCode), 400);
        Add(command, "@donate", SqlDbType.VarChar, EmptyAsNull(buyer.DonationCode), 7);
        Add(command, "@print", SqlDbType.Bit, buyer.PrintRequested);
        Add(command, "@sales", SqlDbType.Decimal, input.SalesAmount);
        Add(command, "@free", SqlDbType.Decimal, input.FreeTaxSalesAmount);
        Add(command, "@zero", SqlDbType.Decimal, input.ZeroTaxSalesAmount);
        Add(command, "@tax", SqlDbType.Decimal, input.TaxAmount);
        Add(command, "@discount", SqlDbType.Decimal, input.DiscountAmount);
        Add(command, "@total", SqlDbType.Decimal, input.TotalAmount);
        Add(command, "@taxType", SqlDbType.TinyInt, input.TaxType);
        Add(command, "@taxRate", SqlDbType.Decimal, input.TaxRate);
        Add(command, "@created", SqlDbType.DateTimeOffset, invoice.CreatedAtUtc);
        Add(command, "@issued", SqlDbType.DateTimeOffset, invoice.IssuedAtUtc);
        return command;
    }

    /// <summary>明細單一批次綁定原賣方與發票；開立工作與明細共用本次既有交易。</summary>
    private static async Task InsertDetailsAsync(SqlCommand command, InvoiceSnapshot invoice, IssueIntent? intent,
        CancellationToken cancellationToken)
    {
        command.Parameters.Clear();
        command.CommandText = """
            INSERT einv.InvoiceLine (InvoiceId, Seq, SellerId, Description, Quantity, Unit, UnitPrice, Amount, TaxType)
            SELECT @invoice, l.Seq, @seller, l.Description, l.Quantity, l.Unit, l.UnitPrice, l.Amount, l.TaxType
            FROM OPENJSON(@lines) WITH (
                Seq smallint '$.Sequence', Description nvarchar(500), Quantity decimal(20,7),
                Unit nvarchar(20), UnitPrice decimal(20,7), Amount decimal(20,0), TaxType tinyint
            ) AS l;
            """;
        Add(command, "@invoice", SqlDbType.UniqueIdentifier, invoice.InvoiceId);
        Add(command, "@seller", SqlDbType.UniqueIdentifier, invoice.Scope.SellerId);
        Add(command, "@lines", SqlDbType.NVarChar, JsonSerializer.Serialize(invoice.Request.Lines), -1);

        if (intent is not null)
        {
            command.CommandText += """

                INSERT einv.InvoiceOperation (OperationId, SellerId, InvoiceId, Kind, KindSeq, IdempotencyKey, CreatedAtUtc)
                VALUES (@operation, @seller, @invoice, 0, 1, @operationKey, @created);
                INSERT einv.Outbox (OperationId, SellerId, CredentialEpoch, NextAttemptAtUtc)
                VALUES (@operation, @seller, @epoch, @created);
                """;
            Add(command, "@operation", SqlDbType.UniqueIdentifier, intent.OperationId);
            Add(command, "@operationKey", SqlDbType.VarChar, intent.OperationKey, 64);
            Add(command, "@epoch", SqlDbType.BigInt, intent.CredentialEpoch);
            Add(command, "@created", SqlDbType.DateTimeOffset, invoice.CreatedAtUtc);
        }

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>精確匹配原 SQL 唯一鍵，包含 SQL 一般字串比較會忽略的尾端空白差異。</summary>
    private static async Task<InvoiceSnapshot?> FindSourceAsync(SqlConnection connection, SellerScope scope,
        IssueRequest request, CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();
        command.CommandTimeout = 15;
        command.CommandText = """
            SELECT InvoiceId FROM einv.Invoice
            WHERE SellerId = @seller AND SourceKind = @kind AND SourceId = @source
              AND SourceKindByteLength = DATALENGTH(@kind) AND SourceIdByteLength = DATALENGTH(@source);
            """;
        Add(command, "@seller", SqlDbType.UniqueIdentifier, scope.SellerId);
        Add(command, "@kind", SqlDbType.NVarChar, request.SourceKind, 64);
        Add(command, "@source", SqlDbType.NVarChar, request.SourceId, 180);
        var found = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return found is Guid invoiceId
            ? await ReadInvoiceAsync(connection, scope, invoiceId, cancellationToken).ConfigureAwait(false)
            : null;
    }

    /// <summary>讀取同賣方的發票版本及不會在開立後變動的明細，不暴露借來的讀取器或 SQL 完成順序。</summary>
    private static async Task<InvoiceSnapshot?> ReadInvoiceAsync(SqlConnection connection, SellerScope scope,
        Guid invoiceId, CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();
        command.CommandTimeout = 15;
        command.CommandText =
            $"""
            SELECT {InvoiceColumns} FROM einv.Invoice WHERE SellerId = @seller AND InvoiceId = @invoice;
            SELECT Seq, Description, Quantity, UnitPrice, Amount, Unit, TaxType FROM einv.InvoiceLine
            WHERE SellerId = @seller AND InvoiceId = @invoice ORDER BY Seq;
            """;
        Add(command, "@seller", SqlDbType.UniqueIdentifier, scope.SellerId);
        Add(command, "@invoice", SqlDbType.UniqueIdentifier, invoiceId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) return null;

        var buyer = new BuyerInfo((CarrierChoice)reader.GetByte(5), OptionalString(reader, 6),
            OptionalString(reader, 7), OptionalString(reader, 8), OptionalString(reader, 9),
            OptionalString(reader, 10), reader.GetBoolean(11));
        var input = new IssueRequest(reader.GetString(3), reader.GetString(4), buyer, [],
            reader.GetDecimal(12), reader.GetDecimal(13), reader.GetDecimal(14), reader.GetDecimal(15),
            reader.GetDecimal(16), reader.GetDecimal(17), reader.GetByte(18), reader.GetDecimal(19));
        var snapshot = new InvoiceSnapshot(reader.GetGuid(0), scope, reader.GetString(1),
            (InvoiceState)reader.GetByte(2), input, reader.GetDateTimeOffset(20), OptionalString(reader, 21),
            OptionalString(reader, 22), OptionalDate(reader, 23), OptionalDate(reader, 24), OptionalDate(reader, 25),
            ImmutableArray.CreateRange(reader.GetFieldValue<byte[]>(26)));

        await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
        var lines = ImmutableArray.CreateBuilder<InvoiceLine>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            lines.Add(new InvoiceLine(reader.GetInt16(0), reader.GetString(1), reader.GetDecimal(2),
                reader.GetDecimal(3), reader.GetDecimal(4), OptionalString(reader, 5),
                reader.IsDBNull(6) ? null : reader.GetByte(6)));
        }

        return snapshot with { Request = input with { Lines = lines.ToImmutable() } };
    }

    /// <summary>以已知型別設定組合根 SQL 的參數，空值以 SQL NULL 傳遞。</summary>
    private static void Add(SqlCommand command, string name, SqlDbType type, object? value, int size = 0)
    {
        var parameter = size == 0 ? command.Parameters.Add(name, type) : command.Parameters.Add(name, type, size);
        parameter.Value = value ?? DBNull.Value;
    }

    /// <summary>選用字串依 SQL NULL 取值，避免將無值誤作欄位資料。</summary>
    private static string? OptionalString(SqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    /// <summary>無權威時間時保留空，避免推斷出虛構的開立或存證證據。</summary>
    private static DateTimeOffset? OptionalDate(SqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetDateTimeOffset(ordinal);

    /// <summary>未提供的選用碼在 SQL 保持空值，定長欄位不將空字串填成空格。</summary>
    private static string? EmptyAsNull(string? value) => string.IsNullOrEmpty(value) ? null : value;
}
