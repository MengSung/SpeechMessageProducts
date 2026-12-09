/*
檔案整體說明
目的與定位：本測試檔驗證 G2-2 已發布關懷及祝福檢視對合成資料的實際篩選，並驗證 FetchXML 範圍轉換器保留原查詢條件且只命中本輪正式主鍵。
主要功能與流程：離線案例以合成 SDK 驗證 Published SavedQuery 的實體、名稱、系統檢視與啟用條件，並以合成 XML 驗證根層 AND 主鍵限制、拒絕實體不符、連結實體、空主鍵、DTD 及無效 XML。LiveGS2 案例明確要求 `GS2_D365_READBACK=G2-2`，由共用測試基底驗證固定 goodshepherd20、鎖及 SDK 身分，再建立僅含合成值的教會、Contact、關懷任務與祝福記錄，以已發布 SavedQuery 執行四筆主鍵限定查詢，並在單一 ExecuteTransactionRequest 中反序刪除全部候選。
使用邊界與維護：View 實體及名稱採固定白名單，檢視必須唯一、啟用且為系統檢視。查詢只加本輪主鍵，不回顯其他教會或 Contact 資料。候選資料使用本線預留代碼、獨立 GUID 與合成名稱。交易或 SDK 結果不確定時不重送建立，測試基底按原主鍵確認零殘留並保留錯誤類型。
資源與驗證：鎖、使用者組態、SDK lease、取消來源及證據目錄由 Gs2ReadbackTestBase 持有並依反序釋放；SDK 呼叫與整案均有時限，不建立背景工作或跨案例快取。離線測試只證明轉換器契約，LiveGS2 才能證明 D365 發布檢視結果，兩者不可互相代替。
*/
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.IO;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live.Gs2;

/// <summary>保護 G2 view scoped query 對原始 FetchXML 語意與單列範圍的安全轉換。</summary>
public sealed class G2ViewScenarioReadbackTests
{
    /// <summary>確認 live helper 只讀核定的唯一啟用 system view，並在執行查詢前加入本輪主鍵範圍。</summary>
    [Fact]
    public void ReadPublishedViewMatchRequest_UsesExactSystemViewAndScopedFetchXml()
    {
        var recordId = Guid.Parse("8b4b05bd-29f9-4e56-a4d1-a4135218b632");
        var view = new Entity("savedquery", Guid.Parse("60de0e27-93e4-4ddd-8b2f-13adfc580104"))
        {
            ["name"] = "逾期關懷任務",
            ["returnedtypecode"] = "new_caretask",
            ["querytype"] = new OptionSetValue(0),
            ["statecode"] = new OptionSetValue(0),
            ["fetchxml"] = "<fetch><entity name='new_caretask'><filter type='or'>" +
                "<condition attribute='new_taskstatus' operator='eq' value='100000000'/>" +
                "<condition attribute='new_taskstatus' operator='eq' value='100000003'/>" +
                "</filter></entity></fetch>"
        };
        var service = new PublishedViewService(view);
        var probe = new Gs2ReadbackTestBase(service, "unused-offline-root", default);

        var request = probe.ReadPublishedViewMatchRequest("new_caretask", "逾期關懷任務", recordId);

        Assert.Equal("savedquery", service.LastQuery!.EntityName);
        Assert.Equal(2, service.LastQuery.TopCount);
        Assert.Equal(6, service.LastQuery.ColumnSet.Columns.Count);
        Assert.Contains("savedqueryid", service.LastQuery.ColumnSet.Columns);
        Assert.Contains("fetchxml", service.LastQuery.ColumnSet.Columns);
        Assert.Contains("name", service.LastQuery.ColumnSet.Columns);
        Assert.Contains("querytype", service.LastQuery.ColumnSet.Columns);
        Assert.Contains("returnedtypecode", service.LastQuery.ColumnSet.Columns);
        Assert.Contains("statecode", service.LastQuery.ColumnSet.Columns);
        Assert.Equal(4, service.LastQuery.Criteria.Conditions.Count);
        Assert.Equal("name", service.LastQuery.Criteria.Conditions[0].AttributeName);
        Assert.Equal("逾期關懷任務", service.LastQuery.Criteria.Conditions[0].Values[0]);
        Assert.Equal("returnedtypecode", service.LastQuery.Criteria.Conditions[1].AttributeName);
        Assert.Equal("new_caretask", service.LastQuery.Criteria.Conditions[1].Values[0]);
        Assert.Equal("querytype", service.LastQuery.Criteria.Conditions[2].AttributeName);
        Assert.Equal(0, service.LastQuery.Criteria.Conditions[2].Values[0]);
        Assert.Equal("statecode", service.LastQuery.Criteria.Conditions[3].AttributeName);
        Assert.Equal(0, service.LastQuery.Criteria.Conditions[3].Values[0]);

        var fetch = Assert.IsType<FetchExpression>(request.Query).Query;
        var root = XDocument.Parse(fetch).Root!;
        var entity = Assert.Single(root.Elements("entity"));
        Assert.Contains(entity.Elements("filter"), filter => (string?)filter.Attribute("type") == "or" &&
            filter.Elements("condition").Count() == 2);
        var idFilter = Assert.Single(entity.Elements("filter"), filter =>
            filter.Elements("condition").Any(condition => (string?)condition.Attribute("attribute") == "new_caretaskid"));
        var idCondition = Assert.Single(idFilter.Elements("condition"));
        Assert.Equal("and", (string?)idFilter.Attribute("type"));
        Assert.Equal(recordId.ToString("D"), (string?)idCondition.Attribute("value"));
    }

    /// <summary>重複的已發布檢視名稱會失敗關閉，避免任選其中一份 FetchXML。</summary>
    [Fact]
    public void ReadPublishedViewMatchRequest_RejectsAmbiguousSystemViews()
    {
        var first = PublishedView("c073df45-0aef-40b4-a6f0-f7ab573c4a01");
        var second = PublishedView("de5740f4-6812-48ad-9911-d8583e721bca");
        var service = new PublishedViewService(first, second);
        var probe = new Gs2ReadbackTestBase(service, "unused-offline-root", default);

        var error = Assert.ThrowsAny<Exception>(() =>
            probe.ReadPublishedViewMatchRequest("new_caretask", "逾期關懷任務",
                Guid.Parse("8b4b05bd-29f9-4e56-a4d1-a4135218b632")));
        Assert.Equal("CX-008 complete scoped rows", error.Message);
    }

    /// <summary>即使原檢視含 OR 條件，主鍵限定必須另成根層 AND，不能併入 OR 而擴大查詢。</summary>
    [Fact]
    public void ConstrainToRecordId_PreservesOrAndAddsOuterAnd()
    {
        const string original = "<fetch><entity name='new_caretask'><attribute name='new_name'/>" +
            "<filter type='or'><condition attribute='new_taskstatus' operator='eq' value='100000000'/>" +
            "<condition attribute='new_taskstatus' operator='eq' value='100000003'/></filter></entity></fetch>";
        var id = Guid.Parse("8b4b05bd-29f9-4e56-a4d1-a4135218b632");

        var scoped = G2ViewReadbackScope.ConstrainToRecordId(original, "new_caretask", "new_caretaskid", id);
        var xml = XDocument.Parse(scoped);
        var entity = Assert.Single(xml.Root!.Elements("entity"));
        var filters = entity.Elements("filter").ToArray();
        Assert.Contains(filters, filter => (string?)filter.Attribute("type") == "or" &&
            filter.Elements("condition").Count() == 2);
        var exact = Assert.Single(filters, filter => (string?)filter.Attribute("type") == "and" &&
            filter.Elements("condition").Any(condition => (string?)condition.Attribute("attribute") == "new_caretaskid"));
        var condition = Assert.Single(exact.Elements("condition"));
        Assert.Equal("eq", (string?)condition.Attribute("operator"));
        Assert.Equal(id.ToString("D"), (string?)condition.Attribute("value"));
    }

    /// <summary>錯誤主體、Lookup 擴散、空主鍵及外部 XML 實體均須在 SDK 查詢前拒絕。</summary>
    [Theory]
    [InlineData("<fetch><entity name='new_greetinglog'/></fetch>", "new_caretask", "new_caretaskid")]
    [InlineData("<fetch><entity name='new_caretask'><link-entity name='contact'/></entity></fetch>", "new_caretask", "new_caretaskid")]
    public void ConstrainToRecordId_RejectsEntityMismatchAndLinks(string fetchXml, string entity, string primaryId)
    {
        Assert.Throws<InvalidDataException>(() => G2ViewReadbackScope.ConstrainToRecordId(fetchXml, entity, primaryId,
            Guid.Parse("8b4b05bd-29f9-4e56-a4d1-a4135218b632")));
    }

    /// <summary>拒絕空正式主鍵與試圖讀取本機 XML entity 的查詢本文。</summary>
    [Fact]
    public void ConstrainToRecordId_RejectsEmptyIdAndExternalEntities()
    {
        const string fetchXml = "<fetch><entity name='new_caretask'/></fetch>";
        var empty = Assert.Throws<ArgumentException>(() => G2ViewReadbackScope.ConstrainToRecordId(fetchXml,
            "new_caretask", "new_caretaskid", Guid.Empty));
        Assert.Equal("recordId", empty.ParamName);

        const string dtd = "<!DOCTYPE fetch [<!ENTITY x SYSTEM 'file:///c:/windows/win.ini'>]>" +
            "<fetch><entity name='new_caretask'>&x;</entity></fetch>";
        Assert.Throws<InvalidDataException>(() => G2ViewReadbackScope.ConstrainToRecordId(dtd,
            "new_caretask", "new_caretaskid", Guid.Parse("8b4b05bd-29f9-4e56-a4d1-a4135218b632")));
    }

    /// <summary>建立本機合成的系統檢視列，供唯一性拒絕案例使用。</summary>
    private static Entity PublishedView(string id) => new("savedquery", Guid.Parse(id))
    {
        ["name"] = "逾期關懷任務",
        ["returnedtypecode"] = "new_caretask",
        ["querytype"] = new OptionSetValue(0),
        ["statecode"] = new OptionSetValue(0),
        ["fetchxml"] = "<fetch><entity name='new_caretask'/></fetch>"
    };

    /// <summary>
    /// 每案只回傳預先指定的合成 SavedQuery，並保留 helper 真正送出的查詢物件供斷言。
    /// 此替身不連線、寫入或保留跨案例資料，其他 SDK 操作一律拒絕。
    /// </summary>
    private sealed class PublishedViewService(params Entity[] views) : IOrganizationService
    {
        /// <summary>helper 最近一次的 SavedQuery 條件，測試結束後隨 service 一併回收。</summary>
        internal QueryExpression? LastQuery { get; private set; }

        /// <summary>不支援單列讀取，確保 helper 只使用可檢視的有界集合查詢。</summary>
        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet) =>
            throw new NotSupportedException("Synthetic published view contract only.");

        /// <summary>驗證 helper 使用固定 savedquery 查詢，回傳案例擁有的合成系統檢視列。</summary>
        public EntityCollection RetrieveMultiple(QueryBase query)
        {
            LastQuery = Assert.IsType<QueryExpression>(query);
            Assert.Equal("savedquery", LastQuery.EntityName);
            var copies = views.Select(row =>
            {
                var copy = new Entity(row.LogicalName, row.Id);
                foreach (var attribute in row.Attributes)
                    copy[attribute.Key] = attribute.Value;
                return copy;
            }).ToList();
            return new EntityCollection(copies);
        }

        /// <summary>helper 僅應組裝 FetchExpression，本測試不允許 SDK Execute。</summary>
        public OrganizationResponse Execute(OrganizationRequest request) =>
            throw new NotSupportedException("Synthetic published view contract only.");

        /// <summary>本案例不得新增資料列。</summary>
        public Guid Create(Entity entity) => throw new NotSupportedException("Read-only synthetic service.");
        /// <summary>本案例不得修改資料列。</summary>
        public void Update(Entity entity) => throw new NotSupportedException("Read-only synthetic service.");
        /// <summary>本案例不得刪除資料列。</summary>
        public void Delete(string entityName, Guid id) => throw new NotSupportedException("Read-only synthetic service.");
        /// <summary>本案例不建立關聯。</summary>
        public void Associate(string entityName, Guid id, Relationship relationship, EntityReferenceCollection rows) =>
            throw new NotSupportedException("Read-only synthetic service.");
        /// <summary>本案例不解除關聯。</summary>
        public void Disassociate(string entityName, Guid id, Relationship relationship, EntityReferenceCollection rows) =>
            throw new NotSupportedException("Read-only synthetic service.");
    }
}

/// <summary>G2-2 逾期關懷與當年祝福的正式已發布檢視範圍驗收入口。</summary>
public sealed class G2ViewScenarioReadbackFactAttribute : FactAttribute
{
    /// <summary>一般全方案測試不得連線；只有明示 G2-2 LiveGS2 回合才能連線固定測試組織。</summary>
    public G2ViewScenarioReadbackFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("GS2_D365_READBACK") != "G2-2")
            Skip = "G2-2 published-view scenario requires GS2_D365_READBACK=G2-2.";
    }
}

/// <summary>以同組織正式 SavedQuery 執行期限及年度資料情境，所有候選只在單次交易內存在。</summary>
[Trait("Category", "LiveGS2")]
[Trait("Kind", "D365Readback")]
[Trait("WP", "G2-2")]
public sealed class G2ViewScenarioLiveReadbackTests
{
    private const int OpenStatus = 100000000;
    private const int CompletedStatus = 100000002;
    private const int FollowUpReason = 100000000;
    private const int Birthday = 100000000;
    private const int Active = 0;

    /// <summary>測試已逾期、未逾期、已結案與當年祝福列均依實際發布檢視 FetchXML 篩選。</summary>
    [G2ViewScenarioReadbackFact]
    public void G2_2_PublishedViews_FilterScopedRowsAndCleanInOneTransaction()
    {
        Gs2ReadbackTestBase.Run("goodshepherd20", probe =>
        {
            var tenantCode = probe.FindUnusedTenantCodes(1)[0];
            var tenant = CreateTenant(tenantCode);
            var contact = CreateContact(tenant);
            var now = DateTime.UtcNow;
            var overdue = CreateCareTask(tenant, contact, UniqueWeek(now.AddDays(-7)), now.AddDays(-2), OpenStatus);
            var future = CreateCareTask(tenant, contact, UniqueWeek(now.AddDays(2)), now.AddDays(2), OpenStatus);
            var completed = CreateCareTask(tenant, contact, UniqueWeek(now.AddDays(-14)), now.AddDays(-3), CompletedStatus);
            var greeting = CreateGreeting(tenant, contact, now.Year);
            Entity[] candidates = [tenant, contact, overdue, future, completed, greeting];

            var overdueQuery = probe.ReadPublishedViewMatchRequest("new_caretask", "逾期關懷任務", overdue.Id);
            var futureQuery = probe.ReadPublishedViewMatchRequest("new_caretask", "逾期關懷任務", future.Id);
            var completedQuery = probe.ReadPublishedViewMatchRequest("new_caretask", "逾期關懷任務", completed.Id);
            var greetingQuery = probe.ReadPublishedViewMatchRequest("new_greetinglog", "本年祝福", greeting.Id);
            var transaction = new ExecuteTransactionRequest { Requests = [], ReturnResponses = true };
            foreach (var row in candidates)
                transaction.Requests.Add(new CreateRequest { Target = row, Parameters = { ["SuppressDuplicateDetection"] = true } });

            var overdueIndex = AddQuery(overdueQuery);
            var futureIndex = AddQuery(futureQuery);
            var completedIndex = AddQuery(completedQuery);
            var greetingIndex = AddQuery(greetingQuery);
            for (var index = candidates.Length - 1; index >= 0; index--)
                transaction.Requests.Add(new DeleteRequest { Target = candidates[index].ToEntityReference() });

            probe.ExecuteSelfCleaning(candidates, transaction, response =>
            {
                var replies = Assert.IsType<ExecuteTransactionResponse>(response).Responses;
                Assert.Equal(transaction.Requests.Count, replies.Count);
                AssertMembership(replies[overdueIndex], overdue.Id, expected: true);
                AssertMembership(replies[futureIndex], future.Id, expected: false);
                AssertMembership(replies[completedIndex], completed.Id, expected: false);
                AssertMembership(replies[greetingIndex], greeting.Id, expected: true);
            });

            int AddQuery(RetrieveMultipleRequest request)
            {
                var index = transaction.Requests.Count;
                transaction.Requests.Add(request);
                return index;
            }
        }, "G2-2");
    }

    /// <summary>檢查檢視查詢只回傳單筆指定主鍵或明確空集合，不依顯示名稱判定。</summary>
    private static void AssertMembership(OrganizationResponse response, Guid id, bool expected)
    {
        var rows = Assert.IsType<RetrieveMultipleResponse>(response).EntityCollection;
        Assert.False(rows.MoreRecords);
        Assert.All(rows.Entities, row => Assert.Equal(id, row.Id));
        Assert.Equal(expected ? 1 : 0, rows.Entities.Count);
    }

    /// <summary>建立本輪獨有的旗標測試教會，正式帳戶 ID 固定且只在原交易存活。</summary>
    private static Entity CreateTenant(string code) => new("account", Guid.NewGuid())
    {
        ["name"] = Marker(),
        ["new_product"] = "GoodShepherd2",
        ["new_tenantcode"] = code,
        ["new_istenant"] = new OptionSetValue(100000001),
        ["new_istesttenant"] = new OptionSetValue(100000001)
    };

    /// <summary>建立隸屬本輪測試教會的合成 Contact，不含 LINE 身分或登入資料。</summary>
    private static Entity CreateContact(Entity tenant) => new("contact", Guid.NewGuid())
    {
        ["lastname"] = Marker(),
        ["parentcustomerid"] = tenant.ToEntityReference()
    };

    /// <summary>依期限與工作狀態建同教會關懷列，使用互異的正式去重鍵值。</summary>
    private static Entity CreateCareTask(Entity tenant, Entity contact, string triggerWeek, DateTime dueUtc,
        int taskStatus) => new("new_caretask", Guid.NewGuid())
    {
        ["new_name"] = Marker(),
        ["new_tenantid"] = tenant.ToEntityReference(),
        ["new_contactid"] = contact.ToEntityReference(),
        ["new_reason"] = new OptionSetValue(FollowUpReason),
        ["new_triggerweek"] = triggerWeek,
        ["new_dueon"] = DateTime.SpecifyKind(dueUtc, DateTimeKind.Utc),
        ["new_taskstatus"] = new OptionSetValue(taskStatus),
        ["statecode"] = new OptionSetValue(Active)
    };

    /// <summary>建立以本次年度記錄的新祝福列，檢視是否納入仍由已發布 FetchXML 決定。</summary>
    private static Entity CreateGreeting(Entity tenant, Entity contact, int year) => new("new_greetinglog", Guid.NewGuid())
    {
        ["new_name"] = Marker(),
        ["new_tenantid"] = tenant.ToEntityReference(),
        ["new_contactid"] = contact.ToEntityReference(),
        ["new_eventtype"] = new OptionSetValue(Birthday),
        ["new_year"] = year,
        ["statecode"] = new OptionSetValue(Active)
    };

    /// <summary>形成八字週鍵，不使用顯示欄位作資料列身分。</summary>
    private static string UniqueWeek(DateTime date) => date.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

    /// <summary>所有測試顯示名稱均為新產生的合成值，不含個資。</summary>
    private static string Marker() => "GS2-G2-2-" + Guid.NewGuid().ToString("N");

}

/// <summary>G2 檢視情境只用的 Published FetchXML 主鍵範圍限制器。</summary>
internal static class G2ViewReadbackScope
{
    private const int MaximumFetchCharacters = 64 * 1024;

    /// <summary>保留既有檢視邏輯，額外 AND 一筆核准主鍵，避免讀取其他資料列。</summary>
    internal static string ConstrainToRecordId(string fetchXml, string entity, string primaryId, Guid recordId)
    {
        if (recordId == Guid.Empty)
            throw new ArgumentException("A non-empty record identity is required.", nameof(recordId));
        if (fetchXml is null || fetchXml.Length is < 1 or > MaximumFetchCharacters ||
            (entity, primaryId) is not ("new_caretask", "new_caretaskid") and not ("new_greetinglog", "new_greetinglogid"))
            throw InvalidView();

        XDocument document;
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaximumFetchCharacters,
                IgnoreComments = true
            };
            using var input = new StringReader(fetchXml);
            using var reader = XmlReader.Create(input, settings);
            document = XDocument.Load(reader, LoadOptions.None);
        }
        catch (XmlException error)
        {
            throw new InvalidDataException("The published G2 view query is invalid.", error);
        }

        var root = document.Root;
        var entityElement = root?.Elements("entity").SingleOrDefault();
        if (root?.Name != "fetch" || entityElement?.Name != "entity" ||
            (string?)entityElement.Attribute("name") != entity || entityElement.Descendants("entity").Any() ||
            entityElement.Descendants("link-entity").Any() ||
            string.Equals((string?)root.Attribute("aggregate"), "true", StringComparison.OrdinalIgnoreCase))
            throw InvalidView();

        entityElement.Add(new XElement("filter", new XAttribute("type", "and"),
            new XElement("condition", new XAttribute("attribute", primaryId),
                new XAttribute("operator", "eq"), new XAttribute("value", recordId.ToString("D")))));
        var scoped = document.ToString(SaveOptions.DisableFormatting);
        if (scoped.Length > MaximumFetchCharacters)
            throw InvalidView();
        return scoped;
    }

    /// <summary>固定錯誤不回顯組織、檢視 XML 或業務資料。</summary>
    private static InvalidDataException InvalidView() => new("The published G2 view is outside the scoped readback contract.");
}
