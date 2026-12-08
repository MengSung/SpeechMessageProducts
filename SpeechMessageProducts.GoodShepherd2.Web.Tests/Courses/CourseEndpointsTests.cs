/*
 * 檔案整體說明
 * 目的與定位：以正式 Program、Kestrel、F6 與 MapLaneA 驗證 G2-5 的 HTTP 邊界。
 * 主要流程：Host-local F3、F8 與資料端分別模擬兩間教會、撤權與版本更新。A／B 並行讀取及報名，
 * 將 A 取得的課程主鍵拿給 B 時應拒絕，匯合後兩案分別沿原正式主鍵續辦。
 * 使用邊界與維護：全部識別及權限是單測合成資料。測試擁有每份 HTTP 回應及唯一 loopback Host，
 * 結束時等待釋放。課程草稿另要求 canonical Idempotency-Key，避免回覆遺失時重建第二列。
 * 此處不使用 D365、銀行、LINE API、全域可變資料或真實會友。
 */
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using SpeechMessage.Access;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd.Core.Enrollment;
using SpeechMessageProducts.GoodShepherd2.Web.Courses;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Courses;

/// <summary>借正式路由測試課程隔離及管理權限撤銷，合成儲存以嚴格 Mock 限定預期寫入。</summary>
[Collection("F2Host")]
public sealed class CourseEndpointsTests
{
    /// <summary>兩個教會同時使用同一個 API。禁止互讀，重送沿用本人的原報名。</summary>
    [Fact]
    public async Task TenantIsolation_CourseEnrollment_ConcurrentAB()
    {
        var a = new CourseMemberScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var b = new CourseMemberScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var courseA = OpenCourse(a.ChurchId, "甲教會課程");
        var courseB = OpenCourse(b.ChurchId, "乙教會課程");
        var enrolledA = new TaskCompletionSource<CourseEnrollment>(TaskCreationOptions.RunContinuationsAsynchronously);
        var enrolledB = new TaskCompletionSource<CourseEnrollment>(TaskCreationOptions.RunContinuationsAsynchronously);
        var read = new CatalogReader(courseA, courseB);
        var write = new Mock<ICourseEnrollmentStore>(MockBehavior.Strict);
        RegisterCourse(write, a, courseA, enrolledA);
        RegisterCourse(write, b, courseB, enrolledB);
        write.Setup(s => s.ReadAsync(b, courseA.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync((CourseEnrollmentSnapshot?)null);

        await using var host = CreateHost(a, b, services =>
        {
            services.AddSingleton<ICourseCatalogReader>(read);
            services.AddSingleton(write.Object);
        });
        await host.InitializeAsync();
        using var anonymous = await host.GetAsync("/api/courses");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        var listings = await Task.WhenAll(host.GetAsync("/api/courses", true, "synthetic-token-a"),
            host.GetAsync("/api/courses", true, "synthetic-token-b"));
        using var listA = listings[0];
        using var listB = listings[1];
        Assert.Equal(HttpStatusCode.OK, listA.StatusCode);
        Assert.Equal(HttpStatusCode.OK, listB.StatusCode);
        Assert.True(listA.Headers.CacheControl?.NoStore);
        using var bodyA = JsonDocument.Parse(await listA.Content.ReadAsStringAsync());
        using var bodyB = JsonDocument.Parse(await listB.Content.ReadAsStringAsync());
        Assert.Equal(courseA.Id, Assert.Single(bodyA.RootElement.EnumerateArray()).GetProperty("id").GetGuid());
        Assert.Equal(courseB.Id, Assert.Single(bodyB.RootElement.EnumerateArray()).GetProperty("id").GetGuid());

        var routeA = $"/api/courses/{courseA.Id:D}/enroll";
        using var denied = await PostAsync(host, routeA, "synthetic-token-b");
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        var replies = await Task.WhenAll(PostAsync(host, routeA, "synthetic-token-a"),
            PostAsync(host, $"/api/courses/{courseB.Id:D}/enroll", "synthetic-token-b"));
        using var replyA = replies[0];
        using var replyB = replies[1];
        Assert.All(replies, reply => Assert.Equal(HttpStatusCode.OK, reply.StatusCode));
        using var enrollmentA = JsonDocument.Parse(await replyA.Content.ReadAsStringAsync());
        using var enrollmentB = JsonDocument.Parse(await replyB.Content.ReadAsStringAsync());
        Assert.True(enrolledA.Task.IsCompletedSuccessfully);
        Assert.True(enrolledB.Task.IsCompletedSuccessfully);
        Assert.Equal((await enrolledA.Task).Id, enrollmentA.RootElement.GetProperty("enrollmentId").GetGuid());
        Assert.Equal((await enrolledB.Task).Id, enrollmentB.RootElement.GetProperty("enrollmentId").GetGuid());
        Assert.NotEqual((await enrolledA.Task).Id, (await enrolledB.Task).Id);

        using var replayA = await PostAsync(host, routeA, "synthetic-token-a");
        Assert.Equal(await replyA.Content.ReadAsStringAsync(), await replayA.Content.ReadAsStringAsync());
        write.Verify(s => s.TryCreateAsync(It.IsAny<CourseEnrollmentSnapshot>(), It.IsAny<CourseEnrollment>(),
            It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    /// <summary>管理者上架委派時帶原版本。下一次 F8 撤權後，資料端讀寫計數皆不增加。</summary>
    [Fact]
    public async Task CourseAdmin_RequiresCurrentTenantUpdate()
    {
        var a = new CourseMemberScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var b = new CourseMemberScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var draft = OpenCourse(a.ChurchId, "甲教會課程") with { Status = CourseStatus.Draft };
        var original = new CourseAdminSnapshot(draft, "9");
        var published = draft with { Status = CourseStatus.Published };
        var policy = new Mock<IAccessPolicy>(MockBehavior.Strict);
        bool allowed = true;
        policy.Setup(s => s.AuthorizeAsync(new Actor(a.ContactId, a.ChurchId, "GoodShepherd2"),
            CourseAdminEndpoints.Feature, AccessOperation.Update, new DataScope(a.ChurchId, null, null),
            It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new AccessDecision(allowed, allowed ? ScopeLevel.Tenant : null, "synthetic"));
        var store = new AdminStore(a, original, published);

        await using var host = CreateHost(a, b, services =>
        {
            services.RemoveAll<IAccessPolicy>();
            services.AddSingleton(policy.Object);
            services.AddSingleton<ICourseAdminStore>(store);
        });
        await host.InitializeAsync();
        string path = $"/api/courses/admin/{draft.Id:D}/publish";
        using var authorized = await PostAsync(host, path, "synthetic-token-a");
        Assert.Equal(HttpStatusCode.OK, authorized.StatusCode);
        allowed = false;
        using var denied = await PostAsync(host, path, "synthetic-token-a");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(2, store.Calls);
        Assert.Equal(2, policy.Invocations.Count);
    }

    /// <summary>草稿建立未提供穩定冪等鍵時，在呼叫資料端前拒絕，避免未知結果後重建第二門課程。</summary>
    [Fact]
    public async Task CourseAdmin_CreateWithoutIdempotencyKey_IsRejectedBeforeStore()
    {
        var a = new CourseMemberScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var b = new CourseMemberScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var policy = new Mock<IAccessPolicy>(MockBehavior.Strict);
        policy.Setup(s => s.AuthorizeAsync(new Actor(a.ContactId, a.ChurchId, "GoodShepherd2"),
                CourseAdminEndpoints.Feature, AccessOperation.Create, new DataScope(a.ChurchId, null, null),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AccessDecision(true, ScopeLevel.Tenant, "synthetic"));
        var draft = OpenCourse(a.ChurchId, "新課程") with { Status = CourseStatus.Draft };
        var store = new AdminStore(a, new CourseAdminSnapshot(draft, "1"), draft with { Status = CourseStatus.Published });

        await using var host = CreateHost(a, b, services =>
        {
            services.RemoveAll<IAccessPolicy>();
            services.AddSingleton(policy.Object);
            services.AddSingleton<ICourseAdminStore>(store);
        });
        await host.InitializeAsync();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/courses/admin")
        {
            Content = JsonContent.Create(new
            {
                Name = "新課程",
                Capacity = 8,
                FeeTwd = 350,
                EnrollFrom = "2026-12-09T00:00:00+00:00",
                EnrollUntil = "2027-01-09T00:00:00+00:00",
                RequiresApproval = true
            })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "synthetic-token-a");

        using var response = await host.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, store.CreateCalls);
        Assert.Single(policy.Invocations);
    }

    /// <summary>使用測試 Host 的固定 UTC 時鐘，避免因執行日期讓驗收落在窗口外。</summary>
    private static CourseDefinition OpenCourse(Guid church, string name) =>
        new(Guid.NewGuid(), church, name, 5, 0,
            new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 12, 30, 0, 0, 0, TimeSpan.Zero), CourseStatus.Published, false);

    /// <summary>一個正式範圍只模擬單列寫入，授權候選與原案共用該案例的完成訊號。</summary>
    private static void RegisterCourse(Mock<ICourseEnrollmentStore> store, CourseMemberScope member,
        CourseDefinition course, TaskCompletionSource<CourseEnrollment> written)
    {
        store.Setup(s => s.ReadAsync(member, course.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new CourseEnrollmentSnapshot(course, "1", written.Task.IsCompletedSuccessfully ? 1 : 0,
                written.Task.IsCompletedSuccessfully ? written.Task.Result : null));
        store.Setup(s => s.TryCreateAsync(It.Is<CourseEnrollmentSnapshot>(s => s.Course == course),
            It.Is<CourseEnrollment>(enrollment => enrollment.Member == member), It.IsAny<DateTimeOffset>(),
            It.IsAny<CancellationToken>()))
            .ReturnsAsync((CourseEnrollmentSnapshot _, CourseEnrollment enrollment, DateTimeOffset _, CancellationToken _) =>
            {
                Assert.True(written.TrySetResult(enrollment));
                return enrollment;
            });
    }

    /// <summary>僅覆寫本 Host 的權威依賴，保持實際 Filter、middleware 以及路由接線。</summary>
    private static GoodShepherd2TestHost CreateHost(CourseMemberScope a, CourseMemberScope b,
        Action<IServiceCollection> configure) => new(services =>
    {
        var identity = new Identity(a, b);
        services.RemoveAll<ILiffActorResolver>();
        services.AddSingleton<ILiffActorResolver>(identity);
        services.AddSingleton<ICourseScopeResolver>(identity);
        configure(services);
    });

    /// <summary>單次 HTTP 操作；正常及失敗回應均由該測試擁有與釋放。</summary>
    private static async Task<HttpResponseMessage> PostAsync(GoodShepherd2TestHost host, string path, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(new { }) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await host.SendAsync(request);
    }

    /// <summary>只依本次已驗已知教會回應一筆課程；沒有外部依賴與資源。</summary>
    private sealed class CatalogReader(CourseDefinition a, CourseDefinition b) : ICourseCatalogReader
    {
        /// <summary>驗證測試只要求有界候選，並以當前正式教會給唯一符合結果。</summary>
        public Task<IReadOnlyList<CourseDefinition>> ReadAsync(CourseMemberScope member, int limit, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal(101, limit);
            return Task.FromResult<IReadOnlyList<CourseDefinition>>(
                member.ChurchId == a.ChurchId ? [a] : member.ChurchId == b.ChurchId ? [b] : []);
        }
    }

    /// <summary>管理測試只允許同一已驗教會及正式列版本上架一次。</summary>
    private sealed class AdminStore(CourseMemberScope a, CourseAdminSnapshot original, CourseDefinition published)
        : ICourseAdminStore
    {
        private int calls;
        private int createCalls;

        /// <summary>資料端操作數用於斷言撤權後未觸及資料。</summary>
        internal int Calls => Volatile.Read(ref calls);

        /// <summary>建立呼叫數，供缺少冪等鍵的邊界測試確認資料端零寫入。</summary>
        internal int CreateCalls => Volatile.Read(ref createCalls);

        /// <summary>本案只測上架，若意外讀取建立功能立即失敗。</summary>
        public Task<CourseDefinition> CreateAsync(CourseMemberScope scope, CourseDefinition draft, string idempotencyKey,
            CancellationToken ct)
        {
            Interlocked.Increment(ref createCalls);
            throw new InvalidOperationException("The publishing test cannot create drafts.");
        }

        /// <summary>必須使用本教會正式課程的原主鍵。</summary>
        public Task<CourseAdminSnapshot?> ReadAsync(CourseMemberScope scope, Guid id, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal(a, scope);
            Assert.Equal(original.Course.Id, id);
            Interlocked.Increment(ref calls);
            return Task.FromResult<CourseAdminSnapshot?>(original);
        }

        /// <summary>斷言必須沿用原列版本及同教會範圍。</summary>
        public Task<CourseDefinition?> TryTransitionAsync(CourseMemberScope scope, CourseAdminSnapshot initial,
            CourseDefinition next, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal(a, scope);
            Assert.Equal(original, initial);
            Assert.Equal(published, next);
            Interlocked.Increment(ref calls);
            return Task.FromResult<CourseDefinition?>(published);
        }
    }


    /// <summary>把兩個已驗合成主體與指定正式測試範圍對應，無網路、快取及可變狀態。</summary>
    private sealed class Identity(CourseMemberScope a, CourseMemberScope b) : ILiffActorResolver, ICourseScopeResolver
    {
        /// <summary>已完成 F6 驗證後才投影本案例 A 或 B 的身分。</summary>
        public Task<LiffActor?> ResolveAsync(LiffIdentity identity, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var member = identity.UserId == "synthetic-b" ? b : a;
            return Task.FromResult<LiffActor?>(new LiffActor(member.ContactId, member.ChurchId, []));
        }

        /// <summary>以同一教會及正式會友核對合成頻道配發。</summary>
        public Task<CourseMemberScope?> ReadAsync(Actor actor, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(actor.ContactId == a.ContactId && actor.TenantId == a.ChurchId ? a :
                actor.ContactId == b.ContactId && actor.TenantId == b.ChurchId ? b : null);
        }
    }
}
