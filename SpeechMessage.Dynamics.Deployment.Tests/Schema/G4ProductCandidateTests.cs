/*
 * 檔案整體說明
 *
 * 目的與定位：保護 G4-0 平台層及產品選項各自的部署契約。
 * 主要流程：核對規劃書的七表八鍵、五份公用檢視和既有七個生命週期標籤；將同一平台候選
 * 交正式規劃器，使用三個合成測試複本基線驗只新增。注入錯誤複本、缺前期結構、選項漂移及改寫 UI。
 * CLI 測試經正常入口驗兩範圍分流、發布讀回及套用的零連線拒絕。生命週期另注入錯誤或重複標籤、正式欄 ID 漂移，以及雙來源同型別的選項數值漂移，必須拒絕。只接受合成 SDK 回應。
 * 隔離與生命週期：每案獨占 SDK 替身及輸出，lease 由命令歸還，測試關閉 writer 後清除專用暫存目錄。
 * 所有 SDK 資料都是合成中繼資料，無網路、憑證或真實租戶列。
 * 驗證：明確區分規劃、索引宣告與實機拒重，後者需有已發布三複本與實機證據。
 */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessage.Dynamics.Deployment.Tests.Ui;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>使用獨立規劃書資料及正式規劃器核對離線批次，不建立連線。</summary>
public sealed class G4ProductCandidateTests
{
    /// <summary>三產品使用同一候選，預設分層仍不載入第十二階段。</summary>
    [Fact]
    public void G4_Tracks_Exactly_Seven_New_Platform_Tables()
    {
        string[] expected =
        [
            "new_billingperiod", "new_billingcharge", "new_billingcontact", "new_paymentattempt",
            "new_quotamonth", "new_quotaledger", "new_platformquotasnapshot"
        ];
        var root = DeploymentCli.FindRepositoryRoot();
        var candidate = Platform("goodshepherd20");
        Assert.Equal(expected, candidate.Entities.Select(entity => entity.LogicalName));
        Assert.Equal(12, candidate.ActivePhase);
        Assert.Equal(8, candidate.Entities.Sum(entity => entity.Keys.Count));
        foreach (var organization in new[] { "goodshepherd20", "construction", "association" })
        {
            Assert.Equal(SchemaFiles.Hash(candidate), SchemaFiles.Hash(Platform(organization)));
            Assert.DoesNotContain(SchemaFiles.LoadForOrganization(root, organization).Entities,
                entity => expected.Contains(entity.LogicalName));
        }
        Assert.Throws<InvalidDataException>(() => Platform("goodshepherdback"));
        Assert.Throws<InvalidDataException>(() => SchemaFiles.LoadG4LifecyclePhase(root, "construction"));
        Assert.Throws<InvalidDataException>(() => SchemaFiles.LoadG4LifecyclePhase(root, "association"));
    }

    /// <summary>逐一核對兩個扣款鍵，不允許用一個合併鍵取代兩種不同的唯一性。</summary>
    [Fact]
    public void G4_PaymentAttempt_Requires_Two_Independent_Database_Keys()
    {
        var definition = Platform("goodshepherd20");
        var payment = Assert.Single(definition.Entities, item => item.LogicalName == "new_paymentattempt");
        Assert.Equal("OrganizationOwned", payment.OwnershipType);
        Assert.True(payment.Audit);
        Assert.Equal(2, payment.Keys.Count);
        Assert.Equal("new_merchantorderno", Assert.Single(payment.Keys[0].Attributes));
        Assert.Equal("new_billingperiodid,new_attemptno", string.Join(',', payment.Keys[1].Attributes));
        Assert.Equal(40, Assert.Single(payment.Fields, field => field.LogicalName == "new_merchantorderno").MaxLength);
        Assert.Equal("new_tenantid", Assert.Single(payment.Fields, field => field.Target == "account" && field.Required).LogicalName);
        Assert.Throws<InvalidDataException>(() => SchemaFiles.Validate(definition with
        {
            Entities = definition.Entities.Select(entity => entity == payment
                ? payment with { Keys = [payment.Keys[0]] } : entity).ToArray()
        }));
    }

    /// <summary>確認平台計畫的全部操作只落新表；同名錯複本與少目標表均不進入計畫。</summary>
    /// <param name="organization">規劃核定的測試複本。</param>
    /// <param name="identifier">原盤點的測試組織正式 GUID。</param>
    [Theory]
    [InlineData("goodshepherd20", "ec4d281b-bbe7-f111-8cce-00155d007916")]
    [InlineData("construction", "9fec0fec-d8e7-f111-8cce-00155d007916")]
    [InlineData("association", "8b55234c-f7e7-f111-8cce-00155d007916")]
    public void G4_Platform_Plan_Only_Adds_Approved_Tables(string organization, string identifier)
    {
        var definition = Platform(organization);
        var before = Baseline(organization, new Guid(identifier));
        var hash = SchemaFiles.HashValue(before);
        var plan = SchemaPlanner.Create(definition, before, DateTimeOffset.UnixEpoch);
        SchemaPlanner.ValidatePlan(plan, definition, before);
        Assert.Equal(hash, SchemaFiles.HashValue(before));
        Assert.Equal(7, plan.Operations.Count(operation => operation.Kind == "CreateEntity"));
        Assert.Equal(8, plan.Operations.Count(operation => operation.Kind == "CreateKey"));
        Assert.Equal(2, plan.Operations.Count(operation => operation.Kind == "CreateKey" && operation.Entity == "new_paymentattempt"));
        Assert.All(plan.Operations, operation =>
        {
            Assert.True(G4ProductPhase.IsPlatformTable(operation.Entity));
            Assert.True(operation.Kind is "CreateEntity" or "CreateAttribute" or "CreateLookup" or "CreateKey"
                or "IncludeEntity" or "IncludeAttribute" or "IncludeKey");
        });
        Assert.Throws<InvalidDataException>(() => SchemaPlanner.Create(definition,
            before with { OrganizationId = Guid.NewGuid() }, DateTimeOffset.UnixEpoch));
        Assert.Throws<InvalidDataException>(() => SchemaPlanner.Create(definition, before with
        {
            Entities = before.Entities.Where(entity => entity.LogicalName != "new_linechannel").ToArray()
        }, DateTimeOffset.UnixEpoch));
        if (organization == "goodshepherd20")
            Assert.Throws<InvalidDataException>(() => SchemaPlanner.Create(definition, before with
            {
                Entities = before.Entities.Where(entity => entity.LogicalName != "new_leavetype").ToArray()
            }, DateTimeOffset.UnixEpoch));
    }

    /// <summary>以既有七值與標籤核對只追加、已完成重算為零、單一重試缺項和不相容快照拒絕。</summary>
    [Fact]
    public void Lifecycle_NewOptions_ExistingValuesUnchanged()
    {
        var root = DeploymentCli.FindRepositoryRoot();
        var source = SchemaFiles.LoadG4LifecyclePhase(root, "goodshepherd20");
        var actual = source.Entities[0].Fields[0].Options;
        Assert.Equal("申請中、待啟用、試用中、進行中、待配發名額、保留中、已結束、欠費、暫停",
            string.Join('、', actual.Select(item => item.Label)));
        Assert.Equal(Enumerable.Range(100000000, 9), actual.Select(item => item.Value));
        var before = Baseline("goodshepherd20", new Guid("ec4d281b-bbe7-f111-8cce-00155d007916"));
        var beforeHash = SchemaFiles.HashValue(before);
        var plan = SchemaPlanner.Create(source, before, DateTimeOffset.UnixEpoch);
        Assert.Equal(beforeHash, SchemaFiles.HashValue(before));
        Assert.Equal(2, plan.Operations.Count);
        Assert.All(plan.Operations, operation =>
        {
            Assert.Equal("AddOptionValue", operation.Kind);
            Assert.Equal("account", operation.Entity);
            Assert.Equal("new_lifecyclestatus", operation.Name);
            Assert.Equal(before.Entities[0].Fields[0].Id, operation.Id);
        });
        Assert.Equal(100000007, plan.Operations[0].OptionValue);
        Assert.Equal("欠費", plan.Operations[0].OptionLabel);
        Assert.Equal(100000008, plan.Operations[1].OptionValue);
        Assert.Equal("暫停", plan.Operations[1].OptionLabel);
        Assert.Empty(SchemaPlanner.Create(source, WithOptions(before, Enumerable.Range(100000000, 9).ToArray()),
            DateTimeOffset.UnixEpoch).Operations);
        Assert.Equal(100000008, Assert.Single(SchemaPlanner.Create(source,
            WithOptions(before, Enumerable.Range(100000000, 8).ToArray()), DateTimeOffset.UnixEpoch).Operations).OptionValue);
        Assert.Throws<InvalidDataException>(() => SchemaPlanner.Create(source,
            WithOptions(before, Enumerable.Range(100000001, 7).ToArray()), DateTimeOffset.UnixEpoch));
        Assert.Throws<InvalidDataException>(() => SchemaPlanner.Create(source,
            WithOptions(before, [.. Enumerable.Range(100000000, 7), 100000011]), DateTimeOffset.UnixEpoch));
        Assert.Throws<InvalidDataException>(() => SchemaPlanner.Create(source, before with { Components = [] },
            DateTimeOffset.UnixEpoch));
        Assert.Throws<InvalidDataException>(() => SchemaPlanner.Create(source,
            Baseline("construction", new Guid("9fec0fec-d8e7-f111-8cce-00155d007916")), DateTimeOffset.UnixEpoch));
    }

    /// <summary>驗三份指定營運檢視的業務條件及邊界，並拒絕更新同名既有檢視。</summary>
    [Fact]
    public void G4_Views_Generate_Exact_Operations_Filters_And_Refuse_Existing_Changes()
    {
        var definition = Platform("goodshepherd20");
        Assert.Equal(5, definition.Views.Count);
        foreach (var view in definition.Views)
        {
            Assert.False(view.IsDefault);
            var xml = ViewDefinitions.Generate(definition, view, objectTypeCode: 12345);
            Assert.Equal(0, xml.QueryType);
            Assert.Equal(view.Entity + "id", XDocument.Parse(xml.LayoutXml).Descendants("row").Single().Attribute("id")?.Value);
        }
        var unknown = Assert.Single(definition.Views, view => view.Entity == "new_paymentattempt");
        Assert.Equal("100000002,100000003", string.Join(',', Condition(definition, unknown).Elements("value").Select(item => item.Value)));
        var arrears = Assert.Single(definition.Views, view => view.Entity == "new_billingperiod");
        Assert.Equal("100000003,100000004", string.Join(',', Condition(definition, arrears).Elements("value").Select(item => item.Value)));
        var usage = Assert.Single(definition.Views, view => view.Entity == "new_platformquotasnapshot");
        Assert.Equal("ge", Condition(definition, usage).Attribute("operator")?.Value);
        Assert.Equal("300", Condition(definition, usage).Attribute("value")?.Value);
        Assert.Throws<InvalidDataException>(() => ViewDefinitions.Generate(definition, usage with { Name = "未核准" }));
        var id = Guid.NewGuid();
        var plan = new UiViewPlan("SpeechMessagePlatformUi", "goodshepherd20", "1.0.0.0", id, "",
            [new UiViewTarget(unknown, id, "", true, false)], 1);
        Assert.Throws<InvalidDataException>(() => UiViewDeployment.RequireProductAddOnly(definition, plan));
    }

    /// <summary>驗證直接呼叫引擎也不能使用本階段計畫進行套用或稽核修正。</summary>
    [Theory]
    [InlineData("12-platform")]
    [InlineData("12-lifecycle")]
    public void G4_Writes_And_Audit_Completion_Are_Rejected_Before_Sdk(string phase)
    {
        var catalog = OrganizationCatalog.LoadDefault();
        var service = new SchemaMetadataTests.MetadataService();
        var engine = new SchemaDeploymentEngine(service, AppContext.BaseDirectory, TimeProvider.System,
            catalog.GetTest("goodshepherd20"), catalog);
        var before = Baseline("goodshepherd20", new Guid("ec4d281b-bbe7-f111-8cce-00155d007916"));
        var definition = phase == "12-platform" ? Platform("goodshepherd20")
            : SchemaFiles.LoadG4LifecyclePhase(DeploymentCli.FindRepositoryRoot(), "goodshepherd20");
        var plan = SchemaPlanner.Create(definition, before, DateTimeOffset.UnixEpoch);
        Assert.Throws<InvalidDataException>(() => engine.Apply(plan, definition, default));
        Assert.Throws<InvalidDataException>(() => engine.CompleteCreatedAudits(plan, before, definition, default));
        Assert.Equal(0, service.Calls);
        Assert.Equal(0, service.Writes);
    }

    /// <summary>三個核定複本可走正常命令入口產生七表八鍵與五檢視候選，讀回有差異時回 1 且從未寫入。</summary>
    [Theory]
    [InlineData("goodshepherd20", "ec4d281b-bbe7-f111-8cce-00155d007916")]
    [InlineData("construction", "9fec0fec-d8e7-f111-8cce-00155d007916")]
    [InlineData("association", "8b55234c-f7e7-f111-8cce-00155d007916")]
    public void G4_Platform_Cli_Plans_And_Verifies_Approved_Test_Organizations(string organization, string identifier)
    {
        using var fixture = new CliFixture();
        var store = new SchemaEngineTests.Store(fixture.Root) { OrganizationName = organization, OrganizationId = new Guid(identifier) };
        var baseline = Baseline(organization, store.OrganizationId);
        ConfigureCliMetadata(store, baseline);
        var service = new UiViewDeploymentTests.UiService(fixture.Root, store);
        var connector = new CliConnector(service, organization);
        Assert.Equal(0, fixture.Run(connector, "plan", "--org", organization, "--phase", "12-platform"));
        var plan = fixture.ReadPlan();
        Assert.Equal(baseline.OrganizationId, plan.OrganizationId);
        Assert.Equal(SchemaFiles.Hash(Platform(organization)), plan.SchemaHash);
        Assert.Equal(7, plan.Operations.Count(operation => operation.Kind == "CreateEntity"));
        Assert.Equal(8, plan.Operations.Count(operation => operation.Kind == "CreateKey"));
        Assert.All(plan.Operations, operation => Assert.True(G4ProductPhase.IsPlatformTable(operation.Entity)));
        Assert.Equal(5, plan.Ui!.Views.Count);
        Assert.Equal(1, fixture.Run(connector, "verify", "--org", organization, "--phase", "12-platform"));
        Assert.Contains("Schema differs from the definition", fixture.Output.ToString(), StringComparison.Ordinal);
        Assert.Equal(2, connector.Opened);
        Assert.Equal(2, connector.Returned);
        Assert.Equal(0, store.WriteCount);
        Assert.Equal(0, store.Writes);
        Assert.Equal(0, service.UiWrites);
    }

    /// <summary>生命週期計畫只使用產品清單，且驗證時即使有兩筆未發布選項，也只能採認已發布結果。</summary>
    [Fact]
    public void G4_Lifecycle_Cli_Verifies_Only_Published_Choices()
    {
        const string organization = "goodshepherd20";
        using var fixture = new CliFixture();
        var store = new LifecycleMetadata { OrganizationName = organization, OrganizationId = new Guid("ec4d281b-bbe7-f111-8cce-00155d007916") };
        var baseline = Baseline(organization, store.OrganizationId);
        ConfigureCliMetadata(store, baseline);
        store.SetChoiceCount(7);
        var connector = new CliConnector(store, organization);
        Assert.Equal(0, fixture.Run(connector, "plan", "--org", organization, "--phase", "12-lifecycle"));
        var plan = fixture.ReadPlan();
        Assert.Equal(SchemaFiles.Hash(SchemaFiles.LoadG4LifecyclePhase(DeploymentCli.FindRepositoryRoot(), organization)), plan.SchemaHash);
        Assert.Null(plan.Ui);
        Assert.Equal(new int?[] { 100000007, 100000008 }, plan.Operations.Select(operation => operation.OptionValue));
        Assert.All(plan.Operations, operation =>
        {
            Assert.Equal("AddOptionValue", operation.Kind);
            Assert.Equal("account", operation.Entity);
            Assert.Equal(store.ChoiceId, operation.Id);
        });

        store.SetChoiceCount(9);
        Assert.Equal(1, fixture.Run(connector, "verify", "--org", organization, "--phase", "12-lifecycle"));
        store.PublishedChoiceCount = 9;
        Assert.Equal(0, fixture.Run(connector, "verify", "--org", organization, "--phase", "12-lifecycle"));
        Assert.Collection(store.RetrieveAsIfPublished, Assert.True, Assert.False, Assert.False);
        Assert.Collection(store.AttributeReadSources, Assert.True, Assert.False, Assert.False);
        Assert.Equal(3, connector.Opened);
        Assert.Equal(3, connector.Returned);
        Assert.Equal(0, store.Writes);
    }

    /// <summary>
    /// 已發布驗收必須查對同一正式欄位及 LCID 1028。保持規劃快照的數字不變，
    /// 注入標籤、身分或精確欄讀回不一致，驗證零寫入且保留拒絕原因。
    /// </summary>
    [Theory]
    [InlineData("old-label")]
    [InlineData("new-label")]
    [InlineData("wrong-field")]
    [InlineData("duplicate-label")]
    [InlineData("different-options")]
    public void G4_Lifecycle_Verify_Rejects_Labels_Identity_Or_Source_Drift(string fault)
    {
        const string organization = "goodshepherd20";
        using var fixture = new CliFixture();
        var catalog = OrganizationCatalog.LoadDefault();
        var store = new LifecycleMetadata
        {
            OrganizationName = organization, OrganizationId = new Guid("ec4d281b-bbe7-f111-8cce-00155d007916"),
            PublishedChoiceCount = 9, AttributeFault = fault
        };
        ConfigureCliMetadata(store, Baseline(organization, store.OrganizationId));
        var engine = new SchemaDeploymentEngine(store, fixture.Root, TimeProvider.System, catalog.GetTest(organization), catalog);
        var definition = SchemaFiles.LoadG4LifecyclePhase(DeploymentCli.FindRepositoryRoot(), organization);

        Assert.Throws<InvalidDataException>(() => engine.Verify(definition, default));
        Assert.False(Assert.Single(store.AttributeReadSources));
        Assert.Equal(0, store.Writes);
    }

    /// <summary>平台套用、錯範圍、模糊階段及稽核補正不得開連線。</summary>
    [Theory]
    [InlineData("apply", "goodshepherd20", "12-platform", true)]
    [InlineData("apply", "goodshepherd20", "12-lifecycle-persistence", true)]
    [InlineData("apply", "construction", "12-platform", true)]
    [InlineData("apply", "association", "12-platform", true)]
    [InlineData("apply", "construction", "12-lifecycle", false)]
    [InlineData("plan", "association", "12-lifecycle", false)]
    [InlineData("verify", "construction", "12-lifecycle", false)]
    [InlineData("plan", "goodshepherdback", "12-platform", false)]
    [InlineData("verify", "goodshepherdback", "12-lifecycle", false)]
    [InlineData("plan", "goodshepherd20", "12", false)]
    [InlineData("complete-created-audit", "goodshepherd20", "12-platform", false)]
    public void G4_Cli_Rejects_Writes_And_Unapproved_Scopes_Before_Connection(string command, string organization, string phase, bool held)
    {
        using var fixture = new CliFixture();
        var connector = new CliConnector(null, organization);
        var args = new List<string> { command, "--org", organization, "--phase", phase };
        if (command is "apply" or "complete-created-audit")
            args.AddRange(["--plan", "unread-plan.json"]);
        if (command == "complete-created-audit") args.AddRange(["--before", "unread-before.json"]);
        Assert.Equal(2, fixture.Run(connector, args.ToArray()));
        Assert.Equal(0, connector.Opened);
        Assert.Equal(0, connector.Returned);
        Assert.Empty(Directory.EnumerateFileSystemEntries(fixture.Root));
        if (held)
        {
            var expected = phase == "12-lifecycle-persistence"
                ? "CR-A-015 lifecycle persistence remains a read-only candidate until its D365 contract is approved."
                : "G4 phase 12 apply requires verified published prerequisites and server wire references";
            Assert.Contains(expected, fixture.Output.ToString(), StringComparison.Ordinal);
        }
    }

    /// <summary>首次七表命令缺精確核定雜湊、非指定複本或計畫越界時，零連線及零產物。</summary>
    /// <param name="organization">由非測試服務或錯複本故障注入取得的組織輸入。</param>
    /// <param name="hash">缺少、錯形狀或在授權目錄外的計畫雜湊。</param>
    [Theory]
    [InlineData("goodshepherd20", "")]
    [InlineData("goodshepherd20", "xyz")]
    [InlineData("construction", "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("association", "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("goodshepherd20", "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public void G4_Platform_First_Apply_Rejects_Unreviewed_Inputs_Before_Connection(string organization, string hash)
    {
        using var fixture = new CliFixture();
        var connector = new CliConnector(null, organization);
        var args = new List<string> { "apply", "--org", organization, "--phase", "12-platform-first", "--plan", "outside.json" };
        if (hash.Length != 0) args.AddRange(["--plan-sha256", hash]);
        Assert.Equal(2, fixture.Run(connector, args.ToArray()));
        Assert.Equal(0, connector.Opened);
        Assert.Equal(0, connector.Returned);
        Assert.Empty(Directory.EnumerateFileSystemEntries(fixture.Root));
    }

    /// <summary>把獨立合成基線的正式 ID、方案與查閱名稱裝入一次性 SDK 讀取替身。</summary>
    private static void ConfigureCliMetadata(SchemaMetadataTests.MetadataService store, SchemaSnapshot baseline)
    {
        store.Entities.Clear();
        foreach (var table in baseline.Entities)
        {
            var metadata = SchemaMetadataTests.MetadataService.BaseEntity(table.LogicalName, table.PrimaryName);
            metadata.MetadataId = table.Id;
            store.Entities.Add(metadata);
        }
        var publisher = Assert.Single(baseline.Publishers);
        store.PublisherRows.Add(new Entity("publisher", publisher.Id)
        {
            ["uniquename"] = publisher.Name, ["customizationprefix"] = publisher.Prefix
        });
        store.SolutionRows.Add(new Entity("solution", Assert.Single(baseline.Solutions).Id)
        {
            ["uniquename"] = "SpeechMessageCore", ["ismanaged"] = false, ["publisherid"] = new EntityReference("publisher", publisher.Id)
        });
        foreach (var component in baseline.Components)
            store.ComponentRows.Add(new Entity("solutioncomponent", component.Id)
            {
                ["componenttype"] = new OptionSetValue(component.Type), ["objectid"] = component.ObjectId
            });
    }

    /// <summary>每個命令案例獨占暫存輸出與 writer，結束時先關閉 writer，再刪除專用目錄。</summary>
    private sealed class CliFixture : IDisposable
    {
        internal string Root { get; } = Directory.CreateTempSubdirectory("g4-cli-").FullName;
        internal StringWriter Output { get; } = new();

        /// <summary>走真正部署路由，例外留給測試框架，產物根只用本案目錄。</summary>
        internal int Run(CliConnector connector, params string[] args)
        {
            var failures = new List<Exception>();
            var exit = DeploymentCli.Run(args, connector, Output, failures.Add, Root);
            Assert.Empty(failures);
            return exit;
        }

        /// <summary>以正式計畫讀取器開啟本案唯一計畫，完成後釋放檔案。</summary>
        internal SchemaPlan ReadPlan() =>
            SchemaFiles.ReadPlan(Assert.Single(Directory.EnumerateFiles(Root, "schema-plan.json", SearchOption.AllDirectories)));

        /// <summary>所有同步 lease 已歸還，清除本案輸出與暫存資料。</summary>
        public void Dispose() { Output.Dispose(); Directory.Delete(Root, recursive: true); }
    }

    /// <summary>只為指定合成組織借出一次性 SDK 租約，負例配置為零連線並獨立計數。</summary>
    private sealed class CliConnector(IOrganizationService? service, string expectedOrganization) : IOrganizationConnector
    {
        internal int Opened { get; private set; }
        internal int Returned { get; private set; }

        /// <summary>拒絕其他組織，確定每次借用都經產品入口歸還。</summary>
        public OrganizationLease Connect(string organization)
        {
            Opened++;
            Assert.Equal(expectedOrganization, organization);
            return new OrganizationLease(Assert.IsAssignableFrom<IOrganizationService>(service), () => Returned++);
        }
    }

    /// <summary>只回應生命周期合成中繼資料，分別追蹤已發布及含未發布的讀回旗標。</summary>
    private sealed class LifecycleMetadata : SchemaMetadataTests.MetadataService
    {
        internal Guid ChoiceId => Assert.IsType<PicklistAttributeMetadata>(Entities[0].Attributes[0]).MetadataId!.Value;
        internal int PublishedChoiceCount { get; set; } = 7;
        internal List<bool> RetrieveAsIfPublished { get; } = new();
        /// <summary>只記測試案例正式欄讀回使用的已發布旗標，避免其他來源冒充產品驗收。</summary>
        internal List<bool> AttributeReadSources { get; } = new();
        /// <summary>只影響獨立欄位讀回，完整快照仍維持原形，模擬兩來源間的漂移。</summary>
        internal string? AttributeFault { get; init; }
        private static readonly string[] Labels = ["申請中", "待啟用", "試用中", "進行中", "待配發名額", "保留中", "已結束", "欠費", "暫停"];
        private int candidateChoiceCount;

        /// <summary>只改合成候選的選項數量，正式欄 ID 沿用基線方案成員。</summary>
        internal void SetChoiceCount(int count) => candidateChoiceCount = count;

        /// <summary>依要求的正式 RetrieveAsIfPublished 旗標選擇來源，保留讀回欄位與方案成員的同一身分。</summary>
        public override OrganizationResponse Execute(OrganizationRequest request)
        {
            if (request is RetrieveAttributeRequest attribute)
            {
                Assert.Equal("account", attribute.EntityLogicalName);
                Assert.Equal("new_lifecyclestatus", attribute.LogicalName);
                AttributeReadSources.Add(attribute.RetrieveAsIfPublished);
                var choice = Choice(attribute.RetrieveAsIfPublished, AttributeFault);
                return new RetrieveAttributeResponse { Results = { ["AttributeMetadata"] = choice } };
            }
            if (request is RetrieveAllEntitiesRequest read)
            {
                RetrieveAsIfPublished.Add(read.RetrieveAsIfPublished);
                SetResponse(Entities[0], "Attributes", new AttributeMetadata[] { Choice(read.RetrieveAsIfPublished, null) });
            }
            return base.Execute(request);
        }

        /// <summary>逐次構造不同的合成讀回，不讓注入的漂移改寫先前取得的原來源。</summary>
        private PicklistAttributeMetadata Choice(bool candidate, string? fault)
        {
            var count = candidate ? candidateChoiceCount : PublishedChoiceCount;
            var lifecycle = new PicklistAttributeMetadata
            {
                MetadataId = fault == "wrong-field" ? Guid.NewGuid() :
                    ComponentRows.Single(row => row.GetAttributeValue<OptionSetValue>("componenttype").Value == 2)
                        .GetAttributeValue<Guid>("objectid"),
                LogicalName = "new_lifecyclestatus", OptionSet = new OptionSetMetadata { IsGlobal = false },
                IsSecured = false, RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.None)
            };
            SetResponse(lifecycle, "IsManaged", false);
            if (fault == "different-options") count--;
            for (var index = 0; index < count; index++)
            {
                var text = fault == "old-label" && index == 1 || fault == "new-label" && index == 8
                    ? "未核定標籤" : Labels[index];
                var label = new Label(text, 1028);
                if (fault == "duplicate-label" && index == 2) label.LocalizedLabels.Add(new LocalizedLabel(text, 1028));
                lifecycle.OptionSet.Options.Add(new OptionMetadata(label, 100000000 + index));
            }
            return lifecycle;
        }
    }

    /// <summary>讀取此測試明確選定的組織候選，沒有任何外部服務。</summary>
    private static SchemaDefinition Platform(string organization) =>
        SchemaFiles.LoadG4PlatformPhase(DeploymentCli.FindRepositoryRoot(), organization);

    /// <summary>從正式 XML 產生器讀出單一業務篩選，錯誤或多餘條件都會失敗。</summary>
    private static XElement Condition(SchemaDefinition definition, SchemaView view) =>
        Assert.Single(XDocument.Parse(ViewDefinitions.Generate(definition, view).FetchXml).Descendants("condition"));

    /// <summary>在同一份合成快照只替換選項純值，保留原欄位正式身分。</summary>
    private static SchemaSnapshot WithOptions(SchemaSnapshot before, IReadOnlyList<int> options) =>
        before with
        {
            Entities = before.Entities.Select(entity => entity.LogicalName == "account"
                ? entity with { Fields = [entity.Fields[0] with { Options = options }] } : entity).ToArray()
        };

    /// <summary>獨立建立單次前期快照及正式欄位組合，使用合成中繼資料 ID、沒有客戶或付款資料。</summary>
    private static SchemaSnapshot Baseline(string organization, Guid organizationId)
    {
        var publisher = new SchemaPublisherState(Guid.NewGuid(), "SpeechMessagePublisher", "new");
        var field = new SchemaFieldState(Guid.NewGuid(), "new_lifecyclestatus", "choice", null, "None",
            false, [], "", "", Enumerable.Range(100000000, 7).ToArray(), false) { ChoiceIsGlobal = false };
        var account = Target("account") with { Fields = [field] };
        var entities = new List<SchemaEntityState> { account, Target("contact"), Target("new_linechannel") };
        if (organization == "goodshepherd20")
            entities.AddRange(SchemaFiles.LoadG3ProductPhase(DeploymentCli.FindRepositoryRoot()).Entities
                .Select(entity => Target(entity.LogicalName)));
        return new SchemaSnapshot
        {
            Organization = organization, OrganizationId = organizationId, Version = "9.1", LanguageCode = 1028,
            Entities = entities, Solutions = [new(Guid.NewGuid(), "SpeechMessageCore", false, publisher.Id)],
            Publishers = [publisher], Components = [new(Guid.NewGuid(), 1, account.Id), new(Guid.NewGuid(), 2, field.Id)]
        };
    }

    /// <summary>產生一份僅包含名稱與合成身分的既有表，用於跨階段查閱測試。</summary>
    private static SchemaEntityState Target(string entity) =>
        new(Guid.NewGuid(), entity, entity + "id", "new_name", "UserOwned", true, true, false, [], []);
}
