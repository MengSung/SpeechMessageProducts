/*
 * 檔案整體說明
 *
 * 目的與定位：G4-1 耐久付款嘗試及查同一原商戶訂單的服務，不直接執行扣款。
 * 主要功能與流程：D5 首次只暫存 REGULAR 意圖；D8／D11 重試必先重查同原單，只有已驗明確拒絕、
 * 原版本未改變且尚有次數時才可保存下一嘗試。未知及連線故障不會形成付款意圖。D12 查證與欠費評估共用權威交易。
 * 已開帳但尚無付款列時，僅排程專用介面可依原快照取得首次意圖。
 * 使用邊界與維護：查詢 adapter 擁有短命外部租約、上限、取消及清理；交易回呼不跨越 await 或連線存續。
 * 失敗與驗證：同一工作重送、過期結果及付款成功全部維持原鍵，離線替身驗證查詢順序和上限。
 */
using System;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Rules;

namespace SpeechMessageProducts.GoodShepherd.Core.Billing;

/// <summary>只查同一商店已知原單的權威通道，有明確逾時及資源清理，不可建立或重送付款。</summary>
public interface IBillingOrderQuery
{
    /// <summary>按已驗範圍查指定原單，回傳來源分類；例外屬操作故障，原案保持待查。</summary>
    Task<BillingProviderEvidence> QueryOriginalAsync(BillingTenantScope scope, string orderNo, CancellationToken cancellationToken);
}

/// <summary>保留日後書面允許的綁定卡背景扣款邊界，目前主機及核心均沒有實作或呼叫。</summary>
public interface IBoundCardCharger
{
    /// <summary>未來實作者必須遵守同一意圖單號、已驗商店與未知先查原單；本工作包不得執行。</summary>
    Task<BillingProviderEvidence> ChargeAsync(BillingAttemptIntent intent, CancellationToken cancellationToken);
}

/// <summary>耐久 REGULAR 付款作業 intent，保存最小的原單與嘗試身分；不存在在核心內直接扣款的路徑。</summary>
/// <param name="Id">原單及嘗試序號的唯一意圖 ID。</param>
/// <param name="Scope">已驗證的同教會商店範圍。</param>
/// <param name="BillId">正式帳單。</param>
/// <param name="OrderNo">相同業務意圖始終使用的原商戶訂單號。</param>
/// <param name="Sequence">原始一次為一，重試上限為第三個。</param>
/// <param name="Mode">此次規劃唯一可用的 REGULAR 模式。</param>
/// <param name="ExpiresAtUtc">D12 UTC 截止點。續送前必須重驗仍在時限內且原單未清償或遭人工鎖定。</param>
public readonly record struct BillingAttemptIntent(Guid Id, BillingTenantScope Scope, Guid BillId, string OrderNo,
    int Sequence, string Mode, DateTimeOffset ExpiresAtUtc);

/// <summary>在權威時程內安排原單的 REGULAR 意圖，同一工作與原單版本都由持久化查驗。</summary>
public sealed class PaymentAttemptService
{
    private const int MaximumAttempts = 3;
    private readonly IBillingAuthority authority;
    private readonly IBillingOrderQuery query;
    private readonly IClock clock;

    /// <summary>借用隔離權威交易、只讀供應商查詢及 UTC 時鐘，不保留請求、token 或租約。</summary>
    public PaymentAttemptService(IBillingAuthority authority, IBillingOrderQuery query, IClock clock)
    {
        this.authority = authority ?? throw new ArgumentNullException(nameof(authority));
        this.query = query ?? throw new ArgumentNullException(nameof(query));
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    /// <summary>執行 D5 初次或 D8／D11 同號查詢時槽；D12 起只查原單，且在核對結果的同一交易內評估欠費。傳輸例外保留原單，交 F4 與共同例外入口。</summary>
    internal async Task<BillingPaymentStatus> ProcessAsync(BillingTenantScope scope, BillingCycleSnapshot cycle,
        BillingTimelineStage stage, DateTimeOffset chargeCutoffUtc, CancellationToken cancellationToken)
    {
        var before = await authority.ExecuteSettlementAsync(scope, transaction =>
        {
            var order = ReadOrder(transaction, scope, cycle);
            if (stage == BillingTimelineStage.Day12 && order.Status == BillingPaymentStatus.Paid)
                DelinquencyService.Review(transaction, cycle, BillingPaymentStatus.Paid);

            if (stage == BillingTimelineStage.Day5 && clock.UtcNow < chargeCutoffUtc && order.Attempts == 0 &&
                order.Status is BillingPaymentStatus.Unknown or BillingPaymentStatus.KnownRejected)
                Stage(transaction, order, stage, chargeCutoffUtc);
            return (Order: order, CanReconcile: order.Attempts > 0 &&
                transaction.IsAttemptTransportClosed(order.BillId, order.Attempts));
        }, cancellationToken, stage).ConfigureAwait(false);

        if (stage == BillingTimelineStage.Day5 || before.Order.Status == BillingPaymentStatus.Paid ||
            (stage == BillingTimelineStage.Day12 && before.Order.Attempts == 0))
            return before.Order.Status;

        var evidence = await query.QueryOriginalAsync(scope, before.Order.OrderNo, cancellationToken).ConfigureAwait(false);
        if (!evidence.SignatureVerified || !evidence.CorrelationVerified ||
            !ChargeService.IsExplicitCurrency(evidence.Currency) || !string.Equals(evidence.OrderNo, before.Order.OrderNo, StringComparison.Ordinal))
            return BillingPaymentStatus.Unknown;

        return await authority.ExecuteSettlementAsync(scope, transaction =>
        {
            var current = ReadOrder(transaction, scope, cycle);
            if (current.Version != before.Order.Version)
            {
                if (stage != BillingTimelineStage.Day12)
                    return current.Status;

                // 查詢中的原單變更時，只有已入帳能由當前權威狀態確認；拒絕須重新查證。
                if (current.Status != BillingPaymentStatus.Paid)
                    return BillingPaymentStatus.Unknown;
                DelinquencyService.Review(transaction, cycle, BillingPaymentStatus.Paid);
                return BillingPaymentStatus.Paid;
            }

            var result = ChargeService.ApplyVerified(transaction, scope, evidence, clock, current);
            if (stage == BillingTimelineStage.Day12)
            {
                if (result == BillingPaymentStatus.KnownRejected &&
                    (!before.CanReconcile || !transaction.IsAttemptTransportClosed(current.BillId, current.Attempts)))
                    return BillingPaymentStatus.Unknown;

                DelinquencyService.Review(transaction, cycle, result);
                return result;
            }

            if (result == BillingPaymentStatus.KnownRejected &&
                clock.UtcNow < chargeCutoffUtc && before.CanReconcile &&
                transaction.IsAttemptTransportClosed(current.BillId, current.Attempts) &&
                current.Status != BillingPaymentStatus.RejectedForMismatch &&
                current.Attempts is > 0 and < MaximumAttempts && current.LastAttemptDay > 0 &&
                (int)stage > current.LastAttemptDay)
            {
                Stage(transaction, current, stage, chargeCutoffUtc);
            }
            return result;
        }, cancellationToken, stage).ConfigureAwait(false);
    }

    /// <summary>同交易讀案單及精確嚴格比較原商戶訂單識別與應收主鍵。</summary>
    private static BillingOrder ReadOrder(IBillingTransaction transaction, BillingTenantScope scope, BillingCycleSnapshot cycle)
    {
        ChargeService.ValidateScope(transaction, scope);
        var order = transaction is IBillingScheduledOrder scheduled
            ? scheduled.FindScheduledOrder(cycle)
            : transaction.FindOrder(cycle.OrderNo)
            ?? throw new InvalidOperationException("The billing cycle original order is missing.");
        order.Validate(scope, cycle.OrderNo);
        if (order.BillId != cycle.Id || order.Due != cycle.Input.Due)
            throw new InvalidOperationException("The original billing order does not match its cycle.");
        return order;
    }

    /// <summary>以 CAS 保存本次唯一序號與工作時槽；後續失聯先查原案，不重送此個意圖。</summary>
    private static void Stage(IBillingTransaction transaction, BillingOrder order, BillingTimelineStage stage,
        DateTimeOffset chargeCutoffUtc)
    {
        int sequence = checked(order.Attempts + 1);
        var updated = order with { Attempts = sequence, LastAttemptDay = (int)stage, Version = checked(order.Version + 1),
            Status = BillingPaymentStatus.Unknown };
        if (!transaction.TryUpdateOrder(updated, order.Version))
            throw new InvalidOperationException("The billing attempt changed before staging.");
        var id = DeterministicGuid.Create("goodshepherd.billing.attempt", order.Scope.TenantId, order.BillId, sequence);
        transaction.StageAttempt(new BillingAttemptIntent(id, order.Scope, order.BillId, order.OrderNo, sequence, "REGULAR", chargeCutoffUtc));
    }
}
