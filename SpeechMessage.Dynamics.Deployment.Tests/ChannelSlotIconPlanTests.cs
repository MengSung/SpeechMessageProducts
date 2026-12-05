/*
檔案整體說明
目的與定位：保護 C-016／C-017 首批的 Channel 名額圖示唯讀計畫。測試透過實際部署 CLI 路由，
以合成 SDK 回應模擬固定測試複本、未受管理方案、實體元件及已／未發布圖示狀態。
主要流程：核對最多三個固定圖示的建立計畫與三個精確屬性。錯組織應在接線前拒絕，
同名錯複本、既有未審圖示差異、重複方案或異內容同名資源均不能輸出可套用計畫。
驗證與生命週期：替身只接受唯讀請求，所有寫入入口立即失敗。每案由 CLI 借用並歸還
一個 SDK 租約，其餘資料與輸出皆在案例內存活，無實際 D365 連線、寫入或背景工作。
*/
using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Organization;
using Microsoft.Xrm.Sdk.Query;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests;

/// <summary>以外部可見的命令、計畫與 SDK 操作核對圖示首批的範圍。</summary>
public sealed class ChannelSlotIconPlanTests
{
    private const string Command = "plan-gs2-channel-slot-icons";

    /// <summary>沒有既有圖示時只規劃三個新資源及三個固定 icon 屬性，輸出後租約已歸還。</summary>
    [Fact]
    public void Plan_PublishesOnlyApprovedAdditionsAndIconProperties()
    {
        var service = new IconService();
        var connector = new IconConnector(service);
        using var output = new StringWriter();

        Assert.Equal(0, DeploymentCli.Run([Command, "--org", "goodshepherd20"], connector, output, _ => { }));
        Assert.Equal(1, connector.Returns);
        using var document = JsonDocument.Parse(output.ToString());
        var plan = document.RootElement;
        Assert.Equal("new_channelslot", plan.GetProperty("entity").GetString());
        Assert.Equal("SpeechMessageCore", plan.GetProperty("solution").GetString());
        Assert.Equal(
            ["IconVectorName", "IconSmallName", "IconMediumName"],
            plan.GetProperty("icons").EnumerateArray().Select(item => item.GetProperty("property").GetString()));
        foreach (var icon in plan.GetProperty("icons").EnumerateArray())
        {
            Assert.True(icon.GetProperty("createResource").GetBoolean());
            Assert.True(icon.GetProperty("setProperty").GetBoolean());
            Assert.Equal(64, icon.GetProperty("sha256").GetString()!.Length);
        }
    }

    /// <summary>相同圖檔在目標方案且已設定全部屬性時，重跑計畫不提出建立、更新或發布。</summary>
    [Fact]
    public void Plan_RecognizesCompletedBatchWithoutChanges()
    {
        var connector = new IconConnector(new IconService("replay"));
        using var output = new StringWriter();

        Assert.Equal(0, DeploymentCli.Run([Command, "--org", "goodshepherd20"], connector, output, _ => { }));
        using var document = JsonDocument.Parse(output.ToString());
        foreach (var icon in document.RootElement.GetProperty("icons").EnumerateArray())
        {
            Assert.False(icon.GetProperty("createResource").GetBoolean());
            Assert.False(icon.GetProperty("setProperty").GetBoolean());
            Assert.NotEqual(Guid.Empty, icon.GetProperty("resourceId").GetGuid());
        }
        Assert.Equal(1, connector.Returns);
    }

    /// <summary>錯誤組織、正式旗標或追加寫入參數均在建立租約以前遭到拒絕。</summary>
    [Theory]
    [InlineData("construction", null)]
    [InlineData("association", null)]
    [InlineData("goodshepherd20", "--apply")]
    [InlineData("goodshepherd20", "--production")]
    public void Plan_RejectsUnauthorizedArgumentsBeforeConnecting(string organization, string? extra)
    {
        var connector = new IconConnector(new IconService());
        using var output = new StringWriter();
        var args = new[] { Command, "--org", organization };
        if (extra is not null) args = [.. args, extra];

        Assert.Equal(2, DeploymentCli.Run(args, connector, output, _ => { }));
        Assert.Equal(0, connector.Calls);
    }

    /// <summary>遇到不可信任的已發布或未發布資料即完整失敗，每種故障仍歸還租約。</summary>
    [Theory]
    [InlineData("wrong-copy")]
    [InlineData("pending-icon")]
    [InlineData("duplicate-solution")]
    [InlineData("same-name-different-image")]
    public void Plan_RefusesDriftAndReturnsLease(string fault)
    {
        var connector = new IconConnector(new IconService(fault));
        using var output = new StringWriter();

        Assert.Equal(1, DeploymentCli.Run([Command, "--org", "goodshepherd20"], connector, output, _ => { }));
        Assert.Equal(1, connector.Returns);
        Assert.DoesNotContain("\"icons\"", output.ToString(), StringComparison.Ordinal);
    }

    /// <summary>依核定計畫建立三個資源並分別發布，只更新三個圖示屬性及發布原實體。再取計畫得到零操作。</summary>
    [Theory]
    [InlineData("apply", true)]
    [InlineData("immediate-publish", false)]
    public void Apply_WritesOnlyThreeAssetsAndExactIconBindings(string scenario, bool requiresPublication)
    {
        var service = new IconService(scenario);
        var connector = new IconConnector(service);
        using var output = new StringWriter();
        using var artifacts = new IconArtifacts();

        Assert.True(Apply(connector, output, artifacts.Root, PlanDigest(connector)) == 0, output.ToString());
        string[] expected = ["Create", "Create", "Create", "PublishResources", "UpdateEntity"];
        Assert.Equal(requiresPublication ? [.. expected, "PublishEntity"] : expected, service.Writes);
        Assert.Equal(2, connector.Returns);
        var receipts = Directory.GetFiles(artifacts.Root, "after-icon-apply.json", SearchOption.AllDirectories);
        Assert.Single(receipts);
        using var planAfter = new StringWriter();
        Assert.Equal(0, DeploymentCli.Run([Command, "--org", "goodshepherd20"], connector, planAfter, _ => { }));
        using var document = JsonDocument.Parse(planAfter.ToString());
        foreach (var icon in document.RootElement.GetProperty("icons").EnumerateArray())
        {
            Assert.False(icon.GetProperty("createResource").GetBoolean());
            Assert.False(icon.GetProperty("setProperty").GetBoolean());
        }
    }

    /// <summary>驗證入口只接受發布後全數等值的圖示，保存可與寫前逐項核對的完整純值。</summary>
    [Fact]
    public void Verify_RecordsCompleteMatchingMetadataWithoutSdkWrites()
    {
        var service = new IconService("replay");
        var connector = new IconConnector(service);
        using var output = new StringWriter();
        using var artifacts = new IconArtifacts();

        Assert.Equal(0, DeploymentCli.Run(["verify-gs2-channel-slot-icons", "--org", "goodshepherd20"],
            connector, output, _ => { }, artifacts.Root));
        Assert.Contains("independently verified", output.ToString(), StringComparison.Ordinal);
        Assert.Single(Directory.GetFiles(artifacts.Root, "verified-icon-metadata.json", SearchOption.AllDirectories));
        Assert.Empty(service.Writes);
        Assert.Equal(1, connector.Returns);
    }

    /// <summary>不存在核准計畫或全表已有待發布變更時零寫入。其他屬性於更新後漂移時阻止實體發布並保存證據。</summary>
    [Theory]
    [InlineData("stale-plan", 0)]
    [InlineData("before-drift", 0)]
    [InlineData("after-drift", 5)]
    [InlineData("timestamp-outside-window", 5)]
    [InlineData("unknown-create", 1)]
    public void Apply_StopsWithoutRetryWhenEvidenceIsUncertain(string fault, int writes)
    {
        var service = new IconService(fault);
        var connector = new IconConnector(service);
        using var output = new StringWriter();
        using var artifacts = new IconArtifacts();
        var digest = fault == "stale-plan" ? new string('A', 64) : PlanDigest(connector);

        Assert.Equal(1, Apply(connector, output, artifacts.Root, digest));
        Assert.True(writes == service.Writes.Count, output.ToString());
        Assert.DoesNotContain("PublishEntity", service.Writes);
        Assert.Equal(connector.Calls, connector.Returns);
        if (writes > 0)
            Assert.Single(Directory.GetFiles(artifacts.Root, "before-icon-apply.json", SearchOption.AllDirectories));
    }

    /// <summary>授權雜湊以唯讀命令的單行 JSON 加固定行尾計算，與保存的計畫位元組一致。</summary>
    private static string PlanDigest(IconConnector connector)
    {
        using var output = new StringWriter();
        Assert.Equal(0, DeploymentCli.Run([Command, "--org", "goodshepherd20"], connector, output, _ => { }));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(output.ToString().TrimEnd('\r', '\n') + "\r\n")));
    }

    /// <summary>合成放行入口仍走正式解析與共享鎖流程，輸出及鎖只落於該測試的獨立目錄。</summary>
    private static int Apply(IconConnector connector, TextWriter output, string root, string digest) =>
        DeploymentCli.RunSynthetic(["apply-gs2-channel-slot-icons", "--org", "goodshepherd20", "--plan-sha256", digest],
            connector, output, fault => output.WriteLine(fault), root);

    /// <summary>每一個測試獨占的 Temp 輸出與鎖目錄；CLI 排空後由測試擁有者刪除，沒有跨案可變狀態。</summary>
    private sealed class IconArtifacts : IDisposable
    {
        internal string Root { get; } = Directory.CreateTempSubdirectory("channel-slot-icon-").FullName;

        /// <summary>測試已結束且租約已歸還，精確清除同一測試建立的目錄。</summary>
        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    /// <summary>將當次合成 SDK 交給 CLI，並以計數證明只有一個連線及確定性釋放。</summary>
    private sealed class IconConnector(IconService service) : IOrganizationConnector
    {
        internal int Calls { get; private set; }
        internal int Returns { get; private set; }

        /// <summary>回傳單案擁有的 SDK 替身，釋放動作只有單向計數。</summary>
        public OrganizationLease Connect(string name)
        {
            Assert.Equal("goodshepherd20", name);
            Calls++;
            return new OrganizationLease(service, () => Returns++);
        }
    }

    /// <summary>只模擬當次部署要讀的狀態，對未認得的要求或任何寫入立即拒絕。</summary>
    private sealed class IconService(string? fault = null) : IOrganizationService
    {
        private readonly Guid entityId = Guid.NewGuid();
        private readonly Guid solutionId = Guid.NewGuid();
        private readonly Guid[] resourceIds = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];
        private readonly Dictionary<string, Entity> created = new(StringComparer.Ordinal);
        private readonly HashSet<Guid> publishedResources = [];
        private EntityMetadata? pendingIcons;
        private EntityMetadata? publishedIcons;
        private readonly DateTime originalModifiedOn = DateTime.UtcNow.AddDays(-1);
        private DateTime? newModifiedOn;
        internal List<string> Writes { get; } = [];

        /// <summary>回傳核定測試複本、相同的兩份 metadata 或單一故障注入；未發布查詢只借用輸入。</summary>
        public OrganizationResponse Execute(OrganizationRequest request) => request switch
        {
            RetrieveCurrentOrganizationRequest => new RetrieveCurrentOrganizationResponse
            {
                Results = { ["Detail"] = new OrganizationDetail
                {
                    UniqueName = "goodshepherd20",
                    OrganizationId = fault == "wrong-copy" ? Guid.NewGuid() : new Guid("ec4d281b-bbe7-f111-8cce-00155d007916")
                } }
            },
            RetrieveEntityRequest read when read.LogicalName == "new_channelslot" =>
                new RetrieveEntityResponse { Results = { ["EntityMetadata"] = Metadata(read.RetrieveAsIfPublished) } },
            RetrieveUnpublishedMultipleRequest pending when pending.Query is QueryExpression { EntityName: "webresource" } query =>
                new RetrieveUnpublishedMultipleResponse { Results = { ["EntityCollection"] = RetrieveResources(query, true) } },
            QueryExpressionToFetchXmlRequest convert => ConvertForms(Assert.IsType<QueryExpression>(convert.Query)),
            RetrieveUnpublishedMultipleRequest pending when pending.Query is FetchExpression or QueryExpression { EntityName: "savedquery" } =>
                new RetrieveUnpublishedMultipleResponse { Results = { ["EntityCollection"] = new EntityCollection() } },
            CreateRequest create => CreateResource(create),
            UpdateEntityRequest update => UpdateIcons(update),
            PublishXmlRequest publish => Publish(publish),
            _ when request.RequestName is "RetrieveMultipleUnpublishedSystemFormsWithAllLabels" or "RetrieveMultipleSystemFormsWithAllLabels" =>
                new OrganizationResponse { Results = { ["EntityCollection"] = new EntityCollection() } },
            _ => throw new NotSupportedException(request.RequestName)
        };

        /// <summary>固定方案、實體納入元件與圖示資源查詢。重複方案會送兩筆不同主鍵以驗唯一性。</summary>
        public EntityCollection RetrieveMultiple(QueryBase input)
        {
            if (input is FetchExpression) return new EntityCollection();
            var query = Assert.IsType<QueryExpression>(input);
            return query.EntityName switch
            {
                "solution" => fault == "duplicate-solution"
                    ? new EntityCollection([Solution(solutionId), Solution(Guid.NewGuid())])
                    : new EntityCollection([Solution(solutionId)]),
                "solutioncomponent" => new EntityCollection([new Entity("solutioncomponent", Guid.NewGuid())]),
                "webresource" => RetrieveResources(query, false),
                "systemform" or "savedquery" => new EntityCollection(),
                _ => throw new NotSupportedException(query.EntityName)
            };
        }

        /// <summary>以同名但內容不符的正式資源模擬在其他維運作業占用資源名稱的情況。</summary>
        private EntityCollection RetrieveResources(QueryExpression query, bool unpublished)
        {
            var name = Assert.IsType<string>(Assert.Single(Assert.Single(query.Criteria.Conditions).Values));
            if (fault == "replay")
            {
                var fileName = Path.GetFileName(name);
                var index = fileName switch
                {
                    "new_channelslot.svg" => 0,
                    "new_channelslot_16.png" => 1,
                    "new_channelslot_32.png" => 2,
                    _ => throw new InvalidOperationException("Unknown fixed icon name.")
                };
                var path = Path.Combine(DeploymentCli.FindRepositoryRoot(), "d365", "webresources", "new_", "icons", fileName);
                return new EntityCollection([new Entity("webresource", resourceIds[index])
                {
                    ["name"] = name, ["webresourcetype"] = new OptionSetValue(index == 0 ? 11 : 5),
                    ["content"] = Convert.ToBase64String(File.ReadAllBytes(path))
                }]);
            }
            if (created.TryGetValue(name, out var resource) && (unpublished || publishedResources.Contains(resource.Id)))
                return new EntityCollection([resource]);
            return fault == "same-name-different-image"
                ? new EntityCollection([new Entity("webresource", Guid.NewGuid())
                {
                    ["name"] = name, ["webresourcetype"] = new OptionSetValue(11), ["content"] = "AAAA"
                }])
                : new EntityCollection();
        }

        /// <summary>在合成 SDK 將已驗實體名稱轉為固定物件代碼，讓真實 UI 發布護欄讀到相同的空頁。</summary>
        private static QueryExpressionToFetchXmlResponse ConvertForms(QueryExpression query)
        {
            Assert.Equal("systemform", query.EntityName);
            var xml = new XElement("fetch", new XElement("entity", new XAttribute("name", "systemform"),
                query.ColumnSet.Columns.Select(name => new XElement("attribute", new XAttribute("name", name))),
                new XElement("order", new XAttribute("attribute", "formid")),
                new XElement("filter", new XElement("condition", new XAttribute("attribute", "objecttypecode"),
                    new XAttribute("operator", "in"), new XElement("value", "10000")))));
            return new QueryExpressionToFetchXmlResponse { Results = { ["FetchXml"] = xml.ToString() } };
        }

        /// <summary>獨立建立完整讀回的純合成 metadata，前置與後置的稽核屬性漂移用以檢驗發布前拒絕。</summary>
        private EntityMetadata Metadata(bool unpublished)
        {
            var source = unpublished ? pendingIcons ?? publishedIcons : publishedIcons;
            var metadata = new EntityMetadata
            {
                LogicalName = "new_channelslot",
                MetadataId = entityId,
                IconVectorName = source?.IconVectorName ?? (fault == "pending-icon" && unpublished ? "new_/pending.svg" :
                    fault == "replay" ? "new_/icons/new_channelslot.svg" : null),
                IconSmallName = source?.IconSmallName ?? (fault == "replay" ? "new_/icons/new_channelslot_16.png" : null),
                IconMediumName = source?.IconMediumName ?? (fault == "replay" ? "new_/icons/new_channelslot_32.png" : null),
                IsAuditEnabled = new BooleanManagedProperty(unpublished && (fault == "before-drift" ||
                    fault == "after-drift" && pendingIcons is not null))
            };
            Set(metadata, nameof(EntityMetadata.Attributes), Array.Empty<AttributeMetadata>());
            Set(metadata, nameof(EntityMetadata.Keys), Array.Empty<EntityKeyMetadata>());
            Set(metadata, nameof(EntityMetadata.OneToManyRelationships), Array.Empty<OneToManyRelationshipMetadata>());
            Set(metadata, nameof(EntityMetadata.ManyToOneRelationships), Array.Empty<OneToManyRelationshipMetadata>());
            Set(metadata, nameof(EntityMetadata.ManyToManyRelationships), Array.Empty<ManyToManyRelationshipMetadata>());
            Set(metadata, nameof(EntityMetadata.Privileges), Array.Empty<SecurityPrivilegeMetadata>());
            Set(metadata, nameof(EntityMetadata.ModifiedOn), source is null ? originalModifiedOn : newModifiedOn ?? originalModifiedOn);
            return metadata;
        }

        /// <summary>SDK 的唯讀集合僅由測試模擬伺服器填入，產品路徑不使用反射。</summary>
        private static void Set(EntityMetadata metadata, string name, object value) =>
            typeof(EntityMetadata).GetProperty(name)!.SetValue(metadata, value);

        /// <summary>只接受 Web Resource 新增。模擬供應端已建立、回覆遺失時，命令必須停止且保留寫前回執。</summary>
        private CreateResponse CreateResource(CreateRequest request)
        {
            Assert.Equal("webresource", request.Target.LogicalName);
            Assert.Equal("SpeechMessageCore", request.Parameters["SolutionUniqueName"]);
            var row = request.Target;
            row.Id = Guid.NewGuid();
            created.Add(row.GetAttributeValue<string>("name"), row);
            Writes.Add("Create");
            if (fault == "unknown-create") throw new TimeoutException();
            return new CreateResponse { Results = { ["id"] = row.Id } };
        }

        /// <summary>只接受精確表名與三項圖示設定，應用端不可夾帶名稱、稽核或其他設定。</summary>
        private UpdateEntityResponse UpdateIcons(UpdateEntityRequest request)
        {
            Assert.Equal("SpeechMessageCore", request.SolutionUniqueName);
            Assert.True(request.MergeLabels);
            Assert.Equal("new_channelslot", request.Entity.LogicalName);
            Assert.Null(request.Entity.DisplayName);
            Assert.Null(request.Entity.IsAuditEnabled);
            Assert.Equal("new_/icons/new_channelslot.svg", request.Entity.IconVectorName);
            Assert.Equal("new_/icons/new_channelslot_16.png", request.Entity.IconSmallName);
            Assert.Equal("new_/icons/new_channelslot_32.png", request.Entity.IconMediumName);
            Assert.Equal(3, publishedResources.Count);
            newModifiedOn = fault == "timestamp-outside-window" ? DateTime.UtcNow.AddHours(1) : DateTime.UtcNow;
            if (fault == "immediate-publish") publishedIcons = request.Entity;
            else pendingIcons = request.Entity;
            Writes.Add("UpdateEntity");
            return new UpdateEntityResponse();
        }

        /// <summary>限定兩類發布各自使用明列的清冊，發現 PublishAll 或額外實體由替身拒絕。</summary>
        private PublishXmlResponse Publish(PublishXmlRequest request)
        {
            var scope = System.Xml.Linq.XElement.Parse(request.ParameterXml);
            Assert.Equal("importexportxml", scope.Name.LocalName);
            var item = Assert.Single(scope.Elements());
            if (item.Name.LocalName == "webresources")
            {
                var ids = item.Elements("webresource").Select(node => Guid.Parse(node.Value)).ToArray();
                Assert.Equal(created.Values.Select(row => row.Id).Order(), ids.Order());
                publishedResources.UnionWith(ids);
                Writes.Add("PublishResources");
            }
            else
            {
                Assert.Equal("entities", item.Name.LocalName);
                Assert.Equal("new_channelslot", Assert.Single(item.Elements("entity")).Value);
                publishedIcons = pendingIcons;
                pendingIcons = null;
                Writes.Add("PublishEntity");
            }
            return new PublishXmlResponse();
        }

        /// <summary>產生只屬於合成組織的同名未受管理方案列。</summary>
        private static Entity Solution(Guid id) => new("solution", id)
        {
            ["uniquename"] = "SpeechMessageCore",
            ["ismanaged"] = false
        };

        /// <summary>圖示計畫不讀取任意業務資料列。</summary>
        public Entity Retrieve(string name, Guid id, ColumnSet columns) => throw new NotSupportedException();
        /// <summary>唯讀計畫禁止建立資源。</summary>
        public Guid Create(Entity entity) => throw new NotSupportedException();
        /// <summary>唯讀計畫禁止更新實體或資源。</summary>
        public void Update(Entity entity) => throw new NotSupportedException();
        /// <summary>唯讀計畫禁止刪除資料。</summary>
        public void Delete(string name, Guid id) => throw new NotSupportedException();
        /// <summary>唯讀計畫禁止關聯更新。</summary>
        public void Associate(string name, Guid id, Relationship relationship, EntityReferenceCollection related) => throw new NotSupportedException();
        /// <summary>唯讀計畫禁止移除關聯。</summary>
        public void Disassociate(string name, Guid id, Relationship relationship, EntityReferenceCollection related) => throw new NotSupportedException();
    }
}
