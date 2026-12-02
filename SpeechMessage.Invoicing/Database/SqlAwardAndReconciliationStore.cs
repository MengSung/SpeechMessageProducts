/*
檔案整體說明
目的與定位：以既有 einv.AwardRecord、einv.Invoice 與 einv.ReconItem 實作 E6 中獎及收費帳冊對帳持久化；暫存字串候選欄位明確採用與持久鍵相同的 BIN2 定序，維持識別碼逐位元組精確相等。
主要流程：每個方法各自建立短生命週期 SQL 連線；中獎候選在 Serializable 交易中依完整賣方範圍與發票號碼關聯，確認不覆寫異類型既存資料後再批次新增。對帳發票按固定 +08:00 日期邊界查詢；所有差異候選已完整組成後，以唯一鍵範圍鎖定和交易原子插入。
使用邊界與維護：連線字串僅由組合根提供，不保留連線、使用者、Session 或來源明文。每次操作自有 connection、transaction、command、reader，逾時固定；取消及例外由未提交交易 Dispose 回滾。SQL 每次重新核對 SellerScope 的賣方、產品、種類及租戶，發票關聯使用同賣方複合外鍵。
失敗與驗證：交易中任一候選衝突、取消或 SQL 故障即停止且回滾整批。對帳只接受 SHA-256 摘要，不接受或寫入原始 SourceId；唯一約束為跨程序最後防線。LocalDB 定向測試驗證故障零部分發布、賣方隔離、異類型保護與冪等。
*/
using System.Collections.Immutable;
using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Models;

namespace SpeechMessage.Invoicing.Database;

/// <summary>持久化 E0504 中獎結果與每日帳冊差異；不跨呼叫保存連線或來源資料。</summary>
/// <param name="connectionString">由組合根選定的核心 SQL 資料庫連線設定。</param>
public sealed class SqlAwardAndReconciliationStore(string connectionString) : IAwardAndReconciliationStore
{
    /// <summary>每批 VALUES 命令的最大列數，控制 SQL Server 參數數量並避免巨型命令緩衝。</summary>
    private const int BatchSize = 300;

    /// <summary>以同賣方發票號碼解析並發布名單；候選不匹配其他賣方，也不覆蓋異類型既存紀錄。</summary>
    public async Task<AwardMatchResult> PublishAwardsAsync(SellerScope scope, AwardPublication publication,
        CancellationToken cancellationToken)
    {
        ValidateScope(scope);
        ValidatePublication(publication);
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable,
            cancellationToken).ConfigureAwait(false);
        await EnsureSellerAsync(connection, transaction, scope, cancellationToken).ConfigureAwait(false);

        var matched = 0;
        var paper = 0;
        for (var offset = 0; offset < publication.Awards.Length; offset += BatchSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var batch = publication.Awards.Skip(offset).Take(BatchSize).ToArray();
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandTimeout = 30;
            var values = new List<string>(batch.Length);
            for (var index = 0; index < batch.Length; index++)
            {
                values.Add($"(@number{index}, @type{index})");
                Add(command, $"@number{index}", SqlDbType.VarChar, batch[index].InvoiceNumber, 10);
                Add(command, $"@type{index}", SqlDbType.Char, batch[index].ListType, 1);
            }

            command.CommandText = $"""
                DECLARE @matched TABLE (InvoiceId uniqueidentifier NOT NULL,
                    InvoiceNumber varchar(10) COLLATE Latin1_General_100_BIN2 NOT NULL,
                    AwardListType char(1) COLLATE Latin1_General_100_BIN2 NOT NULL);
                INSERT @matched (InvoiceId, InvoiceNumber, AwardListType)
                SELECT i.InvoiceId, i.InvoiceNumber, candidate.AwardListType
                FROM (VALUES {string.Join(",", values)}) candidate(InvoiceNumber, AwardListType)
                JOIN einv.Invoice i WITH (UPDLOCK, HOLDLOCK)
                  ON i.SellerId=@seller AND i.InvoiceNumber=candidate.InvoiceNumber COLLATE Latin1_General_100_BIN2 AND {SqlSellerScope.Exists};

                IF EXISTS (
                    SELECT 1 FROM @matched m
                    JOIN einv.AwardRecord a WITH (UPDLOCK, HOLDLOCK)
                      ON a.SellerId=@seller AND a.YearMonth=@period AND a.InvoiceNumber=m.InvoiceNumber
                    WHERE a.AwardListType <> m.AwardListType)
                    THROW 51020, 'An existing award list type conflicts with the incoming list.', 1;

                INSERT einv.AwardRecord (SellerId, YearMonth, InvoiceNumber, InvoiceId, AwardListType, CreatedAtUtc)
                SELECT @seller, @period, m.InvoiceNumber, m.InvoiceId, m.AwardListType, @now
                FROM @matched m
                WHERE NOT EXISTS (SELECT 1 FROM einv.AwardRecord a WITH (UPDLOCK, HOLDLOCK)
                    WHERE a.SellerId=@seller AND a.YearMonth=@period AND a.InvoiceNumber=m.InvoiceNumber);
                SELECT COUNT(*), SUM(CASE WHEN AwardListType='Y' THEN 1 ELSE 0 END) FROM @matched;
                """;
            SqlSellerScope.Bind(command, scope);
            Add(command, "@period", SqlDbType.Char, publication.YearMonth, 5);
            Add(command, "@now", SqlDbType.DateTimeOffset, DateTimeOffset.UtcNow);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                matched += reader.GetInt32(0);
                paper += reader.IsDBNull(1) ? 0 : reader.GetInt32(1);
            }
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new AwardMatchResult(matched, paper);
    }

    /// <summary>按 Asia/Taipei 業務日的瞬間區間取得同賣方發票，不載入買方欄位。</summary>
    public async Task<ImmutableArray<ReconciliationEntry>> ReadInvoicesAsync(SellerScope scope, DateOnly businessDate,
        CancellationToken cancellationToken)
    {
        ValidateScope(scope);
        var start = new DateTimeOffset(businessDate.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(8)).ToUniversalTime();
        var end = start.AddDays(1);
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandTimeout = 30;
        command.CommandText = $"""
            IF NOT EXISTS (SELECT 1 FROM einv.SellerProfile s WHERE s.SellerId=@seller AND s.Product=@scopeProduct
                AND DATALENGTH(s.Product)=DATALENGTH(@scopeProduct) AND s.SellerKind=@scopeKind
                AND (s.TenantId=@scopeTenant OR (s.TenantId IS NULL AND @scopeTenant IS NULL)))
                THROW 51021, 'The authorized seller scope is not available.', 1;
            SELECT SourceKind, SourceId, TotalAmount, InvoiceId
            FROM einv.Invoice
            WHERE SellerId=@seller AND CreatedAtUtc >= @start AND CreatedAtUtc < @end
              AND {SqlSellerScope.Exists}
            ORDER BY InvoiceId;
            """;
        SqlSellerScope.Bind(command, scope);
        Add(command, "@start", SqlDbType.DateTimeOffset, start);
        Add(command, "@end", SqlDbType.DateTimeOffset, end);
        var result = ImmutableArray.CreateBuilder<ReconciliationEntry>();
        await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess, cancellationToken)
            .ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(new ReconciliationEntry(reader.GetString(0), reader.GetString(1), reader.GetDecimal(2),
                reader.GetGuid(3)));
        }

        return result.ToImmutable();
    }

    /// <summary>在一個 Serializable 交易內鎖定既有唯一鍵並新增整批差異，取消或失敗不留下部分資料。</summary>
    public async Task<int> PublishDifferencesAsync(SellerScope scope, DateOnly businessDate,
        ImmutableArray<ReconciliationDifference> differences, CancellationToken cancellationToken)
    {
        ValidateScope(scope);
        if (differences.IsDefault) throw new ArgumentException("A complete difference candidate is required.", nameof(differences));
        ValidateDifferences(differences);
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable,
            cancellationToken).ConfigureAwait(false);
        await EnsureSellerAsync(connection, transaction, scope, cancellationToken).ConfigureAwait(false);
        var insertedOrPresent = 0;

        for (var offset = 0; offset < differences.Length; offset += BatchSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var batch = differences.Skip(offset).Take(BatchSize).ToArray();
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandTimeout = 30;
            var values = new List<string>(batch.Length);
            for (var index = 0; index < batch.Length; index++)
            {
                values.Add($"(@kind{index}, @reference{index}, @invoice{index}, @expected{index}, @observed{index})");
                var row = batch[index];
                Add(command, $"@kind{index}", SqlDbType.TinyInt, row.DifferenceKind);
                Add(command, $"@reference{index}", SqlDbType.VarChar, row.SourceReference, 64);
                Add(command, $"@invoice{index}", SqlDbType.UniqueIdentifier, (object?)row.InvoiceId ?? DBNull.Value);
                Add(command, $"@expected{index}", SqlDbType.Decimal, (object?)row.ExpectedAmount ?? DBNull.Value, precision: 20, scale: 0);
                Add(command, $"@observed{index}", SqlDbType.Decimal, (object?)row.ObservedAmount ?? DBNull.Value, precision: 20, scale: 0);
            }

            command.CommandText = $"""
                DECLARE @candidate TABLE (DifferenceKind tinyint NOT NULL,
                    SourceReference varchar(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
                    InvoiceId uniqueidentifier NULL, ExpectedAmount decimal(20,0) NULL, ObservedAmount decimal(20,0) NULL);
                INSERT @candidate VALUES {string.Join(",", values)};
                IF EXISTS (SELECT 1 FROM @candidate c WHERE NOT EXISTS (
                    SELECT 1 FROM einv.SellerProfile s WHERE s.SellerId=@seller AND s.Product=@scopeProduct
                      AND DATALENGTH(s.Product)=DATALENGTH(@scopeProduct) AND s.SellerKind=@scopeKind
                      AND (s.TenantId=@scopeTenant OR (s.TenantId IS NULL AND @scopeTenant IS NULL))))
                    THROW 51021, 'The authorized seller scope is not available.', 1;
                INSERT einv.ReconItem (ReconItemId, SellerId, InvoiceId, BusinessDate, DifferenceKind,
                    SourceReference, ExpectedAmount, ObservedAmount, RecordedAtUtc)
                SELECT NEWID(), @seller, c.InvoiceId, @businessDate, c.DifferenceKind, c.SourceReference,
                    c.ExpectedAmount, c.ObservedAmount, @now
                FROM @candidate c
                WHERE NOT EXISTS (
                    SELECT 1 FROM einv.ReconItem r WITH (UPDLOCK, HOLDLOCK)
                    WHERE r.SellerId=@seller AND r.BusinessDate=@businessDate
                      AND r.DifferenceKind=c.DifferenceKind AND r.SourceReference=c.SourceReference);
                SELECT COUNT(*) FROM @candidate;
                """;
            SqlSellerScope.Bind(command, scope);
            Add(command, "@businessDate", SqlDbType.Date, businessDate.ToDateTime(TimeOnly.MinValue));
            Add(command, "@now", SqlDbType.DateTimeOffset, DateTimeOffset.UtcNow);
            insertedOrPresent += Convert.ToInt32(
                await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return insertedOrPresent;
    }

    /// <summary>拒絕非伺服器解析的空賣方識別；完整範圍仍由 SQL 重新驗證。</summary>
    private static void ValidateScope(SellerScope scope)
    {
        if (scope is null || scope.SellerId == Guid.Empty) throw new UnauthorizedAccessException("An authorized invoice seller scope is required.");
    }

    /// <summary>在空候選或無匹配的路徑也於資料庫確認完整賣方範圍，避免錯誤 scope 被當成零筆成功。</summary>
    private static async Task EnsureSellerAsync(SqlConnection connection, SqlTransaction? transaction, SellerScope scope,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandTimeout = 15;
        command.CommandText = $"""
            SELECT CASE WHEN EXISTS (SELECT 1 FROM einv.SellerProfile s WHERE s.SellerId=@seller
                AND s.Product=@scopeProduct AND DATALENGTH(s.Product)=DATALENGTH(@scopeProduct)
                AND s.SellerKind=@scopeKind AND (s.TenantId=@scopeTenant OR (s.TenantId IS NULL AND @scopeTenant IS NULL)))
                THEN 1 ELSE 0 END;
            """;
        SqlSellerScope.Bind(command, scope);
        if (Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
                CultureInfo.InvariantCulture) != 1)
            throw new UnauthorizedAccessException("The authorized invoice seller scope is not available.");
    }

    /// <summary>持久層再次確認期別及候選鍵，避免其他呼叫端繞過服務驗證。</summary>
    private static void ValidatePublication(AwardPublication publication)
    {
        if (publication is null || publication.YearMonth is not { Length: 5 }
            || !publication.YearMonth.All(char.IsAsciiDigit) || publication.Awards.IsDefault)
            throw new ArgumentException("A validated award publication is required.", nameof(publication));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in publication.Awards)
        {
            if (row is null || row.InvoiceNumber is not { Length: 10 } || row.ListType is not ('A' or 'Y' or 'Z' or 'X')
                || !seen.Add(row.InvoiceNumber)) throw new ArgumentException("The award publication contains an invalid identity.", nameof(publication));
        }
    }

    /// <summary>只接受固定差異類型與完整 SHA-256 大寫十六進位參照，拒絕原始來源字串。</summary>
    private static void ValidateDifferences(ImmutableArray<ReconciliationDifference> differences)
    {
        var seen = new HashSet<(byte Kind, string Reference)>();
        foreach (var row in differences)
        {
            if (row is null || row.DifferenceKind is not (1 or 2)
                || row.SourceReference is not { Length: 64 } || !row.SourceReference.All(char.IsAsciiHexDigit)
                || !seen.Add((row.DifferenceKind, row.SourceReference))
                || row.DifferenceKind == 1 && (row.InvoiceId is not null || row.ExpectedAmount is null || row.ObservedAmount is not null)
                || row.DifferenceKind == 2 && (row.InvoiceId is null || row.ExpectedAmount is not null || row.ObservedAmount is null))
                throw new ArgumentException("The difference candidate contains an invalid or repeated identity.", nameof(differences));
        }
    }

    /// <summary>為固定 SQL 命令加入顯式型別參數，避免來源資料改變查詢結構。</summary>
    private static void Add(SqlCommand command, string name, SqlDbType type, object value, int size = 0,
        byte precision = 0, byte scale = 0)
    {
        var parameter = size > 0 ? command.Parameters.Add(name, type, size) : command.Parameters.Add(name, type);
        if (precision > 0) { parameter.Precision = precision; parameter.Scale = scale; }
        parameter.Value = value;
    }
}
