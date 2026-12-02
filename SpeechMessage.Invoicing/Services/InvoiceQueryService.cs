/*
檔案整體說明
目的與定位：提供 E6 發票查詢頁服務，將資料存取候選轉成可發布的穩定分頁。
主要功能與流程：先驗證 keyset 頁面上限及游標欄位成對存在，再以呼叫端提供的已解析 SellerScope 呼叫讀取 store；收到完整候選後，檢查 InvoiceId 不為空且頁內唯一，最後以建立時間及穩定 ID 排序並複製為不可變結果。回傳游標只定位下一頁，store 每次仍重新核對完整 seller scope。
使用邊界與維護：服務不解析身份、不持有 Session 或跨呼叫快取；Store 每次重驗完整賣方與租戶範圍。投影僅含來源類型、發票狀態、票號及金額，不含買受人完整資料或秘密。重複 ID 是資料衝突，會記錄不含個資的警告並整批拒絕；取消與 SQL 資源清理由 store 完成，服務不吞掉失敗。
*/
using System.Collections.Immutable;
using System.Data.SqlTypes;
using Microsoft.Extensions.Logging;
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Models;

namespace SpeechMessage.Invoicing.Services;

/// <summary>讀取並驗證賣方發票頁面後才發布完整、穩定排序的不可變結果。</summary>
public sealed class InvoiceQueryService(IInvoiceReadStore store, ILogger<InvoiceQueryService> logger)
{
    private const int MaximumPageSize = 100;
    private static readonly Action<ILogger, Exception?> DuplicateIdentityWarning =
        LoggerMessage.Define(LogLevel.Warning, new EventId(6101, nameof(DuplicateIdentityWarning)),
            "Invoice query candidate contains an invalid or repeated stable invoice identity.");

    /// <summary>依服務端已解析賣方範圍取得一頁發票，不接受 caller 提供的賣方識別。</summary>
    /// <param name="scope">可信主機解析的完整賣方範圍。</param>
    /// <param name="query">一開始的頁碼及不超過 100 的頁面大小。</param>
    /// <param name="cancellationToken">傳遞到資料庫讀取的取消訊號。</param>
    /// <returns>全頁 ID 驗證成功後發布的不可變發票列及總數。</returns>
    public async Task<InvoicePage> ListAsync(SellerScope scope, InvoiceQuery query,
        CancellationToken cancellationToken)
    {
        ValidatePage(query.PageSize);
        if (query.BeforeCreatedAtUtc.HasValue != query.BeforeInvoiceId.HasValue)
            throw new ArgumentException("Both invoice cursor values must be supplied together.", nameof(query));
        var candidate = await store.ListInvoicesAsync(scope, query, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var ids = new HashSet<Guid>();
        foreach (var item in candidate.Items)
        {
            if (item.InvoiceId == Guid.Empty || !ids.Add(item.InvoiceId))
            {
                DuplicateIdentityWarning(logger, null);
                throw new InvalidDataException("The invoice query contains an invalid or repeated stable identity.");
            }
        }

        if (candidate.Items.Count > query.PageSize + 1 || candidate.TotalCount < candidate.Items.Count)
            throw new InvalidDataException("The invoice store returned an invalid bounded page candidate.");
        var ordered = candidate.Items
            .OrderByDescending(item => item.CreatedAtUtc)
            // 游標的同時刻順序必須與 SQL uniqueidentifier 比較相同，否則會跳過或重複發布。
            .ThenBy(item => new SqlGuid(item.InvoiceId))
            .ToArray();
        var hasMore = ordered.Length > query.PageSize;
        var published = ordered.Take(query.PageSize).ToImmutableArray();
        var last = published.LastOrDefault();
        return new InvoicePage(published, candidate.TotalCount,
            hasMore ? last?.CreatedAtUtc : null, hasMore ? last?.InvoiceId : null);
    }

    /// <summary>限制 keyset 頁面大小，避免無界候選集合和過量記憶體配置。</summary>
    /// <param name="pageSize">要求的每頁列數。</param>
    internal static void ValidatePage(int pageSize)
    {
        if (pageSize is < 1 or > MaximumPageSize)
        {
            throw new ArgumentOutOfRangeException(nameof(pageSize), "The requested invoice page is outside the supported bounds.");
        }
    }
}
