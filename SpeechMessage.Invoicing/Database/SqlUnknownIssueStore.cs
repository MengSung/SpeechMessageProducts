/*
檔案整體說明
目的與定位：補齊 SQL 開立狀態的權威查詢、查無重送與有限重試。
主要功能與流程：短交易先鎖定同賣方租約及原開立操作，再重驗通道及密鑰版次。租約領取的嘗試代數只可增加一次以開始查詢。重送只接受本輪查詢關聯的可信證據，先保存查無及增加第二次嘗試，保持需查詢旗標，再讓呼叫端用原識別傳輸。
使用邊界與維護：每次方法呼叫擁有獨立、可取消的短 SQL 資源。傳輸只在交易外發生；回滾或提交不明可在租約到期後重新查證。任何取消不改為拒絕。每次只保留單一不可變發票快照，不跨租戶保存設定、連線、秘密或原始封包。LocalDB 驗證競爭、關聯及總時限轉人工。
*/
using System.Data;
using Microsoft.Data.SqlClient;
using SpeechMessage.Invoicing.Domain;
using SpeechMessage.Invoicing.Models;

namespace SpeechMessage.Invoicing.Database;

/// <summary>在首次開立交易協定上延伸查詢與受限重送，沿用原租約及鎖序。</summary>
public sealed partial class SqlIssueExecutionStore
{
    /// <summary>同一持久租約快照只可保留一次查詢，額滿時原子交人工並解除自動工作。</summary>
    public async Task<ChannelOperation?> TryBeginQueryAsync(SellerProfile seller, OutboxLease lease,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        var operation = await invoices.FindOperationAsync(seller.Scope, lease.OperationId, cancellationToken)
            .ConfigureAwait(false);
        if (operation is not { Kind: OperationKind.Issue, Invoice.State: InvoiceState.Sending or InvoiceState.Unknown })
        {
            return null;
        }

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        using var command = CreateCommand(connection, transaction, seller.Scope.SellerId, lease.OperationId);
        var currentLease = await GetLeaseAsync(command, cancellationToken).ConfigureAwait(false);
        if (!Owns(currentLease, lease, now) || !currentLease!.QueryRequired ||
            currentLease.AttemptCount != lease.AttemptCount)
        {
            return null;
        }

        SqlSellerScope.Bind(command, seller.Scope);
        var row = await ReadIssueAsync(command, cancellationToken).ConfigureAwait(false);
        if (row is not { State: InvoiceState.Sending or InvoiceState.Unknown } ||
            !await MatchesSellerAsync(command, seller, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        if (currentLease.AttemptCount >= RetryPolicy.MaximumAttempts ||
            now >= row.CreatedAtUtc.Add(RetryPolicy.MaximumElapsed) ||
            now >= row.DepositDueAtUtc)
        {
            await WriteResultAsync(command, row, InvoiceState.ManualReview, new ChannelResult(OutcomeKind.Unknown),
                now, fromLease: true, wasQuery: false, nextAttempt: null, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            ReportManualReview(operation.OperationId);
            return null;
        }

        await IncrementAttemptAsync(command, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return operation;
    }

    /// <summary>核對本輪已查無且有足夠預算，持久化該次回應後才允許重送同原操作。</summary>
    public async Task<bool> TryBeginResendAsync(SellerProfile seller, OutboxLease lease, ChannelOperation operation,
        ChannelResult notFound, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (operation.OperationId != lease.OperationId || operation.Invoice.Scope != seller.Scope ||
            operation.Kind != OperationKind.Issue || notFound.Outcome != OutcomeKind.Unknown ||
            !IssueOutcomeClassifier.IsCorrelated(operation, notFound))
        {
            return false;
        }

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        using var command = CreateCommand(connection, transaction, seller.Scope.SellerId, lease.OperationId);
        var currentLease = await GetLeaseAsync(command, cancellationToken).ConfigureAwait(false);
        if (!Owns(currentLease, lease, now) || !currentLease!.QueryRequired ||
            currentLease.AttemptCount != lease.AttemptCount + 1 ||
            currentLease.AttemptCount >= RetryPolicy.MaximumAttempts)
        {
            return false;
        }

        SqlSellerScope.Bind(command, seller.Scope);
        var row = await ReadIssueAsync(command, cancellationToken).ConfigureAwait(false);
        if (row is not { State: InvoiceState.Sending or InvoiceState.Unknown } ||
            row.InvoiceId != operation.Invoice.InvoiceId ||
            now >= row.CreatedAtUtc.Add(RetryPolicy.MaximumElapsed) || now >= row.DepositDueAtUtc ||
            !StringComparer.Ordinal.Equals(row.Order, notFound.ChannelOrderNo) ||
            !StringComparer.Ordinal.Equals(row.OperationKey, notFound.OperationKey) ||
            !await MatchesSellerAsync(command, seller, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        await WriteAttemptAsync(command, notFound with { Outcome = OutcomeKind.Unknown }, now,
            wasQuery: true, cancellationToken).ConfigureAwait(false);
        await IncrementAttemptAsync(command, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>提交本輪查詢的證據；由共同交易編排器重新判定期限與下一狀態。</summary>
    public Task ApplyQueryAsync(SellerScope scope, OutboxLease lease, ChannelResult result, DateTimeOffset now,
        CancellationToken cancellationToken) =>
        ApplyCoreAsync(scope, lease.OperationId, lease, result, now, wasQuery: true, cancellationToken);

    /// <summary>交易中再閱同賣方的傳輸模式、通道和秘密版次；持有設定讀鎖至提交。</summary>
    private static async Task<bool> MatchesSellerAsync(SqlCommand command, SellerProfile seller,
        CancellationToken cancellationToken)
    {
        if (seller.ChannelName is not { Length: > 0 and <= 40 } || !seller.ChannelName.All(char.IsAscii))
        {
            return false;
        }

        command.CommandText = $"""
            SELECT 1 FROM einv.SellerProfile currentProfile WITH (HOLDLOCK)
            WHERE currentProfile.SellerId = @seller AND {SqlSellerScope.Exists}
                AND currentProfile.SellerKind = 0 AND currentProfile.Environment = 0
                AND currentProfile.IssueMode = 0 AND currentProfile.TransmissionEnabled = 1
                AND currentProfile.CredentialEpoch = @epoch AND currentProfile.ChannelName = @channel
                AND DATALENGTH(currentProfile.ChannelName) = DATALENGTH(@channel);
            """;
        command.Parameters.Add("@epoch", SqlDbType.BigInt).Value = seller.CredentialEpoch;
        command.Parameters.Add("@channel", SqlDbType.VarChar, 40).Value = seller.ChannelName;
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is 1;
    }

    /// <summary>只在持有租約鎖及原操作鎖的短交易內提高嘗試代數，沒有獨立保留資源。</summary>
    private static async Task IncrementAttemptAsync(SqlCommand command, CancellationToken cancellationToken)
    {
        command.CommandText = """
            UPDATE einv.Outbox SET AttemptCount = AttemptCount + 1
            WHERE SellerId = @seller AND OperationId = @operation;
            """;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
