/*
檔案整體說明
目的與定位：提供 G3-1 的有限記憶體寫入替身，供線 A 場地、差勤及線 B 服事在正式介接前整合合成資料。
主要功能與流程：以正式來源算出生效事件及純日期封鎖候選，在單一鎖內核對同一人、來源版本、選用列版本與
總容量才替換不可變快照。較新取消或撤除可保留墓碑，其他操作不能以舊版本復活。同名不同鍵維持可讀。
使用邊界與維護：本實作只接收離線測試 owner 建立的資料；讀取只發布當次範圍的擁有者列，
不實作正式 F8、公開受眾或 D365 交易。沒有 I/O、計時器、背景工作、連線或共用可變狀態。
兩種清冊共用有限上限，鎖內無外部續接；取消於取得鎖及開始提交前檢查，已知提交不視為取消。
擁有者 Dispose 先等持鎖操作完成，再清兩份清冊並阻止新操作。離線測試核對快照分離、關閉、重送及隔離。
*/
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Localization;

namespace SpeechMessageProducts.GoodShepherd.Core.Calendar;

/// <summary>只供合成測試的可處置儲存，每個 owner 有自己的資料上限及鎖。</summary>
public sealed class InMemoryCalendarStore : ICalendarEventWriter, IBlockedDateWriter, IDisposable
{
    private readonly object gate = new();
    private readonly int maximum;
    private readonly IChurchClock clock = new ChurchClock();
    private readonly Dictionary<Guid, CalendarEventSnapshot> events = new();
    private readonly Dictionary<Guid, BlockedDateSnapshot> blocks = new();
    private bool disposed;

    /// <summary>建立具硬上限的替身。容量包含已撤除的墓碑，避免透過取消及重建製造無限狀態。</summary>
    public InMemoryCalendarStore(int maximum)
    {
        if (maximum is < 1 or > 10_000) throw new ArgumentOutOfRangeException(nameof(maximum));
        this.maximum = maximum;
    }

    /// <summary>先完成時間及正式鍵驗證，再以一個區域鎖原子更新本次離線事件。</summary>
    public Task<CalendarWriteReceipt> ApplyAsync(CalendarEventChange change, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
#if NETFRAMEWORK
        if (change is null) throw new ArgumentNullException(nameof(change));
#else
        ArgumentNullException.ThrowIfNull(change);
#endif
        var candidate = change.ToCandidate(clock);
        lock (gate)
        {
            CheckOpen(cancellationToken);
            if (events.TryGetValue(candidate.Id, out var prior))
            {
                if (!prior.Scope.SameOwner(candidate.Scope))
                    return Result(CalendarWriteOutcome.Forbidden);
                if (prior.Source != candidate.Source || prior.EventKey != candidate.EventKey)
                    return Result(CalendarWriteOutcome.PayloadConflict);
                var match = candidate with { Scope = prior.Scope, RowVersion = prior.RowVersion };
                var status = Compare(prior.SourceVersion, prior.RowVersion, candidate.SourceVersion,
                    change.ExpectedRowVersion, prior == match);
                if (status.HasValue) return Result(status.Value, prior.Id, prior.RowVersion);
                candidate = candidate with { RowVersion = checked(prior.RowVersion + 1) };
            }
            else
            {
                if (change.ExpectedRowVersion.HasValue) return Result(CalendarWriteOutcome.VersionConflict);
                CheckCapacity();
                candidate = candidate with { RowVersion = 1 };
            }

            events[candidate.Id] = candidate;
            return Result(CalendarWriteOutcome.Applied, candidate.Id, candidate.RowVersion);
        }
    }

    /// <summary>對原正式日期鍵重驗內容及版本後一次更新，已撤除的正式資料不會自動移除。</summary>
    public Task<CalendarWriteReceipt> ApplyAsync(BlockedDateChange change, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
#if NETFRAMEWORK
        if (change is null) throw new ArgumentNullException(nameof(change));
#else
        ArgumentNullException.ThrowIfNull(change);
#endif
        var candidate = change.ToCandidate();
        lock (gate)
        {
            CheckOpen(cancellationToken);
            if (blocks.TryGetValue(candidate.Id, out var prior))
            {
                if (!prior.Scope.SameOwner(candidate.Scope))
                    return Result(CalendarWriteOutcome.Forbidden);
                if (prior.Source != candidate.Source)
                    return Result(CalendarWriteOutcome.PayloadConflict);
                var match = candidate with { Scope = prior.Scope, RowVersion = prior.RowVersion };
                var status = Compare(prior.SourceVersion, prior.RowVersion, candidate.SourceVersion,
                    change.ExpectedRowVersion, prior == match);
                if (status.HasValue) return Result(status.Value, prior.Id, prior.RowVersion);
                candidate = candidate with { RowVersion = checked(prior.RowVersion + 1) };
            }
            else
            {
                if (change.ExpectedRowVersion.HasValue) return Result(CalendarWriteOutcome.VersionConflict);
                CheckCapacity();
                candidate = candidate with { RowVersion = 1 };
            }

            blocks[candidate.Id] = candidate;
            return Result(CalendarWriteOutcome.Applied, candidate.Id, candidate.RowVersion);
        }
    }

    /// <summary>只供揭露本人離線資料，按開始時間及正式 ID 發布與儲存分離的完整快照，含已撤除的事件墓碑。</summary>
    public IReadOnlyList<CalendarEventSnapshot> ReadOwnEvents(CalendarScope scope, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        scope.Validate();
        lock (gate)
        {
            CheckOpen(cancellationToken);
            return Array.AsReadOnly(events.Values.Where(row => row.Scope.SameOwner(scope))
                .OrderBy(row => row.StartsAtUtc).ThenBy(row => row.Id).ToArray());
        }
    }

    /// <summary>只向同一離線範圍交付仍有效的封鎖日期；墓碑只在內部供版本阻擋。</summary>
    public IReadOnlyList<BlockedDateSnapshot> ReadOwnBlockedDates(CalendarScope scope, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        scope.Validate();
        lock (gate)
        {
            CheckOpen(cancellationToken);
            return Array.AsReadOnly(blocks.Values.Where(row => row.Active && row.Scope.SameOwner(scope))
                .OrderBy(row => row.StartsOn.ToDateTime()).ThenBy(row => row.Id).ToArray());
        }
    }

    /// <summary>等候正在提交的單一鎖區塊完成，再清除全部已保留純值。多次呼叫安全，不處置任何外借資源。</summary>
    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            events.Clear();
            blocks.Clear();
        }
    }

    /// <summary>版本排序先處理相同交易意圖的重播，再對新變更設定權威列版本條件。</summary>
    private static CalendarWriteOutcome? Compare(long priorSourceVersion, long priorRowVersion, long sourceVersion,
        long? expectedRowVersion, bool samePayload)
    {
        if (sourceVersion < priorSourceVersion) return CalendarWriteOutcome.StaleSource;
        if (sourceVersion == priorSourceVersion)
            return samePayload ? CalendarWriteOutcome.AlreadyApplied : CalendarWriteOutcome.PayloadConflict;
        if (expectedRowVersion.HasValue && expectedRowVersion != priorRowVersion)
            return CalendarWriteOutcome.VersionConflict;
        return null;
    }

    /// <summary>僅向相同已核對資料的成功／重播回正式識別，拒絕時不暴露任何主鍵或版本。</summary>
    private static Task<CalendarWriteReceipt> Result(CalendarWriteOutcome outcome, Guid? id = null, long? version = null) =>
        Task.FromResult(outcome is CalendarWriteOutcome.Applied or CalendarWriteOutcome.AlreadyApplied
            ? new CalendarWriteReceipt(outcome, id, version) : new CalendarWriteReceipt(outcome));

    /// <summary>必須持有共用清冊的鎖，取得鎖後重驗取消與關閉，防止 Dispose 之後再公布資料。</summary>
    private void CheckOpen(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
#if NETFRAMEWORK
        if (disposed) throw new ObjectDisposedException(nameof(InMemoryCalendarStore));
#else
        ObjectDisposedException.ThrowIf(disposed, this);
#endif
    }

    /// <summary>上限涵蓋兩種清冊與墓碑，達界限無法用局部載入或清舊資料換取新寫入。</summary>
    private void CheckCapacity()
    {
        if (events.Count + blocks.Count >= maximum)
            throw new InvalidOperationException("離線行事曆清冊已達容量上限。");
    }
}
