/*
檔案整體說明

目的與定位：本檔提供線 C G1-0b 的三項 D365 9.1 唯讀驗收，在核定的 goodshepherd20 證明已發布結構、檢視表與主表單契約。
主要功能與流程：測試執行者須設定 GS2_D365_READBACK=G1-0b；未設定時 xUnit 明示略過。啟用後先核對固定組織白名單、phase 9 與 G1 實體集合，再借正式部署組態建立獨占連線；先驗證服務端身分，才以 C-005 歸屬清冊檢查 G1 結構的正式身份、欄位及 Active 索引，或讀回已發布 UI 並逐筆比對清單重新產生的 XML SHA-256。結構驗收另以單欄已發布請求檢查 C-020 的六個選項及組織基礎語言標籤。
信任邊界與隔離：測試參數僅來自固定的 goodshepherd20 案例，環境變數只決定是否啟用，不能指定組織或連線。能力轉接器唯讀且限制資料表與 SDK 訊息，禁止寫入與未發布讀取。檢視在正式實體主鍵及物件類型下重算 FetchXml、LayoutXml，主表單以組織基礎語言重算 FormXml；兩種結果分開斷言，包含正式元件 ID、類型、啟用狀態及方案成員。
擁有權與生命週期：每個案例唯一擁有組態、取消來源與 SDK 租約，按租約、組態及取消來源的反向順序釋放；取消及傳輸逾時各上限三分鐘，已入場同步操作返回後才釋放租約。沒有背景工作、共享可變狀態、業務資料暫存或證據檔；XML 與 metadata 只活到個別案例結束。
失敗與驗證：phase 不符、目標漏列、元件缺失／重複、雜湊漂移、連線或清理失敗都使啟用案例失敗；僅輸出固定階段、核定組織與例外型別，避免洩漏 SDK 原始錯誤、秘密及 XML。編譯和離線測試發現僅驗證程式及案例註冊，實際讀回須由持有測試環境鎖的執行者另行執行。離線選項測試只建合成中繼資料，注入值與標籤漂移，沒有網路或資源 owner。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using PowerPlatform.Dataverse.Client;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessage.Dynamics.Deployment.Tests.Schema;
using SpeechMessage.Dynamics.Deployment.Ui;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live.Gs2;

/// <summary>只在執行者設定本包 opt-in 時執行參數化實機驗收；測試發現期間不載入組態或連線。</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class G1ReadbackTheoryAttribute : TheoryAttribute
{
    /// <summary>以明確值啟用 G1-0b；未啟用的案例會在測試報告標記略過。</summary>
    public G1ReadbackTheoryAttribute()
    {
        if (Environment.GetEnvironmentVariable("GS2_D365_READBACK") != "G1-0b")
            Skip = "G1-0b D365 readback requires GS2_D365_READBACK=G1-0b.";
    }
}

/// <summary>依 01 §6 及 01C 驗證 phase 9 的結構和兩類 UI XML，每項驗收各有獨立測試結果。</summary>
[Trait("Category", "LiveGS2")]
[Trait("Category", "Live3P")]
[Trait("Kind", "D365Readback")]
[Trait("WP", "G1-0b")]
public sealed class G1ReadbackTests
{
    /// <summary>同步 SDK 傳輸及案例取消各使用固定的三分鐘上限，逾時呼叫仍由租約排空。</summary>
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(10);

    /// <summary>嚴格編碼器不保存 XML；無效文字拒絕比對，避免替代字元掩蓋實際內容。</summary>
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    /// <summary>在目標組織的已發布資料逐項驗收 G1 實體、欄位、索引與方案納入。02 §7 完整 Verify 另驗整個部署宣告。</summary>
    /// <param name="organization">固定核定的 G1-0b 測試組織名稱。</param>
    [G1ReadbackTheory]
    [InlineData("goodshepherd20")]
    public void Schema_Verify_NoDrift(string organization) =>
        InOrganization(organization, "schema", (service, definition, target, _, _, ct) =>
        {
            var snapshot = SchemaMetadata.Read(service, target, ct, retrieveAsIfPublished: false);
            VerifyG1Structure(definition, snapshot, target);

            var field = definition.Entities.Single(entity => entity.LogicalName == "new_menuset")
                .Fields.Single(item => item.LogicalName == "new_menustate");
            var response = service.Execute(new RetrieveAttributeRequest
            {
                EntityLogicalName = "new_menuset",
                LogicalName = "new_menustate",
                RetrieveAsIfPublished = false
            }) as RetrieveAttributeResponse;
            Require(MatchMenuStateOptions(response?.AttributeMetadata, field.Options, snapshot.LanguageCode),
                "published G1 choice values and labels: new_menuset.new_menustate");
        });


    /// <summary>C-005 的 G1 專用結構驗收。只比對歸屬清冊的項目，父實體與方案身份只用於定位和履行元件參照。</summary>
    private static void VerifyG1Structure(SchemaDefinition definition, SchemaSnapshot snapshot, OrganizationDefinition target)
    {
        var solution = snapshot.Solutions.SingleOrDefault();
        Require(snapshot.Organization == target.Name && snapshot.OrganizationId != Guid.Empty &&
            solution is { Id: var solutionId, Managed: false } && solutionId != Guid.Empty && solution.Name == definition.Solution &&
            snapshot.Publishers.Count(publisher => publisher.Id == solution.PublisherId && publisher.Id != Guid.Empty &&
                publisher.Prefix == definition.Prefix) == 1, "published schema identity");
        var components = snapshot.Components.ToDictionary(component => (component.Type, component.ObjectId));
        var metadata = snapshot.Entities.ToDictionary(entity => entity.LogicalName, StringComparer.Ordinal);
        var declarations = definition.Entities.ToDictionary(entity => entity.LogicalName, StringComparer.Ordinal);
        foreach (var scope in G1SchemaOwnershipTests.G1Items(definition).GroupBy(item => item.Entity, StringComparer.Ordinal))
        {
            var expected = declarations[scope.Key];
            if (!metadata.TryGetValue(scope.Key, out var actual) || actual.Id == Guid.Empty ||
                !components.TryGetValue((1, actual.Id), out var root))
                throw new ReadbackMismatch("published schema entity: " + expected.LogicalName);
            var includesChildren = root.RootBehavior == 0 && root.RootId is null;
            foreach (var item in scope)
            {
                switch (item.Kind)
                {
                    case "entity" when expected.IsNew:
                        Require(actual.PrimaryName == expected.PrimaryName && actual.Ownership == expected.OwnershipType &&
                            actual.Audit == expected.Audit && actual.Managed == false &&
                            (!expected.OptimisticConcurrency.HasValue || actual.OptimisticConcurrency == expected.OptimisticConcurrency),
                            "published new entity: " + item.Name);
                        break;
                    case "entity":
                        // list 等既有實體僅新增受管欄位，不要求變更原有擁有權或稽核。
                        break;
                    case "field":
                        var expectedField = expected.Fields.Single(field => field.LogicalName == item.Name);
                        var field = actual.Fields.SingleOrDefault(value => value.LogicalName == item.Name);
                        Require(field is not null && field.Id != Guid.Empty &&
                            SchemaPlanner.Matches(expectedField, field, expected.IsNew && expected.Audit) &&
                            expectedField.Options.All(option => field.Options.Contains(option.Value)) &&
                            (includesChildren || components.ContainsKey((2, field.Id))),
                            "published G1 field: " + item.Entity + "." + item.Name);
                        break;
                    case "key":
                        var expectedKey = expected.Keys.Single(key => key.LogicalName == item.Name);
                        var key = actual.Keys.SingleOrDefault(value => value.LogicalName == item.Name);
                        Require(key is { Status: "Active" } && key.Id != Guid.Empty &&
                            key.Attributes.Order(StringComparer.Ordinal).SequenceEqual(expectedKey.Attributes.Order(StringComparer.Ordinal)) &&
                            (includesChildren || components.ContainsKey((14, key.Id))),
                            "published G1 key: " + item.Entity + "." + item.Name);
                        break;
                    default:
                        throw new ReadbackMismatch("unknown G1 schema identity");
                }
            }
        }
    }

    /// <summary>
    /// 核對已發布宮格狀態本地選項的完整值與組織基礎語言標籤。只接受每個值與基礎標籤各一筆，
    /// 標籤依實際語言碼取得，其他語系翻譯不影響本次驗收。
    /// </summary>
    internal static bool MatchMenuStateOptions(AttributeMetadata? attribute, IReadOnlyList<SchemaOption> expected, int language)
    {
        if (attribute is not PicklistAttributeMetadata
            { LogicalName: "new_menustate", OptionSet: { IsGlobal: false, Options: { Count: 6 } options } } ||
            expected.Count != 6 || language <= 0)
            return false;

        var actual = new Dictionary<int, string>();
        foreach (var option in options)
        {
            if (option?.Value is not { } value || option.Label?.LocalizedLabels is not { } translations)
                return false;
            var labels = translations.Where(item => item.LanguageCode == language).ToArray();
            if (labels.Length != 1 || string.IsNullOrWhiteSpace(labels[0].Label) || !actual.TryAdd(value, labels[0].Label))
                return false;
        }

        return expected.Select(option => option.Value).Distinct().Count() == expected.Count &&
            expected.All(option => actual.TryGetValue(option.Value, out var label) &&
                string.Equals(option.Label, label, StringComparison.Ordinal));
    }

    /// <summary>逐筆比對 G1 檢視已發布的 FetchXml 與 LayoutXml SHA-256，確認為啟用的正式方案成員。</summary>
    /// <param name="organization">固定核定的 G1-0b 測試組織名稱。</param>
    [G1ReadbackTheory]
    [InlineData("goodshepherd20")]
    public void View_Hash_Matches(string organization) =>
        InOrganization(organization, "view hashes", (service, definition, target, _, _, ct) =>
        {
            var (_, scope, entities) = ReadUi(service, definition, target, ct);
            foreach (var view in definition.Views.Where(view => entities.Contains(view.Entity)))
            {
                var row = PublishedComponent(scope, "savedquery", view.Entity, view.Name);
                Require(row.QueryType == 0 && row.State == 0 && row.IsDefault == view.IsDefault,
                    "published view state: " + view.Entity);
                var response = service.Execute(new RetrieveEntityRequest
                {
                    LogicalName = view.Entity,
                    EntityFilters = EntityFilters.Entity,
                    RetrieveAsIfPublished = false
                });
                var entity = (response as RetrieveEntityResponse)?.EntityMetadata;
                if (entity?.LogicalName != view.Entity || entity.MetadataId is not { } id || id == Guid.Empty ||
                    entity.ObjectTypeCode is not > 0 || string.IsNullOrWhiteSpace(entity.PrimaryIdAttribute))
                    throw new ReadbackMismatch("published view entity metadata: " + view.Entity);
                var expected = ViewDefinitions.Generate(definition, view,
                    primaryId: entity.PrimaryIdAttribute, objectTypeCode: entity.ObjectTypeCode.Value);
                Require(XmlHash(row.FetchXml) == XmlHash(UiXmlCanonicalizer.Normalize(expected.FetchXml)), "FetchXml hash: " + view.Entity);
                Require(XmlHash(row.LayoutXml) == XmlHash(UiXmlCanonicalizer.Normalize(expected.LayoutXml)), "LayoutXml hash: " + view.Entity);
            }
        });

    /// <summary>逐筆以組織基礎語言重算 G1 主表單 XML 並比對已發布 SHA-256，拒絕非主表單或未啟用表單。</summary>
    /// <param name="organization">固定核定的 G1-0b 測試組織名稱。</param>
    [G1ReadbackTheory]
    [InlineData("goodshepherd20")]
    public void Form_Hash_Matches(string organization) =>
        InOrganization(organization, "form hashes", (service, definition, target, _, _, ct) =>
        {
            var (metadata, scope, entities) = ReadUi(service, definition, target, ct);
            foreach (var form in definition.Forms.Where(form => entities.Contains(form.Entity)))
            {
                var row = PublishedComponent(scope, "systemform", form.Entity, form.Name);
                Require(row.QueryType == 2 && row.State == 1, "published main form state: " + form.Entity);
                var expected = FormXmlGenerator.Generate(definition, form, metadata.LanguageCode);
                Require(XmlHash(row.FetchXml) == XmlHash(UiXmlCanonicalizer.Normalize(expected)), "FormXml hash: " + form.Entity);
            }
        });

    /// <summary>執行單一固定目標的唯讀驗收，釋放所有資源後僅將安全階段及例外型別交給測試報告。</summary>
    /// <param name="organization">固定測試資料的組織名稱，會在載入秘密前核對。</param>
    /// <param name="operation">測試報告使用的固定驗收項目。</param>
    /// <param name="read">當前租約內同步完成的讀取，結束後不得持有 SDK 或快照。</param>
    private static void InOrganization(string organization, string operation,
        Action<IOrganizationService, SchemaDefinition, OrganizationDefinition, OrganizationCatalog, string, CancellationToken> read)
    {
        var stage = "opt-in";
        try
        {
            Require(Environment.GetEnvironmentVariable("GS2_D365_READBACK") == "G1-0b", "G1-0b opt-in");
            Require(organization == Gs2ReadbackTestBase.OrganizationName, "approved organization");
            using var deadline = new CancellationTokenSource(Timeout);
            var ct = deadline.Token;

            stage = "load phase 9";
            var root = RepositoryRoot();
            var catalog = OrganizationCatalog.Load(root);
            var target = catalog.GetTest(organization);
            Require(ProductionGuard.Authorize(["verify", "--org", organization], catalog, null, ct).Organization == target,
                "verify authorization");
            var definition = SchemaFiles.LoadForOrganization(root, target.Name);
            var entities = G1Entities(target.Name);
            var views = definition.Views.Where(view => entities.Contains(view.Entity)).Select(view => view.Entity);
            Require(definition.ActivePhase == 9 && entities.SetEquals(definition.Entities
                .Where(entity => entity.IsNew && entity.Fields.Any(field => field.LogicalName == entity.PrimaryName && field.Phase == 9))
                .Select(entity => entity.LogicalName)) &&
                MatchEntities(entities, views) && MatchEntities(entities, definition.Forms.Select(form => form.Entity)),
                "G1 manifest coverage");

            stage = "connect and verify organization";
            var configuration = DeploymentConfiguration.Create(typeof(UserSecretsOrganizationConnector).Assembly);
            using var configurationOwner = (IDisposable)configuration;
            var connector = new UserSecretsOrganizationConnector(configuration);
            using var lease = connector.Connect(target.Name);
            if (lease.Service is not OnPremiseClient client)
                throw new InvalidDataException("G1 readback requires the approved on-premises client.");
            client.Timeout = Timeout;
            var service = new PublishedMetadataService(client, entities, ct);
            ProductionGuard.VerifyServer(service, target, ct);

            stage = operation;
            read(service, definition, target, catalog, root, ct);
            ct.ThrowIfCancellationRequested();
            stage = "dispose";
        }
        catch (Exception exception)
        {
            // 只能回顯本檔發出的固定契約代號；SDK/組態等例外不帶 message 或 inner exception。
            var detail = exception is ReadbackMismatch mismatch ? ", " + mismatch.Message : "";
            var target = organization == Gs2ReadbackTestBase.OrganizationName ? organization : "unknown";
            throw new InvalidOperationException($"G1-0b {target} failed at {stage} ({exception.GetType().Name}{detail}).");
        }
    }

    /// <summary>從測試組件所在位置向上找方案，不接受目前目錄或環境變數重導測試組織白名單。</summary>
    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(System.AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "SpeechMessageProducts.sln"))) return directory.FullName;
        throw new InvalidDataException("G1 readback repository unavailable.");
    }

    /// <summary>G1-0b 固定的五個平台實體與三個好牧人專屬實體，獨立於受驗 manifest 以免漏列時空跑。</summary>
    private static HashSet<string> G1Entities(string organization)
    {
        var entities = new HashSet<string>(StringComparer.Ordinal)
            { "new_tenantapplication", "new_memberinvite", "new_menuset", "new_importjob", "new_tenantsetting" };
        if (organization == "goodshepherd20")
            entities.UnionWith(["new_pastoralnode", "new_memberdraft", "new_bulletin"]);
        return entities;
    }

    /// <summary>固定元件範圍須恰涵蓋 G1 實體且每個實體各一筆，避免遺漏或重複定義通過驗收。</summary>
    private static bool MatchEntities(HashSet<string> expected, IEnumerable<string> source)
    {
        var names = source.ToArray();
        return names.Length == expected.Count && expected.SetEquals(names);
    }

    /// <summary>以正式已發布 metadata 界定 UI 查詢範圍，僅投影 G1 實體 XML，仍由部署元件核對完整方案根。</summary>
    private static (SchemaSnapshot Metadata, UiViewScope Scope, HashSet<string> Entities) ReadUi(
        IOrganizationService service, SchemaDefinition definition, OrganizationDefinition target, CancellationToken ct)
    {
        var metadata = SchemaMetadata.Read(service, target, ct, retrieveAsIfPublished: false);
        var entities = G1Entities(target.Name);
        var uiDefinition = definition with { Entities = definition.Entities.Where(entity => entities.Contains(entity.LogicalName)).ToArray() };
        var scope = UiViewDeployment.ReadScope(service, uiDefinition, metadata, ct, publishedOnly: true);
        var publisher = metadata.Publishers.SingleOrDefault(row => row.Name == definition.Publisher);
        Require(scope.SolutionId != Guid.Empty && publisher is not null && scope.PublisherId == publisher.Id &&
            scope.EntityShells.Count(shell => entities.Contains(shell.Entity) && shell.EntityId != Guid.Empty &&
                !shell.NeedsInclude) == entities.Count, "published UI solution membership");
        return (metadata, scope, entities);
    }

    /// <summary>以清單的實體、名稱及類型定位唯一真實元件；只接受正式非空 ID 且屬平台 UI 方案。</summary>
    private static UiViewState PublishedComponent(UiViewScope scope, string type, string entity, string name)
    {
        var matches = scope.Published.Where(row => row.Type == type && row.Entity == entity && row.Name == name).ToArray();
        Require(matches.Length == 1 && matches[0].Id != Guid.Empty && !matches[0].Managed &&
            scope.IncludedIds.Contains(matches[0].Id), "published " + type + " identity: " + entity);
        return matches[0];
    }

    /// <summary>直接對有界 XML 的 UTF-8 位元組取 SHA-256，保留其元素順序及所有屬性，不輸出本文。</summary>
    private static string XmlHash(string xml) => Convert.ToHexString(SHA256.HashData(StrictUtf8.GetBytes(xml)));

    /// <summary>只接受本檔定義的契約代號，驗收不一致即中止，不以預設值或空集合當成功。</summary>
    private static void Require(bool condition, string contract)
    {
        if (!condition) throw new ReadbackMismatch(contract);
    }

    /// <summary>區隔由本檔控制的診斷和第三方例外；只保存安全契約代號，沒有底層錯誤或可釋放資源。</summary>
    private sealed class ReadbackMismatch(string contract) : Exception(contract);

    /// <summary>
    /// 只借用當前已驗證租約的 SDK，用型別與資料表白名單拒絕業務資料、未發布讀取與寫入。
    /// 只保留呼叫端的唯讀參考與取消 token，沒有快取、併行或獨立釋放責任。
    /// </summary>
    private sealed class PublishedMetadataService(IOrganizationService inner, HashSet<string> entities, CancellationToken ct) : IOrganizationService
    {
        /// <summary>只允許組織身分、已發布 metadata 及既有表單 reader 的查詢轉換。</summary>
        public OrganizationResponse Execute(OrganizationRequest request) => Read(() =>
        {
            var allowed = request switch
            {
                RetrieveCurrentOrganizationRequest { RequestName: "RetrieveCurrentOrganization" } => true,
                RetrieveAllEntitiesRequest { RequestName: "RetrieveAllEntities", RetrieveAsIfPublished: false } => true,
                RetrieveEntityRequest { RequestName: "RetrieveEntity", RetrieveAsIfPublished: false, LogicalName: var name } =>
                    name is not null && entities.Contains(name),
                RetrieveAttributeRequest
                {
                    RequestName: "RetrieveAttribute", RetrieveAsIfPublished: false,
                    EntityLogicalName: "new_menuset", LogicalName: "new_menustate", MetadataId: { } attributeId
                } => attributeId == Guid.Empty && entities.Contains("new_menuset"),
                QueryExpressionToFetchXmlRequest { RequestName: "QueryExpressionToFetchXml", Query: QueryExpression query } =>
                    UiFormXmlReader.ValidateQuery(query).All(entities.Contains),
                { RequestName: "RetrieveMultipleSystemFormsWithAllLabels" } =>
                    request.Parameters.Count == 1 && request.Parameters.TryGetValue("Query", out var formQuery)
                    && formQuery is QueryExpression
                    {
                        EntityName: "systemform", ColumnSet.AllColumns: false, LinkEntities.Count: 0,
                        ColumnSet.Columns: ["formxml"], Criteria.Filters.Count: 0, PageInfo: { Count: 1, PageNumber: 1 },
                        Criteria.Conditions: [{ AttributeName: "formid", Operator: ConditionOperator.Equal, Values: [Guid id] }]
                    } && id != Guid.Empty,
                _ => false
            };
            return allowed ? inner.Execute(request) : throw Rejected();
        });

        /// <summary>只讀正式組織的基礎語言欄，拒絕任意列及其他欄位。</summary>
        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet) => Read(() =>
            entityName == "organization" && id != Guid.Empty && !columnSet.AllColumns &&
            columnSet.Columns.SequenceEqual(["languagecode"])
                ? inner.Retrieve(entityName, id, columnSet) : throw Rejected());

        /// <summary>只允許現行有界 metadata/已發布 UI reader 的資料表；表單原始來源由既有 reader 驗證。</summary>
        public EntityCollection RetrieveMultiple(QueryBase query) => Read(() =>
            query is QueryExpression
            {
                EntityName: "publisher" or "solution" or "solutioncomponent" or "sdkmessagefilter" or
                    "sdkmessageprocessingstep" or "savedquery",
                ColumnSet.AllColumns: false, LinkEntities.Count: 0
            } || query is FetchExpression fetch && IsRawFormFetch(fetch.Query)
                ? inner.RetrieveMultiple(query) : throw Rejected());

        /// <summary>表單原始 XML alias 查詢限一個 systemform，禁止任何聯結或外部 XML 實體。</summary>
        private static bool IsRawFormFetch(string fetch)
        {
            // 轉換後額外加上有界 cookie 與 alias，仍限制在固定的小文件內。
            if (fetch.Length > 128 * 1024) return false;
            using var source = new StringReader(fetch);
            using var reader = XmlReader.Create(source, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 128 * 1024
            });
            var root = XElement.Load(reader);
            var entity = root.Elements().SingleOrDefault();
            return root.Name == "fetch" && entity?.Name == "entity" && (string?)entity.Attribute("name") == "systemform"
                && entity.Elements().All(element => element.Name.LocalName is "attribute" or "filter" or "order")
                && entity.Descendants().All(element => element.Name.LocalName is "attribute" or "filter" or "order"
                    or "condition" or "value")
                && entity.Elements("attribute").Any(attribute => (string?)attribute.Attribute("name") == "formxml"
                    && (string?)attribute.Attribute("alias") == "rawformxml");
        }

        /// <summary>唯讀驗收禁止建立任何資料或元件。</summary>
        public Guid Create(Entity entity) => throw Rejected();

        /// <summary>唯讀驗收禁止更新任何資料或元件。</summary>
        public void Update(Entity entity) => throw Rejected();

        /// <summary>唯讀驗收禁止刪除任何資料或元件。</summary>
        public void Delete(string entityName, Guid id) => throw Rejected();

        /// <summary>唯讀驗收禁止建立關聯。</summary>
        public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) =>
            throw Rejected();

        /// <summary>唯讀驗收禁止解除關聯。</summary>
        public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) =>
            throw Rejected();

        /// <summary>在同步 SDK 呼叫前後檢查同一取消訊號，不遺留工作或提早釋放連線。</summary>
        private T Read<T>(Func<T> read)
        {
            ct.ThrowIfCancellationRequested();
            var response = read();
            ct.ThrowIfCancellationRequested();
            return response;
        }

        /// <summary>能力邊界的固定拒絕訊息不回顯請求或回應內容。</summary>
        private static InvalidOperationException Rejected() => new("G1 readback requires published metadata reads.");
    }
}

/// <summary>以合成選項保護 C-020 的值與標籤配對，不使用 SDK 連線。</summary>
public sealed class G1MenuStateReadbackTests
{
    /// <summary>接受不同回傳次序，拒絕錯譯、重複值、額外值與缺少組織基礎語言。</summary>
    [Theory]
    [InlineData("ordered-differently", true)]
    [InlineData("label-drift", false)]
    [InlineData("duplicate-value", false)]
    [InlineData("extra-value", false)]
    [InlineData("missing-language", false)]
    public void MenuStateReadback_RequiresExactValuesAndBaseLanguageLabels(string fault, bool accepted)
    {
        const int language = 1028;
        var expected = new SchemaOption[]
        {
            new(100000000, "建立中"), new(100000001, "已就緒"), new(100000002, "換版中"),
            new(100000003, "待清理"), new(100000004, "已清理"), new(100000005, "失敗")
        };
        var attribute = new PicklistAttributeMetadata
        {
            LogicalName = "new_menustate",
            OptionSet = new OptionSetMetadata { IsGlobal = false }
        };
        foreach (var option in expected.Reverse())
        {
            var faultyFirst = option.Value == 100000000;
            var label = faultyFirst && fault == "label-drift" ? "其他" : option.Label;
            var value = faultyFirst && fault == "duplicate-value" ? 100000001 : option.Value;
            var code = faultyFirst && fault == "missing-language" ? 1033 : language;
            attribute.OptionSet.Options.Add(new OptionMetadata(new Label(label, code), value));
        }
        if (fault == "extra-value")
            attribute.OptionSet.Options.Add(new OptionMetadata(new Label("異常", language), 100000006));

        Assert.Equal(accepted, G1ReadbackTests.MatchMenuStateOptions(attribute, expected, language));
    }
}
