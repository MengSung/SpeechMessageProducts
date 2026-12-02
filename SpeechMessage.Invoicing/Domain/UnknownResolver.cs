/*
檔案整體說明
目的與定位：解析已可能送出的開立工作，按可信通道的查詢證據決定是否用原操作重送。
主要功能與流程：檢查已驗證賣方、租約、開立狀態及通道能力。先持久化這輪查詢的保留，再以原通道訂單查詢。找到時套用原操作的成功證據；僅核驗關聯相符且明確查無時，由資料庫保留一次重送。無法查清時保存 Unknown 及原工作退避。
使用邊界與維護：本服務借用單一工作範圍的賣方設定、通道、時鐘、短連線儲存操作；沒有共享的發票、秘密、會話或背景狀態。每次處理擁有短期限計時器，離開時釋放。正常停止仍以獨立的短期限保存不確定結果。SQL 持有租約版次，避免舊處理者覆寫、重新派送或操作其他賣方。假通道及 LocalDB 驗證五條查詢分流。
*/
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Models;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessage.Invoicing.Domain;

/// <summary>未知查詢的短交易契約。任何傳輸必須在保留成功後才可開始，不可在交易期間呼叫通道。</summary>
public interface IUnknownIssueStore
{
    /// <summary>核驗租約、原操作及賣方版本並保留本輪查詢，超出上限時原子轉人工審查。</summary>
    /// <returns>可查詢的原操作或空值。空值時呼叫端不得做通道 I/O。</returns>
    Task<ChannelOperation?> TryBeginQueryAsync(SellerProfile seller, OutboxLease lease, DateTimeOffset now,
        CancellationToken cancellationToken);

    /// <summary>重新核驗已查無證據與同租約這輪查詢，保留最多一次原身分重送，不清除需查詢旗標。</summary>
    /// <returns>可用原身分重送時回傳 true；快照過期或查無證據不可採信時回傳 false。</returns>
    Task<bool> TryBeginResendAsync(SellerProfile seller, OutboxLease lease, ChannelOperation operation,
        ChannelResult notFound, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>原子保存本輪查詢證據與下一次退避或終局，逾期處理者不得提交。</summary>
    Task ApplyQueryAsync(SellerScope scope, OutboxLease lease, ChannelResult result, DateTimeOffset now,
        CancellationToken cancellationToken);
}

/// <summary>工作範圍內只使用原通道及操作重新確認結果。資料庫負責原子去重和重排。</summary>
/// <param name="store">短交易的查詢、重送與結果儲存邊界。</param>
/// <param name="executor">借用既有送出與結果分類入口。</param>
/// <param name="timeProvider">主機的時鐘與有界結果保存計時器工廠。</param>
public sealed class UnknownResolver(IUnknownIssueStore store, OperationExecutor executor, TimeProvider timeProvider)
{
    /// <summary>處理同賣方的單一未知租約。沒有原操作、權威查詢或已驗查無證據時不會發送第二次。</summary>
    /// <param name="seller">本次在伺服器重驗的賣方通道、環境與版次。</param>
    /// <param name="lease">含穩定持有者、期限及領取時嘗試代數的 SQL 快照。</param>
    /// <param name="channel">依當次賣方設定解析的工作範圍通道。</param>
    /// <param name="cancellationToken">停止或傳輸逾時，已開始的工作仍保存保守結果。</param>
    public async Task ResolveAsync(SellerProfile seller, OutboxLease lease, IInvoiceChannel channel,
        CancellationToken cancellationToken)
    {
        if (!lease.QueryRequired || seller.Scope.Kind != SellerKind.Platform ||
            seller.Environment != InvoicingEnvironment.Test || seller.Mode != IssueMode.Managed ||
            !seller.TransmissionEnabled || lease.CredentialEpoch != seller.CredentialEpoch)
        {
            return;
        }

        var operation = await store.TryBeginQueryAsync(seller, lease, timeProvider.GetUtcNow(), cancellationToken)
            .ConfigureAwait(false);
        if (operation is null)
        {
            return;
        }

        ChannelLookup? lookup = null;
        if (channel.Capabilities.CanQueryByOrderNumber)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                lookup = await channel.QueryAsync(seller, operation, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // 取消查詢無法證明通道查無原操作，仍以獨立短期限提交未知。
            }
            catch (Exception failure) when (failure is not (OutOfMemoryException or AccessViolationException))
            {
                ExceptionReporting.Report(failure, "Invoicing.QueryIssue", cancellationToken);
            }
        }

        var evidence = lookup?.Evidence;
        if (lookup?.Kind == LookupKind.NotFound && evidence is not null &&
            IssueOutcomeClassifier.IsCorrelated(operation, evidence) && !cancellationToken.IsCancellationRequested &&
            await store.TryBeginResendAsync(seller, lease, operation, evidence, timeProvider.GetUtcNow(),
                cancellationToken).ConfigureAwait(false))
        {
            await executor.SendReservedAsync(seller, lease, channel, operation, cancellationToken).ConfigureAwait(false);
            return;
        }

        var candidate = IssueOutcomeClassifier.Classify(channel, operation, evidence);
        var result = lookup?.Kind == LookupKind.Found ? candidate : candidate with { Outcome = OutcomeKind.Unknown };
        using var persistenceDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(10), timeProvider);
        try
        {
            await store.ApplyQueryAsync(seller.Scope, lease, result, timeProvider.GetUtcNow(), persistenceDeadline.Token)
                .ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is not (OutOfMemoryException or AccessViolationException))
        {
            ExceptionReporting.Report(failure, "Invoicing.PersistIssueQuery", CancellationToken.None);
            throw;
        }
    }
}
