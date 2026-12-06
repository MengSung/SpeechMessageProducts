/*
 * 檔案整體說明
 * 目的與定位：保護 G3-2 在實際 Program 的認證、授權、缺權威資料端與借用時間輸入邊界。
 * 主要功能與流程：實際 Kestrel listener 走 F6，測試注入限定同教會的 F8 與嚴格權威替身。
 * 使用邊界與維護：無真正 D365、F9、LINE、場地或背景資源。Host、請求與回應由本案例確定釋放。
 * 失敗與驗證：匿名、撤權及未提供偏移時不接觸場地資料層；各端點不以使用者提供的值改變教會。
 */
using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SpeechMessage.Access;
using SpeechMessageProducts.GoodShepherd.Core.Venue;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using SpeechMessageProducts.GoodShepherd2.Web.Venue;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Venue;

/// <summary>利用真實 Kestrel 與 Program 驗證場地路由的產品保護與時區輸入。</summary>
[Collection("F2Host")]
public sealed class VenueEndpointsTests
{
    /// <summary>匿名回覆 401，已核身及核權但沒有權威資料端時回 503，回覆均無可快取的教會資料。</summary>
    [Fact]
    public async Task Venue_ReadRequiresIdentityAndAuthority()
    {
        await using var host = new GoodShepherd2TestHost(services =>
            services.AddSingleton(Policy(AccessOperation.Read, allowed: true).Object));
        await host.InitializeAsync();
        var path = $"/api/venues/bookings/{Guid.NewGuid():D}";

        using var anonymous = await host.GetAsync(path);
        using var authorized = await host.GetAsync(path, true, "synthetic-token-a");

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, authorized.StatusCode);
        Assert.True(authorized.Headers.CacheControl?.NoStore);
    }

    /// <summary>借用資格撤銷後即使仍是 LIFF 已核身且持有原案 ID，也應在接觸權威資料前拒絕。</summary>
    [Fact]
    public async Task Venue_OwnerReadRequiresCurrentFeatureAuthorization()
    {
        var access = Policy(AccessOperation.Read, allowed: false);
        var store = new Mock<IVenueBookingStore>(MockBehavior.Strict);
        await using var host = new GoodShepherd2TestHost(services =>
        {
            services.AddSingleton(access.Object);
            services.AddSingleton(store.Object);
        });
        await host.InitializeAsync();

        using var response = await host.GetAsync($"/api/venues/bookings/{Guid.NewGuid():D}", true);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        store.VerifyNoOtherCalls();
        access.VerifyAll();
    }

    /// <summary>未附偏移的牆上時間在已授權者仍回 400，不能被主機時區補值或靠權威儲存拒絕。</summary>
    [Theory]
    [InlineData("2027-01-02T09:00:00", "2027-01-02T10:00:00+08:00")]
    [InlineData("2027-01-02T09:00:00+08:00", "2027-01-02T10:00:00")]
    public async Task Venue_NoOffsetDoesNotReachAuthority(string start, string end)
    {
        var access = Policy(AccessOperation.Create, allowed: true);
        var store = new Mock<IVenueBookingStore>(MockBehavior.Strict);
        await using var host = new GoodShepherd2TestHost(services =>
        {
            services.AddSingleton(access.Object);
            services.AddSingleton(store.Object);
        });
        await host.InitializeAsync();
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/venues/bookings", UriKind.Relative))
        {
            Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new
            {
                operationId = Guid.NewGuid(), resourceId = Guid.NewGuid(), startsAt = start, endsAt = end, purpose = "合成用途", attendance = 3, quantity = 1
            }), Encoding.UTF8, "application/json")
        };
        request.Headers.Authorization = new("Bearer", "synthetic-token-a");
        using var response = await host.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        store.VerifyNoOtherCalls();
        access.VerifyAll();
    }

    /// <summary>核身後同意圖重送只讀原鍵，同內容的新意圖送到不同伺服器索引，不會沿用取消舊案。</summary>
    [Fact]
    public async Task Venue_RequestKeyUsesSameOperationRatherThanSameFields()
    {
        var store = new Mock<IVenueBookingStore>(MockBehavior.Strict);
        var keys = new List<Guid>();
        var access = Policy(AccessOperation.Create, allowed: true);
        var resource = Guid.NewGuid();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        store.Setup(value => value.ReadByRequestAsync(It.IsAny<VenueActor>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Callback((VenueActor _, Guid key, CancellationToken _) => keys.Add(key)).ReturnsAsync((VenueBookingSnapshot?)null);
        store.Setup(value => value.ReadPolicyAsync(It.IsAny<VenueActor>(), resource, It.IsAny<CancellationToken>()))
            .ReturnsAsync((VenueResourcePolicy?)null);
        await using var host = new GoodShepherd2TestHost(services =>
        {
            services.AddSingleton(access.Object);
            services.AddSingleton(store.Object);
        });
        await host.InitializeAsync();

        Guid[] operations = [first, first, second];
        foreach (var operation in operations)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/venues/bookings", UriKind.Relative))
            {
                Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new
                {
                    operationId = operation, resourceId = resource, startsAt = "2027-02-02T09:00:00+08:00",
                    endsAt = "2027-02-02T10:00:00+08:00", purpose = "合成用途", attendance = 2, weeklyOccurrences = 2
                }), Encoding.UTF8, "application/json")
            };
            request.Headers.Authorization = new("Bearer", "synthetic-token-a");
            using var result = await host.SendAsync(request);
            Assert.Equal(HttpStatusCode.NotFound, result.StatusCode);
        }

        Assert.Equal(3, keys.Count);
        Assert.Equal(keys[0], keys[1]);
        Assert.NotEqual(keys[0], keys[2]);
        Assert.DoesNotContain(first, keys);
        Assert.DoesNotContain(second, keys);
    }

    /// <summary>撤銷端點要求獨立 F8 教會級權限；Self 不可讀原案，教會權限確定後仍需權威交易。</summary>
    [Theory]
    [InlineData(ScopeLevel.Self, HttpStatusCode.Forbidden)]
    [InlineData(ScopeLevel.Tenant, HttpStatusCode.ServiceUnavailable)]
    public async Task Venue_RevokeRequiresTenantLevelManagement(ScopeLevel scope, HttpStatusCode expected)
    {
        var access = Policy(AccessOperation.Update, allowed: true, VenueEndpoints.RevokeFeature, scope);
        await using var host = new GoodShepherd2TestHost(services => services.AddSingleton(access.Object));
        await host.InitializeAsync();
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"/api/venues/bookings/{Guid.NewGuid():D}/revoke", UriKind.Relative))
        {
            Content = new StringContent("{\"version\":1}", Encoding.UTF8, "application/json")
        };
        request.Headers.Authorization = new("Bearer", "synthetic-token-a");
        using var result = await host.SendAsync(request);

        Assert.Equal(expected, result.StatusCode);
        access.VerifyAll();
    }

    /// <summary>只允許測試取得甲教會的當次角色和指定操作，若用錯權威租戶或功能即失敗。</summary>
    private static Mock<IAccessPolicy> Policy(AccessOperation operation, bool allowed,
        string feature = VenueEndpoints.Feature, ScopeLevel scopeLevel = ScopeLevel.Self)
    {
        var policy = new Mock<IAccessPolicy>(MockBehavior.Strict);
        policy.Setup(value => value.AuthorizeAsync(
                It.Is<Actor>(actor => actor.TenantId == GoodShepherd2TestHost.ChurchA),
                feature, operation, It.Is<DataScope>(scope => scope.TenantId == GoodShepherd2TestHost.ChurchA),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AccessDecision(allowed, scopeLevel, "synthetic"));
        return policy;
    }
}
