/*
 * 檔案整體說明
 * 目的與定位：GoodShepherd2.Web.Tests 的 G2-5 課程管理資料端單元測試，保護課程列與 authority 雙列交易。
 * 主要功能與流程：以 Strict IOrganizationService 依序合成 WhoAmI、Contact 教會核對、authority 及課程讀取，再觀察狀態 CAS 交易。
 * 適用範圍與不變條件：狀態變更必須在同一 ExecuteTransactionRequest 對課程與 authority 都使用原 RowVersion；Authority 候選欄位仍待 CR-A-013 發布讀回。
 * 故障與驗證方式：將第二筆交易請求注入明確 RowVersion 衝突，確認 adapter 回傳競爭結果 null，不讀作成功、不重試，也不執行後續讀回。
 * 使用邊界與維護：每案例擁有獨立 SDK、manager 與 lease，執行只在 Mock，沒有 D365、銀行、LINE、Host、cache 或背景工作。
 * 資源清理：短期同步 lease 正常路徑恰好 Dispose 一次；所有 Moq 都是測試方法區域資源。
 */
using System;
using System.ServiceModel;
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

/// <summary>證明 G2-5 管理轉態在明確競爭時不發布部分成功，並歸還唯一 Dataverse lease。</summary>
public sealed class D365CourseAdminStoreTests
{
    private static readonly Guid ChurchId = Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa");
    private static readonly Guid ContactId = Guid.Parse("bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb");
    private static readonly Guid ChannelId = Guid.Parse("cccccccc-cccc-4ccc-8ccc-cccccccccccc");
    private static readonly Guid CourseId = Guid.Parse("dddddddd-dddd-4ddd-8ddd-dddddddddddd");
    private static readonly Guid AuthorityId = Guid.Parse("eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee");

    /// <summary>任一列 CAS 衝突令整筆轉態回 null，且確認同一交易有兩個原版本更新。</summary>
    [Fact]
    public async Task TryTransitionAsync_AuthorityVersionConflict_RollsBackCourseAndReleasesLease()
    {
        var course = Course();
        var authority = Authority();
        ExecuteTransactionRequest? observed = null;
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(value => value.Execute(It.IsAny<OrganizationRequest>())).Returns((OrganizationRequest request) =>
        {
            if (request is WhoAmIRequest) return Identity();
            if (request is RetrieveRequest) return new RetrieveResponse { Results = { ["Entity"] = authority } };
            if (request is ExecuteTransactionRequest transaction)
            {
                observed = transaction;
                Assert.False(transaction.ReturnResponses);
                Assert.Equal(2, transaction.Requests.Count);
                var first = Assert.IsType<UpdateRequest>(transaction.Requests[0]);
                var second = Assert.IsType<UpdateRequest>(transaction.Requests[1]);
                Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, first.ConcurrencyBehavior);
                Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, second.ConcurrencyBehavior);
                Assert.Equal("101", first.Target.RowVersion);
                Assert.Equal("202", second.Target.RowVersion);
                throw new FaultException<OrganizationServiceFault>(new ExecuteTransactionFault
                {
                    FaultedRequestIndex = 1,
                    ErrorCode = unchecked((int)0x80060882)
                });
            }
            throw new InvalidOperationException("Unexpected SDK request.");
        });
        sdk.Setup(value => value.Retrieve("contact", ContactId, It.IsAny<ColumnSet>()))
            .Returns(new Entity("contact", ContactId) { ["parentcustomerid"] = new EntityReference("account", ChurchId) });
        sdk.Setup(value => value.Retrieve("new_disciple_lessons", CourseId, It.IsAny<ColumnSet>())).Returns(course);

        var (manager, lease) = CreateManager(sdk.Object);
        var store = new D365CourseAdminStore(manager.Object);
        var scope = new CourseMemberScope(ChurchId, ChannelId, ContactId);
        var original = new CourseAdminSnapshot(Definition(CourseStatus.Published), "101|202");
        var next = original.Course with { Status = CourseStatus.Ended };

        var result = await store.TryTransitionAsync(scope, original, next, CancellationToken.None);

        Assert.Null(result);
        Assert.NotNull(observed);
        sdk.Verify(value => value.Execute(It.IsAny<OrganizationRequest>()), Times.Exactly(3));
        lease.Verify(value => value.Dispose(), Times.Once);
        lease.Verify(value => value.MarkFaulted(), Times.Never);
    }

    /// <summary>相同教會與冪等鍵重送讀回原課程主鍵，且不再次提交 ExecuteTransactionRequest。</summary>
    [Fact]
    public async Task CreateAsync_ReplayedIdempotencyKey_ReadsOriginalCourseWithoutSecondTransaction()
    {
        const string idempotencyKey = "12345678-1234-4234-8234-123456789abc";
        var originalId = Guid.Parse("99999999-9999-4999-8999-999999999999");
        var authority = Authority();
        authority["new_createkey"] = idempotencyKey;
        authority["new_courseid"] = originalId.ToString("D");
        authority["new_scopekey"] = $"{ChurchId:N}:{originalId:N}";
        var originalCourse = Course(originalId, CourseStatus.Draft);
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(value => value.Execute(It.IsAny<OrganizationRequest>())).Returns((OrganizationRequest request) =>
        {
            if (request is WhoAmIRequest) return Identity();
            if (request is RetrieveRequest) return new RetrieveResponse { Results = { ["Entity"] = authority } };
            throw new InvalidOperationException("An idempotent replay must not submit a write transaction.");
        });
        sdk.Setup(value => value.Retrieve("contact", ContactId, It.IsAny<ColumnSet>()))
            .Returns(new Entity("contact", ContactId) { ["parentcustomerid"] = new EntityReference("account", ChurchId) });
        sdk.Setup(value => value.Retrieve("new_disciple_lessons", originalId, It.IsAny<ColumnSet>())).Returns(originalCourse);

        var (manager, lease) = CreateManager(sdk.Object);
        var store = new D365CourseAdminStore(manager.Object);
        var retry = Definition(CourseStatus.Draft) with { Id = Guid.NewGuid() };

        var result = await store.CreateAsync(new CourseMemberScope(ChurchId, ChannelId, ContactId), retry,
            idempotencyKey, CancellationToken.None);

        Assert.Equal(originalId, result.Id);
        Assert.Equal(retry with { Id = originalId }, result);
        sdk.Verify(value => value.Execute(It.IsAny<OrganizationRequest>()), Times.Exactly(2));
        lease.Verify(value => value.Dispose(), Times.Once);
    }

    /// <summary>建立固定測試組織核身結果，其他組織或缺少身分的 lease 不得進入業務交易。</summary>
    private static WhoAmIResponse Identity() => new()
    {
        Results =
        {
            ["OrganizationId"] = D365TenantApplicationAccountLookup.TestOrganizationId,
            ["UserId"] = Guid.Parse("11111111-1111-4111-8111-111111111111"),
            ["BusinessUnitId"] = Guid.Parse("22222222-2222-4222-8222-222222222222")
        }
    };

    /// <summary>建立帶版本的發布課程列，用於管理 adapter 的狀態 CAS。</summary>
    private static Entity Course(Guid? id = null, CourseStatus status = CourseStatus.Published) => new("new_disciple_lessons", id ?? CourseId)
    {
        ["new_name"] = "受控課程",
        ["new_capacity"] = 8,
        ["new_feeamount"] = 350,
        ["new_enrollstart"] = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Unspecified),
        ["new_enrollend"] = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Unspecified),
        ["new_coursestatus"] = new OptionSetValue((int)status),
        ["new_require_sign_or_not"] = true,
        ["new_display_list_or_not"] = true,
        ["new_contact_new_disciple_lessons"] = new EntityReference("contact", ContactId),
        ["versionnumber"] = 101L
    };

    /// <summary>Authority 樣本保留原席次、教會、課程與列版本。</summary>
    private static Entity Authority() => new("new_gs2courseauthority", AuthorityId)
    {
        ["new_tenantid"] = new EntityReference("account", ChurchId),
        ["new_courseid"] = CourseId.ToString("D"),
        ["new_scopekey"] = $"{ChurchId:N}:{CourseId:N}",
        ["new_createkey"] = "",
        ["new_capacity"] = 8,
        ["new_reservedcount"] = 3,
        ["new_requiresapproval"] = true,
        ["versionnumber"] = 202L
    };

    /// <summary>管理測試用不可變純值，確保服務送入的狀態正是已讀快照的下一合法狀態。</summary>
    private static CourseDefinition Definition(CourseStatus status) => new(CourseId, ChurchId, "受控課程", 8, 350,
        new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero),
        new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero), status, true);

    /// <summary>建立嚴格 manager 與 lease，並保留唯一 Dispose／fault 計數面。</summary>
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
