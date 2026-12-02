/*
檔案整體說明
目的與定位：持久保護同一開立操作的送件與回執，以原租約、賣方和版本為唯一可寫邊界。
主要功能與流程：送件前以短交易核對租約及賣方現行設定，鎖定原操作，對發票用 RowVersion 更新，再把同一 Outbox 標為需查詢。結果在同一發票狀態、嘗試證據與工作交易中收斂。無租約的回呼只能更新原通道已驗證的現有操作。
使用邊界與維護：每次作業只擁有一條短連線、一筆交易及適用的命令／讀取器。傳輸不持有 SQL 資源。任一步取消或失敗按讀取器、命令、交易、連線順序釋放；回執失敗時保留已提交的查詢旗標。賣方、原操作、租約與版次均由伺服器核對。不保存會話、秘密或回應封包。
*/
using System.Data;
using Microsoft.Data.SqlClient;
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Domain;
using SpeechMessage.Invoicing.Models;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessage.Invoicing.Database;

/// <summary>執行 SQL 的開立工作狀態協定，每次作業持有獨立的短交易。</summary>
/// <param name="connectionString">僅由可信主機提供的資料庫連線設定。</param>
/// <param name="invoices">同賣方的原發票快照讀取入口。交易開始前借用，避免跨連線鎖相等。</param>
public sealed partial class SqlIssueExecutionStore(string connectionString, IInvoiceStore invoices) : IIssueExecutionStore, IUnknownIssueStore
{
    /// <summary>租約、原操作、發票的鎖定順序為 Outbox → InvoiceOperation → Invoice。</summary>
    private const string LockLease = """
        SELECT LeaseOwner, LeaseUntilUtc, CredentialEpoch, QueryRequired, AttemptCount
        FROM einv.Outbox WITH (UPDLOCK, HOLDLOCK)
        WHERE SellerId = @seller AND OperationId = @operation;
        """;

    /// <summary>嘗試以現在仍有效的租約與版次開啟一次送件；交易完成以前不返回傳輸資料。</summary>
    /// <param name="seller">工作者解析的賣方，仍須與持久化賣方設定核對。</param>
    /// <param name="lease">工作者此次的持久租約。</param>
    /// <param name="now">主機傳入的現在 UTC 時間。</param>
    /// <param name="cancellationToken">取消 SQL 作業，未完成的交易回滾。</param>
    /// <returns>原開立快照，或租約已失效、狀態已變或不允許送出時的空值。</returns>
    public async Task<ChannelOperation?> TryBeginAsync(SellerProfile seller, OutboxLease lease, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var operation = await invoices.FindOperationAsync(seller.Scope, lease.OperationId, cancellationToken)
            .ConfigureAwait(false);
        if (operation is not { Kind: OperationKind.Issue, Invoice.State: InvoiceState.Ready } ||
            operation.Invoice.Version.Length != 8 || seller.ChannelName is not { Length: > 0 and <= 40 } ||
            !seller.ChannelName.All(char.IsAscii))
        {
            return null;
        }

        InvoiceStateMachine.RequireTransition(operation.Invoice.State, InvoiceState.Sending);
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        using var command = CreateCommand(connection, transaction, seller.Scope.SellerId, lease.OperationId);
        var currentLease = await GetLeaseAsync(command, cancellationToken).ConfigureAwait(false);
        if (!Owns(currentLease, lease, now) || currentLease!.QueryRequired)
        {
            return null;
        }

        SqlSellerScope.Bind(command, seller.Scope);
        command.CommandText = $"""
            IF NOT EXISTS (
                SELECT 1 FROM einv.InvoiceOperation WITH (UPDLOCK, HOLDLOCK)
                WHERE SellerId = @seller AND OperationId = @operation AND InvoiceId = @invoice
                  AND Kind = 0 AND CompletedAtUtc IS NULL
            ) SELECT 0;
            ELSE BEGIN
                UPDATE i SET State = @sending
                FROM einv.Invoice AS i
                JOIN einv.SellerProfile AS s WITH (HOLDLOCK) ON s.SellerId = i.SellerId
                WHERE i.SellerId = @seller AND i.InvoiceId = @invoice AND i.RowVersion = @version AND i.State = @ready
                  AND s.SellerKind = 0 AND s.Environment = 0 AND s.IssueMode = 0
                  AND s.TransmissionEnabled = 1 AND s.CredentialEpoch = @epoch AND {SqlSellerScope.Exists}
                  AND s.ChannelName = @channel AND DATALENGTH(s.ChannelName) = DATALENGTH(@channel);
                IF @@ROWCOUNT = 0 SELECT 0;
                ELSE BEGIN
                    UPDATE einv.Outbox SET QueryRequired = 1, AttemptCount = AttemptCount + 1
                    WHERE SellerId = @seller AND OperationId = @operation;
                    SELECT 1;
                END;
            END;
            """;
        command.Parameters.Add("@invoice", SqlDbType.UniqueIdentifier).Value = operation.Invoice.InvoiceId;
        command.Parameters.Add("@version", SqlDbType.Binary, 8).Value = operation.Invoice.Version.ToArray();
        command.Parameters.Add("@ready", SqlDbType.TinyInt).Value = (byte)InvoiceState.Ready;
        command.Parameters.Add("@sending", SqlDbType.TinyInt).Value = (byte)InvoiceState.Sending;
        command.Parameters.Add("@epoch", SqlDbType.BigInt).Value = seller.CredentialEpoch;
        command.Parameters.Add("@channel", SqlDbType.VarChar, 40).Value = seller.ChannelName;
        if (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not 1)
        {
            return null;
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return operation with { Invoice = operation.Invoice with { State = InvoiceState.Sending } };
    }

    /// <summary>當次回執與佇列在同一交易提交。未持有的租約或終局重複結果均不重寫資料。</summary>
    /// <param name="scope">經驗證的賣方範圍。</param>
    /// <param name="operationId">原開立操作識別。</param>
    /// <param name="lease">送件工作需保留相同租約；已驗證的回呼可不持工作租約。</param>
    /// <param name="result">已分類、與原工作關聯相符的權威或不確定結果。</param>
    /// <param name="now">主機注入的現在 UTC 時間。</param>
    /// <param name="cancellationToken">交易所有者提供的獨立有界取消訊號。</param>
    public async Task ApplyAsync(SellerScope scope, Guid operationId, OutboxLease? lease, ChannelResult result,
        DateTimeOffset now, CancellationToken cancellationToken) =>
        await ApplyCoreAsync(scope, operationId, lease, result, now, wasQuery: false, cancellationToken)
            .ConfigureAwait(false);

    /// <summary>交易內套用原操作證據。帶租約時也以持久次數重新計算下次時間或原子交人工。</summary>
    private async Task ApplyCoreAsync(SellerScope scope, Guid operationId, OutboxLease? lease, ChannelResult result,
        DateTimeOffset now, bool wasQuery, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        using var command = CreateCommand(connection, transaction, scope.SellerId, operationId);
        var currentLease = await GetLeaseAsync(command, cancellationToken).ConfigureAwait(false);
        if (lease is not null && (!Owns(currentLease, lease, now) || !currentLease!.QueryRequired))
        {
            return;
        }

        SqlSellerScope.Bind(command, scope);
        var saved = await ReadIssueAsync(command, cancellationToken).ConfigureAwait(false);
        if (saved is null || saved.State is InvoiceState.Draft or InvoiceState.Ready or InvoiceState.NotApplicable ||
            (result.Verified && (!StringComparer.Ordinal.Equals(saved.Order, result.ChannelOrderNo) ||
                !StringComparer.Ordinal.Equals(saved.OperationKey, result.OperationKey))))
        {
            return;
        }

        var next = IssueOutcomeClassifier.NextState(saved.State, saved.InvoiceNumber, saved.RandomCode, saved.Issued, result);
        if (lease is null && next == saved.State && (saved.State is InvoiceState.Issued or InvoiceState.Deposited or
            InvoiceState.NeedsFix or InvoiceState.Voiding or InvoiceState.Voided ||
            saved.LastOutcome == result.Outcome ||
            saved.LastOutcome == OutcomeKind.Unknown && result.Outcome == OutcomeKind.Pending))
        {
            return;
        }

        DateTimeOffset? nextAttempt = null;
        if (lease is not null && next is InvoiceState.Sending or InvoiceState.Unknown)
        {
            var attempt = currentLease!.AttemptCount;
            if (attempt <= lease.AttemptCount || (wasQuery && attempt != lease.AttemptCount + 1))
            {
                return;
            }

            nextAttempt = RetryPolicy.NextAttemptUtc(attempt, saved.CreatedAtUtc, now, saved.DepositDueAtUtc);
            if (nextAttempt is null)
            {
                next = InvoiceState.ManualReview;
            }
        }

        if (next != saved.State)
        {
            InvoiceStateMachine.RequireTransition(saved.State, next);
        }

        await WriteResultAsync(command, saved, next, result, now, lease is not null, wasQuery, nextAttempt,
            cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        if (next == InvoiceState.ManualReview && next != saved.State)
        {
            ReportManualReview(operationId);
        }
    }

    /// <summary>準備所有 SQL 子步驟共用的同賣方及原操作參數，逾時內釋放。</summary>
    private static SqlCommand CreateCommand(SqlConnection connection, SqlTransaction transaction, Guid seller, Guid operation)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandTimeout = 8;
        command.Parameters.Add("@seller", SqlDbType.UniqueIdentifier).Value = seller;
        command.Parameters.Add("@operation", SqlDbType.UniqueIdentifier).Value = operation;
        return command;
    }

    /// <summary>驗證租約完整身分和期限，欄位相同且沒有逾期才有資格寫入。</summary>
    private static bool Owns(LeaseRow? current, OutboxLease lease, DateTimeOffset now) =>
        current?.Owner == lease.Owner && current.UntilUtc > now && current.UntilUtc == lease.UntilUtc &&
        current.Epoch == lease.CredentialEpoch;

    /// <summary>在交易內鎖定此賣方的 Outbox 記錄，讀完即釋放借用的讀取器。</summary>
    private static async Task<LeaseRow?> GetLeaseAsync(SqlCommand command, CancellationToken cancellationToken)
    {
        command.CommandText = LockLease;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new LeaseRow(reader.IsDBNull(0) ? null : reader.GetGuid(0),
                reader.IsDBNull(1) ? null : reader.GetDateTimeOffset(1), reader.GetInt64(2), reader.GetBoolean(3), reader.GetInt32(4))
            : null;
    }

    /// <summary>鎖定原開立操作後讀取實際發票版本，避免回呼與送件結果間互相覆寫。</summary>
    private static async Task<IssueRow?> ReadIssueAsync(SqlCommand command, CancellationToken cancellationToken)
    {
        command.CommandText = $"""
            DECLARE @invoiceId uniqueidentifier, @key varchar(64), @last tinyint;
            SELECT @invoiceId = InvoiceId, @key = IdempotencyKey, @last = LastOutcome
            FROM einv.InvoiceOperation WITH (UPDLOCK, HOLDLOCK)
            WHERE SellerId = @seller AND OperationId = @operation AND Kind = 0 AND {SqlSellerScope.Exists};
            SELECT InvoiceId, ChannelOrderNo, State, InvoiceNumber, RandomCode, IssuedAtUtc, RowVersion, @key, @last, CreatedAtUtc, DepositDueAtUtc
            FROM einv.Invoice WITH (UPDLOCK, HOLDLOCK)
            WHERE SellerId = @seller AND InvoiceId = @invoiceId;
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new IssueRow(reader.GetGuid(0), reader.GetString(1), (InvoiceState)reader.GetByte(2),
                reader.IsDBNull(3) ? null : reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetDateTimeOffset(5), reader.GetFieldValue<byte[]>(6), reader.GetString(7),
                reader.IsDBNull(8) ? null : (OutcomeKind)reader.GetByte(8), reader.GetDateTimeOffset(9),
                reader.IsDBNull(10) ? null : reader.GetDateTimeOffset(10))
            : null;
    }

    /// <summary>以樂觀版本更新發票，連同結果原文、原操作與待查工作一併提交。</summary>
    private static async Task WriteResultAsync(SqlCommand command, IssueRow saved, InvoiceState next,
        ChannelResult result, DateTimeOffset now, bool fromLease, bool wasQuery, DateTimeOffset? nextAttempt,
        CancellationToken cancellationToken)
    {
        command.CommandText = """
            IF @state <> @next
            BEGIN
                UPDATE einv.Invoice SET State = @next,
                    InvoiceNumber = COALESCE(@number, InvoiceNumber), RandomCode = COALESCE(@random, RandomCode),
                    IssuedAtUtc = COALESCE(@issued, IssuedAtUtc), DepositedAtUtc = COALESCE(@deposited, DepositedAtUtc),
                    DepositDueAtUtc = COALESCE(@due, DepositDueAtUtc)
                WHERE SellerId = @seller AND InvoiceId = @invoice AND RowVersion = @version;
                IF @@ROWCOUNT <> 1
                    THROW 51019, 'Invoicing issue state version changed.', 1;
            END;
            UPDATE einv.InvoiceOperation SET LastOutcome = @outcome,
                CompletedAtUtc = CASE WHEN @terminal = 1 THEN COALESCE(CompletedAtUtc, @now) ELSE NULL END
            WHERE SellerId = @seller AND OperationId = @operation;
            IF @terminal = 1
                DELETE FROM einv.Outbox WHERE SellerId = @seller AND OperationId = @operation;
            ELSE IF @fromLease = 1
                UPDATE einv.Outbox SET LeaseOwner = NULL, LeaseUntilUtc = NULL, QueryRequired = 1,
                    NextAttemptAtUtc = @nextAttempt
                WHERE SellerId = @seller AND OperationId = @operation;
            """;
        var accepted = result.Outcome == OutcomeKind.Accepted;
        var terminal = next is InvoiceState.Issued or InvoiceState.Deposited or InvoiceState.NeedsFix or InvoiceState.ManualReview;
        await WriteAttemptAsync(command, result, now, wasQuery, cancellationToken).ConfigureAwait(false);

        command.Parameters.Add("@invoice", SqlDbType.UniqueIdentifier).Value = saved.InvoiceId;
        command.Parameters.Add("@version", SqlDbType.Binary, 8).Value = saved.Version;
        command.Parameters.Add("@state", SqlDbType.TinyInt).Value = (byte)saved.State;
        command.Parameters.Add("@next", SqlDbType.TinyInt).Value = (byte)next;
        command.Parameters.Add("@number", SqlDbType.VarChar, 10).Value = accepted ? Optional(result.InvoiceNumber, 10) : DBNull.Value;
        command.Parameters.Add("@random", SqlDbType.Char, 4).Value = accepted ? Optional(result.RandomCode, 4) : DBNull.Value;
        command.Parameters.Add("@issued", SqlDbType.DateTimeOffset).Value = (object?)(accepted ? result.IssuedAtUtc : null) ?? DBNull.Value;
        command.Parameters.Add("@deposited", SqlDbType.DateTimeOffset).Value = (object?)(accepted ? result.DepositedAtUtc : null) ?? DBNull.Value;
        command.Parameters.Add("@due", SqlDbType.DateTimeOffset).Value = accepted && result.IssuedAtUtc is { } issued
            ? DepositDeadlineGuard.DueAtUtc(issued) : DBNull.Value;
        command.Parameters.Add("@nextAttempt", SqlDbType.DateTimeOffset).Value = (object?)nextAttempt ?? DBNull.Value;

        command.Parameters.Add("@terminal", SqlDbType.Bit).Value = terminal;
        command.Parameters.Add("@fromLease", SqlDbType.Bit).Value = fromLease;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>在原操作鎖內保存已去敏的查詢或送件證據，繼續交易時保留通用參數供後繼更新。</summary>
    private static async Task WriteAttemptAsync(SqlCommand command, ChannelResult result, DateTimeOffset now,
        bool wasQuery, CancellationToken cancellationToken)
    {
        var previousSql = command.CommandText;
        command.CommandText = """
            INSERT einv.InvoiceAttempt (AttemptId, SellerId, OperationId, AttemptNo, Outcome, WasQuery,
                StatusText, ResultCode, SafeMessage, RecordedAtUtc)
            SELECT @attempt, @seller, @operation, COALESCE(MAX(AttemptNo), 0) + 1, @outcome, @wasQuery,
                @status, @code, @message, @now
            FROM einv.InvoiceAttempt WHERE SellerId = @seller AND OperationId = @operation;
            """;
        command.Parameters.Add("@attempt", SqlDbType.UniqueIdentifier).Value = Guid.NewGuid();
        command.Parameters.Add("@outcome", SqlDbType.TinyInt).Value = (byte)result.Outcome;
        command.Parameters.Add("@wasQuery", SqlDbType.Bit).Value = wasQuery;
        command.Parameters.Add("@status", SqlDbType.NVarChar, 80).Value = Optional(result.Status, 80);
        command.Parameters.Add("@code", SqlDbType.NVarChar, 40).Value = Optional(result.Code, 40);
        command.Parameters.Add("@message", SqlDbType.NVarChar, 512).Value = Optional(result.SafeMessage, 512);
        command.Parameters.Add("@now", SqlDbType.DateTimeOffset).Value = now;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        command.CommandText = previousSql;
    }

    /// <summary>只有成功持久化人工審查的工作者回報固定原因，不將發票、載具或秘密納入訊息。</summary>
    private static void ReportManualReview(Guid operationId) =>
        ExceptionReporting.Report(new InvalidOperationException($"Invoice review required. Operation: {operationId:N}."),
            "Invoicing.ManualReview");

    /// <summary>讀回端能儲存的安全文字原文。超過契約長度的字串不截斷成另一段有效資料。</summary>
    private static object Optional(string? value, int limit) =>
        value is not null && value.Length <= limit ? value : DBNull.Value;

    /// <summary>只在這一筆交易持有的工作租約摘要，不含賣方設定或秘密。</summary>
    private sealed record LeaseRow(Guid? Owner, DateTimeOffset? UntilUtc, long Epoch, bool QueryRequired, int AttemptCount);

    /// <summary>只在這一筆交易持有的開立證據、行版本與原操作關聯。</summary>
    private sealed record IssueRow(Guid InvoiceId, string Order, InvoiceState State, string? InvoiceNumber,
        string? RandomCode, DateTimeOffset? Issued, byte[] Version, string OperationKey, OutcomeKind? LastOutcome, DateTimeOffset CreatedAtUtc,
        DateTimeOffset? DepositDueAtUtc);
}
