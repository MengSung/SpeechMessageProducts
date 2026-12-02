/*
檔案整體說明
目的與定位：實作 E6 讀取 store，從電子發票 SQL schema 查詢精簡清單、持久時間軸證據、待處理工作與健康摘要。
主要功能與流程：每個公開呼叫建立並擁有一條 SqlConnection；每個命令都包含 SqlSellerScope.Exists 並呼叫 Bind，重新核對賣方、產品、型態與租戶。分頁採穩定 keyset 條件與受限 TOP，避免深頁 OFFSET 掃描；投影不選取買受人欄位、載具或秘密。Timeline 只從 Invoice.CreatedAtUtc 與 AuditEvent 取持久證據；Pending 將指定狀態、逾期存證及 ReconItem 以持久時間、資料庫 ID 和分類組成排序候選。
使用邊界與維護：Connection、Command、Reader 由當次方法確定釋放；所有 Open/Execute/Read 呼叫傳遞 CancellationToken，命令逾時固定 15 秒。候選集合完成讀取後才交服務做穩定 ID 驗證，SQL、取消或映射失敗不回傳部分集合。此檔不快取、不持有 Session、身份或跨請求資料；資料庫唯一主鍵衝突仍由服務 fail closed。
*/
using System.Collections.Immutable;
using System.Data;
using Microsoft.Data.SqlClient;
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Domain;
using SpeechMessage.Invoicing.Models;

namespace SpeechMessage.Invoicing.Database;

/// <summary>以每次擁有的 SQL 連線讀取賣方隔離的最小發票與待辦投影。</summary>
/// <param name="connectionString">主機指定的同一份發票資料庫設定。</param>
/// <param name="timeProvider">主機時鐘；診斷與合成測試可顯式注入假時鐘。</param>
public sealed class SqlInvoiceQueryStore(string connectionString, TimeProvider? timeProvider = null) : IInvoiceReadStore
{
    private const int CommandTimeoutSeconds = 15;
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;

    /// <inheritdoc />
    public async Task<InvoicePage> ListInvoicesAsync(SellerScope scope, InvoiceQuery query,
        CancellationToken cancellationToken)
    {
        ValidatePage(query.PageSize);
        using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandTimeout = CommandTimeoutSeconds;
        command.CommandText = $"""
            SELECT COUNT_BIG(1) FROM einv.Invoice i
            WHERE i.SellerId = @seller AND {SqlSellerScope.Exists};
            SELECT TOP (@takeCount) i.InvoiceId, i.SourceKind, i.State, i.CreatedAtUtc, i.InvoiceNumber, i.TotalAmount
            FROM einv.Invoice i
            WHERE i.SellerId = @seller AND {SqlSellerScope.Exists}
              AND (@beforeCreated IS NULL OR i.CreatedAtUtc < @beforeCreated
                   OR (i.CreatedAtUtc = @beforeCreated AND i.InvoiceId > @beforeInvoice))
            ORDER BY i.CreatedAtUtc DESC, i.InvoiceId ASC
            """;
        SqlSellerScope.Bind(command, scope);
        Add(command, "@beforeCreated", SqlDbType.DateTimeOffset, (object?)query.BeforeCreatedAtUtc ?? DBNull.Value);
        Add(command, "@beforeInvoice", SqlDbType.UniqueIdentifier, (object?)query.BeforeInvoiceId ?? DBNull.Value);
        Add(command, "@pageSize", SqlDbType.Int, query.PageSize);
        Add(command, "@takeCount", SqlDbType.Int, query.PageSize + 1);

        var rows = new List<InvoiceListItem>(query.PageSize + 1);
        int totalCount;
        await using (var reader = await command.ExecuteReaderAsync(CommandBehavior.Default, cancellationToken).ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                throw new InvalidDataException("The invoice count query returned no result row.");
            var count = reader.GetInt64(0);
            if (count > int.MaxValue) throw new InvalidDataException("The invoice result count exceeds the supported page contract.");
            totalCount = (int)count;
            if (!await reader.NextResultAsync(cancellationToken).ConfigureAwait(false))
                throw new InvalidDataException("The invoice page query returned no result set.");
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                rows.Add(new InvoiceListItem(reader.GetGuid(0), reader.GetString(1), (InvoiceState)reader.GetByte(2),
                    reader.GetDateTimeOffset(3), OptionalString(reader, 4), reader.GetDecimal(5)));
            }
        }

        return new InvoicePage(rows.ToImmutableArray(), totalCount);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<InvoiceTimelineEvidence>> GetTimelineEvidenceAsync(SellerScope scope,
        Guid invoiceId, CancellationToken cancellationToken)
    {
        using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandTimeout = CommandTimeoutSeconds;
        command.CommandText = $"""
            SELECT i.InvoiceId AS EvidenceId, i.InvoiceId, CONVERT(varchar(40), 'InvoiceCreated') AS EventKind,
                i.CreatedAtUtc AS OccurredAtUtc, CONVERT(varchar(64), NULL) AS EvidenceReference FROM einv.Invoice i
            WHERE i.SellerId = @seller AND i.InvoiceId = @invoice AND {SqlSellerScope.Exists}
            UNION ALL
            SELECT a.EventId, a.InvoiceId, a.EventKind, a.OccurredAtUtc, a.EvidenceReference FROM einv.AuditEvent a
            WHERE a.SellerId = @seller AND a.InvoiceId = @invoice AND {SqlSellerScope.Exists}
            ORDER BY OccurredAtUtc ASC, EvidenceId ASC;
            """;
        SqlSellerScope.Bind(command, scope);
        Add(command, "@invoice", SqlDbType.UniqueIdentifier, invoiceId);

        var events = new List<InvoiceTimelineEvidence>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            events.Add(new InvoiceTimelineEvidence(reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2),
                reader.GetDateTimeOffset(3), reader.IsDBNull(4) ? null : reader.GetString(4)));
        }

        return events.ToImmutableArray();
    }

    /// <inheritdoc />
    public async Task<PendingWorkPage> ListPendingWorkAsync(SellerScope scope,
        PendingWorkQuery query, CancellationToken cancellationToken)
    {
        ValidatePage(query.PageSize);
        using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandTimeout = CommandTimeoutSeconds;
        command.CommandText = $"""
            ;WITH Pending AS (
                SELECT i.InvoiceId AS WorkItemId, i.InvoiceId, CONVERT(tinyint, CASE i.State
                    WHEN 5 THEN 0 WHEN 6 THEN 1 WHEN 7 THEN 2 ELSE 3 END) AS WorkKind,
                    CONVERT(nvarchar(80), CASE i.State WHEN 5 THEN N'未知結果'
                        WHEN 6 THEN N'待修正' WHEN 7 THEN N'待人工核對' ELSE N'存證逾期' END) AS Title,
                    CONVERT(datetimeoffset(3), CASE WHEN i.State = 3 THEN i.DepositDueAtUtc ELSE i.CreatedAtUtc END) AS OccurredAtUtc,
                    CONVERT(decimal(20,0), NULL) AS Amount
                FROM einv.Invoice i
                WHERE i.SellerId = @seller AND {SqlSellerScope.Exists}
                  AND (i.State IN (5, 6, 7) OR (i.State = 3 AND i.DepositDueAtUtc < @now))
                UNION ALL
                SELECT r.ReconItemId, r.InvoiceId, CONVERT(tinyint, 4), CONVERT(nvarchar(80), N'對帳差異'),
                    r.RecordedAtUtc,
                    CASE WHEN r.ExpectedAmount IS NULL OR r.ObservedAmount IS NULL THEN NULL
                         ELSE r.ObservedAmount - r.ExpectedAmount END
                FROM einv.ReconItem r
                WHERE r.SellerId = @seller AND {SqlSellerScope.Exists}
            ), Counts AS (
                SELECT COUNT_BIG(1) AS TotalCount FROM Pending
            ), Paged AS (
                SELECT TOP (@takeCount) p.WorkItemId, p.InvoiceId, p.WorkKind, p.Title, p.OccurredAtUtc, p.Amount
                FROM Pending p
                WHERE (@beforeOccurred IS NULL OR p.OccurredAtUtc < @beforeOccurred
                    OR (p.OccurredAtUtc = @beforeOccurred AND (COALESCE(p.InvoiceId, p.WorkItemId) > @beforeId
                        OR (COALESCE(p.InvoiceId, p.WorkItemId) = @beforeId AND (p.WorkKind > @beforeKind
                            OR (p.WorkKind = @beforeKind AND p.WorkItemId > @beforeRowId))))))
                ORDER BY p.OccurredAtUtc DESC, COALESCE(p.InvoiceId, p.WorkItemId) ASC, p.WorkKind ASC, p.WorkItemId ASC
            )
            SELECT c.TotalCount, p.WorkItemId, p.InvoiceId, p.WorkKind, p.Title, p.OccurredAtUtc, p.Amount
            FROM Counts c LEFT JOIN Paged p ON 1 = 1
            ORDER BY p.OccurredAtUtc ASC, p.WorkItemId ASC;
            """;
        SqlSellerScope.Bind(command, scope);
        Add(command, "@now", SqlDbType.DateTimeOffset, clock.GetUtcNow());
        Add(command, "@beforeOccurred", SqlDbType.DateTimeOffset, (object?)query.BeforeOccurredAtUtc ?? DBNull.Value);
        Add(command, "@beforeId", SqlDbType.UniqueIdentifier, (object?)query.BeforeWorkItemId ?? DBNull.Value);
        Add(command, "@beforeKind", SqlDbType.TinyInt, query.BeforeKind.HasValue ? (byte)query.BeforeKind.Value : DBNull.Value);
        Add(command, "@beforeRowId", SqlDbType.UniqueIdentifier, (object?)query.BeforeStableRowId ?? DBNull.Value);
        Add(command, "@pageSize", SqlDbType.Int, query.PageSize);
        Add(command, "@takeCount", SqlDbType.Int, query.PageSize + 1);

        var rows = new List<PendingWorkItem>(query.PageSize + 1);
        int totalCount = -1;
        await using (var reader = await command.ExecuteReaderAsync(CommandBehavior.Default, cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var count = reader.GetInt64(0);
                if (count > int.MaxValue) throw new InvalidDataException("The pending-work count exceeds the supported page contract.");
                totalCount = (int)count;
                if (reader.IsDBNull(1)) continue;
                rows.Add(new PendingWorkItem(reader.GetGuid(1), reader.IsDBNull(2) ? null : reader.GetGuid(2),
                    (PendingWorkKind)reader.GetByte(3), reader.GetString(4), reader.GetDateTimeOffset(5),
                    reader.IsDBNull(6) ? null : reader.GetDecimal(6)));
            }
        }

        if (totalCount < 0) throw new InvalidDataException("The pending-work query returned no count row.");

        return new PendingWorkPage(rows.ToImmutableArray(), totalCount);
    }

    /// <inheritdoc />
    public async Task<InvoiceHealthCounts> GetHealthCountsAsync(SellerScope scope,
        CancellationToken cancellationToken)
    {
        using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandTimeout = CommandTimeoutSeconds;
        command.CommandText = $"""
            SELECT
                (SELECT COUNT_BIG(1) FROM einv.Invoice i WHERE i.SellerId = @seller AND i.State = 3
                    AND i.DepositDueAtUtc IS NOT NULL AND {SqlSellerScope.Exists}) AS PendingDepositCount,
                (SELECT MIN(i.DepositDueAtUtc) FROM einv.Invoice i WHERE i.SellerId = @seller AND i.State = 3
                    AND i.DepositDueAtUtc IS NOT NULL AND {SqlSellerScope.Exists}) AS NextDepositDueAtUtc,
                (SELECT COUNT_BIG(1) FROM einv.Invoice i WHERE i.SellerId = @seller AND i.State = 5
                    AND {SqlSellerScope.Exists}) AS UnknownCount,
                (SELECT COUNT_BIG(1) FROM einv.Invoice i WHERE i.SellerId = @seller AND i.State = 6
                    AND {SqlSellerScope.Exists}) AS NeedsFixCount,
                (SELECT COALESCE(SUM(CONVERT(bigint, r.EndNo) - r.NextNo + 1), 0) FROM einv.TrackRange r
                    WHERE r.SellerId = @seller AND r.YearMonth = @period AND r.NextNo <= r.EndNo
                      AND EXISTS (SELECT 1 FROM einv.SellerProfile profile WHERE profile.SellerId = @seller
                        AND profile.Environment = r.Environment) AND {SqlSellerScope.Exists}) AS TrackNumbersRemaining,
                (SELECT s.CredentialExpiresAtUtc FROM einv.SellerProfile s
                    WHERE s.SellerId = @seller AND {SqlSellerScope.Exists}) AS CredentialExpiresAtUtc,
                CONVERT(datetimeoffset(3), NULL) AS VoidCutoffAtUtc;
            """;
        SqlSellerScope.Bind(command, scope);
        Add(command, "@period", SqlDbType.Char, PeriodRules.YearMonth(clock.GetUtcNow()));
        await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SingleRow, cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            throw new InvalidDataException("The invoice health query returned no result row.");
        var pending = reader.GetInt64(0);
        var unknown = reader.GetInt64(2);
        var needsFix = reader.GetInt64(3);
        var remaining = reader.GetInt64(4);
        if (pending > int.MaxValue || unknown > int.MaxValue || needsFix > int.MaxValue)
            throw new InvalidDataException("The invoice health count exceeds the supported contract.");
        return new InvoiceHealthCounts((int)pending, reader.IsDBNull(1) ? null : reader.GetDateTimeOffset(1),
            (int)unknown, (int)needsFix, remaining, reader.IsDBNull(5) ? null : reader.GetDateTimeOffset(5),
            reader.IsDBNull(6) ? null : reader.GetDateTimeOffset(6));
    }

    /// <summary>防止繞過 service 的直接 store 呼叫要求無界或空頁。</summary>
    /// <param name="pageSize">每頁資料數量。</param>
    private static void ValidatePage(int pageSize)
    {
        if (pageSize is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(pageSize));
    }

    /// <summary>將 nullable SQL 欄位映射為 nullable .NET 字串，不把個資欄位帶入讀取模型。</summary>
    /// <param name="reader">當次讀取器。</param>
    /// <param name="ordinal">已選取投影欄位的位置。</param>
    /// <returns>資料庫字串或 null。</returns>
    private static string? OptionalString(SqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    /// <summary>為本次命令加入明確型別且不可由呼叫資料拼接的 SQL 參數。</summary>
    /// <param name="command">本次方法唯一擁有的 SQL 命令。</param>
    /// <param name="name">固定程式內參數名稱。</param>
    /// <param name="type">明確 SQL 型別。</param>
    /// <param name="value">純量參數值。</param>
    private static void Add(SqlCommand command, string name, SqlDbType type, object value) =>
        command.Parameters.Add(name, type).Value = value;
}
