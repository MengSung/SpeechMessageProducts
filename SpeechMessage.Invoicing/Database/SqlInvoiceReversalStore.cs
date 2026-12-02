/*
檔案整體說明
目的與定位：持久作廢及註銷重開的原操作，讓離線協定能從同賣方資料庫取得穩定業務身分。
主要功能與流程：先以短交易鎖定同賣方原發票，核對可用狀態、原版次、截止及尚有效折讓。以伺服器工作鍵建立唯一操作。結果交易先鎖操作再鎖原票，並保留原號與原開立日期。只接受權威證據，不在交易內傳輸。
使用邊界與維護：主機提供完整授權與通道核驗，SQL 只持有當次連線、交易、命令與讀取器。失敗或取消回滾；原操作保留供查證。去敏診斷不得包含回執原文、買方、秘密或時效性憑證。
*/
using System.Data;
using System.Security.Cryptography;
using Microsoft.Data.SqlClient;
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Domain;
using SpeechMessage.Invoicing.Models;

namespace SpeechMessage.Invoicing.Database;

/// <summary>以同發票交易維持每次資料處置的原業務操作及票號。</summary>
/// <param name="connectionString">同部署可信組合根選定的 SQL 資料庫。</param>
/// <param name="invoices">同賣方原票及操作讀取服務，SQL 交易外短期借用。</param>
/// <param name="clock">主機注入的 UTC 時鐘。</param>
public sealed class SqlInvoiceReversalStore(string connectionString, IInvoiceStore invoices, TimeProvider clock)
{
    /// <summary>只在核定截止內建立作廢或註銷意圖，重試返回原操作。工作識別必須由伺服器穩定產生。</summary>
    public async Task<ChannelOperation?> PrepareAsync(SellerScope scope, Guid invoiceId, Guid operationId,
        OperationKind kind, VoidCutoffPolicy cutoff, CancellationToken cancellationToken = default)
    {
        if (operationId == Guid.Empty || kind is not (OperationKind.Void or OperationKind.CancelReissue))
        {
            return null;
        }
        var previous = await invoices.FindOperationAsync(scope, operationId, cancellationToken).ConfigureAwait(false);
        if (previous is not null)
        {
            return previous.Invoice.InvoiceId == invoiceId && previous.Kind == kind ? previous : null;
        }
        var invoice = await invoices.FindAsync(scope, invoiceId, cancellationToken).ConfigureAwait(false);
        if (invoice?.IssuedAtUtc is not { } issued || invoice.Version.Length != 8 ||
            invoice.State is not (InvoiceState.Issued or InvoiceState.Deposited) || !cutoff.Allows(issued))
        {
            return null;
        }

        // 保留原發票的穩定身分，工作鍵使用同一業務事件，不從回覆或通道資料產生。
        var key = Convert.ToHexString(SHA256.HashData(operationId.ToByteArray()));
        await using (var connection = new SqlConnection(connectionString))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
            using var command = new SqlCommand($"""
                DECLARE @current tinyint;
                SELECT @current = i.State FROM einv.Invoice i WITH (UPDLOCK, HOLDLOCK)
                WHERE i.InvoiceId = @invoice AND i.SellerId = @seller AND {SqlSellerScope.Exists};

                IF EXISTS (
                    SELECT 1 FROM einv.InvoiceOperation
                    WHERE SellerId = @seller AND OperationId = @operation AND InvoiceId = @invoice AND Kind = @kind
                        AND @current IS NOT NULL
                ) BEGIN SELECT 1; RETURN; END;

                IF @current IS NULL OR @current NOT IN (@issued, @deposited)
                   OR NOT EXISTS (SELECT 1 FROM einv.Invoice WHERE SellerId = @seller AND InvoiceId = @invoice
                        AND RowVersion = @version
                        AND IssuedAtUtc <= @now AND @now <= @cutoff)
                   OR EXISTS (SELECT 1 FROM einv.Allowance WHERE SellerId = @seller AND InvoiceId = @invoice
                        AND State IN (0,1) AND VoidedAtUtc IS NULL)
                   OR NOT EXISTS (SELECT 1 FROM einv.SellerProfile WHERE SellerId = @seller
                        AND Environment = 0 AND IssueMode = 0)
                BEGIN SELECT 0; RETURN; END;

                INSERT einv.InvoiceOperation(OperationId, SellerId, InvoiceId, Kind, KindSeq, IdempotencyKey, CreatedAtUtc)
                SELECT @operation, @seller, @invoice, @kind, COALESCE(MAX(KindSeq), 0) + 1, @key, @now
                FROM einv.InvoiceOperation WHERE SellerId = @seller AND InvoiceId = @invoice AND Kind = @kind;
                UPDATE einv.Invoice SET State = @voiding WHERE SellerId = @seller AND InvoiceId = @invoice;
                SELECT 1;
                """, connection, transaction) { CommandTimeout = 10 };
            SqlSellerScope.Bind(command, scope);
            command.Parameters.Add("@invoice", SqlDbType.UniqueIdentifier).Value = invoiceId;
            command.Parameters.Add("@operation", SqlDbType.UniqueIdentifier).Value = operationId;
            command.Parameters.Add("@kind", SqlDbType.TinyInt).Value = (byte)kind;
            command.Parameters.Add("@issued", SqlDbType.TinyInt).Value = (byte)InvoiceState.Issued;
            command.Parameters.Add("@deposited", SqlDbType.TinyInt).Value = (byte)InvoiceState.Deposited;
            command.Parameters.Add("@voiding", SqlDbType.TinyInt).Value = (byte)InvoiceState.Voiding;
            command.Parameters.Add("@version", SqlDbType.Binary, 8).Value = invoice.Version.ToArray();
            command.Parameters.Add("@now", SqlDbType.DateTimeOffset).Value = clock.GetUtcNow();
            command.Parameters.Add("@cutoff", SqlDbType.DateTimeOffset).Value = cutoff.Deadline(issued);
            command.Parameters.Add("@key", SqlDbType.VarChar, 64).Value = key;
            if (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not 1)
            {
                return null;
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        return await invoices.FindOperationAsync(scope, operationId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>在原註銷已於 SQL 確認後，為相同操作保留唯一重傳內容。並行及重啟必須查原階段。</summary>
    public async Task<AdjustmentDispatch?> ReserveReissueAsync(SellerScope scope, Guid operationId, BuyerInfo replacement,
        CancellationToken cancellationToken = default)
    {
        var original = await invoices.FindOperationAsync(scope, operationId, cancellationToken).ConfigureAwait(false);
        if (original is not { Kind: OperationKind.CancelReissue } || original.Invoice.Scope != scope)
        {
            return null;
        }
        var stage = AdjustmentProtocol.ReissueCandidate(AdjustmentProtocol.Begin(original), replacement);
        if (stage is null)
        {
            return null;
        }
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        using var command = new SqlCommand($"""
            DECLARE @target uniqueidentifier;
            SELECT @target = InvoiceId FROM einv.InvoiceOperation WITH (UPDLOCK, HOLDLOCK)
            WHERE SellerId = @seller AND OperationId = @operation AND Kind = @kind AND CompletedAtUtc IS NULL
                AND {SqlSellerScope.Exists};
            IF @target IS NULL OR NOT EXISTS (
                SELECT 1 FROM einv.AuditEvent WHERE SellerId = @seller AND InvoiceId = @target
                    AND EventKind = 'CancelAccepted' AND EvidenceReference = @key
            ) BEGIN SELECT 0; RETURN; END;
            IF EXISTS (SELECT 1 FROM einv.InvoiceReissue WHERE SellerId = @seller AND OperationId = @operation)
            BEGIN
                SELECT CASE WHEN EXISTS (SELECT 1 FROM einv.InvoiceReissue
                    WHERE SellerId = @seller AND OperationId = @operation AND StageKey = @stageKey)
                    THEN 1 ELSE 0 END;
                RETURN;
            END;
            INSERT einv.InvoiceReissue(SellerId, OperationId, StageKey) VALUES(@seller,@operation,@stageKey);
            SELECT 1;
            """, connection, transaction) { CommandTimeout = 10 };
        SqlSellerScope.Bind(command, scope);
        command.Parameters.Add("@operation", SqlDbType.UniqueIdentifier).Value = operationId;
        command.Parameters.Add("@kind", SqlDbType.TinyInt).Value = (byte)OperationKind.CancelReissue;
        command.Parameters.Add("@key", SqlDbType.VarChar, 64).Value = original.OperationKey;
        command.Parameters.Add("@stageKey", SqlDbType.VarChar, 64).Value = stage.Operation.OperationKey;
        if (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not 1)
        {
            return null;
        }
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return stage;
    }

    /// <summary>
    /// 持久化同賣方本階段的已驗證權威成功。註銷與重傳須按順序，重複回覆不覆寫原票號、日期或買方。
    /// </summary>
    /// <param name="scope">伺服器解析的同賣方完整授權。</param>
    /// <param name="operationId">原 SQL 操作主鍵。</param>
    /// <param name="receipt">由該賣方的信任邊界驗證的去敏結果。</param>
    /// <param name="replacement">若為資料修正，提供同一流程核定的業務快照；原金額由原發票保護。</param>
    /// <param name="cancellationToken">取消短 SQL 寫入，未提交時交易回滾。</param>
    /// <returns>本次有權威結果且已記錄或已存在時為 true。</returns>
    public async Task<bool> ConfirmAsync(SellerScope scope, Guid operationId, ChannelResult receipt,
        BuyerInfo? replacement = null, CancellationToken cancellationToken = default)
    {
        var original = await invoices.FindOperationAsync(scope, operationId, cancellationToken).ConfigureAwait(false);
        if (original is not { Kind: OperationKind.Void or OperationKind.CancelReissue } ||
            original.Invoice.InvoiceNumber is null || original.Invoice.IssuedAtUtc is null ||
            original.Invoice.Scope != scope)
        {
            return false;
        }
        var initial = AdjustmentProtocol.Begin(original);
        var firstAccepted = AdjustmentProtocol.IsAccepted(initial, receipt);
        if (!firstAccepted && (original.Kind == OperationKind.Void || replacement is null))
        {
            return false;
        }
        if (!firstAccepted)
        {
            // 建立階段關聯的純值只用於核對重傳回執。是否真的已註銷，以同一 SQL 交易的事件為準。
            var candidate = AdjustmentProtocol.ReissueCandidate(initial, replacement!);
            if (candidate is null || !AdjustmentProtocol.IsAccepted(candidate, receipt))
            {
                return false;
            }
        }

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        using var command = new SqlCommand($"""
            DECLARE @completed datetimeoffset(3), @target uniqueidentifier, @lastOutcome tinyint;
            SELECT @completed = CompletedAtUtc, @target = InvoiceId, @lastOutcome = LastOutcome
            FROM einv.InvoiceOperation WITH (UPDLOCK, HOLDLOCK)
            WHERE SellerId = @seller AND OperationId = @operation AND Kind = @kind AND {SqlSellerScope.Exists};
            IF @target IS NULL OR @target <> @invoice BEGIN SELECT 0; RETURN; END;
            IF @completed IS NOT NULL
            BEGIN
                SELECT CASE WHEN @lastOutcome = @accepted AND EXISTS (
                    SELECT 1 FROM einv.AuditEvent WHERE SellerId = @seller AND InvoiceId = @target
                        AND EventKind = CASE WHEN @kind = @cancelKind THEN 'ReissueAccepted' ELSE 'VoidAccepted' END
                        AND EvidenceReference = @key) THEN 1 ELSE 0 END;
                RETURN;
            END;

            DECLARE @state tinyint, @deposit datetimeoffset(3);
            SELECT @state = State, @deposit = DepositedAtUtc FROM einv.Invoice WITH (UPDLOCK, HOLDLOCK)
            WHERE SellerId = @seller AND InvoiceId = @target AND IssuedAtUtc = @originalTime AND InvoiceNumber = @number;
            IF @state IS NULL OR @state <> @voiding BEGIN SELECT 0; RETURN; END;

            IF @kind = @cancelKind
            BEGIN
                DECLARE @cancelled bit = CASE WHEN EXISTS (
                    SELECT 1 FROM einv.AuditEvent WHERE SellerId = @seller AND InvoiceId = @target
                        AND EventKind = 'CancelAccepted' AND EvidenceReference = @key
                    ) THEN 1 ELSE 0 END;
                IF @isInitial = 1
                BEGIN
                    IF @cancelled = 0
                        INSERT einv.AuditEvent(EventId,SellerId,InvoiceId,EventKind,EvidenceReference,OccurredAtUtc)
                        VALUES(NEWID(),@seller,@target,'CancelAccepted',@key,@now);
                    SELECT 1; RETURN;
                END;
                IF @cancelled = 0 OR NOT EXISTS(
                    SELECT 1 FROM einv.InvoiceReissue WHERE SellerId = @seller AND OperationId = @operation
                        AND StageKey = @receiptKey
                ) BEGIN SELECT 0; RETURN; END;
                UPDATE einv.Invoice SET State = CASE WHEN @deposit IS NULL THEN @issued ELSE @deposited END,
                    BuyerKind = @buyerKind, BuyerName = @buyerName, BuyerTaxId = @taxId, BuyerEmail = @email,
                    CarrierChoice = @carrierChoice, CarrierCode = @carrier, DonateCode = @donate, PrintRequested = @print
                WHERE SellerId = @seller AND InvoiceId = @target;
            END
            ELSE UPDATE einv.Invoice SET State = @voided WHERE SellerId = @seller AND InvoiceId = @target;

            UPDATE einv.InvoiceOperation SET LastOutcome = 0, CompletedAtUtc = @now
            WHERE SellerId = @seller AND OperationId = @operation;
            INSERT einv.AuditEvent(EventId,SellerId,InvoiceId,EventKind,EvidenceReference,OccurredAtUtc)
            VALUES(NEWID(),@seller,@target,CASE WHEN @kind = @cancelKind THEN 'ReissueAccepted' ELSE 'VoidAccepted' END,
                @key,@now);
            SELECT 1;
            """, connection, transaction) { CommandTimeout = 10 };
        SqlSellerScope.Bind(command, scope);
        command.Parameters.Add("@operation", SqlDbType.UniqueIdentifier).Value = operationId;
        command.Parameters.Add("@invoice", SqlDbType.UniqueIdentifier).Value = original.Invoice.InvoiceId;
        command.Parameters.Add("@kind", SqlDbType.TinyInt).Value = (byte)original.Kind;
        command.Parameters.Add("@cancelKind", SqlDbType.TinyInt).Value = (byte)OperationKind.CancelReissue;
        command.Parameters.Add("@isInitial", SqlDbType.Bit).Value = firstAccepted;
        command.Parameters.Add("@accepted", SqlDbType.TinyInt).Value = (byte)OutcomeKind.Accepted;
        command.Parameters.Add("@voiding", SqlDbType.TinyInt).Value = (byte)InvoiceState.Voiding;
        command.Parameters.Add("@voided", SqlDbType.TinyInt).Value = (byte)InvoiceState.Voided;
        command.Parameters.Add("@issued", SqlDbType.TinyInt).Value = (byte)InvoiceState.Issued;
        command.Parameters.Add("@deposited", SqlDbType.TinyInt).Value = (byte)InvoiceState.Deposited;
        command.Parameters.Add("@originalTime", SqlDbType.DateTimeOffset).Value = original.Invoice.IssuedAtUtc.Value;
        command.Parameters.Add("@number", SqlDbType.VarChar, 10).Value = original.Invoice.InvoiceNumber;
        command.Parameters.Add("@key", SqlDbType.VarChar, 64).Value = original.OperationKey;
        command.Parameters.Add("@receiptKey", SqlDbType.VarChar, 64).Value = receipt.OperationKey!;
        command.Parameters.Add("@now", SqlDbType.DateTimeOffset).Value = clock.GetUtcNow();
        var buyer = replacement ?? original.Invoice.Request.Buyer;
        command.Parameters.Add("@buyerKind", SqlDbType.TinyInt).Value = buyer.Choice == CarrierChoice.CompanyTaxId ? 1 : 0;
        command.Parameters.Add("@buyerName", SqlDbType.NVarChar, 120).Value = (object?)buyer.Name ?? DBNull.Value;
        command.Parameters.Add("@taxId", SqlDbType.Char, 8).Value = string.IsNullOrEmpty(buyer.TaxId) ? DBNull.Value : buyer.TaxId;
        command.Parameters.Add("@email", SqlDbType.NVarChar, 254).Value = (object?)buyer.Email ?? DBNull.Value;
        command.Parameters.Add("@carrierChoice", SqlDbType.TinyInt).Value = (byte)buyer.Choice;
        command.Parameters.Add("@carrier", SqlDbType.NVarChar, 400).Value = string.IsNullOrEmpty(buyer.CarrierCode) ? DBNull.Value : buyer.CarrierCode;
        command.Parameters.Add("@donate", SqlDbType.VarChar, 7).Value = string.IsNullOrEmpty(buyer.DonationCode) ? DBNull.Value : buyer.DonationCode;
        command.Parameters.Add("@print", SqlDbType.Bit).Value = buyer.PrintRequested;
        if (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not 1)
        {
            return false;
        }
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>只有可信通道已知拒絕代碼才能回復首階段；註銷後重傳遭拒則進入人工處理。</summary>
    public async Task<bool> RejectAsync(SellerScope scope, Guid operationId, AdjustmentDispatch dispatch,
        ChannelResult receipt, IInvoiceChannel channel, CancellationToken cancellationToken = default)
    {
        var operation = dispatch.Operation;
        if (operation.OperationId != operationId || operation.Invoice.Scope != scope ||
            operation.Kind is not (OperationKind.Void or OperationKind.CancelReissue) ||
            !receipt.Verified || receipt.Status is not { Length: > 0 and <= 80 } ||
            receipt.Code is not { Length: > 0 and <= 40 } code ||
            !StringComparer.Ordinal.Equals(operation.Invoice.ChannelOrderNo, receipt.ChannelOrderNo) ||
            !StringComparer.Ordinal.Equals(operation.OperationKey, receipt.OperationKey) ||
            !channel.IsKnownRejectionCode(operation.Kind, code))
        {
            return false;
        }

        var reissueRejected = dispatch.Step == AdjustmentStep.Reissue;
        if (reissueRejected && operation.Kind != OperationKind.CancelReissue)
        {
            return false;
        }
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        using var command = new SqlCommand($"""
            DECLARE @target uniqueidentifier, @completed datetimeoffset(3), @originalKey varchar(64),
                @cancelled bit, @lastOutcome tinyint;
            SELECT @target = InvoiceId, @completed = CompletedAtUtc, @originalKey = IdempotencyKey,
                @lastOutcome = LastOutcome
            FROM einv.InvoiceOperation WITH (UPDLOCK, HOLDLOCK)
            WHERE SellerId = @seller AND OperationId = @operation AND Kind = @kind AND {SqlSellerScope.Exists};
            IF @target IS NULL BEGIN SELECT 0; RETURN; END;
            IF @completed IS NOT NULL
            BEGIN
                SELECT CASE WHEN @lastOutcome = @rejected AND EXISTS (
                    SELECT 1 FROM einv.AuditEvent WHERE SellerId = @seller AND InvoiceId = @target
                        AND EventKind = CASE WHEN @isReissue = 1 THEN 'ReissueRejected' ELSE 'VoidRejected' END
                        AND EvidenceReference = @code) THEN 1 ELSE 0 END;
                RETURN;
            END;
            SET @cancelled = CASE WHEN EXISTS (
                SELECT 1 FROM einv.AuditEvent WHERE SellerId = @seller AND InvoiceId = @target
                    AND EventKind = 'CancelAccepted' AND EvidenceReference = @originalKey) THEN 1 ELSE 0 END;
            IF @isReissue = 1 AND (@cancelled = 0 OR NOT EXISTS (
                SELECT 1 FROM einv.InvoiceReissue WHERE SellerId = @seller AND OperationId = @operation
                    AND StageKey = @receiptKey)) BEGIN SELECT 0; RETURN; END;
            IF @isReissue = 0 AND (@cancelled = 1 OR @receiptKey <> @originalKey)
            BEGIN SELECT 0; RETURN; END;
            DECLARE @deposit datetimeoffset(3);
            SELECT @deposit = DepositedAtUtc FROM einv.Invoice WITH (UPDLOCK, HOLDLOCK)
            WHERE SellerId = @seller AND InvoiceId = @target AND State = @voiding
                AND InvoiceNumber = @number AND IssuedAtUtc = @issued;
            IF @@ROWCOUNT <> 1 BEGIN SELECT 0; RETURN; END;
            UPDATE einv.Invoice SET State = CASE WHEN @isReissue = 1 THEN @manual
                WHEN @deposit IS NULL THEN @issuedState ELSE @deposited END
            WHERE SellerId = @seller AND InvoiceId = @target AND State = @voiding;
            IF @@ROWCOUNT <> 1 BEGIN SELECT 0; RETURN; END;
            UPDATE einv.InvoiceOperation SET LastOutcome = @rejected, CompletedAtUtc = @now
            WHERE SellerId = @seller AND OperationId = @operation;
            INSERT einv.AuditEvent(EventId,SellerId,InvoiceId,EventKind,EvidenceReference,OccurredAtUtc)
            VALUES(NEWID(),@seller,@target,CASE WHEN @isReissue = 1 THEN 'ReissueRejected' ELSE 'VoidRejected' END,
                @code,@now);
            SELECT 1;
            """, connection, transaction) { CommandTimeout = 10 };
        SqlSellerScope.Bind(command, scope);
        command.Parameters.Add("@operation", SqlDbType.UniqueIdentifier).Value = operationId;
        command.Parameters.Add("@kind", SqlDbType.TinyInt).Value = (byte)operation.Kind;
        command.Parameters.Add("@isReissue", SqlDbType.Bit).Value = reissueRejected;
        command.Parameters.Add("@receiptKey", SqlDbType.VarChar, 64).Value = receipt.OperationKey!;
        command.Parameters.Add("@number", SqlDbType.VarChar, 10).Value = operation.Invoice.InvoiceNumber!;
        command.Parameters.Add("@issued", SqlDbType.DateTimeOffset).Value = operation.Invoice.IssuedAtUtc!.Value;
        command.Parameters.Add("@voiding", SqlDbType.TinyInt).Value = (byte)InvoiceState.Voiding;
        command.Parameters.Add("@manual", SqlDbType.TinyInt).Value = (byte)InvoiceState.ManualReview;
        command.Parameters.Add("@issuedState", SqlDbType.TinyInt).Value = (byte)InvoiceState.Issued;
        command.Parameters.Add("@deposited", SqlDbType.TinyInt).Value = (byte)InvoiceState.Deposited;
        command.Parameters.Add("@rejected", SqlDbType.TinyInt).Value = (byte)OutcomeKind.Rejected;
        command.Parameters.Add("@code", SqlDbType.NVarChar, 40).Value = code;
        command.Parameters.Add("@now", SqlDbType.DateTimeOffset).Value = clock.GetUtcNow();
        if (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not 1)
        {
            return false;
        }
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }
}
