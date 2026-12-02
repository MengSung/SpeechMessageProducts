/*
檔案整體說明
目的與定位：在原發票已開立且同賣方授權成立時，保留折讓額度及原始業務識別。
主要功能與流程：短交易先鎖原發票，再讀同票尚生效的保留額與逐明細累計。核對後寫入種類 2、同意參照與明細；同一工作鍵完全相符時回傳原單號。同時建立 G0401 的持久操作識別，供後續經驗證的通道處理。
使用邊界與維護：每次作業獨立擁有連線、交易與命令；取消或失敗在釋放交易時回滾。只有 SQL 已提交才回傳成功，不在交易內呼叫通道。不得記錄同意參照、發票明細或秘密；退款競爭與回滾由 LocalDB 驗證。
*/
using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Domain;
using SpeechMessage.Invoicing.Models;
using SpeechMessage.Invoicing.Services;

namespace SpeechMessage.Invoicing.Database;

/// <summary>在原發票列鎖內序列化同一張票的折讓與可折額度，其他合法發票不用共用這個鎖。</summary>
/// <param name="connectionString">僅由可信產品組合根選擇的 SQL 來源。</param>
public sealed class SqlAllowanceStore(string connectionString)
{
    /// <summary>由驗證服務傳入。已提交結果不明可用同一工作 ID、內容與範圍再讀回。</summary>
    internal async Task<PreparedAllowance?> ReserveAsync(SellerScope scope, AllowanceRequest request,
        AllowanceConsent consent, decimal total, decimal tax, DateTimeOffset now, CancellationToken cancellationToken)
    {
        // MIG 允許 1 至 16 字元，固定十六碼由工作 ID 派生；碰撞由同賣方 SQL 唯一鍵拒絕。
        var number = Convert.ToHexString(SHA256.HashData(request.AllowanceId.ToByteArray()))[..16];
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        using var command = new SqlCommand($"""
            DECLARE @original decimal(20,0), @originalTax decimal(20,0);
            SELECT @original = i.TotalAmount, @originalTax = i.TaxAmount
            FROM einv.Invoice i WITH (UPDLOCK, HOLDLOCK)
            WHERE i.SellerId = @seller AND i.InvoiceId = @invoice AND {SqlSellerScope.Exists}
                AND i.State IN (@issued, @deposited) AND i.InvoiceNumber IS NOT NULL AND i.IssuedAtUtc IS NOT NULL;
            IF @original IS NULL BEGIN SELECT 0; RETURN; END;

            DECLARE @details table (
                LineSeq smallint NOT NULL PRIMARY KEY, Quantity decimal(20,7), UnitPrice decimal(20,7),
                Amount decimal(20,0), TaxAmount decimal(20,0));
            INSERT @details SELECT LineSeq, Quantity, UnitPrice, Amount, TaxAmount
            FROM OPENJSON(@detailsJson) WITH (
                LineSeq smallint '$.OriginalLineSeq', Quantity decimal(20,7), UnitPrice decimal(20,7),
                Amount decimal(20,0), TaxAmount decimal(20,0));

            IF EXISTS (SELECT 1 FROM einv.Allowance WHERE AllowanceId = @allowance)
            BEGIN
                IF EXISTS (
                    SELECT 1 FROM einv.Allowance a
                    WHERE a.SellerId = @seller AND a.InvoiceId = @invoice AND a.AllowanceId = @allowance
                      AND a.ConsentAtUtc = @consentAt
                      AND a.ConsentChannel COLLATE Latin1_General_100_BIN2 = @consentChannel
                      AND DATALENGTH(a.ConsentChannel) = DATALENGTH(@consentChannel)
                      AND a.ConsentReference COLLATE Latin1_General_100_BIN2 = @consentReference
                      AND DATALENGTH(a.ConsentReference) = DATALENGTH(@consentReference))
                    AND NOT EXISTS (
                        SELECT LineSeq, Quantity, UnitPrice, Amount, TaxAmount FROM @details
                        EXCEPT SELECT OriginalLineSeq, Quantity, UnitPrice, Amount, TaxAmount
                            FROM einv.AllowanceLine WHERE SellerId = @seller AND AllowanceId = @allowance)
                    AND (SELECT COUNT(*) FROM einv.AllowanceLine WHERE SellerId = @seller AND AllowanceId = @allowance)
                        = (SELECT COUNT(*) FROM @details)
                    SELECT OperationId FROM einv.InvoiceOperation
                        WHERE SellerId = @seller AND InvoiceId = @invoice AND AllowanceId = @allowance AND Kind = @kind;
                ELSE SELECT CAST(NULL AS uniqueidentifier);
                RETURN;
            END;

            IF @total + (SELECT COALESCE(SUM(a.TotalAmount),0) FROM einv.Allowance a
                         WHERE a.SellerId = @seller AND a.InvoiceId = @invoice AND a.State IN (0,1)
                           AND a.VoidedAtUtc IS NULL) > @original
                OR @tax + (SELECT COALESCE(SUM(a.TaxAmount),0) FROM einv.Allowance a
                           WHERE a.SellerId = @seller AND a.InvoiceId = @invoice AND a.State IN (0,1)
                             AND a.VoidedAtUtc IS NULL) > @originalTax
                OR EXISTS (
                    SELECT 1 FROM @details d
                    LEFT JOIN einv.InvoiceLine original ON original.SellerId = @seller
                        AND original.InvoiceId = @invoice AND original.Seq = d.LineSeq
                    OUTER APPLY (
                        SELECT SUM(existingLine.Amount) AS Amount, SUM(existingLine.Quantity) AS Quantity
                        FROM einv.AllowanceLine existingLine
                        INNER JOIN einv.Allowance existingAllowance
                            ON existingAllowance.SellerId = existingLine.SellerId
                            AND existingAllowance.AllowanceId = existingLine.AllowanceId
                        WHERE existingLine.SellerId = @seller AND existingLine.InvoiceId = @invoice
                            AND existingLine.OriginalLineSeq = d.LineSeq AND existingAllowance.State IN (0,1)
                            AND existingAllowance.VoidedAtUtc IS NULL
                    ) used
                    WHERE original.Seq IS NULL OR COALESCE(used.Amount,0) > original.Amount - d.Amount
                        OR COALESCE(used.Quantity,0) > original.Quantity - d.Quantity)
            BEGIN SELECT 0; RETURN; END;

            INSERT einv.Allowance (AllowanceId, SellerId, InvoiceId, AllowanceNumber, AllowanceType, State,
                TotalAmount, TaxAmount, ConsentAtUtc, ConsentChannel, ConsentReference, CreatedAtUtc)
            VALUES (@allowance, @seller, @invoice, @number, 2, 0, @total, @tax,
                @consentAt, @consentChannel, @consentReference, @now);
            INSERT einv.AllowanceLine (AllowanceId, Seq, SellerId, InvoiceId, OriginalLineSeq,
                Quantity, UnitPrice, Amount, TaxAmount)
            SELECT @allowance, LineSeq, @seller, @invoice, LineSeq, Quantity, UnitPrice, Amount, TaxAmount FROM @details;
            INSERT einv.InvoiceOperation (OperationId, SellerId, InvoiceId, AllowanceId, Kind, KindSeq,
                IdempotencyKey, CreatedAtUtc)
            SELECT @operation, @seller, @invoice, @allowance, @kind, COALESCE(MAX(KindSeq),0) + 1, @key, @now
            FROM einv.InvoiceOperation WHERE SellerId = @seller AND InvoiceId = @invoice AND Kind = @kind;
            SELECT @operation;
            """, connection, transaction) { CommandTimeout = 10 };
        SqlSellerScope.Bind(command, scope);
        command.Parameters.Add("@invoice", SqlDbType.UniqueIdentifier).Value = request.InvoiceId;
        command.Parameters.Add("@allowance", SqlDbType.UniqueIdentifier).Value = request.AllowanceId;
        command.Parameters.Add("@operation", SqlDbType.UniqueIdentifier).Value = Guid.NewGuid();
        command.Parameters.Add("@key", SqlDbType.VarChar, 64).Value =
            Convert.ToHexString(SHA256.HashData(request.AllowanceId.ToByteArray()));
        command.Parameters.Add("@kind", SqlDbType.TinyInt).Value = (byte)OperationKind.Allowance;
        command.Parameters.Add("@number", SqlDbType.VarChar, 16).Value = number;
        command.Parameters.Add("@issued", SqlDbType.TinyInt).Value = (byte)InvoiceState.Issued;
        command.Parameters.Add("@deposited", SqlDbType.TinyInt).Value = (byte)InvoiceState.Deposited;
        var consentAt = command.Parameters.Add("@consentAt", SqlDbType.DateTimeOffset);
        consentAt.Scale = 3;
        consentAt.Value = consent.AtUtc.ToUniversalTime();
        command.Parameters.Add("@consentChannel", SqlDbType.NVarChar, 40).Value = consent.Channel;
        command.Parameters.Add("@consentReference", SqlDbType.NVarChar, 160).Value = consent.Reference;
        command.Parameters.Add("@detailsJson", SqlDbType.NVarChar, -1).Value = JsonSerializer.Serialize(request.Lines);
        command.Parameters.Add("@now", SqlDbType.DateTimeOffset).Value = now;
        command.Parameters.Add("@total", SqlDbType.Decimal).Value = total;
        command.Parameters.Add("@tax", SqlDbType.Decimal).Value = tax;
        if (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not Guid operationId)
        {
            return null;
        }
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new PreparedAllowance(request.AllowanceId, number, operationId);
    }

    /// <summary>從同賣方已接受的折讓建立作廢折讓的原作業，一張折讓只容許一個此種類的操作。</summary>
    public async Task<ChannelOperation?> PrepareVoidAsync(SellerScope scope, Guid allowanceId, Guid operationId,
        DateTimeOffset now, IInvoiceStore invoices, CancellationToken cancellationToken = default)
    {
        if (operationId == Guid.Empty || allowanceId == Guid.Empty)
        {
            return null;
        }
        await using (var connection = new SqlConnection(connectionString))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
            using var command = new SqlCommand($"""
                DECLARE @invoice uniqueidentifier;
                SELECT @invoice = a.InvoiceId FROM einv.Allowance a
                WHERE a.SellerId = @seller AND a.AllowanceId = @allowance AND {SqlSellerScope.Exists};
                IF @invoice IS NULL BEGIN SELECT 0; RETURN; END;
                DECLARE @locked uniqueidentifier;
                SELECT @locked = InvoiceId FROM einv.Invoice WITH (UPDLOCK, HOLDLOCK)
                WHERE InvoiceId = @invoice AND SellerId = @seller;
                IF @locked IS NULL BEGIN SELECT 0; RETURN; END;

                DECLARE @sameCompleted datetimeoffset(3), @sameOutcome tinyint, @sameExists bit = 0;
                SELECT @sameExists = 1, @sameCompleted = CompletedAtUtc, @sameOutcome = LastOutcome FROM einv.InvoiceOperation
                    WHERE SellerId = @seller AND InvoiceId = @invoice AND AllowanceId = @allowance AND Kind = @kind
                        AND OperationId = @operation;
                IF @sameExists = 1 AND @sameCompleted IS NOT NULL AND @sameOutcome = @rejected BEGIN SELECT 0; RETURN; END;
                IF @sameExists = 1 BEGIN SELECT 1; RETURN; END;
                IF EXISTS (
                    SELECT 1 FROM einv.InvoiceOperation
                    WHERE SellerId = @seller AND InvoiceId = @invoice AND AllowanceId = @allowance AND Kind = @kind
                        AND NOT (CompletedAtUtc IS NOT NULL AND LastOutcome = @rejected)
                ) BEGIN SELECT 0; RETURN; END;
                IF NOT EXISTS (
                    SELECT 1 FROM einv.Allowance WHERE SellerId = @seller AND InvoiceId = @invoice
                        AND AllowanceId = @allowance AND State = 1 AND VoidedAtUtc IS NULL
                ) BEGIN SELECT 0; RETURN; END;
                INSERT einv.InvoiceOperation(OperationId, SellerId, InvoiceId, AllowanceId, Kind, KindSeq, IdempotencyKey,
                    CreatedAtUtc)
                SELECT @operation, @seller, @invoice, @allowance, @kind, COALESCE(MAX(KindSeq),0) + 1, @key, @now
                FROM einv.InvoiceOperation WHERE SellerId = @seller AND InvoiceId = @invoice AND Kind = @kind;
                SELECT 1;
                """, connection, transaction) { CommandTimeout = 10 };
            SqlSellerScope.Bind(command, scope);
            command.Parameters.Add("@allowance", SqlDbType.UniqueIdentifier).Value = allowanceId;
            command.Parameters.Add("@operation", SqlDbType.UniqueIdentifier).Value = operationId;
            command.Parameters.Add("@key", SqlDbType.VarChar, 64).Value =
                Convert.ToHexString(SHA256.HashData(operationId.ToByteArray()));
            command.Parameters.Add("@kind", SqlDbType.TinyInt).Value = (byte)OperationKind.VoidAllowance;
            command.Parameters.Add("@rejected", SqlDbType.TinyInt).Value = (byte)OutcomeKind.Rejected;
            command.Parameters.Add("@now", SqlDbType.DateTimeOffset).Value = now;
            if (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not 1)
            {
                return null;
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        return await invoices.FindOperationAsync(scope, operationId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>只採用與原折讓作業相符的已核驗成功；G0501 成立後才可釋出可折額度。</summary>
    public async Task<bool> ConfirmAsync(SellerScope scope, Guid operationId, ChannelResult result,
        DateTimeOffset now, IInvoiceStore invoices, CancellationToken cancellationToken = default)
    {
        var operation = await invoices.FindOperationAsync(scope, operationId, cancellationToken).ConfigureAwait(false);
        if (operation is not { Kind: OperationKind.Allowance or OperationKind.VoidAllowance, AllowanceId: { } allowance }
            || !AdjustmentProtocol.IsAccepted(AdjustmentProtocol.Begin(operation), result))
        {
            return false;
        }
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        using var command = new SqlCommand($"""
            DECLARE @invoice uniqueidentifier, @completed datetimeoffset(3), @lastOutcome tinyint;
            SELECT @invoice = InvoiceId, @completed = CompletedAtUtc, @lastOutcome = LastOutcome
            FROM einv.InvoiceOperation WITH (UPDLOCK, HOLDLOCK)
            WHERE SellerId = @seller AND OperationId = @operation AND AllowanceId = @allowance
                AND Kind = @kind AND {SqlSellerScope.Exists};
            IF @invoice IS NULL BEGIN SELECT 0; RETURN; END;
            IF @completed IS NOT NULL
            BEGIN
                SELECT CASE WHEN @lastOutcome = @accepted AND EXISTS (
                    SELECT 1 FROM einv.AuditEvent WHERE SellerId = @seller AND InvoiceId = @invoice
                        AND EventKind = CASE WHEN @cancel = 1 THEN 'VoidAllowanceAccepted' ELSE 'AllowanceAccepted' END
                        AND EvidenceReference = @key) THEN 1 ELSE 0 END;
                RETURN;
            END;
            DECLARE @locked uniqueidentifier;
            SELECT @locked = InvoiceId FROM einv.Invoice WITH (UPDLOCK, HOLDLOCK)
            WHERE InvoiceId = @invoice AND SellerId = @seller;
            IF @locked IS NULL BEGIN SELECT 0; RETURN; END;
            UPDATE einv.Allowance
                SET State = CASE WHEN @cancel = 1 THEN 2 ELSE 1 END,
                    VoidedAtUtc = CASE WHEN @cancel = 1 THEN @now ELSE NULL END
            WHERE SellerId = @seller AND InvoiceId = @invoice AND AllowanceId = @allowance
                AND State = CASE WHEN @cancel = 1 THEN 1 ELSE 0 END AND VoidedAtUtc IS NULL;
            IF @@ROWCOUNT <> 1 BEGIN SELECT 0; RETURN; END;
            UPDATE einv.InvoiceOperation SET LastOutcome = 0, CompletedAtUtc = @now
            WHERE SellerId = @seller AND OperationId = @operation;
            INSERT einv.AuditEvent(EventId,SellerId,InvoiceId,EventKind,EvidenceReference,OccurredAtUtc)
            VALUES(NEWID(),@seller,@invoice,CASE WHEN @cancel = 1 THEN 'VoidAllowanceAccepted' ELSE 'AllowanceAccepted' END,
                @key,@now);
            SELECT 1;
            """, connection, transaction) { CommandTimeout = 10 };
        SqlSellerScope.Bind(command, scope);
        command.Parameters.Add("@allowance", SqlDbType.UniqueIdentifier).Value = allowance;
        command.Parameters.Add("@operation", SqlDbType.UniqueIdentifier).Value = operationId;
        command.Parameters.Add("@kind", SqlDbType.TinyInt).Value = (byte)operation.Kind;
        command.Parameters.Add("@cancel", SqlDbType.Bit).Value = operation.Kind == OperationKind.VoidAllowance;
        command.Parameters.Add("@accepted", SqlDbType.TinyInt).Value = (byte)OutcomeKind.Accepted;
        command.Parameters.Add("@key", SqlDbType.VarChar, 64).Value = operation.OperationKey;
        command.Parameters.Add("@now", SqlDbType.DateTimeOffset).Value = now;
        if (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not 1)
        {
            return false;
        }
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>已驗證且代碼明確的拒絕終結同一階段；折讓拒絕釋出保留額，作廢折讓拒絕保留已成立折讓。</summary>
    public async Task<bool> RejectAsync(SellerScope scope, Guid operationId, ChannelOperation operation,
        ChannelResult result, IInvoiceChannel channel, DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        if (operation.OperationId != operationId || operation.Invoice.Scope != scope ||
            operation.Kind is not (OperationKind.Allowance or OperationKind.VoidAllowance) ||
            operation.AllowanceId is not { } allowance || !result.Verified ||
            result.Status is not { Length: > 0 and <= 80 } || result.Code is not { Length: > 0 and <= 40 } code ||
            !StringComparer.Ordinal.Equals(operation.Invoice.ChannelOrderNo, result.ChannelOrderNo) ||
            !StringComparer.Ordinal.Equals(operation.OperationKey, result.OperationKey) ||
            !channel.IsKnownRejectionCode(operation.Kind, code))
        {
            return false;
        }

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        using var command = new SqlCommand($"""
            DECLARE @invoice uniqueidentifier, @completed datetimeoffset(3), @lastOutcome tinyint;
            SELECT @invoice = InvoiceId, @completed = CompletedAtUtc, @lastOutcome = LastOutcome
            FROM einv.InvoiceOperation WITH (UPDLOCK, HOLDLOCK)
            WHERE SellerId = @seller AND OperationId = @operation AND AllowanceId = @allowance
                AND Kind = @kind AND {SqlSellerScope.Exists};
            IF @invoice IS NULL BEGIN SELECT 0; RETURN; END;
            IF @completed IS NOT NULL
            BEGIN
                SELECT CASE WHEN @lastOutcome = @rejected AND EXISTS (
                    SELECT 1 FROM einv.AuditEvent WHERE SellerId = @seller AND InvoiceId = @invoice
                        AND EventKind = CASE WHEN @kind = @voidKind THEN 'VoidAllowanceRejected' ELSE 'AllowanceRejected' END
                        AND EvidenceReference = @code) THEN 1 ELSE 0 END;
                RETURN;
            END;
            DECLARE @locked uniqueidentifier;
            SELECT @locked = InvoiceId FROM einv.Invoice WITH (UPDLOCK, HOLDLOCK)
            WHERE InvoiceId = @invoice AND SellerId = @seller;
            IF @locked IS NULL BEGIN SELECT 0; RETURN; END;
            UPDATE einv.Allowance SET State = CASE WHEN @kind = @voidKind THEN 1 ELSE 3 END
            WHERE SellerId = @seller AND InvoiceId = @invoice AND AllowanceId = @allowance
                AND State = CASE WHEN @kind = @voidKind THEN 1 ELSE 0 END AND VoidedAtUtc IS NULL;
            IF @@ROWCOUNT <> 1 BEGIN SELECT 0; RETURN; END;
            UPDATE einv.InvoiceOperation SET LastOutcome = @rejected, CompletedAtUtc = @now
            WHERE SellerId = @seller AND OperationId = @operation;
            INSERT einv.AuditEvent(EventId,SellerId,InvoiceId,EventKind,EvidenceReference,OccurredAtUtc)
            VALUES(NEWID(),@seller,@invoice,CASE WHEN @kind = @voidKind THEN 'VoidAllowanceRejected' ELSE 'AllowanceRejected' END,
                @code,@now);
            SELECT 1;
            """, connection, transaction) { CommandTimeout = 10 };
        SqlSellerScope.Bind(command, scope);
        command.Parameters.Add("@allowance", SqlDbType.UniqueIdentifier).Value = allowance;
        command.Parameters.Add("@operation", SqlDbType.UniqueIdentifier).Value = operationId;
        command.Parameters.Add("@kind", SqlDbType.TinyInt).Value = (byte)operation.Kind;
        command.Parameters.Add("@voidKind", SqlDbType.TinyInt).Value = (byte)OperationKind.VoidAllowance;
        command.Parameters.Add("@rejected", SqlDbType.TinyInt).Value = (byte)OutcomeKind.Rejected;
        command.Parameters.Add("@code", SqlDbType.NVarChar, 40).Value = code;
        command.Parameters.Add("@now", SqlDbType.DateTimeOffset).Value = now;
        if (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not 1)
        {
            return false;
        }
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }
}
