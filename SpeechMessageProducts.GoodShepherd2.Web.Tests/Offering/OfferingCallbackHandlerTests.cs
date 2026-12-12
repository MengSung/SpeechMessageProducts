/*
 * 檔案整體說明
 * 目的與定位：驗證 G2-6 Web 回呼處理器將已核驗付款證據交給 Core 後，維持原奉獻意圖與付款判定契約。
 * 主要流程：Core 案例建立自己的 FakeOfferingAuthorityStore，先透過 OfferingService 建立原單及唯一送出權，
 * 再直接呼叫 OfferingCallbackHandler；HTTP 邊界案例使用 DefaultHttpContext 驗證匿名回跳的 request body 上限，
 * 不建置外部 Host，也不連線銀行或 D365。
 * 信任邊界與不變條件：回呼缺少明示 TWD、商店 profile 不符或商戶訂單號不符時不得入帳；完全相同的已驗 TWD
 * 證據重送只確認同一個原單。fake 只模擬 Core 的離線資料端行為，不證明 D365 Alternate Key 或交易原子性。
 * 故障與決定性斷言：注入空證據、缺幣別、錯 shop、錯 order、預先取消、缺少 request-size feature 及唯讀無限額 feature，
 * 檢查付款查詢及寫入計數維持零、超限邊界不讀取表單且不取得全站查詢 permit；同單有效重播後只建立一次付款記錄，
 * 原草稿主鍵保持不變。測試取消沿 fake 的資料端邊界傳遞。
 * 資源生命週期：每個案例獨占並 Dispose 一個 fake store；它不建立背景工作、timer、連線、鎖外 task 或共享快取，
 * Dispose 清除案例集合並拒絕後續呼叫。所有資料均為合成純值。
 */
using SpeechMessage.Payments.Abstractions;
using SpeechMessage.Payments.Models;
using SpeechMessageProducts.GoodShepherd.Core.OfferingPayments;
using SpeechMessageProducts.GoodShepherd2.Web.Offering;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using System.Text;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Offering;

/// <summary>保護 G2-6 Web 回呼與 Core 付款確認契約的離線整合測試。</summary>
public sealed class OfferingCallbackHandlerTests
{
    private static readonly Guid ChurchA = Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa");
    private static readonly Guid ChurchB = Guid.Parse("bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb");
    private static readonly Guid Contact = Guid.Parse("cccccccc-cccc-4ccc-8ccc-cccccccccccc");
    private static readonly Guid Category = Guid.Parse("dddddddd-dddd-4ddd-8ddd-dddddddddddd");
    private static readonly string LineProfile = OfferingEndpoints.Profile;
    private static readonly DateTimeOffset PaidAt = new(2026, 12, 8, 10, 0, 0, TimeSpan.Zero);

    /// <summary>同教會、同會友及同前單再次準備只讀回原意圖與原商戶訂單號。</summary>
    [Fact]
    public async Task PrepareSameIntent_ReplayReturnsOriginalOrder()
    {
        using var store = new FakeOfferingAuthorityStore();
        var service = new OfferingService(store);
        var actor = new OfferingActor(ChurchA, Contact);

        var first = await service.PrepareCardAsync(actor, Category, 120m, "合成奉獻", LineProfile, CancellationToken.None);
        var replay = await service.PrepareCardAsync(actor, Category, 120m, "合成奉獻", LineProfile, CancellationToken.None);

        Assert.Equal(first.DraftId, replay.DraftId);
        Assert.Equal(first.OrderNumber, replay.OrderNumber);
        Assert.Equal(1, store.IntentCount);
    }

    /// <summary>相同會友主體在不同教會仍有不同原單，且任一教會不能讀取另一教會的草稿。</summary>
    [Fact]
    public async Task PrepareSameContactInDifferentChurches_IsolatedByChurch()
    {
        using var store = new FakeOfferingAuthorityStore();
        var service = new OfferingService(store);
        var actorA = new OfferingActor(ChurchA, Contact);
        var actorB = new OfferingActor(ChurchB, Contact);

        var orderA = await service.PrepareCardAsync(actorA, Category, 120m, null, LineProfile, CancellationToken.None);
        var orderB = await service.PrepareCardAsync(actorB, Category, 120m, null, LineProfile, CancellationToken.None);

        Assert.NotEqual(orderA.DraftId, orderB.DraftId);
        Assert.Null(await service.ReadCardAsync(actorB, orderA.DraftId, CancellationToken.None));
        Assert.Null(await service.ReadCardAsync(actorA, orderB.DraftId, CancellationToken.None));
        Assert.Equal(2, store.IntentCount);
    }

    /// <summary>缺少供應商明示幣別時 Core 不查原單也不呼叫付款寫入。</summary>
    [Fact]
    public async Task Callback_MissingExplicitCurrency_RemainsUnknownWithoutLookupOrWrite()
    {
        using var store = new FakeOfferingAuthorityStore();
        var order = await CreateUnknownOrderAsync(store);
        var callback = new OfferingCallbackHandler(store);

        var result = await callback.ApplyVerifiedAsync(Evidence(order) with { ExplicitCurrency = null }, CancellationToken.None);

        Assert.Equal(OfferingConfirmation.Unknown, result);
        Assert.Equal(0, store.PaymentLookupCount);
        Assert.Equal(0, store.PaymentWriteCount);
        Assert.Equal(OfferingCardState.Unknown, Assert.Single(store.Orders).State);
    }

    /// <summary>HTTP 入口交付的原單結果只能用明示 TWD 入帳；證據重播不多建一筆。</summary>
    [Theory]
    [InlineData(false, "TWD", "1C400", false)]
    [InlineData(true, null, "1C400", false)]
    [InlineData(true, "USD", "1C400", false)]
    [InlineData(true, "TWD", "1C300", false)]
    [InlineData(true, "TWD", "1C400", true)]
    public async Task MerchantQuery_OnlyVerifiedCapturedTwdWrites(bool verified, string? currency, string state, bool paid)
    {
        using var store = new FakeOfferingAuthorityStore();
        var order = await CreateUnknownOrderAsync(store);
        var callback = new OfferingCallbackHandler(store);
        var query = new PaymentMerchantOrderQueryResult(verified, state, PaymentError.None) { VerifiedCurrency = currency };

        var result = await callback.ApplyMerchantOrderQueryAsync(order, query, PaidAt, CancellationToken.None);
        Assert.Equal(paid ? OfferingConfirmation.Paid : OfferingConfirmation.Unknown, result);
        result = await callback.ApplyMerchantOrderQueryAsync(order, query, PaidAt, CancellationToken.None);
        Assert.Equal(paid ? OfferingConfirmation.Paid : OfferingConfirmation.Unknown, result);
        Assert.Equal(paid ? 1 : 0, store.PaymentWriteCount);
        if (!paid) Assert.Equal(0, store.PaymentLookupCount);
    }

    /// <summary>未驗簽的回跳證據即使聲稱付款成功，也不得讀原單或寫入奉獻收費。</summary>
    [Fact]
    public async Task Callback_UnverifiedPaymentEvidence_RemainsUnknownWithoutLookupOrWrite()
    {
        using var store = new FakeOfferingAuthorityStore();
        var order = await CreateUnknownOrderAsync(store);
        var callback = new OfferingCallbackHandler(store);

        var result = await callback.ApplyVerifiedAsync(Evidence(order) with { IsVerifiedPaid = false },
            CancellationToken.None);

        Assert.Equal(OfferingConfirmation.Unknown, result);
        Assert.Equal(0, store.PaymentLookupCount);
        Assert.Equal(0, store.PaymentWriteCount);
        Assert.Equal(OfferingCardState.Unknown, Assert.Single(store.Orders).State);
    }

    /// <summary>回跳缺少可信教會範圍時不得用訂單號跨教會搜尋或寫入。</summary>
    [Fact]
    public async Task Callback_MissingChurchScope_RemainsUnknownWithoutLookupOrWrite()
    {
        using var store = new FakeOfferingAuthorityStore();
        var order = await CreateUnknownOrderAsync(store);
        var callback = new OfferingCallbackHandler(store);

        var result = await callback.ApplyVerifiedAsync(Evidence(order) with { ChurchId = Guid.Empty },
            CancellationToken.None);

        Assert.Equal(OfferingConfirmation.Unknown, result);
        Assert.Equal(0, store.PaymentLookupCount);
        Assert.Equal(0, store.PaymentWriteCount);
        Assert.Equal(OfferingCardState.Unknown, Assert.Single(store.Orders).State);
    }

    /// <summary>與 Host 指定 JesusTest 不同的 shop 直接回未知，不進入付款意圖查找。</summary>
    [Fact]
    public async Task Callback_WrongShop_RemainsUnknownWithoutLookupOrWrite()
    {
        using var store = new FakeOfferingAuthorityStore();
        var order = await CreateUnknownOrderAsync(store);
        var callback = new OfferingCallbackHandler(store);

        var result = await callback.ApplyVerifiedAsync(Evidence(order) with { MerchantProfile = "OtherTestShop" },
            CancellationToken.None);

        Assert.Equal(OfferingConfirmation.Unknown, result);
        Assert.Equal(0, store.PaymentLookupCount);
        Assert.Equal(0, store.PaymentWriteCount);
        Assert.Equal(OfferingCardState.Unknown, Assert.Single(store.Orders).State);
    }

    /// <summary>錯誤商戶訂單號無法命中原單，付款寫入維持零，原未知單仍可按原識別查回。</summary>
    [Fact]
    public async Task Callback_WrongOrder_RemainsUnknownAndPreservesOriginalIntent()
    {
        using var store = new FakeOfferingAuthorityStore();
        var order = await CreateUnknownOrderAsync(store);
        var callback = new OfferingCallbackHandler(store);

        var result = await callback.ApplyVerifiedAsync(Evidence(order) with { OrderNumber = "GS2O00000000000000000000000000000000" },
            CancellationToken.None);

        Assert.Equal(OfferingConfirmation.Unknown, result);
        Assert.Equal(1, store.PaymentLookupCount);
        Assert.Equal(0, store.PaymentWriteCount);
        Assert.Equal(order.DraftId, Assert.Single(store.Orders).DraftId);
        Assert.Equal(OfferingCardState.Unknown, Assert.Single(store.Orders).State);
    }

    /// <summary>呼叫端已取消時 callback 在權威讀取前傳遞取消，不能產生入帳或改變原單。</summary>
    [Fact]
    public async Task Callback_PreCanceledRequest_ThrowsWithoutLookupOrWrite()
    {
        using var store = new FakeOfferingAuthorityStore();
        var order = await CreateUnknownOrderAsync(store);
        var callback = new OfferingCallbackHandler(store);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            callback.ApplyVerifiedAsync(Evidence(order), cancellation.Token));

        Assert.Equal(0, store.PaymentLookupCount);
        Assert.Equal(0, store.PaymentWriteCount);
        Assert.Equal(OfferingCardState.Unknown, Assert.Single(store.Orders).State);
    }

    /// <summary>空證據須在任何 profile 判斷及權威呼叫前拒絕，避免無效輸入穿越回呼邊界。</summary>
    [Fact]
    public async Task Callback_NullEvidence_ThrowsWithoutLookupOrWrite()
    {
        using var store = new FakeOfferingAuthorityStore();
        var callback = new OfferingCallbackHandler(store);

        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            callback.ApplyVerifiedAsync(null!, CancellationToken.None));

        Assert.Equal(0, store.PaymentLookupCount);
        Assert.Equal(0, store.PaymentWriteCount);
    }

    /// <summary>呼叫端取消優先於 shop 分流，取消請求不能被當作一般未知結果吞掉。</summary>
    [Fact]
    public async Task Callback_PreCanceledWrongShop_ThrowsWithoutLookupOrWrite()
    {
        using var store = new FakeOfferingAuthorityStore();
        var callback = new OfferingCallbackHandler(store);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            callback.ApplyVerifiedAsync(new OfferingPaidEvidence(ChurchA, "OtherTestShop", "ORDER", 1m,
                "TWD", PaidAt, true), cancellation.Token));

        Assert.Equal(0, store.PaymentLookupCount);
        Assert.Equal(0, store.PaymentWriteCount);
    }

    /// <summary>chunked 回跳沒有 request-size feature 時必須在讀取表單及取得全站名額前拒絕。</summary>
    [Fact]
    public async Task HttpCallback_MissingBodySizeFeatureAndUnknownLength_RejectsBeforeReadOrPermit()
    {
        var capacity = new CountingQueryCapacity();
        var handler = new OfferingPaymentCallback(LineProfile, "shop-123", 10, capacity, TimeSpan.FromSeconds(15));
        var context = CreateHttpCallbackContext("ShopNo=shop-123&PayToken=token", contentLength: null);

        var result = await handler.HandleAsync(context);

        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal(0, context.Request.Body.Position);
        Assert.Equal(0, capacity.AcquireCount);
    }

    /// <summary>feature 已唯讀且未設有限額時，未知長度表單也必須在讀取前拒絕。</summary>
    [Fact]
    public async Task HttpCallback_ReadOnlyUnlimitedBodySizeFeatureAndUnknownLength_RejectsBeforeReadOrPermit()
    {
        var capacity = new CountingQueryCapacity();
        var handler = new OfferingPaymentCallback(LineProfile, "shop-123", 10, capacity, TimeSpan.FromSeconds(15));
        var context = CreateHttpCallbackContext("ShopNo=shop-123&PayToken=token", contentLength: null);
        context.Features.Set<IHttpMaxRequestBodySizeFeature>(new ReadOnlyBodySizeFeature(null));

        var result = await handler.HandleAsync(context);

        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal(0, context.Request.Body.Position);
        Assert.Equal(0, capacity.AcquireCount);
    }

    /// <summary>完全相同的已驗 TWD 證據重送只確認既有原單一次，不建立第二個付款紀錄。</summary>
    [Fact]
    public async Task Callback_ReplayedVerifiedTwdEvidence_ConfirmsOriginalOnce()
    {
        using var store = new FakeOfferingAuthorityStore();
        var order = await CreateUnknownOrderAsync(store);
        var callback = new OfferingCallbackHandler(store);
        var evidence = Evidence(order);

        var first = await callback.ApplyVerifiedAsync(evidence, CancellationToken.None);
        var replay = await callback.ApplyVerifiedAsync(evidence, CancellationToken.None);

        Assert.Equal(OfferingConfirmation.Paid, first);
        Assert.Equal(OfferingConfirmation.Paid, replay);
        Assert.Equal(1, store.PaymentWriteCount);
        Assert.Equal(order.DraftId, Assert.Single(store.Orders).DraftId);
        Assert.Equal(order.OrderNumber, Assert.Single(store.Orders).OrderNumber);
        Assert.Equal(OfferingCardState.Paid, Assert.Single(store.Orders).State);
    }

    /// <summary>建立合成待處理原單並明確取得唯一送出權，不呼叫真實金流。</summary>
    private static async Task<OfferingCardOrder> CreateUnknownOrderAsync(FakeOfferingAuthorityStore store)
    {
        var service = new OfferingService(store);
        var actor = new OfferingActor(ChurchA, Contact);
        var prepared = await service.PrepareCardAsync(actor, Category, 120m, null, LineProfile, CancellationToken.None);
        var started = await service.BeginCardAsync(actor, prepared.DraftId, CancellationToken.None);
        Assert.NotNull(started);
        Assert.True(started.MayCreate);
        return started.Order;
    }

    /// <summary>建立僅含固定測試商店、同原單、明示 TWD 與合成時間的回呼證據。</summary>
    private static OfferingPaidEvidence Evidence(OfferingCardOrder order) =>
        new(order.ChurchId, order.MerchantProfile, order.OrderNumber, order.Amount, "TWD", PaidAt, true);

    /// <summary>建立無外部依賴的匿名表單請求，並保留可直接核對的串流位置。</summary>
    private static DefaultHttpContext CreateHttpCallbackContext(string body, long? contentLength)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Post;
        context.Request.ContentType = "application/x-www-form-urlencoded";
        context.Request.ContentLength = contentLength;
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body), writable: false);
        context.Connection.RemoteIpAddress = System.Net.IPAddress.Loopback;
        context.RequestServices = new ServiceCollection().BuildServiceProvider();
        return context;
    }

    /// <summary>以明確計數及一次性 lease 驗證超限請求不會占用銀行查詢容量。</summary>
    private sealed class CountingQueryCapacity : IActivationBankQueryCapacity
    {
        public int AcquireCount { get; private set; }

        public IDisposable? TryAcquire()
        {
            AcquireCount++;
            return new EmptyPermit();
        }

        /// <summary>此合成 lease 不持有資源，讓測試明確擁有並完成 Dispose。</summary>
        private sealed class EmptyPermit : IDisposable
        {
            public void Dispose() { }
        }
    }

    /// <summary>模擬伺服器已鎖定且未宣告 request body 上限的 feature。</summary>
    private sealed class ReadOnlyBodySizeFeature(long? maximumRequestBodySize) : IHttpMaxRequestBodySizeFeature
    {
        public bool IsReadOnly => true;

        public long? MaxRequestBodySize { get; set; } = maximumRequestBodySize;
    }
}
