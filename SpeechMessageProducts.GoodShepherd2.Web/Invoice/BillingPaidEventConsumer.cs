/*
檔案整體說明
目的與定位：此檔是好牧人 2.0 G4-5 的付款事件消費入口，位於 Web Host 與共通發票橋之間。
主要功能與流程：只接受由帳務權威 outbox 投遞的不可變 BillingPaidEvent，將原事件識別、教會、帳單、
商戶原單、金額、幣別及 UTC 入帳時間逐欄轉成 BillingPaidNotice，並完整 await InvoiceIssueHandler。
輸入事件不直接授權發票或建立第二筆付款，發票橋仍須讀回原帳務、付款證據、帳期與共通發票意圖。
使用邊界與維護：本類不保存事件、重試佇列、Session、連線或秘密。每次呼叫只在單一 scoped Host 操作中
借用事件值，取消權杖原樣傳遞；未知結果交由 outbox 以原 EventId 重播，不在此處生成新識別或吞掉例外。
正式投遞者、耐久 outbox 及其排空責任由帳務 Host 擁有；本檔的合成測試不代表正式投遞已接線。
*/
using System;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessageProducts.GoodShepherd.Core.Billing;
using SpeechMessageProducts.GoodShepherd.Core.InvoiceBridge;

namespace SpeechMessageProducts.GoodShepherd2.Web.Invoice;

/// <summary>將權威帳務 outbox 的已付款事件轉交既有發票橋，並保留原事件識別供冪等續作。</summary>
/// <param name="handler">Host scope 擁有的發票交接流程；呼叫期間借用且不另行保存。</param>
internal sealed class BillingPaidEventConsumer(InvoiceIssueHandler handler)
{
    /// <summary>
    /// 逐欄保留原付款事件並等候發票橋核對。呼叫者須是正式帳務 outbox，不能由公開 HTTP 或匿名回跳直接呼叫。
    /// 逾時或取消不代表遠端交易未提交，故例外向 outbox 傳遞，由其依相同 EventId 重播或對帳。
    /// </summary>
    /// <param name="message">已由同一帳務交易持久化的已付款事件。</param>
    /// <param name="cancellationToken">當次 Host／outbox 作業取消權杖，原樣傳入發票橋。</param>
    /// <returns>發票橋確認已交接，或要求 outbox 保留原事件供續作。</returns>
    public Task<InvoiceBridgeResult> HandleAsync(BillingPaidEvent message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        cancellationToken.ThrowIfCancellationRequested();

        var notice = new BillingPaidNotice(message.EventId, message.TenantId, message.BillId, message.OrderNumber,
            message.Amount, message.Currency, message.PaidAtUtc);
        return handler.HandleAsync(notice, cancellationToken);
    }
}
