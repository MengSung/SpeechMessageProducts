/*
檔案整體說明
目的與定位：列出同賣方已結束期別的測試字軌空白區間，作為 E0402 產生器的離線資料。
主要功能與流程：單一讀取以範圍與尚未成功使用的保留號列出事實，利用號碼遞增及原發票權威證據計算空白。
使用邊界與維護：無遠端傳輸、正式字軌、秘密或買方資料。可信部署的連線由本次命令唯一持有，依序釋放；取消即結束。超出有界容量時拒絕發布部分結果。
*/
using System.Collections.Immutable;
using System.Data;
using Microsoft.Data.SqlClient;
using SpeechMessage.Invoicing.Domain;
using SpeechMessage.Invoicing.Models;

namespace SpeechMessage.Invoicing.Database;

/// <summary>同賣方期別的一段連號空白區間，使用原字軌主鍵及前綴。</summary>
/// <param name="RangeId">原字軌持久主鍵。</param>
/// <param name="Prefix">原字軌前綴。</param>
/// <param name="Numbers">經檢核的連續空白閉區間。</param>
public sealed record BlankTrackItem(Guid RangeId, string Prefix, BlankTrackRange Numbers);

/// <summary>只讀取已結束期別的資料，使用同部署的可信 SQL 與時鐘。</summary>
/// <param name="connectionString">可信組合根選擇的 SQL 來源。</param>
/// <param name="clock">拒絕尚未結束的當期。</param>
public sealed class SqlBlankTrackReader(string connectionString, TimeProvider clock)
{
    /// <summary>一次處理有界的一期。已核實使用的號碼不因暫存跳號而錯列。</summary>
    public async Task<ImmutableArray<BlankTrackItem>> FindAsync(SellerScope scope, string yearMonth,
        CancellationToken cancellationToken = default)
    {
        if (yearMonth is not { Length: 5 } || !yearMonth.All(char.IsAsciiDigit) ||
            string.CompareOrdinal(yearMonth, PeriodRules.YearMonth(clock.GetUtcNow())) >= 0)
        {
            return [];
        }
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        using var command = new SqlCommand($"""
            IF EXISTS (
                SELECT 1 FROM einv.TrackRange pendingRange
                JOIN einv.SkippedNumber pendingSkip ON pendingSkip.SellerId = pendingRange.SellerId
                    AND pendingSkip.TrackRangeId = pendingRange.TrackRangeId AND pendingSkip.InvoiceId IS NOT NULL
                JOIN einv.Invoice pendingInvoice ON pendingInvoice.SellerId = pendingSkip.SellerId
                    AND pendingInvoice.InvoiceId = pendingSkip.InvoiceId
                WHERE pendingRange.SellerId = @seller AND pendingRange.YearMonth = @period
                    AND pendingRange.Environment = 0 AND pendingInvoice.State IN (1,2,5,7,8)
                    AND {SqlSellerScope.Exists})
            BEGIN
                THROW 51044, 'Invoice track contains an unresolved allocated number.', 1;
            END;

            SELECT TOP (25001) t.TrackRangeId, t.TrackPrefix, t.BeginNo, t.EndNo, t.NextNo, s.Number
            FROM einv.TrackRange t
            LEFT JOIN einv.SkippedNumber s ON s.SellerId = t.SellerId AND s.TrackRangeId = t.TrackRangeId
                AND (s.InvoiceId IS NULL OR EXISTS (
                    SELECT 1 FROM einv.Invoice failedInvoice WHERE failedInvoice.SellerId = s.SellerId
                        AND failedInvoice.InvoiceId = s.InvoiceId AND failedInvoice.State = 6
                        AND failedInvoice.IssuedAtUtc IS NULL))
                AND NOT EXISTS (
                    SELECT 1 FROM einv.Invoice i
                    WHERE i.SellerId = t.SellerId AND i.State <> 6 AND
                        (i.InvoiceNumber = CONCAT(t.TrackPrefix, RIGHT(CONCAT('00000000', s.Number), 8)) OR
                         i.InvoiceId = s.InvoiceId))
            WHERE t.SellerId = @seller AND t.YearMonth = @period AND t.Environment = 0
                AND {SqlSellerScope.Exists}
                AND EXISTS (SELECT 1 FROM einv.SellerProfile p WHERE p.SellerId = t.SellerId AND p.Environment = 0)
            ORDER BY t.TrackRangeId, s.Number;
            """, connection) { CommandTimeout = 10 };
        SqlSellerScope.Bind(command, scope);
        command.Parameters.Add("@period", SqlDbType.Char, 5).Value = yearMonth;
        var rows = new Dictionary<Guid, TrackRow>();
        var count = 0;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (++count > 25_000)
            {
                throw new InvalidOperationException("The invoice period exceeds the bounded blank range query.");
            }
            var id = reader.GetGuid(0);
            if (!rows.TryGetValue(id, out var track))
            {
                track = new TrackRow(reader.GetString(1), reader.GetInt32(2), reader.GetInt32(3), reader.GetInt32(4), []);
                rows.Add(id, track);
            }
            if (!reader.IsDBNull(5))
            {
                track.Skipped.Add(reader.GetInt32(5));
            }
        }
        return rows.SelectMany(entry => BlankTrackCalculator.Calculate(entry.Value.Begin, entry.Value.End,
                entry.Value.Next, entry.Value.Skipped)
            .Select(range => new BlankTrackItem(entry.Key, entry.Value.Prefix, range))).ToImmutableArray();
    }

    /// <summary>一次有界讀取的純資料，不保留 SQL 讀取器或跨業務分享集合。</summary>
    private sealed record TrackRow(string Prefix, int Begin, int End, int Next, List<int> Skipped);
}
