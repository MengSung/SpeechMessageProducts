/*
 * 檔案整體說明
 * 目的與定位：本檔是 GoodShepherd2.Web.Tests 的 G2-5 課程目錄 adapter 單元測試，對應 Web/Courses/D365CourseCatalogReader 的 Dataverse 欄位映射。
 * 主要功能與流程：以嚴格 IOrganizationService、IDataverseConnectionManager 及 IClientLease 替身驅動真實 adapter，依序觀察固定組織 WhoAmI、課程權威查詢及正式課程主鍵讀取，驗證離線 SDK 契約。
 * 輸入與流程：每案建立固定教會、Contact、Channel、課程及 authority 樣本，呼叫 ReadAsync，檢查發布集合或預期拒絕；測試不連線 Dataverse，也不讀 User Secrets 或機器環境變數。
 * 適用範圍與不變條件：保護教會與課程種類查詢條件、正式課程 ID、主聯絡人教會歸屬、公開顯示旗標、已發布三態、名額與費用、UserLocal UTC 轉換、禁止 Local DateTime，以及整份集合驗證後才發布。authority 欄位依 CR-A-013 暫定候選，不代表已發布 metadata 讀回。
 * 故障與驗證方式：透過跨教會課程主聯絡人及 Local DateTime 注入驗證 fail closed，並驗證非公開課程排除；斷言正常路徑只讀指定課程，異常路徑標記故障租約。
 * 使用邊界與維護：每個案例擁有獨立 Mock 與唯一 lease；同步 SDK 操作結束後必須恰好 Dispose 一次，失敗時先 MarkFaulted。沒有網路、Host、計時器、快取或背景工作。
 * 決定性斷言：讀回主鍵、欄位條件、UTC 時間、CourseStatus、錯誤類型及 lease 呼叫次數，任何不一致都令測試失敗。離線合成結果不代表 goodshepherd20 實機驗收。
 */
using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessageProducts.GoodShepherd.Core.Enrollment;
using SpeechMessageProducts.GoodShepherd2.Web.Courses;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Courses;

/// <summary>驗證讀取 adapter 只能依 CR-A-013 authority Lookup 讀正式課程並在所有路徑歸還 lease。</summary>
public sealed class D365CourseCatalogReaderTests
{
    private static readonly Guid ChurchId = Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa");
    private static readonly Guid ContactId = Guid.Parse("bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb");
    private static readonly Guid ChannelId = Guid.Parse("cccccccc-cccc-4ccc-8ccc-cccccccccccc");
    private static readonly Guid CourseId = Guid.Parse("dddddddd-dddd-4ddd-8ddd-dddddddddddd");
    private static readonly Guid AuthorityId = Guid.Parse("eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee");

    /// <summary>有效 authority 只透過已核對 Account Lookup 取得原課程，並將 UserLocal wall time 依 Dataverse 契約正規化成 UTC。</summary>
    [Fact]
    public async Task ReadAsync_ProjectsOnlyPublishedCourseWithinVerifiedChurch_AndReleasesLease()
    {
        var sdk = CreateSdk(Authority(ChurchId), Course(CourseId));
        var (manager, lease) = CreateManager(sdk.Object);
        var reader = new D365CourseCatalogReader(manager.Object);

        var rows = await reader.ReadAsync(new CourseMemberScope(ChurchId, ChannelId, ContactId), 101,
            CancellationToken.None);

        var course = Assert.Single(rows);
        Assert.Equal(CourseId, course.Id);
        Assert.Equal(ChurchId, course.ChurchId);
        Assert.Equal("受控課程", course.Name);
        Assert.Equal(8, course.Capacity);
        Assert.Equal(350, course.FeeTwd);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 1, 30, 0, TimeSpan.Zero), course.EnrollFromUtc);
        Assert.Equal(new DateTimeOffset(2027, 1, 1, 4, 0, 0, TimeSpan.Zero), course.EnrollUntilUtc);
        Assert.Equal(CourseStatus.Published, course.Status);
        Assert.True(course.RequiresApproval);
        manager.Verify(value => value.Acquire(It.IsAny<CancellationToken>()), Times.Once);
        lease.Verify(value => value.Dispose(), Times.Once);
        lease.Verify(value => value.MarkFaulted(), Times.Never);
        sdk.Verify(service => service.Retrieve("new_disciple_lessons", CourseId, It.IsAny<ColumnSet>()), Times.Once);
    }

    /// <summary>錯教會／錯課程種類的 authority 列在資料端收到空結果，adapter 不以課程教師或名稱猜租戶。</summary>
    [Fact]
    public async Task ReadAsync_AuthorityQueryIsBoundToVerifiedChurchAndKnownCourseType()
    {
        QueryExpression? observed = null;
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>())).Returns((OrganizationRequest request) =>
        {
            Assert.IsType<WhoAmIRequest>(request);
            return Identity();
        });
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>())).Returns((QueryBase request) =>
        {
            observed = Assert.IsType<QueryExpression>(request);
            return new EntityCollection();
        });
        var (manager, lease) = CreateManager(sdk.Object);
        var reader = new D365CourseCatalogReader(manager.Object);

        var rows = await reader.ReadAsync(new CourseMemberScope(ChurchId, ChannelId, ContactId), 51,
            CancellationToken.None);

        Assert.Empty(rows);
        Assert.Equal("new_gs2courseauthority", observed!.EntityName);
        Assert.Equal(51, observed.TopCount);
        Assert.Contains(observed.Criteria.Conditions, condition => condition.AttributeName == "new_tenantid" &&
            condition.Operator == ConditionOperator.Equal && Assert.Single(condition.Values).Equals(ChurchId));
        Assert.Contains(observed.Criteria.Conditions, condition => condition.AttributeName == "new_coursetype" &&
            condition.Operator == ConditionOperator.Equal && Assert.Single(condition.Values).Equals(100000000));
        Assert.Contains(observed.LinkEntities[0].LinkCriteria.Conditions, condition => condition.AttributeName == "new_product" &&
            condition.Operator == ConditionOperator.Equal && Assert.Single(condition.Values).Equals("GoodShepherd2"));
        sdk.Verify(service => service.Retrieve(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<ColumnSet>()), Times.Never);
        lease.Verify(value => value.Dispose(), Times.Once);
    }

    /// <summary>本機 Local DateTime 不得被偽裝成 Dataverse UTC，且異常路徑亦歸還唯一 SDK lease。</summary>
    [Fact]
    public async Task ReadAsync_LocalDateTimeShapeFailsClosed_AndReleasesLease()
    {
        var course = Course(CourseId);
        course["new_enrollstart"] = new DateTime(2026, 12, 1, 1, 30, 0, DateTimeKind.Local);
        var sdk = CreateSdk(Authority(ChurchId), course);
        var (manager, lease) = CreateManager(sdk.Object);
        var reader = new D365CourseCatalogReader(manager.Object);

        await Assert.ThrowsAsync<InvalidOperationException>(() => reader.ReadAsync(
            new CourseMemberScope(ChurchId, ChannelId, ContactId), 10, CancellationToken.None));

        manager.Verify(value => value.Acquire(It.IsAny<CancellationToken>()), Times.Once);
        lease.Verify(value => value.MarkFaulted(), Times.Once);
        lease.Verify(value => value.Dispose(), Times.Once);
    }

    /// <summary>課程權威列不能覆蓋主課程主聯絡人的實際教會歸屬。</summary>
    [Fact]
    public async Task ReadAsync_CourseOwnerFromDifferentChurch_FailsClosedAndReleasesFaultedLease()
    {
        var sdk = CreateSdk(Authority(ChurchId), Course(CourseId), Guid.NewGuid());
        var (manager, lease) = CreateManager(sdk.Object);
        var reader = new D365CourseCatalogReader(manager.Object);

        await Assert.ThrowsAsync<InvalidOperationException>(() => reader.ReadAsync(
            new CourseMemberScope(ChurchId, ChannelId, ContactId), 10, CancellationToken.None));

        lease.Verify(value => value.MarkFaulted(), Times.Once);
        lease.Verify(value => value.Dispose(), Times.Once);
    }

    /// <summary>new_display_list_or_not 明確為否的課程不進入會友課程目錄。</summary>
    [Fact]
    public async Task ReadAsync_HiddenCourse_IsExcludedFromPublishedCatalog()
    {
        var sdk = CreateSdk(Authority(ChurchId), Course(CourseId, display: false));
        var (manager, lease) = CreateManager(sdk.Object);
        var reader = new D365CourseCatalogReader(manager.Object);

        var rows = await reader.ReadAsync(new CourseMemberScope(ChurchId, ChannelId, ContactId), 10,
            CancellationToken.None);

        Assert.Empty(rows);
        lease.Verify(value => value.Dispose(), Times.Once);
        lease.Verify(value => value.MarkFaulted(), Times.Never);
    }

    /// <summary>已發布 SDK 範例列的正式課程欄位形狀。</summary>
    private static Entity Course(Guid id, bool display = true) => new("new_disciple_lessons", id)
    {
        ["new_name"] = "受控課程",
        ["new_capacity"] = 8,
        ["new_feeamount"] = 350,
        ["new_enrollstart"] = new DateTime(2026, 12, 1, 1, 30, 0, DateTimeKind.Unspecified),
        ["new_enrollend"] = new DateTime(2027, 1, 1, 4, 0, 0, DateTimeKind.Unspecified),
        ["new_coursestatus"] = new OptionSetValue(100000001),
        ["new_require_sign_or_not"] = true,
        ["new_display_list_or_not"] = display,
        ["new_contact_new_disciple_lessons"] = new EntityReference("contact", ContactId)
    };

    /// <summary>CR-A-013 UserOwned authority 列只映射已核對教會、課程種類及既有主鍵。</summary>
    private static Entity Authority(Guid church) => new("new_gs2courseauthority", AuthorityId)
    {
        ["new_tenantid"] = new EntityReference("account", church),
        ["new_coursetype"] = new OptionSetValue(100000000),
        ["new_courseid"] = CourseId.ToString("D"),
        ["new_capacity"] = 8,
        ["new_reservedcount"] = 2,
        ["new_scopekey"] = $"{church:N}:{CourseId:N}"
    };

    /// <summary>嚴格 SDK 替身要求固定 WhoAmI、authority query 與原課程正式主鍵讀取順序。</summary>
    private static Mock<IOrganizationService> CreateSdk(Entity authority, Entity course, Guid? ownerChurch = null)
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>())).Returns((OrganizationRequest request) =>
        {
            Assert.IsType<WhoAmIRequest>(request);
            return Identity();
        });
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>())).Returns((QueryBase request) =>
        {
            var query = Assert.IsType<QueryExpression>(request);
            Assert.Equal("new_gs2courseauthority", query.EntityName);
            Assert.Equal(2, query.Criteria.Conditions.Count);
            Assert.Single(query.LinkEntities);
            return new EntityCollection([authority]);
        });
        sdk.Setup(service => service.Retrieve("new_disciple_lessons", CourseId, It.IsAny<ColumnSet>()))
            .Returns(course);
        sdk.Setup(service => service.Retrieve("contact", ContactId, It.IsAny<ColumnSet>()))
            .Returns(new Entity("contact", ContactId)
            {
                ["parentcustomerid"] = new EntityReference("account", ownerChurch ?? ChurchId)
            });
        return sdk;
    }

    /// <summary>只回本 Host 固定組織、使用者與 business unit，所有身分欄位均非空。</summary>
    private static WhoAmIResponse Identity() => new()
    {
        Results =
        {
            ["OrganizationId"] = D365TenantApplicationAccountLookup.TestOrganizationId,
            ["UserId"] = Guid.Parse("11111111-1111-4111-8111-111111111111"),
            ["BusinessUnitId"] = Guid.Parse("22222222-2222-4222-8222-222222222222")
        }
    };

    /// <summary>Mock manager／lease 計數可斷言每次呼叫只有一個 owner 並成功歸還。</summary>
    private static (Mock<IDataverseConnectionManager> Manager, Mock<IClientLease> Lease) CreateManager(IOrganizationService sdk)
    {
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(value => value.Service).Returns(sdk);
        lease.Setup(value => value.MarkFaulted());
        lease.Setup(value => value.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);
        return (manager, lease);
    }
}
