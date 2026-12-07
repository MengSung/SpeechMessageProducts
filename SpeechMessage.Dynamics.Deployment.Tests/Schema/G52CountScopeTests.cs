/*
檔案整體說明
目的與定位：離線驗證 G5-2 測試教會筆數只能沿權威旗標和正式單目標關聯查詢。
主要功能與流程：用案例自有合成快照及 SDK 聚合回應，覆蓋直連、場地時格間接、錯組織、
不完整回傳、型別與主鍵漂移。斷言查詢不帶真人資料與狀態篩選，聚合失敗不公布零。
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
    /// <summary>合成範圍中，直連和線 A 指定的場地時格均連至同一固定帳戶旗標，模稜來源保持缺項。</summary>
    [Fact]
    public void QueryShapeRetainsTestFlagsAndExactOriginalBookingWithoutStatusFilter()
    {
        var queries = G52CountReadbackTests.BuildQueries(Snapshot());
        Assert.Equal(53, queries.Count);
        Assert.Equal(53, queries.Select(row => row.Entity).Distinct().Count());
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
    }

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
            Table("list", Field("new_tenantid", "lookup", ["account", "contact"]))
        ]
    };

    /// <summary>每個測試表附本案正式主鍵形狀，無任何實機組織交易。</summary>
    private static SchemaEntityState Table(string name, params SchemaFieldState[] fields) =>
        new(Guid.NewGuid(), name, name + "id", "new_name", "UserOwned", true, false, false,
            [Field(name + "id", "Uniqueidentifier"), .. fields], []);

    /// <summary>合成查閱只填本測試用到的選項、長度及目標欄，其他屬性保持中性。</summary>
    private static SchemaFieldState Field(string name, string type, string[]? targets = null, int[]? options = null, int? length = null) =>
        new(Guid.NewGuid(), name, type, length, "None", false, targets ?? [], "", "", options ?? [], false);
}
