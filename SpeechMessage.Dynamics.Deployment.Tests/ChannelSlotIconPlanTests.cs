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
using System.IO;
using System.Linq;
using System.Text.Json;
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
            RetrieveEntityRequest read when read.LogicalName == "new_channelslot" => new RetrieveEntityResponse
            {
                Results = { ["EntityMetadata"] = new EntityMetadata
                {
                    LogicalName = read.LogicalName,
                    MetadataId = entityId,
                    IconVectorName = fault == "pending-icon" && read.RetrieveAsIfPublished ? "new_/pending.svg" :
                        fault == "replay" ? "new_/icons/new_channelslot.svg" : null,
                    IconSmallName = fault == "replay" ? "new_/icons/new_channelslot_16.png" : null,
                    IconMediumName = fault == "replay" ? "new_/icons/new_channelslot_32.png" : null
                } }
            },
            RetrieveUnpublishedMultipleRequest pending when pending.Query is QueryExpression { EntityName: "webresource" } query =>
                new RetrieveUnpublishedMultipleResponse { Results = { ["EntityCollection"] = RetrieveResources(query) } },
            _ => throw new NotSupportedException(request.RequestName)
        };

        /// <summary>固定方案、實體納入元件與圖示資源查詢。重複方案會送兩筆不同主鍵以驗唯一性。</summary>
        public EntityCollection RetrieveMultiple(QueryBase input)
        {
            var query = Assert.IsType<QueryExpression>(input);
            return query.EntityName switch
            {
                "solution" => fault == "duplicate-solution"
                    ? new EntityCollection([Solution(solutionId), Solution(Guid.NewGuid())])
                    : new EntityCollection([Solution(solutionId)]),
                "solutioncomponent" => new EntityCollection([new Entity("solutioncomponent", Guid.NewGuid())]),
                "webresource" => RetrieveResources(query),
                _ => throw new NotSupportedException(query.EntityName)
            };
        }

        /// <summary>以同名但內容不符的正式資源模擬在其他維運作業占用資源名稱的情況。</summary>
        private EntityCollection RetrieveResources(QueryExpression query)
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
            return fault == "same-name-different-image"
                ? new EntityCollection([new Entity("webresource", Guid.NewGuid())
                {
                    ["name"] = name, ["webresourcetype"] = new OptionSetValue(11), ["content"] = "AAAA"
                }])
                : new EntityCollection();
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
