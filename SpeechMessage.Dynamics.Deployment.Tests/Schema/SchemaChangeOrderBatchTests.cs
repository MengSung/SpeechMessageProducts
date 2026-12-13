/*
檔案整體說明

目的與定位：驗證線 C 新增的多變更單離線合批器，保護單一 goodshepherd20 snapshot 下的來源追溯與 add-only 範圍，並保留零操作原單的來源證據。
主要流程：從 repo 固定 schema 載入至少兩張 CR 清冊，建立只含 lookup 目標與 solution/publisher 基線的合成 snapshot，再產生一份合批計畫並以相同 snapshot 重算驗證。
保護契約：每個結構操作須有唯一執行責任單號，並保留共用方案納入的每張來源；合批來源必須逐張保留原工作包、schema hash 及來源 plan SHA，即使該來源本輪沒有剩餘操作。只對既有同一實體的方案納入操作去重；重疊新增、來源雜湊或單號被竄改，以及非 goodshepherd20 來源都必須拒絕。
信任邊界：測試僅讀取版本控制內的 schema JSON 並使用合成純值 metadata，不建立 connector、SDK、憑證、D365、LINE 或正式組織連線。
故障注入與資源生命週期：測試重簽外層 SHA 後竄改單筆操作來源及來源清冊身分，確保拒絕來自合批重算而非表層 hash；合成欄鍵含 Active 與 Pending 對照，暫存證據目錄由測試 finally 清理。
驗證限制：本測試證明離線合批計畫的來源標記、穩定性與拒絕條件，不證明 CLI apply、Published metadata 讀回或 LiveGS2 完成。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>驗證合批計畫在同一測試組織快照中保留單張變更單來源且拒絕越界操作。</summary>
public sealed class SchemaChangeOrderBatchTests
{
    private static readonly string[] SourceSchemaFiles = ["cr-a-011-venue-intent.schema.json", "cr-b-009.schema.json"];

    /// <summary>同一 goodshepherd20 snapshot 中的兩份清冊輸出一份 plan，操作及 Markdown 均保留來源編號。</summary>
    [Fact]
    public void Create_CombinesPreparedSourcesWithPerOperationChangeOrderIds()
    {
        var definitions = LoadSources();
        var snapshot = Snapshot(definitions, includePublisher: true);
        var catalog = OrganizationCatalog.LoadDefault();

        var plan = SchemaChangeOrderBatch.Create(definitions, snapshot, DateTimeOffset.UnixEpoch, catalog);
        SchemaChangeOrderBatch.ValidatePlan(plan, definitions, snapshot, catalog);

        Assert.Equal("goodshepherd20", plan.Organization);
        Assert.Equal(2, plan.ChangeOrderSources!.Count);
        Assert.All(plan.ChangeOrderSources, source => Assert.Contains(definitions, definition =>
            definition.ChangeOrderId == source.ChangeOrderId && definition.WorkPackage == source.WorkPackage &&
            SchemaFiles.Hash(definition) == source.SchemaHash));
        Assert.All(plan.Operations, operation => Assert.Contains(operation.ChangeOrderId,
            definitions.Select(definition => definition.ChangeOrderId)));
        Assert.DoesNotContain(plan.Operations, operation => operation.Kind is "CreatePublisher" or "CreateSolution");

        var directory = Directory.CreateTempSubdirectory("gs2-schema-batch-plan-");
        try
        {
            var markdown = File.ReadAllText(SchemaFiles.WritePlanMarkdown(directory.FullName, plan));
            foreach (var source in plan.ChangeOrderSources)
                Assert.Contains("ChangeOrderId=" + source.ChangeOrderId, markdown, StringComparison.Ordinal);
            foreach (var operation in plan.Operations)
                Assert.Contains(operation.Kind + ": " + operation.Entity + "." + operation.Name +
                    "; ChangeOrderId=" + operation.ChangeOrderId, markdown, StringComparison.Ordinal);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>一張來源清冊已完整 Published 時仍保留其來源雜湊，並允許同批其他單的待新增操作繼續規劃。</summary>
    [Fact]
    public void Create_PreservesNoOpSourceAlongsideRemainingAdditions()
    {
        var definitions = LoadSources();
        var before = Snapshot(definitions, includePublisher: true);
        var oneSourceAlreadyPublished = Published([definitions[0]], before, "Active");

        var plan = SchemaChangeOrderBatch.Create(definitions, oneSourceAlreadyPublished,
            DateTimeOffset.UnixEpoch, OrganizationCatalog.LoadDefault());

        Assert.Equal(2, plan.ChangeOrderSources!.Count);
        Assert.Contains(plan.ChangeOrderSources, source => source.ChangeOrderId == definitions[0].ChangeOrderId &&
            source.PlanSha256.Length == 64);
        Assert.Contains(plan.ChangeOrderSources, source => source.ChangeOrderId == definitions[1].ChangeOrderId &&
            source.PlanSha256.Length == 64);
        Assert.NotEmpty(plan.Operations);
        Assert.DoesNotContain(plan.Operations, operation => operation.ChangeOrderId == definitions[0].ChangeOrderId);
        Assert.Contains(plan.Operations, operation => operation.ChangeOrderId == definitions[1].ChangeOrderId);
        SchemaChangeOrderBatch.ValidatePlan(plan, definitions, oneSourceAlreadyPublished,
            OrganizationCatalog.LoadDefault());
    }

    /// <summary>重算外層雜湊後改來源單號仍須由同快照重規劃發現，不得將 SHA 當成授權。</summary>
    [Fact]
    public void ValidatePlan_RejectsOperationSourceTamperingAfterResigning()
    {
        var definitions = LoadSources();
        var snapshot = Snapshot(definitions, includePublisher: true);
        var catalog = OrganizationCatalog.LoadDefault();
        var plan = SchemaChangeOrderBatch.Create(definitions, snapshot, DateTimeOffset.UnixEpoch, catalog);
        var firstOperation = plan.Operations[0];
        var foreignChangeOrderId = definitions.Single(definition => definition.ChangeOrderId != firstOperation.ChangeOrderId).ChangeOrderId;
        var tampered = plan with
        {
            Operations = plan.Operations.Select(operation => operation == firstOperation
                ? operation with { ChangeOrderId = foreignChangeOrderId }
                : operation).ToArray(),
            Sha256 = ""
        };
        tampered = tampered with { Sha256 = SchemaFiles.HashValue(tampered) };

        Assert.Throws<InvalidDataException>(() => SchemaChangeOrderBatch.ValidatePlan(tampered, definitions, snapshot, catalog));
    }

    /// <summary>單一 Published 快照產生所有來源單與操作的讀回結果，缺少的結構不可被標成成功。</summary>
    [Fact]
    public void CreateReadback_UsesOneSnapshotAndPreservesEveryOperationSource()
    {
        var definitions = LoadSources();
        var snapshot = Snapshot(definitions, includePublisher: true);
        var catalog = OrganizationCatalog.LoadDefault();
        var plan = SchemaChangeOrderBatch.Create(definitions, snapshot, DateTimeOffset.UnixEpoch, catalog);
        var verifiedUtc = DateTimeOffset.UnixEpoch.AddHours(4);

        var readback = SchemaChangeOrderBatch.CreateReadback(plan, definitions, snapshot, snapshot, verifiedUtc, catalog);

        Assert.Equal(plan.Sha256, readback.PlanSha256);
        Assert.Equal(SchemaFiles.HashValue(snapshot), readback.PublishedFingerprint);
        Assert.Equal(verifiedUtc, readback.VerifiedUtc);
        Assert.Equal(plan.Operations.Count, readback.Items.Count);
        Assert.All(readback.Items, item =>
        {
            Assert.Contains(plan.ChangeOrderSources!, source => source.ChangeOrderId == item.ChangeOrderId);
            Assert.Equal("Missing", item.Status);
            Assert.Null(item.PublishedMetadataId);
        });
        Assert.Equal(readback.Sha256, SchemaFiles.HashValue(readback with { Sha256 = "" }));

        var directory = Directory.CreateTempSubdirectory("gs2-schema-batch-readback-");
        try
        {
            var markdown = File.ReadAllText(SchemaFiles.WriteChangeOrderBatchReadbackMarkdown(directory.FullName, readback));
            foreach (var item in readback.Items)
                Assert.Contains("ChangeOrderId=" + item.ChangeOrderId + "; " + item.Kind + ": " +
                    item.Entity + "." + item.Name + "; status=" + item.Status, markdown, StringComparison.Ordinal);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>替換原單、重新計算外層雜湊，或抽換同組織的原始快照，均須於讀回比對前拒絕。</summary>
    [Fact]
    public void CreateReadback_RejectsResignedOperationAndReplacementBaseline()
    {
        var definitions = LoadSources();
        var before = Snapshot(definitions, includePublisher: true);
        var catalog = OrganizationCatalog.LoadDefault();
        var utc = DateTimeOffset.UnixEpoch;
        var plan = SchemaChangeOrderBatch.Create(definitions, before, utc, catalog);
        var published = Published(definitions, before, "Active");
        var injected = plan.Operations[0] with { Name = "new_unapproved" };
        var forged = plan with { Operations = [.. plan.Operations, injected], Sha256 = "" };
        forged = forged with { Sha256 = SchemaFiles.HashValue(forged) };

        Assert.Throws<InvalidDataException>(() =>
            SchemaChangeOrderBatch.CreateReadback(forged, definitions, before, published, utc, catalog));
        Assert.Throws<InvalidDataException>(() =>
            SchemaChangeOrderBatch.CreateReadback(plan, definitions, before with { Version = "other" }, published, utc, catalog));
        Assert.Throws<InvalidDataException>(() =>
            SchemaChangeOrderBatch.CreateReadback(plan, definitions, before, published with { OrganizationId = Guid.NewGuid() }, utc, catalog));
        Assert.Throws<InvalidDataException>(() =>
            SchemaChangeOrderBatch.CreateReadback(plan, definitions, before, published, utc.AddSeconds(-1), catalog));
    }

    /// <summary>兩單完整合成快照應逐項通過。只改索引狀態時，建鍵和納入鍵兩項均須保留原單並判為待完成。正式元件 ID 僅為成功項簽入回執。</summary>
    [Theory]
    [InlineData("Active")]
    [InlineData("Pending")]
    [InlineData("InProgress")]
    public void CreateReadback_ChecksPublishedFieldsAndIndexStatusBySource(string keyStatus)
    {
        var definitions = LoadSources();
        var before = Snapshot(definitions, includePublisher: true);
        var catalog = OrganizationCatalog.LoadDefault();
        var utc = DateTimeOffset.UnixEpoch;
        var plan = SchemaChangeOrderBatch.Create(definitions, before, utc, catalog);
        var published = Published(definitions, before, keyStatus);
        var relationships = PublishedRelationships(definitions);
        var readback = SchemaChangeOrderBatch.CreateReadback(plan, definitions.Reverse().ToArray(), before, published, utc, catalog,
            relationships: relationships);

        Assert.Equal(plan.Operations.Count, readback.Items.Count);
        Assert.Equal(4, readback.Items.Count(item => item.Kind is "CreateKey" or "IncludeKey"));
        foreach (var (operation, item) in plan.Operations.Zip(readback.Items))
        {
            var pending = keyStatus != "Active" && (operation.Kind is "CreateKey" or "IncludeKey");
            var table = Assert.Single(published.Entities, entity => entity.LogicalName == item.Entity);
            var publishedId = item.Kind switch
            {
                "CreateEntity" or "IncludeEntity" => table.Id,
                "CreateKey" or "IncludeKey" => Assert.Single(table.Keys, key => key.LogicalName == item.Name).Id,
                _ => Assert.Single(table.Fields, field => field.LogicalName == item.Name).Id
            };
            Assert.NotEqual(Guid.Empty, publishedId);
            Assert.Equal(new SchemaChangeOrderBatchReadbackItem(operation.ChangeOrderId!, operation.Kind,
                operation.Entity, operation.Name, pending ? "PendingIndex" : "Published")
            {
                PublishedMetadataId = pending ? null : publishedId,
                RelationshipId = relationships.GetValueOrDefault((operation.Entity, operation.Name))
            }, item);
        }
    }

    /// <summary>注入單張變更單的新欄型別衝突，驗該欄及相依鍵失敗，而同單其他欄和另一單仍可確認。</summary>
    [Fact]
    public void CreateReadback_IsolatesTypedConflictAndDependentKey()
    {
        var definitions = LoadSources();
        var before = Snapshot(definitions, includePublisher: true);
        var catalog = OrganizationCatalog.LoadDefault();
        var plan = SchemaChangeOrderBatch.Create(definitions, before, DateTimeOffset.UnixEpoch, catalog);
        var baseline = Published(definitions, before, "Active");
        var table = baseline.Entities.Single(table => table.LogicalName == "new_inviteredeemfailure");
        var after = baseline with
        {
            Entities = baseline.Entities.Select(entity => entity == table ? entity with
            {
                Fields = entity.Fields.Select(field => field.LogicalName == "new_subjectdigest" ? field with { MaxLength = 63 } : field).ToArray()
            } : entity).ToArray()
        };

        var receipt = SchemaChangeOrderBatch.CreateReadback(plan, definitions, before, after, DateTimeOffset.UnixEpoch, catalog,
            relationships: PublishedRelationships(definitions));

        var failed = receipt.Items.Where(item => item.Status == "Conflict").ToArray();
        Assert.Equal(4, failed.Length);
        Assert.All(failed, item =>
        {
            Assert.Equal("CR-B-009", item.ChangeOrderId);
            Assert.True(item.Name is "new_subjectdigest" or "new_ak_inviteredeemfailure");
        });
        Assert.Contains(receipt.Items, item => item.ChangeOrderId == "CR-B-009" &&
            item.Name == "new_recentattempts" && item.Status == "Published");
        Assert.All(receipt.Items.Where(item => item.ChangeOrderId == "CR-A-011"),
            item => Assert.Equal("Published", item.Status));
    }

    /// <summary>模擬一個 Lookup 的反向關聯缺失。對應欄與相依鍵拒絕，其他 Lookup 保留正式關聯 ID。</summary>
    [Fact]
    public void CreateReadback_DoesNotTreatLookupFieldAsRelationshipProof()
    {
        var definitions = LoadSources();
        var before = Snapshot(definitions, includePublisher: true);
        var after = Published(definitions, before, "Active");
        var catalog = OrganizationCatalog.LoadDefault();
        var utc = DateTimeOffset.UnixEpoch;
        var plan = SchemaChangeOrderBatch.Create(definitions, before, utc, catalog);
        var relationships = definitions.SelectMany(source => source.Entities.SelectMany(table => table.Fields
            .Where(field => field.Type == "lookup").Select(field => (table.LogicalName, field))))
            .ToDictionary(item => (item.LogicalName, item.field.LogicalName),
                item => item.field.LogicalName == "new_channelid" ? (Guid?)null : Guid.NewGuid());

        var receipt = SchemaChangeOrderBatch.CreateReadback(plan, definitions, before, after, utc, catalog,
            relationships: relationships);

        Assert.All(receipt.Items.Where(item => item.Name is "new_channelid" or "new_ak_inviteredeemfailure"),
            item => Assert.True(item is { Status: "Conflict", RelationshipId: null, ChangeOrderId: "CR-B-009" }));
        foreach (var item in receipt.Items.Where(item => item.Kind == "CreateLookup" && item.ChangeOrderId == "CR-A-011"))
        {
            Assert.Equal("Published", item.Status);
            Assert.Equal(relationships[(item.Entity, item.Name)], item.RelationshipId);
        }
    }

    /// <summary>
    /// 結構快照含正確欄型及 Active 鍵，但缺雙端關聯證據。逐項驗查閱欄、方案納入及相依鍵
    /// 保留原單並可診斷，獨立欄位仍有結果；明確讀回空身分與離線未讀分別判定。
    /// </summary>
    [Theory]
    [InlineData(false, "UnverifiedRelationship")]
    [InlineData(true, "Conflict")]
    public void CreateReadback_RequiresNonEmptyRelationshipEvidenceForLookupAndActiveKey(bool verifiedEmpty, string expected)
    {
        var definitions = LoadSources();
        var before = Snapshot(definitions, includePublisher: true);
        var after = Published(definitions, before, "Active");
        var catalog = OrganizationCatalog.LoadDefault();
        var utc = DateTimeOffset.UnixEpoch;
        var plan = SchemaChangeOrderBatch.Create(definitions, before, utc, catalog);
        var relationships = verifiedEmpty ? PublishedRelationships(definitions) : null;
        if (relationships is not null)
            relationships[("new_inviteredeemfailure", "new_channelid")] = Guid.Empty;

        var receipt = SchemaChangeOrderBatch.CreateReadback(plan, definitions, before, after, utc, catalog,
            relationships: relationships);

        var affected = receipt.Items.Where(item => item.ChangeOrderId == "CR-B-009" &&
            item.Name is "new_channelid" or "new_ak_inviteredeemfailure").ToArray();
        Assert.Equal(4, affected.Length);
        Assert.All(affected, item =>
        {
            Assert.Equal(expected, item.Status);
            Assert.Null(item.RelationshipId);
        });
        Assert.Contains(receipt.Items, item => item.ChangeOrderId == "CR-B-009" &&
            item.Name == "new_recentattempts" && item.Status == "Published");
    }

    /// <summary>名稱與清冊、快照雖然互相一致，仍須拒絕與授權測試組織不符的服務端 ID。</summary>
    [Fact]
    public void Create_RejectsMatchingDefinitionsAndSnapshotWithForeignId()
    {
        var foreign = Guid.NewGuid();
        var definitions = LoadSources().Select(source => source with { OrganizationId = foreign }).ToArray();
        var snapshot = Snapshot(definitions, includePublisher: true);
        Assert.Throws<InvalidDataException>(() => SchemaChangeOrderBatch.Create(definitions, snapshot,
            DateTimeOffset.UnixEpoch, OrganizationCatalog.LoadDefault()));
    }

    /// <summary>一單只剩方案納入時，注入同名替身、欄位遺失與原鍵退回待建狀態，避免原 plan 外的漂移被報為成功。</summary>
    [Theory]
    [InlineData("entity")]
    [InlineData("field")]
    [InlineData("key")]
    [InlineData("missing")]
    [InlineData("pending")]
    [InlineData("solution")]
    [InlineData("target")]
    public void CreateReadback_RejectsRegressionOfExistingMetadata(string fault)
    {
        var definitions = LoadSources();
        var empty = Snapshot(definitions, includePublisher: true);
        var complete = Published(definitions, empty, "Active");
        var table = complete.Entities.Single(item => item.LogicalName == definitions[0].Entities.Single().LogicalName);
        var before = empty with { Entities = [.. empty.Entities, table] };
        var catalog = OrganizationCatalog.LoadDefault();
        var utc = DateTimeOffset.UnixEpoch;
        var plan = SchemaChangeOrderBatch.Create(definitions, before, utc, catalog);
        Assert.All(SchemaChangeOrderBatch.CreateReadback(plan, definitions, before, complete, utc, catalog,
            relationships: PublishedRelationships(definitions)).Items,
            item => Assert.Equal("Published", item.Status));

        var changed = fault switch
        {
            "entity" => table with { Id = Guid.NewGuid() },
            "field" => table with { Fields = [table.Fields[0] with { Id = Guid.NewGuid() }, .. table.Fields.Skip(1)] },
            "key" => table with { Keys = [table.Keys.Single() with { Id = Guid.NewGuid() }] },
            "missing" => table with { Fields = table.Fields.Skip(1).ToArray() },
            "pending" => table with { Keys = [table.Keys.Single() with { Status = "Pending" }] },
            _ => table
        };
        var after = complete with
        {
            Entities = complete.Entities.Select(item => item.Id == table.Id ? changed :
                fault == "target" && item.LogicalName == "account" ? item with { Id = Guid.NewGuid() } : item).ToArray(),
            Components = complete.Components.Select(root => root.ObjectId == table.Id
                ? root with { ObjectId = changed.Id } : root).ToArray(),
            Solutions = fault == "solution" ? [complete.Solutions.Single() with { Id = Guid.NewGuid() }] : complete.Solutions
        };
        Assert.Throws<InvalidDataException>(() =>
            SchemaChangeOrderBatch.CreateReadback(plan, definitions, before, after, utc, catalog));
    }

    /// <summary>共用方案納入只執行一次，但兩份清冊的來源必須隨原操作進入計畫及逐項讀回；暫存原件用畢即清理。</summary>
    [Fact]
    public void Create_SharedExistingTableRetainsDeterministicOwnership()
    {
        var definitions = LoadSources();
        for (var index = 0; index < definitions.Length; index++)
        {
            var table = definitions[index].Entities.Single();
            var field = table.Fields.Single(item => item.LogicalName == "new_name");
            definitions[index] = definitions[index] with
            {
                Entities = [table with { LogicalName = "account", IsNew = false, PrimaryName = "",
                    OwnershipType = null, OptimisticConcurrency = null, Audit = false, Keys = [],
                    Fields = [field with { LogicalName = "new_custom" + index }] }]
            };
        }
        var before = Snapshot(LoadSources(), includePublisher: true);
        var catalog = OrganizationCatalog.LoadDefault();
        var plan = SchemaChangeOrderBatch.Create(definitions, before, DateTimeOffset.UnixEpoch, catalog);
        var inclusion = Assert.Single(plan.Operations, operation => operation.Kind == "IncludeEntity");
        Assert.Equal("CR-A-011", inclusion.ChangeOrderId);
        Assert.Equal(2, plan.Operations.Where(operation => operation.Kind == "CreateAttribute")
            .Select(operation => operation.ChangeOrderId).Distinct().Count());
        SchemaChangeOrderBatch.ValidatePlan(plan, definitions.Reverse().ToArray(), before, catalog);
        var tampered = plan with
        {
            Operations = plan.Operations.Select(operation => operation.Kind == "IncludeEntity"
                ? operation with { AdditionalChangeOrderIds = null }
                : operation).ToArray(),
            Sha256 = ""
        };
        tampered = tampered with { Sha256 = SchemaFiles.HashValue(tampered) };
        Assert.Throws<InvalidDataException>(() => SchemaChangeOrderBatch.ValidatePlan(tampered, definitions, before, catalog));

        var tableId = before.Entities.Single(entity => entity.LogicalName == "account").Id;
        var after = before with { Components = [new(Guid.NewGuid(), 1, tableId)] };
        var directory = Directory.CreateTempSubdirectory("gs2-schema-shared-source-");
        try
        {
            var path = SchemaFiles.WriteNew(directory.FullName, "schema-plan.json", plan);
            var restoredPlan = SchemaFiles.ReadPlan(path);
            var readback = SchemaChangeOrderBatch.CreateReadback(restoredPlan, definitions, before, after,
                DateTimeOffset.UnixEpoch, catalog);
            var item = Assert.Single(readback.Items, row => row.Kind == "IncludeEntity");
            Assert.Equal("Published", item.Status);
            Assert.Equal(tableId, item.PublishedMetadataId);
            var failed = SchemaChangeOrderBatch.CreateReadback(restoredPlan, definitions, before, after,
                DateTimeOffset.UnixEpoch, catalog, operation => operation.Kind == "IncludeEntity" ? "Failed" : null);
            var failure = Assert.Single(failed.Items, row => row.Kind == "IncludeEntity");
            Assert.Equal("Failed", failure.Status);
            Assert.Null(failure.PublishedMetadataId);
            Assert.Equal("CR-B-009", Assert.Single(failure.AdditionalChangeOrderIds!));
            var readbackPath = SchemaFiles.WriteNew(directory.FullName, "readback.json", readback);

            foreach (var artifactPath in new[] { path, readbackPath })
            {
                using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(artifactPath));
                var rows = document.RootElement.GetProperty(artifactPath == path ? "operations" : "items");
                var shared = Assert.Single(rows.EnumerateArray(), row => row.GetProperty("kind").GetString() == "IncludeEntity");
                Assert.Equal("CR-A-011", shared.GetProperty("changeOrderId").GetString());
                Assert.True(shared.TryGetProperty("additionalChangeOrderIds", out var additional),
                    "The shared solution inclusion omitted a source change order.");
                Assert.Equal("CR-B-009", Assert.Single(additional.EnumerateArray()).GetString());
                Assert.All(rows.EnumerateArray().Where(row => row.GetProperty("kind").GetString() != "IncludeEntity"),
                    row => Assert.False(row.TryGetProperty("additionalChangeOrderIds", out _)));
            }

            foreach (var markdownPath in new[]
                     {
                         SchemaFiles.WritePlanMarkdown(directory.FullName, restoredPlan),
                         SchemaFiles.WriteChangeOrderBatchReadbackMarkdown(directory.FullName, readback)
                     })
            {
                var line = Assert.Single(File.ReadLines(markdownPath), row => row.Contains("IncludeEntity: account.", StringComparison.Ordinal));
                Assert.Contains("ChangeOrderId=CR-A-011", line, StringComparison.Ordinal);
                Assert.Contains("AdditionalChangeOrderIds=CR-B-009", line, StringComparison.Ordinal);
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>同一實體的兩份清冊重複要求相同欄位時拒絕合併，避免任意挑選來源掩蓋責任歸屬。</summary>
    [Fact]
    public void Create_RejectsOverlappingNonSharedOperations()
    {
        var source = LoadSources()[0];
        var second = source with { ChangeOrderId = "CR-B-099", WorkPackage = "G9-9" };
        var definitions = new[] { source, second };
        var snapshot = Snapshot(definitions, includePublisher: true);

        Assert.Throws<InvalidDataException>(() => SchemaChangeOrderBatch.Create(definitions, snapshot,
            DateTimeOffset.UnixEpoch, OrganizationCatalog.LoadDefault()));
    }

    /// <summary>測試組織以外的來源即使 schema 本身正確，也不能進入簡化合批路由。</summary>
    [Fact]
    public void Create_RejectsOrganizationsOutsideGoodshepherd20()
    {
        var source = LoadSources()[0];
        var definition = source with { Organization = "construction" };
        var snapshot = Snapshot([definition], includePublisher: true) with { Organization = "construction" };

        Assert.Throws<InvalidDataException>(() => SchemaChangeOrderBatch.Create([definition, LoadSources()[1]], snapshot,
            DateTimeOffset.UnixEpoch, OrganizationCatalog.LoadDefault()));
    }

    /// <summary>從 repo 固定位置載入互不重疊的兩張現行變更單清冊。</summary>
    private static SchemaDefinition[] LoadSources()
    {
        var root = DeploymentCli.FindRepositoryRoot();
        return SourceSchemaFiles
            .Select(file => SchemaFiles.LoadChangeOrder(Path.Combine(root, "d365", "schema", file)))
            .ToArray();
    }

    /// <summary>投影兩張清冊的所有欄位與鍵，保留原本目標和發行者，利用根元件包含子元件的正式規則驗證完整讀回。</summary>
    internal static SchemaSnapshot Published(SchemaDefinition[] definitions, SchemaSnapshot before, string keyStatus)
    {
        var entities = definitions.SelectMany(definition => definition.Entities).Select(table =>
        {
            var fields = table.Fields.Select(field => new SchemaFieldState(Guid.NewGuid(), field.LogicalName,
                field.Type, field.MaxLength == 0 ? null : field.MaxLength, field.Required ? "ApplicationRequired" : "None",
                field.Secured, field.Type == "lookup" ? [field.Target] : [], field.Behavior, field.Format,
                field.Options.Select(option => option.Value).ToArray(), false, table.Audit || field.RequiresAudit)
            {
                ChoiceIsGlobal = field.Type == "choice" ? false : null,
                Minimum = field.Minimum,
                Maximum = field.Maximum
            }).ToArray();
            var keys = table.Keys.Select(key => new SchemaKeyState(Guid.NewGuid(), key.LogicalName, key.Attributes, keyStatus)).ToArray();
            return new SchemaEntityState(Guid.NewGuid(), table.LogicalName, table.LogicalName + "id", table.PrimaryName,
                table.OwnershipType!, table.Audit, table.OptimisticConcurrency ?? true, false, fields, keys);
        }).ToArray();
        return before with
        {
            Entities = [.. before.Entities, .. entities],
            Components = entities.Select(table => new SchemaComponentState(Guid.NewGuid(), 1, table.Id) { RootBehavior = 0 }).ToArray()
        };
    }

    /// <summary>以隔離的合成 GUID 表示測試替身已核對所有雙端關聯；不作為真實 D365 的證據。</summary>
    private static Dictionary<(string Entity, string Name), Guid?> PublishedRelationships(SchemaDefinition[] definitions) =>
        definitions.SelectMany(source => source.Entities.SelectMany(table => table.Fields.Where(field => field.Type == "lookup")
            .Select(field => (Entity: table.LogicalName, Name: field.LogicalName))))
        .ToDictionary(field => field, _ => (Guid?)Guid.NewGuid());

    /// <summary>建立離線 snapshot；不加入任何業務表列，只補清冊查閱目標及測試 solution/publisher metadata。</summary>
    internal static SchemaSnapshot Snapshot(SchemaDefinition[] definitions, bool includePublisher)
    {
        var first = definitions[0];
        var publisherId = Guid.NewGuid();
        var targetNames = definitions.SelectMany(definition => definition.Entities)
            .SelectMany(entity => entity.Fields).Where(field => field.Type == "lookup")
            .Select(field => field.Target).Distinct(StringComparer.Ordinal);
        return new SchemaSnapshot
        {
            Organization = first.Organization!,
            OrganizationId = first.OrganizationId!.Value,
            LanguageCode = 1028,
            Entities = targetNames.Select(target => new SchemaEntityState(Guid.NewGuid(), target, target + "id", "new_name",
                "UserOwned", true, true, false, [], [])).ToArray(),
            Publishers = includePublisher ? [new(publisherId, first.Publisher, first.Prefix)] : [],
            Solutions = includePublisher ? [new(Guid.NewGuid(), first.Solution, false, publisherId)] : []
        };
    }
}
