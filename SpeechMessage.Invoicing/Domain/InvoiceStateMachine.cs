/*
檔案整體說明
目的與定位：定義電子發票的狀態轉移合約，使開立與後續操作使用同一套允許表。
主要功能與流程：依目前狀態及目標狀態驗證方向。重複回執若沒有狀態變化由呼叫端忽略；沒有明列的方向拒絕，資料庫仍須核對 RowVersion、賣方與操作。
使用邊界與維護：這是同步純函式，不擁有 SQL、通道、憑證、計時器或共享狀態。允許方向不是授權或送件依據，操作仍須核對權威證據、原編號與佇列旗標。全狀態組合測試驗證允許及拒絕路徑。
*/
using SpeechMessage.Invoicing.Models;

namespace SpeechMessage.Invoicing.Domain;

/// <summary>持久化狀態的目標跳轉不符合產品規則，僅保留狀態列舉以利診斷。</summary>
/// <param name="current">目前同賣方持久狀態。</param>
/// <param name="next">本次要提交的狀態。</param>
public sealed class InvalidInvoiceTransitionException(InvoiceState current, InvoiceState next)
    : InvalidOperationException($"Invoice state transition {current} -> {next} is not allowed.");

/// <summary>集中核對目前可用的狀態方向，不負責發送或讀寫資料。</summary>
public static class InvoiceStateMachine
{
    /// <summary>
    /// 拒絕未核定的轉換。相同狀態應由上游當成無狀態更新處理，以免重複或亂序事件覆寫證據。
    /// </summary>
    /// <param name="current">從同賣方資料庫版本取回的來源狀態。</param>
    /// <param name="next">經原操作與證據分流的候選狀態。</param>
    public static void RequireTransition(InvoiceState current, InvoiceState next)
    {
        var allowed = (current, next) switch
        {
            (InvoiceState.Draft, InvoiceState.Ready) => true,
            (InvoiceState.Ready, InvoiceState.Sending) => true,
            (InvoiceState.Sending, InvoiceState.Issued or InvoiceState.Deposited or InvoiceState.Unknown or
                InvoiceState.NeedsFix or InvoiceState.ManualReview) => true,
            (InvoiceState.Unknown, InvoiceState.Issued or InvoiceState.Deposited or
                InvoiceState.NeedsFix or InvoiceState.ManualReview) => true,
            // 同一原操作的權威開立證據優先於較早的拒絕回訊；不會重新送件。
            (InvoiceState.ManualReview or InvoiceState.NeedsFix, InvoiceState.Issued or InvoiceState.Deposited) => true,
            (InvoiceState.Issued, InvoiceState.Deposited or InvoiceState.Voiding) => true,
            (InvoiceState.Deposited, InvoiceState.Voiding) => true,
            (InvoiceState.Voiding, InvoiceState.Voided or InvoiceState.ManualReview) => true,
            _ => false
        };
        if (!allowed)
        {
            throw new InvalidInvoiceTransitionException(current, next);
        }
    }
}
