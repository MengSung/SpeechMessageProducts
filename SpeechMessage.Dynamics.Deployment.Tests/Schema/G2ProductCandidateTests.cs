/*
 * 檔案整體說明
 * 目的與定位：核對 G2 由 --phase 10 顯式載入的版控產品結構，以核定新增表、既有表欄位及替代鍵作為獨立測試依據。
 * 主要情境：驗證五個新表、既有表新增欄、G2-3 CR-B-012 CareLog 原操作欄與唯一鍵、G2-2 週報歷史欄與快照保留表、代禱／備註 Memo(400) 及提交時牧養路徑 Memo(4000)、精確 Audit 要求及 Active 鍵，並比對 C-033 課程狀態選項的正式數值。故障注入包含漏標／越界 Audit 及放大一般週報 Memo，確認一百萬字元只對快照 payload 欄有效。
 * 檢視表經實際產生器輸出並解析 XML，測試包含非法狀態及錯誤日期欄位。
 * 使用邊界與維護：此測試只開啟固定相對路徑的版控候選，用部署工具的嚴格有界入口。個別快照案例需要已封存的 phase 9 匯出，純記憶體模擬六個已先行的欄位，不連 SDK 或寫資料。
 */
using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>以規格中的獨立集合檢查 G2 產品候選及現行 phase 9 的隔離。</summary>
public sealed class G2ProductCandidateTests
{
    private readonly ITestOutputHelper output;

    /// <summary>完整計畫案例只把可重現雜湊與操作計數寫給目前測試。</summary>
    public G2ProductCandidateTests(ITestOutputHelper output) => this.output = output;

    private static readonly string[] NewTables = ["new_caretask", "new_carelog", "new_greetinglog", "new_verse", "new_gs2weeklysnapshot"];
    private static readonly string[] SnapshotCreateEntities = ["new_gs2weeklysnapshot"];
    private static readonly string[] CourseFields = ["new_capacity", "new_feeamount", "new_enrollend", "new_enrollstart", "new_coursestatus"];
    private static readonly string[] DedicationFields = ["new_merchantorderno", "new_receiptyear", "new_reconciledbycontactid", "new_reconciledon"];

    /// <summary>用獨立欄集合驗 G2 新表與既有表擴充，並依 C-033 比對課程狀態標籤及值。</summary>
    [Fact]
    public void G2_Product_Candidate_Tracks_Five_New_Tables_And_Confirmed_Existing_Fields()
    {
        var (candidate, _) = ReadCandidate();
        Assert.Equal(10, candidate.ActivePhase);
        Assert.Equal("10", candidate.PhaseScope);
        Assert.Equal(NewTables, candidate.Entities.Where(entity => entity.IsNew).Select(entity => entity.LogicalName));
        Assert.Equal(38, candidate.Entities.Where(entity => !entity.IsNew).Sum(entity => entity.Fields.Count));
        AssertFields(candidate, "new_present_record", "new_dedupekey", "new_source", "new_weekkey");
        AssertFields(candidate, "new_group_present_weekly_report", "new_dedupekey", "new_gs2newcomercount", "new_gs2notes",
            "new_gs2presentcount", "new_gs2prayer", "new_gs2expiresweek", "new_gs2retentionstatus", "new_nodepath",
            "new_nodepathsnapshot", "new_submittedon", "new_weekkey");
        var report = candidate.Entities.Single(entity => entity.LogicalName == "new_group_present_weekly_report");
        var pathSnapshot = Assert.Single(report.Fields, field => field.LogicalName == "new_nodepathsnapshot");
        Assert.Equal("memo", pathSnapshot.Type);
        Assert.Equal(4000, pathSnapshot.MaxLength);
        Assert.True(pathSnapshot.RequiresAudit);
        foreach (var fieldName in new[] { "new_gs2prayer", "new_gs2notes" })
        {
            var requiredText = Assert.Single(report.Fields, field => field.LogicalName == fieldName);
            Assert.Equal("memo", requiredText.Type);
            Assert.Equal(400, requiredText.MaxLength);
            Assert.True(requiredText.Required);
            Assert.True(requiredText.RequiresAudit);
        }
        AssertFields(candidate, "new_disciple_lessons", CourseFields);
        AssertFields(candidate, "new_stor_lessons", CourseFields);
        foreach (var entity in candidate.Entities.Where(item => item.LogicalName is "new_disciple_lessons" or "new_stor_lessons"))
        {
            var status = Assert.Single(entity.Fields, field => field.LogicalName == "new_coursestatus");
            Assert.Equal("choice", status.Type);
            Assert.Equal([new SchemaOption(100000000, "草稿"), new SchemaOption(100000001, "已上架"),
                new SchemaOption(100000002, "已結束")], status.Options);
            Assert.DoesNotContain(entity.Fields, field => field.LogicalName == "new_enroll_status");
        }
        AssertFields(candidate, "new_registration_form", "new_dedupekey", "new_paydueon");
        AssertFields(candidate, "new_fee", "new_merchantorderno", "new_paymentoutcome", "new_providermessage", "new_providerstatus");
        AssertFields(candidate, "new_dedication", DedicationFields);
        AssertFields(candidate, "new_dedication_booking", DedicationFields);

        var snapshot = Assert.Single(candidate.Entities, entity => entity.LogicalName == "new_gs2weeklysnapshot");
        Assert.Equal((true, "UserOwned", true, "new_name"),
            (snapshot.IsNew, snapshot.OwnershipType, snapshot.Audit, snapshot.PrimaryName));
        Assert.Equal(new[]
        {
            ("new_name", "string", 100, true),
            ("new_tenantid", "lookup", 0, true),
            ("new_weekkey", "string", 8, true),
            ("new_version", "string", 19, true),
            ("new_payload", "memo", 1_000_000, true),
            ("new_expiresweek", "string", 8, true),
            ("new_retentionstatus", "choice", 0, true)
        }, snapshot.Fields.Select(field => (field.LogicalName, field.Type, field.MaxLength, field.Required)));
        Assert.Equal("account", Assert.Single(snapshot.Fields, field => field.LogicalName == "new_tenantid").Target);
        Assert.Equal([new SchemaOption(100000000, "有效"), new SchemaOption(100000001, "待清理")],
            Assert.Single(snapshot.Fields, field => field.LogicalName == "new_retentionstatus").Options);
        AssertKey(candidate, "new_gs2weeklysnapshot", "new_tenantid", "new_weekkey");
        var reportFields = report.Fields;
        Assert.All(reportFields.Where(field => field.LogicalName.StartsWith("new_gs2", StringComparison.Ordinal) ||
            field.LogicalName == "new_nodepathsnapshot"), field => Assert.True(field.RequiresAudit));
        var unmarkedAuditField = report with
        {
            Fields = report.Fields.Select(field => field.LogicalName == "new_gs2prayer"
                ? field with { RequiresAudit = false }
                : field).ToArray()
        };
        Assert.Throws<InvalidDataException>(() => SchemaFiles.Validate(candidate with
        {
            Entities = candidate.Entities.Select(entity => entity.LogicalName == report.LogicalName
                ? unmarkedAuditField : entity).ToArray()
        }));
        var unapprovedAuditField = report with
        {
            Fields = report.Fields.Select(field => field.LogicalName == "new_nodepath"
                ? field with { RequiresAudit = true }
                : field).ToArray()
        };
        Assert.Throws<InvalidDataException>(() => SchemaFiles.Validate(candidate with
        {
            Entities = candidate.Entities.Select(entity => entity.LogicalName == report.LogicalName
                ? unapprovedAuditField : entity).ToArray()
        }));

        var oversizedMemo = report with
        {
            Fields = report.Fields.Select(field => field.LogicalName == "new_gs2prayer"
                ? field with { MaxLength = 1_000_000 }
                : field).ToArray()
        };
        Assert.Throws<InvalidDataException>(() => SchemaFiles.Validate(candidate with
        {
            Entities = candidate.Entities.Select(entity => entity.LogicalName == report.LogicalName ? oversizedMemo : entity).ToArray()
        }));

        foreach (var entity in candidate.Entities)
        {
            Assert.All(entity.Fields, field => Assert.Equal(10, field.Phase));
            Assert.Equal(entity.Fields.Count, entity.Fields.Select(field => field.LogicalName).Distinct(StringComparer.Ordinal).Count());
            foreach (var key in entity.Keys)
                Assert.All(key.Attributes, column => Assert.Contains(entity.Fields, field => field.LogicalName == column));
        }

        Assert.Equal(11, candidate.Entities.Sum(entity => entity.Keys.Count));
        AssertKey(candidate, "new_caretask", "new_contactid", "new_reason", "new_tenantid", "new_triggerweek");
        AssertKey(candidate, "new_greetinglog", "new_contactid", "new_eventtype", "new_tenantid", "new_year");
        AssertKey(candidate, "new_verse", "new_code");
        AssertKey(candidate, "new_carelog", "new_operationid", "new_tenantid");
        foreach (var entity in candidate.Entities.Where(entity => !entity.IsNew && entity.Keys.Count != 0))
        {
            var expectedColumn = entity.LogicalName is "new_fee" or "new_dedication" or "new_dedication_booking"
                ? "new_merchantorderno" : "new_dedupekey";
            AssertKey(candidate, entity.LogicalName, expectedColumn);
        }
    }

    /// <summary>CR-B-012 的 CareLog 原操作識別必須為 36 字串、應用程式必填且由教會與識別共同唯一。</summary>
    [Fact]
    public void CRB012_CareLog_OriginalOperationId_IsRequiredAndTenantScopedUnique()
    {
        var (candidate, _) = ReadCandidate();
        var careLog = Assert.Single(candidate.Entities, entity => entity.LogicalName == "new_carelog");
        var operationId = Assert.Single(careLog.Fields, field => field.LogicalName == "new_operationid");

        Assert.Equal("string", operationId.Type);
        Assert.Equal(36, operationId.MaxLength);
        Assert.True(operationId.Required);
        Assert.Equal(10, operationId.Phase);
        AssertKey(candidate, "new_carelog", "new_operationid", "new_tenantid");
    }

    /// <summary>教會新表須 UserOwned、稽核、必填帳戶查閱。依目前層清單建立的 G1 定義不載入尚待確認的 G2 資料。</summary>
    [Fact]
    public void G2_Product_Candidate_Preserves_Tenant_Boundaries_And_Phase_Nine_Routing()
    {
        var (candidate, root) = ReadCandidate();
        foreach (var entity in candidate.Entities.Where(entity => entity.IsNew && entity.LogicalName != "new_verse"))
        {
            Assert.True(entity.Audit);
            Assert.Equal("UserOwned", entity.OwnershipType);
            var tenant = Assert.Single(entity.Fields, field => field.LogicalName == "new_tenantid");
            Assert.Equal("lookup", tenant.Type);
            Assert.Equal("account", tenant.Target);
            Assert.True(tenant.Required);
        }

        var verse = candidate.Entities.Single(entity => entity.LogicalName == "new_verse");
        Assert.Equal("OrganizationOwned", verse.OwnershipType);
        Assert.DoesNotContain(verse.Fields, field => field.LogicalName == "new_tenantid");

        foreach (var organization in new[] { "goodshepherd20", "construction", "association" })
        {
            var active = SchemaFiles.LoadForOrganization(root, organization);
            Assert.Equal(9, active.ActivePhase);
            Assert.DoesNotContain(active.Entities, entity => NewTables.Contains(entity.LogicalName, StringComparer.Ordinal));
            Assert.DoesNotContain(active.Entities.SelectMany(entity => entity.Fields), field => field.Phase == 10);
        }
    }

    /// <summary>比較先行欄和完整批次中的六個定義，避免欄長、標籤或必填差異造成第二階段衝突。</summary>
    [Fact]
    public void G2_Existing_Key_Columns_Match_The_Staged_Definition()
    {
        var (candidate, _) = ReadCandidate();
        foreach (var staged in G2KeyColumnPhase.Create().Entities)
        {
            var target = candidate.Entities.Single(entity => entity.LogicalName == staged.LogicalName);
            var expected = Assert.Single(staged.Fields);
            var actual = Assert.Single(target.Fields, field => field.LogicalName == expected.LogicalName);
            Assert.Equal(SchemaFiles.HashValue(expected), SchemaFiles.HashValue(actual));
            Assert.Equal(expected.LogicalName, Assert.Single(Assert.Single(target.Keys).Attributes));
        }
    }

    /// <summary>以實際產生器核對五份候選的欄位、狀態條件、相對日期及期限排序。</summary>
    [Fact]
    public void G2_Product_Views_Produce_Scoped_Fetch_And_Layout()
    {
        var (candidate, _) = ReadCandidate();
        Assert.Equal(6, candidate.Views.Count);
        foreach (var view in candidate.Views.Where(item => item.Entity != "new_fee"))
        {
            Assert.False(view.IsDefault);
            var generated = ViewDefinitions.Generate(candidate, view, objectTypeCode: 12345);
            var fetch = XDocument.Parse(generated.FetchXml);
            var layout = XDocument.Parse(generated.LayoutXml);
            Assert.Equal(0, generated.QueryType);
            Assert.Equal(view.Entity, (string?)Assert.Single(fetch.Descendants("entity")).Attribute("name"));
            Assert.Equal(view.Columns, layout.Descendants("cell").Select(cell => (string?)cell.Attribute("name")));
            Assert.Equal("0", (string?)Assert.Single(fetch.Descendants("condition"),
                condition => (string?)condition.Attribute("attribute") == "statecode").Attribute("value"));
            Assert.False(view.Entity == "new_verse" && view.Columns.Contains("new_tenantid", StringComparer.Ordinal));
        }

        var overdue = candidate.Views.Single(view => view.Name == "逾期關懷任務");
        var overdueFetch = XDocument.Parse(ViewDefinitions.Generate(candidate, overdue).FetchXml);
        Assert.Equal("new_dueon", (string?)Assert.Single(overdueFetch.Descendants("order")).Attribute("attribute"));
        Assert.Contains(overdueFetch.Descendants("condition"), condition => (string?)condition.Attribute("attribute") == "new_dueon"
            && (string?)condition.Attribute("operator") == "olderthan-x-minutes" && (string?)condition.Attribute("value") == "0");
        Assert.Equal(["100000000", "100000001", "100000003"], overdueFetch.Descendants("value").Select(value => value.Value));

        var greetings = candidate.Views.Single(view => view.Name == "本年祝福");
        var annualFilter = Assert.Single(XDocument.Parse(ViewDefinitions.Generate(candidate, greetings).FetchXml).Descendants("condition"),
            condition => (string?)condition.Attribute("operator") == "this-year");
        Assert.Equal("createdon", (string?)annualFilter.Attribute("attribute"));
        Assert.Null(annualFilter.Attribute("value"));
    }

    /// <summary>直接呼叫產生器時也必須拒絕不屬於核定狀態或日期範圍的條件。</summary>
    [Theory]
    [InlineData("statecode", "eq", "1")]
    [InlineData("statecode", "in", "0")]
    [InlineData("createdon", "olderthan-x-minutes", "0")]
    [InlineData("new_dueon", "olderthan-x-minutes", "-1")]
    [InlineData("new_reason", "this-year", null)]
    public void G2_Product_View_Rejects_Incompatible_Conditions(string attribute, string op, string? value)
    {
        var (candidate, _) = ReadCandidate();
        var view = candidate.Views.Single(item => item.Name == "逾期關懷任務");
        Assert.Throws<InvalidDataException>(() => ViewDefinitions.Generate(candidate, view with
        {
            Conditions = [new SchemaViewCondition { Attribute = attribute, Operator = op, Values = value is null ? [] : [value] }]
        }));
    }

    /// <summary>C-034 的兩段連結皆使用外連，且付款狀態條件只套在收費單根節點。</summary>
    [Fact]
    public void G2_Fee_View_Preserves_Unknown_Rows_Without_A_Church()
    {
        var (candidate, _) = ReadCandidate();
        var view = Assert.Single(candidate.Views, item => item.Entity == "new_fee");
        Assert.False(view.IsDefault);
        var generated = ViewDefinitions.Generate(candidate, view);
        var fetch = XDocument.Parse(generated.FetchXml);
        var joins = fetch.Descendants("link-entity").ToArray();
        Assert.Equal(2, joins.Length);
        Assert.All(joins, join =>
        {
            Assert.Equal("outer", (string?)join.Attribute("link-type"));
            Assert.Empty(join.Elements("filter"));
        });
        Assert.Equal("contact", (string?)joins[0].Attribute("name"));
        Assert.Equal("new_contact_new_fee", (string?)joins[0].Attribute("to"));
        Assert.Equal("account", (string?)joins[1].Attribute("name"));
        Assert.Equal("parentcustomerid", (string?)joins[1].Attribute("to"));
        Assert.Equal("name", (string?)Assert.Single(joins[1].Elements("attribute")).Attribute("name"));
        Assert.Equal(["100000002", "100000003"], fetch.Descendants("condition").Single().Elements("value").Select(value => value.Value));
        Assert.Contains(XDocument.Parse(generated.LayoutXml).Descendants("cell"),
            cell => (string?)cell.Attribute("name") == "church.name");
        Assert.Throws<InvalidDataException>(() => ViewDefinitions.Generate(candidate, view with { Conditions = [] }));
        Assert.Throws<InvalidDataException>(() => ViewDefinitions.Generate(candidate, view with { IsDefault = true }));
    }

    /// <summary>以真匯出重算正式 planner。缺少任何先行欄會拒絕，六欄的合成先行情境只計畫 G2 其餘新增。</summary>
    [Fact]
    [Trait("Category", "LiveGS2")]
    public void G2_Planner_Observed_Export_Requires_Staged_Columns_And_Plans_Additions()
    {
        var (definition, _) = ReadCandidate();
        var path = Environment.GetEnvironmentVariable("GS2_D365_EXPORT_AFTER");
        Assert.False(string.IsNullOrWhiteSpace(path), "GS2_D365_EXPORT_AFTER must identify the phase 9 metadata export.");
        var before = SchemaFiles.ReadBeforeSnapshot(path!);
        var plan = SchemaPlanner.Create(definition, before, DateTimeOffset.UnixEpoch);
        SchemaPlanner.ValidatePlan(plan, definition, before);
        Assert.Empty(plan.PendingKeys);
        Assert.Equal(SnapshotCreateEntities, plan.Operations.Where(op => op.Kind == "CreateEntity").Select(op => op.Entity));
        Assert.All(plan.Operations, op => Assert.True(op.Kind is
            "CreateEntity" or "CreateAttribute" or "CreateLookup" or "CreateKey" or
            "IncludeEntity" or "IncludeAttribute" or "IncludeKey", op.Kind));
        output.WriteLine("Schema SHA-256: {0}", plan.SchemaHash);
        foreach (var group in plan.Operations.GroupBy(op => op.Kind))
            output.WriteLine("{0}: {1}", group.Key, group.Count());
    }

    /// <summary>相符的既有檢視可保留且補納入，遇到要改寫的既有檢視或方案根則整份計畫拒絕。</summary>
    [Fact]
    public void G2_Ui_AddOnly_Rejects_Existing_View_Or_Root_Updates()
    {
        var (definition, _) = ReadCandidate();
        var view = definition.Views[0];
        var id = Guid.NewGuid();
        var plan = new UiViewPlan("SpeechMessagePlatformUi", "goodshepherd20", "1.0.0.0", id, "",
            [new UiViewTarget(view, id, "", false, false)], 1);
        UiViewDeployment.RequireProductAddOnly(definition, plan);
        Assert.Throws<InvalidDataException>(() => UiViewDeployment.RequireProductAddOnly(definition, plan with
        {
            Views = [new UiViewTarget(view, id, "", true, true)]
        }));
        Assert.Throws<InvalidDataException>(() => UiViewDeployment.RequireProductAddOnly(definition, plan with
        {
            EntityShells = [new UiEntityShell(view.Entity, id, Guid.NewGuid(), 1)]
        }));
    }

    /// <summary>從版控固定路徑讀取候選，以專案嚴格 JSON 設定拒絕未知及重複欄位。</summary>
    private static (SchemaDefinition Definition, string Root) ReadCandidate()
    {
        var root = DeploymentCli.FindRepositoryRoot();
        return (SchemaFiles.LoadG2ProductPhase(root), root);
    }

    /// <summary>比較完整欄位集合，漏項及額外欄位都失敗。</summary>
    private static void AssertFields(SchemaDefinition candidate, string entity, params string[] names) =>
        Assert.Equal(names.Order(StringComparer.Ordinal), candidate.Entities.Single(item => item.LogicalName == entity).Fields
            .Select(field => field.LogicalName).Order(StringComparer.Ordinal));

    /// <summary>比較正式替代鍵的完整欄位集合，防止改成較寬鬆的單欄唯一性。</summary>
    private static void AssertKey(SchemaDefinition candidate, string entity, params string[] names) =>
        Assert.Equal(names, Assert.Single(candidate.Entities.Single(item => item.LogicalName == entity).Keys)
            .Attributes.Order(StringComparer.Ordinal));
}
