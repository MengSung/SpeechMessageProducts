/*
 * 檔案整體說明
 *
 * 目的與定位：提供好牧人年度奉獻收據與統計的核心資料投影，來源是同一教會正式收費列，
 * 以實際核銷時間和權威收費金額計算；輸出供 Web 查閱或產生收據資料。
 * 主要流程：依臺北日曆轉成年初到次年年初的 UTC 半開區間，先驗即時報表權限，再讀完整
 * 候選。逐列檢查正式主鍵、教會、金額及期間，重複或越界即拒絕。發布前重新查 F8，
 * 只有兩次都具財務權限才可發布會友明細，統計角色只取得可授權的彙總。
 * 使用邊界與維護：權威負責範圍內有界查詢和連線清理。候選只在單次呼叫內保有，發布時
 * 交付不可變資料及唯讀容器，無共享快取、Session、登入快照或背景資源；取消時不發布部分結果。
 * 失敗與驗證：重複資料庫 ID 與跨教會、區間外候選均為可診斷資料錯誤，測試以合成資料
 * 覆蓋臺北跨年、同金額不同識別、角色撤銷、重複 ID 與重讀。
 */
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Localization;

namespace SpeechMessageProducts.GoodShepherd.Core.OfferingPayments;

/// <summary>已核銷奉獻的權威投影，供財務明細及收據產生使用。</summary>
/// <param name="FeeId">正式收費資料庫主鍵；每個回應集合內必須唯一。</param>
/// <param name="ChurchId">正式教會主鍵，用於發布前核對資料邊界。</param>
/// <param name="ContactId">本教會財務有權查看的會友主鍵。</param>
/// <param name="CategoryId">該筆收費的正式奉獻類別。</param>
/// <param name="FeeAmount">權威收費單的已核銷金額；報表不由回呼內容或畫面欄位重算。</param>
/// <param name="ReconciledAt">實際核銷時間；以臺北日曆劃分年度。</param>
public sealed record OfferingReceiptRow(Guid FeeId, Guid ChurchId, Guid ContactId, Guid CategoryId, decimal FeeAmount,
    DateTimeOffset ReconciledAt);

/// <summary>經驗證的某年度快照，唯讀明細只供即時通過財務角色的操作者。</summary>
public sealed class OfferingAnnualReceipt
{
    /// <summary>接收本次操作組好的不可變結果；呼叫端交付的集合須已唯讀且無其他寫入者。</summary>
    internal OfferingAnnualReceipt(int year, int count, decimal total, IReadOnlyList<OfferingReceiptRow> details)
    {
        Year = year;
        Count = count;
        Total = total;
        Details = details;
    }

    /// <summary>所選的臺北曆年。</summary>
    public int Year { get; }
    /// <summary>符合範圍且已核銷的正式收費列數。</summary>
    public int Count { get; }
    /// <summary>相同收費來源的 TWD 費額合計。</summary>
    public decimal Total { get; }
    /// <summary>財務有權查閱時的收費明細。統計角色的結果為空集合。</summary>
    public IReadOnlyList<OfferingReceiptRow> Details { get; }
}

/// <summary>讀取、驗證與發布當次授權教會的已核銷奉獻資料。</summary>
public sealed class AnnualReceiptService
{
    private const string Taipei = "Asia/Taipei";
    private static readonly ChurchClock Calendar = new();
    private readonly IOfferingAuthorityStore _store;

    /// <summary>借用負責報表權限及資料查詢的權威介面；本服務不處置外借相依。</summary>
    public AnnualReceiptService(IOfferingAuthorityStore store) =>
        _store = store ?? throw new ArgumentNullException(nameof(store));

    /// <summary>讀取完整年度收據。依會友查收據必須具備明細授權，以免由單一會友總額推知敏感資料。</summary>
    /// <param name="actor">主機就此請求驗過的教會與操作者。</param>
    /// <param name="year">臺北曆年，必須可表示該年與下一年起點。</param>
    /// <param name="cancellationToken">可取消查詢及候選驗證的單次請求 token。</param>
    /// <param name="forContactId">選填，財務模式下依同教會會友主鍵取年度收據。</param>
    /// <param name="categoryId">選填，依正式奉獻類別計算結果。</param>
    public async Task<OfferingAnnualReceipt?> ReadAsync(OfferingActor actor, int year,
        CancellationToken cancellationToken, Guid? forContactId = null, Guid? categoryId = null)
    {
        actor = actor ?? throw new ArgumentNullException(nameof(actor));
        if (year is < 2 or > 9998) throw new ArgumentOutOfRangeException(nameof(year));
        if (forContactId == Guid.Empty) throw new ArgumentException("The requested contact identity is empty.", nameof(forContactId));
        if (categoryId == Guid.Empty) throw new ArgumentException("The requested category identity is empty.", nameof(categoryId));

        var access = await _store.ReadAccessAsync(actor, cancellationToken).ConfigureAwait(false);
        if (!CanRead(access, forContactId)) return null;
        var includeDetails = access == OfferingAccess.Finance;
        var from = ToUtcStartOfYear(year);
        var until = ToUtcStartOfYear(year + 1);
        var rows = await _store.ReadReconciledFeesAsync(actor, from, until, cancellationToken).ConfigureAwait(false);

        var details = includeDetails ? new List<OfferingReceiptRow>() : null;
        var identities = new HashSet<Guid>();
        var total = 0m;
        var count = 0;
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (row is null || row.FeeId == Guid.Empty || row.ChurchId != actor.ChurchId ||
                row.ContactId == Guid.Empty || row.CategoryId == Guid.Empty || row.FeeAmount <= 0m ||
                row.ReconciledAt < from || row.ReconciledAt >= until)
                throw new InvalidOperationException("An annual offering row is out of scope or has invalid identity or value.");
            if (!identities.Add(row.FeeId))
                throw new InvalidOperationException("The annual offering source contains a duplicate fee identity.");

            if ((forContactId is Guid contact && row.ContactId != contact) ||
                (categoryId is Guid category && row.CategoryId != category))
                continue;
            count++;
            total += row.FeeAmount;
            details?.Add(row);
        }

        access = await _store.ReadAccessAsync(actor, cancellationToken).ConfigureAwait(false);
        if (!CanRead(access, forContactId)) return null;
        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyList<OfferingReceiptRow> published = Array.Empty<OfferingReceiptRow>();
        if (access == OfferingAccess.Finance && details is not null)
            published = details.AsReadOnly();
        return new OfferingAnnualReceipt(year, count, total, published);
    }

    /// <summary>沿用跨產品日曆處理，使用臺北的歷史時區規則，不讀取伺服器時區。</summary>
    private static DateTimeOffset ToUtcStartOfYear(int year) =>
        new(Calendar.ToUtc(new LocalDateTimeOfChurch(new DateTime(year, 1, 1), Taipei)));

    /// <summary>一般統計可由已授權的統計角色讀取；會友特定金額受財務明細權限保護。</summary>
    private static bool CanRead(OfferingAccess access, Guid? forContactId) =>
        access == OfferingAccess.Finance || (access == OfferingAccess.Statistics && forContactId is null);
}
