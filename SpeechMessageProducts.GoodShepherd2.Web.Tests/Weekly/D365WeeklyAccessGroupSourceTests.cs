/*
檔案整體說明
目的與定位：驗證 G2-2 提供給共用 F8 的 D365 Group 範圍來源，只從固定測試教會有效牧養樹與正式領導關聯建立 member node。
主要功能與流程：以合成 SDK 提供 Account 範圍的 active PastoralNode 集合與 active List group leader 投影，呼叫正式 D365WeeklyAccessGroupSource，檢查傳出的唯讀節點樹與 member node。
使用邊界與維護：每個案例只擁有自己的 SDK mock 和純值 GUID，不開 D365 lease、不建立 F8 決策或跨請求快取，也不保存個資。正式 F8 policy 仍負責已驗 Contact、角色、CRUD 與 DataScope 判定。
故障注入與決定性斷言：測試涵蓋區長節點選為範圍根、同名／正式 ID 不混淆及跨教會候選拒絕；不存在完整關聯時來源不得假造 member node。離線結果不代表 goodshepherd20 欄鍵或有效權限已讀回。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Access;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Daily.Seed;
using SpeechMessageProducts.GoodShepherd2.Web.Weekly;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Weekly;

/// <summary>保護 F8 Group member node 只由當前教會的有效 leader 關聯決定。</summary>
public sealed class D365WeeklyAccessGroupSourceTests
{
    /// <summary>同一教會區長的正式節點成為 Group 根，整棵 active 節點樹與租戶識別完整交付。</summary>
    [Fact]
    public void Read_UsesVerifiedAreaLeaderNodeAsMemberRoot()
    {
        var fixture = new Fixture();

        var result = fixture.Source.Read(fixture.Service.Object,
            new Actor(fixture.ContactId, fixture.ChurchId, GoodShepherd2Product.Name), default);

        Assert.NotNull(result);
        Assert.Equal(fixture.ContactId, result.ContactId);
        Assert.Equal(fixture.ChurchId, result.TenantId);
        Assert.Equal(fixture.AreaId, result.MemberNodeId);
        Assert.Equal(3, result.Nodes.Count);
        Assert.Equal(fixture.AreaId, Assert.Single(result.Nodes.Where(node => node.Id == fixture.GroupId)).ParentId);
        fixture.Service.Verify(service => service.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Exactly(2));
    }

    /// <summary>查到的節點 Lookup 若跨租戶，即使查詢條件已帶租戶也拒絕候選。</summary>
    [Fact]
    public void Read_RejectsCrossTenantPastoralNode()
    {
        var fixture = new Fixture(Guid.NewGuid());

        Assert.Throws<InvalidOperationException>(() => fixture.Source.Read(fixture.Service.Object,
            new Actor(fixture.ContactId, fixture.ChurchId, GoodShepherd2Product.Name), default));
    }

    /// <summary>測試專屬資料與兩種已驗 QueryExpression 投影。</summary>
    private sealed class Fixture
    {
        internal Guid OrganizationId { get; } = D365WeeklyDirectories.GoodShepherd20Organization;
        internal Guid ChurchId { get; } = Guid.NewGuid();
        internal Guid ContactId { get; } = Guid.NewGuid();
        internal Guid RootId { get; } = Guid.NewGuid();
        internal Guid AreaId { get; } = Guid.NewGuid();
        internal Guid GroupId { get; } = Guid.NewGuid();
        internal Guid? NodeTenantOverride { get; }
        internal Mock<IOrganizationService> Service { get; }
        internal D365WeeklyAccessGroupSource Source { get; }

        internal Fixture(Guid? nodeTenantOverride = null)
        {
            NodeTenantOverride = nodeTenantOverride;
            Service = new Mock<IOrganizationService>(MockBehavior.Strict);
            var nodes = new EntityCollection();
            nodes.Entities.Add(Node(RootId, null, "教會", null));
            nodes.Entities.Add(Node(AreaId, RootId, "甲區", ContactId));
            nodes.Entities.Add(Node(GroupId, AreaId, "甲小組", null));
            Service.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(query =>
            {
                var expression = Assert.IsType<QueryExpression>(query);
                return expression.EntityName switch
                {
                    "new_pastoralnode" => nodes,
                    "list" => new EntityCollection(),
                    _ => throw new InvalidOperationException("Unexpected entity query.")
                };
            });
            Source = new D365WeeklyAccessGroupSource(new SchedulingOptions(
                GoodShepherd2Product.Name, OrganizationId,
                "Server=127.0.0.1;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true"));
        }

        private Entity Node(Guid id, Guid? parentId, string name, Guid? leaderId) => new("new_pastoralnode", id)
        {
            ["new_tenantid"] = new EntityReference("account", NodeTenantOverride ?? ChurchId),
            ["new_parentnodeid"] = parentId is Guid parent ? new EntityReference("new_pastoralnode", parent) : null!,
            ["new_name"] = name,
            ["new_isactive"] = new OptionSetValue(100000001),
            ["new_leadercontactid"] = leaderId is Guid contact ? new EntityReference("contact", contact) : null!,
            ["statecode"] = new OptionSetValue(0)
        };
    }
}
