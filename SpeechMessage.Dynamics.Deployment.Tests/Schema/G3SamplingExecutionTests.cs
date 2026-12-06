/*
檔案整體說明
目的與定位：離線驗 G3 最小取樣每步只送一次，且在本機證據與機器級組織鎖內發送。
主要流程：使用封存組織規劃與合成 SDK 讀回。記錄 SDK 要求、正式回應、還原後重入，
並注入落檔故障、回應失聯與鎖衝突，驗正式回應先於讀回以及模糊狀態拒絕重送。
使用邊界與維護：每案擁有暫存資料夾與合成 transport，SDK 不連線。測試同步關閉租約
及檔案，才清理隔離目錄。結果只證證據 owner 行為，不聲稱已向 D365 執行部署。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessage.Dynamics.Deployment.Tests.Live.Gs2;
using Xunit;
using Flow = SpeechMessage.Dynamics.Deployment.Schema.G3SamplingContinuation;
using Scalar = SpeechMessage.Dynamics.Deployment.UiMetadataPublicationGuard.Scalar;
using Snapshot = SpeechMessage.Dynamics.Deployment.UiMetadataPublicationGuard.Snapshot;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>用真實檔案、組織鎖與受限 SDK 替身驗執行順序及失敗邊界。</summary>
public sealed class G3SamplingExecutionTests
{
    private const string Table = "new_blockeddate";
    private const string Field = "new_startdate";
    private const string Attributes = Table + ".Attributes";

    /// <summary>兩次獨立呼叫各送一筆，父表只能從已提交的回應正式身分取得。</summary>
    [G3PriorExportFact]
    public void Sends_One_Operation_After_Each_Durable_Checkpoint()
    {
        using var test = new Fixture();
        var table = test.Run();
        Assert.Equal(test.TableId, table.Journal.Table!.EntityId);
        Assert.Equal(Flow.Status.NotSent, table.Journal.ColumnStatus);
        Assert.Equal(1, test.TableSends);
        Assert.Equal(0, test.ColumnSends);
        Assert.True(File.Exists(Path.Combine(test.EvidenceDirectory, "table-checkpoint.json")));
        var field = test.Run(table);
        Assert.Equal(test.FieldId, field.Journal.Column!.Id);
        Assert.Equal(1, test.TableSends);
        Assert.Equal(1, test.ColumnSends);
        Assert.Equal(2, test.Disposals);
        Assert.True(File.Exists(Path.Combine(test.EvidenceDirectory, "column-checkpoint.json")));
        Assert.Throws<InvalidDataException>(() => test.Run(table));
        Assert.Equal(1, test.ColumnSends);
    }

    /// <summary>送出未回應，即使 SDK 暫時仍顯示原基準，也不能用同或不同操作 ID 再送。</summary>
    [G3PriorExportFact]
    public void Lost_Response_Blocks_The_Organization_Sample_Across_Operation_Ids()
    {
        using var test = new Fixture { LoseResponse = true };
        Assert.Throws<IOException>(() => test.Run());
        Assert.True(File.Exists(Path.Combine(test.EvidenceDirectory, "table-in-flight.json")));
        Assert.False(File.Exists(Path.Combine(test.EvidenceDirectory, "table-response.json")));
        Assert.Throws<InvalidDataException>(() => test.Run(otherWorktree: true));
        test.OperationId = Guid.NewGuid();
        Assert.Throws<InvalidDataException>(() => test.Run());
        Assert.Equal(1, test.TableSends);
        Assert.Equal(1, test.Disposals);
    }

    /// <summary>回應 ID 應先獨立保全，讀回故障時保留原正式 ID、拒絕建欄與重送。</summary>
    [G3PriorExportFact]
    public void Keeps_Response_Ids_When_Projection_Cannot_Be_Recorded()
    {
        using var test = new Fixture { LoseReadback = true };
        Assert.Throws<IOException>(() => test.Run());
        var ids = File.ReadAllText(Path.Combine(test.EvidenceDirectory, "table-response.json"));
        Assert.Contains(test.TableId.ToString("D"), ids, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(test.PrimaryId.ToString("D"), ids, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(test.EvidenceDirectory, "table-checkpoint.json")));
        Assert.Throws<InvalidDataException>(() => test.Run());
        Assert.Equal(0, test.ColumnSends);
    }

    /// <summary>SDK 返回後即使 caller 已取消也先保全正式 ID，停止讀回與重送。</summary>
    [G3PriorExportFact]
    public void Retains_The_Official_Response_If_Cancellation_Arrives_After_Send()
    {
        using var stopping = new CancellationTokenSource();
        using var test = new Fixture { OnTableResponse = stopping.Cancel };
        Assert.Throws<OperationCanceledException>(() => test.Run(ct: stopping.Token));
        Assert.True(File.Exists(Path.Combine(test.EvidenceDirectory, "table-response.json")));
        Assert.False(File.Exists(Path.Combine(test.EvidenceDirectory, "table-working.json")));
        Assert.Throws<InvalidDataException>(() => test.Run(otherWorktree: true));
        Assert.Equal(1, test.TableSends);
        Assert.Equal(0, test.ColumnSends);
        Assert.Equal(1, test.Disposals);
    }

    /// <summary>不能持久記錄 InFlight 時禁止任何寫；已送出欄位若失聯也不可用原表收據重送。</summary>
    [G3PriorExportFact]
    public void Blocks_On_Durable_Marker_Failure_And_Lost_Column_Response()
    {
        using var failing = new Fixture { CollideWithMarker = true };
        Assert.Throws<IOException>(() => failing.Run());
        Assert.Equal(0, failing.TableSends);
        Assert.Equal(1, failing.Disposals);
        Assert.Throws<InvalidDataException>(() => failing.Run());
        using var field = new Fixture { LoseColumnResponse = true };
        var first = field.Run();
        Assert.Throws<IOException>(() => field.Run(first));
        Assert.True(File.Exists(Path.Combine(field.EvidenceDirectory, "column-in-flight.json")));
        Assert.False(File.Exists(Path.Combine(field.EvidenceDirectory, "column-response.json")));
        Assert.Throws<InvalidDataException>(() => field.Run(first));
        Assert.Equal(1, field.TableSends);
        Assert.Equal(1, field.ColumnSends);
    }

    /// <summary>原 checkpoint 或收據被竄改時零重送，機器級鎖也阻擋從其他工作樹開啟 SDK。</summary>
    [G3PriorExportFact]
    public void Rejects_Tampered_Evidence_And_Respects_The_Machine_Lock()
    {
        using var test = new Fixture();
        using (OrganizationWriteLock.Acquire(Path.Combine(test.Root, "other", "goodshepherd20"), TimeSpan.Zero, test.Shared))
            Assert.Throws<TimeoutException>(() => test.Run());
        Assert.Equal(0, test.Connections);
        var first = test.Run();
        File.AppendAllText(Path.Combine(test.EvidenceDirectory, "table-working.json"), " ");
        Assert.Throws<InvalidDataException>(() => test.Run(first));
        Assert.Equal(1, test.TableSends);
        Assert.Equal(0, test.ColumnSends);
    }

    /// <summary>單案擁有暫存證據、模擬 SDK 與三份合成讀回，任何非白名單要求立即失敗。</summary>
    private sealed class Fixture : IDisposable
    {
        internal string Root { get; } = Directory.CreateTempSubdirectory("g3-owner-").FullName;
        internal string Shared => Path.Combine(Root, "shared");
        internal string EvidenceDirectory => Path.Combine(Shared, "g3-dateonly-sampling-goodshepherd20");
        internal Guid OperationId { get; set; } = Guid.NewGuid();
        internal Guid TableId { get; } = Guid.NewGuid();
        internal Guid PrimaryId { get; } = Guid.NewGuid();
        internal Guid FieldId { get; } = Guid.NewGuid();
        internal bool LoseResponse { get; init; }
        internal bool LoseReadback { get; init; }
        internal bool LoseColumnResponse { get; init; }
        internal bool CollideWithMarker { get; init; }
        internal Action? OnTableResponse { get; init; }
        internal int TableSends { get; private set; }
        internal int ColumnSends { get; private set; }
        internal int Disposals { get; private set; }
        internal int Connections { get; private set; }
        private readonly string repository = DeploymentCli.FindRepositoryRoot();
        private readonly SchemaPlan plan;
        private readonly Flow.Readback before;
        private readonly Flow.Readback table;
        private readonly Flow.Readback column;

        /// <summary>從歷史匯出與實際流程工廠建立原計畫和本案合成寫後形狀。</summary>
        internal Fixture()
        {
            var saved = Environment.GetEnvironmentVariable("GS2_G3_SAMPLING_PLAN");
            var metadata = SchemaFiles.ReadBeforeSnapshot(Environment.GetEnvironmentVariable("GS2_G3_PRIOR_EXPORT")!);
            var definition = SchemaFiles.LoadG3ProductPhase(repository);
            plan = string.IsNullOrWhiteSpace(saved) ? SchemaPlanner.Create(definition, metadata, DateTimeOffset.UnixEpoch) : SchemaFiles.ReadPlan(saved);
            var wire = new Dictionary<string, Scalar>(StringComparer.Ordinal);
            foreach (var old in metadata.Entities.Where(row => G3ProductPhase.IsExistingTarget(row.LogicalName)))
                AddEntity(wire, old);
            var previous = new Flow.Source(metadata, new(wire));
            before = new(previous, previous);

            var primary = new SchemaFieldState(PrimaryId, "new_name", "string", 100, "ApplicationRequired", false, [], "", "", [], false, true);
            var created = new SchemaEntityState(TableId, Table, Table + "id", "new_name", "UserOwned", true, true, false, [primary], []);
            var tableMetadata = metadata with { Entities = [.. metadata.Entities, created] };
            var tableWire = new Dictionary<string, Scalar>(wire, StringComparer.Ordinal);
            AddEntity(tableWire, created);
            tableWire[Table + ".LogicalName"] = new("System.String", Table);
            tableWire[Table + ".PrimaryNameAttribute"] = new("System.String", "new_name");
            tableWire[Table + ".IsAuditEnabled.Value"] = new("System.Boolean", true);
            tableWire[Table + ".OwnershipType"] = new(typeof(OwnershipTypes).FullName!, (long)OwnershipTypes.UserOwned);
            var path = Attributes + "[id:" + PrimaryId.ToString("D") + "]";
            tableWire[path] = new("Contract", typeof(StringAttributeMetadata).FullName);
            tableWire[path + ".LogicalName"] = new("System.String", "new_name");
            tableWire[path + ".MetadataId"] = new("System.Guid", PrimaryId);
            tableWire[path + ".MaxLength"] = new("System.Int32", 100);
            tableWire[path + ".IsAuditEnabled.Value"] = new("System.Boolean", true);
            tableWire[path + ".IsSecured"] = new("System.Boolean", false);
            tableWire[path + ".RequiredLevel.Value"] = new(typeof(AttributeRequiredLevel).FullName!, (long)AttributeRequiredLevel.ApplicationRequired);
            var createdSource = new Flow.Source(tableMetadata, new(tableWire));
            table = new(createdSource, createdSource);

            var spec = definition.Entities.Single(row => row.LogicalName == Table).Fields.Single(row => row.LogicalName == Field);
            var converted = new UiMetadataPublicationGuard.SchemaDelta();
            converted.Add(converted.CaptureAttribute(Table, SchemaDeploymentEngine.Attribute(spec, true, metadata.LanguageCode), CancellationToken.None), FieldId);
            var after = new Dictionary<string, Scalar>(tableWire, StringComparer.Ordinal) { [Attributes] = new("Collection", 2) };
            var fieldRoot = Attributes + "[id:" + FieldId.ToString("D") + "]";
            foreach (var pair in converted.Additions.Single().Values) after.Add(fieldRoot + pair.Key, pair.Value);
            var field = new SchemaFieldState(FieldId, Field, "datetime", null, "ApplicationRequired", false, [], "DateOnly", "DateOnly", [], false, true);
            var updated = tableMetadata with { Entities = [.. metadata.Entities, created with { Fields = [primary, field] }] };
            column = new(createdSource, new(updated, new(after)));
        }

        /// <summary>將本案固定根、合成租約以及已讀回的原證據交實際執行 owner。</summary>
        internal G3SamplingExecution.Completion Run(G3SamplingExecution.Completion? previous = null,
            bool otherWorktree = false, CancellationToken ct = default) =>
            G3SamplingExecution.ExecuteNext(repository, Path.Combine(otherWorktree ? Path.Combine(Root, "another-worktree") : Root,
                    "goodshepherd20"), Shared, TimeSpan.Zero, OperationId, plan, Open, previous, ct);

        /// <summary>模擬 SDK 開啟與關閉，驗鎖從開啟前到證據落地的範圍。</summary>
        private G3SamplingExecution.Transport Open()
        {
            Connections++;
            Assert.Throws<TimeoutException>(() =>
            {
                using var unexpected = OrganizationWriteLock.Acquire(Path.Combine(Root, "other", "goodshepherd20"), TimeSpan.Zero, Shared);
            });
            return new(Read, Send, () => Disposals++);
        }

        /// <summary>每次寫後讀回先斷言正式回應已保全。合成失敗不修改證據。</summary>
        private Flow.Readback Read(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (TableSends == 0)
            {
                if (CollideWithMarker)
                {
                    Directory.CreateDirectory(EvidenceDirectory);
                    File.WriteAllText(Path.Combine(EvidenceDirectory, "table-in-flight.json"), "synthetic collision");
                }
                return before;
            }
            var step = ColumnSends == 0 ? "table" : "column";
            Assert.True(File.Exists(Path.Combine(EvidenceDirectory, step + "-response.json")));
            if (LoseReadback) throw new IOException("Synthetic readback failure.");
            return ColumnSends == 0 ? table : column;
        }

        /// <summary>僅接受本樣本兩種正式 SDK 建立請求，未知動詞與 PublishXml 一律失敗。</summary>
        private OrganizationResponse Send(OrganizationRequest request, Guid? parentEntityId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (request is CreateEntityRequest create)
            {
                Assert.Null(parentEntityId);
                Assert.Equal(Table, create.Entity.SchemaName);
                Assert.Equal("new_name", create.PrimaryAttribute.SchemaName);
                Assert.False(create.HasActivities);
                Assert.False(create.HasNotes);
                Assert.True(File.Exists(Path.Combine(EvidenceDirectory, "before-checkpoint.json")));
                Assert.True(File.Exists(Path.Combine(EvidenceDirectory, "table-in-flight.json")));
                TableSends++;
                if (LoseResponse) throw new IOException("Synthetic lost SDK response.");
                OnTableResponse?.Invoke();
                return new CreateEntityResponse { Results = { ["EntityId"] = TableId, ["AttributeId"] = PrimaryId } };
            }
            var attribute = Assert.IsType<CreateAttributeRequest>(request);
            Assert.Equal(TableId, parentEntityId);
            Assert.Equal(Table, attribute.EntityName);
            Assert.Equal(Field, attribute.Attribute.SchemaName);
            var date = Assert.IsType<DateTimeAttributeMetadata>(attribute.Attribute);
            Assert.Equal("DateOnly", date.DateTimeBehavior.Value);
            Assert.Equal(DateTimeFormat.DateOnly, date.Format);
            Assert.True(File.Exists(Path.Combine(EvidenceDirectory, "table-checkpoint.json")));
            Assert.True(File.Exists(Path.Combine(EvidenceDirectory, "column-in-flight.json")));
            ColumnSends++;
            if (LoseColumnResponse) throw new IOException("Synthetic lost column response.");
            return new CreateAttributeResponse { Results = { ["AttributeId"] = FieldId } };
        }

        /// <summary>建立各案作用實體的固定安全投影，資料完全合成。</summary>
        private static void AddEntity(Dictionary<string, Scalar> wire, SchemaEntityState entity)
        {
            var name = entity.LogicalName;
            wire[name] = new("Contract", typeof(EntityMetadata).FullName);
            wire[name + ".MetadataId"] = new("System.Guid", entity.Id);
            wire[name + ".Attributes"] = new("Collection", entity.Fields.Count);
            wire[name + ".Keys"] = new("Collection", entity.Keys.Count);
            foreach (var collection in new[] { ".OneToManyRelationships", ".ManyToOneRelationships", ".ManyToManyRelationships", ".Privileges" })
                wire[name + collection] = new("Collection", 0);
        }

        /// <summary>執行 owner 關閉所有租約與檔案後，清除本案臨時目錄。</summary>
        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
