/*
 * 檔案整體說明
 * 目的與定位：合成 SDK 驗證 C-032 的唯讀案件查閱鍵盤點。
 * 主要情境：配置重複查閱、空欄、已啟用或未啟用的鍵，以及錯組織與錯索引。
 * 斷言只讀指定欄與組織，並對不完整來源停止。替身拒絕所有預期外的 SDK 訊息。
 * 使用邊界與維護：全部資料與租約只在案例記憶體，沒有網路、背景工作、個資或外部資源。
 */
using System;
using System.IO;
using System.Threading;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Organization;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>核對 C-032 的分頁唯讀盤點與固定 Lookup 鍵契約。</summary>
public sealed class ApplicationKeyReadinessTests
{
    /// <summary>既有空值與多筆相同案件分開計數，存在重複時選已核准的備案。</summary>
    [Fact]
    public void Inspect_Lookup_Reports_Only_Counts_And_Duplicates()
    {
        var first = Guid.NewGuid();
        var service = new ReadService { Values = [null, first, first, Guid.NewGuid(), null] };
        var result = ApplicationKeyReadiness.Inspect(service, CancellationToken.None);

        Assert.Equal(5, result.Total);
        Assert.Equal(2, result.Empty);
        Assert.Equal(3, result.Populated);
        Assert.Equal(1, result.Duplicates);
        Assert.Equal("Missing", result.IndexStatus);
        Assert.Equal("UseStringFallback", result.Decision);
    }

    /// <summary>只有 Active 且欄位精確相符可驗收，非 Active 的已存在索引進入字串備案。</summary>
    [Theory]
    [InlineData(null, "PlanLookupKey")]
    [InlineData(EntityKeyIndexStatus.Active, "LookupKeyActive")]
    [InlineData(EntityKeyIndexStatus.Pending, "UseStringFallback")]
    [InlineData(EntityKeyIndexStatus.Failed, "UseStringFallback")]
    public void Inspect_Separates_Metadata_Readiness_From_Active_Index(EntityKeyIndexStatus? state, string expected)
    {
        var result = ApplicationKeyReadiness.Inspect(new ReadService { IndexStatus = state }, CancellationToken.None);
        Assert.Equal(expected, result.Decision);
    }

    /// <summary>錯誤的來源組織與占用同名索引的欄位漂移，在任何業務列讀取前拒絕。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Inspect_Rejects_Wrong_Identity_Or_Key_Shape(bool wrongOrganization)
    {
        var service = new ReadService
        {
            WrongOrganization = wrongOrganization,
            WrongKeyColumn = !wrongOrganization,
            IndexStatus = EntityKeyIndexStatus.Active
        };
        Assert.Throws<InvalidDataException>(() => ApplicationKeyReadiness.Inspect(service, CancellationToken.None));
        Assert.Equal(0, service.Queries);
    }

    /// <summary>由真 CLI 路由確認合法範圍只借用一次租約，摘要僅含計數。</summary>
    [Fact]
    public void Cli_Only_Reports_Counts_And_Returns_Lease()
    {
        var id = Guid.NewGuid();
        var connector = new ReadConnector(new ReadService { Values = [id, id, null] });
        using var output = new StringWriter();
        var exit = DeploymentCli.Run(["inspect-application-key", "--org", "goodshepherd20"],
            connector, output, failure => throw failure);

        Assert.Equal(0, exit);
        Assert.Contains("rows=3 empty=1 populated=2 duplicates=1 index=Missing decision=UseStringFallback", output.ToString(),
            StringComparison.Ordinal);
        Assert.DoesNotContain(id.ToString(), output.ToString(), StringComparison.Ordinal);
        Assert.Equal(1, connector.Connections);
        Assert.Equal(1, connector.Returns);
    }

    /// <summary>其他組織或要求套用的輸入在借 SDK 租約前拒絕。</summary>
    [Theory]
    [InlineData("construction", null)]
    [InlineData("goodshepherd20", "--apply")]
    public void Cli_Rejects_Out_Of_Scope_Request(string organization, string? flag)
    {
        var connector = new ReadConnector(new ReadService());
        string[] args = ["inspect-application-key", "--org", organization];
        if (flag is not null) args = [.. args, flag];
        using var output = new StringWriter();
        var exit = DeploymentCli.Run(args, connector, output, failure => throw failure);
        Assert.Equal(2, exit);
        Assert.Equal(0, connector.Connections);
    }

    /// <summary>合成租約只保存當案服務，Dispose 時以計數呈現確定性歸還。</summary>
    private sealed class ReadConnector(ReadService service) : IOrganizationConnector
    {
        /// <summary>已借用的租約數。</summary>
        internal int Connections { get; private set; }

        /// <summary>已歸還的租約數。</summary>
        internal int Returns { get; private set; }

        /// <summary>避免使用真連線，僅允許從核准命令到合成服務的分流。</summary>
        public OrganizationLease Connect(string organization)
        {
            Assert.Equal("goodshepherd20", organization);
            Connections++;
            return new OrganizationLease(service, () => Returns++);
        }
    }

    /// <summary>以精確參數回覆兩個唯讀 metadata 訊息和單欄資料查詢。</summary>
    private sealed class ReadService : IOrganizationService
    {
        /// <summary>只保存合成案件識別，空值用來測試盤點分開計數。</summary>
        internal Guid?[] Values { get; init; } = [null];

        /// <summary>測試用索引狀態，空值模擬尚未建立。</summary>
        internal EntityKeyIndexStatus? IndexStatus { get; init; }

        /// <summary>模擬同名組織但正式識別不符。</summary>
        internal bool WrongOrganization { get; init; }

        /// <summary>模擬同名索引由不同欄位占用。</summary>
        internal bool WrongKeyColumn { get; init; }

        /// <summary>資料查詢呼叫次數，應在讀取前可用於檢查拒絕路徑。</summary>
        internal int Queries { get; private set; }

        /// <summary>只提供組織識別或已發布的 account metadata，其他訊息均拒絕。</summary>
        public OrganizationResponse Execute(OrganizationRequest request)
        {
            if (request is RetrieveCurrentOrganizationRequest)
                return new RetrieveCurrentOrganizationResponse
                {
                    Results = { ["Detail"] = new OrganizationDetail
                    {
                        UniqueName = "goodshepherd20",
                        OrganizationId = WrongOrganization ? Guid.NewGuid() : Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916")
                    } }
                };
            var retrieve = Assert.IsType<RetrieveEntityRequest>(request);
            Assert.Equal("account", retrieve.LogicalName);
            Assert.False(retrieve.RetrieveAsIfPublished);
            var entity = new EntityMetadata { LogicalName = "account" };
            var lookup = new LookupAttributeMetadata
            {
                LogicalName = "new_applicationid", Targets = ["new_tenantapplication"]
            };
            typeof(AttributeMetadata).GetProperty(nameof(AttributeMetadata.IsValidForRead))!.SetValue(lookup, true);
            typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Attributes))!.SetValue(entity, new AttributeMetadata[] { lookup });
            EntityKeyMetadata[] keys = [];
            if (IndexStatus is { } status)
            {
                var key = new EntityKeyMetadata
                {
                    LogicalName = "new_ak_tenantapplication",
                    MetadataId = Guid.NewGuid(),
                    KeyAttributes = [WrongKeyColumn ? "new_tenantcode" : "new_applicationid"]
                };
                typeof(EntityKeyMetadata).GetProperty(nameof(EntityKeyMetadata.EntityKeyIndexStatus))!.SetValue(key, status);
                keys = [key];
            }
            typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Keys))!.SetValue(entity, keys);
            return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = entity } };
        }

        /// <summary>驗證業務資料來源只查 account 及單一核定 lookup，傳回合成資料。</summary>
        public EntityCollection RetrieveMultiple(QueryBase query)
        {
            Queries++;
            var expression = Assert.IsType<QueryExpression>(query);
            Assert.Equal("account", expression.EntityName);
            Assert.Equal("new_applicationid", Assert.Single(expression.ColumnSet.Columns));
            Assert.Equal("accountid", Assert.Single(expression.Orders).AttributeName);
            var rows = new EntityCollection();
            foreach (var value in Values)
            {
                var row = new Entity("account", Guid.NewGuid());
                if (value is { } id) row["new_applicationid"] = new EntityReference("new_tenantapplication", id);
                rows.Entities.Add(row);
            }
            return rows;
        }

        /// <summary>唯讀契約拒絕建立。</summary>
        public Guid Create(Entity entity) => throw new NotSupportedException();
        /// <summary>唯讀契約拒絕更新。</summary>
        public void Update(Entity entity) => throw new NotSupportedException();
        /// <summary>唯讀契約拒絕刪除。</summary>
        public void Delete(string entityName, Guid id) => throw new NotSupportedException();
        /// <summary>不得額外讀取單筆業務資料。</summary>
        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet) => throw new NotSupportedException();
        /// <summary>唯讀契約拒絕增加關聯。</summary>
        public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotSupportedException();
        /// <summary>唯讀契約拒絕移除關聯。</summary>
        public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotSupportedException();
    }
}
