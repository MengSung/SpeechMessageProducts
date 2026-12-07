/*
檔案整體說明
目的與定位：第 11 階段最小 DateOnly 取樣的離線執行邊界。每次在同一組織獨占租約中，只送一筆
原核定建立，再保全 SDK 正式回應、兩來源快照和可重播的完成收據。
主要流程：先在機器共享鎖之下保全原計畫、雙來源基準及 InFlight。5bbd7278 的本次專用續作另
比對八份釘選原件、同鎖鮮讀及當次雙來源 UI，續作收據只寫新的子目錄；同一純值 SHA 格式也供唯讀比對使用。SDK 返回後先落正式 ID，
再保全並驗完整雙來源，最後寫完成點。第二步必須重驗原件和鎖內最新讀回，只用同輪正式表 ID。
使用邊界與維護：專用共享目錄跨工作樹阻擋舊樣本及其他操作 ID 重送；已發送的不確定狀態
不自動修復或刪除。SDK 與讀回由受信任的外層供應，實機仍須核定環境鎖、完整 SDK 投影及 UI
狀態、單一組織服務與外部管理寫入隔離。取樣 CLI 同次持有租約完成兩步，仍受一般 phase 11 套用守門。
單一操作 owner 依 transport 後組織鎖的順序確定釋放，無背景工作、資料列、憑證、納入方案或發布。
維護與驗證：合成 SDK 加真實機器鎖、不可覆寫證據檔。以讀回失敗、失聯及竄改證明無重送。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Flow = SpeechMessage.Dynamics.Deployment.Schema.G3SamplingContinuation;
using Scalar = SpeechMessage.Dynamics.Deployment.UiMetadataPublicationGuard.Scalar;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>負責取樣步驟的證據持久化。只允許固定 CreateEntity／CreateAttribute，沒有發布或一般套用能力。</summary>
internal static class G3SamplingExecution
{
    private const string Organization = "goodshepherd20";
    private const string ScopeDirectory = "g3-dateonly-sampling-goodshepherd20";
    private const string Solution = "SpeechMessageCore";

    /// <summary>單一命令借用的 SDK 邊界。外層須先驗組織、服務身分及環境鎖，讀回不得包含不完整投影。</summary>
    internal sealed class Transport(Func<CancellationToken, Flow.Readback> read,
        Func<OrganizationRequest, Guid?, CancellationToken, OrganizationResponse> send, Action release,
        Action<CancellationToken>? validateUi = null, Func<CancellationToken, UiViewScope>? captureUi = null) : IDisposable
    {
        private Action? releaseTransport = release;

        /// <summary>捕捉固定作用範圍的正式雙來源。由 owner 於同一租約中呼叫。</summary>
        internal Flow.Readback Read(CancellationToken ct) => read(ct);

        /// <summary>傳遞兩種之一的 SDK 建立請求。欄位額外帶鎖內已核對的正式父表 ID。</summary>
        internal OrganizationResponse Send(OrganizationRequest request, Guid? parentEntityId, CancellationToken ct) =>
            send(request, parentEntityId, ct);

        /// <summary>獨立核對既有 UI。寫後等原始雙來源關閉才驗，避免 UI 漂移遮蔽同輪證據。</summary>
        internal void ValidateUi(CancellationToken ct) => validateUi?.Invoke(ct);

        /// <summary>續作需保存各自完整 UI 來源，只有實際雙來源讀回可供持久化。</summary>
        internal UiViewScope CaptureUi(CancellationToken ct) => captureUi?.Invoke(ct) ?? throw Invalid();

        /// <summary>確定釋放 SDK 資源，重複釋放不重入外層 owner。</summary>
        public void Dispose() => Interlocked.Exchange(ref releaseTransport, null)?.Invoke();
    }

    /// <summary>完成同一輪一筆操作的唯讀結果。下一次 caller 可從保全原件恢復純值，仍需通過本機驗證。</summary>
    internal sealed record Completion(Flow.Journal Journal, string JournalSha256, Flow.Readback Before, Flow.Readback AfterTable,
        Flow.Readback? AfterColumn);

    /// <summary>原計畫、首輪基準、InFlight 和正式回應皆在固定機器共享根，只允許一個未重發的樣本。</summary>
    internal static Completion ExecuteNext(string repositoryRoot, string organizationRoot, string sharedLockDirectory,
        TimeSpan lockTimeout, Guid operationId, SchemaPlan plan, Func<Transport> open, Completion? previous, CancellationToken ct) =>
        Execute(repositoryRoot, organizationRoot, sharedLockDirectory, lockTimeout, operationId, plan, open, previous, false, ct);

    /// <summary>取樣 CLI 專用。兩步保留同一 SDK 租約與組織鎖，階段之間仍須重驗磁碟原件和當前來源。</summary>
    internal static Completion ExecuteSample(string repositoryRoot, string organizationRoot, string sharedLockDirectory,
        TimeSpan lockTimeout, Guid operationId, SchemaPlan plan, Func<Transport> open, CancellationToken ct) =>
        Execute(repositoryRoot, organizationRoot, sharedLockDirectory, lockTimeout, operationId, plan, open, null, true, ct);

    /// <summary>
    /// 只續作指定事件的原始日期欄。在同一機器鎖及租約內，重驗原件、先保存鮮讀和這次 UI，
    /// 再送同 ID 的原操作。新子目錄存在即停止，包含首寫前故障也需明確回收，避免誤發。
    /// </summary>
    internal static string ExecuteRecovery(string repositoryRoot, string organizationRoot, string sharedLockDirectory,
        TimeSpan lockTimeout, Func<G3SamplingRecovery.Approved, Transport> open, CancellationToken ct)
    {
        using var writeLease = Acquire(organizationRoot, sharedLockDirectory, lockTimeout, ct);
        var original = Path.Combine(sharedLockDirectory, G3SamplingRecovery.SourceDirectory);
        var approval = G3SamplingRecovery.ReadApproval(repositoryRoot, original, ct);
        var directory = Path.Combine(original, G3SamplingRecovery.ReceiptDirectory);
        using var transport = open(approval);
        var current = transport.Read(ct);
        G3SamplingRecovery.RequireCurrent(current, ct);
        var beforeUi = transport.CaptureUi(ct);
        PersistReadback(directory, "before-column", current, ct);
        Persist(directory, "before-column-ui.json", beforeUi, ct);
        var parentId = approval.Journal.Table!.EntityId;
        var ids = SendColumn(directory, approval.Journal, approval.Selection, parentId, transport, ct);
        ct.ThrowIfCancellationRequested();
        var column = transport.Read(ct);
        PersistReadback(directory, "column", column, ct);
        var afterUi = transport.CaptureUi(ct);
        Persist(directory, "column-ui.json", afterUi, ct);
        UiViewDeployment.CheckUnchangedPublicationScope(beforeUi, afterUi, ct);
        var verified = G3SamplingRecovery.VerifyColumn(repositoryRoot, approval, column, ids.ColumnId, ct);
        var checkpoint = Anchor(verified);
        Persist(directory, "column-checkpoint.json", checkpoint, ct);
        return checkpoint.JournalSha256;
    }

    /// <summary>在開啟 SDK 前取得舊有機器與工作樹組織寫鎖，租約全程由同一次命令持有。</summary>
    private static Completion Execute(string repositoryRoot, string organizationRoot, string sharedLockDirectory,
        TimeSpan lockTimeout, Guid operationId, SchemaPlan plan, Func<Transport> open, Completion? previous, bool entireSample, CancellationToken ct)
    {
        if (plan.Organization != Organization || operationId == Guid.Empty) throw Invalid();
        using var writeLease = Acquire(organizationRoot, sharedLockDirectory, lockTimeout, ct);
        var directory = Path.Combine(sharedLockDirectory, ScopeDirectory);
        SchemaDeploymentCli.EnsureNoLinks(directory);
        if (previous == null)
        {
            if (Directory.Exists(directory) || File.Exists(directory))
                throw Invalid();
            using var transport = open();
            var before = transport.Read(ct);
            var baseline = Flow.Prepare(repositoryRoot, operationId, plan, before, ct);
            var selection = G3DateOnlySampling.Select(repositoryRoot, plan, before.Working.Metadata);
            var completedTable = CreateTable(repositoryRoot, directory, plan, before, selection, baseline, transport, ct);
            if (!entireSample) return completedTable;
            VerifyPrevious(directory, plan, operationId, completedTable, ct);
            return Continue(repositoryRoot, directory, plan, completedTable, transport, ct);
        }

        VerifyPrevious(directory, plan, operationId, previous, ct);
        using var continued = open();
        return Continue(repositoryRoot, directory, plan, previous, continued, ct);
    }

    /// <summary>共同先驗組織根與連結，再取得同一組織的本工作樹及機器寫入鎖。</summary>
    internal static OrganizationWriteLock Acquire(string organizationRoot, string sharedLockDirectory, TimeSpan timeout, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var local = Path.TrimEndingDirectorySeparator(Path.GetFullPath(organizationRoot));
        var shared = Path.GetFullPath(sharedLockDirectory);
        if (Path.GetFileName(local) != Organization) throw Invalid();
        SchemaDeploymentCli.EnsureNoLinks(local);
        SchemaDeploymentCli.EnsureNoLinks(shared);
        SchemaDeploymentCli.EnsureNoLinks(Path.Combine(local, ".deployment-write.lock"));
        SchemaDeploymentCli.EnsureNoLinks(Path.Combine(shared, Organization + ".lock"));
        return OrganizationWriteLock.Acquire(local, timeout, shared, ct);
    }

    /// <summary>在鎖內重驗當前雙來源，下一步只能使用這輪同表回應的身分。</summary>
    private static Completion Continue(string repositoryRoot, string directory, SchemaPlan plan, Completion previous,
        Transport transport, CancellationToken ct)
    {
        var current = transport.Read(ct);
        var remaining = Flow.Verify(repositoryRoot, plan, previous.Before, previous.Journal.Before, previous.Journal,
            previous.JournalSha256, previous.AfterTable, null, current, ct);
        var next = remaining.SingleOrDefault();
        var approved = G3DateOnlySampling.Select(repositoryRoot, plan, previous.Before.Working.Metadata);
        if (next is not { ParentEntityId: { } parentId } || next.Original != approved.CreateAttribute ||
            parentId != previous.Journal.Table!.EntityId)
            throw Invalid();
        return CreateColumn(repositoryRoot, directory, plan, previous, approved, parentId, transport, ct);
    }

    /// <summary>保全前基準後建立核定表及原主名稱欄。寫入傳輸等待或取消時保留 InFlight。</summary>
    private static Completion CreateTable(string root, string directory, SchemaPlan plan, Flow.Readback before,
        G3DateOnlySampling.Selection selection, Flow.Baseline baseline, Transport transport, CancellationToken ct)
    {
        var journal = new Flow.Journal(baseline, Flow.Status.NotSent, null, Flow.Status.NotSent, null);
        var entity = selection.Entity;
        var primary = entity.Fields.Single(field => field.LogicalName == entity.PrimaryName);
        if (entity.OwnershipType != "UserOwned" || !entity.Audit)
            throw Invalid();
        var request = new CreateEntityRequest
        {
            SolutionUniqueName = Solution, HasActivities = false, HasNotes = false,
            Entity = new EntityMetadata
            {
                SchemaName = entity.LogicalName, DisplayName = new Label(entity.DisplayName, selection.LanguageCode),
                DisplayCollectionName = new Label(entity.PluralName, selection.LanguageCode), OwnershipType = OwnershipTypes.UserOwned,
                IsActivity = false, IsAuditEnabled = new BooleanManagedProperty(true)
            },
            PrimaryAttribute = (StringAttributeMetadata)SchemaDeploymentEngine.Attribute(primary, entity.Audit, selection.LanguageCode)
        };
        Persist(directory, "plan.json", plan, ct);
        PersistReadback(directory, "before", before, ct);
        Persist(directory, "before-checkpoint.json", Anchor(journal), ct);
        transport.ValidateUi(ct);
        Persist(directory, "table-in-flight.json", Anchor(journal with { TableStatus = Flow.Status.InFlight }), ct);
        var response = transport.Send(request, null, ct) as CreateEntityResponse ?? throw Invalid();
        var ids = new CreatedTable(baseline.OperationId, baseline.PlanSha256, response.EntityId, response.AttributeId);
        Persist(directory, "table-response.json", ids, CancellationToken.None);
        ct.ThrowIfCancellationRequested();
        var table = transport.Read(ct);
        var fingerprint = Flow.Fingerprint(table, ct);
        PersistReadback(directory, "table", table, ct);
        transport.ValidateUi(ct);
        var complete = journal with { TableStatus = Flow.Status.Captured, Table = new(ids.EntityId, ids.PrimaryId, fingerprint) };
        var anchor = Anchor(complete);
        _ = Flow.Verify(root, plan, before, baseline, complete, anchor.JournalSha256, table, null, table, ct);
        Persist(directory, "table-checkpoint.json", anchor, ct);
        return new(complete, anchor.JournalSha256, before, table, null);
    }

    /// <summary>要有精確表收據才送原日期欄。同輪欄 ID 先保全，後驗來源及完整差分。</summary>
    private static Completion CreateColumn(string root, string directory, SchemaPlan plan, Completion previous,
        G3DateOnlySampling.Selection selection, Guid parentId, Transport transport, CancellationToken ct)
    {
        var journal = previous.Journal;
        var ids = SendColumn(directory, journal, selection, parentId, transport, ct);
        ct.ThrowIfCancellationRequested();
        var column = transport.Read(ct);
        var fingerprint = Flow.Fingerprint(column, ct);
        PersistReadback(directory, "column", column, ct);
        transport.ValidateUi(ct);
        var complete = journal with { ColumnStatus = Flow.Status.Captured, Column = new(ids.ColumnId, fingerprint) };
        var anchor = Anchor(complete);
        _ = Flow.Verify(root, plan, previous.Before, journal.Before, complete, anchor.JournalSha256,
            previous.AfterTable, column, column, ct);
        Persist(directory, "column-checkpoint.json", anchor, ct);
        return new(complete, anchor.JournalSha256, previous.Before, previous.AfterTable, column);
    }

    /// <summary>正式回應在取消之前保全，當前組織及原父表都由外層同鎖驗證。</summary>
    private static CreatedColumn SendColumn(string directory, Flow.Journal journal, G3DateOnlySampling.Selection selection,
        Guid parentId, Transport transport, CancellationToken ct)
    {
        var request = new CreateAttributeRequest
        {
            EntityName = selection.Entity.LogicalName, SolutionUniqueName = Solution,
            Attribute = SchemaDeploymentEngine.Attribute(selection.Field, selection.Entity.Audit, selection.LanguageCode)
        };
        transport.ValidateUi(ct);
        Persist(directory, "column-in-flight.json", Anchor(journal with { ColumnStatus = Flow.Status.InFlight }), ct);
        var response = transport.Send(request, parentId, ct) as CreateAttributeResponse ?? throw Invalid();
        var ids = new CreatedColumn(journal.Before.OperationId, journal.Before.PlanSha256, parentId, response.AttributeId);
        Persist(directory, "column-response.json", ids, CancellationToken.None);
        return ids;
    }

    /// <summary>
    /// 欄位尚未發送，只接受固定建表鏈的全部原件。任何多餘檔案及無法還原的收據都停止。
    /// 外層恢復的純值只供重建獨立檔案雜湊，不能取代既有檔案或現場讀回。
    /// </summary>
    private static void VerifyPrevious(string directory, SchemaPlan plan, Guid operationId, Completion previous, CancellationToken ct)
    {
        var journal = previous.Journal;
        if (journal.Before.OperationId != operationId || journal.Before.PlanSha256 != plan.Sha256 ||
            journal is not { TableStatus: Flow.Status.Captured, Table: { } table, ColumnStatus: Flow.Status.NotSent, Column: null } ||
            previous.AfterColumn != null || Anchor(journal).JournalSha256 != previous.JournalSha256 || !Directory.Exists(directory))
            throw Invalid();
        string[] expected =
        [
            "plan.json", "before-published.json", "before-working.json", "before-checkpoint.json",
            "table-in-flight.json", "table-response.json", "table-published.json", "table-working.json", "table-checkpoint.json"
        ];
        if (!Directory.EnumerateFileSystemEntries(directory).Take(expected.Length + 1).Select(Path.GetFileName)
            .Order(StringComparer.Ordinal).SequenceEqual(expected.Order(StringComparer.Ordinal)))
            throw Invalid();
        var before = journal with { TableStatus = Flow.Status.NotSent, Table = null };
        VerifyEvidence(directory, "plan.json", plan, ct);
        VerifyReadback(directory, "before", previous.Before, ct);
        VerifyEvidence(directory, "before-checkpoint.json", Anchor(before), ct);
        VerifyEvidence(directory, "table-in-flight.json", Anchor(before with { TableStatus = Flow.Status.InFlight }), ct);
        VerifyEvidence(directory, "table-response.json", new CreatedTable(operationId, plan.Sha256, table.EntityId, table.PrimaryId), ct);
        VerifyReadback(directory, "table", previous.AfterTable, ct);
        VerifyEvidence(directory, "table-checkpoint.json", Anchor(journal), ct);
    }

    /// <summary>各來源分檔保全，避免合併或排序差項被掩蓋。</summary>
    internal static void PersistReadback(string directory, string step, Flow.Readback readback, CancellationToken ct)
    {
        Persist(directory, step + "-published.json", Evidence(readback.Published), ct);
        Persist(directory, step + "-working.json", Evidence(readback.Working), ct);
    }

    /// <summary>保全單一完整 SDK 來源，供不同步驟在既有證據旁新增缺少的同輪原件。</summary>
    internal static void PersistSource(string directory, string name, Flow.Source source, CancellationToken ct) =>
        Persist(directory, name, Evidence(source), ct);

    /// <summary>重新讀回工作與已發布兩個固定檔名。</summary>
    internal static void VerifyReadback(string directory, string step, Flow.Readback readback, CancellationToken ct)
    {
        VerifyEvidence(directory, step + "-published.json", Evidence(readback.Published), ct);
        VerifyEvidence(directory, step + "-working.json", Evidence(readback.Working), ct);
    }

    /// <summary>沿用既有 WriteNew 之獨占暫存、Flush(true)、關閉及原子改名，隨即驗證正式 bytes。</summary>
    internal static void Persist<T>(string directory, string name, T value, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var path = Path.Combine(directory, name);
        SchemaDeploymentCli.EnsureNoLinks(path);
        var expected = EvidenceHash(value);
        _ = SchemaFiles.WriteNew(directory, name, value);
        UiMetadataBaselineFile.VerifySha256(path, expected, ct);
    }

    /// <summary>讀回固定證據原件並核對期望雜湊，link 或不同內容不允許續跑。</summary>
    internal static void VerifyEvidence<T>(string directory, string name, T value, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var path = Path.Combine(directory, name);
        SchemaDeploymentCli.EnsureNoLinks(path);
        UiMetadataBaselineFile.VerifySha256(path, EvidenceHash(value), ct);
    }

    /// <summary>比較與原來源檔完全相同的規劃、wire 和容量純值，不將來源重寫至原件。</summary>
    internal static string SourceEvidenceHash(Flow.Source source) => EvidenceHash(Evidence(source));

    /// <summary>雙來源 UI 取樣原件的固定序列化雜湊，唯讀呼叫不會寫檔。</summary>
    internal static string UiEvidenceHash(UiViewScope scope) => EvidenceHash(scope);

    /// <summary>從本輪期望純值計算與 SchemaFiles.WriteNew 完全相同的 UTF-8 與行尾雜湊。</summary>
    internal static string EvidenceHash<T>(T value)
    {
        var canonical = JsonSerializer.Serialize(value, SchemaFiles.Json).Replace("\r\n", "\n", StringComparison.Ordinal)
            .TrimEnd('\n').Replace("\n", "\r\n", StringComparison.Ordinal) + "\r\n";
        if (Encoding.UTF8.GetByteCount(canonical) > 100 * 1024 * 1024) throw Invalid();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    /// <summary>序號整理完整 SDK 純值，取得磁碟格式無需保留 SDK 或連線。</summary>
    private static SourceEvidence Evidence(Flow.Source source) => new(source.Metadata, source.Wire.CapturedBytes,
        new SortedDictionary<string, Scalar>(source.Wire.Values.ToDictionary(StringComparer.Ordinal), StringComparer.Ordinal));

    /// <summary>從固定收據產生完成點，外層只有成功落檔後才可接受此摘要。</summary>
    private static ReceiptAnchor Anchor(Flow.Journal journal) => new(journal, SchemaFiles.HashValue(journal));

    /// <summary>磁碟讀回純值，不保存 SDK 對象。兩來源以檔名區分。</summary>
    private sealed record SourceEvidence(SchemaSnapshot Metadata, long CapturedBytes, IReadOnlyDictionary<string, Scalar> Wire);

    /// <summary>最新完成點與其可獨立讀回的摘要。</summary>
    private sealed record ReceiptAnchor(Flow.Journal Journal, string JournalSha256);

    /// <summary>先於建表讀回保全的正式 SDK ID。</summary>
    private sealed record CreatedTable(Guid OperationId, string PlanSha256, Guid EntityId, Guid PrimaryId);

    /// <summary>先於建欄讀回保全的正式 SDK ID 與本輪父表。</summary>
    private sealed record CreatedColumn(Guid OperationId, string PlanSha256, Guid EntityId, Guid ColumnId);

    /// <summary>可對外回報的固定停止分類，不帶組織內容或 SDK 資料。</summary>
    private static InvalidDataException Invalid() => new("G3 sampling execution requires the original durable operation checkpoint.");
}
