/*
檔案整體說明
目的與定位：提供單張發票的 E6 持久證據時間軸，不根據目前狀態或流程常識補造事件。
主要功能與流程：服務將完整 SellerScope、發票資料庫 ID 與取消 token 傳給讀取 store；Store 只回傳同賣方發票建立時間與 AuditEvent；服務驗證每筆事件均關聯該發票、事件 ID 非空且唯一，依 UTC 時間與穩定證據 ID 排序後原子發布。
使用邊界與維護：服務不保存使用者、租戶或跨請求狀態，亦不輸出原始通道回應、買受人資料或秘密。沒有持久事件時以 HasEvidence=false 和空集合明示，不推測驗證、送出、存證、通知或作廢。Store 擁有並釋放當次 SQL 資源；取消及資料衝突向上傳遞。
*/
using System.Collections.Immutable;
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Models;

namespace SpeechMessage.Invoicing.Services;

/// <summary>讀取單張發票的持久事件並驗證、排序後建立無推測事件的時間軸。</summary>
public sealed class InvoiceTimelineService(IInvoiceReadStore store)
{
    /// <summary>取得一張發票的持久時間軸證據；未知或無證據步驟不會由狀態補造。</summary>
    /// <param name="scope">可信主機解析的完整賣方範圍。</param>
    /// <param name="invoiceId">要求檢視的持久發票 ID。</param>
    /// <param name="cancellationToken">傳遞到資料庫查詢的取消訊號。</param>
    /// <returns>經關聯與穩定事件 ID 檢查後的時間軸；無證據以空集合呈現。</returns>
    public async Task<InvoiceTimeline> GetAsync(SellerScope scope, Guid invoiceId,
        CancellationToken cancellationToken)
    {
        if (invoiceId == Guid.Empty) throw new ArgumentException("A persisted invoice ID is required.", nameof(invoiceId));
        var candidate = await store.GetTimelineEvidenceAsync(scope, invoiceId, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var evidenceIds = new HashSet<Guid>();
        foreach (var evidence in candidate)
        {
            if (evidence.InvoiceId != invoiceId || evidence.EvidenceId == Guid.Empty || !evidenceIds.Add(evidence.EvidenceId))
            {
                throw new InvalidDataException("The invoice timeline contains invalid or repeated persisted evidence identity.");
            }
        }

        var events = candidate.OrderBy(item => item.OccurredAtUtc)
            .ThenBy(item => item.EvidenceId)
            .ToImmutableArray();
        return new InvoiceTimeline(invoiceId, events.Length != 0, events);
    }
}
