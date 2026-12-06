/*
檔案整體說明
目的與定位：G3-0 19:50 建表事件的單次續作驗證，僅接受已審的八份原件、原操作 GUID、正式
表／主名稱欄 ID。原一般取樣守門仍維持，這裡只為已存在該輪回應的日期欄建立做證據重播。
主要流程：固定機器共用目錄、八個位元組雜湊與正式身分。來源在同一唯讀 handle 驗 SHA 與
解析，有界還原 CLR 純值，重驗原 plan、發送前標記及雜湊。只回復本次已證實的 7 個系統
lookup 目標、8 個系統型別選項與新表的 16 個 filter、21 個 step，再沿用完整續作比對；
比較副本不會替換原件。欄位前仍須新讀兩來源，確認完整磁碟形狀等同當時建表收據。
使用邊界與維護：本檔無 SDK、寫入檔、網路、資料列、發布、背景工作或跨命令快取。讀取
handle 在同一方法內關閉，數值及投影僅由當次命令保存。雜湊釘選這次已審原件，非通用授權。
未知差異、取消、連結、原件修改或任何現場步驟舊痕跡即停止。跨程序既有 UI 由外層另取
當次完整雙來源基準，當時程序沒有持久的 UI 原件。維護驗證使用固定八份原件的離線重播。另有獨立唯讀觀察重播，核對同次建欄原件及前後 UI，
保留原命令未完成狀態。新欄補足節點以這次完整位元組鎖定，不能套用其他欄。當輪唯讀驗證
另以實際取得的兩來源及同一 UI 格式核對，改動或不完整的證據不能視為本輪完成。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using Flow = SpeechMessage.Dynamics.Deployment.Schema.G3SamplingContinuation;
using Scalar = SpeechMessage.Dynamics.Deployment.UiMetadataPublicationGuard.Scalar;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>保全 G3-0 單次已回執事件。固定釘選值只適用本次既存邏輯名稱及組織。</summary>
internal static class G3SamplingRecovery
{
    /// <summary>唯一允許的已審取樣續作 phase。</summary>
    internal const string Phase = "11-dateonly-recovery-5bbd7278";

    /// <summary>已審計畫內部雜湊，不以檔案名稱或使用者輸入取代。</summary>
    internal const string PlanSha256 = "E3E66C97646A206FD1FCCC3140E4E671DE13A02EEEA4F11D60C29A7294A65F0B";

    /// <summary>原機器共同取樣範圍及單次續作的新收據子目錄。</summary>
    internal const string SourceDirectory = "g3-dateonly-sampling-goodshepherd20";
    internal const string ReceiptDirectory = "recovery-5bbd7278";
    private const string Table = G3DateOnlySampling.Table;
    private const int ObjectTypeCode = 10158;
    private const string BeforeBytes = "6D11112732F0F061A9B7EC8AA6DD72A73958B8AE7C7F78AABBEE3950574D7F3B";
    private const string TableBytes = "8D1456B65EF86798E70E8120E37CEF6F43E0EDCC2E6D3444CEABE6D77EC096B7";
    private const string ObservedColumnBytes = "2E7B117AE4D5A4FD4C4E26A479D200FE8D519D2811E8045E8B63E27BEC51BAC4";
    private const string ObservedUiBytes = "54468F2AE6F7D3FE6363EE64E4C033FF2A722477F2361B59ED25C40A0905ECEB";
    private static readonly Guid ObservedColumnId = new("58b47917-6ef1-f111-8cd3-00155d007916");
    private static readonly Guid OperationId = new("5bbd7278-477a-4bc0-a4c7-9182bae879e7");
    private static readonly Guid EntityId = new("cc628228-6bf1-f111-8cd3-00155d007916");
    private static readonly Guid PrimaryId = new("cd628228-6bf1-f111-8cd3-00155d007916");

    private static readonly string[] SourceFiles =
    [
        "before-checkpoint.json", "before-published.json", "before-working.json", "plan.json",
        "table-in-flight.json", "table-published.json", "table-response.json", "table-working.json"
    ];

    private static readonly HashSet<(string Table, string Column)> SystemLookups =
    [
        ("asyncoperation", "regardingobjectid"), ("bulkdeletefailure", "regardingobjectid"),
        ("mailboxtrackingfolder", "regardingobjectid"), ("principalobjectattributeaccess", "objectid"),
        ("processsession", "regardingobjectid"), ("syncerror", "regardingobjectid"), ("userentityinstancedata", "objectid")
    ];

    private static readonly HashSet<(string Table, string Column)> TypeChoices =
    [
        ("duplicaterule", "matchingentitytypecode"), ("duplicaterule", "baseentitytypecode"), ("importmap", "targetentity"),
        ("msdyn_callablecontext", "msdyn_EntityOTC"), ("msdyn_playbookactivity", "msdyn_activityType"),
        ("similarityrule", "baseentitytypecode"), ("similarityrule", "matchingentitytypecode"), ("sla", "objecttypecode")
    ];

    /// <summary>已驗的原件與比較專用副本。回傳內容沒有 SDK 或串流，後續寫入前另驗鮮讀。</summary>
    internal sealed record Approved(SchemaPlan Plan, G3DateOnlySampling.Selection Selection, Flow.Readback Before,
        Flow.Readback ObservedTable, Flow.Readback ComparisonTable, Flow.Journal Journal);

    /// <summary>逐份核對八個固定雜湊，按已審的 native 精確增量重播原建表收據。</summary>
    internal static Approved ReadApproval(string repositoryRoot, string directory, CancellationToken ct) =>
        ReadApprovalCore(repositoryRoot, directory, SourceFiles, ct);

    /// <summary>唯讀觀察可重驗原件加固定資料夾，寫入續作仍只接受剛好八份原件。</summary>
    private static Approved ReadApprovalCore(string repositoryRoot, string directory, IReadOnlyCollection<string> names, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        RequireEntries(directory, names);

        var plan = ReadVerified(directory, "plan.json", "BA0C2C0AE9179965F9E421F3A8F736733B347B57E2C1B84980824BB16BC1BEB3",
            document => Deserialize<SchemaPlan>(document), ct) ?? throw Invalid();
        var baseline = ReadVerified(directory, "before-checkpoint.json", "690B8514706AA71C2929FF8C5E9C4094A3E2A72FBBF78F34C2F2C078BF19640F",
            document => Deserialize<ReceiptAnchor>(document), ct) ?? throw Invalid();
        var sent = ReadVerified(directory, "table-in-flight.json", "88EE2B2B8D5AE98312241240EB0525D752AC3050D496198CF8B965B9CB993802",
            document => Deserialize<ReceiptAnchor>(document), ct) ?? throw Invalid();
        var response = ReadVerified(directory, "table-response.json", "381BA5BC70440D4D5D6A2703173AF597A78FD61DAB06CEB320A7803EFD7FAD8C",
            document => Deserialize<CreatedTable>(document), ct) ?? throw Invalid();

        // 兩來源檔案各自核對位元組完整性。本次每對雜湊相同，才重用由其中一份還原的不可變純值。
        _ = ReadVerified<object>(directory, "before-published.json", BeforeBytes, null, ct);
        var before = ReadVerified(directory, "before-working.json", BeforeBytes, document => ReadSource(document, ct), ct) ?? throw Invalid();
        _ = ReadVerified<object>(directory, "table-published.json", TableBytes, null, ct);
        var after = ReadVerified(directory, "table-working.json", TableBytes, document => ReadSource(document, ct), ct) ?? throw Invalid();
        var original = new Flow.Readback(before, before);
        var observed = new Flow.Readback(after, after);
        RequireCurrent(observed, ct);
        if (plan.Sha256 != PlanSha256 || plan.Ui is null ||
            response != new CreatedTable(OperationId, PlanSha256, EntityId, PrimaryId) ||
            baseline.Journal != new Flow.Journal(Flow.Prepare(repositoryRoot, OperationId, plan, original, ct),
                Flow.Status.NotSent, null, Flow.Status.NotSent, null) ||
            baseline.JournalSha256 != SchemaFiles.HashValue(baseline.Journal) ||
            sent.Journal != (baseline.Journal with { TableStatus = Flow.Status.InFlight }) ||
            sent.JournalSha256 != SchemaFiles.HashValue(sent.Journal))
            throw Invalid();

        var normalized = Normalize(before.Metadata, after, ct);
        var comparison = new Flow.Readback(normalized, normalized);
        var recovered = baseline.Journal with
        {
            TableStatus = Flow.Status.Captured,
            Table = new(EntityId, PrimaryId, Flow.Fingerprint(comparison, ct))
        };
        var approved = G3DateOnlySampling.Select(repositoryRoot, plan, before.Metadata);
        var next = Flow.Verify(repositoryRoot, plan, original, baseline.Journal.Before, recovered, SchemaFiles.HashValue(recovered),
            comparison, null, comparison, ct).Single();
        if (next.Original != approved.CreateAttribute || next.ParentEntityId != EntityId)
            throw Invalid();
        return new(plan, approved, original, observed, comparison, recovered);
    }

    /// <summary>實機欄的唯讀觀察，包括原送出順序、正式 ID、兩來源及前後 UI 雜湊，沒有完成收據。</summary>
    internal sealed record ColumnObservation(Approved Approval, Flow.Readback Observed, Guid ColumnId, string UiSha256,
        int Identical, int ServerFilled, int ServerAdded);

    /// <summary>只讀事件的十六份原件。新子目錄必須沒有 completion 檔或其他痕跡，不重寫任何證據。</summary>
    internal static ColumnObservation ReadColumnObservation(string repositoryRoot, string directory, CancellationToken ct)
    {
        var approval = ReadApprovalCore(repositoryRoot, directory, [.. SourceFiles, ReceiptDirectory], ct);
        var observedDirectory = Path.Combine(directory, ReceiptDirectory);
        RequireEntries(observedDirectory,
        [
            "before-column-published.json", "before-column-ui.json", "before-column-working.json", "column-in-flight.json",
            "column-published.json", "column-response.json", "column-ui.json", "column-working.json"
        ]);
        _ = ReadVerified<object>(observedDirectory, "before-column-published.json", TableBytes, null, ct);
        _ = ReadVerified<object>(observedDirectory, "before-column-working.json", TableBytes, null, ct);
        _ = ReadVerified<object>(observedDirectory, "before-column-ui.json", ObservedUiBytes, null, ct);
        _ = ReadVerified<object>(observedDirectory, "column-ui.json", ObservedUiBytes, null, ct);

        var sent = ReadVerified(observedDirectory, "column-in-flight.json",
            "FBA3DD3A14A47F54D35D1F0346E0D4CFB633D5A4695D163F693198D3AEFF283F",
            document => Deserialize<ReceiptAnchor>(document), ct) ?? throw Invalid();
        var response = ReadVerified(observedDirectory, "column-response.json",
            "C149D50E52CEA851A38A92527821BAC24995956D191ABD896510E77DB1C423C9",
            document => Deserialize<CreatedColumn>(document), ct) ?? throw Invalid();
        if (sent.Journal != (approval.Journal with { ColumnStatus = Flow.Status.InFlight }) ||
            sent.JournalSha256 != SchemaFiles.HashValue(sent.Journal) ||
            response != new CreatedColumn(OperationId, PlanSha256, EntityId, ObservedColumnId))
            throw Invalid();

        _ = ReadVerified<object>(observedDirectory, "column-published.json", ObservedColumnBytes, null, ct);
        var after = ReadVerified(observedDirectory, "column-working.json", ObservedColumnBytes,
            document => ReadSource(document, ct), ct) ?? throw Invalid();
        var observed = new Flow.Readback(after, after);
        var counts = VerifyObservedProjection(approval.Selection, approval.ObservedTable, observed, response.ColumnId, ct);
        return new(approval, observed, response.ColumnId, ObservedUiBytes, counts.Identical, counts.ServerFilled, counts.ServerAdded);
    }

    /// <summary>
    /// 僅比較原事件的固定正式欄。驗原送件每個已設定值、欄前後完整純值、兩來源及本次原始證據雜湊。
    /// 補值只供說明這次讀回，這個方法沒有建立完成狀態或改變嚴格續作驗證。
    /// </summary>
    internal static (int Identical, int ServerFilled, int ServerAdded) VerifyObservedProjection(G3DateOnlySampling.Selection selection,
        Flow.Readback before, Flow.Readback after, Guid columnId, CancellationToken ct)
    {
        if (columnId != ObservedColumnId || selection.PlanSha256 != PlanSha256 ||
            selection.OrganizationId != new Guid("ec4d281b-bbe7-f111-8cce-00155d007916") ||
            selection.Entity.LogicalName != Table || selection.Field.LogicalName != G3DateOnlySampling.Column)
            throw Invalid();

        RequireCurrent(before, ct);
        var details = G3DateOnlySampling.Compare(selection, new(EntityId, PrimaryId, columnId),
            before.Working.Wire, after.Published.Wire, after.Working.Wire, ct);
        var identical = 0;
        var serverFilled = 0;
        foreach (var (path, requested) in details.RequestedAttribute)
        {
            ct.ThrowIfCancellationRequested();
            if (!details.ObservedAttribute.TryGetValue(path, out var got)) throw Invalid();
            if (got == requested) identical++;
            else if (requested == new Scalar("null", null) && got.Value is not null) serverFilled++;
            else throw Invalid();
        }

        var serverAdded = details.ObservedAttribute.Count - details.RequestedAttribute.Count;
        var metadata = after.Working.Metadata;
        var entity = metadata.Entities.Single(item => item.LogicalName == Table && item.Id == EntityId);
        var field = entity.Fields.Single(item => item.LogicalName == G3DateOnlySampling.Column && item.Id == columnId);
        var originalShape = metadata with
        {
            Entities = metadata.Entities.Select(item => item == entity
                ? item with { Fields = item.Fields.Where(value => value.Id != columnId).ToArray() } : item).ToArray()
        };
        if (identical != 31 || serverFilled != 39 || serverAdded != 29 || !details.PublishedContainsSample ||
            !SchemaPlanner.Matches(selection.Field, field, requireAudit: true) ||
            SchemaFiles.HashValue(originalShape) != SchemaFiles.HashValue(before.Working.Metadata) ||
            G3SamplingExecution.SourceEvidenceHash(after.Working) != ObservedColumnBytes ||
            (!ReferenceEquals(after.Working, after.Published) && G3SamplingExecution.SourceEvidenceHash(after.Published) != ObservedColumnBytes))
            throw Invalid();
        return (identical, serverFilled, serverAdded);
    }

    /// <summary>檢查唯讀目錄的固定原件集合，任何額外或欠缺都不能用這次證據視為完成。</summary>
    private static void RequireEntries(string directory, IReadOnlyCollection<string> names)
    {
        SchemaDeploymentCli.EnsureNoLinks(directory);
        if (!Directory.EnumerateFileSystemEntries(directory).Take(names.Count + 1).Select(Path.GetFileName)
            .Order(StringComparer.Ordinal).SequenceEqual(names.Order(StringComparer.Ordinal), StringComparer.Ordinal))
            throw Invalid();
    }

    /// <summary>本輪成功符合釘選的三組雜湊。此記錄只描述讀取與比對，不代表建欄已完成。</summary>
    internal sealed record CurrentObservationHashes(string PublishedSha256, string WorkingSha256, string UiSha256);

    /// <summary>以同一完整序列化格式核對兩個獨立來源和五表 UI，任何漂移都不回報部分成功。</summary>
    internal static CurrentObservationHashes RequireCurrentObservation(ColumnObservation archived, G3SamplingSdk.CurrentObservation current,
        CancellationToken ct)
    {
        var organizationId = archived.Approval.Selection.OrganizationId;
        if (archived.ColumnId != ObservedColumnId || archived.UiSha256 != ObservedUiBytes)
            throw Invalid();

        var publishedHash = VerifySource(current.Metadata.Published);
        var workingHash = VerifySource(current.Metadata.Working);
        ct.ThrowIfCancellationRequested();
        var uiHash = G3SamplingExecution.UiEvidenceHash(current.Ui);
        if (uiHash != ObservedUiBytes) throw Invalid();
        ct.ThrowIfCancellationRequested();
        return new(publishedHash, workingHash, uiHash);

        string VerifySource(Flow.Source source)
        {
            ct.ThrowIfCancellationRequested();
            var metadata = source.Metadata;
            var table = metadata.Entities.SingleOrDefault(entity => entity.LogicalName == Table);
            if (metadata.Organization != "goodshepherd20" || metadata.OrganizationId != organizationId ||
                table is null || table.Id != EntityId ||
                !table.Fields.Any(field => field.LogicalName == "new_name" && field.Id == PrimaryId) ||
                !table.Fields.Any(field => field.LogicalName == G3DateOnlySampling.Column && field.Id == ObservedColumnId))
                throw Invalid();
            var hash = G3SamplingExecution.SourceEvidenceHash(source);
            if (hash != ObservedColumnBytes) throw Invalid();
            return hash;
        }
    }

    /// <summary>鮮讀兩來源完整位元組必須等同建表收據，含原表、主欄、原生欄、關聯及現場所有既有投影。</summary>
    internal static void RequireCurrent(Flow.Readback current, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (G3SamplingExecution.SourceEvidenceHash(current.Published) != TableBytes) throw Invalid();
        ct.ThrowIfCancellationRequested();
        if (G3SamplingExecution.SourceEvidenceHash(current.Working) != TableBytes) throw Invalid();
        ct.ThrowIfCancellationRequested();
    }

    /// <summary>比對原始完整欄後證據，僅在比較副本移除已審 native 建表增量，日期欄的未知伺服器形狀仍拒絕。</summary>
    internal static Flow.Journal VerifyColumn(string repositoryRoot, Approved approval, Flow.Readback actual, Guid attributeId,
        CancellationToken ct)
    {
        var before = approval.Before.Working.Metadata;
        var recordedNative = NativeIdentity(approval.ObservedTable.Working.Metadata);
        if (NativeIdentity(actual.Published.Metadata) != recordedNative || NativeIdentity(actual.Working.Metadata) != recordedNative)
            throw Invalid();
        var comparison = new Flow.Readback(Normalize(before, actual.Published, ct), Normalize(before, actual.Working, ct));
        var journal = approval.Journal with
        {
            ColumnStatus = Flow.Status.Captured,
            Column = new(attributeId, Flow.Fingerprint(comparison, ct))
        };
        var remaining = Flow.Verify(repositoryRoot, approval.Plan, approval.Before, approval.Journal.Before, journal,
            SchemaFiles.HashValue(journal), approval.ComparisonTable, comparison, comparison, ct);
        if (remaining.Count != 0) throw Invalid();
        return journal;
    }

    /// <summary>
    /// 僅反轉經本次原件逐項確認的精確平台投影。未符合正式身分、數量及既有 peer 簽名即停止；
    /// 其餘原表、欄、註冊及方案差異仍交完整 Flow 比對，來源 SDK 位元組原樣保留。
    /// </summary>
    private static Flow.Source Normalize(SchemaSnapshot original, Flow.Source source, CancellationToken ct)
    {
        if (source.Wire.Values.GetValueOrDefault(Table + ".ObjectTypeCode") != new Scalar("System.Int32", ObjectTypeCode))
            throw Invalid();
        var metadata = source.Metadata;
        var sample = metadata.Entities.SingleOrDefault(entity => entity.LogicalName == Table);
        if (sample?.Id != EntityId || sample.Fields.SingleOrDefault(field => field.LogicalName == "new_name")?.Id != PrimaryId ||
            metadata.Components.SingleOrDefault(row => row.Type == 1 && row.ObjectId == EntityId) is not
                { Id: var rootId, RootBehavior: 0, RootId: null } || rootId != new Guid("35648228-6bf1-f111-8cd3-00155d007916"))
            throw Invalid();

        var lookupCount = 0;
        var choiceCount = 0;
        var adjusted = metadata.Entities.Select(entity =>
        {
            ct.ThrowIfCancellationRequested();
            if (entity.Id == EntityId || !SystemLookups.Any(pair => pair.Table == entity.LogicalName) &&
                !TypeChoices.Any(pair => pair.Table == entity.LogicalName))
                return entity;
            return entity with { Fields = entity.Fields.Select(field => ReverseField(entity.LogicalName, field)).ToArray() };
        }).ToArray();
        if (lookupCount != SystemLookups.Count || choiceCount != TypeChoices.Count)
            throw Invalid();

        var filters = metadata.Filters.Where(filter => filter.Primary == Table).ToArray();
        var ids = filters.Select(filter => filter.Id).ToHashSet();
        var steps = metadata.Steps.Where(step => ids.Contains(step.FilterId)).ToArray();
        var peerFilters = original.Filters.Where(filter => filter.Primary == "new_approval").ToArray();
        var peerIds = peerFilters.Select(filter => filter.Id).ToHashSet();
        var peerSteps = original.Steps.Where(step => peerIds.Contains(step.FilterId)).ToArray();
        if (filters.Length != 16 || ids.Count != 16 || ids.Contains(Guid.Empty) || filters.Any(filter => filter.Secondary != "none") ||
            filters.Select(filter => filter.MessageId).Distinct().Count() != 16 ||
            steps.Length != 21 || steps.Select(step => step.Id).Distinct().Count() != 21 || steps.Any(step => step.Id == Guid.Empty) ||
            Signature(filters, steps) != Signature(peerFilters, peerSteps))
            throw Invalid();

        return source with
        {
            Metadata = metadata with { Entities = adjusted, Filters = metadata.Filters.Where(filter => !ids.Contains(filter.Id)).ToArray(),
                Steps = metadata.Steps.Where(step => !ids.Contains(step.FilterId)).ToArray() }
        };

        SchemaFieldState ReverseField(string name, SchemaFieldState field)
        {
            var scope = (name, field.LogicalName);
            if (SystemLookups.Contains(scope))
            {
                if (field.Type != "lookup" || field.Targets.Count(target => target == Table) != 1) throw Invalid();
                lookupCount++;
                return field with { Targets = field.Targets.Where(target => target != Table).ToArray() };
            }
            if (TypeChoices.Contains(scope))
            {
                if (field.Type != "choice" || field.Options.Count(option => option == ObjectTypeCode) != 1) throw Invalid();
                choiceCount++;
                return field with { Options = field.Options.Where(option => option != ObjectTypeCode).ToArray() };
            }
            return field;
        }
    }

    /// <summary>建表後的原生註冊正式身分須延續到欄後，形狀相同的新 ID 仍視為漂移。</summary>
    private static string NativeIdentity(SchemaSnapshot snapshot)
    {
        var filters = snapshot.Filters.Where(filter => filter.Primary == Table).OrderBy(filter => filter.Id).ToArray();
        var ids = filters.Select(filter => filter.Id).ToHashSet();
        var steps = snapshot.Steps.Where(step => ids.Contains(step.FilterId)).OrderBy(step => step.Id).ToArray();
        return SchemaFiles.HashValue(new { filters, steps });
    }

    /// <summary>按每種 message 及 filter 的鄰接關係，比對先前 native peer 的完整已投影 step 契約。</summary>
    private static string Signature(IEnumerable<SchemaFilterState> filters, IEnumerable<SchemaStepState> steps) =>
        SchemaFiles.HashValue(filters.OrderBy(filter => filter.MessageId).Select(filter => new
        {
            filter.MessageId, filter.Secondary,
            Steps = steps.Where(step => step.FilterId == filter.Id)
                .Select(step => SchemaFiles.HashValue(new { step.MessageId, step.HandlerId, step.Stage, step.Mode, step.Rank,
                    step.State, step.FilteringAttributes })).Order(StringComparer.Ordinal).ToArray()
        }).ToArray());

    /// <summary>同一共享讀 handle 先驗固定雜湊再解析，不允許以路徑重新開啟切換已驗 bytes。</summary>
    private static T? ReadVerified<T>(string directory, string name, string expected,
        Func<JsonElement, T>? parse, CancellationToken ct) where T : class
    {
        ct.ThrowIfCancellationRequested();
        var path = Path.Combine(directory, name);
        SchemaDeploymentCli.EnsureNoLinks(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is <= 0 or > 100 * 1024 * 1024 || Convert.ToHexString(SHA256.HashData(stream)) != expected)
            throw Invalid();
        ct.ThrowIfCancellationRequested();
        if (parse is null) return null;
        stream.Position = 0;
        using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 32 });
        SchemaFiles.RejectDuplicateProperties(document.RootElement);
        return parse(document.RootElement);
    }

    /// <summary>從釘選的純值 JSON 恢復每個 scalar 的確切 CLR 表示，完整投影仍走現有續作型別守門。</summary>
    private static Flow.Source ReadSource(JsonElement document, CancellationToken ct)
    {
        var meta = Deserialize<SchemaSnapshot>(document.GetProperty("metadata"));
        var wire = new SortedDictionary<string, Scalar>(StringComparer.Ordinal);
        foreach (var item in document.GetProperty("wire").EnumerateObject())
        {
            ct.ThrowIfCancellationRequested();
            if (wire.Count == 500_000) throw Invalid();
            var name = item.Value.GetProperty("type").GetString() ?? throw Invalid();
            var value = item.Value.GetProperty("value");
            wire.Add(item.Name, new(name, ReadScalar(name, value)));
        }
        return new(meta, new(wire) { CapturedBytes = document.GetProperty("capturedBytes").GetInt64() });
    }

    /// <summary>只恢復 SDK 投影既有的 JSON 純量表示，型別和列舉有效性另由 Flow 核對。</summary>
    private static object? ReadScalar(string type, JsonElement value) => type switch
    {
        "null" when value.ValueKind == JsonValueKind.Null => null,
        "Contract" or "System.String" => value.GetString(),
        "System.Guid" => value.GetGuid(),
        "System.Boolean" => value.GetBoolean(),
        "System.Char" => value.GetString()!.Single(),
        "System.Byte" => value.GetByte(),
        "System.SByte" => value.GetSByte(),
        "System.Int16" => value.GetInt16(),
        "System.UInt16" => value.GetUInt16(),
        "Collection" or "DateTimeKind" or "System.Int32" => value.GetInt32(),
        "System.UInt32" => value.GetUInt32(),
        "System.UInt64" => value.GetUInt64(),
        "System.Single" => value.GetSingle(),
        "System.Double" => value.GetDouble(),
        "System.Decimal" => value.GetDecimal(),
        _ => value.GetInt64()
    };

    /// <summary>使用相同 JSON 契約讀取既有收據，不允許缺失必要物件。</summary>
    private static T Deserialize<T>(JsonElement document) where T : class =>
        document.Deserialize<T>(SchemaFiles.Json) ?? throw Invalid();

    /// <summary>原階段狀態及摘要的磁碟契約。</summary>
    private sealed record ReceiptAnchor(Flow.Journal Journal, string JournalSha256);

    /// <summary>只從釘選的正式 SDK 建表回應讀取兩個 ID。</summary>
    private sealed record CreatedTable(Guid OperationId, string PlanSha256, Guid EntityId, Guid PrimaryId);

    /// <summary>釘選的未完成欄回應仍提供正式 SDK 欄、父表及原操作身分。</summary>
    private sealed record CreatedColumn(Guid OperationId, string PlanSha256, Guid EntityId, Guid ColumnId);

    /// <summary>固定診斷分類，不回顯未經驗證的中繼資料本文。</summary>
    private static InvalidDataException Invalid() => new("G3 recovery requires the exact approved 5bbd7278 incident evidence.");
}
