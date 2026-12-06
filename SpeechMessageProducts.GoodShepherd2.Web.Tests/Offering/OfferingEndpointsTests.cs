/*
 * 檔案整體說明
 * 目的與定位：在完整 Program／Kestrel／F6 入口保護 G2-6 財務核銷及明細發布。
 * 主要功能與流程：固定同 Channel 兩個合成會友，嚴格 F8 替身拒絕跨教會角色，財務與統計投影同一權威費用集合。
 * 依賴與輸出：合成替身只在本 Host 容器注入，對公開回覆的狀態、欄位及 ID 驗證狀態轉移。
 * 使用邊界與維護：每例擁有合成資料、權限與 Host，無 D365、LINE、銀行請求；不輸出原始付款或會友資料至紀錄。
 * 失敗及結束：注入缺權、跨主體與缺付款幣別。斷言核銷零寫入、統計只揭露金額／筆數，原單狀態不含重付資訊。
 * 生命週期與清理：每次 HTTP 回應自行釋放，Host 停止後釋放暫用埠、DI、計時器和資源。
 */
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using SpeechMessage.Access;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Payments.Abstractions;
using SpeechMessage.Payments.Models;
using SpeechMessageProducts.GoodShepherd.Core.OfferingPayments;
using SpeechMessageProducts.GoodShepherd2.Web.Offering;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Offering;

/// <summary>透過同 Channel 的兩個憑證、正式認證及路由驗證統計及明細避免跨教會。</summary>
[Collection("F2Host")]
public sealed class OfferingEndpointsTests
{
    private static readonly OfferingActor A = new(Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa"),
        Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-000000000011"));
    private static readonly OfferingActor B = new(Guid.Parse("bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb"),
        Guid.Parse("bbbbbbbb-bbbb-4bbb-8bbb-000000000011"));
    private static readonly DateTimeOffset At = new(2026, 12, 6, 3, 0, 0, TimeSpan.Zero);

    /// <summary>F8 拒絕財務能力時，HTTP 回 403，並以嚴格資料端替身確認零讀寫。</summary>
    [Fact]
    public async Task Offering_NonFinance_CannotReconcile()
    {
        var store = new Mock<IOfferingAuthorityStore>(MockBehavior.Strict);
        var policy = Policy(OfferingEndpoints.ReconciliationFeature, AccessOperation.Update, aAllowed: false);
        await using var host = CreateHost(store.Object, policy.Object);
        await host.InitializeAsync();

        using var response = await SendAsync(host, HttpMethod.Post, $"/api/offerings/fees/{Guid.NewGuid():D}/reconcile", "synthetic-token-b");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        store.VerifyNoOtherCalls();
    }

    /// <summary>統計身分只看到同教會總額與筆數。財務同工另讀明細，不會看到另一間教會的費用主鍵。</summary>
    [Fact]
    public async Task Offering_DetailOnlyForFinance()
    {
        var feeA = Guid.NewGuid();
        var feeB = Guid.NewGuid();
        var category = Guid.NewGuid();
        var store = new Mock<IOfferingAuthorityStore>(MockBehavior.Strict);
        store.Setup(s => s.ReadAccessAsync(It.Is<OfferingActor>(x => x.ChurchId == A.ChurchId && x.ContactId == A.ContactId), It.IsAny<CancellationToken>())).ReturnsAsync(OfferingAccess.Finance);
        store.Setup(s => s.ReadAccessAsync(It.Is<OfferingActor>(x => x.ChurchId == B.ChurchId && x.ContactId == B.ContactId), It.IsAny<CancellationToken>())).ReturnsAsync(OfferingAccess.Statistics);
        store.Setup(s => s.ReadReconciledFeesAsync(It.Is<OfferingActor>(x => x.ChurchId == A.ChurchId && x.ContactId == A.ContactId), It.IsAny<DateTimeOffset>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { new OfferingReceiptRow(feeA, A.ChurchId, A.ContactId, category, 200m, At) });
        store.Setup(s => s.ReadReconciledFeesAsync(It.Is<OfferingActor>(x => x.ChurchId == B.ChurchId && x.ContactId == B.ContactId), It.IsAny<DateTimeOffset>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { new OfferingReceiptRow(feeB, B.ChurchId, B.ContactId, category, 300m, At) });
        var policy = Policy(OfferingEndpoints.StatisticsFeature, AccessOperation.Read, aAllowed: true, bAllowed: true);
        await using var host = CreateHost(store.Object, policy.Object);
        await host.InitializeAsync();
        var responses = await Task.WhenAll(
            SendAsync(host, HttpMethod.Get, "/api/offerings/receipts/2026", "synthetic-token-a"),
            SendAsync(host, HttpMethod.Get, "/api/offerings/receipts/2026", "synthetic-token-b"));
        using var responseA = responses[0];
        using var responseB = responses[1];

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        var textA = await responseA.Content.ReadAsStringAsync();
        var textB = await responseB.Content.ReadAsStringAsync();
        using var bodyA = JsonDocument.Parse(textA);
        using var bodyB = JsonDocument.Parse(textB);
        Assert.Equal(200m, bodyA.RootElement.GetProperty("total").GetDecimal());
        Assert.Equal(300m, bodyB.RootElement.GetProperty("total").GetDecimal());
        Assert.Equal(feeA, Assert.Single(bodyA.RootElement.GetProperty("details").EnumerateArray()).GetProperty("feeId").GetGuid());
        Assert.Empty(bodyB.RootElement.GetProperty("details").EnumerateArray());
        Assert.DoesNotContain(feeB.ToString("D"), textA, StringComparison.Ordinal);
        Assert.DoesNotContain(feeA.ToString("D"), textB, StringComparison.Ordinal);
        Assert.DoesNotContain(feeB.ToString("D"), textB, StringComparison.Ordinal);
    }

    /// <summary>未知原單只回本人正規化狀態，不包含銀行商戶號、付款資料或重新付款入口。</summary>
    [Fact]
    public async Task Offering_UnknownResult_NoRetryPrompt()
    {
        var id = Guid.NewGuid();
        var order = new OfferingCardOrder(id, A.ChurchId, A.ContactId, Guid.NewGuid(), 30m,
            null, "JesusTest", "GS2O" + id.ToString("N"), OfferingCardState.Unknown, "42");
        var store = new Mock<IOfferingAuthorityStore>(MockBehavior.Strict);
        store.Setup(s => s.FindCardByDraftAsync(It.Is<OfferingActor>(x => x.ChurchId == A.ChurchId && x.ContactId == A.ContactId), id, It.IsAny<CancellationToken>())).ReturnsAsync(order);
        store.Setup(s => s.FindCardByDraftAsync(It.Is<OfferingActor>(x => x.ChurchId == B.ChurchId && x.ContactId == B.ContactId), id, It.IsAny<CancellationToken>())).ReturnsAsync((OfferingCardOrder?)null);
        await using var host = CreateHost(store.Object, new Mock<IAccessPolicy>(MockBehavior.Strict).Object);
        await host.InitializeAsync();
        using var denied = await SendAsync(host, HttpMethod.Get, $"/api/offerings/card/{id:D}", "synthetic-token-b");
        using var response = await SendAsync(host, HttpMethod.Get, $"/api/offerings/card/{id:D}", "synthetic-token-a");

        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var bodyText = await response.Content.ReadAsStringAsync();
        using var body = JsonDocument.Parse(bodyText);
        Assert.Equal("Unknown", body.RootElement.GetProperty("status").GetString());
        Assert.False(body.RootElement.GetProperty("canStart").GetBoolean());
        Assert.DoesNotContain("重新奉獻", bodyText, StringComparison.Ordinal);
        Assert.DoesNotContain(order.OrderNumber, bodyText, StringComparison.Ordinal);
    }

    /// <summary>真實 Host 上首次保留之後送固定沙箱原單，缺付款頁及重開均只讀 Unknown。</summary>
    [Fact]
    public async Task Offering_CheckoutWithoutPage_UsesOneOriginalOrder()
    {
        var id = Guid.NewGuid();
        var order = new OfferingCardOrder(id, A.ChurchId, A.ContactId, Guid.NewGuid(), 30m,
            null, OfferingEndpoints.Profile, "GS2O" + id.ToString("N"), OfferingCardState.Prepared, "42");
        var current = order;
        var store = new Mock<IOfferingAuthorityStore>(MockBehavior.Strict);
        store.Setup(s => s.FindCardByDraftAsync(
                It.Is<OfferingActor>(x => x.ChurchId == A.ChurchId && x.ContactId == A.ContactId), id,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => current);
        store.Setup(s => s.TryBeginCardAsync(order, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => current = order with { State = OfferingCardState.Unknown, Version = "43" });
        var bank = new Mock<IPaymentGateway>(MockBehavior.Strict);
        bank.Setup(g => g.CreatePaymentAsync(It.Is<PaymentCreateRequest>(r =>
            r.ProfileName == OfferingEndpoints.Profile && r.ProductOrderId == order.OrderNumber &&
            r.Total.Amount == order.Amount && r.Total.Currency == "TWD"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaymentCreateResult { ProductOrderId = order.OrderNumber, Status = PaymentStatus.Pending });
        await using var host = CreateHost(store.Object, new Mock<IAccessPolicy>(MockBehavior.Strict).Object, services =>
        {
            services.AddSingleton<IOfferingCurrentDraft>(new CurrentDraft(id));
            services.AddSingleton(new OfferingCheckout(bank.Object));
        });
        await host.InitializeAsync();

        using var first = await SendAsync(host, HttpMethod.Post, $"/api/offerings/card/{id:D}/checkout", "synthetic-token-a");
        using var replay = await SendAsync(host, HttpMethod.Post, $"/api/offerings/card/{id:D}/checkout", "synthetic-token-a");
        using var reopening = await SendAsync(host, HttpMethod.Get, "/api/offerings/card/current", "synthetic-token-a");

        Assert.All(new[] { first, replay, reopening }, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        using var readback = JsonDocument.Parse(await reopening.Content.ReadAsStringAsync());
        Assert.Equal(id, readback.RootElement.GetProperty("draftId").GetGuid());
        Assert.Equal("Unknown", readback.RootElement.GetProperty("status").GetString());
        Assert.False(readback.RootElement.GetProperty("canStart").GetBoolean());
        bank.Verify(g => g.CreatePaymentAsync(It.IsAny<PaymentCreateRequest>(), It.IsAny<CancellationToken>()), Times.Once);
        store.Verify(s => s.TryBeginCardAsync(order, It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>每次授權需使用本次當前教會和會友，兩個主體均採同一固定產品與查詢操作。</summary>
    private static Mock<IAccessPolicy> Policy(string feature, AccessOperation operation, bool aAllowed, bool bAllowed = false)
    {
        var policy = new Mock<IAccessPolicy>(MockBehavior.Strict);
        foreach (var (actor, allowed) in new[] { (A, aAllowed), (B, bAllowed) })
        {
            policy.Setup(s => s.AuthorizeAsync(new Actor(actor.ContactId, actor.ChurchId, "GoodShepherd2"),
                    feature, operation, new DataScope(actor.ChurchId, null, null), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AccessDecision(allowed, allowed ? ScopeLevel.Tenant : null, "synthetic"));
        }
        return policy;
    }

    /// <summary>只覆寫本 Host 的資料層與驗證後投影，沿用真實 LIFF filter 和固定 loopback listener。</summary>
    private static GoodShepherd2TestHost CreateHost(IOfferingAuthorityStore store, IAccessPolicy policy,
        Action<IServiceCollection>? configure = null) => new(services =>
    {
        services.RemoveAll<ILiffActorResolver>();
        services.RemoveAll<IAccessPolicy>();
        services.AddSingleton<ILiffActorResolver>(new Identity());
        services.AddSingleton(policy);
        services.AddSingleton(store);
        configure?.Invoke(services);
    });

    /// <summary>建構一個合成 HTTP 請求，送出後清理 request，回應由各案例等候及釋放。</summary>
    private static async Task<HttpResponseMessage> SendAsync(GoodShepherd2TestHost host, HttpMethod method, string path, string token)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await host.SendAsync(request);
    }

    /// <summary>只擁有當次合成 A 會友的既有原單識別，無網路及可變資源。</summary>
    private sealed class CurrentDraft(Guid id) : IOfferingCurrentDraft
    {
        /// <summary>驗證重新開頁仍使用已驗教會及會友，並返回同一筆原單。</summary>
        public Task<Guid?> FindAsync(OfferingActor actor, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal((A.ChurchId, A.ContactId), (actor.ChurchId, actor.ContactId));
            return Task.FromResult<Guid?>(id);
        }
    }

    /// <summary>已完成官方 verifier 的 synthetic subject 只對應固定 A 或 B，不儲存多租戶的可變狀態。</summary>
    private sealed class Identity : ILiffActorResolver
    {
        /// <summary>每次以當前已驗 subject 投影本案例教會與會友識別。</summary>
        public Task<LiffActor?> ResolveAsync(LiffIdentity identity, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var actor = identity.UserId switch { "synthetic-a" => A, "synthetic-b" => B, _ => null };
            return Task.FromResult(actor is null ? null : new LiffActor(actor.ContactId, actor.ChurchId, []));
        }
    }
}
