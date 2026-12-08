/*
檔案整體說明
目的與定位：離線驗證 G5-2 測試教會筆數只能沿權威旗標和正式單目標關聯查詢。
主要功能與流程：用案例自有合成快照及 SDK 聚合回應，覆蓋直連、場地時格間接、原問卷歸屬、
匿名答案不連 Contact、舉手雙向教會關聯、錯組織、不完整回傳、型別與主鍵漂移。斷言查詢不帶真人資料與狀態篩選，聚合失敗不公布零。
使用邊界與維護：不連線、不建立程序或檔案，案例中的純值隨同步測試返回釋放。
*/
using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Microsoft.Xrm.Sdk;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessage.Dynamics.Deployment.Tests.Live.Gs2;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>證明發到 SDK 的只有已發布形狀允許的教會聚合，並拒絕可混入其他來源的結果。</summary>
public sealed class G52CountScopeTests
{
    private static readonly string[] ExpectedHandraiseAccountAliases = ["survey_tenant", "tenant_direct"];
    private static readonly string[] PolymorphicAccountTargets = ["account", "contact"];
    private static readonly (string Entity, string Field, string ExpectedEntity)[] MissingLookupCases =
    [
        ("new_survey", "new_tenantid", "new_survey"),
        ("new_surveyanswer", "new_surveyid", "new_surveyanswer"),
        ("new_surveyhandraise", "new_tenantid", "new_surveyhandraise"),
        ("new_surveyhandraise", "new_surveyid", "new_surveyhandraise")
    ];

    /// <summary>合成範圍核對直連、原場地預約及問卷三表的權威教會路徑，並保留匿名答案不連 Contact 的契約。</summary>
    [Fact]
    public void QueryShapeRetainsTestFlagsAndExactOriginalBookingAndQuestionnaireOwnership()
    {
        var queries = G52CountReadbackTests.BuildQueries(Snapshot());
        Assert.Equal(56, queries.Count);
        Assert.Equal(56, queries.Select(row => row.Entity).Distinct().Count());
        var direct = Assert.Single(queries, item => item.Entity == "new_venuebooking");
        Assert.Equal("direct-published-tenant-lookup", direct.Coverage);
        var path = Assert.Single(queries, item => item.Entity == "new_venueslotlock");
        Assert.Equal("via-original-booking", path.Coverage);
        var parsed = XElement.Parse(path.Fetch!);
        var root = Assert.Single(parsed.Elements("entity"));
        Assert.Equal("new_venueslotlockid", (string?)Assert.Single(root.Elements("attribute")).Attribute("name"));
        var links = root.Descendants("link-entity").ToArray();
        Assert.Equal("new_venuebooking,account", string.Join(",", links.Select(link => (string?)link.Attribute("name"))));
        Assert.Equal("new_bookingid,new_tenantid", string.Join(",", links.Select(link => (string?)link.Attribute("to"))));
        Assert.Equal<(string?, string?)>([("new_istenant", "100000001"), ("new_istesttenant", "100000001"), ("new_product", "GoodShepherd2")],
            root.Descendants("condition").Select(condition => ((string?)condition.Attribute("attribute"), (string?)condition.Attribute("value"))));
        Assert.Null(Assert.Single(queries, item => item.Entity == "list").Fetch);
        Assert.Null(Assert.Single(queries, item => item.Entity == "new_venue").Fetch);

        var survey = Assert.Single(queries, item => item.Entity == "new_survey");
        Assert.Equal("direct-published-tenant-lookup", survey.Coverage);
        var answer = Assert.Single(queries, item => item.Entity == "new_surveyanswer");
        Assert.Equal("via-original-survey", answer.Coverage);
        var answerRoot = Assert.Single(XElement.Parse(answer.Fetch!).Elements("entity"));
        Assert.Equal("new_survey,account", string.Join(",", answerRoot.Descendants("link-entity")
            .Select(link => (string?)link.Attribute("name"))));
        Assert.DoesNotContain(answerRoot.Descendants("link-entity"), link => (string?)link.Attribute("name") == "contact");

        var handraise = Assert.Single(queries, item => item.Entity == "new_surveyhandraise");
        Assert.Equal("direct-and-original-survey-tenant", handraise.Coverage);
        var handraiseRoot = Assert.Single(XElement.Parse(handraise.Fetch!).Elements("entity"));
        var accountLinks = handraiseRoot.Descendants("link-entity")
            .Where(link => (string?)link.Attribute("name") == "account").ToArray();
        Assert.Equal(2, accountLinks.Length);
        Assert.Equal(ExpectedHandraiseAccountAliases, accountLinks
            .Select(link => (string?)link.Attribute("alias")).OrderBy(alias => alias, StringComparer.Ordinal));
    }

    /// <summary>缺少任一原問卷或教會關聯時，不得退化成較寬的單邊聚合。</summary>
    [Fact]
    public void QuestionnaireCountRequiresExactPublishedLookup()
    {
        foreach (var testCase in MissingLookupCases)
        {
            var snapshot = RemoveField(Snapshot(), testCase.Entity, testCase.Field);
            var query = Assert.Single(G52CountReadbackTests.BuildQueries(snapshot), row => row.Entity == testCase.ExpectedEntity);

            Assert.Equal("ownership-unverified", query.Coverage);
            Assert.Null(query.Fetch);
        }
    }

    /// <summary>多目標問卷教會 Lookup 不能當作固定 Account 歸屬。</summary>
    [Fact]
    public void QuestionnaireCountRejectsPolymorphicChurchLookup()
    {
        var snapshot = ReplaceField(Snapshot(), "new_survey", "new_tenantid",
            field => field with { Targets = PolymorphicAccountTargets });
        var queries = G52CountReadbackTests.BuildQueries(snapshot);

        Assert.Equal("ownership-unverified", Assert.Single(queries, row => row.Entity == "new_survey").Coverage);
        Assert.Equal("ownership-unverified", Assert.Single(queries, row => row.Entity == "new_surveyanswer").Coverage);
        Assert.Equal("ownership-unverified", Assert.Single(queries, row => row.Entity == "new_surveyhandraise").Coverage);
    }

    /// <summary>測試組織旗標需唯一命中一間教會，否則不得開始任何子表筆數查詢。</summary>
    [Theory]
    [InlineData("account", "test-church-root", 1L, true)]
    [InlineData("account", "test-church-root", 0L, false)]
    [InlineData("account", "test-church-root", 2L, false)]
    [InlineData("account", "test-church-root", null, false)]
    [InlineData("new_survey", "direct-published-tenant-lookup", 1L, false)]
    public void TestChurchPreflightRequiresExactlyOneRoot(string entity, string coverage, long? count, bool expected) =>
        Assert.Equal(expected, G52CountReadbackTests.IsUniqueTestChurch(entity, coverage, count));

    /// <summary>兩個核身鍵及正式旗標至少各一次出現，否則開始讀任何業務量前就拒絕整份候選。</summary>
    [Theory]
    [InlineData("foreign-id")]
    [InlineData("foreign-name")]
    [InlineData("missing-test-flag")]
    public void ForeignOrganizationOrMissingFlagsRejectPlan(string fault)
    {
        var snapshot = Snapshot();
        snapshot = fault switch
        {
            "foreign-id" => snapshot with { OrganizationId = Guid.NewGuid() },
            "foreign-name" => snapshot with { Organization = "construction" },
            _ => snapshot with { Entities = new[] { snapshot.Entities[0] with { Fields = snapshot.Entities[0].Fields
                .Where(item => item.LogicalName != "new_istesttenant").ToArray() } } }
        };
        Assert.Throws<InvalidDataException>(() => G52CountReadbackTests.BuildQueries(snapshot));
    }

    /// <summary>只有同表、同欄、完整的單一聚合值可以回報。截斷、額外原列或不同 alias 來源都須保留未核驗。</summary>
    [Theory]
    [InlineData("zero", 0L)]
    [InlineData("positive", 12L)]
    [InlineData("negative", null)]
    [InlineData("more-pages", null)]
    [InlineData("truncated", null)]
    [InlineData("foreign-column", null)]
    [InlineData("raw-row", null)]
    public void CountRequiresUniquePublishedAliasAndCompleteAggregate(string fault, long? expected)
    {
        var result = new Entity("account")
        {
            ["test_church_rows"] = new AliasedValue("account", fault == "foreign-column" ? "name" : "accountid",
                fault == "zero" ? 0 : fault == "negative" ? -1 : 12)
        };
        if (fault == "raw-row") result.Id = Guid.NewGuid();
        var collection = new EntityCollection([result]) { EntityName = "account", MoreRecords = fault == "more-pages",
            TotalRecordCountLimitExceeded = fault == "truncated" };
        Assert.Equal(expected, G52CountReadbackTests.Decode(collection, "account", "accountid"));
    }

    /// <summary>建立每案唯一的純值快照，其中 List 的多型教會欄只能得到未核驗狀態。</summary>
    private static SchemaSnapshot Snapshot() => new()
    {
        Organization = "goodshepherd20", OrganizationId = new Guid("ec4d281b-bbe7-f111-8cce-00155d007916"),
        Entities =
        [
            Table("account", Field("new_istenant", "choice", options: [100000001]),
                Field("new_istesttenant", "choice", options: [100000001]), Field("new_product", "string", length: 30)),
            Table("new_venuebooking", Field("new_tenantid", "lookup", ["account"])),
            Table("new_venueslotlock", Field("new_bookingid", "lookup", ["new_venuebooking"])),
            Table("new_survey", Field("new_tenantid", "lookup", ["account"])),
            Table("new_surveyanswer", "OrganizationOwned", Field("new_surveyid", "lookup", ["new_survey"])),
            Table("new_surveyhandraise", Field("new_tenantid", "lookup", ["account"]),
                Field("new_surveyid", "lookup", ["new_survey"]), Field("new_contactid", "lookup", ["contact"])),
            Table("list", Field("new_tenantid", "lookup", ["account", "contact"]))
        ]
    };

    /// <summary>為指定快照移除一個已發布欄，以驗證缺欄時的 fail-closed 覆蓋狀態。</summary>
    private static SchemaSnapshot RemoveField(SchemaSnapshot snapshot, string entityName, string fieldName) =>
        ReplaceField(snapshot, entityName, fieldName, _ => null);

    /// <summary>每次只改合成快照中的具名欄，避免測試共用可變 metadata。</summary>
    private static SchemaSnapshot ReplaceField(SchemaSnapshot snapshot, string entityName, string fieldName,
        Func<SchemaFieldState, SchemaFieldState?> update) => snapshot with
    {
        Entities = snapshot.Entities.Select(entity => entity.LogicalName != entityName
            ? entity
            : entity with { Fields = entity.Fields.Select(field => field.LogicalName == fieldName ? update(field) : field)
                .OfType<SchemaFieldState>().ToArray() }).ToArray()
    };

    /// <summary>每個測試表附本案正式主鍵形狀，無任何實機組織交易。</summary>
    private static SchemaEntityState Table(string name, params SchemaFieldState[] fields) =>
        Table(name, "UserOwned", fields);

    /// <summary>指定正式 owner，讓匿名答案測試形狀保留 OrganizationOwned 契約。</summary>
    private static SchemaEntityState Table(string name, string ownership, params SchemaFieldState[] fields) =>
        new(Guid.NewGuid(), name, name + "id", "new_name", ownership, true, false, false,
            [Field(name + "id", "Uniqueidentifier"), .. fields], []);

    /// <summary>合成查閱只填本測試用到的選項、長度及目標欄，其他屬性保持中性。</summary>
    private static SchemaFieldState Field(string name, string type, string[]? targets = null, int[]? options = null, int? length = null) =>
        new(Guid.NewGuid(), name, type, length, "None", false, targets ?? [], "", "", options ?? [], false);
}
