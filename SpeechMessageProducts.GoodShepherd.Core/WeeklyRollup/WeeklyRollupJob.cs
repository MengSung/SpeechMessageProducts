/*
檔案整體說明
目的與定位：好牧人 2.0 G2-2 截止後彙總，供 F4 工作進入。以同一組織、教會和週鍵
從正式回報、週名冊和出席來源建立一份不可變快照。
主要功能與流程：先讀上一版版本號，為已提交組保存舊路徑，未提交組輸出未知，
檢查重複與錯範圍識別後單次原子發布。出席只統計已回報組的正式出席列。
使用邊界與維護：每次候選由該工作堆疊擁有。主機共用閘門最多保留六十四個在途
範圍，只在進出時短鎖，無等待列；同範圍競爭直接交還工作結果。finally 先歸還
範圍標記，F4 排空既有 scope。背景錯誤交回 F4 共用診斷，讀者保留上一完整快照，
持久化層須用版本比較防止跨程序覆寫。本類不擁有 timer、租約、Session 或快取。
*/
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Pastoral;

namespace SpeechMessageProducts.GoodShepherd.Core.WeeklyRollup;

/// <summary>同教會正式週名冊的一組資料；供未提交時確認小組存在與可展示的路徑。</summary>
/// <param name="Group">已核對的正式小組及其區。</param>
/// <param name="Path">權威週名冊所認定的小組路徑。</param>
public sealed record WeeklyKnownGroup(WeeklyGroup Group, PastoralPathSnapshot Path);

/// <summary>正式回報的最小統計投影；故不讀原代禱、備註、Contact 或可變資料庫物件。</summary>
/// <param name="Id">權威回報的正式主鍵。</param>
/// <param name="Period">儲存該回報的組織、教會與正式週鍵。</param>
/// <param name="GroupId">此張回報的正式小組。</param>
/// <param name="AreaId">送出當時的歷史區域。</param>
/// <param name="Path">送出當時已保存的完整牧養路徑。</param>
/// <param name="Present">已提交回報的出席數。</param>
/// <param name="Newcomers">已提交回報的新朋友數。</param>
public sealed record WeeklySubmittedGroup(Guid Id, WeeklyPeriod Period, Guid GroupId, Guid AreaId,
    PastoralPathSnapshot Path, int Present, int Newcomers);

/// <summary>本週權威來源的操作局部結果；來源不得在消費期間修改清單或夾入其他範圍。</summary>
/// <param name="Period">來源已核對的組織、教會與週鍵，空名冊亦須回傳正確範圍。</param>
/// <param name="Groups">本週正式小組名冊，包含應回報而沒有回報的小組。</param>
/// <param name="Reports">本週已保存的正式回報，不因小組搬遷或停用消失。</param>
public sealed record WeeklyRollupSource(WeeklyPeriod Period, IReadOnlyList<WeeklyKnownGroup> Groups,
    IReadOnlyList<WeeklySubmittedGroup> Reports);

/// <summary>儀表板中以正式小組識別為鍵的一列，只包含歷史路徑與去個資計數。</summary>
/// <param name="GroupId">本報表集合唯一的小組正式節點識別。</param>
/// <param name="AreaId">該週的歷史區域，或未知組的權威名冊區域。</param>
/// <param name="Path">根至該小組的不可變路徑。</param>
/// <param name="Present">小組長回報的人數；空值代表未知，零為有效計數。</param>
/// <param name="Newcomers">回報中的新朋友人數；未回報時為空值。</param>
/// <param name="LinkedAttendance">截止彙總時，已回報小組的權威出席數；未回報時保持未知。</param>
public sealed record WeeklyRollupRow(Guid GroupId, Guid AreaId, PastoralPathSnapshot Path, int? Present,
    int? Newcomers, int? LinkedAttendance);

/// <summary>同一報表可見範圍的純計數，未知組不參與出席或新朋友加總。</summary>
/// <param name="Uploaded">已提交的正式小組數。</param>
/// <param name="Unknown">尚無回報的正式小組數。</param>
/// <param name="Present">已回報的實際出席總計。</param>
/// <param name="Newcomers">已回報的新朋友總計。</param>
/// <param name="LinkedAttendance">已回報組從權威簽到來源讀回的出席數。</param>
public sealed record WeeklyTotals(int Uploaded, int Unknown, int Present, int Newcomers, int LinkedAttendance);

/// <summary>期別分區的完整不可變快照，建構時驗證消費集合，不保存回報本文、身分或任何 I/O。</summary>
public sealed class WeeklySnapshot
{
    /// <summary>單一候選最多保存的正式報表列，超限不發布部分候選。</summary>
    public const int MaximumGroups = 1000;

    /// <summary>快照唯一的組織、教會與週鍵。</summary>
    public WeeklyPeriod Period { get; }
    /// <summary>此份快照發布版本，從一開始，由持久化層以 CAS 保護。</summary>
    public long Version { get; }
    /// <summary>已驗正式識別且和來源清單分離的唯讀列。</summary>
    public IReadOnlyList<WeeklyRollupRow> Rows { get; }
    /// <summary>從此確切可見列集合計算的結果，不得直接沿用全教會計數給區長。</summary>
    public WeeklyTotals Totals { get; }

    /// <summary>再次核對完整候選，適用原子寫入、讀回及由全教會縮小為已授權區的集合。</summary>
    /// <param name="period">資料列及路徑應一致的正式範圍。</param>
    /// <param name="version">權威資料源的正整數版本。</param>
    /// <param name="rows">本次確切消費集合，將複製並驗證後才提供讀取。</param>
    public WeeklySnapshot(WeeklyPeriod period, long version, IReadOnlyList<WeeklyRollupRow> rows)
    {
        period.Validate();
        if (version <= 0 || rows.Count > MaximumGroups)
            throw new InvalidOperationException("週報快照版本或小組筆數無效。");
        var copy = rows.ToArray();
        var ids = new HashSet<Guid>();
        int uploaded = 0, present = 0, newcomers = 0, linked = 0;
        foreach (var row in copy)
        {
            if (row is null || !ids.Add(row.GroupId) ||
                !new WeeklyGroup(period.Scope, row.GroupId, row.AreaId).OwnsPath(row.Path))
                throw new InvalidOperationException("週報快照含錯誤或重複的小組識別。");
            if (row.Present is not int count)
            {
                if (row.Newcomers is not null || row.LinkedAttendance is not null)
                    throw new InvalidOperationException("未回報的小組不可含出席數據。");
                continue;
            }

            if (count is < 0 or > 10000 || row.Newcomers is not int newCount || newCount < 0 || newCount > count ||
                row.LinkedAttendance is not int linkedCount || linkedCount is < 0 or > WeeklyAttendanceRules.MaximumRows)
                throw new InvalidOperationException("週報快照含無效計數。");
            uploaded++;
            present += count;
            newcomers += newCount;
            linked += linkedCount;
        }
        Period = period;
        Version = version;
        Rows = Array.AsReadOnly(copy);
        Totals = new WeeklyTotals(uploaded, copy.Length - uploaded, present, newcomers, linked);
    }
}

/// <summary>快照持久化及單次版本比較邊界；實作須設定保留期間且限制一個範圍只保存一份可見版。</summary>
public interface IWeeklySnapshotStore
{
    /// <summary>只讀發布的完整版本，查無指定範圍為空值；讀端不得讀取準備中或他教會資料。</summary>
    Task<WeeklySnapshot?> ReadAsync(WeeklyPeriod period, CancellationToken cancellationToken);

    /// <summary>依上一版本比較後原子發布整份候選，版本衝突回傳 false；逾時應重讀同範圍確認版本。</summary>
    Task<bool> TryPublishAsync(WeeklySnapshot candidate, long expectedVersion, CancellationToken cancellationToken);
}

/// <summary>Host 內短期在途範圍守門，只保留組織、教會和週鍵，永不保存候選快照或服務。</summary>
public sealed class WeeklyRollupGate
{
    private const int Capacity = 64;
    private readonly object sync = new();
    private readonly HashSet<WeeklyPeriod> active = new();

    /// <summary>在短鎖內讀取目前租用數，供排空驗證；不暴露實際教會識別。</summary>
    public int ActiveCount { get { lock (sync) return active.Count; } }

    /// <summary>同一期別只讓一個建置進場；不同範圍不阻塞，超過全 Host 上限時交 F4 重試。</summary>
    internal bool TryEnter(WeeklyPeriod period)
    {
        lock (sync)
        {
            if (active.Contains(period)) return false;
            if (active.Count >= Capacity) throw new InvalidOperationException("週報彙總已達同時作業上限。");
            return active.Add(period);
        }
    }

    /// <summary>僅由取得範圍的作業在 finally 呼叫；沒有等待者或計時器需要另外釋放。</summary>
    internal void Exit(WeeklyPeriod period)
    {
        lock (sync) active.Remove(period);
    }
}

/// <summary>由本次範圍實作截止後建構與發布，F4 負責工作取消、依賴排空與真實例外處理。</summary>
/// <param name="reports">權威回報及名冊資料端。</param>
/// <param name="attendance">小組出席轉接資料端，接受同週全教會查詢。</param>
/// <param name="snapshots">原子發佈及回讀資料端。</param>
/// <param name="gate">同一 Host 共享的有界在途範圍守門。</param>
/// <param name="clock">固定台北週界的伺服器時鐘，所有者為 DI。</param>
public sealed class WeeklyRollupJob(IWeeklyReportStore reports, IWeeklyAttendanceQuery attendance,
    IWeeklySnapshotStore snapshots, WeeklyRollupGate gate, IChurchClock clock)
{
    /// <summary>指定已結束的正式週鍵，非同步讀取及驗證後比較版本。失敗或取消不會提交半份結果。</summary>
    /// <param name="period">F4 與資料端已核對的正式教會和週。</param>
    /// <param name="cancellationToken">F4 停機或本工作取消的訊號。</param>
    /// <returns>本次是否發布；同範圍已有作業或版本被取代時回傳 false。</returns>
    public async Task<bool> RunAsync(WeeklyPeriod period, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        period.Validate();
        if (period.LocalSunday >= WeeklyPeriod.At(period.Scope, clock, clock.UtcNow).LocalSunday)
            throw new ArgumentException("週報只能彙總已截止的台北週鍵。");
        if (!gate.TryEnter(period)) return false;
        try
        {
            var previous = await snapshots.ReadAsync(period, cancellationToken).ConfigureAwait(false);
            if (previous is not null && previous.Period != period)
                throw new InvalidOperationException("上一版週報超出正式範圍。");
            var source = await reports.ReadSourceAsync(period, cancellationToken).ConfigureAwait(false);
            if (source.Period != period || source.Groups.Count > WeeklySnapshot.MaximumGroups ||
                source.Reports.Count > WeeklySnapshot.MaximumGroups)
                throw new InvalidOperationException("週報來源的範圍或小組筆數無效。");
            var records = await attendance.ReadWeekAsync(period, null, cancellationToken).ConfigureAwait(false);
            WeeklyAttendanceRules.Validate(records, period, null);
            var expectedVersion = previous?.Version ?? 0;
            var candidate = Build(period, checked(expectedVersion + 1), source, records, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return await snapshots.TryPublishAsync(candidate, expectedVersion, cancellationToken).ConfigureAwait(false);
        }
        finally { gate.Exit(period); }
    }

    /// <summary>建立局部索引並驗重，駁回未回報組的簽到計數，保存正式回報的舊牧養路徑。</summary>
    private static WeeklySnapshot Build(WeeklyPeriod period, long version, WeeklyRollupSource source,
        IReadOnlyList<WeeklyAttendance> records, CancellationToken cancellationToken)
    {
        var known = new Dictionary<Guid, WeeklyKnownGroup>();
        foreach (var item in source.Groups)
        {
            if (item is null || item.Group.Scope != period.Scope || !item.Group.OwnsPath(item.Path) ||
                known.ContainsKey(item.Group.GroupId))
                throw new InvalidOperationException("週報名冊含錯誤或重複的小組識別。");
            known.Add(item.Group.GroupId, item);
        }

        var counts = new Dictionary<Guid, int>();
        foreach (var record in records)
        {
            counts.TryGetValue(record.GroupId, out var previous);
            counts[record.GroupId] = previous + 1;
        }

        var rows = new List<WeeklyRollupRow>(Math.Max(known.Count, source.Reports.Count));
        var ids = new HashSet<Guid>();
        var groups = new HashSet<Guid>();
        foreach (var report in source.Reports)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (report is null || report.Period != period || report.Id == Guid.Empty ||
                !ids.Add(report.Id) || !groups.Add(report.GroupId))
                throw new InvalidOperationException("週報來源含重複回報識別或重複小組週鍵。");
            counts.TryGetValue(report.GroupId, out var count);
            rows.Add(new WeeklyRollupRow(report.GroupId, report.AreaId, report.Path,
                report.Present, report.Newcomers, count));
        }

        foreach (var group in known.Values)
            if (!groups.Contains(group.Group.GroupId))
                rows.Add(new WeeklyRollupRow(group.Group.GroupId, group.Group.AreaId, group.Path, null, null, null));

        // 穩定順序使用正式 GUID，不把同名當作重複，也不依賴來源頁次順序。
        rows.Sort((left, right) => left.GroupId.CompareTo(right.GroupId));
        return new WeeklySnapshot(period, version, rows);
    }
}
