/*
 * 檔案整體說明
 *
 * 目的與定位：驗證 G4-0 的生命週期專用離線套用，保護 account 的原欄、原標籤和發布範圍。
 * 主要流程：先用真 G3 引擎建立合成已發布結構和 UI，再以真 G4 引擎檢查 G3、兩份欄位來源、
 * 完整 metadata 與 UI 差異，並經正常 CLI 捕捉實際 InsertOptionValue、定向 PublishXml 和組織租約。
 * 使用邊界與維護：每案獨占合成 SDK、資料及暫存目錄，不連網路，也沒有 SQL 或真實業務列。
 * 注入缺 G3 鍵或檢視、舊標籤、兩來源及 UI 漂移；核對拒絕作用點、原值及實際寫入次數。
 * 操作同步結束後清除本案目錄，外掛或 D365 真實預設不由本測試推論。G4 平台測試另借用同一合成
 * G3 布建夾具，先植入完整的已發布生命週期欄，再由平台測試單獨斷言資料表及檢視寫入。
 */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessage.Dynamics.Deployment.Tests.Ui;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>在固定合成複本上執行 G3 先行驗證與 G4 單欄候選，不觸及遠端組織。</summary>
public sealed class G4LifecycleApplyTests
{
    private static readonly int[] ExpectedValues = [100000007, 100000008];
    private static readonly string[] AdditionalTargets = ["list", "new_approval"];
    /// <summary>唯一寫入為兩筆核定值及一次 account 發布，原欄 ID 與七個舊繁中標籤保留。</summary>
    [Fact]
    public void LifecycleCandidateAddsOnlyTwoOptionsAndPublishesOnlyAccount()
    {
        using var fixture = new Fixture();
        var plan = fixture.Engine.Plan(fixture.Definition, default);
        var result = fixture.Engine.ApplyLifecycle(plan, fixture.Definition, default);
        Assert.Empty(result.Operations);
        Assert.Empty(result.PendingKeys);
        Assert.Equal(ExpectedValues, fixture.Sdk.Inserts.Select(write => write.Value));
        Assert.Equal("account", Assert.Single(XElement.Parse(Assert.Single(fixture.Sdk.Publications)).Descendants("entity")).Value);
        Assert.Equal(9, fixture.Sdk.Published.Count);
        Assert.Equal(LifecycleSdk.OriginalLabels.Append("欠費").Append("暫停"), fixture.Sdk.Published.Values);
        var before = SchemaFiles.ReadBeforeSnapshot(Path.Combine(fixture.Root, "before-metadata.json"));
        var after = SchemaFiles.ReadBeforeSnapshot(Path.Combine(fixture.Root, "after-metadata.json"));
        G4ProductPhase.RequireLifecycleDelta(before, after, plan);
        Assert.Contains(true, fixture.Sdk.PreciseReads);
        Assert.Contains(false, fixture.Sdk.PreciseReads);
        Assert.Empty(fixture.Engine.Verify(fixture.Definition, default).Operations);
    }

    /// <summary>
    /// 以正式 CLI 讀同組織計畫並持原寫鎖。G3 已發布時僅新增兩值並定向發布，
    /// 注入未 Active 的 G3 鍵則零 G4 寫入。兩種終態均須釋放租約。
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LifecycleCliUsesOnlyTheScopedEngineAfterPublishedG3(bool missingPrerequisite)
    {
        using var fixture = new Fixture();
        var plan = fixture.Engine.Plan(fixture.Definition, default);
        var planRoot = Path.Combine(fixture.Root, "goodshepherd20");
        Directory.CreateDirectory(planRoot);
        _ = SchemaFiles.WriteNew(planRoot, "schema-plan.json", plan);
        if (missingPrerequisite) fixture.Sdk.Inject("g3-key");
        var connector = new LifecycleConnector(fixture.Sdk);
        var failures = new List<Exception>();
        using var output = new StringWriter();

        var exit = DeploymentCli.Run(
            ["apply", "--org", "goodshepherd20", "--phase", "12-lifecycle", "--plan", Path.Combine(planRoot, "schema-plan.json")],
            connector, output, failures.Add, fixture.Root);

        Assert.Equal(missingPrerequisite ? 1 : 0, exit);
        Assert.True(connector.Returned);
        if (missingPrerequisite)
        {
            Assert.IsType<InvalidDataException>(Assert.Single(failures));
            Assert.Empty(fixture.Sdk.Inserts);
            Assert.Empty(fixture.Sdk.Publications);
            Assert.Empty(Directory.EnumerateFiles(planRoot, "before-metadata.json", SearchOption.AllDirectories));
        }
        else
        {
            Assert.Empty(failures);
            Assert.Equal(ExpectedValues, fixture.Sdk.Inserts.Select(write => write.Value));
            Assert.Equal("account", Assert.Single(XElement.Parse(Assert.Single(fixture.Sdk.Publications)).Descendants("entity")).Value);
            Assert.Single(Directory.EnumerateFiles(planRoot, "before-metadata.json", SearchOption.AllDirectories));
            Assert.Single(Directory.EnumerateFiles(planRoot, "after-metadata.json", SearchOption.AllDirectories));
            Assert.Empty(fixture.Engine.Verify(fixture.Definition, default).Operations);
        }
    }

    /// <summary>只借出本案合成 SDK，記錄原 CLI 在成功或拒絕時是否歸還租約。</summary>
    private sealed class LifecycleConnector(IOrganizationService sdk) : IOrganizationConnector
    {
        internal bool Returned { get; private set; }

        /// <summary>只有固定複本可取得本案連線，釋放動作由 CLI 的同步租約擁有。</summary>
        public OrganizationLease Connect(string organization)
        {
            Assert.Equal("goodshepherd20", organization);
            return new OrganizationLease(sdk, () => Returned = true);
        }
    }

    /// <summary>當已發布 G3 鍵、檢視、account 原標籤、UI 或 metadata 不符時，任何 G4 寫入皆不得開始。</summary>
    [Theory]
    [InlineData("g3-key")]
    [InlineData("g3-view")]
    [InlineData("old-label")]
    [InlineData("pending-ui")]
    [InlineData("pending-metadata")]
    public void LifecycleCandidateRejectsUnavailableOrDriftingPreflight(string fault)
    {
        using var fixture = new Fixture();
        var plan = fixture.Engine.Plan(fixture.Definition, default);
        fixture.Sdk.Inject(fault);
        Assert.Throws<InvalidDataException>(() => fixture.Engine.ApplyLifecycle(plan, fixture.Definition, default));
        Assert.Empty(fixture.Sdk.Inserts);
        Assert.Empty(fixture.Sdk.Publications);
        Assert.False(File.Exists(Path.Combine(fixture.Root, "before-metadata.json")));
    }

    /// <summary>即使候選前兩筆寫入已完成，正式值、完整 UI 或既有 metadata 漂移仍禁止發布。</summary>
    [Theory]
    [InlineData("inserted-label")]
    [InlineData("ui-before-publish")]
    [InlineData("metadata-before-publish")]
    public void LifecycleCandidateRefusesPublicationAfterUnapprovedChanges(string fault)
    {
        using var fixture = new Fixture();
        var plan = fixture.Engine.Plan(fixture.Definition, default);
        fixture.Sdk.Inject(fault);
        Assert.Throws<InvalidDataException>(() => fixture.Engine.ApplyLifecycle(plan, fixture.Definition, default));
        Assert.Equal(2, fixture.Sdk.Inserts.Count);
        Assert.Empty(fixture.Sdk.Publications);
        Assert.Equal(LifecycleSdk.OriginalLabels, fixture.Sdk.Published.Values);
        Assert.True(File.Exists(Path.Combine(fixture.Root, "before-ui-metadata-baseline.json")));
    }

    /// <summary>發布後只讀來源若回錯的正式標籤，拒絕把成功回應當成已發布證據。</summary>
    [Fact]
    public void LifecycleCandidateVerifiesExactPublishedReadback()
    {
        using var fixture = new Fixture();
        var plan = fixture.Engine.Plan(fixture.Definition, default);
        fixture.Sdk.Inject("post-label");
        Assert.Throws<InvalidDataException>(() => fixture.Engine.ApplyLifecycle(plan, fixture.Definition, default));
        Assert.Equal(2, fixture.Sdk.Inserts.Count);
        Assert.Single(fixture.Sdk.Publications);
        Assert.True(File.Exists(Path.Combine(fixture.Root, "after-metadata.json")));
    }

    /// <summary>真引擎建立 G3 本機基準；生命週期產物存入另一目錄，避免借前一批的 before 檔作為證據。</summary>
    internal sealed class Fixture : IDisposable
    {
        private readonly string parent = Directory.CreateTempSubdirectory("g4-lifecycle-apply-").FullName;
        internal string Root { get; }
        internal LifecycleSdk Sdk { get; }
        internal SchemaDeploymentEngine Engine { get; }
        internal SchemaDefinition Definition { get; }

        /// <summary>重播已發布 G3 合成基準，依測試範圍載入生命週期或平台候選。</summary>
        internal Fixture(bool platform = false)
        {
            try
            {
                var repository = DeploymentCli.FindRepositoryRoot();
                var g3Root = Path.Combine(parent, "g3");
                Root = Path.Combine(parent, "g4");
                var metadata = new SchemaEngineTests.Store(g3Root)
                {
                    OrganizationName = "goodshepherd20",
                    OrganizationId = new Guid("ec4d281b-bbe7-f111-8cce-00155d007916")
                };
                var publisher = new Entity("publisher", Guid.NewGuid())
                { ["uniquename"] = "SpeechMessagePublisher", ["customizationprefix"] = "new" };
                metadata.PublisherRows.Add(publisher);
                metadata.SolutionRows.Add(new Entity("solution", Guid.NewGuid())
                {
                    ["uniquename"] = "SpeechMessageCore", ["ismanaged"] = false,
                    ["publisherid"] = publisher.ToEntityReference()
                });
                SeedPriorTables(metadata, SchemaFiles.LoadG2ProductPhase(repository));
                if (platform)
                    metadata.Entities.Add(SchemaMetadataTests.MetadataService.BaseEntity("new_linechannel", "new_name"));
                var ui = new UiViewDeploymentTests.UiService(g3Root, metadata);
                var catalog = OrganizationCatalog.LoadDefault();
                var organization = catalog.GetTest("goodshepherd20");
                var g3Engine = new SchemaDeploymentEngine(ui, g3Root, new SchemaEngineTests.Clock(), organization, catalog);
                var g3 = SchemaFiles.LoadG3ProductPhase(repository);
                var g3Result = g3Engine.Apply(g3Engine.Plan(g3, default), g3, default);
                Assert.Empty(g3Result.PendingKeys);
                Assert.Equal(0, g3Result.Ui!.Changes);

                Sdk = new LifecycleSdk(metadata, ui, Root, platform);
                Definition = platform ? SchemaFiles.LoadG4PlatformPhase(repository, "goodshepherd20")
                    : SchemaFiles.LoadG4LifecyclePhase(repository, "goodshepherd20");
                Engine = new SchemaDeploymentEngine(Sdk, Root, new SchemaEngineTests.Clock(), organization, catalog);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        /// <summary>G3 先行條件採已核定 G2 欄和 Active 鍵的合成投影，沒有讀寫任何真實資料。</summary>
        private static void SeedPriorTables(SchemaEngineTests.Store metadata, SchemaDefinition g2)
        {
            foreach (var name in g2.Entities.Select(entity => entity.LogicalName).Concat(AdditionalTargets))
            {
                var entity = SchemaMetadataTests.MetadataService.BaseEntity(name, "new_name");
                var columns = new List<AttributeMetadata>();
                var column = G2KeyColumnPhase.Columns.SingleOrDefault(candidate => candidate.Entity == name);
                if (column.Field is not null)
                {
                    var attribute = new StringAttributeMetadata
                    {
                        MetadataId = Guid.NewGuid(), LogicalName = column.Field, MaxLength = column.MaximumLength,
                        IsSecured = false, RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.None)
                    };
                    SchemaMetadataTests.MetadataService.SetResponse(attribute, "IsManaged", false);
                    columns.Add(attribute);
                }
                var keys = g2.Entities.SingleOrDefault(candidate => candidate.LogicalName == name)?.Keys ?? [];
                foreach (var columnName in keys.SelectMany(key => key.Attributes).Distinct(StringComparer.Ordinal))
                    if (!columns.Any(attribute => attribute.LogicalName == columnName))
                        columns.Add(new StringAttributeMetadata { MetadataId = Guid.NewGuid(), LogicalName = columnName, MaxLength = 100 });
                SchemaMetadataTests.MetadataService.SetResponse(entity, "Attributes", columns.ToArray());
                var states = keys.Select(key =>
                {
                    var state = new EntityKeyMetadata
                    { MetadataId = Guid.NewGuid(), LogicalName = key.LogicalName, KeyAttributes = key.Attributes.ToArray() };
                    SchemaMetadataTests.MetadataService.SetResponse(state, "EntityKeyIndexStatus", EntityKeyIndexStatus.Active);
                    return state;
                }).ToArray();
                SchemaMetadataTests.MetadataService.SetResponse(entity, "Keys", states);
                metadata.Entities.Add(entity);
            }
        }

        /// <summary>所有同步 SDK 操作已結束，清除本案唯一暫存目錄。</summary>
        public void Dispose()
        {
            if (Directory.Exists(parent)) Directory.Delete(parent, recursive: true);
        }
    }

    /// <summary>重用本機已發布 G3，分離兩個生命週期來源；只有平台案例可將後續新表寫入交合成資料端。</summary>
    internal sealed class LifecycleSdk : IOrganizationService
    {
        private static readonly string[] Labels = ["申請中", "待啟用", "試用中", "進行中", "待配發名額", "保留中", "已結束"];
        private readonly EntityMetadata account;
        private readonly AttributeMetadata[] priorAttributes;
        private readonly Guid choiceId = Guid.NewGuid();
        private readonly UiViewDeploymentTests.UiService ui;
        private readonly string root;
        private readonly SortedDictionary<int, string> working;
        private readonly SchemaEngineTests.Store store;
        private readonly bool platform;
        private string? fault;

        internal static IReadOnlyList<string> OriginalLabels => Labels;
        internal SortedDictionary<int, string> Published { get; }
        internal List<(int Value, string Label)> Inserts { get; } = [];
        internal List<string> Publications { get; } = [];
        internal List<bool> PreciseReads { get; } = [];
        internal SchemaEngineTests.Store Metadata => store;
        internal UiViewDeploymentTests.UiService Ui => ui;

        /// <summary>把 G4 既有原欄加入一次合成基準，以獨立兩來源保存其相同初值。</summary>
        internal LifecycleSdk(SchemaEngineTests.Store store, UiViewDeploymentTests.UiService ui, string root, bool platform)
        {
            this.store = store;
            this.ui = ui;
            this.root = root;
            this.platform = platform;
            account = store.Entities.Single(entity => entity.LogicalName == "account");
            priorAttributes = account.Attributes;
            Published = new SortedDictionary<int, string>(Labels.Select((label, index) => (Value: 100000000 + index, Label: label))
                .ToDictionary(option => option.Value, option => option.Label));
            if (platform)
            {
                Published.Add(100000007, "欠費");
                Published.Add(100000008, "暫停");
            }
            working = new SortedDictionary<int, string>(Published);
            store.ComponentRows.Add(new Entity("solutioncomponent", Guid.NewGuid())
            {
                ["componenttype"] = new OptionSetValue(1), ["objectid"] = account.MetadataId!.Value
            });
            store.ComponentRows.Add(new Entity("solutioncomponent", Guid.NewGuid())
            {
                ["componenttype"] = new OptionSetValue(2), ["objectid"] = choiceId
            });
        }

        /// <summary>只注入本案明列故障，已發布 G3 的缺項由原合成儲存回報。</summary>
        internal void Inject(string name)
        {
            fault = name;
            if (name == "g3-key")
            {
                var table = store.Entities.Single(entity => entity.LogicalName == "new_calendarevent");
                SchemaMetadataTests.MetadataService.SetResponse(Assert.Single(table.Keys),
                    "EntityKeyIndexStatus", EntityKeyIndexStatus.Pending);
            }
            if (name == "g3-view")
                ui.Published.RemoveAll(view => view.GetAttributeValue<string>("returnedtypecode") == "new_calendarevent");
            if (name == "pending-ui") AddPendingForm();
            if (name == "missing-published-option")
            {
                Published.Remove(100000008);
                working.Remove(100000008);
            }
            if (name == "unpublished-option") Published.Remove(100000008);
        }

        /// <summary>唯讀交原合成 SDK。生命週期驗兩項固定追加，平台模式另允許新結構的合成寫入。</summary>
        public OrganizationResponse Execute(OrganizationRequest request)
        {
            switch (request)
            {
                case RetrieveAttributeRequest attribute:
                    Assert.Equal("account", attribute.EntityLogicalName);
                    Assert.Equal("new_lifecyclestatus", attribute.LogicalName);
                    PreciseReads.Add(attribute.RetrieveAsIfPublished);
                    return new RetrieveAttributeResponse { Results = { ["AttributeMetadata"] = Choice(attribute.RetrieveAsIfPublished, true) } };
                case RetrieveAllEntitiesRequest all:
                    SetChoice(all.RetrieveAsIfPublished);
                    break;
                case RetrieveEntityRequest entity when entity.LogicalName == "account":
                    SetChoice(entity.RetrieveAsIfPublished);
                    break;
                case InsertOptionValueRequest insert:
                    Assert.Equal("account", insert.EntityLogicalName);
                    Assert.Equal("new_lifecyclestatus", insert.AttributeLogicalName);
                    Assert.Equal("SpeechMessageCore", insert.SolutionUniqueName);
                    var value = insert.Value!.Value;
                    Assert.Contains(value, ExpectedValues);
                    var label = Assert.Single(insert.Label.LocalizedLabels);
                    Assert.Equal(1028, label.LanguageCode);
                    Assert.Equal(value == 100000007 ? "欠費" : "暫停", label.Label);
                    Assert.Single(Directory.EnumerateFiles(root, "before-metadata.json", SearchOption.AllDirectories));
                    Assert.Single(Directory.EnumerateFiles(root, "before-ui-metadata-baseline.json", SearchOption.AllDirectories));
                    Inserts.Add((value, label.Label));
                    working.Add(value, fault == "inserted-label" && value == 100000008 ? "錯誤" : label.Label);
                    if (fault == "ui-before-publish" && value == 100000008) AddPendingForm();
                    return new InsertOptionValueResponse { Results = { ["NewOptionValue"] = value } };
                case PublishXmlRequest publish when platform:
                    Publications.Add(publish.ParameterXml);
                    return ui.Execute(request);
                case PublishXmlRequest publish:
                    Assert.Equal("<importexportxml><entities><entity>account</entity></entities></importexportxml>", publish.ParameterXml);
                    Publications.Add(publish.ParameterXml);
                    Published.Clear();
                    foreach (var row in working) Published.Add(row.Key, row.Value);
                    return new PublishXmlResponse();
            }

            if (platform && request is CreateEntityRequest or CreateAttributeRequest or CreateOneToManyRequest
                or CreateEntityKeyRequest or AddSolutionComponentRequest or UpdateAttributeRequest)
            {
                Assert.True(File.Exists(Path.Combine(root, "before-metadata.json")));
                Assert.True(File.Exists(Path.Combine(root, "before-ui-metadata-baseline.json")));
                return ui.Execute(request);
            }
            Assert.True(request.RequestName.StartsWith("Retrieve", StringComparison.Ordinal) || request is WhoAmIRequest or QueryExpressionToFetchXmlRequest,
                request.RequestName);
            return ui.Execute(request);
        }

        /// <summary>依實際請求來源重新構造欄位，標籤錯誤可只存在於第二精確來源或兩個 wire 來源。</summary>
        private PicklistAttributeMetadata Choice(bool pending, bool precise)
        {
            var row = new PicklistAttributeMetadata
            {
                MetadataId = choiceId, LogicalName = "new_lifecyclestatus", IsSecured = false,
                RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.None),
                OptionSet = new OptionSetMetadata { IsGlobal = false }
            };
            SchemaMetadataTests.MetadataService.SetResponse(row, "IsManaged", false);
            if (pending && (fault == "pending-metadata" || fault == "metadata-before-publish" && Inserts.Count != 0))
                row.Description = new Label("未核定欄位摘要", 1028);
            foreach (var value in pending ? working : Published)
            {
                var drift = precise && !pending && ((fault == "old-label" && value.Key == 100000001) ||
                    (fault == "post-label" && Publications.Count != 0 && value.Key == 100000008));
                row.OptionSet.Options.Add(new OptionMetadata(new Label(drift ? "錯誤" : value.Value, 1028), value.Key));
            }
            return row;
        }

        /// <summary>完整表與投影來源從同一合成欄重新取得，中繼資料回應不授權寫入。</summary>
        private void SetChoice(bool pending) =>
            SchemaMetadataTests.MetadataService.SetResponse(account, "Attributes", priorAttributes.Append(Choice(pending, false)).ToArray());

        /// <summary>只加入一筆合成的待發布 account 既有 UI 漂移，正式引擎必須拒絕發布。</summary>
        private void AddPendingForm()
        {
            var id = Guid.NewGuid();
            ui.PendingForms.Add(new Entity("systemform", id)
            {
                ["formid"] = id, ["objecttypecode"] = "account", ["name"] = "合成待發布表單",
                ["type"] = new OptionSetValue(2), ["formactivationstate"] = new OptionSetValue(1),
                ["ismanaged"] = false, ["formxml"] = "<form/>"
            });
        }

        /// <summary>轉交原來的受限唯讀資料查詢。</summary>
        public EntityCollection RetrieveMultiple(QueryBase query) => ui.RetrieveMultiple(query);

        /// <summary>轉交原來的受限唯讀正式主鍵查詢。</summary>
        public Entity Retrieve(string name, Guid id, ColumnSet columns) => ui.Retrieve(name, id, columns);

        /// <summary>只在平台合成案例交 UI 替身建立核定的檢視，不直接建立業務列。</summary>
        public Guid Create(Entity entity) => platform && entity.LogicalName == "savedquery" ? ui.Create(entity)
            : throw new InvalidOperationException("非預期 SDK Create。");

        /// <summary>拒絕任何直接資料更新。</summary>
        public void Update(Entity entity) => throw new InvalidOperationException("非預期 SDK Update。");

        /// <summary>拒絕任何直接資料刪除。</summary>
        public void Delete(string name, Guid id) => throw new InvalidOperationException("非預期 SDK Delete。");

        /// <summary>拒絕任何直接關聯寫入。</summary>
        public void Associate(string name, Guid id, Relationship relationship, EntityReferenceCollection related) =>
            throw new InvalidOperationException("非預期 SDK Associate。");

        /// <summary>拒絕任何直接解除關聯。</summary>
        public void Disassociate(string name, Guid id, Relationship relationship, EntityReferenceCollection related) =>
            throw new InvalidOperationException("非預期 SDK Disassociate。");
    }
}
