/*
檔案整體說明
目的與定位：G4-3 額度接點測試，以既有合成 SDK 與 HTTP 測試夾具跑真產品 Host Gateway 及 F5。
主要功能與流程：預扣、結算、退回明確失敗、同 retry key、額度用盡及平台吸收類均經公開送訊入口。
故障注入包含對帳未知、結算回覆遺失、錯 Channel 及同事件換內容；斷言權威送出與帳目各自的實際呼叫。
使用邊界與維護：測試所用帳本只在各案內保存，無行程全域註冊。先排空 gateway，再由 fixture 釋放 SDK、
HTTP、計量與診斷 owner。所有 LINE 主體均合成；既有測試夾具不連任何實際環境。
*/
using System.Net;
using Line.Messaging;
using LineMessagingProcessor.Core;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using SpeechMessage.Hosting.Observability;
using SpeechMessageProducts.GoodShepherd.Core.Quota;
using SpeechMessageProducts.GoodShepherd2.Web.Observability;
using SpeechMessageProducts.GoodShepherd2.Web.Quota;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Health;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Quota;

/// <summary>走真 F5 與真 Dataverse 發送紀錄 adapter 的額度整合測試，外部系統一律替換。</summary>
public sealed class QuotaPushTests
{
    /// <summary>整案在先預扣；F5 明確成功或拒絕後以原鍵結算，資源回到零。</summary>
    [Theory]
    [InlineData(200, 1, 0)]
    [InlineData(400, 0, 1)]
    public async Task Quota_PrechargeSettleRefund(int httpStatus, int accepted, int refund)
    {
        await using var fixture = new PushObservationFixture();
        var ledger = new Ledger();
        using var http = new HttpClient(new ResponseTransport(fixture, ledger, (HttpStatusCode)httpStatus));
        await using var gateway = Gateway(fixture, http, ledger);
        var result = await SendAsync(gateway, fixture.Scope);
        Assert.Equal(accepted, result.AcceptedRecipientCount);
        Assert.False(result.RequiresReconciliation);
        var reservation = Assert.Single(ledger.Reservations);
        Assert.Equal(1, reservation.Debit.Units);
        var settlement = Assert.Single(ledger.Settlements);
        Assert.Equal((accepted, refund), (settlement.Accepted, settlement.Refunded));
        Assert.Equal(reservation, settlement.Reservation);
        Assert.Equal(fixture.LeaseAcquires, fixture.LeaseReleases);
        Assert.Equal(new HostingMeterSnapshot(0, 0, 0, 0), fixture.Meters.GetSnapshot());
    }

    /// <summary>兩個設定策略均在 F5 建立任何發送占用前拒絕，原例外固定分類不帶請求資料。</summary>
    [Theory]
    [InlineData(MessageCategory.Operational, true, QuotaReservationStatus.Blocked)]
    [InlineData(MessageCategory.Marketing, false, QuotaReservationStatus.Blocked)]
    [InlineData(MessageCategory.Marketing, true, QuotaReservationStatus.ApprovalRequired)]
    public async Task Quota_Exhausted_BlocksOrAsks(MessageCategory category, bool allowApproval, QuotaReservationStatus rejection)
    {
        await using var fixture = new PushObservationFixture();
        var ledger = new Ledger { Exhausted = true, AllowMarketingApproval = allowApproval };
        using var http = new HttpClient(new ResponseTransport(fixture, ledger, HttpStatusCode.OK));
        await using var gateway = Gateway(fixture, http, ledger);
        var error = await Assert.ThrowsAsync<QuotaPushDeniedException>(() => SendAsync(gateway, fixture.Scope, category: category));
        Assert.Equal(rejection, error.Status);
        Assert.Empty(ledger.Reservations);
        Assert.Empty(fixture.Correlations());
        Assert.Empty(ledger.Settlements);
        Assert.Equal(fixture.LeaseAcquires, fixture.LeaseReleases);
    }

    /// <summary>五百零一人先扣整案，第一批接受而第二批明確失敗，只退還第二批且 F5 各留一筆。</summary>
    [Fact]
    public async Task TwoBatchesReserveEntireOperationThenSettleOnlyAccepted()
    {
        await using var fixture = new PushObservationFixture();
        var ledger = new Ledger();
        var transport = new ResponseTransport(fixture, ledger, HttpStatusCode.OK) { LaterStatus = HttpStatusCode.BadRequest, ExpectedUnits = 501 };
        using var http = new HttpClient(transport);
        await using var gateway = Gateway(fixture, http, ledger);
        var recipients = Enumerable.Range(1, 501).Select(PushObservationFixture.User).ToArray();
        var result = await gateway.SendAsync(fixture.Scope, recipients, [new TextMessage("original")],
            MessageCategory.Operational, "quota-multi", CancellationToken.None);
        Assert.Equal(500, result.AcceptedRecipientCount);
        Assert.False(result.RequiresReconciliation);
        Assert.Equal(501, Assert.Single(ledger.Reservations).Debit.Units);
        var settlement = Assert.Single(ledger.Settlements);
        Assert.Equal((500, 1), (settlement.Accepted, settlement.Refunded));
        Assert.Equal(2, fixture.Correlations().Length);
        Assert.Equal(2, transport.Requests);
        Assert.Equal(fixture.LeaseAcquires, fixture.LeaseReleases);
        Assert.Equal(new HostingMeterSnapshot(0, 0, 0, 0), fixture.Meters.GetSnapshot());
    }

    /// <summary>兩個合法測試教會各自使用同一 Channel 鍵及業務文字。帳目、接受數及資源不串線。</summary>
    [Fact]
    public async Task SameChannelDistinctChurchesMaintainIndependentQuotas()
    {
        await using var first = new PushObservationFixture();
        await using var second = new PushObservationFixture();
        var ledger = new Ledger();
        using var firstHttp = new HttpClient(new ResponseTransport(first, ledger, HttpStatusCode.OK));
        using var secondHttp = new HttpClient(new ResponseTransport(second, ledger, HttpStatusCode.OK));
        await using var firstGateway = Gateway(first, firstHttp, ledger);
        await using var secondGateway = Gateway(second, secondHttp, ledger);
        var results = await Task.WhenAll(SendAsync(firstGateway, first.Scope), SendAsync(secondGateway, second.Scope));
        Assert.All(results, result => Assert.Equal(1, result.AcceptedRecipientCount));
        Assert.Equal(2, ledger.Reservations.Length);
        Assert.Equal(2, ledger.Settlements.Length);
        Assert.Contains(ledger.Reservations, row => row.Debit.ChurchId == first.Tenant && row.Debit.OrganizationId == first.Organization);
        Assert.Contains(ledger.Reservations, row => row.Debit.ChurchId == second.Tenant && row.Debit.OrganizationId == second.Organization);
        Assert.NotEqual(ledger.Reservations[0].Debit.RetryKey, ledger.Reservations[1].Debit.RetryKey);
        Assert.Equal(first.LeaseAcquires, first.LeaseReleases);
        Assert.Equal(second.LeaseAcquires, second.LeaseReleases);
    }

    /// <summary>第一次結帳回覆遺失後重查原 F5，持久帳本及 HTTP 仍各只有一筆。</summary>
    [Fact]
    public async Task Quota_SameRetryKey_OneEntry()
    {
        await using var fixture = new PushObservationFixture();
        var ledger = new Ledger { LoseSettlementResponse = true };
        var transport = new ResponseTransport(fixture, ledger, HttpStatusCode.OK);
        using var http = new HttpClient(transport);
        await using var gateway = Gateway(fixture, http, ledger);
        await Assert.ThrowsAsync<IOException>(() => SendAsync(gateway, fixture.Scope));
        var result = await SendAsync(gateway, fixture.Scope);
        Assert.Equal(1, result.AcceptedRecipientCount);
        var receipt = Assert.Single(ledger.Reservations);
        var key = SendBatchKeys.Create(fixture.Scope.Product, fixture.Scope.ChannelKey, fixture.Tenant, "quota-001", 0);
        Assert.Equal(SendBatchKeys.RetryKey(key), receipt.Debit.RetryKey);
        Assert.Equal(SendBatchKeys.Create(fixture.Scope.Product, "0", fixture.Tenant, "quota-001", 0), receipt.Debit.EventKey);
        Assert.Single(ledger.Settlements);
        Assert.Single(fixture.Correlations());
        Assert.Equal(1, transport.Requests);
        var mismatch = await Assert.ThrowsAsync<QuotaPushDeniedException>(() => SendAsync(gateway, fixture.Scope, "changed"));
        Assert.Equal(QuotaReservationStatus.Conflict, mismatch.Status);
        Assert.Equal(1, transport.Requests);
        Assert.Equal(fixture.LeaseAcquires, fixture.LeaseReleases);
    }

    /// <summary>同鍵兩次結算重疊期間先關入口，等兩個等待原收據的發送 drain，再核對只發一次與租約歸零。</summary>
    [Fact]
    public async Task RetryAndHostStopDrainTheOriginalSettlement()
    {
        await using var fixture = new PushObservationFixture();
        using var barrier = new SettlementBarrier();
        var ledger = new Ledger { Barrier = barrier };
        var transport = new ResponseTransport(fixture, ledger, HttpStatusCode.OK);
        using var http = new HttpClient(transport);
        await using var gateway = Gateway(fixture, http, ledger);
        var first = SendAsync(gateway, fixture.Scope);
        Task<LinePushGatewayResult>? replay = null;
        Task? stopping = null;
        try
        {
            await barrier.First.Task.WaitAsync(TimeSpan.FromSeconds(5));
            replay = SendAsync(gateway, fixture.Scope);
            await barrier.Second.Task.WaitAsync(TimeSpan.FromSeconds(5));
            stopping = gateway.DisposeAsync().AsTask();
            Assert.False(stopping.IsCompleted);
            Assert.True(fixture.Meters.GetSnapshot().DataverseLeasesActive > 0);
            await Assert.ThrowsAsync<ObjectDisposedException>(() => SendAsync(gateway, fixture.Scope));
        }
        finally
        {
            barrier.Release.TrySetResult();
            await first.WaitAsync(TimeSpan.FromSeconds(5));
            if (replay is not null) await replay.WaitAsync(TimeSpan.FromSeconds(5));
            if (stopping is not null) await stopping.WaitAsync(TimeSpan.FromSeconds(5));
        }
        Assert.Equal(1, (await first).AcceptedRecipientCount);
        Assert.Equal(1, (await replay!).AcceptedRecipientCount);
        Assert.Single(ledger.Reservations);
        Assert.Single(ledger.Settlements);
        Assert.Equal(1, transport.Requests);
        Assert.Equal(1, transport.ResponseDisposals);
        Assert.Equal(fixture.LeaseAcquires, fixture.LeaseReleases);
        Assert.Equal(new HostingMeterSnapshot(0, 0, 0, 0), fixture.Meters.GetSnapshot());
    }

    /// <summary>只有顯式啟用且已註冊正式工廠和 F5，AddLaneC 才放行。缺少任何一項拒絕。</summary>
    [Fact]
    public void EnabledConfigurationCannotProceedWithoutAuthoritativePort()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Configuration["Quota:Enabled"] = "false";
        QuotaPushHosting.Add(builder);
        Assert.DoesNotContain(builder.Services, service => service.ServiceType == typeof(QuotaPushEnabled));
        builder.Configuration["Quota:Enabled"] = "true";
        Assert.Throws<InvalidOperationException>(() => QuotaPushHosting.Add(builder));
        builder.Services.AddSingleton<IQuotaLedgerFactory>(new Ledger());
        Assert.Throws<InvalidOperationException>(() => QuotaPushHosting.Add(builder));
        builder.Services.AddSingleton<ILinePushGateway>(_ => throw new InvalidOperationException("must not resolve"));
        QuotaPushHosting.Add(builder);
        Assert.Single(builder.Services.Where(service => service.ServiceType == typeof(QuotaPushEnabled)));
        builder.Services.AddScoped<IQuotaLedgerFactory, Ledger>();
        Assert.Throws<InvalidOperationException>(() => QuotaPushHosting.Add(builder));
    }

    /// <summary>同次 F5 確認 HTTP 回覆未知即留原預扣，第二次只讀同鍵，不退回或新送。</summary>
    [Fact]
    public async Task UnknownRetainsReservationWithoutSendingAgain()
    {
        await using var fixture = new PushObservationFixture();
        var ledger = new Ledger();
        var transport = new ResponseTransport(fixture, ledger, HttpStatusCode.ServiceUnavailable);
        using var http = new HttpClient(transport);
        await using var gateway = Gateway(fixture, http, ledger);
        Assert.True((await SendAsync(gateway, fixture.Scope)).RequiresReconciliation);
        Assert.True((await SendAsync(gateway, fixture.Scope)).RequiresReconciliation);
        Assert.Single(ledger.Reservations);
        Assert.Empty(ledger.Settlements);
        Assert.Single(fixture.Correlations());
        Assert.Equal(1, transport.Requests);
        Assert.Equal(fixture.LeaseAcquires, fixture.LeaseReleases);
    }

    /// <summary>同一正式教會換成其他 Channel，經真正 F5 拒絕時額度與發送紀錄均沒有寫入。</summary>
    [Fact]
    public async Task WrongChannelIsRejectedBeforeQuotaAndOnReplay()
    {
        await using var fixture = new PushObservationFixture();
        var ledger = new Ledger();
        using var http = new HttpClient(new ResponseTransport(fixture, ledger, HttpStatusCode.OK));
        await using var gateway = Gateway(fixture, http, ledger);
        await SendAsync(gateway, fixture.Scope);
        var result = await SendAsync(gateway, fixture.Scope with { ChannelKey = "2012804958" });
        Assert.Equal(PushRejectedReason.ForeignScope, result.RejectedReason);
        Assert.Single(ledger.Reservations);
        Assert.Single(fixture.Correlations());
        Assert.Equal(fixture.LeaseAcquires, fixture.LeaseReleases);
    }

    /// <summary>已啟用額度時，若教會 C/D 推播誤走平台案件分流，零發送且零預扣。</summary>
    [Fact]
    public async Task ChargedPushCannotBypassQuotaViaPlatformBranch()
    {
        await using var fixture = new PushObservationFixture();
        var ledger = new Ledger();
        var transport = new ResponseTransport(fixture, ledger, HttpStatusCode.OK);
        using var http = new HttpClient(transport);
        await using var gateway = Gateway(fixture, http, ledger);
        var scope = fixture.Scope with { PlatformApplicationId = fixture.Application };
        var error = await Assert.ThrowsAsync<QuotaPushDeniedException>(() => SendAsync(gateway, scope));
        Assert.Equal(QuotaReservationStatus.ScopeRejected, error.Status);
        Assert.Equal(0, transport.Requests);
        Assert.Empty(fixture.Correlations());
        Assert.Empty(ledger.Reservations);
    }

    /// <summary>真 SDK Reply 發出 reply 請求，並維持額度埠零呼叫；B 類交易通知仍經 F5 留紀錄。</summary>
    [Fact]
    public async Task Quota_ReplyNotCharged()
    {
        await using var fixture = new PushObservationFixture();
        var ledger = new Ledger();
        var transport = new ResponseTransport(fixture, ledger, HttpStatusCode.OK, expectDebit: false);
        using var http = new HttpClient(transport);
        using var reply = new LineMessagingClient(http, "synthetic-token");
        await reply.ReplyMessageAsync("synthetic-reply-token", [new TextMessage("synthetic")]);
        Assert.Equal("/v2/bot/message/reply", transport.LastPath);
        Assert.Empty(ledger.Reservations);
        Assert.Empty(fixture.Correlations());
        await using var gateway = Gateway(fixture, http, ledger);
        await gateway.SendAsync(fixture.Scope, [PushObservationFixture.User(1)], [new TextMessage("synthetic")],
            MessageCategory.Transactional, "quota-transaction", CancellationToken.None);
        await gateway.SendAsync(fixture.Scope, [PushObservationFixture.User(1)], [new TextMessage("synthetic")],
            MessageCategory.Operational, "member-import:90766cf63fe84bb5894194caac73d667", CancellationToken.None);
        Assert.Equal(2, fixture.Correlations().Length);
        Assert.Empty(ledger.Reservations);
        Assert.Empty(ledger.Settlements);
    }

    /// <summary>透過既有產品 owner 借用同回合 SDK，合成帳本永遠不注冊至正式 Host。</summary>
    private static GoodShepherd2LinePushGateway Gateway(PushObservationFixture fixture, HttpClient http, Ledger ledger) =>
        new(fixture.Organization, fixture.Manager, fixture.Credentials, new LinePushClient(http), fixture.Diagnostics,
            quota: ledger);

    /// <summary>固定同一事件，讓跨範圍及重播測試不靠換新鍵。</summary>
    private static Task<LinePushGatewayResult> SendAsync(GoodShepherd2LinePushGateway gateway, PushScope scope, string text = "original",
        MessageCategory category = MessageCategory.Operational) => gateway.SendAsync(scope, [PushObservationFixture.User(1)],
            [new TextMessage(text)], category, "quota-001", CancellationToken.None);

    /// <summary>本測試擁有的兩筆回覆屏障，Dispose 會解除等待；案例 finally 負責真正 await drain。</summary>
    private sealed class SettlementBarrier : IDisposable
    {
        private int count;

        /// <summary>第一筆權威結算已提交，但尚未回給 F5 Host。</summary>
        public TaskCompletionSource First { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>第二筆同鍵重播已讀回持久原結果。</summary>
        public TaskCompletionSource Second { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>解除當次測試唯一屏障，所有借用 SDK 再歸還。</summary>
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>於有界 caller token 期間等候合成回覆，沒有額外 worker。</summary>
        public Task WaitAsync(CancellationToken ct)
        {
            (Interlocked.Increment(ref count) == 1 ? First : Second).TrySetResult();
            return Release.Task.WaitAsync(ct);
        }

        /// <summary>釋放未返回的測試等待，不處置 Host 擁有的相依資源。</summary>
        public void Dispose() => Release.TrySetResult();
    }

    /// <summary>單案替身模擬儲存唯一性，限制在本案固定事件，沒有 SDK 所有權或全域狀態。</summary>
    private sealed class Ledger : IQuotaLedgerFactory, IQuotaLedger
    {
        private readonly object gate = new();
        private readonly Dictionary<string, QuotaReservation> held = new(StringComparer.Ordinal);
        private readonly Dictionary<Guid, QuotaSettlement> settled = [];

        /// <summary>已確認的原帳本列集合。</summary>
        public QuotaReservation[] Reservations { get { lock (gate) return held.Values.ToArray(); } }
        /// <summary>已提交的結算結果集合，可注入提交成功但回覆遺失。</summary>
        public QuotaSettlement[] Settlements { get { lock (gate) return settled.Values.ToArray(); } }
        /// <summary>該教會的固定用盡策略。</summary>
        public bool Exhausted { get; init; }
        /// <summary>是否開放行銷廣發進營運核准。</summary>
        public bool AllowMarketingApproval { get; init; }
        /// <summary>在首次結算提交後模擬傳輸故障。</summary>
        public bool LoseSettlementResponse { get; set; }
        /// <summary>注入提交後回覆仍在途的障礙，用於驗證 Host 排空。</summary>
        public SettlementBarrier? Barrier { get; init; }

        /// <summary>借入現有 SDK，不啟另一租約。本替身僅驗產品有提供 SDK。</summary>
        public IQuotaLedger Create(IOrganizationService service)
        {
            Assert.NotNull(service);
            return this;
        }

        /// <summary>此 F5 夾具只執行寫入及原案讀回，若推播誤觸餘額擷取立即使測試失敗。</summary>
        public Task<QuotaChurchBalanceReading?> ReadChurchBalanceFactsAsync(QuotaChurchBalanceQuery query, CancellationToken ct) =>
            throw new InvalidOperationException("F5 推播不得呼叫營運餘額擷取。");


        /// <summary>同事件重播回原列；內容衝突或策略阻擋保持原列。</summary>
        public Task<QuotaReservation> ReserveAsync(QuotaDebit debit, CancellationToken ct)
        {
            lock (gate)
            {
                if (held.TryGetValue(debit.EventKey, out var row))
                    return Task.FromResult(row.Debit == debit ? row
                        : new QuotaReservation(debit, QuotaReservationStatus.Conflict, Guid.Empty, 0));
                if (Exhausted)
                    return Task.FromResult(new QuotaReservation(debit,
                        QuotaLedgerService.Exhausted(debit.Category, AllowMarketingApproval), Guid.Empty, 0));
                row = new QuotaReservation(debit, QuotaReservationStatus.Reserved, Guid.NewGuid(), 202612);
                held.Add(debit.EventKey, row);
                return Task.FromResult(row);
            }
        }

        /// <summary>依原事件唯一保存，並可在已提交時拋出原傳輸故障。</summary>
        public Task SettleAsync(QuotaSettlement settlement, CancellationToken ct)
        {
            Assert.False(ct.IsCancellationRequested);
            lock (gate)
            {
                if (!settled.TryAdd(settlement.Reservation.EntryId, settlement))
                    Assert.Equal(settled[settlement.Reservation.EntryId], settlement);
                if (LoseSettlementResponse)
                {
                    LoseSettlementResponse = false;
                    throw new IOException("synthetic quota response lost");
                }
            }
            return Barrier is null ? Task.CompletedTask : Barrier.WaitAsync(ct);
        }
    }

    /// <summary>以合成 HTTP 結果驗證預扣一定先於送出，回傳由正式 F5 釋放的 response。</summary>
    private sealed class ResponseTransport(PushObservationFixture fixture, Ledger ledger, HttpStatusCode status,
        bool expectDebit = true) : HttpMessageHandler
    {
        /// <summary>當案實際透過真 SDK 或 F5 向替身發出的次數。</summary>
        public int Requests { get; private set; }
        /// <summary>真傳輸路徑已釋放的回應本文數量。</summary>
        public int ResponseDisposals { get; private set; }
        /// <summary>用於測試分辨 Reply 與 F5 路徑的固定網址 path。</summary>
        public string? LastPath { get; private set; }
        /// <summary>在第一批成功後注入另一個 HTTP 結果。</summary>
        public HttpStatusCode? LaterStatus { get; init; }
        /// <summary>付款第一個 HTTP 前應保存的整案點數。</summary>
        public int ExpectedUnits { get; init; } = 1;

        /// <summary>回固定 HTTP 狀態碼與小型本文，不開網路連線。</summary>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            LastPath = request.RequestUri?.AbsolutePath;
            if (LastPath != "/v2/bot/message/reply")
            {
                Assert.NotEmpty(fixture.Correlations());
                var held = ledger.Reservations.Where(row => row.Debit.ChurchId == fixture.Tenant).ToArray();
                if (expectDebit) Assert.Equal(ExpectedUnits, Assert.Single(held).Debit.Units);
                else Assert.Empty(held);
                Assert.DoesNotContain(ledger.Settlements, state => state.Reservation.Debit.ChurchId == fixture.Tenant);
            }
            return Task.FromResult(new HttpResponseMessage(Requests > 1 ? LaterStatus ?? status : status)
                { Content = new TrackedContent(() => ResponseDisposals++) });
        }
    }

    /// <summary>合成回應本文由真 F5 或 SDK 的當次回應 owner 釋放。此物件不擁有其他資源。</summary>
    private sealed class TrackedContent(Action onDispose) : StringContent("{}")
    {
        /// <summary>記錄回應 owner 實際呼叫 Dispose，再完成原本釋放。</summary>
        protected override void Dispose(bool disposing)
        {
            if (disposing) onDispose();
            base.Dispose(disposing);
        }
    }
}
