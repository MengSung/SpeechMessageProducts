/*
檔案整體說明
目的與定位：核對賣方、期別及可用餘額後，為測試字軌原子配號；保留領而未開立的號碼供期末清查。
主要功能與流程：在短交易從同賣方同一期的固定字軌 UPDATE … OUTPUT 取得舊下一號，再原子登記未開立紀錄。原發票確定使用該號碼時才解除跳號，碼流絕不倒退。
使用邊界與維護：連線字串從可信組合根給出，每次作業獨立建立交易、命令與讀取器，提交之前不發布配號。取消或失敗回滾交易；提交結果不明會留跳號，避免將已分配號碼歸還。僅處理 Test 環境，無秘密、個資、正式字軌或網路送件。LocalDB 驗證競爭、錯期與賣方範圍。
*/
using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Domain;
using SpeechMessage.Invoicing.Models;

namespace SpeechMessage.Invoicing.Database;

/// <summary>限定每次使用已驗證的同賣方字軌，號碼即使失敗也不可回收。</summary>
/// <param name="connectionString">同部署的可信 SQL 連線來源。</param>
/// <param name="clock">主機時鐘，記錄未使用保留的時間。</param>
public sealed class SqlTrackRangeStore(string connectionString, TimeProvider clock) : ITrackRangeStore
{
    /// <summary>只於期別、賣方、測試環境及餘額全部吻合時，提交下一號與待核銷紀錄。</summary>
    /// <param name="scope">主機重驗過的完整賣方範圍。</param>
    /// <param name="trackRangeId">伺服器指定的字軌主鍵。</param>
    /// <param name="invoiceTime">可信開立流程計畫使用的同一時間。</param>
    /// <param name="cancellationToken">取消尚未完成的本次 SQL 作業；提交不明時保留已消耗號碼。</param>
    /// <returns>唯一已分配號碼，或此區間沒有合法下一號時的空值。</returns>
    public Task<TrackNumber?> TakeNextAsync(SellerScope scope, Guid trackRangeId, DateTimeOffset invoiceTime,
        CancellationToken cancellationToken = default) =>
        TakeNextAsync(scope, trackRangeId, PeriodRules.YearMonth(invoiceTime), cancellationToken);

    /// <summary>同一字軌契約允許呼叫端傳入已依開立時間算出的合法五碼期別。</summary>
    public async Task<TrackNumber?> TakeNextAsync(SellerScope scope, Guid trackRangeId, string yearMonth,
        CancellationToken cancellationToken)
    {
        if (!ValidPeriod(yearMonth))
        {
            return null;
        }
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        using var command = new SqlCommand($"""
            DECLARE @allocated table (Prefix char(2) NOT NULL, Number int NOT NULL);
            UPDATE t SET NextNo = NextNo + 1
            OUTPUT deleted.TrackPrefix, deleted.NextNo INTO @allocated
            FROM einv.TrackRange t
            WHERE t.SellerId = @seller AND t.TrackRangeId = @range
                AND t.YearMonth = @period AND t.Environment = 0 AND t.NextNo <= t.EndNo
                AND t.TrackPrefix NOT LIKE '%[^A-Z]%'
                AND {SqlSellerScope.Exists}
                AND EXISTS (SELECT 1 FROM einv.SellerProfile p WHERE p.SellerId = t.SellerId AND p.Environment = 0)
                AND NOT EXISTS (
                    SELECT 1 FROM einv.TrackRange candidate
                    WHERE candidate.SellerId = t.SellerId AND candidate.TrackRangeId <> t.TrackRangeId
                        AND candidate.TrackPrefix = t.TrackPrefix AND candidate.Environment = 0
                        AND candidate.BeginNo <= t.EndNo AND candidate.EndNo >= t.BeginNo)
                AND NOT EXISTS (
                    SELECT 1 FROM einv.Invoice i
                    WHERE i.SellerId = t.SellerId AND i.InvoiceNumber =
                        CONCAT(t.TrackPrefix, RIGHT(CONCAT('00000000', t.NextNo), 8)));
            INSERT einv.SkippedNumber(SellerId, TrackRangeId, Number, RecordedAtUtc)
                SELECT @seller, @range, Number, @now FROM @allocated;
            SELECT Prefix, Number FROM @allocated;
            """, connection, transaction) { CommandTimeout = 8 };
        SqlSellerScope.Bind(command, scope);
        command.Parameters.Add("@range", SqlDbType.UniqueIdentifier).Value = trackRangeId;
        command.Parameters.Add("@period", SqlDbType.Char, 5).Value = yearMonth;
        command.Parameters.Add("@now", SqlDbType.DateTimeOffset).Value = clock.GetUtcNow();

        TrackNumber? allocation;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            allocation = await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
                ? new TrackNumber(trackRangeId, yearMonth, reader.GetString(0), reader.GetInt32(1))
                : null;
        }
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return allocation;
    }

    /// <summary>只有同賣方的確定開立紀錄與期別、字軌、號碼皆吻合，才移除待核銷標示。</summary>
    /// <param name="scope">已驗證的原賣方。</param>
    /// <param name="allocation">同賣方曾保留的配號。</param>
    /// <param name="invoice">從可信儲存端讀回的原發票。</param>
    /// <param name="cancellationToken">取消本次 SQL 核銷操作。</param>
    /// <returns>移除一筆待核銷紀錄時為 true；已移除或證據不符時為 false。</returns>
    public async Task<bool> ConfirmIssuedAsync(SellerScope scope, TrackNumber allocation, InvoiceSnapshot invoice,
        CancellationToken cancellationToken = default)
    {
        if (!ValidNumber(allocation) || invoice.Scope != scope || invoice.State is not (InvoiceState.Issued or InvoiceState.Deposited) ||
            invoice.IssuedAtUtc is not { } issued || PeriodRules.YearMonth(issued) != allocation.YearMonth ||
            !StringComparer.Ordinal.Equals(invoice.InvoiceNumber, Format(allocation)))
        {
            return false;
        }
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        using var command = new SqlCommand($"""
            DELETE sk FROM einv.SkippedNumber sk
            INNER JOIN einv.TrackRange tr ON tr.SellerId = sk.SellerId AND tr.TrackRangeId = sk.TrackRangeId
            WHERE sk.SellerId = @seller AND sk.TrackRangeId = @range AND sk.Number = @number
                AND tr.YearMonth = @period AND tr.TrackPrefix = @prefix AND tr.Environment = 0
                AND {SqlSellerScope.Exists}
                AND EXISTS (
                    SELECT 1 FROM einv.Invoice i
                    WHERE i.SellerId = sk.SellerId AND i.InvoiceId = @invoice AND i.InvoiceNumber = @formatted
                        AND i.IssuedAtUtc = @issued AND i.State IN (@issuedState, @depositedState));
            """, connection) { CommandTimeout = 8 };
        SqlSellerScope.Bind(command, scope);
        command.Parameters.Add("@range", SqlDbType.UniqueIdentifier).Value = allocation.TrackRangeId;
        command.Parameters.Add("@number", SqlDbType.Int).Value = allocation.Number;
        command.Parameters.Add("@period", SqlDbType.Char, 5).Value = allocation.YearMonth;
        command.Parameters.Add("@prefix", SqlDbType.Char, 2).Value = allocation.Prefix;
        command.Parameters.Add("@invoice", SqlDbType.UniqueIdentifier).Value = invoice.InvoiceId;
        command.Parameters.Add("@formatted", SqlDbType.VarChar, 10).Value = Format(allocation);
        command.Parameters.Add("@issued", SqlDbType.DateTimeOffset).Value = issued;
        command.Parameters.Add("@issuedState", SqlDbType.TinyInt).Value = (byte)InvoiceState.Issued;
        command.Parameters.Add("@depositedState", SqlDbType.TinyInt).Value = (byte)InvoiceState.Deposited;
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }
    /// <summary>為已保留號碼補上同賣方原發票識別，不能以其他期別或號碼創造一筆跳號。</summary>
    public async Task MarkSkippedAsync(SellerScope scope, TrackNumber number, Guid? invoiceId,
        DateTimeOffset recordedAtUtc, CancellationToken cancellationToken)
    {
        if (!ValidNumber(number) || invoiceId is null)
        {
            return; // 配號交易已持久化原始跳號；沒有後續關聯要更新。
        }
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        using var command = new SqlCommand($"""
            UPDATE sk SET InvoiceId = @invoice
            FROM einv.SkippedNumber sk
            INNER JOIN einv.TrackRange tr ON tr.SellerId = sk.SellerId AND tr.TrackRangeId = sk.TrackRangeId
            WHERE sk.SellerId = @seller AND sk.TrackRangeId = @range AND sk.Number = @number
                AND tr.YearMonth = @period AND tr.TrackPrefix = @prefix AND tr.Environment = 0
                AND sk.InvoiceId IS NULL AND sk.RecordedAtUtc <= @recorded
                AND {SqlSellerScope.Exists}
                AND EXISTS (SELECT 1 FROM einv.Invoice i WHERE i.SellerId = @seller AND i.InvoiceId = @invoice);
            """, connection) { CommandTimeout = 8 };
        SqlSellerScope.Bind(command, scope);
        command.Parameters.Add("@range", SqlDbType.UniqueIdentifier).Value = number.TrackRangeId;
        command.Parameters.Add("@period", SqlDbType.Char, 5).Value = number.YearMonth;
        command.Parameters.Add("@prefix", SqlDbType.Char, 2).Value = number.Prefix;
        command.Parameters.Add("@number", SqlDbType.Int).Value = number.Number;
        command.Parameters.Add("@invoice", SqlDbType.UniqueIdentifier).Value = invoiceId.Value;
        command.Parameters.Add("@recorded", SqlDbType.DateTimeOffset).Value = recordedAtUtc;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>限定受控字軌快照，避免 SqlClient 截斷跨號碼或期別的參數。</summary>
    private static bool ValidNumber(TrackNumber number) =>
        number.TrackRangeId != Guid.Empty && ValidPeriod(number.YearMonth) &&
        number.Prefix is { Length: 2 } && number.Prefix.All(char.IsAsciiLetterUpper) &&
        number.Number is >= 0 and <= 99_999_999;

    /// <summary>核對三碼民國年與雙數月，沒有額外空白或本地化數字。</summary>
    private static bool ValidPeriod(string? period) =>
        period is { Length: 5 } && period.AsSpan(0, 3).IndexOfAnyExceptInRange('0', '9') == -1 &&
        !period.StartsWith("000", StringComparison.Ordinal) &&
        period[3..] is "02" or "04" or "06" or "08" or "10" or "12";

    /// <summary>兩碼字軌接八碼整數，按既定格式比對原發票。</summary>
    private static string Format(TrackNumber number) =>
        string.Create(CultureInfo.InvariantCulture, $"{number.Prefix}{number.Number:D8}");

}
