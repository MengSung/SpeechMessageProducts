/*
檔案整體說明
目的與定位：F9 c122 唯一實機驗收回合的寫前清冊，保存確認與未知提交的區分，不是產品資料或權限來源。
主要功能與流程：固定八個依序寫入並同步flush的階段，使用run ID、正式ID與固定測試條件；只有上一步 durable 回應確定後才可前進。
使用邊界與維護：清冊不接收業務本文、租戶名稱、LINE userId或憑證，不自動刪除。外層先持測試環境鎖、重驗伺服器範圍及資料所有權；不確定回應必須留檔以供核銷，不盲目重做或移除。
資源與失敗：只有單輪owner持有一個CreateNew FileStream，寫入或flush故障永久關閉後續階段；finally確定釋放自身handle，始終保留已建立的安全證據。離線測試核對順序、故障及不覆寫，並未做實機。
*/
using System;
using System.IO;
using System.Text.Json;
using SpeechMessage.Dynamics.Deployment.Schema;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>由清冊擁有的單一同步sink；返回前須真實flush，不得保留參數Span。</summary>
internal interface IF9ApprovalLiveJournalSink : IDisposable
{
    /// <summary>確定寫入一筆有界CRLF記錄，失敗必須保留原例外。</summary>
    void Append(ReadOnlySpan<byte> line);
}

/// <summary>固定 c122 的寫前及結果清冊；不執行遠端授權或資料刪除。</summary>
internal sealed class F9ApprovalLiveJournal : IDisposable
{
    private readonly Guid runId;
    private readonly object gate = new();
    private IF9ApprovalLiveJournalSink? sink;
    private int stage;
    private Guid tenant;
    private Guid first;
    private Guid second;
    private Guid record;
    private bool faulted;

    /// <summary>第一張審核卡的固定事件主鍵，先落盤再提供給服務。</summary>
    internal Guid FirstSubjectId { get; } = Guid.NewGuid();
    /// <summary>第二張卡的事件主鍵，在同一開頭記錄落盤，不能用於其他租戶或回合。</summary>
    internal Guid SecondSubjectId { get; } = Guid.NewGuid();
    /// <summary>本輪唯一F5事件，不包含任何租戶顯示文字或收件人。</summary>
    internal string CorrelationId => "f9-live-" + runId.ToString("N");

    /// <summary>只接管已確認非空的回合 ID 及sink；首次寫入成功前不發布給實機流程。</summary>
    private F9ApprovalLiveJournal(Guid runId, IF9ApprovalLiveJournalSink sink)
    {
        this.runId = runId == Guid.Empty ? throw Rejected() : runId;
        this.sink = sink ?? throw new ArgumentNullException(nameof(sink));
    }

    /// <summary>正式以非空run ID在固定ProgramData外部證據目錄建立。</summary>
    internal static F9ApprovalLiveJournal Create(Guid runId) => CreateAt(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage", "artifacts", "f9-live"), runId);

    /// <summary>本機檔案接縫，必須拒絕不可信路徑與覆寫。</summary>
    internal static F9ApprovalLiveJournal CreateAt(string directory, Guid runId)
    {
        if (runId == Guid.Empty || !Path.IsPathFullyQualified(directory)) throw Rejected();
        var root = Path.GetFullPath(directory);
        var repo = Path.GetFullPath(DeploymentCli.FindRepositoryRoot());
        if (root.Equals(repo, StringComparison.OrdinalIgnoreCase) ||
            root.StartsWith(repo + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw Rejected();
        SchemaDeploymentCli.EnsureNoLinks(root);
        Directory.CreateDirectory(root);
        SchemaDeploymentCli.EnsureNoLinks(root);
        string path = Path.Combine(root, runId.ToString("N") + ".jsonl");
        SchemaDeploymentCli.EnsureNoLinks(path);
        return Open(runId, new FileSink(path));
    }

    /// <summary>接管單輪sink，只在第一筆成功後移交清冊owner。</summary>
    internal static F9ApprovalLiveJournal Open(Guid runId, IF9ApprovalLiveJournalSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        try
        {
            var journal = new F9ApprovalLiveJournal(runId, sink);
            journal.Advance(0, "create-started");
            return journal;
        }
        catch (Exception primary)
        {
            try { sink.Dispose(); }
            catch (Exception cleanup) { throw new AggregateException(primary, cleanup); }
            throw;
        }
    }

    /// <summary>只在F12正式確認後綁定唯一租戶。</summary>
    internal void BindTenant(Guid id) => Advance(1, "tenant-confirmed", RequireId(id));
    /// <summary>第一個審核正式主鍵，不能用 operation key 取代。</summary>
    internal void ConfirmFirst(Guid id) => Advance(2, "first-approval-confirmed", RequireId(id));
    /// <summary>第二個審核必須與第一個不同且正式確認。</summary>
    internal void ConfirmSecond(Guid id) => Advance(3, "second-approval-confirmed", RequireId(id));
    /// <summary>在任何LINE外送前先持久化意圖，避免未知時重送。</summary>
    internal void MarkSendStarted() => Advance(4, "send-started");
    /// <summary>只有獨立HTTP及Gateway均確認後才記錄正式發送ID。</summary>
    internal void ConfirmDelivery(Guid id) => Advance(5, "send-confirmed", RequireId(id));
    /// <summary>未確定提交時不允許開始清理。</summary>
    internal void MarkCleanupStarted() => Advance(6, "cleanup-started");
    /// <summary>SDK讀回與F12清理均確認後才記錄。</summary>
    internal void MarkCleanupComplete() => Advance(7, "cleanup-complete");

    /// <summary>一次寫一筆本輪資料，在真flush返回才提高階段；錯順序或ID不改原清冊，I/O故障永不重試此sink。</summary>
    private void Advance(int expected, string name, Guid id = default)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(sink is null, this);
            if (faulted) throw new InvalidOperationException("F9 live journal requires reconciliation.");
            if (stage != expected || id != Guid.Empty && (id == tenant || id == first || id == second || id == record)) throw Rejected();
            try
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    stage = name, runId, organization = "goodshepherd20", product = "GoodShepherd2", tenantCode = "c122",
                    firstSubjectId = FirstSubjectId, secondSubjectId = SecondSubjectId, correlationId = CorrelationId,
                    tenantId = expected == 1 ? id : tenant, firstApprovalId = expected == 2 ? id : first,
                    secondApprovalId = expected == 3 ? id : second, sendRecordId = expected == 5 ? id : record,
                    utc = DateTimeOffset.UtcNow
                });
                if (bytes.Length > 1022) throw Rejected();
                var line = new byte[bytes.Length + 2];
                bytes.CopyTo(line, 0);
                line[^2] = (byte)'\r';
                line[^1] = (byte)'\n';
                sink.Append(line);
            }
            catch { faulted = true; throw; }
            if (expected == 1) tenant = id;
            else if (expected == 2) first = id;
            else if (expected == 3) second = id;
            else if (expected == 5) record = id;
            stage++;
        }
    }

    /// <summary>ID不可為空；資料庫真實所有權由實機協調者另行驗證。</summary>
    private static Guid RequireId(Guid id) => id == Guid.Empty ? throw Rejected() : id;
    /// <summary>使用固定診斷文字，不回顯輸入、ID或路徑。</summary>
    private static InvalidDataException Rejected() => new("F9 live journal scope or stage is invalid.");

    /// <summary>只排空、關閉自己的sink而不刪除證據。</summary>
    public void Dispose()
    {
        lock (gate)
        {
            var owner = sink;
            sink = null;
            owner?.Dispose();
        }
    }

    /// <summary>唯一寫入handle，只有本次建立的人可寫，不接受覆寫或外部替換。</summary>
    private sealed class FileSink(string path) : IF9ApprovalLiveJournalSink
    {
        private readonly FileStream stream = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough);
        /// <summary>單筆同步write與flush，不持有呼叫端緩衝區。</summary>
        public void Append(ReadOnlySpan<byte> line) { stream.Write(line); stream.Flush(flushToDisk: true); }
        /// <summary>只關閉這個file owner，既有清冊保留至明確核銷。</summary>
        public void Dispose() => stream.Dispose();
    }
}
