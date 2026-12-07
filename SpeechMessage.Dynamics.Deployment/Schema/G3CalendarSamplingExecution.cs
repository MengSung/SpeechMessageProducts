/*
檔案整體說明
目的與定位：在 phase 11 行事曆取證中保全兩筆原核定建立，提供只建表或建完一欄的可重播收據。
主要流程：讀釘選 DateOnly 原件及本輪基準，重算響應的 371 筆結構和六個檢視。每筆送件前持久寫入
不可覆換的在途紀錄，正式 SDK 回應先落檔，再分開封存已發布、工作中與 UI。檢查新形狀、正式
ID 及剩餘計畫後才寫檢查點。重入只送出未曾有在途紀錄的下一筆，已發送則只讀對帳。
使用邊界與維護：固定 goodshepherd20，外部環境鎖由 CLI 維持，機器與組織寫鎖及 SDK 租約各只有一個
owner。證據的檔案把手用完即關閉；閘門用原案及當輪純值，無資料列、背景工作或跨組織狀態。
驗證方式：用合成讀回注入失聯、雙來源漂移、已送未回應和替換 ID；未獲正式結果一律拒絕重發、發布或補寫。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Flow = SpeechMessage.Dynamics.Deployment.Schema.G3SamplingContinuation;
using Io = SpeechMessage.Dynamics.Deployment.Schema.G3SamplingExecution;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>同輪只新增行事曆表和一個已核定的事件類型欄。沒有發布、納入或任意範圍執行方法。</summary>
internal static class G3CalendarSamplingExecution
{
    /// <summary>持有線 C 專用環境鎖且明確指定此 phase 才能到達寫入入口。</summary>
    internal const string Phase = "11-calendar-sampling";

    /// <summary>對應核定的原 371 項剩餘清單。釘選的是計畫內部摘要，內容仍完整重算。</summary>
    internal const string ApprovalSha256 = "73F5F5169739439E8576F7041C863C6D08BE30723A7CADC272C5EA81F25295D6";

    /// <summary>固定機器收據根；以組織鎖跨工作樹使用，原 DateOnly 路徑不變。</summary>
    internal const string TranscriptDirectory = "g3-calendar-sampling-goodshepherd20";
    private const string Solution = "SpeechMessageCore";
    private static readonly DateTimeOffset ApprovedAt = new DateTimeOffset(2026, 12, 7, 6, 59, 46, TimeSpan.Zero).AddTicks(1_995_384);
    private static readonly string[] BeforeNames = ["approval.json", "before-published.json", "before-working.json", "before-ui.json"];
    private static readonly string[] TableNames = ["table-in-flight.json", "table-response.json", "table-published.json", "table-working.json", "table-ui.json", "table-checkpoint.json"];
    private static readonly string[] ColumnNames = ["column-in-flight.json", "column-response.json", "column-published.json", "column-working.json", "column-ui.json", "column-checkpoint.json"];

    /// <summary>離線重算的本案唯一執行範圍。原 DateOnly checkpoint 的未完成狀態留存。</summary>
    internal sealed record Approval(SchemaPlanner.G3ObservedRemainingPlan Original, UiViewPlan OriginalUi,
        SchemaEntity Entity, SchemaField Field, G3SamplingRecovery.ColumnObservation Evidence);

    /// <summary>一個已核對的正式回應與雙來源檔案雜湊，本輪有且只有一筆欄位取證。</summary>
    internal sealed record Completed(Guid OperationId, Guid EntityId, Guid PrimaryAttributeId, Guid AttributeId,
        Guid DerivedAttributeId, string CheckpointSha256, SchemaPlan RemainingPlan,
        G3EightChoiceColumnObservation.ServerTuple ChoiceReference);

    /// <summary>離線重算 16 份原件並釘住同一組織、方案與原兩筆成功建立所屬的位置。</summary>
    internal static Approval ReadApproval(string repositoryRoot, string sharedLockDirectory, CancellationToken ct)
    {
        var evidenceDirectory = Path.Combine(sharedLockDirectory, G3SamplingRecovery.SourceDirectory);
        var evidence = G3SamplingRecovery.ReadColumnObservation(repositoryRoot, evidenceDirectory, ct);
        var original = SchemaPlanner.CreateG3CurrentObservedRemaining(repositoryRoot, evidence,
            new(evidence.Observed, ReadPinnedUi(evidenceDirectory, evidence.UiSha256, ct)), ApprovedAt, ct);
        if (original.MetadataPlan.Sha256 != ApprovalSha256 || original.HasCompletedWriteCheckpoint ||
            original.PendingViews.Count != 6 || evidence.Approval.Plan.Ui is not { } ui)
            throw Invalid();
        _ = G3CalendarSamplingPlan.SelectOperations(original.MetadataPlan);
        var entity = SchemaFiles.LoadG3ProductPhase(repositoryRoot).Entities.Single(row => row.LogicalName == G3CalendarSamplingPlan.Table);
        var field = entity.Fields.Single(row => row.LogicalName == G3CalendarSamplingPlan.Column);
        if (entity is not { OwnershipType: "UserOwned", Audit: true, PrimaryName: "new_name" } ||
            field is not { Type: "choice", Options.Count: 8 })
            throw Invalid();
        return new(original, ui, entity, field, evidence);
    }

    /// <summary>在鎖內驗完整證據鏈，最多輸出一份已確認的正式新增回執；嘗試不確定時保留原件。</summary>
    internal static Completed Run(string repositoryRoot, string organizationRoot, string sharedLockDirectory,
        TimeSpan lockTimeout, OrganizationCatalog catalog, Func<Approval, Io.Transport> open, CancellationToken ct)
    {
        using var writeLock = Io.Acquire(organizationRoot, sharedLockDirectory, lockTimeout, ct);
        return Execute(repositoryRoot, sharedLockDirectory, catalog, open, requireCompleted: false, ct);
    }

    /// <summary>同一機器寫鎖下只重播已完成收據，缺任一階段證據連 SDK 租約都不開啟。</summary>
    internal static Completed ReplayCompleted(string repositoryRoot, string sharedLockDirectory, OrganizationCatalog catalog,
        Func<Approval, Io.Transport> open, CancellationToken ct) =>
        Execute(repositoryRoot, sharedLockDirectory, catalog, open, requireCompleted: true, ct);

    /// <summary>由同一寫鎖持有者統一步進；純讀回續作禁止產生缺件或送出任一命令。</summary>
    private static Completed Execute(string repositoryRoot, string sharedLockDirectory, OrganizationCatalog catalog,
        Func<Approval, Io.Transport> open, bool requireCompleted, CancellationToken ct)
    {
        var approval = ReadApproval(repositoryRoot, sharedLockDirectory, ct);
        var directory = Path.Combine(sharedLockDirectory, TranscriptDirectory);
        SchemaDeploymentCli.EnsureNoLinks(directory);
        var names = ExistingNames(directory);
        RequireOrderedEntries(names);
        if (requireCompleted && names.Count != 16) throw Invalid();
        using var transport = open(approval);
        var current = transport.Read(ct);
        var ui = transport.CaptureUi(ct);
        var original = approval.Original;
        var before = approval.Evidence.Observed;
        var beforeUi = ReadPinnedUi(Path.Combine(sharedLockDirectory, G3SamplingRecovery.SourceDirectory), approval.Evidence.UiSha256, ct);
        var baseline = names.Contains("approval.json")
            ? Read<Attempt>(directory, "approval.json", ct) : new(Guid.NewGuid(), original.MetadataPlan.Sha256, original.SampleOperationId);
        if (baseline.OperationId == Guid.Empty || baseline.PlanSha256 != original.MetadataPlan.Sha256 ||
            baseline.DateSampleId != original.SampleOperationId)
            throw Invalid();
        var tableSent = names.Contains("table-in-flight.json");
        var columnSent = names.Contains("column-in-flight.json");
        var definition = SchemaFiles.LoadG3ProductPhase(repositoryRoot);

        if (!tableSent)
        {
            _ = G3SamplingRecovery.RequireCurrentObservation(approval.Evidence, new(current, ui), ct);
            Save(directory, "approval.json", baseline, ct);
            SaveCapture(directory, "before", current, ui, ct);
            Io.Persist(directory, "table-in-flight.json", baseline, ct);
            var response = transport.Send(TableRequest(approval), null, ct) as CreateEntityResponse ?? throw Invalid();
            Io.Persist(directory, "table-response.json", new TableResponse(baseline, response.EntityId, response.AttributeId), CancellationToken.None);
            ct.ThrowIfCancellationRequested();
            current = transport.Read(ct);
            ui = transport.CaptureUi(ct);
        }

        Io.VerifyEvidence(directory, "table-in-flight.json", baseline, ct);
        VerifyCapture(directory, "before", before, beforeUi, ct);
        var table = Read<TableResponse>(directory, "table-response.json", ct);
        if (table.Attempt != baseline || table.EntityId == Guid.Empty || table.PrimaryId == Guid.Empty || table.EntityId == table.PrimaryId)
            throw Invalid();
        var atTable = columnSent ? ReadCapture(directory, "table", ct) : new G3SamplingSdk.CurrentObservation(current, ui);
        if (!columnSent) SaveCapture(directory, "table", atTable.Metadata, atTable.Ui, ct);
        _ = G3CalendarTableObservation.Compare(approval.Entity, before, atTable.Metadata, table.EntityId, table.PrimaryId, ct);
        CheckNewNativeUi(beforeUi, atTable.Ui, original.PendingViews, ct);
        var tablePlan = SchemaPlanner.ReplanAfterG3CalendarSampling(definition, original.MetadataPlan, atTable.Metadata.Working.Metadata,
            original.SampleTableId, table.EntityId, columnCaptured: false, catalog, ct);
        var tableCheckpoint = new Checkpoint(Stamp(atTable), tablePlan.Sha256, table.EntityId, table.PrimaryId, null, null);
        Save(directory, "table-checkpoint.json", tableCheckpoint, ct);
        var columnAttempt = new ColumnAttempt(baseline, table.EntityId, Io.EvidenceHash(tableCheckpoint));

        if (!columnSent)
        {
            Io.Persist(directory, "column-in-flight.json", columnAttempt, ct);
            var response = transport.Send(new CreateAttributeRequest
            {
                EntityName = approval.Entity.LogicalName, SolutionUniqueName = Solution,
                Attribute = SchemaDeploymentEngine.Attribute(approval.Field, approval.Entity.Audit, 1028)
            }, table.EntityId, ct) as CreateAttributeResponse ?? throw Invalid();
            Io.Persist(directory, "column-response.json", new ColumnResponse(columnAttempt, response.AttributeId), CancellationToken.None);
            ct.ThrowIfCancellationRequested();
            current = transport.Read(ct);
            ui = transport.CaptureUi(ct);
        }

        Io.VerifyEvidence(directory, "column-in-flight.json", columnAttempt, ct);
        var column = Read<ColumnResponse>(directory, "column-response.json", ct);
        if (column.Attempt != columnAttempt || column.AttributeId == Guid.Empty) throw Invalid();
        SaveCapture(directory, "column", current, ui, ct);
        UiViewDeployment.CheckUnchangedPublicationScope(atTable.Ui, ui, ct);
        var wire = G3EightChoiceColumnObservation.Compare(approval.Entity, approval.Field, table.EntityId, table.PrimaryId,
            column.AttributeId, atTable.Metadata.Working.Wire, current.Published.Wire, current.Working.Wire, ct);
        RequireOnlyColumnProjection(atTable.Metadata, current, approval.Field, table.EntityId, wire, ct);
        var after = SchemaPlanner.ReplanAfterG3CalendarSampling(definition, original.MetadataPlan, current.Working.Metadata,
            original.SampleTableId, table.EntityId, columnCaptured: true, catalog, ct);
        var checkpoint = new Checkpoint(Stamp(new(current, ui)), after.Sha256, table.EntityId, table.PrimaryId, wire.AttributeId, wire.DerivedAttributeId);
        Save(directory, "column-checkpoint.json", checkpoint, ct);
        return new(baseline.OperationId, table.EntityId, table.PrimaryId, wire.AttributeId, wire.DerivedAttributeId, Io.EvidenceHash(checkpoint), after, wire.Tuple);
    }

    /// <summary>與標準引擎相同的 UserOwned 建表請求，名稱、稽核與主欄完全取本案已核定候選。</summary>
    private static CreateEntityRequest TableRequest(Approval approval)
    {
        var entity = approval.Entity;
        var primary = entity.Fields.Single(row => row.LogicalName == entity.PrimaryName);
        return new()
        {
            SolutionUniqueName = Solution, HasActivities = false, HasNotes = false,
            Entity = new EntityMetadata
            {
                SchemaName = entity.LogicalName, DisplayName = new Label(entity.DisplayName, 1028),
                DisplayCollectionName = new Label(entity.PluralName, 1028), OwnershipType = OwnershipTypes.UserOwned,
                IsActivity = false, IsAuditEnabled = new BooleanManagedProperty(entity.Audit)
            },
            PrimaryAttribute = (StringAttributeMetadata)SchemaDeploymentEngine.Attribute(primary, entity.Audit, 1028)
        };
    }

    /// <summary>整個 SDK 規劃投影也只能新增正式父／衍生欄，原 DateOnly、方案根與原生註冊逐項保留。</summary>
    private static void RequireOnlyColumnProjection(Flow.Readback before, Flow.Readback after, SchemaField field, Guid tableId,
        G3EightChoiceColumnObservation.Evidence observed, CancellationToken ct)
    {
        Check(before.Published.Metadata, after.Published.Metadata);
        Check(before.Working.Metadata, after.Working.Metadata);

        void Check(SchemaSnapshot original, SchemaSnapshot current)
        {
            ct.ThrowIfCancellationRequested();
            var table = current.Entities.SingleOrDefault(value => value.Id == tableId && value.LogicalName == G3CalendarSamplingPlan.Table) ?? throw Invalid();
            var attribute = table.Fields.SingleOrDefault(value => value.Id == observed.AttributeId && value.LogicalName == field.LogicalName);
            var name = table.Fields.SingleOrDefault(value => value.Id == observed.DerivedAttributeId && value.LogicalName == field.LogicalName + "name");
            if (attribute is null || !SchemaPlanner.Matches(field, attribute, true) || attribute.ChoiceIsGlobal != false ||
                !attribute.Options.Order().SequenceEqual(field.Options.Select(option => option.Value).Order()) ||
                name is not { Type: "Virtual", MaxLength: null, Required: "None", Secured: false, Managed: false, Audit: false,
                    Targets.Count: 0, Options.Count: 0, ChoiceIsGlobal: null })
                throw Invalid();
            var comparison = current with
            {
                Entities = current.Entities.Select(row => row.Id != tableId ? row : row with
                {
                    Fields = row.Fields.Where(value => value.Id != observed.AttributeId && value.Id != observed.DerivedAttributeId).ToArray()
                }).ToArray()
            };
            if (SchemaFiles.HashValue(comparison) != SchemaFiles.HashValue(original)) throw Invalid();
        }
    }

    /// <summary>舊 UI 精確相符，只有同輪新表的原生元件可出現且兩來源需等值。</summary>
    private static void CheckNewNativeUi(UiViewScope before, UiViewScope after, IReadOnlyList<SchemaView> planned, CancellationToken ct)
    {
        var legacy = after with
        {
            Published = after.Published.Where(row => row.Entity != G3CalendarSamplingPlan.Table).ToArray(),
            Unpublished = after.Unpublished.Where(row => row.Entity != G3CalendarSamplingPlan.Table).ToArray()
        };
        UiViewDeployment.CheckUnchangedPublicationScope(before, legacy, ct);
        var published = after.Published.Where(row => row.Entity == G3CalendarSamplingPlan.Table).ToArray();
        var working = after.Unpublished.Where(row => row.Entity == G3CalendarSamplingPlan.Table).ToArray();
        if (published.Length == 0 || working.Length == 0 ||
            published.Any(row => row.Id == Guid.Empty || row.Managed || row.Type is not ("savedquery" or "systemform") ||
                planned.Any(view => view.Entity == row.Entity && view.Name == row.Name)) ||
            UiViewDeployment.Pending(after).Count != 0)
            throw Invalid();
    }

    /// <summary>只讀原十六份證據內固定 UI 文件，不改覆歷史未完成的檢查點。</summary>
    private static UiViewScope ReadPinnedUi(string evidenceRoot, string sha256, CancellationToken ct) =>
        Read<UiViewScope>(Path.Combine(evidenceRoot, G3SamplingRecovery.ReceiptDirectory), "column-ui.json", ct, sha256);

    /// <summary>從單一穩定檔案把手核對內容及嚴格 JSON。沒有 JSON 文字或串流的跨命令持有。</summary>
    private static T Read<T>(string directory, string name, CancellationToken ct, string? approvedSha256 = null)
    {
        ct.ThrowIfCancellationRequested();
        var path = Path.Combine(directory, name);
        SchemaDeploymentCli.EnsureNoLinks(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is <= 0 or > 100 * 1024 * 1024) throw Invalid();
        if (approvedSha256 is not null)
        {
            if (Convert.ToHexString(SHA256.HashData(stream)) != approvedSha256) throw Invalid();
            stream.Position = 0;
        }
        using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 32 });
        SchemaFiles.RejectDuplicateProperties(document.RootElement);
        ct.ThrowIfCancellationRequested();
        return typeof(T) == typeof(Flow.Source)
            ? (T)(object)G3SamplingRecovery.ReadSource(document.RootElement, ct)
            : document.RootElement.Deserialize<T>(SchemaFiles.Json) ?? throw Invalid();
    }

    /// <summary>本案只認固定清冊，已發送無正式回應以及階段次序矛盾在開啟 SDK 前拒絕。</summary>
    private static void RequireOrderedEntries(HashSet<string> existing)
    {
        var known = BeforeNames.Concat(TableNames).Concat(ColumnNames).ToArray();
        if (existing.Any(name => !known.Contains(name, StringComparer.Ordinal)) ||
            existing.Contains("table-in-flight.json") && (!BeforeNames.All(existing.Contains) || !existing.Contains("table-response.json")) ||
            existing.Contains("column-in-flight.json") && (!TableNames.All(existing.Contains) || !existing.Contains("column-response.json")) ||
            !existing.Contains("table-in-flight.json") && TableNames.Skip(1).Any(existing.Contains) ||
            !existing.Contains("column-in-flight.json") && ColumnNames.Skip(1).Any(existing.Contains))
            throw Invalid();
    }

    /// <summary>以有界列舉識別此單次操作的證據集合，路徑連結及非一般檔案一律停止。</summary>
    private static HashSet<string> ExistingNames(string directory)
    {
        if (!Directory.Exists(directory)) return new(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in Directory.EnumerateFileSystemEntries(directory).Take(19))
        {
            SchemaDeploymentCli.EnsureNoLinks(path);
            if (!File.Exists(path) || !names.Add(Path.GetFileName(path))) throw Invalid();
        }
        if (names.Count > 16) throw Invalid();
        return names;
    }

    /// <summary>各來源分開保全，舊檔案只能逐位元組等值驗證，絕不原地換寫。</summary>
    private static void SaveCapture(string directory, string stage, Flow.Readback source, UiViewScope ui, CancellationToken ct)
    {
        SaveSource("published", source.Published);
        SaveSource("working", source.Working);
        Save(directory, stage + "-ui.json", ui, ct);

        void SaveSource(string suffix, Flow.Source data)
        {
            var name = stage + "-" + suffix + ".json";
            var path = Path.Combine(directory, name);
            SchemaDeploymentCli.EnsureNoLinks(path);
            if (File.Exists(path))
                UiMetadataBaselineFile.VerifySha256(path, Io.SourceEvidenceHash(data), ct);
            else
                Io.PersistSource(directory, name, data, ct);
        }
    }

    /// <summary>完成表的原件需先核對獨立的檢查點雜湊，才交續作讀回比較。</summary>
    private static G3SamplingSdk.CurrentObservation ReadCapture(string directory, string stage, CancellationToken ct)
    {
        var captured = Read<Checkpoint>(directory, stage + "-checkpoint.json", ct);
        var stamp = captured.Sources;
        return new(new(Read<Flow.Source>(directory, stage + "-published.json", ct, stamp.Published),
            Read<Flow.Source>(directory, stage + "-working.json", ct, stamp.Working)),
            Read<UiViewScope>(directory, stage + "-ui.json", ct, stamp.Ui));
    }

    /// <summary>首寫前的兩份中繼資料及 UI 均需與原個別證據一致。</summary>
    private static void VerifyCapture(string directory, string stage, Flow.Readback metadata, UiViewScope ui, CancellationToken ct)
    {
        Io.VerifyReadback(directory, stage, metadata, ct);
        Io.VerifyEvidence(directory, stage + "-ui.json", ui, ct);
    }

    /// <summary>舊收據只核對，新收據才原子建立。動作進出仍由同一機器與組織鎖保障。</summary>
    private static void Save<T>(string directory, string name, T value, CancellationToken ct)
    {
        if (File.Exists(Path.Combine(directory, name))) Io.VerifyEvidence(directory, name, value, ct);
        else Io.Persist(directory, name, value, ct);
    }

    /// <summary>保存三個可獨立驗證的來源摘要，重播不從合併的 XML 或 SDK 名稱推論。</summary>
    private static CaptureStamp Stamp(G3SamplingSdk.CurrentObservation observation) =>
        new(Io.SourceEvidenceHash(observation.Metadata.Published), Io.SourceEvidenceHash(observation.Metadata.Working), Io.UiEvidenceHash(observation.Ui));

    /// <summary>同輪操作、核定計畫與舊 DateOnly 身分。</summary>
    private sealed record Attempt(Guid OperationId, string PlanSha256, Guid DateSampleId);
    /// <summary>同一份核定建表送件的 SDK 正式回應。</summary>
    private sealed record TableResponse(Attempt Attempt, Guid EntityId, Guid PrimaryId);
    /// <summary>欄送件另外綁正式表及建表檢查點。</summary>
    private sealed record ColumnAttempt(Attempt Attempt, Guid EntityId, string TableCheckpointSha256);
    /// <summary>同一欄送件的 SDK 正式回應。</summary>
    private sealed record ColumnResponse(ColumnAttempt Attempt, Guid AttributeId);
    /// <summary>同輪個別來源的位元組來源摘要。</summary>
    private sealed record CaptureStamp(string Published, string Working, string Ui);
    /// <summary>讀回驗證後的同一操作純值，不含 SDK 或連線。</summary>
    private sealed record Checkpoint(CaptureStamp Sources, string RemainingSha256, Guid EntityId, Guid PrimaryId, Guid? ColumnId, Guid? DerivedId);
    /// <summary>證據不完整即除去所有後續寫入機會，錯誤本文不顯示來源內容。</summary>
    private static InvalidDataException Invalid() =>
        new("G3 calendar sampling requires the exact original plan and an unchanged same-run receipt. No unresolved send may be repeated.");
}
