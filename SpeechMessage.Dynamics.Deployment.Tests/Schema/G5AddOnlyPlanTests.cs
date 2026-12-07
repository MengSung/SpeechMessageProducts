/*
檔案整體說明
目的與定位：保護 G5-0 三張問卷表首批只新增的離線規劃，驗已發布前置及匿名邊界。
主要功能與流程：重用 G4 合成布建，產生真正規劃器與 SDK 訊息的回執；注入已發布鍵、欄、
檢視與未發布 UI 漂移，再比對首次 G5 候選的明確操作。另用同一首批計畫驗兩張既有表外殼的剩餘計畫，
注入重送、漏送、換根與其他 UI 變動，確認對帳只接受移除已完成的六項。匿名與具名欄仍依固定定義核對。
使用邊界與維護：各案只借合成 SDK，G5 規劃不建立表或檔案。G4 假套用的臨時目錄由夾具
於同步返回後清除，沒有 D365、SQL、LocalDB、使用者資料或背景工作。
*/
using System;
using System.IO;
using System.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>同一複本的已發布 G3/G4 都通過，才可產生第一份 G5 只新增計畫。</summary>
public sealed class G5AddOnlyPlanTests
{
    private static readonly string[] Tables = ["new_survey", "new_surveyanswer", "new_surveyhandraise"];
    private static readonly string[] Keys = ["new_ak_survey", "new_ak_surveyanswer", "new_ak_surveyhandraise"];

    /// <summary>三表三鍵三檢視，計畫不寫入，保留原第 13 階段的引擎拒絕路徑。</summary>
    [Fact]
    public void G5StrictPlan_OnlyAllowsTheThreeSurveyTablesAndExactNewViews()
    {
        using var fixture = PublishedG4();
        var definition = Load();
        var writes = fixture.Sdk.Metadata.WriteCount;
        var uiWrites = fixture.Sdk.Ui.UiWrites;
        var publications = fixture.Sdk.Publications.Count;

        var plan = fixture.Engine.PlanG5Additions(definition, default);

        Assert.Equal(Tables, plan.Operations.Where(operation => operation.Kind == "CreateEntity").Select(operation => operation.Entity));
        Assert.Equal(Keys, plan.Operations.Where(operation => operation.Kind == "CreateKey").Select(operation => operation.Name));
        Assert.All(plan.Operations, operation => Assert.Contains(operation.Entity, Tables));
        var ui = Assert.IsType<UiViewPlan>(plan.Ui);
        Assert.Equal(9, ui.Changes);
        Assert.Collection(ui.Views, view => AssertView(view, definition, Tables[0]),
            view => AssertView(view, definition, Tables[1]), view => AssertView(view, definition, Tables[2]));
        var answer = definition.Entities.Single(table => table.LogicalName == G5ProductPhase.Answer);
        var handraise = definition.Entities.Single(table => table.LogicalName == G5ProductPhase.Handraise);
        Assert.False(answer.Audit);
        Assert.Equal(G5ProductPhase.Survey, Assert.Single(answer.Fields, field => field.Type == "lookup").Target);
        Assert.Contains(handraise.Fields, field => field is { LogicalName: "new_contactid", Target: "contact", Required: true });
        Assert.DoesNotContain(handraise.Fields, field => field.LogicalName == "new_responsetoken" || field.Target == G5ProductPhase.Answer);
        Assert.Throws<InvalidDataException>(() => fixture.Engine.Apply(plan, definition, default));
        Assert.Equal(writes, fixture.Sdk.Metadata.WriteCount);
        Assert.Equal(uiWrites, fixture.Sdk.Ui.UiWrites);
        Assert.Equal(publications, fixture.Sdk.Publications.Count);
    }

    /// <summary>合成已發布 G4 存在時，逐項拒絕前置、唯一鍵與既有待發變更，保持零新寫入。</summary>
    /// <param name="fault">唯一注入來源。</param>
    [Theory]
    [InlineData("g3-key")]
    [InlineData("g3-view")]
    [InlineData("g4-key")]
    [InlineData("g4-view")]
    [InlineData("g4-pending-ui")]
    [InlineData("g4-field")]
    [InlineData("lifecycle")]
    [InlineData("existing-survey")]
    [InlineData("reverse-link")]
    public void G5StrictPlan_StopsOnMissingOrDriftingPrerequisite(string fault)
    {
        using var fixture = PublishedG4();
        var metadata = fixture.Sdk.Metadata;
        var ui = fixture.Sdk.Ui;
        var writes = metadata.WriteCount;
        var uiWrites = ui.UiWrites;
        var g4 = metadata.Entities.Single(entity => entity.LogicalName == "new_billingperiod");
        switch (fault)
        {
            case "g3-key": fixture.Sdk.Inject("g3-key"); break;
            case "g3-view": fixture.Sdk.Inject("g3-view"); break;
            case "g4-key":
                SchemaMetadataTests.MetadataService.SetResponse(Assert.Single(g4.Keys), "EntityKeyIndexStatus", EntityKeyIndexStatus.Pending);
                break;
            case "g4-view":
                var approvedView = fixture.Definition.Views.Single(view => view.Entity == g4.LogicalName);
                ui.Published.RemoveAll(row => row.GetAttributeValue<string>("name") == approvedView.Name);
                ui.Views.RemoveAll(row => row.GetAttributeValue<string>("name") == approvedView.Name);
                break;
            case "g4-pending-ui":
                var approvedName = fixture.Definition.Views.Single(view => view.Entity == g4.LogicalName).Name;
                var pending = ui.Views.Single(row => row.GetAttributeValue<string>("name") == approvedName);
                pending["layoutxml"] = "<grid name=\"pending\" />";
                break;
            case "g4-field":
                SchemaMetadataTests.MetadataService.SetResponse(g4, "Attributes", g4.Attributes
                    .Where(field => field.LogicalName != "new_amount").ToArray());
                break;
            case "lifecycle": fixture.Sdk.Inject("unpublished-option"); break;
            case "existing-survey":
                metadata.Entities.Add(SchemaMetadataTests.MetadataService.BaseEntity(G5ProductPhase.Survey, "new_name"));
                break;
            case "reverse-link":
                var foreign = new LookupAttributeMetadata
                {
                    MetadataId = Guid.NewGuid(), LogicalName = "new_unexpectedanswerid",
                    Targets = [G5ProductPhase.Answer]
                };
                SchemaMetadataTests.MetadataService.SetResponse(g4, "Attributes", g4.Attributes.Append(foreign).ToArray());
                break;
        }

        Assert.Throws<InvalidDataException>(() => fixture.Engine.PlanG5Additions(Load(), default));
        Assert.Equal(writes, metadata.WriteCount);
        Assert.Equal(uiWrites, ui.UiWrites);
        Assert.Single(fixture.Sdk.Publications);
    }

    /// <summary>候選只從固定版控清單載入，手改匿名檢視或切換其他組織都在租約任何讀取前拒絕。</summary>
    [Fact]
    public void G5StrictPlan_RejectsAlternateOrganizationsAndUnapprovedViews()
    {
        using var fixture = PublishedG4();
        var expected = Load();
        var reads = fixture.Sdk.PreciseReads.Count;
        var catalog = OrganizationCatalog.LoadDefault();
        var other = new SchemaDeploymentEngine(fixture.Sdk, fixture.Root, new SchemaEngineTests.Clock(),
            catalog.GetTest("construction"), catalog);
        Assert.Throws<InvalidDataException>(() => other.PlanG5Additions(expected, default));
        Assert.Throws<InvalidDataException>(() => fixture.Engine.PlanG5Additions(expected with
        {
            Views = expected.Views.Select(view => view.Entity == G5ProductPhase.Answer
                ? view with { Columns = ["new_answers"] } : view).ToArray()
        }, default));
        Assert.Equal(reads, fixture.Sdk.PreciseReads.Count);
    }

    /// <summary>
    /// 用合成 G4 前置產生真首批計畫，再注入兩張外殼已存在。只允許移除已完成的建表、納入表及納入主欄，
    /// 並保持剩餘順序、三個新檢視及正式外殼身份；同一驗證不會寫入合成 CRM。
    /// </summary>
    [Theory]
    [InlineData("exact")]
    [InlineData("repeat-entity")]
    [InlineData("omit-attribute")]
    [InlineData("change-order")]
    [InlineData("wrong-shell-id")]
    [InlineData("existing-view")]
    [InlineData("pending-key")]
    public void G5ResiduePlan_OnlyAcceptsTheExactRemainingOperations(string fault)
    {
        using var fixture = PublishedG4();
        var original = fixture.Engine.PlanG5Additions(Load(), default);
        var originalUi = Assert.IsType<UiViewPlan>(original.Ui);
        var existing = new[]
        {
            new G4PlatformNativeAdditions.CreatedTable(Tables[0], Guid.NewGuid(), 10187),
            new G4PlatformNativeAdditions.CreatedTable(Tables[1], Guid.NewGuid(), 10188),
        };
        var existingNames = existing.Select(item => item.LogicalName).ToHashSet(StringComparer.Ordinal);
        var actionable = original.Operations.Where(operation => !(existingNames.Contains(operation.Entity) &&
            (operation.Kind is "CreateEntity" or "IncludeEntity" ||
                operation.Kind == "IncludeAttribute" && operation.Name == "new_name"))).ToArray();
        var ui = originalUi with
        {
            EntityShells = originalUi.EntityShells.Select(shell =>
                existing.SingleOrDefault(item => item.LogicalName == shell.Entity) is { } table
                    ? shell with { EntityId = table.EntityId }
                    : shell).ToArray(),
        };
        var plan = original with { Operations = actionable, Ui = ui };
        plan = fault switch
        {
            "exact" => plan,
            "repeat-entity" => plan with
            {
                Operations = [.. plan.Operations, original.Operations.First(item => item is { Kind: "CreateEntity", Entity: "new_survey" })],
            },
            "omit-attribute" => plan with { Operations = plan.Operations.Where(item => item.Kind != "CreateAttribute").ToArray() },
            "change-order" => plan with { Operations = plan.Operations.Reverse().ToArray() },
            "wrong-shell-id" => plan with
            {
                Ui = ui with { EntityShells = ui.EntityShells.Select(shell => shell.Entity == Tables[0] ? shell with { EntityId = Guid.NewGuid() } : shell).ToArray() },
            },
            "existing-view" => plan with
            {
                Ui = ui with { Views = ui.Views.Select(view => view.Definition.Entity == Tables[0] ? view with { Id = Guid.NewGuid() } : view).ToArray() },
            },
            "pending-key" => plan with { PendingKeys = Keys },
            _ => throw new ArgumentOutOfRangeException(nameof(fault)),
        };
        var writes = fixture.Sdk.Metadata.WriteCount;
        if (fault == "exact")
            G5ProductPhase.RequireResiduePlan(original, plan, existing);
        else
            Assert.Throws<InvalidDataException>(() => G5ProductPhase.RequireResiduePlan(original, plan, existing));
        Assert.Equal(writes, fixture.Sdk.Metadata.WriteCount);
    }

    /// <summary>依版控原樣匹配本輪恰一份新檢視的完整定義。</summary>
    private static void AssertView(UiViewTarget actual, SchemaDefinition expected, string entity)
    {
        Assert.Equal(SchemaFiles.HashValue(expected.Views.Single(view => view.Entity == entity)),
            SchemaFiles.HashValue(actual.Definition));
        Assert.Equal(Guid.Empty, actual.Id);
        Assert.True(actual.NeedsWrite);
        Assert.False(actual.Included);
    }

    /// <summary>先實際跑 G4 合成前置，若設置失敗即處置暫存資料。</summary>
    private static G4LifecycleApplyTests.Fixture PublishedG4()
    {
        var fixture = new G4LifecycleApplyTests.Fixture(platform: true);
        try
        {
            var plan = fixture.Engine.PlanPlatform(fixture.Definition, default);
            var after = fixture.Engine.ApplyPlatform(plan, fixture.Definition, default);
            Assert.Empty(after.Operations);
            Assert.Empty(after.PendingKeys);
            return fixture;
        }
        catch
        {
            fixture.Dispose();
            throw;
        }
    }

    /// <summary>選取版控固定定義，保留原匿名資料形狀及公用檢視。</summary>
    private static SchemaDefinition Load() => SchemaFiles.LoadG5ProductPhase(DeploymentCli.FindRepositoryRoot());
}
