/*
檔案整體說明
目的與定位：保護 G5 問卷三表的離線資料結構與只讀重播，避免匿名答案被加入人、時間或其他可回連欄位。
主要功能與流程：從正式清單載入第 13 階段，透過合成 metadata 核對完整零變更、缺前期拒絕、
新欄故障與索引未完成。測試使用工具的正式規劃器及 XML 產生器，不替換驗證本身。
使用邊界與維護：全部輸入是各案例擁有的合成定義，無組織連線、秘密、業務列或背景工作。
合成的 Active 索引只驗證規劃器語意，不代表 D365 或 SQL 真實拒重。
*/
using System;
using System.IO;
using System.Linq;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>測試書面規劃中的明確欄位、隱私約束、發布選項與重播失敗路徑。</summary>
public sealed class G5ProductCandidateTests(ITestOutputHelper output)
{
    /// <summary>問卷答案只有問卷自身的關聯、一次性代碼、週鍵與區桶，且無支援匿名反查的檢視欄。</summary>
    [Fact]
    public void Survey_Answer_HasNoContactLookup()
    {
        var definition = Load();
        Assert.Equal(13, definition.ActivePhase);
        var answer = Assert.Single(definition.Entities, entity => entity.LogicalName == "new_surveyanswer");
        Assert.Equal("OrganizationOwned", answer.OwnershipType);
        Assert.False(answer.Audit);
        Assert.Equal("new_answers,new_groupbucket,new_name,new_responsetoken,new_surveyid,new_weekkey",
            string.Join(',', answer.Fields.Select(field => field.LogicalName).Order(StringComparer.Ordinal)));
        var surveyLookup = Assert.Single(answer.Fields, field => field.Type == "lookup");
        Assert.Equal("new_survey", surveyLookup.Target);
        Assert.Equal("new_surveyid,new_responsetoken", string.Join(',', Assert.Single(answer.Keys).Attributes));
        var view = Assert.Single(definition.Views, view => view.Entity == answer.LogicalName);
        Assert.Equal("new_surveyid", Assert.Single(view.Columns));
        Assert.Empty(view.Order);
        Assert.DoesNotContain(definition.Forms, form => form.Entity == answer.LogicalName);
    }

    /// <summary>在獨立建成的完整合成結構對原定義再規劃，零新增與零等待索引需同時成立。</summary>
    [Fact]
    public void Replay_Plan_NoChanges()
    {
        var definition = Load();
        var snapshot = CreateSnapshot(includeSurvey: true);
        var plan = SchemaPlanner.Create(definition, snapshot, DateTimeOffset.UnixEpoch);
        Assert.Empty(plan.Operations);
        Assert.Empty(plan.PendingKeys);
        Assert.Equal(plan.Sha256, SchemaPlanner.Create(definition, snapshot, DateTimeOffset.UnixEpoch).Sha256);
        SchemaPlanner.ValidatePlan(plan, definition, snapshot);
    }

    /// <summary>未知 G4 前置與額外可回連身分欄必須使整份計畫停止。</summary>
    [Fact]
    public void G5_Replay_Rejects_Absent_Prior_And_Alternate_Identity_Fields()
    {
        var definition = Load();
        var snapshot = CreateSnapshot(includeSurvey: true);
        var noBilling = snapshot with { Entities = snapshot.Entities.Where(entity => entity.LogicalName != "new_billingperiod").ToArray() };
        Assert.Throws<InvalidDataException>(() => SchemaPlanner.Create(definition, noBilling, DateTimeOffset.UnixEpoch));
        var answer = Assert.Single(snapshot.Entities, entity => entity.LogicalName == "new_surveyanswer");
        foreach (var (name, type, target) in new[] { ("new_contactreference", "lookup", "contact"),
            ("other_identityhash", "string", ""), ("new_precisetime", "datetime", "") })
        {
            var extra = new SchemaFieldState(Guid.NewGuid(), name, type, null, "None", false,
                target.Length == 0 ? [] : [target], "", "", [], false);
            var foreign = answer with { Fields = answer.Fields.Append(extra).ToArray() };
            Assert.Throws<InvalidDataException>(() => SchemaPlanner.Create(definition, snapshot with
            {
                Entities = snapshot.Entities.Select(entity => entity == answer ? foreign : entity).ToArray()
            }, DateTimeOffset.UnixEpoch));
        }
    }

    /// <summary>只有組織核身成功、資料完整且鍵已啟動，才可判斷零差異，部分新增不算通過。</summary>
    [Fact]
    public void G5_Replay_Rejects_Other_Organization_And_Reports_Pending_Index()
    {
        var definition = Load();
        var snapshot = CreateSnapshot(includeSurvey: true);
        Assert.Throws<InvalidDataException>(() => SchemaPlanner.Create(definition,
            snapshot with { OrganizationId = Guid.NewGuid() }, DateTimeOffset.UnixEpoch));
        var plan = SchemaPlanner.Create(definition, snapshot with
        {
            Entities = snapshot.Entities.Select(entity => entity.LogicalName == "new_surveyanswer"
                ? entity with { Keys = entity.Keys.Select(key => key with { Status = "Pending" }).ToArray() }
                : entity).ToArray()
        }, DateTimeOffset.UnixEpoch);
        Assert.Empty(plan.Operations);
        Assert.Equal("new_surveyanswer.new_ak_surveyanswer", Assert.Single(plan.PendingKeys));
    }

    /// <summary>用已核對 G3/G4 但還沒有 G5 的狀態，精確驗只新增的三張表與三把鍵。</summary>
    [Fact]
    public void G5_Initial_Plan_Only_Adds_Three_New_Tables()
    {
        var definition = Load();
        var baseline = CreateSnapshot(includeSurvey: false);
        var plan = SchemaPlanner.Create(definition, baseline, DateTimeOffset.UnixEpoch);
        Assert.Equal("new_survey,new_surveyanswer,new_surveyhandraise",
            string.Join(',', plan.Operations.Where(operation => operation.Kind == "CreateEntity").Select(operation => operation.Entity)));
        Assert.Equal(3, plan.Operations.Count(operation => operation.Kind == "CreateKey"));
        Assert.All(plan.Operations, operation => Assert.StartsWith("new_survey", operation.Entity, StringComparison.Ordinal));
        Assert.Empty(plan.PendingKeys);
    }

    /// <summary>按版控定義重生完整已知清冊與 XML 雜湊，階段 12 缺席須顯示缺項，不能算成完整。</summary>
    [Fact]
    public void G5_Checklist_Regenerates_And_Does_Not_Pass_When_G4_Missing()
    {
        var root = DeploymentCli.FindRepositoryRoot();
        var checklist = G5ReplayChecklist.Render(root, null, null);
        Assert.Equal(checklist, G5ReplayChecklist.Render(root, null, null));
        Assert.Contains("G4-0 階段 12 尚未整合", checklist, StringComparison.Ordinal);
        Assert.Contains("100000003 其他", checklist, StringComparison.Ordinal);
        Assert.Contains("牧養節點主表單", checklist, StringComparison.Ordinal);
        Assert.Contains("FetchXml／LayoutXml SHA-256", checklist, StringComparison.Ordinal);
        var platform = SchemaFiles.LoadG4PlatformPhase(root, G2KeyColumnPhase.Organization);
        var lifecycle = SchemaFiles.LoadG4LifecyclePhase(root, G2KeyColumnPhase.Organization);
        var snapshot = CreateSnapshot(true);
        Assert.Throws<InvalidDataException>(() => G5ReplayChecklist.ReplayMetadata(root, null, null, snapshot));
        Assert.Throws<InvalidDataException>(() => G5ReplayChecklist.ReplayMetadata(root, platform, null, snapshot));
        Assert.Throws<InvalidDataException>(() => G5ReplayChecklist.ReplayMetadata(root, null, lifecycle, snapshot));
        Assert.Throws<InvalidDataException>(() => G5ReplayChecklist.ReplayMetadata(root, lifecycle, platform, snapshot));
    }

    /// <summary>同一快照重跑有序的各期正式定義，保留兩個 G4 scope 的獨立雜湊及零差異。</summary>
    [Fact]
    public void G5_Integrated_Phases_Replay_In_Order_From_One_Snapshot()
    {
        var root = DeploymentCli.FindRepositoryRoot();
        var stages = G5ReplayFixture.Definitions(root);
        var checklist = G5ReplayChecklist.Render(root);
        Assert.Equal(checklist, G5ReplayChecklist.Render(root));
        Assert.Contains("用量對帳差異超過 3%", checklist, StringComparison.Ordinal);
        Assert.Contains("100000007 欠費／100000008 暫停", checklist, StringComparison.Ordinal);
        Assert.DoesNotContain("階段 12 尚未整合", checklist, StringComparison.Ordinal);
        Assert.Contains("G1 第 9 階段綁定與邀請", checklist, StringComparison.Ordinal);
        Assert.Contains("new_gs2linebindingkey`（string，64，欄位稽核）", checklist, StringComparison.Ordinal);
        Assert.Contains("`new_ak_gs2linebinding`（new_gs2linebindingkey）", checklist, StringComparison.Ordinal);
        Assert.Contains("`new_channelid`（lookup，new_linechannel）", checklist, StringComparison.Ordinal);
        Assert.Contains("`new_redeemoperationid`（string，36）", checklist, StringComparison.Ordinal);
        Assert.Contains("`new_redeemersubjectdigest`（string，64）", checklist, StringComparison.Ordinal);
        Assert.Equal(10, stages.Count);
        var snapshot = G5ReplayFixture.CreateComplete(stages);
        var plans = G5ReplayChecklist.ReplayMetadata(root, snapshot);
        Assert.Equal(stages.Select(SchemaFiles.Hash), plans.Select(plan => plan.SchemaHash));
        Assert.Equal(plans.Count, plans.Select(plan => plan.Sha256).Distinct(StringComparer.Ordinal).Count());
        Assert.All(plans, plan =>
        {
            Assert.Empty(plan.Operations);
            Assert.Empty(plan.PendingKeys);
            Assert.Equal(snapshot.OrganizationId, plan.OrganizationId);
        });
        output.WriteLine(checklist);
    }

    /// <summary>已知階段缺少欄、選項或 Active 複合鍵時，不得把部分可重播標成成功。</summary>
    [Theory]
    [InlineData("contact", "new_gs2linebindingkey", "G1 第 9 階段綁定與邀請")]
    [InlineData("contact", "new_ak_gs2linebinding", "G1 第 9 階段綁定與邀請")]
    [InlineData("new_paymentattempt", "new_merchantorderno", "G4-0 第 12 階段平台帳務")]
    [InlineData("account", "new_lifecyclestatus", "G4-0 第 12 階段生命週期選項")]
    [InlineData("new_surveyanswer", "new_ak_surveyanswer", "G5-0 第 13 階段")]
    public void G5_Integrated_Replay_Rejects_Drift_Across_Phases(string target, string name, string expectedStage)
    {
        var root = DeploymentCli.FindRepositoryRoot();
        var stages = G5ReplayFixture.Definitions(root);
        var baseline = G5ReplayFixture.CreateComplete(stages);
        var snapshot = baseline with
        {
            Entities = baseline.Entities.Select(entity => entity.LogicalName != target ? entity : entity with
            {
                Fields = entity.Fields.Where(field => field.LogicalName != name || name == "new_lifecyclestatus")
                    .Select(field => field.LogicalName == name ? field with { Options = field.Options.Take(7).ToArray() } : field).ToArray(),
                Keys = entity.Keys.Select(key => key.LogicalName == name ? key with { Status = "Pending" } : key).ToArray()
            }).ToArray()
        };
        var error = Assert.Throws<InvalidDataException>(() => G5ReplayChecklist.ReplayMetadata(root, snapshot));
        Assert.Contains(expectedStage, error.Message, StringComparison.Ordinal);
    }

    /// <summary>使既有多個產品和階段載入入口保持舊作用範圍，禁止未驗的清單單檔路徑繞過核身。</summary>
    [Fact]
    public void G5_Current_Default_And_Previous_Phases_Exclude_New_Survey_Tables()
    {
        var root = DeploymentCli.FindRepositoryRoot();
        foreach (var organization in new[] { "goodshepherd20", "construction", "association", "goodshepherdback" })
        {
            var existing = SchemaFiles.LoadForOrganization(root, organization);
            Assert.DoesNotContain(existing.Entities, entity => entity.LogicalName.StartsWith("new_survey", StringComparison.Ordinal));
        }
        Assert.DoesNotContain(SchemaFiles.LoadG3ProductPhase(root).Entities,
            entity => entity.LogicalName.StartsWith("new_survey", StringComparison.Ordinal));
        Assert.Throws<InvalidDataException>(() => SchemaFiles.Load(Path.Combine(root, "d365", "schema", "goodshepherd.phase13.schema.json")));
    }

    /// <summary>已發布的匿名關聯不能被手工加入具名表，也不能把系統操作者 lookup 換成 Contact。</summary>
    [Fact]
    public void Survey_Answer_Rejects_Reverse_Lookup_And_Swapped_System_Identity()
    {
        var definition = Load();
        var snapshot = CreateSnapshot(true);
        var reverse = new SchemaFieldState(Guid.NewGuid(), "new_answerreference", "lookup", null, "None",
            false, ["new_surveyanswer"], "", "", [], false);
        var linked = snapshot with { Entities = snapshot.Entities.Select(entity => entity.LogicalName == "new_surveyhandraise"
            ? entity with { Fields = entity.Fields.Append(reverse).ToArray() } : entity).ToArray() };
        Assert.Throws<InvalidDataException>(() => SchemaPlanner.Create(definition, linked, DateTimeOffset.UnixEpoch));
        var swapped = snapshot with { Entities = snapshot.Entities.Select(entity => entity.LogicalName == "new_surveyanswer"
            ? entity with { Fields = entity.Fields.Select(field => field.LogicalName == "createdby"
                ? field with { Targets = ["contact"] } : field).ToArray() } : entity).ToArray() };
        Assert.Throws<InvalidDataException>(() => SchemaPlanner.Create(definition, swapped, DateTimeOffset.UnixEpoch));
    }

    /// <summary>唯讀 scope 禁止任何套用，且相同名稱在非核定測試組織也不能開始連線。</summary>
    [Theory]
    [InlineData("apply", "goodshepherd20", "13-readonly")]
    [InlineData("plan", "construction", "13-readonly")]
    [InlineData("verify", "association", "13-readonly")]
    [InlineData("plan", "goodshepherd20", "13")]
    public void G5_Cli_Rejects_Scope_Before_Using_Connector(string command, string organization, string phase)
    {
        var catalog = OrganizationCatalog.LoadDefault();
        var connector = new RejectConnection();
        using var summary = new StringWriter();
        string[] arguments = command == "apply"
            ? [command, "--org", organization, "--phase", phase, "--plan", "unused-plan.json"]
            : [command, "--org", organization, "--phase", phase];
        var result = SchemaDeploymentCli.Run(arguments, catalog.GetTest(organization), catalog, connector,
            summary, _ => { }, null, null, default);
        Assert.Equal(2, result);
        Assert.Equal(0, connector.Attempts);
    }

    /// <summary>規劃器拒絕修改現有同名答案檢視，並阻擋任何匿名檢視顯露技術欄或回答內容。</summary>
    [Fact]
    public void G5_View_Is_Private_And_Existing_View_Is_Add_Only()
    {
        var definition = Load();
        var view = Assert.Single(definition.Views, row => row.Entity == "new_surveyanswer");
        var xml = ViewDefinitions.Generate(definition, view);
        Assert.DoesNotContain("new_responsetoken", xml.FetchXml, StringComparison.Ordinal);
        Assert.DoesNotContain("new_answers", xml.FetchXml, StringComparison.Ordinal);
        Assert.DoesNotContain("new_groupbucket", xml.FetchXml, StringComparison.Ordinal);
        Assert.DoesNotContain("createdon", xml.FetchXml, StringComparison.Ordinal);
        Assert.DoesNotContain("link-entity", xml.FetchXml, StringComparison.Ordinal);
        var plan = new UiViewPlan("SpeechMessagePlatformUi", "goodshepherd20", "1.0.0.0", Guid.NewGuid(), "",
            [new UiViewTarget(view, Guid.NewGuid(), "", true, true)], 1);
        Assert.Throws<InvalidDataException>(() => UiViewDeployment.RequireProductAddOnly(definition, plan));
        Assert.Throws<InvalidDataException>(() => SchemaFiles.Validate(definition with
        {
            Views = definition.Views.Select(item => item == view ? view with { Columns = ["new_answers"] } : item).ToArray()
        }));
    }

    /// <summary>測試的既有連線邊界替身，記錄任何越界嘗試後立即失敗，原生 SDK 從未建立。</summary>
    private sealed class RejectConnection : IOrganizationConnector
    {
        /// <summary>本案例唯一的嘗試次數。</summary>
        internal int Attempts { get; private set; }

        /// <summary>只用於偵測路由守門錯誤，不讀認證、不開網路資源。</summary>
        public OrganizationLease Connect(string organization)
        {
            Attempts++;
            throw new InvalidOperationException("The G5 candidate gate reached a connector.");
        }
    }

    /// <summary>讀取版控的階段 13 清單，禁止個別測試以 fixture 取代正式定義。</summary>
    private static SchemaDefinition Load() => SchemaFiles.LoadG5ProductPhase(DeploymentCli.FindRepositoryRoot());

    /// <summary>只組成規劃器實際需要的 synthetic metadata；不用自身組織檔或 SDK 完成缺項。</summary>
    private static SchemaSnapshot CreateSnapshot(bool includeSurvey) => G5ReplayFixture.Create(includeSurvey);
}
