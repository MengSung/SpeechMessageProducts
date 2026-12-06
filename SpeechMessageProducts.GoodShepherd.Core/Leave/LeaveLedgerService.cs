/*
 * 檔案整體說明
 *
 * 目的與定位：定義 G3-4 的逐筆額度分錄、同案扣除／退還索引及可驗證的結餘加總。
 * 主要功能與流程：給予與退還採正值，使用與結算採負值；整數分鐘不經過浮點換算，消費端顯示時才換算時數。
 * 使用邊界與維護：每筆分錄都含教會、同工、假別及正式分錄 ID。加總驗重複與範圍，權威大量查詢應以完整鍵限界。
 * 失敗與驗證：階段服務先核對原始逐日扣款再回補，找不到完整扣款即停止。純規則不持有交易、快取、連線或資源。
 */
using System;
using System.Collections.Generic;
using SpeechMessageProducts.GoodShepherd.Core.Rules;

namespace SpeechMessageProducts.GoodShepherd.Core.Leave;

/// <summary>逐筆入帳語意，結餘按所保存的帶正負號分鐘加總。</summary>
public enum LeaveLedgerKind
{
    /// <summary>授予額度，記正值。</summary>
    Grant = 1,

    /// <summary>已核准請假實際使用，記負值。</summary>
    Use,

    /// <summary>先前已扣除時數回補，記正值。</summary>
    Return,

    /// <summary>既有額度的結算扣除，例如剩餘特休結算，記負值。</summary>
    Settlement
}

/// <summary>有穩定身分且可獨立稽核的一筆額度分錄，內容相同而 ID 不同的合法分錄仍分開計算。</summary>
/// <param name="Id">資料庫保存的正式分錄 ID。</param>
/// <param name="TenantId">權威所屬教會 ID。</param>
/// <param name="ContactId">該教會的額度擁有者 Contact ID。</param>
/// <param name="LeaveTypeCode">該教會核定假別代碼。</param>
/// <param name="Kind">額度異動的固定分類。</param>
/// <param name="MinutesDelta">異動整數分鐘，符號必須與分類一致。</param>
/// <param name="RequestId">請假造成的分錄保存正式案單關聯。</param>
/// <param name="LocalDate">請假明細所在教會日期；非日別分錄可以空值。</param>
public readonly record struct LeaveLedgerEntry(Guid Id, Guid TenantId, Guid ContactId, string LeaveTypeCode,
    LeaveLedgerKind Kind, int MinutesDelta, Guid? RequestId = null, DateTime? LocalDate = null);

/// <summary>同一教會員工假別逐筆結餘的純規則，保持明細身分與權威交易隔離。</summary>
public static class LeaveLedgerService
{
    private const int MaximumEntries = 32768;

    /// <summary>以同教會、同人、同假別的有效逐筆分錄加總分鐘；非法或重複 ID 拒絕整份結餘。</summary>
    public static long CalculateBalanceMinutes(LeaveActorScope account, string leaveTypeCode, IEnumerable<LeaveLedgerEntry> entries)
    {
        account.Validate();
        if (!LeaveRequestService.IsIdentifier(leaveTypeCode, 64))
            throw new ArgumentException("Invalid leave type code.", nameof(leaveTypeCode));
#if NET10_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(entries);
#else
        if (entries is null) throw new ArgumentNullException(nameof(entries));
#endif

        long total = 0;
        var identities = new HashSet<Guid>();
        foreach (var entry in entries)
        {
            if (identities.Count == MaximumEntries || entry.Id == Guid.Empty || !identities.Add(entry.Id) ||
                entry.TenantId != account.TenantId || entry.ContactId != account.ContactId ||
                !string.Equals(entry.LeaveTypeCode, leaveTypeCode, StringComparison.Ordinal) ||
                !HasValidDelta(entry.Kind, entry.MinutesDelta))
                throw new InvalidOperationException("Invalid leave ledger data.");
            total += entry.MinutesDelta;
        }
        return total;
    }

    /// <summary>從案單及指定正分鐘明細建立唯一分錄。回補獨立使用不同識別，原扣款保留供稽核。</summary>
    internal static LeaveLedgerEntry ForRequestDay(LeaveRequestSnapshot request, LeaveRequestDay day, LeaveLedgerKind kind)
    {
        if (day.Minutes <= 0 || kind is not (LeaveLedgerKind.Use or LeaveLedgerKind.Return))
            throw new InvalidOperationException("An invalid leave adjustment was requested.");
        var id = DeterministicGuid.Create("goodshepherd.leave.ledger", request.TenantId, request.Id, day.Id, (int)kind);
        return new LeaveLedgerEntry(id, request.TenantId, request.ApplicantContactId, request.LeaveTypeCode,
            kind, kind == LeaveLedgerKind.Use ? -day.Minutes : day.Minutes, request.Id, day.LocalDate);
    }

    /// <summary>對零分鐘、未知分類及反向分錄失敗，避免隱藏錯誤的逐筆來源。</summary>
    private static bool HasValidDelta(LeaveLedgerKind kind, int minutes) => kind switch
    {
        LeaveLedgerKind.Grant or LeaveLedgerKind.Return => minutes > 0,
        LeaveLedgerKind.Use or LeaveLedgerKind.Settlement => minutes < 0,
        _ => false
    };
}
