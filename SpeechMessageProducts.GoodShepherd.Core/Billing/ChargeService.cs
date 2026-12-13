/*
 * 檔案整體說明
 *
 * 目的與定位：執行 G4-1 回呼入帳門檻，隔離銀行觀察與權威已記帳狀態。
 * 主要功能與流程：授權商店範圍內查原單，精確驗金額及幣別；成功只在同交易 CAS 並暫存一次發票事件。
 * 使用邊界與維護：不擁有外部資源，不保存 HttpContext、token 或其他教會資料。交易唯一由 authority 擁有；診斷只接受結構化安全值。
 * 失敗與驗證：銀行付訖但無原單必告警，成功缺幣別維持未知，明確拒絕可缺幣別；不發送、扣款或查新單。離線替身驗證原子性與事件去重。
 */
using System;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Rules;

namespace SpeechMessageProducts.GoodShepherd.Core.Billing;

/// <summary>唯有具明確幣別、精確金額及可信原單的付款可透過本服務入帳。</summary>
public sealed class ChargeService
{
    private readonly IBillingAuthority authority;
    private readonly IClock clock;

    /// <summary>借用權威交易及 UTC 時鐘，不會建立自己的連線、計時器或背景工作。</summary>
    public ChargeService(IBillingAuthority authority, IClock clock)
    {
        this.authority = authority ?? throw new ArgumentNullException(nameof(authority));
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    /// <summary>套用供應商證據。未知結果不更新付款終態；任何失敗都不能觸發扣款。</summary>
    public Task<BillingPaymentStatus> ApplyCallbackAsync(BillingTenantScope scope, BillingProviderEvidence evidence,
        CancellationToken cancellationToken = default)
    {
        scope.Validate();
        cancellationToken.ThrowIfCancellationRequested();
        if (!evidence.SignatureVerified || !evidence.CorrelationVerified || !BillingTenantScope.ValidIdentifier(evidence.OrderNo) ||
            (!IsExplicitCurrency(evidence.Currency) && !(evidence.IsKnownRejection && evidence.Currency is null)) ||
            evidence.Outcome == BillingProviderOutcome.Paid && evidence.Amount is null)
            return Task.FromResult(BillingPaymentStatus.Unknown);

        return authority.ExecuteSettlementAsync(scope, transaction =>
        {
            ValidateScope(transaction, scope);
            return ApplyVerified(transaction, scope, evidence, clock, transaction.FindOrder(evidence.OrderNo));
        }, cancellationToken);
    }

    /// <summary>沿用本次交易剛查驗的同教會原單，避免排程重複讀取；callback 及同單查詢共用入帳與診斷。</summary>
    internal static BillingPaymentStatus ApplyVerified(IBillingTransaction transaction, BillingTenantScope scope,
        BillingProviderEvidence evidence, IClock clock, BillingOrder? found)
    {
        if (found is null)
        {
            var missing = evidence.Outcome == BillingProviderOutcome.Paid ? BillingPaymentStatus.OrderMissing : BillingPaymentStatus.Unknown;
            Record(transaction, scope, evidence, missing, alert: missing == BillingPaymentStatus.OrderMissing);
            return missing;
        }

        var order = found.Value;
        order.Validate(scope, evidence.OrderNo);
        if (evidence.Outcome != BillingProviderOutcome.Paid || evidence.Amount is not decimal amount ||
            !IsExplicitCurrency(evidence.Currency))
        {
            // 已入帳的原單不可被較晚抵達的拒絕覆寫。缺幣別僅可辨識拒絕，不能授權排程重扣。
            if (order.Status == BillingPaymentStatus.Paid && evidence.IsKnownRejection)
                return BillingPaymentStatus.Paid;
            bool isProvenRejection = evidence.IsKnownRejection && evidence.Amount == order.Due.Amount &&
                (evidence.Currency is null || string.Equals(evidence.Currency, order.Due.Currency, StringComparison.Ordinal));
            var outcome = isProvenRejection ? BillingPaymentStatus.KnownRejected : BillingPaymentStatus.Unknown;
            Record(transaction, scope, evidence, outcome, alert: false);
            return order.Status == BillingPaymentStatus.Paid ? BillingPaymentStatus.Paid : outcome;
        }

        if (amount != order.Due.Amount || !string.Equals(evidence.Currency, order.Due.Currency, StringComparison.Ordinal))
        {
            Record(transaction, scope, evidence, BillingPaymentStatus.RejectedForMismatch, alert: true);
            if (order.Status != BillingPaymentStatus.Paid && order.Status != BillingPaymentStatus.RejectedForMismatch &&
                !transaction.TryUpdateOrder(order with { Status = BillingPaymentStatus.RejectedForMismatch, Version = checked(order.Version + 1) },
                    order.Version))
                throw new InvalidOperationException("The billing order changed before reconciliation could be staged.");
            return BillingPaymentStatus.RejectedForMismatch;
        }

        if (order.Status == BillingPaymentStatus.Paid) return BillingPaymentStatus.Paid;
        if (!transaction.TryUpdateOrder(order with { Status = BillingPaymentStatus.Paid, Version = checked(order.Version + 1) }, order.Version))
            throw new InvalidOperationException("The billing order changed before posting.");

        var eventId = DeterministicGuid.Create("goodshepherd.billing.paid", scope.TenantId, order.BillId);
        transaction.StagePaidEvent(new BillingPaidEvent(eventId, scope.TenantId, order.BillId, order.OrderNo,
            amount, order.Due.Currency, clock.UtcNow.ToUniversalTime()));
        DelinquencyService.RecoverIfCleared(transaction);
        return BillingPaymentStatus.Paid;
    }

    /// <summary>核對交易取得的固定租戶與商店，不將另一商店結果當可讀本案。</summary>
    internal static void ValidateScope(IBillingTransaction transaction, BillingTenantScope scope)
    {
        if (transaction.Scope != scope)
            throw new InvalidOperationException("The billing authority returned a different transaction scope.");
    }

    /// <summary>只接受精確 ISO 外形。與帳單幣別的實質不符（包括不支援的 ISO 代碼）一律不入帳。</summary>
    internal static bool IsExplicitCurrency(string? value) =>
        value is { Length: 3 } && value[0] is >= 'A' and <= 'Z' && value[1] is >= 'A' and <= 'Z' && value[2] is >= 'A' and <= 'Z';

    /// <summary>依同教會、商店、訂單及安全觀察建立診斷；從未驗證的來源不取文字。</summary>
    internal static void Record(IBillingTransaction transaction, BillingTenantScope scope, BillingProviderEvidence evidence,
        BillingPaymentStatus stage, bool alert)
    {
        var status = BillingTenantScope.ValidIdentifier(evidence.ProviderStatus) ? evidence.ProviderStatus : null;
        var code = BillingTenantScope.ValidIdentifier(evidence.ProviderCode) ? evidence.ProviderCode : null;
        var description = SafeDescription(evidence.ProviderDescription);
        var id = DeterministicGuid.Create("goodshepherd.billing.incident", scope.TenantId, scope.ProviderCode, scope.MerchantId,
            evidence.OrderNo, (int)stage, status ?? "", code ?? "", description ?? "");
        transaction.RecordIncident(new BillingIncident(id, scope.TenantId, evidence.OrderNo, stage, status, code, description), alert);
    }

    /// <summary>驗證 adapter 已篩選說明的結構，再保留安全原文；防止多行或明顯卡號污染日誌。</summary>
    private static string? SafeDescription(string? value)
    {
        if (value is null || value.Length > 256) return null;
        int digits = 0;
        foreach (var character in value)
        {
            if (char.IsControl(character)) return null;
            if (character is >= '0' and <= '9')
            {
                if (++digits >= 12) return null;
            }
            else if (character is not (' ' or '-'))
            {
                digits = 0;
            }
        }
        return value;
    }
}
