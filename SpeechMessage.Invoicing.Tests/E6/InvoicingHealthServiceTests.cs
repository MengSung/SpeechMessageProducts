/*
檔案整體說明
目的與定位：驗證 E6 健康服務依已驗證賣方量測及明確門檻產生一致的後台燈號。
主要功能與流程：使用具可變假時鐘的 TimeProvider 與計數式讀取儲存替身，逐一測量期限、數量及字軌跨越門檻前後的結果，並注入不合理的 SQL 量測與取消。
使用邊界與維護：測試不連接財政部、正式平台或真實資料庫；store 替身只回傳合成 seller 資料，沒有買受人或秘密。每項斷言保護明確門檻、UTC 時鐘使用、負數拒絕與 caller cancellation 傳遞；替身不擁有外部資源，測試沒有背景工作或需 drain 的長生命週期。
*/
using SpeechMessage.Invoicing.Abstractions;
using SpeechMessage.Invoicing.Models;
using SpeechMessage.Invoicing.Services;
using FluentAssertions;
using Xunit;

namespace SpeechMessage.Invoicing.Tests.E6;

/// <summary>健康摘要必須由同賣方讀取結果與注入時間計算，不能依賴系統實際時間或猜測門檻。</summary>
public sealed class InvoicingHealthServiceTests
{
    /// <summary>逐項驗證待存證期限、未知／拒絕量、字軌及到期時間切過明確紅黃界線。</summary>
    [Fact]
    public async Task Health_Lights_FromFakeClock()
    {
        var now = new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);
        var time = new MutableTimeProvider(now);
        var store = new StubInvoiceReadStore
        {
            Counts = new InvoiceHealthCounts(1, now.AddHours(30), 1, 1, 11,
                now.AddDays(10), now.AddDays(10))
        };
        var service = new InvoicingHealthService(store, time, Thresholds());
        var scope = Scope();

        (await service.GetAsync(scope)).Overall.Should().Be(InvoicingHealthLight.Green);
        time.Set(now.AddHours(6));
        (await service.GetAsync(scope)).Overall.Should().Be(InvoicingHealthLight.Yellow);
        time.Set(now.AddHours(24));
        (await service.GetAsync(scope)).Overall.Should().Be(InvoicingHealthLight.Red);

        store.Counts = store.Counts with
        {
            PendingDepositCount = 0,
            NextDepositDueAtUtc = null,
            UnknownCount = 3,
            NeedsFixCount = 3,
            TrackNumbersRemaining = 6,
            CredentialExpiresAtUtc = now.AddDays(3),
            VoidCutoffAtUtc = now.AddDays(3)
        };
        time.Set(now);
        (await service.GetAsync(scope)).Overall.Should().Be(InvoicingHealthLight.Yellow);
        store.Counts = store.Counts with { UnknownCount = 5 };
        (await service.GetAsync(scope)).Overall.Should().Be(InvoicingHealthLight.Red);
    }

    /// <summary>若儲存端違反非負量測契約，服務拒絕發布燈號而非將損壞值顯示為健康。</summary>
    [Fact]
    public async Task Health_NegativeCount_FailsClosed()
    {
        var store = new StubInvoiceReadStore { Counts = new InvoiceHealthCounts(0, null, -1, 0, 1, null, null) };
        var service = new InvoicingHealthService(store, new MutableTimeProvider(DateTimeOffset.UtcNow), Thresholds());

        var action = () => service.GetAsync(Scope());

        await action.Should().ThrowAsync<InvalidOperationException>();
    }

    /// <summary>caller 取消必須傳到 read store 並原樣中止，不得轉成空健康摘要。</summary>
    [Fact]
    public async Task Health_CallerCancellation_IsPropagated()
    {
        using var source = new CancellationTokenSource();
        source.Cancel();
        var store = new StubInvoiceReadStore { Counts = new InvoiceHealthCounts(0, null, 0, 0, 1, null, null) };
        var service = new InvoicingHealthService(store, new MutableTimeProvider(DateTimeOffset.UtcNow), Thresholds());

        var action = () => service.GetAsync(Scope(), source.Token);

        await action.Should().ThrowAsync<OperationCanceledException>();
        store.Calls.Should().Be(0);
    }

    /// <summary>門檻缺值、倒置或無效時直接拒絕，避免靜默採用未核定預設。</summary>
    [Fact]
    public async Task Health_InvalidThresholds_FailClosed()
    {
        var invalid = Thresholds() with { UnknownRedAt = 1 };
        var store = new StubInvoiceReadStore { Counts = new InvoiceHealthCounts(0, null, 0, 0, 1, null, null) };
        var service = new InvoicingHealthService(store, new MutableTimeProvider(DateTimeOffset.UtcNow), invalid);

        var action = () => service.GetAsync(Scope());

        await action.Should().ThrowAsync<ArgumentOutOfRangeException>();
        store.Calls.Should().Be(0);
    }

    /// <summary>使用可控制 UTC 時間的最小測試 owner，不建立真實計時器或持久狀態。</summary>
    private sealed class MutableTimeProvider(DateTimeOffset current) : TimeProvider
    {
        private DateTimeOffset current = current;

        public override DateTimeOffset GetUtcNow() => current;

        public void Set(DateTimeOffset value) => current = value;
    }

    /// <summary>只捕捉服務本次呼叫與合成計數，模擬完整契約中的 read-store 聚合讀取。</summary>
    private sealed class StubInvoiceReadStore : IInvoiceReadStore
    {
        public InvoiceHealthCounts Counts { get; set; } = new(0, null, 0, 0, 0, null, null);
        public int Calls { get; private set; }

        public Task<InvoiceHealthCounts> GetHealthCountsAsync(SellerScope scope,
            CancellationToken cancellationToken)
        {
            Calls++;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Counts);
        }

        public Task<InvoicePage> ListInvoicesAsync(SellerScope scope, InvoiceQuery query,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<InvoiceTimelineEvidence>> GetTimelineEvidenceAsync(SellerScope scope, Guid invoiceId,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<PendingWorkPage> ListPendingWorkAsync(SellerScope scope, PendingWorkQuery query,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    /// <summary>測試明確注入的門檻；值是離線案例條件，不是產品預設。</summary>
    private static InvoicingHealthThresholds Thresholds() => new(
        UnknownYellowAt: 3, UnknownRedAt: 5,
        NeedsFixYellowAt: 3, NeedsFixRedAt: 5,
        TrackYellowAt: 10, TrackRedAt: 5,
        CredentialYellowBefore: TimeSpan.FromDays(7), CredentialRedBefore: TimeSpan.FromDays(2),
        VoidCutoffYellowBefore: TimeSpan.FromDays(7), VoidCutoffRedBefore: TimeSpan.FromDays(2));

    /// <summary>只用本機合成值表示已驗證平台賣方，沒有連線或秘密。</summary>
    private static SellerScope Scope() => new(Guid.NewGuid(), "TestProduct", SellerKind.Platform, null);
}
