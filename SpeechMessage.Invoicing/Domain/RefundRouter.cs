/*
檔案整體說明
目的與定位：用同賣方原發票的權威日期及金額選擇離線退款處置，供後台工作流程呼叫。
主要功能與流程：驗證原票與退款額，全額且在作廢期限內時選 F0501；其餘金額退款選 G0401。只修正資料時需要仍在期限內，結果保留原票號及開立時刻供 F0701 後重傳 F0401。
使用邊界與維護：輸入由已驗證的賣方發票快照提供，這一層不查詢、修改、快取、傳輸或新建發票。呼叫端仍須在同賣方交易內寫入作業或折讓，測試證明分流和保存身分。
*/
using SpeechMessage.Invoicing.Models;

namespace SpeechMessage.Invoicing.Domain;

/// <summary>本次合法處置需要的原發票身分及操作種類；金額為新臺幣元。</summary>
/// <param name="Kind">作廢、折讓或註銷重開。</param>
/// <param name="OriginalNumber">已持久化的同賣方原票號。</param>
/// <param name="OriginalIssueTime">原開立時刻，重傳時仍然保持。</param>
public sealed record RefundDirective(OperationKind Kind, string OriginalNumber, DateTimeOffset OriginalIssueTime);

/// <summary>在交易前的純值退款分流。呼叫端須在保存時用相同快照版本重新核對。</summary>
/// <param name="cutoff">當次賣方通道的作廢時限設定。</param>
public sealed class RefundRouter(VoidCutoffPolicy cutoff)
{
    /// <summary>按合法處置及同發票原身分回傳可追蹤的操作；過期的資料修正不能以退款替代。</summary>
    /// <param name="invoice">伺服器於授權範圍內取得的原發票。</param>
    /// <param name="refundAmount">由伺服器核對的退款金額。</param>
    /// <param name="dataFixOnly">金額完全不變而只修正允許的欄位。</param>
    /// <returns>本次處置決策；無合法處置時拋出業務驗證例外。</returns>
    public RefundDirective Route(InvoiceSnapshot invoice, decimal refundAmount, bool dataFixOnly = false)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        if (invoice.State is not (InvoiceState.Issued or InvoiceState.Deposited) ||
            string.IsNullOrWhiteSpace(invoice.InvoiceNumber) || invoice.IssuedAtUtc is not { } issuedAt)
        {
            throw new InvalidOperationException("The original invoice has no confirmed issue identity.");
        }

        if (dataFixOnly)
        {
            if (refundAmount != 0 || !cutoff.Allows(issuedAt))
            {
                throw new InvalidOperationException("The original invoice cannot be cancelled and reissued.");
            }
            return new RefundDirective(OperationKind.CancelReissue, invoice.InvoiceNumber, issuedAt);
        }

        if (refundAmount <= 0 || refundAmount > invoice.Request.TotalAmount || decimal.Truncate(refundAmount) != refundAmount)
        {
            throw new ArgumentOutOfRangeException(nameof(refundAmount));
        }
        var operation = refundAmount == invoice.Request.TotalAmount && cutoff.Allows(issuedAt)
            ? OperationKind.Void : OperationKind.Allowance;
        return new RefundDirective(operation, invoice.InvoiceNumber, issuedAt);
    }
}
