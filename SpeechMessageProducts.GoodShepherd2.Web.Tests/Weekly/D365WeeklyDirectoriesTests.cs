/*
檔案整體說明
目的與定位：驗證 G2-2 D365 週報名冊與 List 對照來源的固定組織及完整發布契約。
主要功能與流程：以合成 Dataverse SDK 回覆 WhoAmI、測試教會、List 及牧養節點 Lookup，
呼叫正式 D365WeeklyDirectories，並檢查所發查詢與回傳的 Core 純值。
使用邊界與維護：所有 Entity、租約、SDK 與測試 GUID 都由單一案例 fixture 擁有，
不連線 D365、不持有真實使用者或租戶資料，也不將 Entity 傳出測試範圍。
失敗注入與決定性斷言：涵蓋可核對的唯一 List、跨教會節點別名、週期後修改的 List 及錯誤固定組織；
逐案斷言 SDK lease 恰釋放一次，失敗時標示 fault，並確認錯誤來源沒有部分發布結果。
這些離線測試不代表 Published metadata 或 goodshepherd20 LiveGS2 回執。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Microsoft.Crm.Sdk.Messages;
using Moq;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.WeeklyRollup;
using SpeechMessageProducts.GoodShepherd2.Web.Daily.Seed;
using SpeechMessageProducts.GoodShepherd2.Web.Weekly;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Weekly;

/// <summary>以合成 SDK 驗證固定租戶名冊與教會範圍 List 對照。</summary>
public sealed class D365WeeklyDirectoriesTests
{
    /// <summary>正確教會及牧養節點對照只回正式 List 與節點 ID，不洩漏 SDK Entity。</summary>
    [Fact]
    public async Task ReadMappings_ReturnsOnlyVerifiedTenantList()
    {
        using var fixture = new Fixture();

        var result = await fixture.Directories.ReadAsync(fixture.Period, fixture.NodeId, default);

        var mapping = Assert.Single(result.Rows);
        Assert.Equal(fixture.Period, result.Period);
        Assert.Equal(fixture.NodeId, result.SelectedNodeId);
        Assert.Equal(fixture.ListId, mapping.ListId);
        Assert.Equal(fixture.NodeId, mapping.NodeId);
        Assert.Equal(fixture.Period, mapping.Period);
        Assert.Equal(1, fixture.Acquired);
        Assert.Equal(1, fixture.Released);
        Assert.Equal(0, fixture.Faulted);
        Assert.Contains(fixture.MappingQuery!.Criteria.Conditions,
            condition => condition.AttributeName == "new_pastoralnodeid" && condition.Values.Contains(fixture.NodeId));
        fixture.VerifyNoPendingCalls();
    }

    /// <summary>合成節點別名若跨教會，整個映射失敗並在歸還時標記 SDK lease faulted。</summary>
    [Fact]
    public async Task ReadMappings_RejectsCrossTenantNodeAndReleasesFaultedLease()
    {
        using var fixture = new Fixture { NodeTenantId = Guid.NewGuid() };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Directories.ReadAsync(fixture.Period, fixture.NodeId, default));

        Assert.Equal(1, fixture.Acquired);
        Assert.Equal(1, fixture.Released);
        Assert.Equal(1, fixture.Faulted);
        fixture.VerifyNoPendingCalls();
    }

    /// <summary>若 List 在週期開始後有修改，不能將目前 Lookup 冒充為當週歷史映射。</summary>
    [Fact]
    public async Task ReadMappings_RejectsListModifiedAfterWeekStarted()
    {
        using var fixture = new Fixture
        {
            ListModifiedOn = new DateTime(2026, 12, 7, 0, 0, 0, DateTimeKind.Unspecified)
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Directories.ReadAsync(fixture.Period, fixture.NodeId, default));

        Assert.Equal(1, fixture.Released);
        Assert.Equal(1, fixture.Faulted);
        fixture.VerifyNoPendingCalls();
    }

    /// <summary>排程名冊只含單一產品內啟用中的正式測試教會，並按穩定 Account ID 保持唯一。</summary>
    [Fact]
    public async Task ReadTenants_ReturnsVerifiedTestChurches()
    {
        using var fixture = new Fixture();
        fixture.Tenants = new EntityCollection();
        fixture.Tenants.Entities.Add(Fixture.Account(fixture.Period.Scope.ChurchId));

        var result = await fixture.Directories.ReadAsync(fixture.Period.Scope.OrganizationId, default);

        var tenant = Assert.Single(result);
        Assert.Equal(fixture.Period.Scope.OrganizationId, tenant.OrganizationId);
        Assert.Equal(fixture.Period.Scope.ChurchId, tenant.ChurchId);
        Assert.Equal(1, fixture.Acquired);
        Assert.Equal(1, fixture.Released);
        Assert.Equal(0, fixture.Faulted);
        fixture.VerifyNoPendingCalls();
    }

    /// <summary>構造時拒絕其他組織，避免以呼叫參數切換到非核定 D365 環境。</summary>
    [Fact]
    public void Constructor_RejectsNonGoodshepherd20Organization()
    {
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        var deployment = new SchedulingOptions("GoodShepherd2", Guid.NewGuid(), "Server=synthetic.invalid;Database=Test");

        Assert.Throws<InvalidOperationException>(() => new D365WeeklyDirectories(manager.Object, deployment, new ChurchClock()));

        manager.VerifyNoOtherCalls();
    }

    /// <summary>測試專屬合成 SDK，明確計數 lease 所有權並隔離每案資料。</summary>
    private sealed class Fixture : IDisposable
    {
        private readonly Mock<IOrganizationService> sdk = new(MockBehavior.Strict);
        private readonly Mock<IClientLease> lease = new(MockBehavior.Strict);
        private readonly Mock<IDataverseConnectionManager> manager = new(MockBehavior.Strict);

        internal WeeklyPeriod Period { get; } = new(
            new WeeklyScope(VerseSeedImporter.TestOrganizationId, Guid.NewGuid()), new DateTime(2026, 12, 6));
        internal Guid ListId { get; } = Guid.NewGuid();
        internal Guid NodeId { get; } = Guid.NewGuid();
        internal Guid NodeTenantId { get; set; }
        internal DateTime ListModifiedOn { get; init; } = new(2026, 11, 30, 0, 0, 0, DateTimeKind.Unspecified);
        internal EntityCollection Tenants { get; set; } = new();
        internal QueryExpression? MappingQuery { get; private set; }
        internal D365WeeklyDirectories Directories { get; }
        internal int Acquired { get; private set; }
        internal int Released { get; private set; }
        internal int Faulted { get; private set; }
        internal int AccountReads { get; private set; }

        internal Fixture()
        {
            NodeTenantId = Period.Scope.ChurchId;
            var identity = new WhoAmIResponse
            {
                Results = new ParameterCollection
                {
                    ["OrganizationId"] = Period.Scope.OrganizationId,
                    ["UserId"] = Guid.NewGuid(),
                    ["BusinessUnitId"] = Guid.NewGuid()
                }
            };
            sdk.Setup(service => service.Execute(It.IsAny<WhoAmIRequest>())).Returns(identity);
            sdk.Setup(service => service.Retrieve("account", Period.Scope.ChurchId, It.IsAny<ColumnSet>()))
                .Callback(() => AccountReads++).Returns(Account(Period.Scope.ChurchId));
            sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(query =>
            {
                var expression = Assert.IsType<QueryExpression>(query);
                if (expression.EntityName == "list")
                {
                    MappingQuery = expression;
                    var mappings = new EntityCollection();
                    mappings.Entities.Add(ListRow());
                    return mappings;
                }
                Assert.Equal("account", expression.EntityName);
                return Tenants;
            });
            lease.SetupGet(item => item.Service).Returns(sdk.Object);
            lease.Setup(item => item.MarkFaulted()).Callback(() => Faulted++);
            lease.Setup(item => item.Dispose()).Callback(() => Released++);
            manager.Setup(item => item.Acquire(It.IsAny<CancellationToken>())).Returns(() =>
            {
                Acquired++;
                return lease.Object;
            });
            Directories = new D365WeeklyDirectories(manager.Object, new SchedulingOptions(
                "GoodShepherd2", Period.Scope.OrganizationId, "Server=synthetic.invalid;Database=Test"), new ChurchClock());
        }

        /// <summary>建立具有明確 Account 產品、租戶與測試標記的合成資料列。</summary>
        internal static Entity Account(Guid id) => new("account", id)
        {
            ["new_product"] = "GoodShepherd2",
            ["new_istenant"] = new OptionSetValue(100000001),
            ["new_istesttenant"] = new OptionSetValue(100000001),
            ["statecode"] = new OptionSetValue(0)
        };

        /// <summary>建立 List Lookup 與逐欄核對的同教會牧養節點別名。</summary>
        private Entity ListRow() => new("list", ListId)
        {
            ["new_pastoralnodeid"] = new EntityReference("new_pastoralnode", NodeId),
            ["statecode"] = new OptionSetValue(0),
            ["createdon"] = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Unspecified),
            ["modifiedon"] = ListModifiedOn,
            ["weeklyNode.new_tenantid"] = new AliasedValue("new_pastoralnode", "new_tenantid",
                new EntityReference("account", NodeTenantId)),
            ["weeklyNode.new_isactive"] = new AliasedValue("new_pastoralnode", "new_isactive", new OptionSetValue(100000001)),
            ["weeklyNode.statecode"] = new AliasedValue("new_pastoralnode", "statecode", new OptionSetValue(0))
        };

        /// <summary>斷言同步呼叫已歸還 SDK 並無任何未預期的額外存取。</summary>
        internal void VerifyNoPendingCalls()
        {
            sdk.Verify(service => service.Execute(It.IsAny<WhoAmIRequest>()), Times.Once);
            sdk.Verify(service => service.Retrieve("account", Period.Scope.ChurchId, It.IsAny<ColumnSet>()),
                Times.Exactly(AccountReads));
            sdk.Verify(service => service.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Once);
            manager.Verify(item => item.Acquire(It.IsAny<CancellationToken>()), Times.Once);
            lease.Verify(item => item.Dispose(), Times.Once);
            lease.Verify(item => item.MarkFaulted(), Faulted == 0 ? Times.Never() : Times.Once());
            sdk.VerifyNoOtherCalls();
            manager.VerifyNoOtherCalls();
            lease.VerifyNoOtherCalls();
        }

        /// <summary>清理只由本案例建立的合成 SDK 與 mock，不保留共用狀態。</summary>
        public void Dispose() { }
    }
}
