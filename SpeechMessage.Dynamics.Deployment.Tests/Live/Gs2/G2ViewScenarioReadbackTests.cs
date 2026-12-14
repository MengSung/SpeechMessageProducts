/*
檔案整體說明
交易案例須標示 D365WriteReadback，讓唯讀入口只選取無寫入的查詢或結構驗證。
目的與定位：本測試檔驗證 G2-2 已發布關懷及祝福檢視對合成資料的實際篩選，並驗證 FetchXML 範圍轉換器保留原查詢條件且只命中本輪正式主鍵。
主要功能與流程：離線案例以合成 SDK 驗證 Published SavedQuery 的實體、名稱、系統檢視與啟用條件；系統欄 `querytype` 以 Int32 讀回，`statecode` 仍使用 OptionSetValue。因 D365 9.1 上 FetchXML 曾回報 0x80040203／0x80040216 且兩小時時間盒內未能確認根因，LiveGS2 在核對唯一啟用系統檢視後改用固定白名單 QueryExpression 重播期限／年度條件及本輪主鍵；證據保存查詢純值，不執行原 FetchXML。仍保留 FetchXML 範圍轉換器的離線安全案例。交易 fault 案例注入 SDK 失敗並核對診斷只輸出數字錯誤碼與請求序號。另以合成資料端驗證建立交易、外部唯讀查詢、清理交易的先後及失敗清理。LiveGS2 明確要求 `GS2_D365_READBACK=G2-2`；一項只讀案例使用隨機不存在主鍵，另一項以原子建立交易建立合成候選、在交易外查詢，再以獨立 Delete 交易回收候選。
使用邊界與維護：View 實體及名稱採固定白名單，檢視必須唯一、啟用且為系統檢視。查詢只加本輪主鍵，不回顯其他教會或 Contact 資料。候選資料使用本線預留代碼、獨立 GUID 與合成名稱。交易或 SDK 結果不確定時不重送建立，測試基底按原主鍵確認零殘留並保留錯誤類型。
資源與驗證：鎖、使用者組態、SDK lease、取消來源及證據目錄由 Gs2ReadbackTestBase 持有並依反序釋放；SDK 呼叫與整案均有時限，不建立背景工作或跨案例快取。交易故障測試使用案例擁有的臨時目錄並在 finally 回收。離線測試只證明轉換器與診斷契約，LiveGS2 才能證明 D365 發布檢視結果，兩者不可互相代替。
*/
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.IO;
using System.ServiceModel;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live.Gs2;

/// <summary>保護 G2 查詢轉接、移交後線 B 鎖 owner 及單列隔離契約。</summary>
public sealed class G2ViewScenarioReadbackTests
{
    /// <summary>G2-2 已移交線 B，讀回測試只接受 B 的鎖；仍屬線 C 的包維持 C owner。</summary>
    [Fact]
    public void ReadbackLockOwner_UsesCurrentG2TransferLane()
    {
        Assert.Equal("lane=B", Gs2ReadbackTestBase.ExpectedLaneOwner("G2-2"));
        Assert.Equal("lane=C", Gs2ReadbackTestBase.ExpectedLaneOwner("G2-0"));
        Assert.Throws<ArgumentOutOfRangeException>(() => Gs2ReadbackTestBase.ExpectedLaneOwner("G2-3"));
    }

    /// <summary>確認 helper 唯一讀回啟用系統檢視後，使用有界 QueryExpression 重播固定條件及本輪主鍵。</summary>
    [Fact]
    public void ReadPublishedViewMatchRequest_UsesExactSystemViewAndScopedQueryExpression()
    {
        var recordId = Guid.Parse("8b4b05bd-29f9-4e56-a4d1-a4135218b632");
        var view = new Entity("savedquery", Guid.Parse("60de0e27-93e4-4ddd-8b2f-13adfc580104"))
        {
            ["name"] = "逾期關懷任務",
            ["returnedtypecode"] = "new_caretask",
            ["querytype"] = 0,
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

        var scoped = Assert.IsType<QueryExpression>(request.Query);
        Assert.Equal("new_caretask", scoped.EntityName);
        Assert.Equal(2, scoped.TopCount);
        Assert.Equal("new_caretaskid", Assert.Single(scoped.ColumnSet.Columns));
        Assert.Equal(LogicalOperator.And, scoped.Criteria.FilterOperator);
        Assert.Collection(scoped.Criteria.Conditions,
            condition => { Assert.Equal("new_caretaskid", condition.AttributeName); Assert.Equal(recordId, condition.Values[0]); },
            condition => { Assert.Equal("statecode", condition.AttributeName); Assert.Equal(ConditionOperator.Equal, condition.Operator); Assert.Equal(0, condition.Values[0]); },
            condition => { Assert.Equal("new_taskstatus", condition.AttributeName); Assert.Equal(ConditionOperator.In, condition.Operator); Assert.Equal(100000000, condition.Values[0]); Assert.Equal(100000003, condition.Values[1]); },
            condition => { Assert.Equal("new_dueon", condition.AttributeName); Assert.Equal(ConditionOperator.LessEqual, condition.Operator); Assert.IsType<DateTime>(condition.Values[0]); });
    }

    /// <summary>缺少或以錯誤 SDK 型別表示的 querytype 必須拒絕，不能假定該列是系統檢視。</summary>
    [Fact]
    public void ReadPublishedViewMatchRequest_RejectsNonIntegerQueryType()
    {
        var view = PublishedView("d92dd8d9-4f0d-4a8d-9204-451e9c755401");
        view["querytype"] = new OptionSetValue(0);
        var service = new PublishedViewService(view);
        var probe = new Gs2ReadbackTestBase(service, "unused-offline-root", default);

        var error = Assert.ThrowsAny<Exception>(() =>
            probe.ReadPublishedViewMatchRequest("new_caretask", "逾期關懷任務",
                Guid.Parse("8b4b05bd-29f9-4e56-a4d1-a4135218b632")));

        Assert.Equal("G2-2 published system view identity", error.Message);
    }

    /// <summary>QueryExpression 查詢失敗時保存不含個資的條件證據，錯誤只含安全型別與證據位置。</summary>
    [Fact]
    public void PublishedViewContains_PreservesScopedQueryWhenSdkQueryFails()
    {
        var artifactRoot = Path.Combine(Path.GetTempPath(), "Gs2ReadbackTest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(artifactRoot);
        try
        {
            var service = new PublishedViewService(PublishedView("d92dd8d9-4f0d-4a8d-9204-451e9c755401"));
            var probe = new Gs2ReadbackTestBase(service, artifactRoot, default);

            var error = Assert.ThrowsAny<Exception>(() =>
                probe.PublishedViewContains("new_caretask", "逾期關懷任務",
                    Guid.Parse("8b4b05bd-29f9-4e56-a4d1-a4135218b632")));

            Assert.Contains("G2-2 view query failed (NotSupportedException)", error.Message, StringComparison.Ordinal);
            var evidencePath = Assert.Single(Directory.GetFiles(artifactRoot, "g2-2-view-query.json", SearchOption.AllDirectories));
            var evidence = File.ReadAllText(evidencePath);
            Assert.Contains("new_caretaskid", evidence, StringComparison.Ordinal);
            Assert.Contains("new_dueon", evidence, StringComparison.Ordinal);
            Assert.DoesNotContain("FetchXml", evidence, StringComparison.Ordinal);
            Assert.DoesNotContain("private server message", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(artifactRoot, recursive: true);
        }
    }

    /// <summary>交易 fault 摘要只保留 Dataverse 數字碼與失敗請求序號，不輸出原始伺服器本文。</summary>
    [Fact]
    public void ExecuteSelfCleaning_FaultSummaryContainsOnlySafeCodeAndRequestIndex()
    {
        var artifactRoot = Path.Combine(Path.GetTempPath(), "Gs2ReadbackTest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(artifactRoot);
        try
        {
            var id = Guid.Parse("cd64db53-baa7-4946-8ad6-429eb18354fe");
            var candidate = new Entity("account", id) { ["name"] = "synthetic" };
            var transaction = new ExecuteTransactionRequest { Requests = [] };
            transaction.Requests.Add(new CreateRequest { Target = candidate });
            transaction.Requests.Add(new DeleteRequest { Target = candidate.ToEntityReference() });
            var probe = new Gs2ReadbackTestBase(new ExecuteTransactionFaultService(), artifactRoot, default);

            var error = Assert.ThrowsAny<Exception>(() => probe.ExecuteSelfCleaning([candidate], transaction,
                _ => throw new InvalidOperationException("The synthetic transaction unexpectedly succeeded.")));

            Assert.Contains("Dataverse fault code[0]: 0x80040216", error.Message, StringComparison.Ordinal);
            Assert.Contains("faulted request index 3", error.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("synthetic private server message", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(artifactRoot, recursive: true);
        }
    }

    /// <summary>建立交易成功後，檢視讀取在交易外執行，完成或失敗都必須清掉同一候選主鍵。</summary>
    [Fact]
    public void ExecuteCreateReadCleanup_UsesSeparateTransactionsAndCleansAfterReadFailure()
    {
        var artifactRoot = Path.Combine(Path.GetTempPath(), "Gs2ReadbackTest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(artifactRoot);
        try
        {
            var id = Guid.Parse("0af3e890-f142-46e4-9714-6c92aaae7ba6");
            var candidate = new Entity("account", id)
            {
                ["name"] = "GS2-G2-2-synthetic",
                ["new_tenantcode"] = "g399"
            };
            var create = new ExecuteTransactionRequest { Requests = [] };
            create.Requests.Add(new CreateRequest { Target = candidate });
            var service = new SelfCleaningLifecycleService();
            var probe = new Gs2ReadbackTestBase(service, artifactRoot, default);

            var error = Assert.ThrowsAny<Exception>(() => probe.ExecuteCreateReadCleanup([candidate], create,
                () =>
                {
                    Assert.NotNull(service.Stored);
                    throw new InvalidOperationException("synthetic view read failure");
                }));

            Assert.Contains("create/readback failed (InvalidOperationException)", error.Message, StringComparison.Ordinal);
            Assert.Null(service.Stored);
            Assert.Equal("baseline,create,delete,baseline", string.Join(",", service.Operations));
        }
        finally
        {
            Directory.Delete(artifactRoot, recursive: true);
        }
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
        ["querytype"] = 0,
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

    /// <summary>只在 Execute 注入自清理交易 fault，其餘精確主鍵讀回皆回空集合以模擬回滾確認。</summary>
    private sealed class ExecuteTransactionFaultService : IOrganizationService
    {
        /// <summary>所有基線與交易後查核都回傳空集合，確定合成列沒有殘留。</summary>
        public EntityCollection RetrieveMultiple(QueryBase query) => new([]);

        /// <summary>模擬包含敏感本文的伺服器 fault，供安全診斷契約驗收。</summary>
        public OrganizationResponse Execute(OrganizationRequest request) =>
            throw new FaultException<OrganizationServiceFault>(new ExecuteTransactionFault
            {
                ErrorCode = unchecked((int)0x80040216),
                FaultedRequestIndex = 3,
                Message = "synthetic private server message"
            });

        /// <summary>這個合成案例必須透過交易入口執行，因此拒絕其他 SDK 寫入方式。</summary>
        public Guid Create(Entity entity) => throw new NotSupportedException();
        /// <summary>這個合成案例不使用逐筆更新。</summary>
        public void Update(Entity entity) => throw new NotSupportedException();
        /// <summary>這個合成案例不使用逐筆刪除。</summary>
        public void Delete(string entityName, Guid id) => throw new NotSupportedException();
        /// <summary>這個合成案例不建立關聯。</summary>
        public void Associate(string entityName, Guid id, Relationship relationship, EntityReferenceCollection rows) =>
            throw new NotSupportedException();
        /// <summary>這個合成案例不解除關聯。</summary>
        public void Disassociate(string entityName, Guid id, Relationship relationship, EntityReferenceCollection rows) =>
            throw new NotSupportedException();
        /// <summary>此案例只測資料列範圍與 fault 摘要，不允許單列取得。</summary>
        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet) => throw new NotSupportedException();
    }

    /// <summary>模擬獨立建立及刪除交易，讓回歸案例確認唯讀查詢與交易彼此分離。</summary>
    private sealed class SelfCleaningLifecycleService : IOrganizationService
    {
        /// <summary>單一合成帳戶目前存在狀態，隨測試服務回收。</summary>
        internal Entity? Stored { get; private set; }

        /// <summary>逐項記錄受控生命週期，證明讀取失敗後仍完成清理。</summary>
        internal List<string> Operations { get; } = [];

        /// <summary>以候選正式主鍵回讀目前合成列或明確回空結果。</summary>
        public EntityCollection RetrieveMultiple(QueryBase query)
        {
            var request = Assert.IsType<QueryExpression>(query);
            var primaryIds = request.Criteria.Conditions.SelectMany(condition => condition.Values)
                .OfType<Guid>().ToHashSet();
            if (Stored is null)
            {
                Operations.Add("baseline");
                return new EntityCollection([]);
            }

            Operations.Add("presence");
            if (!primaryIds.Contains(Stored.Id))
                return new EntityCollection([]);

            var row = new Entity(Stored.LogicalName, Stored.Id);
            foreach (var attribute in request.ColumnSet.Columns)
                if (Stored.Attributes.TryGetValue(attribute, out var value))
                    row[attribute] = value;
            return new EntityCollection([row]);
        }

        /// <summary>只接受明確的 Create 或 Delete ExecuteTransaction，拒絕把查詢包進交易。</summary>
        public OrganizationResponse Execute(OrganizationRequest request)
        {
            var transaction = Assert.IsType<ExecuteTransactionRequest>(request);
            if (transaction.Requests.All(item => item is CreateRequest))
            {
                Operations.Add("create");
                foreach (var create in transaction.Requests.Cast<CreateRequest>())
                    Stored = create.Target;
            }
            else if (transaction.Requests.All(item => item is DeleteRequest))
            {
                Operations.Add("delete");
                Stored = null;
            }
            else
            {
                throw new InvalidOperationException("Synthetic service refuses mixed transaction requests.");
            }

            return new ExecuteTransactionResponse();
        }

        /// <summary>此生命週期案例只透過 ExecuteTransaction 寫入。</summary>
        public Guid Create(Entity entity) => throw new NotSupportedException();
        /// <summary>此生命週期案例不逐筆更新。</summary>
        public void Update(Entity entity) => throw new NotSupportedException();
        /// <summary>此生命週期案例不逐筆刪除。</summary>
        public void Delete(string entityName, Guid id) => throw new NotSupportedException();
        /// <summary>此生命週期案例不建立關聯。</summary>
        public void Associate(string entityName, Guid id, Relationship relationship, EntityReferenceCollection rows) =>
            throw new NotSupportedException();
        /// <summary>此生命週期案例不解除關聯。</summary>
        public void Disassociate(string entityName, Guid id, Relationship relationship, EntityReferenceCollection rows) =>
            throw new NotSupportedException();
        /// <summary>此生命週期案例只執行集合讀回。</summary>
        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet) => throw new NotSupportedException();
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

    /// <summary>以線 B 已由 F12 建立的 g201 教會重播期限及年度情境，建立合成列後唯讀查詢並精確清理。</summary>
[Trait("Category", "LiveGS2")]
[Trait("WP", "G2-2")]
public sealed class G2ViewScenarioLiveReadbackTests
{
    private const int OpenStatus = 100000000;
    private const int CompletedStatus = 100000002;
    private const int FollowUpReason = 100000000;
    private const int Birthday = 100000000;
    private const int Active = 0;

    /// <summary>只讀執行主鍵限定的逾期關懷檢視，使用隨機不存在 ID 防止讀回其他教會資料列。</summary>
    [G2ViewScenarioReadbackFact]
    [Trait("Kind", "D365Readback")]
    public void G2_2_PublishedView_ExecutesSingleIdReadOnlyQuery()
    {
        var unknownId = Guid.NewGuid();
        Gs2ReadbackTestBase.Run("goodshepherd20", probe =>
            Assert.False(probe.PublishedViewContains("new_caretask", "逾期關懷任務", unknownId)), "G2-2");
    }

    /// <summary>測試已逾期、未逾期、已結案與當年祝福列符合固定 QueryExpression 條件並只清理本輪 Contact 與子列。</summary>
    [G2ViewScenarioReadbackFact]
    [Trait("Kind", "D365WriteReadback")]
    public void G2_2_PublishedViews_FilterScopedRowsAndCleanInOneTransaction()
    {
        Gs2ReadbackTestBase.Run("goodshepherd20", probe =>
        {
            var tenant = probe.ReadConfirmedLaneBTestTenant("g201");
            var contact = CreateContact(tenant);
            var now = DateTime.UtcNow;
            var overdue = CreateCareTask(tenant, contact, UniqueWeek(now.AddDays(-7)), now.AddDays(-2), OpenStatus);
            var future = CreateCareTask(tenant, contact, UniqueWeek(now.AddDays(2)), now.AddDays(2), OpenStatus);
            var completed = CreateCareTask(tenant, contact, UniqueWeek(now.AddDays(-14)), now.AddDays(-3), CompletedStatus);
            var greeting = CreateGreeting(tenant, contact, now.Year);
            Entity[] candidates = [contact, overdue, future, completed, greeting];

            var createTransaction = new ExecuteTransactionRequest { Requests = [], ReturnResponses = false };
            foreach (var row in candidates)
                createTransaction.Requests.Add(new CreateRequest { Target = row, Parameters = { ["SuppressDuplicateDetection"] = true } });

            probe.ExecuteCreateReadCleanup(candidates, createTransaction, () =>
            {
                Assert.True(probe.PublishedViewContains("new_caretask", "逾期關懷任務", overdue.Id));
                Assert.False(probe.PublishedViewContains("new_caretask", "逾期關懷任務", future.Id));
                Assert.False(probe.PublishedViewContains("new_caretask", "逾期關懷任務", completed.Id));
                Assert.True(probe.PublishedViewContains("new_greetinglog", "本年祝福", greeting.Id));
            });
        }, "G2-2");
    }

    /// <summary>建立本輪擁有的合成 Contact，隸屬既有 F12 教會且不含 LINE 身分或登入資料。</summary>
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
