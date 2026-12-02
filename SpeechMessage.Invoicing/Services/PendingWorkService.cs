/*
檔案整體說明
目的與定位：提供 E6 後台待辦清單服務，集中呈現未知結果、待修正、待人工、存證逾期與持久對帳差異。
主要功能與流程：驗證 keyset cursor 完整性與頁面大小後呼叫讀取 store；在整頁候選中驗證待辦資料庫 ID 非空且唯一，按持久時間及穩定 ID 排序，再複製成不可變頁面。下一頁 cursor 包含排序鍵與原始待辦列 ID，僅供定位且不取代賣方授權檢查。
使用邊界與維護：所有查詢都使用主機解析的完整 SellerScope 並由 store 逐次重新核對；服務不持有 Session、身份或跨使用者快取。標題為固定類型文字，投影不包含買受人完整資料、憑證或平台原始訊息。重複 ID fail closed，不以名稱去重；取消和 SQL 連線、命令、reader 的釋放由 store 負責。
*/
using System.Collections.Immutable;
using System.Data.SqlTypes;
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Models;

namespace SpeechMessage.Invoicing.Services;

/// <summary>依賣方範圍讀取、驗證及穩定排序待辦清單後才發布完整頁面。</summary>
public sealed class PendingWorkService(IInvoiceReadStore store)
{
    private const int MaximumPageSize = 100;

    /// <summary>取得 Unknown、NeedsFix、ManualReview、存證逾期及對帳差異的待辦頁面。</summary>
    /// <param name="scope">可信主機解析的完整賣方範圍。</param>
    /// <param name="query">完整或空白的 keyset 游標與不超過 100 的頁面大小。</param>
    /// <param name="cancellationToken">傳遞到資料庫讀取的取消訊號。</param>
    /// <returns>候選身分驗證成功後發布的不可變待辦列及總數。</returns>
    public async Task<PendingWorkPage> ListAsync(SellerScope scope,
        PendingWorkQuery query, CancellationToken cancellationToken)
    {
        InvoiceQueryService.ValidatePage(query.PageSize);
        if (query.BeforeOccurredAtUtc.HasValue != query.BeforeWorkItemId.HasValue ||
            query.BeforeOccurredAtUtc.HasValue != query.BeforeKind.HasValue ||
            query.BeforeOccurredAtUtc.HasValue != query.BeforeStableRowId.HasValue)
            throw new ArgumentException("All pending-work cursor values must be supplied together.", nameof(query));
        var candidate = await store.ListPendingWorkAsync(scope, query, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var ids = new HashSet<Guid>();
        foreach (var item in candidate.Items)
        {
            if (item.WorkItemId == Guid.Empty || !ids.Add(item.WorkItemId))
            {
                throw new InvalidDataException("The pending-work candidate contains an invalid or repeated stable identity.");
            }
        }

        if (candidate.Items.Count > query.PageSize + 1 || candidate.TotalCount < candidate.Items.Count)
            throw new InvalidDataException("The pending-work store returned an invalid bounded page candidate.");
        var ordered = candidate.Items.OrderByDescending(item => item.OccurredAtUtc)
            // 使用與資料庫 keyset 相同的比較順序，維持下一頁界線。
            .ThenBy(item => new SqlGuid(item.InvoiceId ?? item.WorkItemId))
            .ThenBy(item => item.Kind)
            .ThenBy(item => new SqlGuid(item.WorkItemId))
            .ToArray();
        var hasMore = ordered.Length > query.PageSize;
        var published = ordered.Take(query.PageSize).ToImmutableArray();
        var last = published.LastOrDefault();
        return new PendingWorkPage(published, candidate.TotalCount, last?.OccurredAtUtc,
            hasMore ? last?.InvoiceId ?? last?.WorkItemId : null,
            hasMore ? last?.Kind : null,
            hasMore ? last?.WorkItemId : null);
    }
}
