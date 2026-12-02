/*
檔案整體說明
目的與定位：SQL 送件佇列的領取與交還，保證不同主機不能同時持有同一有效租約。
主要功能與流程：在短交易核對賣方設定與憑證版次，由 SQL 鎖選取到期記錄、設定新租約並回傳實際儲存值。只以同賣方、同租約擁有者與期限交還，保留原作業的需查旗標。
使用邊界與維護：可信伺服器組合根選擇資料庫，呼叫端必須先確認賣方授權。每次呼叫只擁有獨立連線、交易與讀取器，成功交易提交後才發布不可變租約。失敗先排空並釋放資源；租約不確定時由固定截止回收。沒有秘密、買方或 Session 狀態。併行、租約過期與賣方隔離由 LocalDB 驗證。
*/
using System.Collections.Immutable;
using System.Data;
using Microsoft.Data.SqlClient;
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Models;

namespace SpeechMessage.Invoicing.Database;

/// <summary>共通資料庫的同賣方、有界領件與租約交還。</summary>
/// <param name="connectionString">受信任的組合根提供連線資訊，不接受發票或 HTTP 所傳的設定。</param>
public sealed class SqlOutboxStore(string connectionString) : IOutboxStore
{
    /// <summary>單次 SQL 鎖定與讀出的工作上限，與工作者內存容量一致。</summary>
    public const int MaximumBatchSize = 128;

    /// <summary>只傳回 SQL 原子領取並提交後的同賣方租約，排程資料不帶入日誌。</summary>
    /// <param name="scope">驗證過的該產品與賣方範圍。</param>
    /// <param name="owner">本批次由伺服器產生的工作擁有者。</param>
    /// <param name="nowUtc">工作時鐘現在時間，用以篩選排程及失效租約。</param>
    /// <param name="leaseUntilUtc">核准的租約截止。</param>
    /// <param name="batchSize">此次有界領取上限。</param>
    /// <param name="cancellationToken">取消本次請領，尚未確認的租約仍有截止。</param>
    /// <returns>同賣方已領取並且完整提交的租約。</returns>
    public async Task<ImmutableArray<OutboxLease>> ClaimAsync(SellerScope scope, Guid owner,
        DateTimeOffset nowUtc, DateTimeOffset leaseUntilUtc, int batchSize, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(batchSize, MaximumBatchSize);
        if (owner == Guid.Empty || scope.SellerId == Guid.Empty || leaseUntilUtc <= nowUtc ||
            leaseUntilUtc - nowUtc > TimeSpan.FromMinutes(5))
        {
            throw new ArgumentException("The invoice lease scope, owner and duration must be valid.");
        }

        var sql = $"""
            ;WITH Due AS (
                SELECT TOP (@batch) o.OperationId, o.LeaseOwner, o.LeaseUntilUtc, o.CredentialEpoch,
                    o.AttemptCount, o.QueryRequired
                FROM einv.Outbox o WITH (READPAST, UPDLOCK, ROWLOCK)
                WHERE o.SellerId = @seller AND o.NextAttemptAtUtc <= @now
                  AND (o.LeaseUntilUtc IS NULL OR o.LeaseUntilUtc <= @now)
                  AND {SqlSellerScope.Exists}
                  AND EXISTS (
                      SELECT 1 FROM einv.SellerProfile s WITH (HOLDLOCK)
                      WHERE s.SellerId = o.SellerId AND s.CredentialEpoch = o.CredentialEpoch AND s.TransmissionEnabled = 1
                        AND s.SellerKind = 0 AND s.Environment = 0 AND s.IssueMode = 0
                  )
                ORDER BY o.NextAttemptAtUtc, o.OperationId
            )
            UPDATE Due SET LeaseOwner = @owner, LeaseUntilUtc = @until
            OUTPUT inserted.OperationId, inserted.LeaseUntilUtc, inserted.CredentialEpoch,
                inserted.AttemptCount, inserted.QueryRequired;
            """;

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        // RepeatableRead 讓 READPAST 在啟用 READ_COMMITTED_SNAPSHOT 的部署也維持鎖式領件語意。
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(
            IsolationLevel.RepeatableRead, cancellationToken).ConfigureAwait(false);
        using var command = new SqlCommand(sql, connection, transaction) { CommandTimeout = 10 };
        SqlSellerScope.Bind(command, scope);
        command.Parameters.Add("@owner", SqlDbType.UniqueIdentifier).Value = owner;
        command.Parameters.Add("@batch", SqlDbType.Int).Value = batchSize;
        command.Parameters.Add("@now", SqlDbType.DateTimeOffset).Value = nowUtc.ToUniversalTime();
        command.Parameters.Add("@until", SqlDbType.DateTimeOffset).Value = leaseUntilUtc.ToUniversalTime();

        var leases = ImmutableArray.CreateBuilder<OutboxLease>(batchSize);
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                leases.Add(new OutboxLease(reader.GetGuid(0), owner, reader.GetDateTimeOffset(1),
                    reader.GetInt64(2), reader.GetInt32(3), reader.GetBoolean(4)));
            }
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return leases.Count == 0 ? [] : leases.ToImmutable();
    }

    /// <summary>交還目前仍匹配的租約；接手者、換版或其他賣方的工作都不受影響。</summary>
    /// <param name="scope">驗證過的原工作賣方。</param>
    /// <param name="lease">原有完整租約。</param>
    /// <param name="cancellationToken">呼叫端為清理保留的有界權杖。</param>
    /// <returns>同一持有者的同一輪工作已交還時回傳 true。</returns>
    public async Task<bool> ReleaseAsync(SellerScope scope, OutboxLease lease, CancellationToken cancellationToken)
    {
        var sql = $"""
            UPDATE o SET LeaseOwner = NULL, LeaseUntilUtc = NULL
            FROM einv.Outbox o
            WHERE o.SellerId = @seller AND o.OperationId = @operation AND o.LeaseOwner = @owner
                AND o.LeaseUntilUtc = @until AND o.CredentialEpoch = @epoch
                AND {SqlSellerScope.Exists};
            """;
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        using var command = new SqlCommand(sql, connection) { CommandTimeout = 10 };
        SqlSellerScope.Bind(command, scope);
        command.Parameters.Add("@operation", SqlDbType.UniqueIdentifier).Value = lease.OperationId;
        command.Parameters.Add("@owner", SqlDbType.UniqueIdentifier).Value = lease.Owner;
        command.Parameters.Add("@until", SqlDbType.DateTimeOffset).Value = lease.UntilUtc;
        command.Parameters.Add("@epoch", SqlDbType.BigInt).Value = lease.CredentialEpoch;
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }
}
