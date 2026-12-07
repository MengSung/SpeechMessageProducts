/*
 * 檔案整體說明
 *
 * 目的與定位：以完整合成 SDK 重播 G3-0 第 11 階段部署引擎，核對同一批 22 表及六份檢視、
 * 建立後原生成員基線、實際 DateOnly 建立參數和只定向發布。所有依賴為本機測試替身。
 * 主要流程：先建立只含 G1 查閱目標和 G2 鍵狀態的操作內快照，再由正式規劃器與引擎產生及套用。
 * 故障注入在最後發布比較時修改新欄摘要，或增加未知原生 UI。預期保存寫前證據並拒絕 PublishXml。
 * 隔離與生命週期：每案只擁有一個隔離的暫存目錄和兩個同步替身，無 D365、網路、秘密或業務資料。
 * 另以原 plan 和前基線驗取樣 CLI 的固定兩步；續作另讀八份實測唯讀原件，將寫入證據限定於暫存副本。
 * 注入原證據微改、無法解釋的 DateOnly wire、舊操作重跑與完整規劃的當前來源漂移，確認不作誤寫。
 * 實測日期欄另以十六份封存檔驗 39 個 null 補值及 29 個子節點，未知值與其他欄拒絕。
 * DateOnly 發布守門重播兩來源的完整欄位原子樹，注入 OData 語意漂移，驗證不得被補值吸收。
 * 固定參照匯出以合成 SDK 記錄 16 次完整讀取，注入異組織和工作來源漂移，核對零寫入與收據 SHA。
 * 當輪唯讀測試以封存純值驗兩來源與 UI 漂移；異組織的合成連線須立即釋放。
 * 續作命令另驗核准方案位元組變更會在借鎖或連線前停止。原件重播核對尚未驗證形狀拒絕進入套用，送出標記不得覆寫。
 * 驗收結束先清回呼及純值再清除本案目錄。正向回歸只證明協議與同形輸入，真實伺服器預設仍須實機證據。
 */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessage.Dynamics.Deployment.Tests.Live.Gs2;
using SpeechMessage.Dynamics.Deployment.Tests.Ui;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>重播 G3-0 結構套用主流程和發布護欄，完全使用模擬 D365 回應。</summary>
public sealed class G3Phase11DeploymentTests
{
    /// <summary>驗完整套用與發布讀回。注入兩種不可預期改動時，第一個 PublishXml 也不能發出。</summary>
    /// <param name="fault">此測試案要注入的發布前漂移。</param>
    [Theory]
    [InlineData("none")]
    [InlineData("wire-label")]
    [InlineData("foreign-ui")]
    public void G3_Apply_Uses_Complete_Baselines_And_Stops_On_Drift(string fault)
    {
        using var fixture = new Fixture();
        var plan = fixture.Engine.Plan(fixture.Definition, default);
        Assert.Equal(22, plan.Operations.Count(operation => operation.Kind == "CreateEntity"));
        Assert.Equal(6, plan.Ui!.Views.Count);
        if (fault == "foreign-ui") fixture.Service.AddLateNativeForm = true;
        if (fault == "wire-label") fixture.Service.OnFullMetadataRead = (table, _) =>
        {
            if (table.LogicalName == "new_serviceslot" && table.Attributes.Length > 2)
                table.Attributes.Single(field => field.LogicalName == "new_currentrank").DisplayName =
                    new Label("未核准標籤", 1028);
        };

        if (fault != "none")
        {
            Assert.Throws<InvalidDataException>(() => fixture.Engine.Apply(plan, fixture.Definition, default));
            Assert.Empty(fixture.Service.LastPublishXml);
            Assert.Equal(20, fixture.Metadata.KeyCreates);
            Assert.True(fixture.Service.ViewCreates > 0);
            Assert.True(File.Exists(Path.Combine(fixture.Root, "before-ui-metadata-baseline.json")));
            return;
        }

        var result = fixture.Engine.Apply(plan, fixture.Definition, default);
        Assert.Empty(result.Operations);
        Assert.Empty(result.PendingKeys);
        Assert.Equal(0, result.Ui!.Changes);
        Assert.Equal(9, fixture.Metadata.DateOnlyCreates);
        Assert.Equal(20, fixture.Metadata.KeyCreates);
        Assert.Equal(6, fixture.Service.ViewCreates);
        var published = XElement.Parse(fixture.Service.LastPublishXml).Descendants("entity").Select(node => node.Value).ToArray();
        Assert.Equal(26, published.Length);
        Assert.All(fixture.Definition.Entities, table => Assert.Contains(table.LogicalName, published));
        string[] lookupTargets = ["account", "contact", "list", "new_approval"];
        Assert.All(lookupTargets, table => Assert.Contains(table, published));
        Assert.DoesNotContain("new_caretask", published);
        var slot = Assert.Single(fixture.Metadata.Entities, entity => entity.LogicalName == "new_serviceslot");
        Assert.True(slot.IsOptimisticConcurrencyEnabled);
        Assert.Empty(fixture.Engine.Verify(fixture.Definition, default).Operations);
        var before = SchemaFiles.ReadBeforeSnapshot(Path.Combine(fixture.Root, "before-metadata.json"));
        var after = SchemaFiles.ReadBeforeSnapshot(Path.Combine(fixture.Root, "after-metadata.json"));
        G3ReadbackTests.RequireExpectedMetadataDelta(before, after, fixture.Definition);

        var accountId = before.Entities.Single(entity => entity.LogicalName == "account").Id;
        var foreignField = new SchemaFieldState(Guid.NewGuid(), "new_outside_g3", "string", 100, "None", false, [], "", "", [], false);
        var extraOldField = after with
        {
            Entities = after.Entities.Select(entity => entity.Id == accountId ?
                entity with { Fields = [.. entity.Fields, foreignField] } : entity).ToArray()
        };
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => G3ReadbackTests.RequireExpectedMetadataDelta(before, extraOldField, fixture.Definition));
    }

    /// <summary>用同一合成套用的輸出作讀回，僅允許已驗樣本表保留原 ID 並補四欄，注入額外欄位即拒絕。</summary>
    [Fact]
    public void G3_Continuation_Readback_Preserves_The_Sample_Identity_And_Rejects_Extra_Columns()
    {
        using var fixture = new Fixture();
        var plan = fixture.Engine.Plan(fixture.Definition, default);
        _ = fixture.Engine.Apply(plan, fixture.Definition, default);
        var before = SchemaFiles.ReadBeforeSnapshot(Path.Combine(fixture.Root, "before-metadata.json"));
        var after = SchemaFiles.ReadBeforeSnapshot(Path.Combine(fixture.Root, "after-metadata.json"));
        var table = Assert.Single(after.Entities, entity => entity.LogicalName == "new_blockeddate");
        var addedNames = new[] { "new_tenantid", "new_contactid", "new_enddate", "new_reason" };
        var sample = table with { Fields = table.Fields.Where(field => !addedNames.Contains(field.LogicalName)).ToArray() };
        var continuationBefore = before with { Entities = [.. before.Entities, sample] };

        G3ReadbackTests.RequireExpectedMetadataDelta(continuationBefore, after, fixture.Definition, sample.Id);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            G3ReadbackTests.RequireExpectedMetadataDelta(continuationBefore, after, fixture.Definition, Guid.NewGuid()));
        var extra = table.Fields.Single(field => field.LogicalName == "new_reason") with
        {
            LogicalName = "new_unapproved",
            Id = Guid.NewGuid()
        };
        var withExtra = after with
        {
            Entities = after.Entities.Select(entity => entity.Id == table.Id
                ? entity with { Fields = [.. entity.Fields, extra] } : entity).ToArray()
        };
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            G3ReadbackTests.RequireExpectedMetadataDelta(continuationBefore, withExtra, fixture.Definition, sample.Id));
    }

    /// <summary>計畫後發生任何既有正式欄位漂移時，即使本批沒有改舊表的計畫也要在首次寫入前拒絕。</summary>
    [Fact]
    public void G3_Apply_Rejects_A_Stale_Snapshot_Before_Any_Writes()
    {
        using var fixture = new Fixture();
        var plan = fixture.Engine.Plan(fixture.Definition, default);
        var account = Assert.Single(fixture.Metadata.Entities, entity => entity.LogicalName == "account");
        Assert.IsType<StringAttributeMetadata>(account.Attributes[0]).MaxLength++;
        Assert.Throws<InvalidDataException>(() => fixture.Engine.Apply(plan, fixture.Definition, default));
        Assert.Equal(0, fixture.Metadata.WriteCount);
        Assert.Equal(0, fixture.Service.UiWrites);
        Assert.False(File.Exists(Path.Combine(fixture.Root, "before-metadata.json")));
    }

    /// <summary>真正 CLI 用原 plan／before 產生兩筆唯讀取樣收據；沒有連線或套用完整 G3。</summary>
    [Fact]
    public void G3_Sampling_Dry_Plan_Uses_Only_The_Approved_Table_And_Date()
    {
        using var fixture = new Fixture();
        var organizationRoot = Path.Combine(fixture.Root, "goodshepherd20");
        var plan = fixture.Engine.Plan(fixture.Definition, default);
        var before = SchemaMetadata.Read(fixture.Service, OrganizationCatalog.LoadDefault().GetTest("goodshepherd20"), default);
        var planPath = SchemaFiles.WriteNew(organizationRoot, "phase11-plan.json", plan);
        var beforePath = SchemaFiles.WriteNew(organizationRoot, "metadata-before.json", before);
        using var output = new StringWriter();
        var diagnostics = new List<Exception>();
        var connector = new ForbiddenConnector();
        var result = DeploymentCli.Run(
            ["plan", "--org", "goodshepherd20", "--phase", "11-dateonly-sampling", "--plan", planPath, "--before", beforePath],
            connector, output, diagnostics.Add, artifactRoot: fixture.Root);

        Assert.Equal(0, result);
        Assert.Empty(diagnostics);
        Assert.Equal(0, connector.ConnectionAttempts);
        Assert.Equal(0, fixture.Metadata.WriteCount);
        var receiptPath = Assert.Single(Directory.GetFiles(organizationRoot, "g3-sampling-plan.json", SearchOption.AllDirectories));
        using var receipt = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(receiptPath));
        var data = receipt.RootElement;
        Assert.Equal(plan.Sha256, data.GetProperty("planSha256").GetString());
        Assert.Equal("DateOnly", data.GetProperty("behavior").GetString());
        Assert.Equal("DateOnly", data.GetProperty("format").GetString());
        Assert.Collection(data.GetProperty("operations").EnumerateArray(),
            table =>
            {
                Assert.Equal("CreateEntity", table.GetProperty("kind").GetString());
                Assert.Equal("new_blockeddate", table.GetProperty("entity").GetString());
                Assert.Equal("new_name", table.GetProperty("name").GetString());
            },
            column =>
            {
                Assert.Equal("CreateAttribute", column.GetProperty("kind").GetString());
                Assert.Equal("new_blockeddate", column.GetProperty("entity").GetString());
                Assert.Equal("new_startdate", column.GetProperty("name").GetString());
            });

        var changedDigest = new string(plan.Sha256[0] == 'A' ? 'B' : 'A', 64);
        Assert.Equal(2, DeploymentCli.Run(
            ["apply", "--org", "goodshepherd20", "--phase", "11-dateonly-sampling", "--plan", planPath,
                "--before", beforePath, "--plan-sha256", changedDigest],
            connector, output, diagnostics.Add, artifactRoot: fixture.Root));
        Assert.Empty(diagnostics);
        Assert.Equal(0, connector.ConnectionAttempts);
    }

    /// <summary>不允許用其他組織、一般 apply 或沒有外部審核雜湊的參數到達取樣 SDK。</summary>
    [Theory]
    [InlineData("construction", "plan", "11-dateonly-sampling")]
    [InlineData("goodshepherd20", "apply", "11-dateonly-sampling")]
    [InlineData("goodshepherd20", "apply", "11")]
    public void G3_Sampling_Route_Rejects_Unapproved_Parameters(string organization, string command, string phase)
    {
        using var fixture = new Fixture();
        using var output = new StringWriter();
        var connector = new ForbiddenConnector();
        Assert.Equal(2, DeploymentCli.Run([command, "--org", organization, "--phase", phase, "--plan", "unexpected.json"],
            connector, output, _ => { }, artifactRoot: fixture.Root));
        Assert.Equal(0, connector.ConnectionAttempts);
    }

    /// <summary>
    /// 真 SDK 轉接器走單租約兩步。合成已發佈來源可保留原欄，工作來源含正式新欄；既有 UI／關聯漂移則零寫入。
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("relationship")]
    [InlineData("ui")]
    public void G3_Sampling_Adapter_Captures_Two_Sources_Or_Stops_Before_Writes(string? drift)
    {
        using var fixture = new Fixture();
        var sdk = new SamplingService(fixture);
        foreach (var entity in fixture.Metadata.Entities.Where(entity => G3ProductPhase.IsExistingTarget(entity.LogicalName)))
            SamplingService.CompletePrimaryId(entity);
        if (drift == "relationship")
        {
            fixture.Service.OnFullMetadataRead = (entity, unpublished) =>
            {
                if (entity.LogicalName == "account" && unpublished)
                    SchemaMetadataTests.MetadataService.SetResponse(entity, "OneToManyRelationships",
                        new[] { new OneToManyRelationshipMetadata { MetadataId = Guid.NewGuid(), SchemaName = "unapproved" } });
            };
        }
        if (drift == "ui")
        {
            fixture.Service.PendingForms.Add(new Entity("systemform", Guid.NewGuid())
            {
                ["objecttypecode"] = "account", ["name"] = "Pending outside sample", ["type"] = new OptionSetValue(2),
                ["formactivationstate"] = new OptionSetValue(1), ["ismanaged"] = false, ["formxml"] = "<form />"
            });
        }
        var plan = fixture.Engine.Plan(fixture.Definition, default);
        var root = DeploymentCli.FindRepositoryRoot();
        var target = OrganizationCatalog.LoadDefault().GetTest("goodshepherd20");
        var organizationRoot = Path.Combine(fixture.Root, target.Name);
        var shared = Path.Combine(fixture.Root, "shared");
        var receipt = Path.Combine(shared, "g3-dateonly-sampling-goodshepherd20");
        // 舊合成 Store 有自己的寫前檔名斷言。實際取樣的表及欄標記另在 SamplingService 檢查。
        _ = SchemaFiles.WriteNew(fixture.Root, "before-metadata.json", new { Synthetic = true });
        sdk.ReceiptRoot = receipt;

        var released = 0;
        G3SamplingExecution.Completion Run() => G3SamplingExecution.ExecuteSample(root, organizationRoot, shared,
            TimeSpan.FromSeconds(1), Guid.NewGuid(), plan,
            () => G3SamplingSdk.CreateTransport(sdk, target, root, plan, () => released++), default);
        if (drift is not null)
        {
            Assert.Throws<InvalidDataException>(() => Run());
            Assert.Equal(0, fixture.Metadata.WriteCount);
            Assert.False(File.Exists(Path.Combine(receipt, "table-in-flight.json")));
        }
        else
        {
            var completed = Run();
            var column = Assert.Single(completed.AfterColumn!.Working.Metadata.Entities
                .Single(entity => entity.LogicalName == "new_blockeddate").Fields, field => field.LogicalName == "new_startdate");
            Assert.Equal(completed.Journal.Column!.Id, column.Id);
            Assert.Equal("DateOnly", column.Behavior);
            Assert.Equal("DateOnly", column.Format);
            Assert.Equal(2, fixture.Metadata.WriteCount);
            Assert.Equal(1, fixture.Metadata.DateOnlyCreates);
            Assert.DoesNotContain(completed.AfterColumn.Published.Metadata.Entities.Single(entity => entity.LogicalName == "new_blockeddate").Fields,
                field => field.Id == column.Id);
            Assert.Equal("new_startdate", completed.AfterColumn.Working.Wire.Values[
                $"new_blockeddate.Attributes[id:{column.Id:D}].LogicalName"].Value);
            Assert.Equal(["CreateEntity", "CreateAttribute"], sdk.Sends);
            Assert.Empty(fixture.Service.LastPublishXml);
        }
        Assert.Equal(1, released);
    }

    /// <summary>已發布 phase 10 缺件時，在取樣 full wire／寫入前停止並歸還 SDK。</summary>
    [Fact]
    public void G3_Sampling_Sdk_Rejects_Incomplete_Published_Phase10()
    {
        using var fixture = new Fixture();
        var plan = fixture.Engine.Plan(fixture.Definition, default);
        var catalog = OrganizationCatalog.LoadDefault();
        var target = catalog.GetTest("goodshepherd20");
        var connector = new SingleServiceConnector(fixture.Service);

        Assert.Throws<InvalidDataException>(() => G3SamplingSdk.Open(connector, target, catalog,
            DeploymentCli.FindRepositoryRoot(), fixture.Root, plan, plan.OrganizationId, default));
        Assert.Equal(1, connector.Releases);
        Assert.Equal(0, fixture.Metadata.WriteCount);
        Assert.Empty(fixture.Service.FullMetadataReads);
    }

    /// <summary>拒絕其他包持有的或已超過上限的環境鎖。有效借用不接管鎖檔的刪除責任。</summary>
    [Theory]
    [InlineData("C", "G3-0", "19:00", true)]
    [InlineData("B", "G3-0", "19:00", false)]
    [InlineData("C", "G4-0", "19:00", false)]
    [InlineData("C", "G3-0", "18:15", false)]
    public void G3_Sampling_Requires_The_Exact_Active_Environment_Lock(string lane, string package, string started, bool valid)
    {
        using var fixture = new Fixture();
        Directory.CreateDirectory(fixture.Root);
        var lockPath = Path.Combine(fixture.Root, "test-env-d365.lock");
        File.WriteAllText(lockPath, $"lane={lane} wp={package} start=2026-12-06 {started} purpose=DateOnlySampling\r\n");
        var now = new DateTimeOffset(2026, 12, 6, 19, 5, 0, TimeSpan.FromHours(8));
        if (!valid)
            Assert.Throws<InvalidDataException>(() => G3SamplingSdk.BorrowEnvironmentLock(fixture.Root, now, out _));
        else
        {
            using var lease = G3SamplingSdk.BorrowEnvironmentLock(fixture.Root, now, out var remaining);
            Assert.Equal(TimeSpan.FromMinutes(40), remaining);
            Assert.Throws<IOException>(() =>
            {
                using var unexpected = File.Open(lockPath, FileMode.Open, FileAccess.Write);
            });
        }
        Assert.True(File.Exists(lockPath));
    }

    /// <summary>phase 11 剩餘新增使用專屬工作包鎖用途，不能借用或冒用 DateOnly 取樣鎖。</summary>
    [Fact]
    public void G3_Continuation_Requires_Its_Exact_Environment_Lock_Purpose()
    {
        using var fixture = new Fixture();
        Directory.CreateDirectory(fixture.Root);
        var lockPath = Path.Combine(fixture.Root, "test-env-d365.lock");
        File.WriteAllText(lockPath,
            "lane=C wp=G3-0 start=2026-12-07 00:15 purpose=Phase11Continuation\r\n");
        var now = new DateTimeOffset(2026, 12, 7, 0, 20, 0, TimeSpan.FromHours(8));

        using var lease = G3SamplingSdk.BorrowEnvironmentLock(fixture.Root, now, out var remaining,
            purpose: "Phase11Continuation");

        Assert.Equal(TimeSpan.FromMinutes(40), remaining);
        Assert.Throws<InvalidDataException>(() =>
            G3SamplingSdk.BorrowEnvironmentLock(fixture.Root, now, out _, purpose: "DateOnlySampling"));
        Assert.True(File.Exists(lockPath));
    }

    /// <summary>單次合成 SDK 租約；唯讀失敗收回資源，無網路、背景工作或跨案例狀態。</summary>
    private sealed class SingleServiceConnector(IOrganizationService service) : IOrganizationConnector
    {
        /// <summary>當案歸還計數。</summary>
        internal int Releases { get; private set; }

        /// <summary>為固定測試複本回傳可追蹤的唯一合成租約。</summary>
        public OrganizationLease Connect(string organization)
        {
            Assert.Equal("goodshepherd20", organization);
            return new(service, () => Releases++);
        }
    }

    /// <summary>
    /// 獨占合成 SDK 伺服器的取樣差異層。保留已發布取樣表的加日期欄前完整快照，
    /// 並確保兩次建立在各自持久標記完成後才到原 Store；沒有寫回任何外部系統。
    /// </summary>
    private sealed class SamplingService(Fixture fixture) : IOrganizationService
    {
        private EntityMetadata? publishedTable;

        /// <summary>測試獨有的暫存收據根。</summary>
        internal string? ReceiptRoot { get; set; }

        /// <summary>本案已進入合成寫入的固定動詞。</summary>
        internal List<string> Sends { get; } = new();

        /// <summary>
        /// 回應前提供正式 ID、反映已發布與工作來源的獨立差異。合成主 ID 欄補齊原 Store 的簡化盤點。
        /// </summary>
        public OrganizationResponse Execute(OrganizationRequest request)
        {
            if (request is CreateEntityRequest)
            {
                Assert.True(File.Exists(Path.Combine(ReceiptRoot!, "table-in-flight.json")));
                Sends.Add(request.RequestName);
                var response = fixture.Service.Execute(request);
                var table = fixture.Metadata.Entities.Single(entity => entity.LogicalName == "new_blockeddate");
                CompletePrimaryId(table);
                publishedTable = ((RetrieveEntityResponse)fixture.Service.Execute(new RetrieveEntityRequest
                {
                    LogicalName = "new_blockeddate", EntityFilters = EntityFilters.All, RetrieveAsIfPublished = false
                })).EntityMetadata;
                return response;
            }
            if (request is CreateAttributeRequest)
            {
                Assert.True(File.Exists(Path.Combine(ReceiptRoot!, "table-checkpoint.json")));
                Assert.True(File.Exists(Path.Combine(ReceiptRoot!, "column-in-flight.json")));
                Sends.Add(request.RequestName);
                return fixture.Service.Execute(request);
            }
            if (publishedTable is not null && request is RetrieveEntityRequest
                { LogicalName: "new_blockeddate", RetrieveAsIfPublished: false, EntityFilters: EntityFilters.All })
                return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = publishedTable } };

            var result = fixture.Service.Execute(request);
            if (publishedTable is not null && request is RetrieveAllEntitiesRequest { RetrieveAsIfPublished: false } &&
                result is RetrieveAllEntitiesResponse all)
                all.Results["EntityMetadata"] = all.EntityMetadata
                    .Select(entity => entity.LogicalName == "new_blockeddate" ? publishedTable : entity).ToArray();
            return result;
        }

        /// <summary>讓兩種合成 SDK 讀取都帶相同的正式主 ID 欄位。</summary>
        internal static void CompletePrimaryId(EntityMetadata entity) =>
            SchemaMetadataTests.MetadataService.SetResponse(entity, "Attributes",
                entity.Attributes.Append(new UniqueIdentifierAttributeMetadata
                {
                    MetadataId = Guid.NewGuid(), LogicalName = entity.PrimaryIdAttribute
                }).ToArray());

        /// <summary>沿用原合成中繼資料唯讀。</summary>
        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet) => fixture.Service.Retrieve(entityName, id, columnSet);

        /// <summary>沿用原合成 UI 兩來源去識別投影與分頁。</summary>
        public EntityCollection RetrieveMultiple(QueryBase query) => fixture.Service.RetrieveMultiple(query);

        /// <summary>取樣不得作資料列建立。</summary>
        public Guid Create(Entity entity) => throw new NotSupportedException();

        /// <summary>取樣不得修改已存在資料列。</summary>
        public void Update(Entity entity) => throw new NotSupportedException();

        /// <summary>取樣不得刪除資料列或部分完成元件。</summary>
        public void Delete(string entityName, Guid id) => throw new NotSupportedException();

        /// <summary>取樣不得寫入核定範圍以外的關聯。</summary>
        public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) =>
            throw new NotSupportedException();

        /// <summary>取樣不得移除現存關聯。</summary>
        public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) =>
            throw new NotSupportedException();
    }

    /// <summary>重播當時精確八份原建表原件，確認復原核定仍只涵蓋原父表的一個指定日期欄。</summary>
    [G3RemainingPlanEvidenceFact]
    public void G3_Recovery_Archive_Replays_The_Exactly_Approved_Native_Changes()
    {
        var root = DeploymentCli.FindRepositoryRoot();
        var archive = Environment.GetEnvironmentVariable("GS2_G3_REMAINING_TEST_ARCHIVE")!;
        var approved = G3SamplingRecovery.ReadApproval(root, archive, default);

        Assert.Equal(new Guid("cc628228-6bf1-f111-8cd3-00155d007916"), approved.ObservedTable.Published.Metadata.Entities
            .Single(item => item.LogicalName == "new_blockeddate").Id);
        Assert.Equal("new_startdate", approved.Selection.Field.LogicalName);
    }

    /// <summary>將另行提供的原建表封存副本複製到測試獨有目錄，合成 SDK 僅收到一次原欄寫入，重送與不同投影均拒絕。</summary>
    [G3RemainingPlanEvidenceFact]
    public void G3_Recovery_Uses_Official_Parent_And_Preserves_All_Readbacks_Before_Write_Or_Replay()
    {
        using var fixture = new Fixture();
        var shared = Path.Combine(fixture.Root, "shared");
        var original = Path.Combine(shared, G3SamplingRecovery.SourceDirectory);
        Directory.CreateDirectory(original);
        var authority = Environment.GetEnvironmentVariable("GS2_G3_REMAINING_TEST_ARCHIVE")!;
        foreach (var file in Directory.GetFiles(authority))
            File.Copy(file, Path.Combine(original, Path.GetFileName(file)));
        var root = DeploymentCli.FindRepositoryRoot();
        var receipt = Path.Combine(original, G3SamplingRecovery.ReceiptDirectory);
        var originalResponseFile = Path.Combine(original, "table-response.json");
        var responseBytes = File.ReadAllBytes(originalResponseFile);
        File.AppendAllText(originalResponseFile, " ");
        Assert.Throws<InvalidDataException>(() => G3SamplingRecovery.ReadApproval(root, original, default));
        File.WriteAllBytes(originalResponseFile, responseBytes);

        var calls = 0;
        var releases = 0;
        var opened = 0;
        var fieldId = new Guid("29557813-5344-4bdc-b7c2-8640d2578b3c");
        var ui = new UiViewScope(Guid.Empty, "", Guid.Empty, [], [], []);
        string Run() => G3SamplingExecution.ExecuteRecovery(root, Path.Combine(fixture.Root, "goodshepherd20"), shared,
            TimeSpan.Zero, approval =>
            {
                opened++;
                var ready = approval.ObservedTable;
                var column = SynthesizedRecoveryColumn(approval, fieldId, unexpectedWire: false);
                var unknown = SynthesizedRecoveryColumn(approval, fieldId, unexpectedWire: true);
                Assert.Throws<InvalidDataException>(() => G3SamplingRecovery.VerifyColumn(root, approval, unknown, fieldId, default));
                var mutated = ready.Working with { Metadata = ready.Working.Metadata with { Version = "9.1.1" } };
                Assert.Throws<InvalidDataException>(() => G3SamplingRecovery.RequireCurrent(ready with { Working = mutated }, default));
                return new(_ =>
                {
                    if (calls == 0) return ready;
                    Assert.True(File.Exists(Path.Combine(receipt, "column-response.json")));
                    return column;
                }, (request, parentId, _) =>
                {
                    Assert.Equal(new Guid("cc628228-6bf1-f111-8cd3-00155d007916"), parentId);
                    var date = Assert.IsType<DateTimeAttributeMetadata>(Assert.IsType<CreateAttributeRequest>(request).Attribute);
                    Assert.Equal("new_startdate", date.SchemaName);
                    Assert.Equal("DateOnly", date.DateTimeBehavior.Value);
                    Assert.Equal(DateTimeFormat.DateOnly, date.Format);
                    Assert.True(File.Exists(Path.Combine(receipt, "before-column-published.json")));
                    Assert.True(File.Exists(Path.Combine(receipt, "before-column-working.json")));
                    Assert.True(File.Exists(Path.Combine(receipt, "before-column-ui.json")));
                    Assert.True(File.Exists(Path.Combine(receipt, "column-in-flight.json")));
                    calls++;
                    return new CreateAttributeResponse { Results = { ["AttributeId"] = fieldId } };
                }, () => releases++, captureUi: _ => ui);
            }, default);

        Assert.Equal(64, Run().Length);
        Assert.Throws<InvalidDataException>(() => Run());
        Assert.Equal(1, opened);
        Assert.Equal(1, calls);
        Assert.Equal(1, releases);
        Assert.Equal(responseBytes, File.ReadAllBytes(originalResponseFile));
        foreach (var file in new[] { "column-published.json", "column-working.json", "column-ui.json", "column-checkpoint.json" })
            Assert.True(File.Exists(Path.Combine(receipt, file)));
    }

    /// <summary>在本案合成 SDK 的工作來源回傳核定新欄；可注入額外屬性驗未知 wire 不會產生完成收據。</summary>
    private static G3SamplingContinuation.Readback SynthesizedRecoveryColumn(G3SamplingRecovery.Approved approval,
        Guid fieldId, bool unexpectedWire)
    {
        const string tableName = "new_blockeddate";
        const string fields = tableName + ".Attributes";
        var readback = approval.ObservedTable;
        var snapshot = readback.Working.Metadata;
        var wire = new Dictionary<string, UiMetadataPublicationGuard.Scalar>(readback.Working.Wire.Values, StringComparer.Ordinal);
        var selected = approval.Selection;
        var delta = new UiMetadataPublicationGuard.SchemaDelta();
        delta.Add(delta.CaptureAttribute(tableName, SchemaDeploymentEngine.Attribute(selected.Field, true, selected.LanguageCode), default),
            fieldId);
        var fieldRoot = fields + "[id:" + fieldId.ToString("D") + "]";
        foreach (var pair in delta.Additions.Single().Values) wire.Add(fieldRoot + pair.Key, pair.Value);
        if (unexpectedWire) wire[fieldRoot + ".EntityLogicalName"] = new("System.String", tableName);
        var sample = snapshot.Entities.Single(row => row.LogicalName == tableName);
        var field = new SchemaFieldState(fieldId, "new_startdate", "datetime", null, "ApplicationRequired", false,
            [], "DateOnly", "DateOnly", [], false, true);
        wire[fields] = new("Collection", sample.Fields.Count + 1);
        var schema = snapshot with
        {
            Entities = snapshot.Entities.Select(row => row.LogicalName == tableName
                ? row with { Fields = row.Fields.Append(field).OrderBy(item => item.LogicalName, StringComparer.Ordinal).ToArray() }
                : row).ToArray()
        };
        return new(readback.Published, new(schema, new(wire)));
    }

    /// <summary>原實測建表快照加合成日期欄，重播補完後只移除兩筆已完成新增與三筆已有方案成員。</summary>
    [G3RemainingPlanEvidenceFact]
    public void G3_Remaining_Plan_Requires_Original_Receipt_And_Leaves_Missing_Work_Open()
    {
        var root = DeploymentCli.FindRepositoryRoot();
        var archived = Environment.GetEnvironmentVariable("GS2_G3_REMAINING_TEST_ARCHIVE")!;
        var approval = G3SamplingRecovery.ReadApproval(root, archived, default);
        var fieldId = new Guid("e3c26403-c6f8-4e54-99f6-e480c3e1dd6d");
        var after = SynthesizedRecoveryColumn(approval, fieldId, unexpectedWire: false);
        var journal = G3SamplingRecovery.VerifyColumn(root, approval, after, fieldId, default);
        var digest = SchemaFiles.HashValue(journal);
        var now = DateTimeOffset.UnixEpoch;

        var candidate = SchemaPlanner.CreateG3Remaining(root, approval, journal, digest, after, after, now, default);
        var changed = candidate.MetadataPlan.Operations;
        Assert.Equal(376, approval.Plan.Operations.Count);
        Assert.Equal(371, changed.Count);
        Assert.Equal(21, changed.Count(item => item.Kind == "CreateEntity"));
        Assert.Equal(20, changed.Count(item => item.Kind == "CreateKey"));
        Assert.Equal(6, candidate.PendingViews.Count);
        Assert.Empty(candidate.MetadataPlan.PendingKeys);
        Assert.Null(candidate.MetadataPlan.Ui);
        Assert.Equal(fieldId, candidate.SampleColumnId);
        Assert.False(candidate.PublishedContainsSampleColumn);
        Assert.Collection(changed.Where(item => item.Entity == "new_blockeddate" && item.Kind.StartsWith("Create", StringComparison.Ordinal)),
            end => Assert.Equal(("CreateAttribute", "new_enddate"), (end.Kind, end.Name)),
            reason => Assert.Equal(("CreateAttribute", "new_reason"), (reason.Kind, reason.Name)),
            tenant => Assert.Equal(("CreateLookup", "new_tenantid"), (tenant.Kind, tenant.Name)),
            contact => Assert.Equal(("CreateLookup", "new_contactid"), (contact.Kind, contact.Name)));
        Assert.Throws<InvalidDataException>(() => SchemaPlanner.ValidatePlan(candidate.MetadataPlan,
            SchemaFiles.LoadG3ProductPhase(root), after.Working.Metadata));

        var wrong = new string('0', 64);
        Assert.Throws<InvalidDataException>(() => SchemaPlanner.CreateG3Remaining(root, approval, journal, wrong, after, after, now, default));
        var wrongDateId = journal with { Column = journal.Column! with { Id = Guid.NewGuid() } };
        Assert.Throws<InvalidDataException>(() => SchemaPlanner.CreateG3Remaining(root, approval, wrongDateId,
            SchemaFiles.HashValue(wrongDateId), after, after, now, default));
        var differentPublication = after with { Published = after.Working };
        Assert.Throws<InvalidDataException>(() => SchemaPlanner.CreateG3Remaining(root, approval, journal, digest,
            after, differentPublication, now, default));
        var outside = after.Working.Metadata.Entities.Single(item => item.LogicalName == "account");
        var extra = after.Working with { Metadata = after.Working.Metadata with { Entities =
            [.. after.Working.Metadata.Entities, outside with { Id = Guid.NewGuid(), LogicalName = "new_calendarevent" }] } };
        Assert.Throws<InvalidDataException>(() => SchemaPlanner.CreateG3Remaining(root, approval, journal, digest,
            after, after with { Working = extra }, now, default));
        var uncertain = SynthesizedRecoveryColumn(approval, fieldId, unexpectedWire: true);
        Assert.Throws<InvalidDataException>(() => SchemaPlanner.CreateG3Remaining(root, approval, journal, digest,
            uncertain, uncertain, now, default));
    }

    /// <summary>只讀正式日期欄和原始 UI 雙來源。其他正式 ID 或原送件顯式值有變即拒絕。</summary>
    [G3ObservedColumnFact]
    public void G3_Observed_Column_Replays_Formal_Evidence_Without_Completing_The_Write()
    {
        var root = DeploymentCli.FindRepositoryRoot();
        var archive = Environment.GetEnvironmentVariable("GS2_G3_OBSERVED_COLUMN_ARCHIVE")!;
        var evidence = G3SamplingRecovery.ReadColumnObservation(root, archive, default);
        var plan = SchemaPlanner.CreateG3ObservedRemaining(root, archive, DateTimeOffset.UnixEpoch, default);
        Assert.Equal(new Guid("58b47917-6ef1-f111-8cd3-00155d007916"), plan.SampleColumnId);
        Assert.Equal(371, plan.MetadataPlan.Operations.Count);
        Assert.Equal(21, plan.MetadataPlan.Operations.Count(operation => operation.Kind == "CreateEntity"));
        Assert.Equal(20, plan.MetadataPlan.Operations.Count(operation => operation.Kind == "CreateKey"));
        Assert.Equal(6, plan.PendingViews.Count);
        Assert.False(plan.HasCompletedWriteCheckpoint);
        Assert.Equal(31, evidence.Identical);
        Assert.Equal(39, evidence.ServerFilled);
        Assert.Equal(29, evidence.ServerAdded);
        Assert.Equal("54468F2AE6F7D3FE6363EE64E4C033FF2A722477F2361B59ED25C40A0905ECEB", evidence.UiSha256);

        var sibling = evidence.Observed.Working.Wire.Values.ToDictionary();
        var fieldRoot = $"new_blockeddate.Attributes[id:{evidence.ColumnId:D}]";
        sibling[fieldRoot + ".SchemaName"] = new("System.String", "new_enddate");
        var tampered = evidence.Observed.Working with { Wire = new(sibling) };
        Assert.Throws<InvalidDataException>(() => G3SamplingRecovery.VerifyObservedProjection(evidence.Approval.Selection,
            evidence.Approval.ObservedTable, evidence.Observed with { Working = tampered }, evidence.ColumnId, default));
        Assert.Throws<InvalidDataException>(() => G3SamplingRecovery.VerifyObservedProjection(evidence.Approval.Selection,
            evidence.Approval.ObservedTable, evidence.Observed, Guid.NewGuid(), default));
        sibling[fieldRoot + ".SchemaName"] = new("System.String", "new_startdate");
        sibling[fieldRoot + ".IsSecured"] = new("System.Boolean", true);
        Assert.Throws<InvalidDataException>(() => G3SamplingRecovery.VerifyObservedProjection(evidence.Approval.Selection,
            evidence.Approval.ObservedTable, evidence.Observed with { Working = tampered }, evidence.ColumnId, default));
        sibling[fieldRoot + ".IsSecured"] = new("System.Boolean", false);
        sibling[fieldRoot + ".ColumnNumber"] = new("System.Int32", 35);
        var changedBoth = new G3SamplingContinuation.Readback(tampered, tampered);
        Assert.Throws<InvalidDataException>(() => G3SamplingRecovery.VerifyObservedProjection(evidence.Approval.Selection,
            evidence.Approval.ObservedTable, changedBoth, evidence.ColumnId, default));
    }

    /// <summary>
    /// 以固定封存 DateOnly 實測驗證欄位建立後的完整純值。有界讀回兩個來源，逐個路徑
    /// 比較補值結果，另注入非法 OData 語意變更。測試不借 SDK，所有重播字典只存活於本案。
    /// </summary>
    [G3ObservedColumnFact]
    public void G3_DateOnly_Publication_Guard_Replays_The_Exact_Observed_Wire()
    {
        var repository = DeploymentCli.FindRepositoryRoot();
        var archive = Environment.GetEnvironmentVariable("GS2_G3_OBSERVED_COLUMN_ARCHIVE")!;
        var evidence = G3SamplingRecovery.ReadColumnObservation(repository, archive, default);
        var definition = SchemaFiles.LoadG3ProductPhase(repository);
        var sample = evidence.Approval.Selection;
        var requested = SchemaDeploymentEngine.Attribute(sample.Field, sample.Entity.Audit, sample.LanguageCode);
        var delta = new UiMetadataPublicationGuard.SchemaDelta(g3Definition: definition);
        delta.Add(delta.CaptureAttribute(sample.Entity.LogicalName, requested, default), evidence.ColumnId);
        var addition = Assert.Single(delta.Additions) with { PriorColumnMaximum = 33 };
        var root = $"{addition.Entity}.Attributes[{addition.Identity}]";

        Assert.True(addition.IsG3WireReference);
        foreach (var source in new[] { evidence.Observed.Published, evidence.Observed.Working })
        {
            var expected = source.Wire.Values
                .Where(item => item.Key == root || item.Key.StartsWith(root + ".", StringComparison.Ordinal))
                .ToDictionary(item => item.Key[root.Length..], item => item.Value, StringComparer.Ordinal);
            var completed = NewPlannedComponentServerDefaults.Complete(addition, source.Wire.Values, root, default);
            Assert.Equal(expected.OrderBy(item => item.Key, StringComparer.Ordinal),
                completed.OrderBy(item => item.Key, StringComparer.Ordinal));
        }

        var drifted = evidence.Observed.Working.Wire.Values.ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal);
        drifted[root + ".IsValidODataAttribute"] = new("System.Boolean", true);
        var driftedCompletion = NewPlannedComponentServerDefaults.Complete(addition, drifted, root, default);
        Assert.Equal(new UiMetadataPublicationGuard.Scalar("System.Boolean", false), driftedCompletion[".IsValidODataAttribute"]);
        Assert.NotEqual(drifted[root + ".IsValidODataAttribute"], driftedCompletion[".IsValidODataAttribute"]);
    }

    /// <summary>部署工具主路由只讀固定的十六份本機原件，輸出正式計畫和未完成標記，毋須 Connector。</summary>
    [G3ObservedColumnFact]
    public void G3_Observed_Remaining_Cli_Uses_Local_Evidence_Without_Connecting()
    {
        using var fixture = new Fixture();
        using var output = new StringWriter();
        var connector = new ForbiddenConnector();
        var failures = new List<Exception>();
        var source = Environment.GetEnvironmentVariable("GS2_G3_OBSERVED_COLUMN_ARCHIVE")!;
        var localEvidence = Path.Combine(fixture.Root, ".synthetic-shared-locks", "g3-dateonly-sampling-goodshepherd20");
        var recovery = Path.Combine(localEvidence, "recovery-5bbd7278");
        Directory.CreateDirectory(recovery);
        foreach (var file in Directory.GetFiles(source))
            File.Copy(file, Path.Combine(localEvidence, Path.GetFileName(file)));
        foreach (var file in Directory.GetFiles(Path.Combine(source, "recovery-5bbd7278")))
            File.Copy(file, Path.Combine(recovery, Path.GetFileName(file)));
        var args = new[] { "plan-g3-observed-remaining-5bbd7278", "--org", "goodshepherd20" };

        Assert.Equal(0, DeploymentCli.RunSynthetic(args, connector, output, failures.Add, artifactRoot: fixture.Root));
        Assert.Empty(failures);
        Assert.Equal(0, connector.ConnectionAttempts);
        var filePath = Assert.Single(Directory.GetFiles(fixture.Root, "g3-observed-remaining-plan.json", SearchOption.AllDirectories));
        using var parsed = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(filePath));
        var document = parsed.RootElement;
        var boundedPlan = SchemaFiles.ReadG3ObservedRemainingPlan(filePath);
        Assert.Equal(GetSha256(filePath), boundedPlan.Sha256);
        Assert.Contains("Plan SHA-256: " + boundedPlan.Sha256, output.ToString(), StringComparison.Ordinal);
        Assert.Equal(371, document.GetProperty("metadataPlan").GetProperty("operations").GetArrayLength());
        Assert.Equal(6, document.GetProperty("pendingViews").GetArrayLength());
        Assert.False(document.GetProperty("hasCompletedWriteCheckpoint").GetBoolean());
        Assert.Equal("54468F2AE6F7D3FE6363EE64E4C033FF2A722477F2361B59ED25C40A0905ECEB",
            document.GetProperty("uiSha256").GetString());
        Assert.False(File.Exists(Path.Combine(recovery, "column-checkpoint.json")));

        File.AppendAllText(Path.Combine(recovery, "before-column-ui.json"), " ");
        Assert.Equal(1, DeploymentCli.RunSynthetic(args, connector, output, failures.Add, artifactRoot: fixture.Root));
        Assert.IsType<InvalidDataException>(Assert.Single(failures));
        Assert.Equal(0, connector.ConnectionAttempts);
        Assert.Single(Directory.GetFiles(fixture.Root, "g3-observed-remaining-plan.json", SearchOption.AllDirectories));
    }

    /// <summary>固定回合路由拒絕異組織、來源覆寫、變更旗標及其他回合，不讀 SDK。</summary>
    [Theory]
    [InlineData("plan-g3-observed-remaining-5bbd7278", "construction", null)]
    [InlineData("plan-g3-observed-remaining-5bbd7278", "goodshepherd20", "--apply")]
    [InlineData("plan-g3-observed-remaining-5bbd7278", "goodshepherd20", "--registration")]
    [InlineData("plan-g3-observed-remaining-5bbd7278", "goodshepherd20", "--evidence")]
    [InlineData("plan-g3-observed-remaining-abcd0000", "goodshepherd20", null)]
    [InlineData("verify-g3-observed-remaining-5bbd7278", "construction", null)]
    [InlineData("verify-g3-observed-remaining-5bbd7278", "goodshepherd20", "--apply")]
    [InlineData("verify-g3-observed-remaining-5bbd7278", "goodshepherd20", "--evidence")]
    [InlineData("apply-g3-observed-remaining-5bbd7278", "construction", null)]
    [InlineData("apply-g3-observed-remaining-5bbd7278", "goodshepherd20", "--registration")]
    public void G3_Observed_Remaining_Cli_Rejects_Other_Scopes(string command, string org, string? extra)
    {
        using var fixture = new Fixture();
        using var output = new StringWriter();
        var failures = new List<Exception>();
        var connector = new ForbiddenConnector();
        string[] args = extra is null ? [command, "--org", org] : [command, "--org", org, extra];

        Assert.Equal(2, DeploymentCli.Run(args, connector, output, failures.Add, artifactRoot: fixture.Root));
        Assert.Empty(failures);
        Assert.Equal(0, connector.ConnectionAttempts);
        Assert.False(Directory.Exists(fixture.Root));
    }

    /// <summary>核對檔案本身的 SHA-256。即使 JSON 可解析，位元組與核准版本不同也不能進入 connector。</summary>
    [G3ObservedColumnFact]
    public void G3_Continuation_Rejects_Changed_Plan_Bytes_Before_Connecting()
    {
        using var fixture = new Fixture();
        using var output = new StringWriter();
        var diagnostics = new List<Exception>();
        var connector = new ForbiddenConnector();
        var root = DeploymentCli.FindRepositoryRoot();
        var archive = Environment.GetEnvironmentVariable("GS2_G3_OBSERVED_COLUMN_ARCHIVE")!;
        var reviewed = SchemaPlanner.CreateG3ObservedRemaining(root, archive, DateTimeOffset.UnixEpoch, default);
        var planPath = SchemaFiles.WriteNew(Path.Combine(fixture.Root, "goodshepherd20"), "g3-plan.json", reviewed);
        var reviewedSha = GetSha256(planPath);
        File.AppendAllText(planPath, " ");

        var exitCode = DeploymentCli.Run(
            ["apply-g3-observed-remaining-5bbd7278", "--org", "goodshepherd20",
                "--plan", planPath, "--plan-sha256", reviewedSha],
            connector, output, diagnostics.Add, artifactRoot: fixture.Root);

        Assert.Equal(2, exitCode);
        Assert.Equal(0, connector.ConnectionAttempts);
        Assert.Empty(diagnostics);
        Assert.Contains("SHA-256 does not match", output.ToString(), StringComparison.Ordinal);
    }

    /// <summary>模擬首個 SDK 呼叫後程序中斷。再進入時固定標記仍存在，任何計畫都不能重用原事件。</summary>
    [Fact]
    public void G3_Continuation_Send_Marker_Cannot_Be_Overwritten()
    {
        using var fixture = new Fixture();
        var plan = fixture.Engine.Plan(fixture.Definition, default);
        var directory = Path.Combine(fixture.Root, "continuation-journal");
        SchemaDeploymentEngine.PersistG3ContinuationAttempt(directory, plan);
        var marker = Path.Combine(directory, "in-flight.json");
        var original = GetSha256(marker);

        Assert.ThrowsAny<IOException>(() =>
            SchemaDeploymentEngine.PersistG3ContinuationAttempt(directory, plan with { Sha256 = new string('F', 64) }));
        Assert.Equal(original, GetSha256(marker));
        Assert.Single(Directory.GetFiles(directory));
        Assert.Equal(0, fixture.Metadata.WriteCount);
    }

    /// <summary>在完整 CLI 模擬上一輪中斷後重送。舊送出標記必須早於原件與連線拒絕，並釋放裝置鎖。</summary>
    [Fact]
    public void G3_Continuation_Stops_Replay_Before_Connecting_When_The_Send_Marker_Exists()
    {
        using var fixture = new Fixture();
        using var output = new StringWriter();
        var connector = new ForbiddenConnector();
        var failures = new List<Exception>();
        var plan = fixture.Engine.Plan(fixture.Definition, default);
        var sample = Guid.NewGuid();
        var document = new SchemaPlanner.G3ObservedRemainingPlan(plan, fixture.Definition.Views,
            sample, sample, sample, sample, new string('D', 64), false);
        var path = SchemaFiles.WriteNew(Path.Combine(fixture.Root, "goodshepherd20"), "reviewed.json", document);
        var locks = Directory.CreateDirectory(Path.Combine(fixture.Root, "locks"));
        var lockPath = Path.Combine(locks.FullName, "test-env-d365.lock");
        var time = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8));
        var start = time.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        File.WriteAllText(lockPath, "lane=C wp=G3-0 start=" + start + " purpose=Phase11Continuation\r\n");
        var journal = Path.Combine(fixture.Root, ".synthetic-shared-locks", "g3-phase11-continuation-5bbd7278");
        SchemaDeploymentEngine.PersistG3ContinuationAttempt(journal, plan);
        var marker = Path.Combine(journal, "in-flight.json");
        var before = GetSha256(marker);
        string[] args = ["apply-g3-observed-remaining-5bbd7278", "--org", "goodshepherd20",
            "--plan", path, "--plan-sha256", GetSha256(path)];

        Assert.True(ProductionGuard.IsWrite(args));
        Assert.Equal(1, DeploymentCli.RunSynthetic(args, connector, output, failures.Add, fixture.Root));
        Assert.Equal(0, connector.ConnectionAttempts);
        Assert.Contains("previous G3 continuation", Assert.IsType<InvalidDataException>(Assert.Single(failures)).Message,
            StringComparison.Ordinal);
        Assert.Equal(before, GetSha256(marker));
        using var released = File.Open(lockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    /// <summary>以固定算法驗證單一有界檔案讀取回傳的SHA-256，測試不另開或保留內容。</summary>
    private static string GetSha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
    }

    /// <summary>把封存純值當作 SDK 形狀送入當輪守門，逐一注入其中一來源、正式身分與 UI 漂移。</summary>
    [G3ObservedColumnFact]
    public void G3_Current_Observation_Replans_Only_When_Both_Sources_And_Ui_Match()
    {
        var root = DeploymentCli.FindRepositoryRoot();
        var archive = Environment.GetEnvironmentVariable("GS2_G3_OBSERVED_COLUMN_ARCHIVE")!;
        var original = G3SamplingRecovery.ReadColumnObservation(root, archive, default);
        var uiPath = Path.Combine(archive, "recovery-5bbd7278", "column-ui.json");
        var ui = System.Text.Json.JsonSerializer.Deserialize<UiViewScope>(File.ReadAllBytes(uiPath), SchemaFiles.Json)!;
        var current = new G3SamplingSdk.CurrentObservation(original.Observed, ui);

        var plan = SchemaPlanner.CreateG3CurrentObservedRemaining(root, original, current, DateTimeOffset.UnixEpoch, default);
        Assert.Equal(371, plan.MetadataPlan.Operations.Count);
        Assert.Equal(6, plan.PendingViews.Count);
        Assert.False(plan.HasCompletedWriteCheckpoint);
        Assert.Equal(original.UiSha256, plan.CurrentReadback!.UiSha256);
        Assert.Equal("2E7B117AE4D5A4FD4C4E26A479D200FE8D519D2811E8045E8B63E27BEC51BAC4",
            plan.CurrentReadback.PublishedSha256);
        Assert.Equal(plan.CurrentReadback.PublishedSha256, plan.CurrentReadback.WorkingSha256);

        var definition = SchemaFiles.LoadG3ProductPhase(root);
        var catalog = OrganizationCatalog.LoadDefault();
        SchemaPlanner.ValidateG3ContinuationPlan(plan.MetadataPlan, definition,
            original.Observed.Working.Metadata, catalog);
        var missingWire = Assert.Throws<InvalidDataException>(() =>
            G3ProductPhase.RequireContinuationWriteEvidence(plan.MetadataPlan, definition));
        Assert.Contains("missing server-wire references", missingWire.Message, StringComparison.Ordinal);
        var altered = plan.MetadataPlan with { Operations = Array.Empty<SchemaOperation>(), Sha256 = "" };
        altered = altered with { Sha256 = SchemaFiles.HashValue(altered) };
        Assert.Throws<InvalidDataException>(() => SchemaPlanner.ValidateG3ContinuationPlan(altered, definition,
            original.Observed.Working.Metadata, catalog));

        var wrongOrg = original.Observed.Published with
        {
            Metadata = original.Observed.Published.Metadata with { OrganizationId = Guid.NewGuid() }
        };
        Reject(current with { Metadata = original.Observed with { Published = wrongOrg } });
        var wire = original.Observed.Working.Wire.Values.ToDictionary();
        wire[$"new_blockeddate.Attributes[id:{original.ColumnId:D}].MetadataId"] = new("System.Guid", Guid.NewGuid());
        var wrongColumn = original.Observed.Working with { Wire = new(wire) };
        Reject(current with { Metadata = original.Observed with { Working = wrongColumn } });

        var firstUi = ui.Published[0];
        Reject(current with { Ui = ui with { Published = [firstUi with { Name = "drift" }, .. ui.Published.Skip(1)] } });

        void Reject(G3SamplingSdk.CurrentObservation changed) =>
            Assert.Throws<InvalidDataException>(() => SchemaPlanner.CreateG3CurrentObservedRemaining(root, original, changed,
                DateTimeOffset.UnixEpoch, default));
    }

    /// <summary>同一真 SDK 讀取器交給合成服務，取得正式範圍的全量雙來源及樣本表兩份 UI。</summary>
    [Fact]
    public void G3_Current_Observation_Sdk_Reads_Both_Sources_And_Five_Table_Ui()
    {
        using var fixture = new Fixture();
        const string sample = "new_blockeddate";
        var sampleEntity = SchemaMetadataTests.MetadataService.BaseEntity(sample, "new_name");
        fixture.Metadata.Entities.Add(sampleEntity);
        var formId = Guid.NewGuid();
        Entity FakeForm() => new("systemform", formId)
        {
            ["objecttypecode"] = sample, ["name"] = "Synthetic DateOnly form", ["type"] = new OptionSetValue(2),
            ["formactivationstate"] = new OptionSetValue(1), ["ismanaged"] = false, ["formxml"] = "<form />"
        };
        fixture.Service.PublishedForms.Add(FakeForm());
        fixture.Service.PendingForms.Add(FakeForm());
        var connector = new SingleServiceConnector(fixture.Service);
        var target = OrganizationCatalog.LoadDefault().GetTest("goodshepherd20");

        var read = G3SamplingSdk.ReadCurrentObservation(connector, target, fixture.Metadata.OrganizationId, default);

        string[] expected = ["account", "contact", "list", "new_approval", sample];
        Assert.Equal(10, fixture.Service.FullMetadataReads.Count);
        foreach (var table in expected)
        {
            Assert.Contains((table, false), fixture.Service.FullMetadataReads);
            Assert.Contains((table, true), fixture.Service.FullMetadataReads);
        }
        Assert.Contains(read.Metadata.Published.Metadata.Entities, row => row.Id == sampleEntity.MetadataId);
        Assert.Contains(read.Metadata.Working.Metadata.Entities, row => row.Id == sampleEntity.MetadataId);
        Assert.Equal(formId, Assert.Single(read.Ui.Published).Id);
        Assert.Equal(formId, Assert.Single(read.Ui.Unpublished).Id);
        Assert.Equal(1, connector.Releases);
        Assert.Equal(0, fixture.Metadata.WriteCount);
        Assert.Equal(0, fixture.Service.UiWrites);
        Assert.Empty(fixture.Service.LastPublishXml);
    }

    /// <summary>門口只讀組織的第一個正式 SDK ID，身分不符須歸還租約及拒絕後續 SDK 或輸出。</summary>
    [G3ObservedColumnFact]
    public void G3_Current_Observation_Cli_Releases_Wrong_Organization_Without_Reading_Metadata()
    {
        using var fixture = new Fixture(Guid.NewGuid());
        using var output = new StringWriter();
        var connector = new SingleServiceConnector(fixture.Service);
        var failures = new List<Exception>();
        var source = Environment.GetEnvironmentVariable("GS2_G3_OBSERVED_COLUMN_ARCHIVE")!;
        var localEvidence = Path.Combine(fixture.Root, ".synthetic-shared-locks", "g3-dateonly-sampling-goodshepherd20");
        var child = Path.Combine(localEvidence, "recovery-5bbd7278");
        Directory.CreateDirectory(child);
        foreach (var file in Directory.GetFiles(source))
            File.Copy(file, Path.Combine(localEvidence, Path.GetFileName(file)));
        foreach (var file in Directory.GetFiles(Path.Combine(source, "recovery-5bbd7278")))
            File.Copy(file, Path.Combine(child, Path.GetFileName(file)));

        var args = new[] { "verify-g3-observed-remaining-5bbd7278", "--org", "goodshepherd20" };
        Assert.Equal(1, DeploymentCli.RunSynthetic(args, connector, output, failures.Add, artifactRoot: fixture.Root));
        Assert.IsType<InvalidDataException>(Assert.Single(failures));
        Assert.Equal(1, connector.Releases);
        Assert.Empty(fixture.Service.FullMetadataReads);
        Assert.Equal(0, fixture.Metadata.WriteCount);
        Assert.Empty(Directory.GetFiles(fixture.Root, "g3-current-observed-remaining-plan.json", SearchOption.AllDirectories));
        Assert.False(File.Exists(Path.Combine(child, "column-checkpoint.json")));
    }

    /// <summary>完整雙來源 SDK 投影須等值才保存原件與獨立檔案雜湊；任何漂移都在無寫入的同一租約內停止。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void G3_Wire_Reference_Cli_Exports_Only_Equal_Dual_Sources(bool drift)
    {
        using var fixture = new Fixture();
        using var output = new StringWriter();
        var reports = new List<Exception>();
        var connector = new SingleServiceConnector(fixture.Service);
        string[] names = ["account", "list", "new_approval", "new_bulletin", "new_carelog", "new_caretask",
            "new_memberdraft", "new_present_record"];
        foreach (var name in names.Where(name => fixture.Metadata.Entities.All(entity => entity.LogicalName != name)))
            fixture.Metadata.Entities.Add(SchemaMetadataTests.MetadataService.BaseEntity(name, "new_name"));
        if (drift)
            fixture.Service.OnFullMetadataRead = (entity, working) =>
            {
                if (entity.LogicalName == "new_present_record" && working)
                    entity.Attributes[0].DisplayName = new Label("未發布差異", 1028);
            };

        var result = DeploymentCli.RunSynthetic(["export-g3-wire-references", "--org", "goodshepherd20"],
            connector, output, reports.Add, artifactRoot: fixture.Root);

        Assert.Equal(drift ? 1 : 0, result);
        Assert.Equal(1, connector.Releases);
        Assert.Equal(0, fixture.Metadata.WriteCount);
        Assert.Equal(0, fixture.Service.UiWrites);
        Assert.Empty(fixture.Service.LastPublishXml);
        Assert.Equal(names.SelectMany(name => new[] { (name, false), (name, true) }), fixture.Service.FullMetadataReads);
        if (drift)
        {
            Assert.IsType<InvalidDataException>(Assert.Single(reports));
            Assert.False(Directory.Exists(Path.Combine(fixture.Root, "goodshepherd20")));
            return;
        }

        Assert.Empty(reports);
        var organization = Path.Combine(fixture.Root, "goodshepherd20");
        var operation = Assert.Single(Directory.GetDirectories(organization));
        var evidencePath = Path.Combine(operation, "g3-wire-references.json");
        using var evidence = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(evidencePath));
        using var receipt = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(Path.Combine(operation, "g3-wire-references.sha256.json")));
        var record = evidence.RootElement;
        var values = record.GetProperty("values");
        Assert.Equal(new Guid("ec4d281b-bbe7-f111-8cce-00155d007916"), record.GetProperty("organizationId").GetGuid());
        Assert.Equal("9.1.0.0", record.GetProperty("serverVersion").GetString());
        Assert.True(record.GetProperty("publishedAndUnpublishedEquivalent").GetBoolean());
        Assert.Equal(names, record.GetProperty("entities").EnumerateArray().Select(value => value.GetString()));
        Assert.Equal(names, values.EnumerateObject().Select(node => node.Name).Where(name => !name.Contains('.', StringComparison.Ordinal)));
        Assert.All(names, name => Assert.Equal("Collection", values.GetProperty(name + ".OneToManyRelationships").GetProperty("type").GetString()));
        Assert.Equal(values.EnumerateObject().Count(), receipt.RootElement.GetProperty("nodeCount").GetInt32());
        using var stream = File.OpenRead(evidencePath);
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)),
            receipt.RootElement.GetProperty("baselineSha256").GetString());
    }

    /// <summary>同名異 GUID 的組織在第一筆身分讀取後停止，不接觸完整中繼資料、不產出收據，租約仍歸還。</summary>
    [Fact]
    public void G3_Wire_Reference_Cli_Rejects_Wrong_Organization_Id()
    {
        using var fixture = new Fixture(Guid.NewGuid());
        using var output = new StringWriter();
        var reports = new List<Exception>();
        var connector = new SingleServiceConnector(fixture.Service);
        var result = DeploymentCli.RunSynthetic(["export-g3-wire-references", "--org", "goodshepherd20"],
            connector, output, reports.Add, artifactRoot: fixture.Root);
        Assert.Equal(1, result);
        Assert.IsType<InvalidDataException>(Assert.Single(reports));
        Assert.Equal(1, connector.Releases);
        Assert.Empty(fixture.Service.FullMetadataReads);
        Assert.Equal(0, fixture.Metadata.WriteCount);
        Assert.False(Directory.Exists(Path.Combine(fixture.Root, "goodshepherd20")));
    }

    /// <summary>固定八表匯出沒有其他組織、來源路徑或寫入旗標；解析不符須在建立目錄及取得租約以前拒絕。</summary>
    [Theory]
    [InlineData("construction", null)]
    [InlineData("goodshepherd20", "--apply")]
    [InlineData("goodshepherd20", "--evidence")]
    [InlineData("goodshepherd20", "--org")]
    public void G3_Wire_Reference_Cli_Rejects_Invalid_Arguments(string organization, string? option)
    {
        using var fixture = new Fixture();
        using var output = new StringWriter();
        var reports = new List<Exception>();
        var connector = new ForbiddenConnector();
        string[] args = option is null ? ["export-g3-wire-references", "--org", organization]
            : ["export-g3-wire-references", "--org", organization, option, "goodshepherd20"];
        Assert.Equal(2, DeploymentCli.Run(args, connector, output, reports.Add, artifactRoot: fixture.Root));
        Assert.Empty(reports);
        Assert.Equal(0, connector.ConnectionAttempts);
        Assert.False(Directory.Exists(fixture.Root));
    }

    /// <summary>只有另行提供本案正式封存原件時才跑唯讀重播。</summary>
    public sealed class G3ObservedColumnFactAttribute : FactAttribute
    {
        /// <summary>原件須是隔離離線副本，測試不連線也不改動原檔。</summary>
        public G3ObservedColumnFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GS2_G3_OBSERVED_COLUMN_ARCHIVE")))
                Skip = "Original archived G3 column evidence was not provided.";
        }
    }

    /// <summary>原八份封存建表證據與合成欄的案例。測試不讀取或使用正式 D365 連線。</summary>
    public sealed class G3RemainingPlanEvidenceFactAttribute : FactAttribute
    {
        /// <summary>明確指定原件封存副本時才重播，避免把一般溫機環境的檔案當成實測。</summary>
        public G3RemainingPlanEvidenceFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GS2_G3_REMAINING_TEST_ARCHIVE")))
                Skip = "Original archived G3 table evidence was not provided.";
        }
    }

    /// <summary>離線命令不應取得服務。故障注入會在意外連線的第一步留下決定性計數。</summary>
    private sealed class ForbiddenConnector : IOrganizationConnector
    {
        /// <summary>本案中的同步嘗試次數，未保留連線或使用者狀態。</summary>
        internal int ConnectionAttempts { get; private set; }

        /// <summary>任何呼叫代表唯讀離線規格遭破壞，無服務或連線需要釋放。</summary>
        public OrganizationLease Connect(string organization)
        {
            ConnectionAttempts++;
            throw new InvalidOperationException("Offline sampling plan attempted to connect.");
        }
    }

    /// <summary>在獨立目錄初始化已核定測試複本的合成中繼資料與回應，沒有寫入真實組織。</summary>
    private sealed class Fixture : IDisposable
    {
        /// <summary>唯一測試目錄，持有生產輸出的備份與計畫摘要。</summary>
        internal string Root { get; } = Path.Combine(Path.GetTempPath(), "g3-phase11-" + Guid.NewGuid().ToString("N"));

        /// <summary>固定 G3 頁面與結構範圍。</summary>
        internal SchemaDefinition Definition { get; } = SchemaFiles.LoadG3ProductPhase(DeploymentCli.FindRepositoryRoot());

        /// <summary>本案獨占 SDK metadata 的收據，無網路或設定。</summary>
        internal SchemaEngineTests.Store Metadata { get; }

        /// <summary>本案獨占的 UI 及中繼資料替身。</summary>
        internal UiViewDeploymentTests.UiService Service { get; }

        /// <summary>用真實的工具路徑產生及套用合成操作。</summary>
        internal SchemaDeploymentEngine Engine { get; }

        /// <summary>組裝本次合成複本。此處不要求 user secrets，也不能替換組織的正式識別。</summary>
        internal Fixture(Guid? organizationId = null)
        {
            Metadata = new SchemaEngineTests.Store(Root)
            {
                OrganizationName = "goodshepherd20",
                OrganizationId = organizationId ?? new Guid("ec4d281b-bbe7-f111-8cce-00155d007916")
            };
            var publisher = new Entity("publisher", Guid.NewGuid())
            {
                ["uniquename"] = "SpeechMessagePublisher", ["customizationprefix"] = "new"
            };
            Metadata.PublisherRows.Add(publisher);
            Metadata.SolutionRows.Add(new Entity("solution", Guid.NewGuid())
            {
                ["uniquename"] = "SpeechMessageCore", ["ismanaged"] = false,
                ["publisherid"] = publisher.ToEntityReference()
            });
            AddPriorTables(Metadata);
            Service = new UiViewDeploymentTests.UiService(Root, Metadata);
            var catalog = OrganizationCatalog.LoadDefault();
            Engine = new SchemaDeploymentEngine(Service, Root, new SchemaEngineTests.Clock(),
                catalog.GetTest("goodshepherd20"), catalog);
        }

        /// <summary>基線只保留 G3 前置須存在的完整正式結構身分、六欄及 G2 Active 索引。</summary>
        private static void AddPriorTables(SchemaEngineTests.Store store)
        {
            var g2 = SchemaFiles.LoadG2ProductPhase(DeploymentCli.FindRepositoryRoot());
            var names = g2.Entities.Select(entity => entity.LogicalName).Concat(["list", "new_approval"]);
            foreach (var name in names)
            {
                var entity = SchemaMetadataTests.MetadataService.BaseEntity(name, "new_name");
                var keyColumn = G2KeyColumnPhase.Columns.SingleOrDefault(column => column.Entity == name);
                if (keyColumn.Field is not null)
                {
                    var attribute = new StringAttributeMetadata
                    {
                        MetadataId = Guid.NewGuid(), LogicalName = keyColumn.Field, MaxLength = keyColumn.MaximumLength,
                        IsSecured = false, RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.None)
                    };
                    SchemaMetadataTests.MetadataService.SetResponse(attribute, "IsManaged", false);
                    SchemaMetadataTests.MetadataService.SetResponse(entity, "Attributes", new AttributeMetadata[] { attribute });
                }
                var keys = g2.Entities.SingleOrDefault(table => table.LogicalName == name)?.Keys ?? [];
                var fields = entity.Attributes.ToList();
                foreach (var keyColumnName in keys.SelectMany(key => key.Attributes).Distinct(StringComparer.Ordinal))
                    if (!fields.Any(field => field.LogicalName == keyColumnName))
                        fields.Add(new StringAttributeMetadata { MetadataId = Guid.NewGuid(), LogicalName = keyColumnName, MaxLength = 100 });
                SchemaMetadataTests.MetadataService.SetResponse(entity, "Attributes", fields.ToArray());
                var states = new List<EntityKeyMetadata>();
                foreach (var key in keys)
                {
                    var state = new EntityKeyMetadata
                    {
                        MetadataId = Guid.NewGuid(), LogicalName = key.LogicalName, KeyAttributes = key.Attributes.ToArray()
                    };
                    SchemaMetadataTests.MetadataService.SetResponse(state, "EntityKeyIndexStatus", EntityKeyIndexStatus.Active);
                    states.Add(state);
                }
                SchemaMetadataTests.MetadataService.SetResponse(entity, "Keys", states.ToArray());
                store.Entities.Add(entity);
            }
        }

        /// <summary>同步結清替身後清除本案獨占目錄，不持有任何實機租約。</summary>
        public void Dispose()
        {
            Service.ClearCallbacks();
            if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true);
        }
    }
}
