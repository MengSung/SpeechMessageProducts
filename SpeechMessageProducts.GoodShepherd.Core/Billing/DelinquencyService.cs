/*
 * 檔案整體說明
 *
 * 目的與定位：G4-1 D12 欠費、連續兩期暫停與補繳回復的權威狀態轉移。
 * 主要功能與流程：在同教會交易讀已提交付款及當次可證的明確拒絕，逐月更新計數與版本；兩期仍未清償才形成暫停投影。
 * 使用邊界與維護：核心不換宮格；同交易保存生命週期狀態，提交後的消費者依版本取得最新教會與訊息權限。
 * 失敗與驗證：未知與待人工核對保留欠費期、版本及權限原樣。期間重送、舊月份與部分補繳不得重複推進或提早解除暫停。
 */
using System;

namespace SpeechMessageProducts.GoodShepherd.Core.Billing;

/// <summary>同教會帳務生命週期狀態，不變更教會會員、憑證或教會連線。</summary>
public enum BillingAccessStatus
{
    /// <summary>無本功能造成的停權。</summary>
    Active,

    /// <summary>已出現欠費，仍維持目前使用權。</summary>
    Delinquent,

    /// <summary>跨連續兩個仍未清償的帳期，暫停。</summary>
    Suspended
}

/// <summary>同教會欠費計數、最近完成檢查月份及資料版本。跨期補繳在原子交易重新檢查全部權威欠費。</summary>
/// <param name="LastReviewed">最近 D12 已完成的用量期，初始可以空。</param>
/// <param name="ConsecutiveUnpaid">目前仍未清償的連續欠費期數，飽和於二。</param>
/// <param name="Version">同教會狀態版本，初始零；消費端以版本拒絕遲到狀態。</param>
/// <param name="Status">本服務的教會帳務生命週期。</param>
public readonly record struct BillingDelinquencyState(BillingMonth? LastReviewed, int ConsecutiveUnpaid, long Version,
    BillingAccessStatus Status);

/// <summary>執行 G4-1 的欠費與清償狀態轉移，權威交易及排程由呼叫端擁有。</summary>
public static class DelinquencyService
{
    /// <summary>在 D12 套用當次已驗原單結果的同一權威交易中評估欠費。只有明確拒絕或已入帳可完成該期檢查。</summary>
    internal static void Review(IBillingTransaction transaction, BillingCycleSnapshot cycle, BillingPaymentStatus observed)
    {
        var current = transaction.ReadDelinquency();
        var month = cycle.Input.Period.FirstDay();
        var previousMonth = current.LastReviewed?.FirstDay();
        if (previousMonth >= month) return;

        var order = transaction.FindOrder(cycle.OrderNo)
            ?? throw new InvalidOperationException("The delinquency cycle original order is missing.");
        order.Validate(cycle.Scope, cycle.OrderNo);
        if (order.BillId != cycle.Id || order.Due != cycle.Input.Due)
            throw new InvalidOperationException("The original billing order does not match its delinquency cycle.");

        // 已付款以交易中的權威原單為準。其餘只有當次明確拒絕才可登錄欠費。
        bool paid = order.Status == BillingPaymentStatus.Paid;
        if (!paid && (observed != BillingPaymentStatus.KnownRejected || order.Status == BillingPaymentStatus.RejectedForMismatch))
            return;

        int count = 0;
        if (!paid)
        {
            bool consecutive = previousMonth?.AddMonths(1) == month && current.LastReviewed is BillingMonth reviewed &&
                transaction.HasUnpaidDelinquency(reviewed);
            transaction.MarkUnpaidPeriod(cycle.Input.Period, cycle.Id);
            count = consecutive ? Math.Min(2, current.ConsecutiveUnpaid + 1) : 1;
        }

        var status = !transaction.HasUnpaidDelinquency() ? BillingAccessStatus.Active :
            count >= 2 || current.Status == BillingAccessStatus.Suspended ? BillingAccessStatus.Suspended : BillingAccessStatus.Delinquent;
        transaction.SaveDelinquency(new BillingDelinquencyState(cycle.Input.Period, count, checked(current.Version + 1), status));
    }

    /// <summary>成功入帳後同交易檢查清償，防止只補最近一期就解除仍存在的暫停狀態。</summary>
    internal static void RecoverIfCleared(IBillingTransaction transaction)
    {
        var current = transaction.ReadDelinquency();
        if (current.Status == BillingAccessStatus.Active)
            return;

        // 兩期同時補繳時，兩邊都可能看到另一期尚未入帳。部分清償也要競爭同一帳戶版本，
        // 讓失敗的一方整筆回滾，重讀原單後才能依最新餘額決定是否解除暫停。
        var next = current with { Version = checked(current.Version + 1) };
        if (!transaction.HasUnpaidDelinquency())
            next = next with { ConsecutiveUnpaid = 0, Status = BillingAccessStatus.Active };
        transaction.SaveDelinquency(next);
    }
}
