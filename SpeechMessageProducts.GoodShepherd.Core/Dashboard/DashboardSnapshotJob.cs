/*
檔案整體說明
目的與定位：G4-4 由正式排程呼叫的營運快照聚合，只產「可用名額」與「剩餘訊息點數」。
主要功能與流程：固定產品、組織與平台帳戶後，讀兩份同世代的已產生來源。逐份比對正式識別、完整性、
資料時窗及非負點數，完成有界加總後交單一持久操作發布。HTTP 只讀已發布快照，不使用來源埠。
使用邊界與維護：埠不能把 D365、SQL 或其他查詢資源交出 scope。讀寫的期限、取消及歸還由原埠擁有。
核心不用 cache、timer、Task.Run 或跨請求集合。正式儲存須按組織、產品、平台及世代原子發布完整快照。
違反來源契約、取消、加總溢位或寫入未知均保留上次完整快照，交排程的原始例外或相同世代重播。
*/
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.Dashboard;

/// <summary>部署固定的營運平台隔離識別，不能由公開請求或排程 payload 選擇。</summary>
/// <param name="Product">固定產品代碼。</param>
/// <param name="OrganizationId">正式組織主鍵。</param>
/// <param name="PlatformAccountId">營運權限與全部來源的正式平台範圍。</param>
public sealed record DashboardScope(string Product, Guid OrganizationId, Guid PlatformAccountId)
{
    /// <summary>一般診斷不展開組織及平台帳戶。</summary>
    public override string ToString() => nameof(DashboardScope);
}

/// <summary>一筆已驗權威來源快照的純量，顯示值不是來源身份。</summary>
/// <param name="StableId">來源紀錄的正式唯一識別，每組必須獨立驗重。</param>
/// <param name="Scope">此筆實際所屬的正式平台範圍。</param>
/// <param name="Count">可用名額或剩餘訊息點數，依來源集合固定語意。</param>
public sealed record DashboardSourceRow(Guid StableId, DashboardScope Scope, long Count)
{
    /// <summary>一般診斷不展開資料識別或點數。</summary>
    public override string ToString() => nameof(DashboardSourceRow);
}

/// <summary>由排程專用來源產生的同世代已確認完整投影，兩份資料取樣點由來源證明一致。</summary>
/// <param name="Scope">兩份來源應屬的原平台範圍。</param>
/// <param name="Generation">同範圍的正數單調來源世代，重播相同資料使用相同值。</param>
/// <param name="CapturedAtUtc">兩來源已確認的共同 UTC 界線，用於拒絕過期或未來資料。</param>
/// <param name="IsComplete">兩份來源均讀完才為 true，完整空集合可表示零。</param>
/// <param name="Slots">依各正式名額來源擁有的可用名額計數。</param>
/// <param name="Quotas">依各正式教會額度來源擁有的可用剩餘點數。</param>
public sealed record DashboardSourceBatch(DashboardScope Scope, long Generation, DateTimeOffset CapturedAtUtc,
    bool IsComplete, IReadOnlyList<DashboardSourceRow> Slots, IReadOnlyList<DashboardSourceRow> Quotas);

/// <summary>完整發布的不可變快照。網站只投影最後兩個數字，其他欄位用於伺服器驗證。</summary>
/// <param name="Scope">發布權威的平台隔離鍵。</param>
/// <param name="Generation">源資料已確認的正數單調世代。</param>
/// <param name="CapturedAtUtc">來源而非發布時間，用於拒絕過時資料。</param>
/// <param name="AvailableSlots">資料來源確認仍可配發的名額合計。</param>
/// <param name="RemainingMessageQuota">教會月額度可用點數合計，含資料來源確認的預扣影響。</param>
public sealed record DashboardSnapshot(DashboardScope Scope, long Generation, DateTimeOffset CapturedAtUtc,
    long AvailableSlots, long RemainingMessageQuota);

/// <summary>排程專用來源，以已確認的名額與額度快照取得完整同世代投影。</summary>
public interface IDashboardSnapshotSource
{
    /// <summary>固定窗口有界讀取並回純值，SDK 或連線在完成前由該來源釋放。缺漏、混世代或未知不可假冒零。</summary>
    Task<DashboardSourceBatch> ReadAsync(DashboardScope scope, CancellationToken ct);
}

/// <summary>只有兩數的非 D365 快照埠，由部署資料 owner 實作。</summary>
public interface IDashboardSnapshotStore
{
    /// <summary>讀一筆已發布的固定平台快照。HTTP 不查 D365、原始名額或額度集合。不存在才回 null。</summary>
    Task<DashboardSnapshot?> ReadLatestAsync(DashboardScope scope, CancellationToken ct);

    /// <summary>
    /// 按平台固定鍵原子發布，較舊世代不能覆蓋新資料。同世代同值可重播，衝突拒絕並保留原版本。
    /// 不接受資料層局部成功。以正式持久化機制保護跨程序競爭，任何操作的 SDK／連線於返回前歸還。
    /// </summary>
    Task PublishAsync(DashboardSnapshot snapshot, CancellationToken ct);
}

/// <summary>只在排程跨來源彙整兩個數字，從未直接服務 HTTP 或保存權限決策。</summary>
public sealed class DashboardSnapshotJob(IDashboardSnapshotSource source, IDashboardSnapshotStore store)
{
    /// <summary>每日來源允許至多 26 小時，涵蓋一個日週期及兩小時恢復時段。</summary>
    private static readonly TimeSpan MaximumAge = TimeSpan.FromHours(26);

    /// <summary>固定部署先驗來源世代及時窗，再從同範圍正式身份集合全量計算並發布。</summary>
    public async Task RunAsync(DashboardScope scope, DateTimeOffset now, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (scope is null || scope.OrganizationId == Guid.Empty || scope.PlatformAccountId == Guid.Empty ||
            string.IsNullOrWhiteSpace(scope.Product) || scope.Product.Length > 64)
            throw new ArgumentException("營運快照的部署範圍無效。", nameof(scope));

        var batch = await source.ReadAsync(scope, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (batch is not { IsComplete: true, Generation: > 0 } || batch.Scope != scope || !IsCurrent(batch.CapturedAtUtc, now))
            throw InvalidSources();

        var snapshot = new DashboardSnapshot(scope, batch.Generation, batch.CapturedAtUtc,
            Total(batch.Slots, scope, maximumRows: 1000, ct), Total(batch.Quotas, scope, maximumRows: 20000, ct));
        ct.ThrowIfCancellationRequested();
        await store.PublishAsync(snapshot, ct).ConfigureAwait(false);
    }

    /// <summary>查閱與發布共同阻擋未來或過期快照。now 由部署時鐘取得，capture 專用 UTC。</summary>
    public static bool IsCurrent(DateTimeOffset capturedAtUtc, DateTimeOffset now) =>
        capturedAtUtc.Offset == TimeSpan.Zero && capturedAtUtc <= now && now - capturedAtUtc <= MaximumAge;

    /// <summary>一次遍歷來源完成穩定身份及 scope 驗證。即使數字相同，各正式記錄仍必須完整計入。</summary>
    private static long Total(IReadOnlyList<DashboardSourceRow> rows, DashboardScope scope, int maximumRows, CancellationToken ct)
    {
        if (rows is null || rows.Count > maximumRows) throw InvalidSources();
        var keys = new HashSet<Guid>();
        long total = 0;
        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            if (row is null || row.Scope != scope || row.StableId == Guid.Empty || row.Count < 0 ||
                keys.Count == maximumRows || !keys.Add(row.StableId)) throw InvalidSources();
            total = checked(total + row.Count);
        }
        if (keys.Count != rows.Count) throw InvalidSources();
        return total;
    }

    /// <summary>不以資料來源值、個資或 scope 組成診斷。</summary>
    private static InvalidOperationException InvalidSources() => new("營運快照來源不完整或不相符。");
}
