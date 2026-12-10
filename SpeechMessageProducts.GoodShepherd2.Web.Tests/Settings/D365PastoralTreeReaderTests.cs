/*
檔案整體說明

目的與定位：驗證 G1-6 正式牧養樹讀取器的部署隔離、測試教會邊界、完整快照及租約生命週期。

主要功能與流程：以合成 D365 SDK 回覆 WhoAmI、啟用測試教會及牧養節點，確認有效讀取保留
不同正式 ID 的同名節點；錯誤組織、空教會、非測試教會及分頁不完整均拒絕發布。

使用邊界與維護：Moq 僅替代 SDK 傳輸，測試執行正式 D365PastoralTreeReader 與正式拓撲快照。
每個案例獨立擁有 SDK、連線租約與組織資料，不啟動網路或背景工作。測試結束確認租約僅歸還
一次；錯誤資料故障須標記 fault。此合成結果不是 goodshepherd20 已發布欄鍵讀回。

驗證方式：Release 定向執行本檔，涵蓋兩個有效同名主體、錯誤部署、錯誤教會及不完整查詢。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Pastoral;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Settings;

/// <summary>檢查固定部署、啟用測試教會、正式節點 ID 與同步 SDK 租約的單次歸還。</summary>
public sealed class D365PastoralTreeReaderTests
{
    private static readonly Guid Organization = Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916");
    private static readonly string[] DuplicateNodeNames = ["同名職分", "同名職分"];

    /// <summary>有效教會的兩個同名正式節點都保留，且完整讀取後恰歸還一個 SDK 租約。</summary>
    [Fact]
    public async Task ReadAsync_PreservesSameNameRowsWithDifferentIdsAndReleasesLease()
    {
        using var fixture = new Fixture();
        var reader = fixture.CreateReader();

        var result = await reader.ReadAsync(Organization, fixture.ChurchId, CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(Organization, result!.OrganizationId);
        Assert.Equal(fixture.ChurchId, result.ChurchId);
        Assert.Equal(new[] { fixture.FirstNodeId, fixture.SecondNodeId }, result.Nodes.Select(node => node.Id));
        Assert.Equal(DuplicateNodeNames, result.Nodes.Select(node => node.Name));
        Assert.Equal(1, fixture.Acquired);
        Assert.Equal(1, fixture.Released);
        Assert.Equal(0, fixture.Faulted);
    }

    /// <summary>錯誤組織或空教會必須在借用 SDK 前拒絕，不會發出任何遠端查詢。</summary>
    [Theory]
    [InlineData("wrong-organization")]
    [InlineData("empty-church")]
    public async Task ReadAsync_RejectsInvalidRequestedScopeBeforeLease(string scenario)
    {
        using var fixture = new Fixture();
        var reader = fixture.CreateReader();
        Guid organization = scenario == "wrong-organization" ? Guid.NewGuid() : Organization;
        Guid church = scenario == "empty-church" ? Guid.Empty : fixture.ChurchId;

        await Assert.ThrowsAsync<ArgumentException>(() => reader.ReadAsync(organization, church, CancellationToken.None));

        Assert.Equal(0, fixture.Acquired);
        Assert.Equal(0, fixture.Released);
    }

    /// <summary>停用或非測試帳戶、分頁未完整或讀取期間世代改變均須拒絕發布，並確定歸還租約。</summary>
    [Theory]
    [InlineData("disabled")]
    [InlineData("not-test-tenant")]
    [InlineData("wrong-product")]
    [InlineData("partial")]
    [InlineData("duplicate-id")]
    [InlineData("wrong-node-church")]
    [InlineData("changed-tree-version")]
    public async Task ReadAsync_RejectsUntrustedOrIncompleteSourceAndFaultsLease(string scenario)
    {
        using var fixture = new Fixture { Scenario = scenario };
        var reader = fixture.CreateReader();

        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() =>
            reader.ReadAsync(Organization, fixture.ChurchId, CancellationToken.None));
        if (scenario == "changed-tree-version")
            Assert.IsType<TenantSettingVersionConflictException>(error);

        Assert.Equal(1, fixture.Acquired);
        Assert.Equal(1, fixture.Released);
        Assert.Equal(1, fixture.Faulted);
    }

    /// <summary>組態必須固定 GoodShepherd2 與 goodshepherd20，建構時拒絕錯誤的組織部署。</summary>
    [Fact]
    public void Constructor_RejectsNonGoodshepherdTestOrganization()
    {
        using var fixture = new Fixture();

        Assert.Throws<InvalidOperationException>(() => new D365PastoralTreeReader(fixture.Manager.Object,
            new SchedulingOptions("GoodShepherd2", Guid.NewGuid(), "Server=synthetic.invalid;Database=test")));
    }

    /// <summary>AddLaneB 僅在 Host 產品與組織都固定為 goodshepherd20 時解析正式 D365 reader。</summary>
    [Theory]
    [InlineData("ec4d281b-bbe7-f111-8cce-00155d007916", true)]
    [InlineData("00000000-0000-0000-0000-000000000001", false)]
    public void AddLaneB_RegistersPastoralTreeReaderOnlyForApprovedOrganization(string organization, bool expected)
    {
        var builder = WebApplication.CreateBuilder();
        var deploymentId = Guid.Parse(organization);
        builder.Configuration["Channels:OrganizationId"] = organization;
        builder.Services.AddSingleton(new SchedulingOptions("GoodShepherd2", deploymentId,
            "Server=synthetic.invalid;Database=test"));
        builder.Services.AddSingleton(Mock.Of<IDataverseConnectionManager>());

        LaneBComposition.AddLaneB(builder);

        using var provider = builder.Services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        if (expected)
            Assert.IsType<D365PastoralTreeReader>(scope.ServiceProvider.GetRequiredService<IPastoralTreeReader>());
        else
            Assert.Null(scope.ServiceProvider.GetService<IPastoralTreeReader>());
    }

    /// <summary>每個測試擁有隔離的 SDK fixture；正常讀取歸還一次，故障同時 fault 並歸還。</summary>
    private sealed class Fixture : IDisposable
    {
        private readonly Mock<IOrganizationService> service = new(MockBehavior.Strict);
        private readonly Mock<IClientLease> lease = new(MockBehavior.Strict);
        internal readonly Mock<IDataverseConnectionManager> Manager = new(MockBehavior.Strict);
        internal readonly Guid ChurchId = Guid.NewGuid();
        internal readonly Guid FirstNodeId = Guid.NewGuid();
        internal readonly Guid SecondNodeId = Guid.NewGuid();
        internal string Scenario { get; init; } = "valid";
        internal int Acquired { get; private set; }
        internal int Released { get; private set; }
        internal int Faulted { get; private set; }
        private readonly Guid revisionId = Guid.NewGuid();
        private bool treeWasRead;

        /// <summary>建立有效測試教會及兩筆同名資料，僅 SDK mock 決定資料回覆與租約計數。</summary>
        internal Fixture()
        {
            service.Setup(item => item.Execute(It.IsAny<OrganizationRequest>())).Returns<OrganizationRequest>(request =>
            {
                Assert.IsType<Microsoft.Crm.Sdk.Messages.WhoAmIRequest>(request);
                var response = new Microsoft.Crm.Sdk.Messages.WhoAmIResponse();
                response.Results["OrganizationId"] = Organization;
                response.Results["UserId"] = Guid.NewGuid();
                response.Results["BusinessUnitId"] = Guid.NewGuid();
                return response;
            });
            service.Setup(item => item.Retrieve("account", It.IsAny<Guid>(), It.IsAny<ColumnSet>()))
                .Returns<string, Guid, ColumnSet>((_, id, columns) => Account(id, columns));
            service.Setup(item => item.RetrieveMultiple(It.IsAny<QueryBase>()))
                .Returns<QueryBase>(query => Nodes(Assert.IsType<QueryExpression>(query)));
            lease.SetupGet(item => item.Service).Returns(service.Object);
            lease.Setup(item => item.MarkFaulted()).Callback(() => Faulted++);
            lease.Setup(item => item.Dispose()).Callback(() => Released++);
            Manager.Setup(item => item.Acquire(It.IsAny<CancellationToken>())).Returns(() =>
            {
                Acquired++;
                return lease.Object;
            });
        }

        /// <summary>建立固定測試部署，連線管理器仍由此案例擁有。</summary>
        internal D365PastoralTreeReader CreateReader() => new(Manager.Object,
            new SchedulingOptions("GoodShepherd2", Organization, "Server=synthetic.invalid;Database=test"));

        private Entity Account(Guid id, ColumnSet columns)
        {
            Assert.Equal(ChurchId, id);
        Assert.Contains("statecode", columns.Columns);
        Assert.Contains("new_istenant", columns.Columns);
        Assert.Contains("new_istesttenant", columns.Columns);
        Assert.Contains("new_product", columns.Columns);
            int active = Scenario == "disabled" ? 1 : 0;
            int testTenant = Scenario == "not-test-tenant" ? 100000000 : 100000001;
            return new Entity("account", id)
            {
                ["statecode"] = new OptionSetValue(active),
                ["new_istenant"] = new OptionSetValue(100000001),
                ["new_istesttenant"] = new OptionSetValue(testTenant),
            ["new_product"] = Scenario == "wrong-product" ? "OtherProduct" : "GoodShepherd2"
            };
        }

        /// <summary>回覆本教會的世代讀回及節點查詢，並可在節點讀回後模擬其他寫入者完成交易。</summary>
        private EntityCollection Nodes(QueryExpression query)
        {
            if (query.EntityName == "new_tenantsetting")
            {
                Assert.Contains(query.Criteria.Conditions, condition => condition.AttributeName == "new_tenantid" &&
                    Equals(condition.Values.Single(), ChurchId));
                Assert.Contains(query.Criteria.Conditions, condition => condition.AttributeName == "new_settingkey" &&
                    Equals(condition.Values.Single(), "pastoral-structure"));
                if (Scenario != "changed-tree-version")
                    return new EntityCollection();
                var version = treeWasRead ? 2 : 1;
                return new EntityCollection([new Entity("new_tenantsetting", revisionId)
                {
                    RowVersion = treeWasRead ? "42" : "41",
                    ["new_tenantid"] = new EntityReference("account", ChurchId),
                    ["new_settingkey"] = "pastoral-structure",
                    ["new_settingversion"] = version,
                    ["new_value"] = "{}"
                }]);
            }
            treeWasRead = true;
            Assert.Equal("new_pastoralnode", query.EntityName);
            Assert.Contains(query.Criteria.Conditions, condition => condition.AttributeName == "new_tenantid" &&
                condition.Operator == ConditionOperator.Equal && Equals(condition.Values.Single(), ChurchId));
            Assert.Equal(5000, query.PageInfo.Count);
            var rows = Scenario == "duplicate-id"
                ? new EntityCollection([Node(FirstNodeId), Node(FirstNodeId)])
                : new EntityCollection([Node(FirstNodeId), Node(SecondNodeId)]);
            rows.MoreRecords = Scenario == "partial";
            return rows;
        }

        private Entity Node(Guid id) => new("new_pastoralnode", id)
        {
            ["new_name"] = "同名職分",
            ["new_tenantid"] = new EntityReference("account",
                Scenario == "wrong-node-church" ? Guid.NewGuid() : ChurchId)
        };

        /// <summary>案例結束只核對獨立租約一次性歸還；mock 不擁有連線池或背景工作。</summary>
        public void Dispose()
        {
            Assert.InRange(Released, 0, 1);
            Assert.Equal(Acquired, Released);
        }
    }
}
