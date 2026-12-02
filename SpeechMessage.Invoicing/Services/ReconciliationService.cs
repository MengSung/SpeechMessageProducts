/*
檔案整體說明
目的與定位：依 Asia/Taipei 業務日比對產品收費帳冊與同賣方已建發票，並將 Missing／Extra 差異安全發布。
主要流程：服務完整消費來源帳冊、讀取同日同賣方發票、以精確 SourceKind/SourceId 組成 operation-local 對照表，待全部來源成功後產生差異。來源參照以 UTF-8 位元組長度前綴編碼再計算 SHA-256，僅摘要交付 SQL；資料庫以既有 UQ_EiRecon_Item 在單一交易跨程序去重。
使用邊界與維護：輸入日期是 DateOnly，沒有使用伺服器今日或本地時區；SQL 以 +08:00 日界選發票，完整 SellerScope 再驗證。來源序列只由 await foreach 消費並釋放，候選上限 100,000；原始來源識別僅存在單次方法記憶體，不記錄、不持久化。
失敗與驗證：重複來源鍵、無效金額／鍵、超量、來源故障或取消均在發布前失敗。完整差異候選生成後單次交易發布，交易失敗回滾；EiSql 測試驗證缺少／多出與重試唯一性及不存明文。
*/
using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Models;

namespace SpeechMessage.Invoicing.Services;

/// <summary>比對臺灣業務日的收費帳冊與賣方發票，僅持久化來源摘要及 Missing／Extra 差異。</summary>
/// <param name="ledger">產品端依可信賣方提供的非同步來源帳冊。</param>
/// <param name="store">讀取同賣方發票及單交易發布差異的持久化邊界。</param>
public sealed class ReconciliationService(IInvoiceSourceLedger ledger, IAwardAndReconciliationStore store)
{
    /// <summary>每次 operation 對帳最多處理的來源列與發票列數，避免外部來源造成無界記憶體保留。</summary>
    private const int MaximumEntries = 100_000;

    /// <summary>讀取完整來源與發票集合、計算差異，最後一次性提交已雜湊的差異候選。</summary>
    /// <param name="scope">由伺服器授權解析的完整賣方範圍。</param>
    /// <param name="businessDate">Asia/Taipei 業務日的純日期。</param>
    /// <param name="cancellationToken">停止來源、SQL 讀取或交易；不留下部分發布。</param>
    /// <returns>帳冊缺發票與發票缺帳冊的差異數。</returns>
    public async Task<ReconciliationResult> ReconcileAsync(SellerScope scope, DateOnly businessDate,
        CancellationToken cancellationToken)
    {
        if (scope.SellerId == Guid.Empty) throw new UnauthorizedAccessException("An authorized invoice seller scope is required.");
        var sourceEntries = new Dictionary<SourceKey, InvoiceSourceEntry>();
        await foreach (var entry in ledger.ReadAsync(scope, businessDate, cancellationToken)
            .WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (sourceEntries.Count >= MaximumEntries) throw new InvalidDataException("The source ledger exceeds its entry limit.");
            ValidateEntry(entry);
            var key = new SourceKey(entry.SourceKind, entry.SourceId);
            if (!sourceEntries.TryAdd(key, entry)) throw new InvalidDataException("The source ledger contains a duplicate business identity.");
        }

        var invoices = await store.ReadInvoicesAsync(scope, businessDate, cancellationToken).ConfigureAwait(false);
        if (invoices.Length > MaximumEntries) throw new InvalidDataException("The invoice projection exceeds its entry limit.");
        var invoiceEntries = new Dictionary<SourceKey, ReconciliationEntry>();
        foreach (var invoice in invoices)
        {
            ValidateEntry(invoice);
            if (invoice.InvoiceId is null || !invoiceEntries.TryAdd(new SourceKey(invoice.SourceKind, invoice.SourceId), invoice))
            {
                throw new InvalidDataException("The invoice projection contains an invalid or duplicate business identity.");
            }
        }

        var differences = ImmutableArray.CreateBuilder<ReconciliationDifference>();
        foreach (var (key, source) in sourceEntries)
        {
            if (!invoiceEntries.ContainsKey(key))
            {
                differences.Add(new ReconciliationDifference(1, HashSourceReference(key), null, source.TotalAmount, null));
            }
        }

        foreach (var (key, invoice) in invoiceEntries)
        {
            if (!sourceEntries.ContainsKey(key))
            {
                differences.Add(new ReconciliationDifference(2, HashSourceReference(key), invoice.InvoiceId,
                    null, invoice.Amount));
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        var candidate = differences.ToImmutable();
        await store.PublishDifferencesAsync(scope, businessDate, candidate, cancellationToken).ConfigureAwait(false);
        return new ReconciliationResult(candidate.Count(item => item.DifferenceKind == 1),
            candidate.Count(item => item.DifferenceKind == 2));
    }

    /// <summary>檢查來源識別可用且金額為整數非負新臺幣元，拒絕錯誤資料而不嘗試修補。</summary>
    private static void ValidateEntry(InvoiceSourceEntry entry)
    {
        if (entry is null || string.IsNullOrEmpty(entry.SourceKind) || entry.SourceKind.Length > 64
            || string.IsNullOrEmpty(entry.SourceId) || entry.SourceId.Length > 180
            || entry.TotalAmount < 0 || decimal.Truncate(entry.TotalAmount) != entry.TotalAmount)
        {
            throw new InvalidDataException("A reconciliation source entry is invalid.");
        }
    }

    /// <summary>同一驗證規則適用於發票投影的 operation-local 基底類別與來源鍵。</summary>
    private static void ValidateEntry(ReconciliationEntry entry)
    {
        if (entry is null || string.IsNullOrEmpty(entry.SourceKind) || entry.SourceKind.Length > 64
            || string.IsNullOrEmpty(entry.SourceId) || entry.SourceId.Length > 180
            || entry.Amount < 0 || decimal.Truncate(entry.Amount) != entry.Amount)
        {
            throw new InvalidDataException("An invoice reconciliation entry is invalid.");
        }
    }

    /// <summary>
    /// 將兩個來源欄位以各自 UTF-8 位元組長度的 32 位元大端前綴編碼，再做 SHA-256；
    /// 前綴避免分隔字元或連接字串造成鍵碰撞，原始位元組緩衝僅在本呼叫內使用。
    /// </summary>
    private static string HashSourceReference(SourceKey key)
    {
        var kind = Encoding.UTF8.GetBytes(key.Kind);
        var id = Encoding.UTF8.GetBytes(key.Id);
        var encoded = new byte[sizeof(int) + kind.Length + sizeof(int) + id.Length];
        BinaryPrimitives.WriteInt32BigEndian(encoded.AsSpan(0, sizeof(int)), kind.Length);
        kind.CopyTo(encoded.AsSpan(sizeof(int)));
        var idLengthOffset = sizeof(int) + kind.Length;
        BinaryPrimitives.WriteInt32BigEndian(encoded.AsSpan(idLengthOffset, sizeof(int)), id.Length);
        id.CopyTo(encoded.AsSpan(idLengthOffset + sizeof(int)));
        return Convert.ToHexString(SHA256.HashData(encoded));
    }

    /// <summary>明確採用 Ordinal 精確語意，避免資料庫定序或文化設定合併不同來源鍵。</summary>
    private readonly record struct SourceKey(string Kind, string Id);
}
