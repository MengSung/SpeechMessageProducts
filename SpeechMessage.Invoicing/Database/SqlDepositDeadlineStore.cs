/*
檔案整體說明
目的與定位：從已驗證賣方的到期索引批次取出紅燈事件，以每張發票一次的資料庫事件作為告警依據。
主要功能與流程：先以賣方、產品、型態及租戶驗證範圍，只處理已開立仍未存證的發票，舊列缺期限時依開立日期在查詢內換算。交易內檢查是否有相同告警、寫入原發票的稽核事件，以固定唯一索引守住紅燈。每輪讀取有界的待通知事件，通知受理後才追加接受時間。
使用邊界與維護：通報僅帶賣方內部資料庫代碼、事件識別及筆數，不讀取票號、買方、憑證、密鑰或 Session。每批僅持有短連線及交易，資源在呼叫返回時釋放。交易中斷會回滾且可在下一次排程重新檢查；每筆通知由短 SQL 列鎖序列化，只在鎖內同步交給有界診斷入口。提交結果不明時沿用同一事件識別；診斷及 SQL 是獨立副作用。
*/
using System.Collections.Immutable;
using System.Data;
using Microsoft.Data.SqlClient;
using SpeechMessage.Invoicing.Models;

namespace SpeechMessage.Invoicing.Database;

/// <summary>以本次 SQL 提交的稽核主鍵及同賣方內部 ID 表示一筆紅燈觸發。</summary>
/// <param name="EventId">環境內持久化的事件識別，可用於追蹤本筆警報。</param>
/// <param name="SellerId">已驗證賣方的內部代碼。</param>
/// <param name="OccurredAtUtc">第一次偵測紅燈的持久事件時間。</param>
public sealed record InvoiceDeadlineIncident(Guid EventId, Guid SellerId, DateTimeOffset OccurredAtUtc);

/// <summary>擁有同賣方的紅燈告警去重交易；每輪排程建立獨立使用範圍。</summary>
/// <param name="connectionString">由可信組合根提供的資料庫，排程帶入的值無法更換它。</param>
public sealed class SqlDepositDeadlineStore(string connectionString)
{
    /// <summary>單輪最多保存的事件數，避免發票量突增時延長資料庫寫鎖。</summary>
    public const int BatchSize = 64;

    /// <summary>建立新紅燈後讀取同賣方待交付事件，原事件識別及原始時間保持固定。</summary>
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

            SELECT TOP (@batch) a.EventId, a.SellerId, a.OccurredAtUtc
            FROM einv.AuditEvent a
            WHERE a.SellerId = @seller AND a.EventKind = 'DepositDeadlineRed'
                AND a.NotificationAcceptedAtUtc IS NULL AND {SqlSellerScope.Exists}
            ORDER BY a.OccurredAtUtc, a.EventId;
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
                incidents.Add(new InvoiceDeadlineIncident(reader.GetGuid(0), reader.GetGuid(1), reader.GetDateTimeOffset(2)));
            }
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return incidents.ToImmutable();
    }
    /// <summary>序列化同賣方同一事件的交付。未被共用診斷接受時保留原事件給下一輪。</summary>
    /// <param name="scope">排程在伺服器重驗的賣方範圍。</param>
    /// <param name="eventId">本次候選事件識別，不可以換成外部指定的賣方。</param>
    /// <param name="publish">有界同步診斷入口，只接收去敏的固定告警值。</param>
    /// <param name="cancellationToken">控制讀取、等待和寫入；一旦通知受理，用 SQL 命令期限完成標記。</param>
    /// <returns>只有仍待通知且已被共用診斷接收的事件返回 true。</returns>
    public async Task<bool> PublishPendingAsync(SellerScope scope, Guid eventId,
        Func<InvoiceDeadlineIncident, bool> publish, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        using var command = new SqlCommand($"""
            SELECT a.OccurredAtUtc
            FROM einv.AuditEvent a WITH (UPDLOCK, HOLDLOCK)
            WHERE a.EventId = @id AND a.SellerId = @seller AND a.EventKind = 'DepositDeadlineRed'
                AND a.NotificationAcceptedAtUtc IS NULL AND {SqlSellerScope.Exists};
            """, connection, transaction) { CommandTimeout = 8 };
        SqlSellerScope.Bind(command, scope);
        command.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = eventId;
        if (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not DateTimeOffset occurred)
        {
            return false;
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (!publish(new InvoiceDeadlineIncident(eventId, scope.SellerId, occurred)))
        {
            return false;
        }

        // 診斷已接受後避免用工作取消截斷確認；命令本身保有短逾時。
        command.CommandText = """
            UPDATE einv.AuditEvent SET NotificationAcceptedAtUtc = SYSUTCDATETIME()
            WHERE EventId = @id AND SellerId = @seller AND EventKind = 'DepositDeadlineRed';
            """;
        await command.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
        await transaction.CommitAsync(CancellationToken.None).ConfigureAwait(false);
        return true;
    }

}
