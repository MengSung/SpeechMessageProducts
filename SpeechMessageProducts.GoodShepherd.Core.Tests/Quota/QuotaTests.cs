/*
檔案整體說明
目的與定位：本檔保護 G4-3 方案額度的門檻、整月對帳和快照寫入契約。
主要功能與流程：以純值門檻跳躍、已送門檻、LINE 用量零值及恰好 3％ 搭配合成對帳埠。
斷言扣帳基準與門檻計算、來源日期及範圍比對、單次完整寫入與取消時零寫。
使用邊界與維護：每案獨占合成輸入及埠，沒有 SDK、網路或背景作業；取消 owner 由測試 using 釋放。
測試證明離線規則及純值交接，LINE 用量 API 與檢視表讀回由實機另驗。
*/
using SpeechMessageProducts.GoodShepherd.Core.Quota;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Quota;

/// <summary>使用獨立合成數值確認有界且精確的月額度運算。</summary>
public sealed class QuotaTests
{
    /// <summary>從 69％ 跳到 91％ 交兩筆；已送門檻即使短暫下降仍不重送。</summary>
    [Fact]
    public void Quota_Threshold70And90_Notified()
    {
        var notices = QuotaThresholdNotifier.Pending(91, 100, QuotaThreshold.None);
        Assert.Equal(QuotaThreshold.Seventy | QuotaThreshold.Ninety, notices);
        Assert.Equal(QuotaThreshold.Seventy, QuotaThresholdNotifier.Pending(70, 100, QuotaThreshold.None));
        Assert.Equal(QuotaThreshold.Ninety, QuotaThresholdNotifier.Pending(90, 100, QuotaThreshold.Seventy));
        Assert.Equal(QuotaThreshold.None, QuotaThresholdNotifier.Pending(95, 100, notices));
        Assert.Equal(QuotaThreshold.None, QuotaThresholdNotifier.Pending(69, 100, QuotaThreshold.None));
        Assert.Equal(QuotaThreshold.Seventy | QuotaThreshold.Ninety,
            QuotaThresholdNotifier.Pending(long.MaxValue, long.MaxValue, QuotaThreshold.None));
    }

    /// <summary>規格明定嚴格大於 3％；平台零量時只有帳本也為零才相符。</summary>
    [Theory]
    [InlineData(97, 100, false)]
    [InlineData(103, 100, false)]
    [InlineData(96, 100, true)]
    [InlineData(104, 100, true)]
    [InlineData(0, 0, false)]
    [InlineData(1, 0, true)]
    [InlineData(long.MaxValue, long.MaxValue, false)]
    public async Task Quota_ReconcileDiffOver3Percent_Alert(long accounted, long provider, bool expected)
    {
        var scope = NewScope();
        var port = new ReconcilePort(scope, accounted, provider);
        await new QuotaReconcileJob(port).RunAsync(scope, CancellationToken.None);
        var result = Assert.Single(port.Snapshots);
        Assert.Equal(scope, result.Scope);
        Assert.Equal(expected, result.NeedsAlert);
        Assert.Equal(accounted, result.AccountedMessages);
        Assert.Equal(provider, result.ProviderMessages);
    }

    /// <summary>同一天但回傳另一正式 Channel 的測量不發出差異快照或寫入告警。</summary>
    [Fact]
    public async Task Reconciliation_PreservesChannelBoundary()
    {
        var scope = NewScope();
        var port = new ReconcilePort(scope with { ChannelKey = "2012804958" }, 0, 0);
        await Assert.ThrowsAsync<InvalidOperationException>(() => new QuotaReconcileJob(port).RunAsync(scope, CancellationToken.None));
        Assert.Empty(port.Snapshots);
    }

    /// <summary>讀回後才收到取消時不發布新的資料庫快照。</summary>
    [Fact]
    public async Task Reconciliation_CancellationAfterReadDoesNotPublish()
    {
        using var caller = new CancellationTokenSource();
        var scope = NewScope();
        var port = new ReconcilePort(scope, 1, 2) { OnRead = caller.Cancel };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new QuotaReconcileJob(port).RunAsync(scope, caller.Token));
        Assert.Empty(port.Snapshots);
    }

    /// <summary>建立固定、獨立的合成月度用量觀察目標。</summary>
    private static QuotaChannelDay NewScope() => new(Guid.NewGuid(), "GoodShepherd2", "2012804957", 20261206);

    /// <summary>合成原始讀取與發布收據由當次測試擁有。無共享集合、外部 client 或清理工作。</summary>
    private sealed class ReconcilePort(QuotaChannelDay scope, long accounted, long provider) : IQuotaReconcilePort
    {
        /// <summary>受測服務的單次快照發布，只在測試作用域內可見。</summary>
        public List<QuotaUsageSnapshot> Snapshots { get; } = [];

        /// <summary>在完成當次讀取時注入 caller 取消。</summary>
        public Action? OnRead { get; set; }

        /// <summary>回固定測量投影，可注入另一 Channel 及取消。</summary>
        public Task<QuotaUsageReading> ReadAsync(QuotaChannelDay target, CancellationToken ct)
        {
            OnRead?.Invoke();
            return Task.FromResult(new QuotaUsageReading(scope, accounted, provider));
        }

        /// <summary>純測試發布接縫，對錯誤受測服務也實際收集寫入。</summary>
        public Task PublishAsync(QuotaUsageSnapshot snapshot, CancellationToken ct)
        {
            Snapshots.Add(snapshot);
            return Task.CompletedTask;
        }
    }
}
