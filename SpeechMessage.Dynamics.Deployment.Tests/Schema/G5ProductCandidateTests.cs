/*
檔案整體說明
目的與定位：保護 G5 問卷三表的離線資料結構與只讀重播，避免匿名答案被加入人、時間或其他可回連欄位。
主要功能與流程：從正式清單載入第 13 階段，透過合成 metadata 核對完整零變更、缺前期拒絕、
新欄故障與索引未完成。原生多型查閱由正式欄識別與參照形狀驗證。測試使用原規劃器及 XML 產生器。
另注入續作的缺證據、錯組織、UI 兩來源同時變更與重送，核對固定讀回及送出標記。
使用邊界與維護：全部輸入是各案例擁有的合成定義，無組織連線、秘密、業務列或背景工作。
合成的 Active 索引只驗證規劃器語意，不代表 D365 或 SQL 真實拒重。
*/
using System;
using System.IO;
using System.Linq;
using System.Threading;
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

    /// <summary>七個已知平台系統查閱仍能重播零操作。正式 ID、受管理身分和兩種擁有模式的先行目標一併核對。</summary>
    [Theory]
    [InlineData("asyncoperation", "regardingobjectid", "77987666-ceff-4d2a-91ef-87104bd0e8d7", "None", true)]
    [InlineData("bulkdeletefailure", "regardingobjectid", "4861c672-77ae-4614-9d14-070d0d36ea44", "None", true)]
    [InlineData("mailboxtrackingfolder", "regardingobjectid", "10735212-1df3-4f84-9c85-b4bd573c6127", "None", false)]
    [InlineData("principalobjectattributeaccess", "objectid", "8fcb602f-2bcd-11df-80a6-00137299e1c2", "SystemRequired", true)]
    [InlineData("processsession", "regardingobjectid", "0f83cda3-08e5-4436-a17f-22f56ab1f3ac", "None", true)]
    [InlineData("syncerror", "regardingobjectid", "7de5b0cd-8ae5-4142-b605-7edc29d6fb8a", "None", true)]
    [InlineData("userentityinstancedata", "objectid", "11bcce6f-507c-4b02-afbf-97ec98401788", "SystemRequired", true)]
    public void Survey_Answer_Allows_Exact_Native_Polymorphic_Slots(string table, string column, string id,
        string required, bool audited)
    {
        var field = NativeLookup(column, id, required, audited);
        var snapshot = WithNativeInbound(CreateSnapshot(true), table, field);
        var plan = SchemaPlanner.Create(Load(), snapshot, DateTimeOffset.UnixEpoch);
        Assert.Empty(plan.Operations);
        Assert.Empty(plan.PendingKeys);
    }

    /// <summary>系統同名、異表同欄、錯型別、單一或重複目標均不得冒充已驗原生多型查閱。</summary>
    [Theory]
    [InlineData("other-table")]
    [InlineData("other-column")]
    [InlineData("other-id")]
    [InlineData("unmanaged")]
    [InlineData("other-type")]
    [InlineData("single-target")]
    [InlineData("missing-peer")]
    [InlineData("duplicate-target")]
    [InlineData("answer-absent")]
    public void Survey_Answer_Rejects_Spoofed_Native_Lookup(string fault)
    {
        var field = NativeLookup("regardingobjectid", "77987666-ceff-4d2a-91ef-87104bd0e8d7", "None", true);
        var table = "asyncoperation";
        switch (fault)
        {
            case "other-table": table = "new_shadowtable"; break;
            case "other-column": field = field with { LogicalName = "objectid" }; break;
            case "other-id": field = field with { Id = Guid.NewGuid() }; break;
            case "unmanaged": field = field with { Managed = false }; break;
            case "other-type": field = field with { Type = "string" }; break;
            case "single-target": field = field with { Targets = ["new_surveyanswer"] }; break;
            case "missing-peer": field = field with { Targets = ["account", "new_blockeddate", "new_surveyanswer"] }; break;
            case "duplicate-target": field = field with { Targets = ["new_blockeddate", "new_channelslot", "new_surveyanswer", "new_surveyanswer"] }; break;
        }
        var snapshot = WithNativeInbound(CreateSnapshot(fault != "answer-absent"), table, field);
        Assert.Throws<InvalidDataException>(() => SchemaPlanner.Create(Load(), snapshot, DateTimeOffset.UnixEpoch));
    }

    /// <summary>從固定證據取出已受管理的系統欄形狀，目標集合由當次測試擁有。</summary>
    private static SchemaFieldState NativeLookup(string column, string id, string required, bool audited) =>
        new(new Guid(id), column, "lookup", null, required, false, ["new_blockeddate", "new_channelslot", "new_surveyanswer"],
            "", "", [], true, audited);

    /// <summary>附上合成平台實體，保留原 G5 文件及其他已發布組件。</summary>
    private static SchemaSnapshot WithNativeInbound(SchemaSnapshot snapshot, string table, SchemaFieldState field)
    {
        var native = new SchemaEntityState(Guid.NewGuid(), table, table + "id", "", "OrganizationOwned", true, false, true, [field], []);
        return snapshot with { Entities = snapshot.Entities.Append(native).ToArray() };
    }

    /// <summary>唯讀 scope 禁止任何套用，且相同名稱在非核定測試組織也不能開始連線。</summary>
    [Theory]
    [InlineData("apply", "goodshepherd20", "13-readonly")]
    [InlineData("apply", "goodshepherd20", "13-survey-first")]
    [InlineData("apply", "construction", "13-survey-first")]
    [InlineData("apply", "association", "13-survey-first")]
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

    /// <summary>
    /// 續作參數通過白名單後，缺少首批原件即在取得 SDK 前停止。測試以不存在的固定證據目錄注入故障，
    /// 並證明不是僅靠拒絕未辨識參數來避免寫入。
    /// </summary>
    [Fact]
    public void G5_Resume_Requires_Original_Evidence_Before_Using_Connector()
    {
        var catalog = OrganizationCatalog.LoadDefault();
        var connector = new RejectConnection();
        using var output = new StringWriter();
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var evidence = Path.Combine(root, "goodshepherd20", "phase13-recovery");
        string[] arguments = ["apply", "--org", "goodshepherd20", "--phase", "13-survey-resume",
            "--plan", Path.Combine(evidence, "remaining-plan.json"), "--before", Path.Combine(evidence, "before.json"),
            "--plan-sha256", "310230B8DC8734861DDC109B9A360D4491C792621F37622DC0B1667CCB1F5659"];
        var result = SchemaDeploymentCli.Run(arguments, catalog.GetTest("goodshepherd20"), catalog, connector,
            output, _ => { }, root, null, default);
        Assert.Equal(1, result);
        Assert.Equal(0, connector.Attempts);
    }

    /// <summary>同時竄改兩個來源、替換正式 ID 或僅改工作版都應被拒絕，即使其他 UI 列仍完全一致。</summary>
    [Theory]
    [InlineData("same")]
    [InlineData("both-drift")]
    [InlineData("replaced-id")]
    [InlineData("pending")]
    public void G5_Resume_Ui_Uses_Original_Identity_In_Both_Sources(string fault)
    {
        var rows = Enumerable.Range(1, 20).Select(index => new UiViewState(
            new Guid(index, 0, 0, new byte[8]), "savedquery", "new_survey", "合成檢視", 0,
            false, 0, false, "<fetch/>", "<grid/>", $"hash-{index}")).ToArray();
        var baseline = rows.Select(row => new G5SurveyRecovery.UiRow(row.Id, row.Type, row.Entity, row.Hash)).ToArray();
        var receipt = new G5SurveyRecovery.Receipt(Guid.NewGuid(), "", "", "", "", [], baseline, baseline, []);
        var altered = rows.ToArray();
        altered[0] = fault == "replaced-id"
            ? rows[0] with { Id = Guid.NewGuid() }
            : rows[0] with { Hash = "drift" };
        var current = new UiViewScope(Guid.Empty, "", Guid.Empty, [],
            fault is "same" or "pending" ? rows : altered, fault == "same" ? rows.Reverse().ToArray() : altered);
        if (fault == "same")
            G5SurveyRecovery.RequireUi(receipt, current, CancellationToken.None);
        else
            Assert.Throws<InvalidDataException>(() => G5SurveyRecovery.RequireUi(receipt, current, CancellationToken.None));
    }

    /// <summary>模擬標記落盤後 SDK 未回覆。第二次送出必須被同一不可覆寫標記拒絕，原件可獨占開啟且逐 byte 相同。</summary>
    [Fact]
    public void G5_Resume_Lost_Response_Preserves_Send_Marker_And_Rejects_Reentry()
    {
        var before = CreateSnapshot(false);
        var plan = SchemaPlanner.Create(Load(), before, DateTimeOffset.UnixEpoch);
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var firstDirectory = Directory.CreateDirectory(root);
        var marker = Path.Combine(root, "in-flight.json");
        try
        {
            G5SurveyRecovery.PersistAttempt(root, plan, plan);
            var original = File.ReadAllBytes(marker);
            Assert.ThrowsAny<IOException>(() => G5SurveyRecovery.PersistAttempt(root, plan, plan));
            Assert.Equal(original, File.ReadAllBytes(marker));
            Assert.Single(firstDirectory.GetFiles());
            using var handle = new FileStream(marker, FileMode.Open, FileAccess.Read, FileShare.None);
            Assert.Equal(original.Length, handle.Length);
        }
        finally
        {
            File.Delete(marker);
            firstDirectory.Delete();
        }
    }

    /// <summary>錯目標帶上正確的參數與核定雜湊仍須在任何 SDK 或鎖前拒絕。</summary>
    [Theory]
    [InlineData("construction")]
    [InlineData("association")]
    public void G5_Resume_Rejects_Other_Organizations_Even_With_Exact_Arguments(string organization)
    {
        var catalog = OrganizationCatalog.LoadDefault();
        var connector = new RejectConnection();
        using var output = new StringWriter();
        string[] arguments = ["apply", "--org", organization, "--phase", "13-survey-resume",
            "--plan", "remaining-plan.json", "--before", "before.json", "--plan-sha256", G5SurveyRecovery.RemainingSha256];
        Assert.Equal(2, SchemaDeploymentCli.Run(arguments, catalog.GetTest(organization), catalog, connector,
            output, _ => { }, null, null, default));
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
