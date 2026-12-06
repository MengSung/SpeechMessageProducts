/*
檔案整體說明
目的與定位：G4-3 領域服務重驗預扣回條，依已確認的 F5 事實產生原帳本結算，從同一帳本回教會可用餘額。
主要功能與流程：以固定範圍、原 retry key 及內容指紋委派持久埠，再比對正式主鍵與月份。
明確完成才結算與退還。餘額只在原教會、台北月、版本與共同截止點吻合後，以淨結算及保留點數核算。
使用邊界與維護：此同步檢查與非同步委派只持有單次純值，不建立租約、快取或背景程序。
呼叫端負責短期限及完整 await，實作埠負責資料庫原子預扣、結算、退還及門檻待送。
*/
using System;
using System.Threading;
using System.Threading.Tasks;
using LineMessagingProcessor.Core.Gateway;
using SpeechMessage.Localization;

namespace SpeechMessageProducts.GoodShepherd.Core.Quota;

/// <summary>額度服務借用固定產品埠，不保存額度帳本或每租戶程序狀態。</summary>
public sealed class QuotaLedgerService(IQuotaLedger store) : IQuotaChurchBalanceReader
{
    private static readonly ChurchClock TaipeiClock = new();

    /// <summary>
    /// 同一帳本回到原教會、台北月及共同 UTC 截止點才交餘額。已結算淨用量及尚未結算預扣各計一次，
    /// 資料不存在時保留未就緒，取消在資料端確實完成後重新核對。此方法沒有另一個查詢來源或帳本寫入。
    /// </summary>
    public async Task<QuotaChurchBalance?> ReadChurchBalanceAsync(QuotaChurchBalanceQuery query, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (query is null || query.OrganizationId == Guid.Empty || query.ChurchId == Guid.Empty ||
            query.DataBindingId == Guid.Empty || string.IsNullOrWhiteSpace(query.Product) || query.Product.Length > 64 ||
            !IsMonth(query.Month) || query.CutoffUtc == default || query.CutoffUtc.Offset != TimeSpan.Zero)
            throw new ArgumentException("教會額度餘額的正式範圍或擷取點不完整。", nameof(query));

        var localCutoff = TaipeiClock.ToChurchTime(query.CutoffUtc.UtcDateTime, "Asia/Taipei");
        if (query.Month != localCutoff.Year * 100 + localCutoff.Month)
            throw new ArgumentException("教會額度月份與同源擷取點不符。", nameof(query));

        var reading = await store.ReadChurchBalanceFactsAsync(query, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (reading is null) return null;
        if (reading.Query != query || reading.Query.CutoffUtc.Offset != TimeSpan.Zero ||
            reading.QuotaMonthId == Guid.Empty || reading.EffectiveAllowance < 0 ||
            reading.SettledUnits < 0 || reading.ReservedUnits < 0)
            throw new InvalidOperationException("教會額度餘額無法確認原讀取範圍。");

        // 分段扣減避免加總兩筆 long 計數溢位。有效核定額度下降時，可用餘額下限為零。
        var afterSettlement = Math.Max(0, reading.EffectiveAllowance - reading.SettledUnits);
        return new QuotaChurchBalance(query, reading.QuotaMonthId, Math.Max(0, afterSettlement - reading.ReservedUnits));
    }


    /// <summary>預扣整案後比對原候選及固定回覆形狀，拒絕未確認或不一致回條。</summary>
    public async Task<QuotaReservation> ReserveAsync(QuotaDebit debit, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (debit is null || debit.OrganizationId == Guid.Empty || debit.ChurchId == Guid.Empty ||
            debit.RetryKey == Guid.Empty || debit.Units is < 1 or > 5000 ||
            debit.Category is not (MessageCategory.Operational or MessageCategory.Marketing) ||
            string.IsNullOrWhiteSpace(debit.Product) || debit.Product.Length > 64 ||
            !IsChannel(debit.ChannelKey) || !IsHash(debit.EventKey) || !IsHash(debit.OperationHash))
            throw new ArgumentException("額度預扣候選格式錯誤。", nameof(debit));

        var receipt = await store.ReserveAsync(debit, ct).ConfigureAwait(false);
        if (receipt is null || receipt.Debit != debit ||
            receipt.Status is < QuotaReservationStatus.Reserved or > QuotaReservationStatus.Conflict ||
            receipt.Status == QuotaReservationStatus.ApprovalRequired && debit.Category != MessageCategory.Marketing ||
            (receipt.Status == QuotaReservationStatus.Reserved
                ? receipt.EntryId == Guid.Empty || !IsMonth(receipt.Month)
                : receipt.EntryId != Guid.Empty || receipt.Month != 0))
            throw new InvalidOperationException("額度預扣回條無法確認原案。");
        return receipt;
    }

    /// <summary>教會額度用盡時，排程通知暫停；廣發依已核定設定判斷是否進營運核准。</summary>
    public static QuotaReservationStatus Exhausted(MessageCategory category, bool allowMarketingApproval) => category switch
    {
        MessageCategory.Operational => QuotaReservationStatus.Blocked,
        MessageCategory.Marketing => allowMarketingApproval
            ? QuotaReservationStatus.ApprovalRequired : QuotaReservationStatus.Blocked,
        _ => throw new ArgumentOutOfRangeException(nameof(category))
    };

    /// <summary>依 F5 已確認接受數結算，再於同一持久操作退還其餘預扣，不建立額外事件鍵。</summary>
    public Task SettleAsync(QuotaReservation reservation, int accepted, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (reservation is not { Status: QuotaReservationStatus.Reserved } || reservation.EntryId == Guid.Empty ||
            !IsMonth(reservation.Month) || accepted < 0 || accepted > reservation.Debit.Units)
            throw new ArgumentException("額度結算與原預扣不符。", nameof(reservation));
        return store.SettleAsync(new QuotaSettlement(reservation, accepted, reservation.Debit.Units - accepted), ct);
    }

    /// <summary>跨核心及對帳入口共用固定數字 Channel 格式，僅接正式數字識別。</summary>
    internal static bool IsChannel(string? value)
    {
        if (value is not { Length: >= 1 and <= 20 }) return false;
        foreach (var character in value)
            if (character is < '0' or > '9') return false;
        return true;
    }

    /// <summary>確認為 F5 的固定小寫 SHA-256 文字，不接受任意明文進入帳本。</summary>
    private static bool IsHash(string? value)
    {
        if (value is not { Length: 64 }) return false;
        foreach (var character in value)
            if (character is not (>= '0' and <= '9') and not (>= 'a' and <= 'f')) return false;
        return true;
    }

    /// <summary>核對 YYYYMM 不溢位且月份在 1 到 12，確切週期仍依原持久回條。</summary>
    private static bool IsMonth(int value) => value is >= 101 and <= 999912 && value % 100 is >= 1 and <= 12;
}
