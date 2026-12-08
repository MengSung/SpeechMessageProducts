/*
 * 檔案整體說明
 *
 * 目的與定位：驗證 G2-6 `D365OfferingCategories` 對奉獻類別的唯讀 Dataverse 投影。
 * 主要流程：以嚴格 SDK／manager 替身回應 WhoAmI、Contact、測試教會及類別 QueryExpression，執行正式 adapter，
 * 並檢查教會條件、有效狀態、正式列 ID、同名不同 ID 保留與完整頁驗證。
 * 使用邊界與不變條件：所有 GUID 與列均為案例內合成資料，不讀 User Secrets／機器環境，不連 D365、LINE 或付款服務。
 * 測試不以顯示名稱去重，同一消費集合重複正式 ID 必須拒絕整頁；聯絡人或教會歸屬錯誤時不得查類別。
 * 故障與資源生命週期：注入錯教會及重複 ID；`GoodShepherd2SchedulingCrmLease` 的 lease 在成功時恰釋放一次，
 * SDK 故障時先標記 Faulted 再釋放。測試等待所有同步呼叫返回，沒有 timer、連線、背景工作或共享集合。
 * 決定性斷言：QueryExpression 固定至 `new_offeringcategory`、教會 Lookup、statecode 及 201 筆上限；
 * 只有所有回傳列通過正式 ID、教會及名稱驗證後才有快照。離線結果不代表 goodshepherd20 實機讀回。
 */
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using SpeechMessageProducts.GoodShepherd.Core.OfferingPayments;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using SpeechMessageProducts.GoodShepherd2.Web.Offering;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Offering;

/// <summary>保護 G2-6 唯讀類別查詢的租戶隔離、穩定列身分與 Dataverse lease 生命週期。</summary>
public sealed class D365OfferingCategoriesTests
{
    private static readonly Guid Church = Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa");
    private static readonly Guid OtherChurch = Guid.Parse("bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb");
    private static readonly Guid Contact = Guid.Parse("cccccccc-cccc-4ccc-8ccc-cccccccccccc");

    /// <summary>同名類別依不同資料庫 ID 完整保留，且查詢固定限制在已驗證的教會與啟用列。</summary>
    [Fact]
    public async Task ReadAsync_PreservesSameNameRowsAndUsesTenantBoundQuery()
    {
        QueryExpression? observed = null;
        var first = Category(Guid.Parse("11111111-1111-4111-8111-111111111111"), Church, "奉獻");
        var second = Category(Guid.Parse("22222222-2222-4222-8222-222222222222"), Church, "奉獻");
        var sdk = CreateSdk(new EntityCollection([first, second]), query => observed = query);
        var (manager, lease) = CreateManager(sdk.Object);
        var reader = new D365OfferingCategories(manager.Object);

        var rows = await reader.ReadAsync(new OfferingActor(Church, Contact), CancellationToken.None);

        Assert.Collection(rows,
            row => Assert.Equal(first.Id, row.Id),
            row => Assert.Equal(second.Id, row.Id));
        Assert.All(rows, row => Assert.Equal(Church, row.ChurchId));
        Assert.Equal("new_offeringcategory", observed!.EntityName);
        Assert.Equal(201, observed.TopCount);
        Assert.Contains(observed.Criteria.Conditions, condition => condition.AttributeName == "new_accountid" &&
            condition.Operator == ConditionOperator.Equal && Assert.Single(condition.Values).Equals(Church));
        Assert.Contains(observed.Criteria.Conditions, condition => condition.AttributeName == "statecode" &&
            condition.Operator == ConditionOperator.Equal && Assert.Single(condition.Values).Equals(0));
        lease.Verify(item => item.Dispose(), Times.Once);
        lease.Verify(item => item.MarkFaulted(), Times.Never);
    }

    /// <summary>Contact 跨教會時在類別查詢前拒絕，並由 lease helper 標記故障且確定釋放。</summary>
    [Fact]
    public async Task ReadAsync_ContactOutsideChurchFailsBeforeCategoryQuery()
    {
        var sdk = CreateSdk(new EntityCollection(), _ => { }, contactChurch: OtherChurch);
        var (manager, lease) = CreateManager(sdk.Object);
        var reader = new D365OfferingCategories(manager.Object);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            reader.ReadAsync(new OfferingActor(Church, Contact), CancellationToken.None));

        sdk.Verify(item => item.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Never);
        lease.Verify(item => item.MarkFaulted(), Times.Once);
        lease.Verify(item => item.Dispose(), Times.Once);
    }

    /// <summary>重複正式類別 ID 令整頁拒絕，不按名稱或字典覆寫任一合法資料列。</summary>
    [Fact]
    public async Task ReadAsync_DuplicateStableIdRejectsWholePage()
    {
        var duplicate = Guid.Parse("33333333-3333-4333-8333-333333333333");
        var sdk = CreateSdk(new EntityCollection([
            Category(duplicate, Church, "奉獻甲"),
            Category(duplicate, Church, "奉獻乙")
        ]), _ => { });
        var (manager, lease) = CreateManager(sdk.Object);
        var reader = new D365OfferingCategories(manager.Object);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            reader.ReadAsync(new OfferingActor(Church, Contact), CancellationToken.None));

        lease.Verify(item => item.MarkFaulted(), Times.Once);
        lease.Verify(item => item.Dispose(), Times.Once);
    }

    /// <summary>建立只回覆本案精確順序的 SDK 替身，不允許 adapter 執行未預期的讀取或寫入。</summary>
    private static Mock<IOrganizationService> CreateSdk(EntityCollection categories, Action<QueryExpression> observe,
        Guid? contactChurch = null)
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(item => item.Execute(It.IsAny<OrganizationRequest>())).Returns((OrganizationRequest request) =>
        {
            Assert.IsType<WhoAmIRequest>(request);
            return new WhoAmIResponse
            {
                Results =
                {
                    ["OrganizationId"] = D365TenantApplicationAccountLookup.TestOrganizationId,
                    ["UserId"] = Guid.Parse("44444444-4444-4444-8444-444444444444"),
                    ["BusinessUnitId"] = Guid.Parse("55555555-5555-4555-8555-555555555555")
                }
            };
        });
        sdk.Setup(item => item.Retrieve("contact", Contact, It.IsAny<ColumnSet>()))
            .Returns(new Entity("contact", Contact)
            {
                ["parentcustomerid"] = new EntityReference("account", contactChurch ?? Church),
                ["statecode"] = new OptionSetValue(0)
            });
        sdk.Setup(item => item.Retrieve("account", Church, It.IsAny<ColumnSet>()))
            .Returns(new Entity("account", Church)
            {
                ["new_product"] = GoodShepherd2Product.Name,
                ["new_istenant"] = new OptionSetValue(100000001),
                ["new_istesttenant"] = new OptionSetValue(100000001),
                ["statecode"] = new OptionSetValue(0)
            });
        sdk.Setup(item => item.RetrieveMultiple(It.IsAny<QueryBase>())).Returns((QueryBase query) =>
        {
            observe(Assert.IsType<QueryExpression>(query));
            return categories;
        });
        return sdk;
    }

    /// <summary>將正式 logical name、教會 Lookup、顯示名稱與啟用狀態放入合成 row。</summary>
    private static Entity Category(Guid id, Guid church, string name) => new("new_offeringcategory", id)
    {
        ["new_accountid"] = new EntityReference("account", church),
        ["new_name"] = name,
        ["statecode"] = new OptionSetValue(0)
    };

    /// <summary>每個案例持有一個合成短期 lease，斷言成功和失敗路徑都不洩漏資源。</summary>
    private static (Mock<IDataverseConnectionManager> Manager, Mock<IClientLease> Lease) CreateManager(IOrganizationService service)
    {
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(item => item.Service).Returns(service);
        lease.Setup(item => item.MarkFaulted());
        lease.Setup(item => item.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(item => item.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);
        return (manager, lease);
    }
}
