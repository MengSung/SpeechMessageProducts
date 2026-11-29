/*
檔案整體說明
目的與定位：FS 唯讀驗收包裝器的離線能力回歸，直接建立真正 ReadOnlySchemaService，
保護 UiFormXmlReader 需要的固定 systemform 轉換與已／未發布原始 XML 讀取，不執行 Live3P。
主要功能與流程：以操作區域合成 SDK 回傳數字 objecttypecode 的轉換與正式 alias，
由真正 reader 驗證結果；故障注入限制欄位、範圍、分頁與單次查詢能力，不能放行任意 FetchXML。
信任邊界：所有 XML、ID 與故障皆為本案合成，不讀 User Secrets、不建立 connector、不連線任何組織，
不匯入、不發布、不寫入業務資料；反射僅用於建立既有私有包裝器，不替換其方法或驗收斷言。
資源擁有權：每案獨占替身、查詢與包裝器，取消來源由 using 釋放；沒有獨立 timer、stream
或跨案可變快取。用於重入及競爭的受控工作在案例退出前等待完成，不在背景保留替身或能力。
維護驗證：決定性斷言核對實際轉換、SDK 讀取及完整 alias 回應；未授權請求不得到達替身，
原始 SDK fault 保真，已消費、取消或失效的查詢不能重播。離線成功不代表實機通過。
*/
using System;
using System.Linq;
using System.Reflection;
using System.ServiceModel;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Dynamics.Deployment.Tests.Ui;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Organizations;

/// <summary>直接保護 FS 真正能力邊界；合成 SDK 只提供可觀測的資料，不能代替包裝器授權。</summary>
public sealed class FsReadOnlySchemaServiceTests
{
    /// <summary>
    /// 重現 FS-LIVE-04 的真正 reader 呼叫鏈；未修復包裝器在官方轉換先拋 InvalidOperationException。
    /// 修復後兩來源都須經轉換及一次 SDK 讀取，且完整原始 XML 必須由 alias 還原，不能退回一般投影。
    /// </summary>
    /// <param name="unpublished">是否使用官方未發布唯讀訊息；不代表發布或寫入授權。</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadPage_FixedSystemformConversion_AllowsExactRead(bool unpublished)
    {
        var inner = new SchemaService();
        var service = Wrap(inner);
        var page = UiFormXmlReader.ReadPage(service, Query(), unpublished, CancellationToken.None);
        var row = Assert.Single(page.Entities);
        Assert.Equal(inner.Id, row.Id);
        Assert.Equal("<form><label description='完整原文'/></form>", row.GetAttributeValue<string>("formxml"));
        Assert.Equal(1, inner.Conversions);
        Assert.Equal(1, inner.Reads);
        Assert.Equal(unpublished, inner.Unpublished);
    }

    /// <summary>
    /// 重播 9.1 轉換的固定根屬性。false 須維持正式主鍵排序與單次 alias 能力，
    /// 任何其他值都必須在第二次 SDK 呼叫之前拒絕。
    /// </summary>
    /// <param name="value">現場回傳的 false 或合成的異常值。</param>
    /// <param name="allowed">能否使用正式 reader 完成唯讀查詢。</param>
    [Theory]
    [InlineData("false", true)]
    [InlineData("true", false)]
    [InlineData("0", false)]
    [InlineData("False", false)]
    public void ReadPage_OnPremiseRawOrderingDefault_RequiresExactFalse(string value, bool allowed)
    {
        var inner = new SchemaService
        {
            ChangeConversion = conversion =>
            {
                var xml = XElement.Parse(conversion);
                xml.SetAttributeValue("useraworderby", value);
                return xml.ToString(SaveOptions.DisableFormatting);
            },
            Observe = fetch => Assert.Equal("false", (string?)XElement.Parse(fetch.Query).Attribute("useraworderby"))
        };
        var service = Wrap(inner);
        if (allowed)
        {
            var result = UiFormXmlReader.ReadPage(service, Query(), false, CancellationToken.None);
            Assert.Equal(inner.Id, Assert.Single(result.Entities).Id);
        }
        else
        {
            Assert.Throws<InvalidOperationException>(() =>
                UiFormXmlReader.ReadPage(service, Query(), false, CancellationToken.None));
        }
        Assert.Equal(1, inner.Conversions);
        Assert.Equal(allowed ? 1 : 0, inner.Reads);
    }

    /// <summary>description、第二個實體與續頁 cookie 皆須無損保留，不能退回不同範圍的查詢。</summary>
    [Fact]
    public void ReadPage_DescriptionScopeAndPaging_ArePreserved()
    {
        var query = Query();
        query.ColumnSet.AddColumn("description");
        query.Criteria.Conditions[0].Values.Add("new_sample");
        query.PageInfo.PageNumber = 2;
        query.PageInfo.PagingCookie = "<cookie page='1' value='&'/>'";
        var inner = new SchemaService
        {
            Observe = fetch =>
            {
                var root = XElement.Parse(fetch.Query);
                Assert.Equal("2", (string?)root.Attribute("page"));
                Assert.Equal(query.PageInfo.PagingCookie, (string?)root.Attribute("paging-cookie"));
                Assert.Contains(root.Descendants("attribute"), item => (string?)item.Attribute("name") == "description");
                Assert.Collection(root.Descendants("value"), value => Assert.Equal("1", value.Value), value => Assert.Equal("2", value.Value));
            }
        };
        _ = UiFormXmlReader.ReadPage(Wrap(inner), query, false, CancellationToken.None);
        Assert.Equal(2, query.PageInfo.PageNumber);
        Assert.Single(query.Orders);
    }

    /// <summary>轉換前先驗完整固定查詢，所有非法欄位、範圍、join 與分頁在零 SDK 呼叫時拒絕。</summary>
    /// <param name="fault">本案獨占 query 的合成故障，不能使用真業務查詢。</param>
    [Theory]
    [InlineData("business")]
    [InlineData("all")]
    [InlineData("missing")]
    [InlineData("column")]
    [InlineData("duplicate-column")]
    [InlineData("join")]
    [InlineData("filter")]
    [InlineData("nested")]
    [InlineData("scope")]
    [InlineData("duplicate-scope")]
    [InlineData("order")]
    [InlineData("descending")]
    [InlineData("top")]
    [InlineData("distinct")]
    [InlineData("page")]
    [InlineData("count")]
    [InlineData("cookie")]
    [InlineData("parameter")]
    [InlineData("message")]
    public void Conversion_UnsupportedQuery_RejectsBeforeSdk(string fault)
    {
        var query = Query();
        var request = new QueryExpressionToFetchXmlRequest { Query = query };
        switch (fault)
        {
            case "business": query.EntityName = "contact"; break;
            case "all": query.ColumnSet.AllColumns = true; break;
            case "missing": query.ColumnSet.Columns.Remove("formid"); break;
            case "column": query.ColumnSet.AddColumn("privatevalue"); break;
            case "duplicate-column": query.ColumnSet.AddColumn("name"); break;
            case "join": query.AddLink("contact", "formid", "contactid"); break;
            case "filter": query.Criteria.AddCondition("type", ConditionOperator.Equal, 2); break;
            case "nested": query.Criteria.AddFilter(LogicalOperator.Or); break;
            case "scope": query.Criteria.Conditions[0].Values.Clear(); break;
            case "duplicate-scope": query.Criteria.Conditions[0].Values.Add("account"); break;
            case "order": query.AddOrder("name", OrderType.Ascending); break;
            case "descending": query.Orders[0].OrderType = OrderType.Descending; break;
            case "top": query.TopCount = 1; break;
            case "distinct": query.Distinct = true; break;
            case "page": query.PageInfo.PageNumber = 17; break;
            case "count": query.PageInfo.Count = 257; break;
            case "cookie": query.PageInfo.PagingCookie = new string('測', 6000); break;
            case "parameter": request.Parameters["extra"] = true; break;
            case "message": request.RequestName = "ImportSolution"; break;
        }
        var inner = new SchemaService();
        Assert.Throws<InvalidOperationException>(() => Wrap(inner).Execute(request));
        Assert.Equal(0, inner.Conversions);
        Assert.Equal(0, inner.Reads);
    }

    /// <summary>任意 FetchXML 無法自行取得能力，包括 DTD、join 及業務實體；未發布入口同樣拒絕。</summary>
    /// <param name="xml">本案合成且絕不送往真 SDK 的未授權文字。</param>
    [Theory]
    [InlineData("<fetch><entity name='systemform'/></fetch>")]
    [InlineData("<!DOCTYPE fetch [<!ENTITY x 'synthetic'>]><fetch>&x;</fetch>")]
    [InlineData("<fetch><entity name='contact'/></fetch>")]
    [InlineData("<fetch><entity name='systemform'><link-entity name='contact'/></entity></fetch>")]
    public void Fetch_WithoutConversion_RejectsBothSources(string xml)
    {
        var inner = new SchemaService();
        var service = Wrap(inner);
        Assert.Throws<InvalidOperationException>(() => service.RetrieveMultiple(new FetchExpression(xml)));
        Assert.Throws<InvalidOperationException>(() => service.Execute(
            new RetrieveUnpublishedMultipleRequest { Query = new FetchExpression(xml) }));
        Assert.Equal(0, inner.Conversions);
        Assert.Equal(0, inner.Reads);
    }

    /// <summary>單字元、alias、欄位、範圍或分頁遭變更即拒絕，且拒絕後原能力也不可重放。</summary>
    /// <param name="fault">相對於已驗證 FetchXML 的單一變更。</param>
    [Theory]
    [InlineData("space")]
    [InlineData("alias")]
    [InlineData("column")]
    [InlineData("scope")]
    [InlineData("page")]
    [InlineData("join")]
    public void Fetch_ChangedAfterConversion_RevokesCapability(string fault)
    {
        var inner = new SchemaService();
        var service = Wrap(inner);
        var fetch = ConvertedFetch(service, Query());
        var xml = XElement.Parse(fetch.Query);
        switch (fault)
        {
            case "alias": xml.Descendants("attribute").Single(item => (string?)item.Attribute("name") == "formxml").SetAttributeValue("alias", "other"); break;
            case "column": xml.Descendants("attribute").First().Remove(); break;
            case "scope": xml.Descendants("value").Single().Value = "99"; break;
            case "page": xml.SetAttributeValue("page", "2"); break;
            case "join": xml.Element("entity")!.Add(new XElement("link-entity", new XAttribute("name", "contact"))); break;
        }
        var changed = fault == "space" ? fetch.Query + " " : xml.ToString(SaveOptions.DisableFormatting);
        Assert.Throws<InvalidOperationException>(() => service.RetrieveMultiple(new FetchExpression(changed)));
        Assert.Throws<InvalidOperationException>(() => service.RetrieveMultiple(fetch));
        Assert.Equal(0, inner.Reads);
    }

    /// <summary>能力只可消費一次；已發布讀取後不得從未發布入口重放，即使文字完全相同。</summary>
    [Fact]
    public void Fetch_ConsumedOnce_CannotReplayAcrossSources()
    {
        var inner = new SchemaService();
        var service = Wrap(inner);
        var fetch = ConvertedFetch(service, Query());
        _ = service.RetrieveMultiple(fetch);
        Assert.Throws<InvalidOperationException>(() => service.Execute(new RetrieveUnpublishedMultipleRequest { Query = fetch }));
        Assert.Equal(1, inner.Reads);
    }

    /// <summary>新轉換取代舊候選，不累積能力；caller 修改原 query／response 不得修改已凍結的能力。</summary>
    [Fact]
    public void Conversion_ReplacesPreviousCandidate_AndFreezesCallerState()
    {
        var inner = new SchemaService();
        var service = Wrap(inner);
        var query = Query();
        var old = ConvertedFetch(service, query);
        query.PageInfo.PageNumber = 2;
        var current = ConvertedFetch(service, query);
        query.ColumnSet.AllColumns = true;
        inner.LastConversion!.Results["FetchXml"] = "<fetch><entity name='contact'/></fetch>";
        _ = service.RetrieveMultiple(current);
        Assert.Throws<InvalidOperationException>(() => service.RetrieveMultiple(old));
        Assert.Equal(1, inner.Reads);
    }

    /// <summary>並行 A/B owner 不可共享能力；每輪完成及拒絕後狀態均排空，無跨組織字典或保留清單。</summary>
    [Fact]
    public void IndependentWrappers_ConcurrentCycles_DoNotShareOrRetainCapabilities()
    {
        Parallel.For(0, 64, _ =>
        {
            var inner = new SchemaService();
            var service = Wrap(inner);
            var otherInner = new SchemaService();
            var other = Wrap(otherInner);
            for (var index = 0; index < 8; index++)
            {
                var fetch = ConvertedFetch(service, Query());
                Assert.Throws<InvalidOperationException>(() => other.RetrieveMultiple(fetch));
                Assert.Single(service.RetrieveMultiple(fetch).Entities);
                AssertNoPendingCapability(service);
            }
            Assert.Equal(8, inner.Conversions);
            Assert.Equal(8, inner.Reads);
            Assert.Equal(0, otherInner.Reads);
        });
    }

    /// <summary>同步 SDK 回呼重入同一包裝器必須 fail closed，不允許覆寫外層操作的候選能力。</summary>
    [Fact]
    public void Conversion_ReentrantSdkCall_IsRejectedWithoutSecondSdkCall()
    {
        var inner = new SchemaService();
        var service = Wrap(inner);
        inner.OnConversion = () => Assert.Throws<InvalidOperationException>(() => service.Execute(
            new QueryExpressionToFetchXmlRequest { Query = Query() }));
        _ = service.RetrieveMultiple(ConvertedFetch(service, Query()));
        Assert.Equal(1, inner.Conversions);
        Assert.Equal(1, inner.Reads);
    }

    /// <summary>已取消時，轉換、兩讀取入口與單列讀取都必須零 SDK；using 是取消來源唯一 owner。</summary>
    [Fact]
    public void CancellationBeforeEntry_PerformsZeroSdkCalls()
    {
        using var owner = new CancellationTokenSource();
        owner.Cancel();
        var inner = new SchemaService();
        var service = Wrap(inner, owner.Token);
        Assert.Throws<OperationCanceledException>(() => service.Execute(new QueryExpressionToFetchXmlRequest { Query = Query() }));
        Assert.Throws<OperationCanceledException>(() => service.RetrieveMultiple(Query()));
        Assert.Throws<OperationCanceledException>(() => service.Execute(new RetrieveUnpublishedMultipleRequest { Query = new FetchExpression("<fetch/>") }));
        Assert.Throws<OperationCanceledException>(() => service.Retrieve("organization", Guid.NewGuid(), new ColumnSet("languagecode")));
        Assert.Equal(0, inner.Conversions);
        Assert.Equal(0, inner.Reads);
    }

    /// <summary>SDK 返回時取消不得發布候選；轉換取消不啟動讀取，讀取取消則先排空且能力不可重放。</summary>
    /// <param name="duringConversion">故障注入位置；取消來源由本案確定釋放。</param>
    /// <param name="unpublished">驗證已／未發布的同一取消契約。</param>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void CancellationDuringSdk_DoesNotPublishOrRetain(bool duringConversion, bool unpublished)
    {
        using var owner = new CancellationTokenSource();
        var inner = new SchemaService();
        if (duringConversion) inner.OnConversion = owner.Cancel;
        else inner.OnRead = owner.Cancel;
        var service = Wrap(inner, owner.Token);
        Assert.Throws<OperationCanceledException>(() => UiFormXmlReader.ReadPage(service, Query(), unpublished, owner.Token));
        Assert.Equal(1, inner.Conversions);
        Assert.Equal(duringConversion ? 0 : 1, inner.Reads);
        AssertNoPendingCapability(service);
    }

    /// <summary>真 SDK fault 必須保留同一實例及詳細錯誤，不能被拒絕、包裝或同時發生的取消取代。</summary>
    /// <param name="duringConversion">注入轉換或實際讀取。</param><param name="unpublished">實際讀取來源。</param>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void SdkFault_IsPreservedAndCapabilityDrains(bool duringConversion, bool unpublished)
    {
        using var owner = new CancellationTokenSource();
        var fault = new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = -123, Message = "synthetic" });
        var inner = new SchemaService();
        if (duringConversion) { inner.ConversionFailure = fault; inner.OnConversion = owner.Cancel; }
        else { inner.ReadFailure = fault; inner.OnRead = owner.Cancel; }
        var service = Wrap(inner, owner.Token);
        var actual = Record.Exception(() => UiFormXmlReader.ReadPage(service, Query(), unpublished, owner.Token));
        Assert.Same(fault, actual);
        Assert.Equal(-123, fault.Detail.ErrorCode);
        AssertNoPendingCapability(service);
    }

    /// <summary>所有寫入與 Import／Publish／業務 Execute 均不入 SDK；拒絕訊息不能洩露請求原文。</summary>
    [Fact]
    public void WritesAndBusinessRequests_AreStillRejected()
    {
        var inner = new SchemaService();
        var service = Wrap(inner);
        foreach (var name in new[] { "ImportSolution", "PublishXml", "PublishAllXml", "Create", "Update", "Delete", "RetrieveMultiple" })
            Assert.Equal("FS Live3P SDK capability rejected.", Assert.Throws<InvalidOperationException>(() =>
                service.Execute(new OrganizationRequest(name))).Message);
        var row = new Entity("contact", Guid.NewGuid());
        Assert.Throws<InvalidOperationException>(() => service.Create(row));
        Assert.Throws<InvalidOperationException>(() => service.Update(row));
        Assert.Throws<InvalidOperationException>(() => service.Delete("contact", row.Id));
        Assert.Throws<InvalidOperationException>(() => service.Associate("contact", row.Id, new Relationship("synthetic"), []));
        Assert.Throws<InvalidOperationException>(() => service.Disassociate("contact", row.Id, new Relationship("synthetic"), []));
        Assert.Throws<InvalidOperationException>(() => service.RetrieveMultiple(new QueryExpression("contact")));
        Assert.Equal(0, inner.Conversions);
        Assert.Equal(0, inner.Reads);
    }

    /// <summary>錯誤轉換回應不得建立能力；DTD、join、非數字範圍與超量皆在表單讀取前拒絕。</summary>
    /// <param name="fault">只修改本案合成轉換，不依賴實機回應。</param>
    [Theory]
    [InlineData("dtd")]
    [InlineData("join")]
    [InlineData("scope")]
    [InlineData("column")]
    [InlineData("aggregate")]
    [InlineData("oversized")]
    [InlineData("encoding")]
    public void Conversion_InvalidResponse_CreatesNoCapability(string fault)
    {
        var inner = new SchemaService
        {
            ChangeConversion = text =>
            {
                if (fault == "dtd") return "<!DOCTYPE fetch [<!ENTITY x 'synthetic'>]><fetch>&x;</fetch>";
                if (fault == "oversized") return new string('x', 65537);
                if (fault == "encoding") return "\uD800";
                var xml = XElement.Parse(text);
                if (fault == "join") xml.Element("entity")!.Add(new XElement("link-entity", new XAttribute("name", "contact")));
                if (fault == "scope") xml.Descendants("value").Single().Value = "account";
                if (fault == "column") xml.Descendants("attribute").First().Remove();
                if (fault == "aggregate") xml.SetAttributeValue("aggregate", "true");
                return xml.ToString(SaveOptions.DisableFormatting);
            }
        };
        var service = Wrap(inner);
        Assert.Throws<InvalidOperationException>(() => service.Execute(new QueryExpressionToFetchXmlRequest { Query = Query() }));
        Assert.Equal(0, inner.Reads);
        AssertNoPendingCapability(service);
    }

    /// <summary>獨立依正式 alias 與 paging 契約組成 caller 的讀取文字，不能由包裝器私有欄位取得答案。</summary>
    /// <param name="service">真正受測包裝器。</param><param name="query">本案固定查詢。</param>
    /// <returns>應恰好等於真正 reader 產生的 FetchExpression。</returns>
    private static FetchExpression ConvertedFetch(IOrganizationService service, QueryExpression query)
    {
        var response = (QueryExpressionToFetchXmlResponse)service.Execute(new QueryExpressionToFetchXmlRequest { Query = query });
        var xml = XElement.Parse(response.FetchXml);
        xml.Descendants("attribute").Single(item => (string?)item.Attribute("name") == "formxml").SetAttributeValue("alias", "rawformxml");
        xml.SetAttributeValue("count", query.PageInfo.Count);
        xml.SetAttributeValue("page", query.PageInfo.PageNumber);
        xml.SetAttributeValue("paging-cookie", query.PageInfo.PagingCookie);
        return new FetchExpression(xml.ToString(SaveOptions.DisableFormatting));
    }

    /// <summary>生命週期斷言直接驗包裝器區域能力已清除，不以替身計數冒充內部排空。</summary>
    /// <param name="service">本案仍由 caller 擁有的包裝器，不觸發任何 SDK。</param>
    private static void AssertNoPendingCapability(IOrganizationService service) =>
        Assert.Null(service.GetType().GetField("pendingFetch", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(service));

    /// <summary>反射只建立既有私有巢狀能力邊界；直接呼叫 IOrganizationService 保留原例外型別。</summary>
    /// <param name="inner">本案獨占且不持有外部資源的合成 SDK。</param>
    /// <param name="ct">包裝器借用的取消訊號，由呼叫測試擁有並釋放來源。</param>
    /// <returns>與實機驗收相同的包裝器，不新增產品測試入口或更改其可見性。</returns>
    private static IOrganizationService Wrap(IOrganizationService inner, CancellationToken ct = default)
    {
        var type = typeof(ThreeProductSchemaLiveTests).GetNestedType("ReadOnlySchemaService", BindingFlags.NonPublic)!;
        return (IOrganizationService)Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null, args: [inner, ct], culture: null)!;
    }

    /// <summary>建立正式 reader 的固定七欄、單一 objecttypecode 範圍及有界主鍵分頁。</summary>
    /// <returns>由本案獨占的可變查詢，不引用其他測試或真實 metadata。</returns>
    private static QueryExpression Query()
    {
        var query = new QueryExpression("systemform")
        {
            ColumnSet = new ColumnSet("formid", "objecttypecode", "name", "type", "formactivationstate", "ismanaged", "formxml"),
            PageInfo = new PagingInfo { Count = 256, PageNumber = 1 }
        };
        query.Criteria.AddCondition("objecttypecode", ConditionOperator.In, "account");
        query.AddOrder("formid", OrderType.Ascending);
        return query;
    }

    /// <summary>
    /// 純記憶體合成 SDK，僅接受官方轉換與兩來源 FetchExpression；每案獨占計數及 ID，
    /// 沒有網路、client、背景工作或 Dispose 資源，未知呼叫立即失敗而非自動成功。
    /// </summary>
    private sealed class SchemaService : IOrganizationService
    {
        /// <summary>本案合成正式表單身份；不同測試不共用列或識別值。</summary>
        internal Guid Id { get; } = Guid.NewGuid();
        /// <summary>真正到達借用 SDK 的轉換次數，用以驗證取消及拒絕不入場。</summary>
        internal int Conversions { get; private set; }
        /// <summary>真正到達借用 SDK 的讀取次數，不包含本機能力驗證。</summary>
        internal int Reads { get; private set; }
        /// <summary>最後一次合成讀取的來源，不與其他測試共用。</summary>
        internal bool Unpublished { get; private set; }
        /// <summary>本案合成轉換回應，可用 caller mutation 驗能力不保存可變 SDK 引用。</summary>
        internal OrganizationResponse? LastConversion { get; private set; }
        /// <summary>轉換返回前的同步故障注入；不啟動背景工作或保存到其他測試。</summary>
        internal Action? OnConversion { get; set; }
        /// <summary>讀取返回前的同步取消注入，由測試 owner 管理來源。</summary>
        internal Action? OnRead { get; set; }
        /// <summary>本案要保真的原始轉換 fault，僅保留至本案結束。</summary>
        internal Exception? ConversionFailure { get; set; }
        /// <summary>本案要保真的原始讀取 fault。</summary>
        internal Exception? ReadFailure { get; set; }
        /// <summary>合成 XML 結構／容量故障，不接觸外部來源。</summary>
        internal Func<string, string>? ChangeConversion { get; init; }
        /// <summary>觀察真正到達 SDK 的 FetchXML，而非包裝器預計值。</summary>
        internal Action<FetchExpression>? Observe { get; init; }

        /// <summary>只為已知唯讀轉換與未發布表單查詢提供合成回應，禁止其他訊息。</summary>
        /// <param name="request">由真正包裝器放行的 SDK 請求。</param>
        /// <returns>本案獨占的官方訊息型別回應。</returns>
        public OrganizationResponse Execute(OrganizationRequest request)
        {
            if (request is QueryExpressionToFetchXmlRequest)
            {
                Conversions++;
                OnConversion?.Invoke();
                if (ConversionFailure is not null) throw ConversionFailure;
                LastConversion = UiFormFetchTestAdapter.Convert(request)!;
                if (ChangeConversion is not null)
                    LastConversion.Results["FetchXml"] = ChangeConversion((string)LastConversion.Results["FetchXml"]);
                return LastConversion;
            }
            var read = Assert.IsType<RetrieveUnpublishedMultipleRequest>(request);
            return new RetrieveUnpublishedMultipleResponse { Results = { ["EntityCollection"] = Read(read.Query, true) } };
        }

        /// <summary>已發布來源只接受實際 FetchExpression，禁止退回一般表單投影。</summary>
        /// <param name="query">能力邊界放行的唯一查詢。</param><returns>本案純記憶體頁面。</returns>
        public EntityCollection RetrieveMultiple(QueryBase query) => Read(query, false);

        /// <summary>驗真查詢型別後提供正式 alias；沒有來源 Entity 字典的共享快取。</summary>
        /// <param name="query">完整唯讀 FetchXML。</param><param name="unpublished">合成來源旗標。</param>
        /// <returns>一次性獨立頁面，生命週期只到本次測試結束。</returns>
        private EntityCollection Read(QueryBase query, bool unpublished)
        {
            var fetch = Assert.IsType<FetchExpression>(query);
            Reads++;
            Unpublished = unpublished;
            OnRead?.Invoke();
            if (ReadFailure is not null) throw ReadFailure;
            Observe?.Invoke(fetch);
            return new EntityCollection([new Entity("systemform", Id)
            {
                ["formid"] = Id, ["objecttypecode"] = "account",
                ["rawformxml"] = new AliasedValue("systemform", "formxml", "<form><label description='完整原文'/></form>")
            }]);
        }

        /// <summary>本替身不提供建立行為，誤放寫入即失敗。</summary>
        public Guid Create(Entity entity) => throw new NotSupportedException();
        /// <summary>本替身不提供單列讀取，避免測試不知情擴權。</summary>
        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet) => throw new NotSupportedException();
        /// <summary>本替身不提供更新行為。</summary>
        public void Update(Entity entity) => throw new NotSupportedException();
        /// <summary>本替身不提供刪除行為。</summary>
        public void Delete(string entityName, Guid id) => throw new NotSupportedException();
        /// <summary>本替身不提供建立關聯行為。</summary>
        public void Associate(string entityName, Guid id, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotSupportedException();
        /// <summary>本替身不提供解除關聯行為。</summary>
        public void Disassociate(string entityName, Guid id, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotSupportedException();
    }
}
