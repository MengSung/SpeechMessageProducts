/*
檔案整體說明
目的與定位：執行一個已驗證的首次開立工作，協調核心交易、選定通道與可收斂的回執。
主要功能與流程：儲存層核對原操作、賣方、工作租約與版次，出站前先持久化需查詢旗標。呼叫通道後分類結果，交易寫入同一操作的證據。取消或傳輸故障仍用獨立的短期限持久化不確定狀態；回呼僅接受已關聯證據。
使用邊界與維護：本類借用時鐘、通道與儲存，不持有秘密、買方、背景工作或租約集合。每次通道呼叫只用一個經驗證的快照。失敗送共用診斷且釋放取消來源；若寫入失敗，原交易留下的查詢旗標禁止再次送出。通道須有界且支援正常取消。
*/
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Models;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessage.Invoicing.Domain;

/// <summary>送件交易的必要角色，隔離 SQL 所有權與通道傳輸。</summary>
public interface IIssueExecutionStore
{
    /// <summary>只有同賣方、未送過且持有效租約時，先在交易標記為已可能送出再返回原快照。</summary>
    Task<ChannelOperation?> TryBeginAsync(SellerProfile seller, OutboxLease lease, DateTimeOffset now,
        CancellationToken cancellationToken);

    /// <summary>以同賣方的原操作快照在短交易套用證據與工作狀態，重複和亂序回呼保持收斂。</summary>
    Task ApplyAsync(SellerScope scope, Guid operationId, OutboxLease? lease, ChannelResult result,
        DateTimeOffset now, CancellationToken cancellationToken);
}

/// <summary>核心執行與回呼匯流點，通道由主機以已驗證的賣方設定選定。</summary>
/// <param name="invoiceStore">擁有只讀發票快照查詢的 scoped store。</param>
/// <param name="executionStore">負責原子提送準備與結果提交的 SQL store。</param>
/// <param name="timeProvider">主機擁有的 UTC 時鐘及有界清理計時器工廠。</param>
public sealed class OperationExecutor(IInvoiceStore invoiceStore, IIssueExecutionStore executionStore,
    TimeProvider timeProvider)
{
    /// <summary>
    /// 確定持久化送件護欄後才借用通道送出。支援呼叫端取消，真正的例外會交由共用告警入口。
    /// </summary>
    /// <param name="seller">由工作者透過可信賣方儲存取得的當前授權、環境與版次。</param>
    /// <param name="lease">持久化佇列交給本工作者的有界租約。</param>
    /// <param name="channel">主機依 seller 的設定解析的通道。</param>
    /// <param name="cancellationToken">通知停止等待，取消後仍須保存不確定狀態。</param>
    /// <returns>已開始送件或已記錄不確定時回傳 true，失去租約或禁止傳輸回傳 false。</returns>
    public async Task<bool> ExecuteIssueAsync(SellerProfile seller, OutboxLease lease, IInvoiceChannel channel,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(seller);
        ArgumentNullException.ThrowIfNull(lease);
        ArgumentNullException.ThrowIfNull(channel);
        if (seller.Scope.Kind != SellerKind.Platform || seller.Environment != InvoicingEnvironment.Test ||
            seller.Mode != IssueMode.Managed || !seller.TransmissionEnabled || lease.QueryRequired ||
            lease.CredentialEpoch != seller.CredentialEpoch)
        {
            return false;
        }

        var now = timeProvider.GetUtcNow();
        var operation = await executionStore.TryBeginAsync(seller, lease, now, cancellationToken).ConfigureAwait(false);
        if (operation is null)
        {
            return false;
        }

        await SendReservedAsync(seller, lease, channel, operation, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>用 SQL 已保留的同賣方操作送件一次；首次及查無後的重送共用結果保存流程。</summary>
    /// <param name="seller">與本次保留一致的已驗證設定。</param>
    /// <param name="lease">本輪 SQL 線程擁有的原租約。</param>
    /// <param name="channel">透過賣方組態解析的通道。</param>
    /// <param name="operation">交易提交後核准送出的原操作、訂單和票據快照。</param>
    /// <param name="cancellationToken">取消通道等待，不取消短期限的保守結果保存。</param>
    internal async Task SendReservedAsync(SellerProfile seller, OutboxLease lease, IInvoiceChannel channel,
        ChannelOperation operation, CancellationToken cancellationToken)
    {
        ChannelResult result;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var reply = await channel.SendAsync(seller, operation, cancellationToken).ConfigureAwait(false);
            result = IssueOutcomeClassifier.Classify(channel, operation, reply);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            result = new ChannelResult(OutcomeKind.Unknown);
        }
        catch (Exception failure) when (failure is not (OutOfMemoryException or AccessViolationException))
        {
            ExceptionReporting.Report(failure, "Invoicing.SendIssue", cancellationToken);
            result = new ChannelResult(OutcomeKind.Unknown);
        }

        using var persistenceDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(10), timeProvider);
        try
        {
            await executionStore.ApplyAsync(seller.Scope, operation.OperationId, lease, result, timeProvider.GetUtcNow(),
                persistenceDeadline.Token).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is not (OutOfMemoryException or AccessViolationException))
        {
            // 此權杖是保存結果的內部期限，不可用它把實際保存失敗當作正常取消。
            ExceptionReporting.Report(failure, "Invoicing.PersistIssueResult", CancellationToken.None);
            throw;
        }
    }

    /// <summary>
    /// 使用通道驗證完成的回執更新原開立作業。它不能自行取得賣方權限或替一筆操作建立工作。
    /// </summary>
    /// <param name="seller">通道服務從已驗證接入邊界解析的同一賣方。</param>
    /// <param name="operationId">由伺服器關聯的原操作主鍵。</param>
    /// <param name="channel">能驗證回執的同一賣方通道。</param>
    /// <param name="reply">已由通道驗證且去敏的候選結果。</param>
    /// <param name="cancellationToken">只取消此回呼的 SQL 讀寫。</param>
    public async Task ApplyIssueCallbackAsync(SellerScope seller, Guid operationId, IInvoiceChannel channel,
        ChannelResult reply, CancellationToken cancellationToken = default)
    {
        var operation = await invoiceStore.FindOperationAsync(seller, operationId, cancellationToken).ConfigureAwait(false);
        if (operation is not { Kind: OperationKind.Issue } || !IssueOutcomeClassifier.IsCorrelated(operation, reply))
        {
            return;
        }

        var result = IssueOutcomeClassifier.Classify(channel, operation, reply);
        await executionStore.ApplyAsync(seller, operationId, null, result, timeProvider.GetUtcNow(), cancellationToken)
            .ConfigureAwait(false);
    }
}
