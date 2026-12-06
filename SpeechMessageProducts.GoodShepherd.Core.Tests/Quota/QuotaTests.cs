/*
檔案整體說明
目的與定位：本檔保護 G4-3 方案額度的門檻、整月對帳、快照寫入與同源教會餘額契約。
主要功能與流程：以純值門檻跳躍、已送門檻、LINE 用量零值及恰好 3％ 搭配合成對帳埠。
以同一合成帳本核對甲乙教會及台北跨月、淨結算與未結算點數各計一次。注入缺列、錯版本、取消及逾時，斷言不以 Channel 用量後備。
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

    /// <summary>同一批次的兩教會各取本身淨結算與保留點數。台北換月時，同一午夜前後各使用原月份。</summary>
    [Fact]
    public async Task ChurchBalances_UseExactChurchAndTaipeiMonthFromTheSameLedger()
    {
        var churchA = BalanceQuery();
        var churchB = churchA with { ChurchId = Guid.NewGuid() };
        var beforeMidnight = churchA with { Month = 202612, CutoffUtc = churchA.CutoffUtc.AddSeconds(-1) };
        var rowA = BalanceReading(churchA);
        var rowB = BalanceReading(churchB) with { EffectiveAllowance = 300, SettledUnits = 75, ReservedUnits = 30 };
        var previousMonth = BalanceReading(beforeMidnight) with { SettledUnits = 70, ReservedUnits = 30 };
        var rows = new Dictionary<QuotaChurchBalanceQuery, QuotaChurchBalanceReading>
        {
            [churchA] = rowA,
            [churchB] = rowB,
            [beforeMidnight] = previousMonth
        };
        var ledger = new BalanceLedger(query => rows[query]);
        var service = new QuotaLedgerService(ledger);

        var balanceA = await service.ReadChurchBalanceAsync(churchA, CancellationToken.None);
        var balanceB = await service.ReadChurchBalanceAsync(churchB, CancellationToken.None);
        var oldBalance = await service.ReadChurchBalanceAsync(beforeMidnight, CancellationToken.None);
        Assert.Equal(new QuotaChurchBalance(churchA, rowA.QuotaMonthId, 49), balanceA);
        Assert.Equal(new QuotaChurchBalance(churchB, rowB.QuotaMonthId, 195), balanceB);
        Assert.Equal(new QuotaChurchBalance(beforeMidnight, previousMonth.QuotaMonthId, 0), oldBalance);
        Assert.Equal(3, ledger.Reads);
        Assert.Equal(0, ledger.ChannelReads);
    }

    /// <summary>有效額度降低或兩筆 long 用量無法加總時，已證實的零餘額仍可正確發布。</summary>
    [Fact]
    public async Task ChurchBalance_UsesBoundedSubtractionForConfirmedExhaustion()
    {
        var query = BalanceQuery();
        var reading = BalanceReading(query) with
        {
            EffectiveAllowance = long.MaxValue,
            SettledUnits = long.MaxValue,
            ReservedUnits = long.MaxValue
        };
        var ledger = new BalanceLedger(_ => reading);
        var balance = await new QuotaLedgerService(ledger).ReadChurchBalanceAsync(query, CancellationToken.None);
        Assert.Equal(new QuotaChurchBalance(query, reading.QuotaMonthId, 0), balance);
        Assert.Equal(0, ledger.ChannelReads);
    }

    /// <summary>同一帳本缺資料仍待查，既有 Channel 對帳用量不可填補，也不可將缺資料發布為零。</summary>
    [Fact]
    public async Task ChurchBalance_UnknownDoesNotFallBackToChannelUsage()
    {
        var ledger = new BalanceLedger(_ => null);
        var balance = await new QuotaLedgerService(ledger).ReadChurchBalanceAsync(BalanceQuery(), CancellationToken.None);
        Assert.Null(balance);
        Assert.Equal(1, ledger.Reads);
        Assert.Equal(0, ledger.ChannelReads);
    }

    /// <summary>異組織、異產品、異教會、異月或不一致的版本、時間、列還原均拒絕，避免將他區或其他取樣的餘額發布。</summary>
    [Theory]
    [InlineData("organization")]
    [InlineData("product")]
    [InlineData("church")]
    [InlineData("month")]
    [InlineData("binding")]
    [InlineData("cutoff")]
    [InlineData("offset")]
    [InlineData("missing-row")]
    [InlineData("negative-allowance")]
    [InlineData("negative-settled")]
    [InlineData("negative-reserved")]
    public async Task ChurchBalance_RejectsUnverifiedReadback(string mismatch)
    {
        var query = BalanceQuery();
        var healthy = BalanceReading(query);
        var observed = mismatch switch
        {
            "organization" => healthy with { Query = query with { OrganizationId = Guid.NewGuid() } },
            "product" => healthy with { Query = query with { Product = "GoodButler" } },
            "church" => healthy with { Query = query with { ChurchId = Guid.NewGuid() } },
            "month" => healthy with { Query = query with { Month = 202612 } },
            "binding" => healthy with { Query = query with { DataBindingId = Guid.NewGuid() } },
            "cutoff" => healthy with { Query = query with { CutoffUtc = query.CutoffUtc.AddMinutes(5) } },
            "offset" => healthy with { Query = query with { CutoffUtc = query.CutoffUtc.ToOffset(TimeSpan.FromHours(8)) } },
            "missing-row" => healthy with { QuotaMonthId = Guid.Empty },
            "negative-allowance" => healthy with { EffectiveAllowance = -1 },
            "negative-settled" => healthy with { SettledUnits = -1 },
            "negative-reserved" => healthy with { ReservedUnits = -1 },
            _ => throw new InvalidOperationException("未設定這項合成故障。")
        };
        var ledger = new BalanceLedger(_ => observed);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new QuotaLedgerService(ledger).ReadChurchBalanceAsync(query, CancellationToken.None));
        Assert.Equal(1, ledger.Reads);
        Assert.Equal(0, ledger.ChannelReads);
    }

    /// <summary>缺少教會、資料端版本、UTC 形式或月份不吻合時，在借用帳本之前拒絕。</summary>
    [Theory]
    [InlineData("missing-church")]
    [InlineData("missing-binding")]
    [InlineData("not-utc")]
    [InlineData("wrong-taipei-month")]
    public async Task ChurchBalance_RejectsInvalidQueryBeforeReading(string fault)
    {
        var query = BalanceQuery();
        var invalid = fault switch
        {
            "missing-church" => query with { ChurchId = Guid.Empty },
            "missing-binding" => query with { DataBindingId = Guid.Empty },
            "not-utc" => query with { CutoffUtc = query.CutoffUtc.ToOffset(TimeSpan.FromHours(8)) },
            "wrong-taipei-month" => query with { Month = 202612 },
            _ => throw new InvalidOperationException("未設定這項合成故障。")
        };
        var ledger = new BalanceLedger(value => BalanceReading(value));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            new QuotaLedgerService(ledger).ReadChurchBalanceAsync(invalid, CancellationToken.None));
        Assert.Equal(0, ledger.Reads);
        Assert.Equal(0, ledger.ChannelReads);
    }

    /// <summary>資料端已排空才返回時，晚來的取消不得發布數字；同源傳輸故障維持原例外及零退回查詢。</summary>
    [Fact]
    public async Task ChurchBalance_CancellationAndSourceFaultDoNotPublishNumbers()
    {
        using var stop = new CancellationTokenSource();
        var ledger = new BalanceLedger(query =>
        {
            stop.Cancel();
            return BalanceReading(query);
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new QuotaLedgerService(ledger).ReadChurchBalanceAsync(BalanceQuery(), stop.Token));
        Assert.Equal(1, ledger.Reads);
        Assert.Equal(0, ledger.ChannelReads);

        var failure = new TimeoutException("合成帳本逾時。");
        var unavailable = new BalanceLedger(_ => throw failure);
        var result = await Assert.ThrowsAsync<TimeoutException>(() =>
            new QuotaLedgerService(unavailable).ReadChurchBalanceAsync(BalanceQuery(), CancellationToken.None));
        Assert.Same(failure, result);
        Assert.Equal(1, unavailable.Reads);
        Assert.Equal(0, unavailable.ChannelReads);
    }

    /// <summary>以 UTC 仍在月底而台北已跨月的邊界做固定查詢，避免 UTC 月悄悄取代台北月。</summary>
    private static QuotaChurchBalanceQuery BalanceQuery() => new(Guid.NewGuid(), "GoodShepherd2", Guid.NewGuid(),
        202701, Guid.NewGuid(), new DateTimeOffset(2026, 12, 31, 16, 0, 0, TimeSpan.Zero));

    /// <summary>合成已讀回的唯一月列、有效額度、淨結算與尚未釋放的點數。</summary>
    private static QuotaChurchBalanceReading BalanceReading(QuotaChurchBalanceQuery query) =>
        new(query, Guid.NewGuid(), 100, 40, 11);

    /// <summary>當案共用的合成資料端，同時備有 Channel 用量，藉此證明餘額路徑未使用該來源。</summary>
    private sealed class BalanceLedger(Func<QuotaChurchBalanceQuery, QuotaChurchBalanceReading?> read)
        : IQuotaLedger, IQuotaReconcilePort
    {
        /// <summary>受限教會餘額實際到達帳本的次數。</summary>
        internal int Reads { get; private set; }

        /// <summary>既有 Channel 月累計對帳的讀取數，教會餘額路徑須保持零。</summary>
        internal int ChannelReads { get; private set; }

        /// <summary>讀合成已驗帳本讀回，沿原方法提供取消或資料錯誤。</summary>
        public Task<QuotaChurchBalanceReading?> ReadChurchBalanceFactsAsync(QuotaChurchBalanceQuery query, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Reads++;
            return Task.FromResult(read(query));
        }

        /// <summary>提供獨立的 Channel 用量以凸顯與教會餘額無法相互推算。</summary>
        public Task<QuotaUsageReading> ReadAsync(QuotaChannelDay scope, CancellationToken ct)
        {
            ChannelReads++;
            return Task.FromResult(new QuotaUsageReading(scope, 7500, 7600));
        }

        /// <summary>教會餘額查詢在任何條件下都不發起預扣。</summary>
        public Task<QuotaReservation> ReserveAsync(QuotaDebit debit, CancellationToken ct) =>
            throw new InvalidOperationException("唯讀額度查詢不能預扣。");

        /// <summary>教會餘額查詢在任何條件下都不發起結算。</summary>
        public Task SettleAsync(QuotaSettlement settlement, CancellationToken ct) =>
            throw new InvalidOperationException("唯讀額度查詢不能結算。");

        /// <summary>教會餘額查詢在任何條件下都不寫 Channel 對帳資料。</summary>
        public Task PublishAsync(QuotaUsageSnapshot snapshot, CancellationToken ct) =>
            throw new InvalidOperationException("唯讀額度查詢不能發布 Channel 快照。");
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
