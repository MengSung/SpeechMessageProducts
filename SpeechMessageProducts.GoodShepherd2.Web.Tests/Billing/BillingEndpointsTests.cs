/*
 * 檔案整體說明
 * 目的與定位：G4-1 本人帳務的真實 HTTP 管線與安全拒絕回歸。
 * 主要功能與流程：Kestrel 在 loopback 隨機埠啟動隔離 Program，注入本機帳務權威替身；
 * 並行兩教會請求後檢查同本人資料才能公開，且帶錯範圍的帳務回執無法公開。
 * 使用邊界與維護：模擬 IdToken 僅在 fixture 有效，全部資源由同一 Host 擁有，
 * 真實銀行、LINE、D365 或寫入均未使用。回應先釋放，fixture 停止及非同步 Dispose。
 * 失敗與驗證：匿名拒絕；錯誤的正式教會、本人或帳單識別皆拒絕發布。
 */
using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using SpeechMessage.Access;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd2.Web.Billing;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Billing;

/// <summary>Kestrel 驗證帳務私有投影，失敗也不產生銀行作業與快取。</summary>
[Collection("F2Host")]
public sealed class BillingEndpointsTests
{
    /// <summary>同一 Host 的 A/B 同時讀取，只有票證核實的教會金額，且回應不含正式教會或本人 ID。</summary>
    [Fact]
    public async Task Billing_CurrentForConcurrentActors_OnlyOwnProjection()
    {
        var store = new ReadStore(actor => Project(actor, actor.TenantId == GoodShepherd2TestHost.ChurchA ? 100 : 200));
        await using var host = new GoodShepherd2TestHost(services => services.AddSingleton<IBillingReadStore>(store));
        await host.InitializeAsync();

        using var anonymous = await host.GetAsync("/api/billing/current");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        using var requestA = new HttpRequestMessage(HttpMethod.Get, "/api/billing/current");
        using var requestB = new HttpRequestMessage(HttpMethod.Get, "/api/billing/current");
        requestA.Headers.Authorization = new("Bearer", "synthetic-token-a");
        requestB.Headers.Authorization = new("Bearer", "synthetic-token-b");
        var responses = await Task.WhenAll(host.SendAsync(requestA), host.SendAsync(requestB));
        using var responseA = responses[0];
        using var responseB = responses[1];
        foreach (var (response, expected) in new[] { (responseA, 100), (responseB, 200) })
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            var result = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
            Assert.Equal(expected, result.GetProperty("amount").GetProperty("amount").GetInt32());
            Assert.False(result.TryGetProperty("tenantId", out _));
            Assert.False(result.TryGetProperty("contactId", out _));
        }
        Assert.Equal(2, store.Reads);
    }

    /// <summary>注入異教會回執，管線應拒絕序列化金額或發出虛擬帳號。</summary>
    [Fact]
    public async Task Billing_ForeignReadback_ClosesWithoutPrivateResponse()
    {
        var store = new ReadStore(actor => Project(actor with { TenantId = GoodShepherd2TestHost.ChurchB }, 9876543));
        await using var host = new GoodShepherd2TestHost(services => services.AddSingleton<IBillingReadStore>(store));
        await host.InitializeAsync();

        using var response = await host.GetAsync("/api/billing/current", true, "synthetic-token-a");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.DoesNotContain("9876543", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(1, store.Reads);
    }

    /// <summary>此 fixture 資料只用核身後 Actor，僅測試當次隔離，不當正式帳務資料。</summary>
    private static BillingReadModel Project(Actor actor, decimal amount) => new(Guid.NewGuid(), "2027-01",
        new Money(amount, "TWD"), new DateOnly(2027, 2, 12), "Unknown", false, actor.TenantId, actor.ContactId);
    /// <summary>每個 Host 各自建立的同步投影替身。只有讀本人呼叫屬測試範圍，不擁有需要釋放的資源。</summary>
    private sealed class ReadStore(Func<Actor, BillingReadModel> projection) : IBillingReadStore
    {
        private int reads;

        /// <summary>以原子讀回作為兩個請求都已結束的驗證計數。</summary>
        internal int Reads => Volatile.Read(ref reads);

        /// <summary>僅將本次 Actor 交給測試指定的純投影，無跨 Host 資料。</summary>
        public Task<BillingReadModel?> ReadMineAsync(Actor actor, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref reads);
            return Task.FromResult<BillingReadModel?>(projection(actor));
        }

        /// <summary>本人讀取測試不得呼叫金流查詢，發生就使該測試失敗。</summary>
        public Task<BillingReadModel?> ReconcileOriginalAsync(Actor actor, Guid billId, CancellationToken ct) =>
            throw new InvalidOperationException("Unexpected original order query.");
    }
}
