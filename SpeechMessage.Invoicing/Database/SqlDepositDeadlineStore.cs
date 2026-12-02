/*
檔案整體說明
目的與定位：從已驗證賣方的到期索引批次取出紅燈事件，以每張發票一次的資料庫事件作為告警依據。
主要功能與流程：先以賣方、產品、型態及租戶驗證範圍，只處理已開立仍未存證的發票，舊列缺期限時依開立日期在查詢內換算。交易內檢查是否有相同告警、寫入原發票的稽核事件，提交後發布去敏結果。最多返回一批穩定識別。
使用邊界與維護：通報僅帶賣方內部資料庫代碼、事件識別及筆數，不讀取票號、買方、憑證、密鑰或 Session。每批僅持有短連線及交易，資源在呼叫返回時釋放。交易中斷會回滾且可在下一次排程重新檢查；已保存的事件永久留在電子發票稽核表，排程重入不重複發出。
*/
using System.Collections.Immutable;
using System.Data;
using Microsoft.Data.SqlClient;
using SpeechMessage.Invoicing.Models;

namespace SpeechMessage.Invoicing.Database;

/// <summary>以本次 SQL 提交的稽核主鍵及同賣方內部 ID 表示一筆紅燈觸發。</summary>
/// <param name="EventId">環境內持久化的事件識別，可用於追蹤本筆警報。</param>
/// <param name="SellerId">已驗證賣方的內部代碼。</param>
public sealed record InvoiceDeadlineIncident(Guid EventId, Guid SellerId);

/// <summary>擁有同賣方的紅燈告警去重交易；每輪排程建立獨立使用範圍。</summary>
/// <param name="connectionString">由可信組合根提供的資料庫，排程帶入的值無法更換它。</param>
public sealed class SqlDepositDeadlineStore(string connectionString)
{
    /// <summary>單輪最多保存的事件數，避免發票量突增時延長資料庫寫鎖。</summary>
    public const int BatchSize = 64;

    /// <summary>同賣方本批次已持久化的紅燈事件；過去已通知或存證完成的列不發布第二次。</summary>
    /// <param name="scope">當次重新驗證的賣方範圍。</param>
    /// <param name="now">由主機時鐘取得的 UTC 掃描時間。</param>
    /// <param name="cancellationToken">排程器的本輪取消權杖。</param>
    /// <returns>提交成功的本批次警報。</returns>
    public async Task<ImmutableArray<InvoiceDeadlineIncident>> CollectRedAsync(SellerScope scope, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandTimeout = 10;
        command.CommandText = $"""
            INSERT einv.AuditEvent (EventId, SellerId, InvoiceId, EventKind, OccurredAtUtc)
            OUTPUT inserted.EventId, inserted.SellerId
            SELECT TOP (@batch) NEWID(), i.SellerId, i.InvoiceId, 'DepositDeadlineRed', @now
            FROM einv.Invoice i WITH (UPDLOCK, ROWLOCK)
            WHERE i.SellerId = @seller AND i.State = @issued AND i.DepositedAtUtc IS NULL
              AND (i.DepositDueAtUtc <= @threshold OR
                   (i.DepositDueAtUtc IS NULL AND i.IssuedAtUtc IS NOT NULL AND
                    DATEADD(millisecond, -1, CAST(DATEADD(day, 3,
                        CONVERT(date, i.IssuedAtUtc AT TIME ZONE 'Taipei Standard Time')) AS datetime2(3))
                        AT TIME ZONE 'Taipei Standard Time') <= @threshold))
              AND {SqlSellerScope.Exists}
              AND NOT EXISTS (
                SELECT 1 FROM einv.AuditEvent a WITH (UPDLOCK, HOLDLOCK)
                WHERE a.SellerId = i.SellerId AND a.InvoiceId = i.InvoiceId
                  AND a.EventKind = 'DepositDeadlineRed')
            ORDER BY i.DepositDueAtUtc, i.InvoiceId;
            """;
        SqlSellerScope.Bind(command, scope);
        command.Parameters.Add("@batch", SqlDbType.Int).Value = BatchSize;
        command.Parameters.Add("@now", SqlDbType.DateTimeOffset).Value = now.ToUniversalTime();
        command.Parameters.Add("@issued", SqlDbType.TinyInt).Value = (byte)InvoiceState.Issued;
        command.Parameters.Add("@threshold", SqlDbType.DateTimeOffset).Value = now.ToUniversalTime().AddHours(6);
        var incidents = ImmutableArray.CreateBuilder<InvoiceDeadlineIncident>(BatchSize);
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                incidents.Add(new InvoiceDeadlineIncident(reader.GetGuid(0), reader.GetGuid(1)));
            }
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return incidents.ToImmutable();
    }
}
