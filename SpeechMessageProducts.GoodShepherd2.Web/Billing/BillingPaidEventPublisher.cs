/*
 * 檔案整體說明
 *
 * 目的與定位：G4-1 持久帳務 outbox 與 G4-5 發票消費端之間的 Host 發送轉接器。
 * 主要流程：發送前向同組織 outbox owner 讀回原 EventId 與完整付款投影；Pending 才呼叫已註冊的消費者，
 * 只有 HandedOff 才以同 EventId 要求 owner 標記 Dispatched；Deferred 與例外保留 Pending。已 Dispatched 重播直接返回。
 * 使用邊界與維護：事件及付款資料只在單次呼叫記憶體存活，沒有跨請求快取或自有背景佇列。
 * D365BillingTransaction 已把付款帳期 CAS、付款嘗試 CAS 與 outbox Create 收進單一 ExecuteTransactionRequest，
 * 並在提交後依原 EventId 讀回；本 publisher 只負責投遞已存在的原事件。CR-A-014 Published 結構未讀回前，
 * Host 的正式付款寫入仍由 metadata gate 關閉。外部消費與 D365 無法構成分散式原子交易，
 * 因此消費成功後回應遺失時會重播同一 EventId，
 * G4-5 consumer 必須用該 ID 冪等確認；本類不吞例外，也不先標記完成。
 * 失敗與驗證：消費失敗、取消、outbox 讀回不符或 ack 失敗一律向呼叫端傳遞，Durable Pending 保留供同鍵復原。
 * 本檔的離線測試只驗資料流與失敗邊界，不代表 D365 Published metadata、正式組態或 LiveGS2 已就緒。
 */
using System;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessageProducts.GoodShepherd.Core.Billing;
using SpeechMessageProducts.GoodShepherd.Core.InvoiceBridge;

namespace SpeechMessageProducts.GoodShepherd2.Web.Billing;

/// <summary>從正式帳務 outbox 讀回並更新單一付款事件的狹窄持久化邊界。</summary>
internal interface IBillingPaidEventOutbox
{
    /// <summary>依伺服器事件 ID 讀回完整原事件；缺少或內容不同不得改用呼叫端值繼續。</summary>
    Task<BillingPaidEventOutboxEntry?> ReadAsync(BillingPaidEvent expected, CancellationToken cancellationToken);

    /// <summary>只有發票橋回傳 HandedOff 後，才能用原 EventId 與 RowVersion 將 Pending 改為 Dispatched。</summary>
    Task MarkDispatchedAsync(BillingPaidEvent expected, CancellationToken cancellationToken);
}

/// <summary>發票消費端；只有 HandedOff 表示可 ack，Deferred 保留原 Pending 並沿 EventId 重播。</summary>
/// <param name="message">由 D365 outbox 讀回且已逐欄比對的原付款事件。</param>
/// <param name="cancellationToken">由 Host／durable dispatcher 所有的當次取消權杖。</param>
internal delegate Task<InvoiceBridgeResult> BillingPaidEventConsumer(BillingPaidEvent message,
    CancellationToken cancellationToken);

/// <summary>不含 Dataverse lease 或外送佇列的單一 outbox 投遞結果。</summary>
/// <param name="Message">權威 outbox 讀回的不可變事件值。</param>
/// <param name="IsDispatched">原事件已被確認投遞的持久狀態。</param>
internal sealed record BillingPaidEventOutboxEntry(BillingPaidEvent Message, bool IsDispatched);

/// <summary>將已存在的耐久付款事件交給 G4-5，且只在其回報 HandedOff 後確認原 outbox。</summary>
internal sealed class BillingPaidEventPublisher : IBillingEvents
{
    private readonly IBillingPaidEventOutbox outbox;
    private readonly BillingPaidEventConsumer consumer;

    /// <summary>借用同 Host 的 durable outbox 與已註冊 consumer，不自行持有資料庫或背景工作。</summary>
    public BillingPaidEventPublisher(IBillingPaidEventOutbox outbox, BillingPaidEventConsumer consumer)
    {
        this.outbox = outbox ?? throw new ArgumentNullException(nameof(outbox));
        this.consumer = consumer ?? throw new ArgumentNullException(nameof(consumer));
    }

    /// <summary>
    /// 依 EventId 重新取得權威事件，消費成功後才 ack。呼叫／ack 任一結果未知時，原事件留在 Pending，
    /// 呼叫端可用完全相同的 EventId 重播；下游必須依 EventId 保證跨程序冪等。
    /// </summary>
    /// <param name="message">outbox dispatcher 傳入的預期事件，用來核對原列而非作為資料權威。</param>
    /// <param name="ct">由 dispatcher／Host 擁有的當次取消權杖。</param>
    public async Task PublishPaidAsync(BillingPaidEvent message, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(message);
        ct.ThrowIfCancellationRequested();
        ValidateMessage(message);

        var entry = await outbox.ReadAsync(message, ct).ConfigureAwait(false)
            ?? throw new BillingPersistenceContractException("The original paid-event outbox row is unavailable.");
        ValidateSameEvent(message, entry.Message);
        if (entry.IsDispatched)
            return;

        var result = await consumer(entry.Message, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (result != InvoiceBridgeResult.HandedOff)
            return;
        await outbox.MarkDispatchedAsync(entry.Message, ct).ConfigureAwait(false);
    }

    /// <summary>拒絕無法成為耐久唯一鍵或不含明示金額、幣別及 UTC 時間的事件。</summary>
    internal static void ValidateMessage(BillingPaidEvent message)
    {
        var currency = message.Currency;
        if (message.EventId == Guid.Empty || message.TenantId == Guid.Empty || message.BillId == Guid.Empty ||
            !IsOrderIdentifier(message.OrderNumber) || message.Amount <= 0 || currency is not { Length: 3 } ||
            currency[0] is < 'A' or > 'Z' || currency[1] is < 'A' or > 'Z' || currency[2] is < 'A' or > 'Z' ||
            message.PaidAtUtc == default || message.PaidAtUtc.Offset != TimeSpan.Zero)
            throw new BillingPersistenceContractException("The paid-event payload is invalid.");
    }

    /// <summary>付款事件索引只接受有界 ASCII 識別字，避免異常字元進入 D365 查詢。</summary>
    private static bool IsOrderIdentifier(string value)
    {
        if (value.Length is < 1 or > 128)
            return false;
        foreach (var character in value)
            if (character is not (>= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_' or '.'))
                return false;
        return true;
    }

    /// <summary>相同 EventId 必須仍對應相同租戶、帳期、原單、金額、幣別及付款時間。</summary>
    private static void ValidateSameEvent(BillingPaidEvent expected, BillingPaidEvent actual)
    {
        if (actual is null || expected.EventId != actual.EventId || expected.TenantId != actual.TenantId ||
            expected.BillId != actual.BillId || expected.OrderNumber != actual.OrderNumber ||
            expected.Amount != actual.Amount || expected.Currency != actual.Currency || expected.PaidAtUtc != actual.PaidAtUtc)
            throw new BillingPersistenceContractException("The paid-event outbox row does not match its original event.");
    }
}
