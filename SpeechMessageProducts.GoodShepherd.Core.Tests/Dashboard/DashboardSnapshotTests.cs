/*
檔案整體說明
目的與定位：G4-4 聚合測試保護兩個數字的資料範圍、正式來源身份、權威資料端版本及完整快照發布。
主要功能與流程：使用本案合成名額及剩餘點數，檢查正確加總、重複身份、其他組織、過期、不完整、未驗資料端及整數溢位。
使用邊界與維護：合成來源與輸出只由測試方法擁有，未觸發例外以前不開 D365、SQL 或 LINE。
測試以正式快照的兩數及發布次數為斷言，讀取後的取消訊號由 using 釋放，不啟動外部程序。
*/
using SpeechMessageProducts.GoodShepherd.Core.Dashboard;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Dashboard;

/// <summary>驗證營運快照只能從完整同範圍來源彙整，錯誤不發布或覆蓋良好快照。</summary>
public sealed class DashboardSnapshotTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 6, 30, 0, TimeSpan.Zero);

    /// <summary>名額及剩餘點數按各自正式記錄加總，同數值而異主鍵仍保留。</summary>
    [Fact]
    public async Task Dashboard_NumbersMatchSource()
    {
        var scope = Scope();
        var batch = Healthy(scope);
        var port = new Port(batch);
        await new DashboardSnapshotJob(port).RunAsync(scope, Now, CancellationToken.None);
        var snapshot = Assert.Single(port.Published);
        Assert.Equal(8, snapshot.AvailableSlots);
        Assert.Equal(715, snapshot.RemainingMessageQuota);
        Assert.Equal(scope, snapshot.Scope);
        Assert.Equal(batch.DataBindingId, snapshot.DataBindingId);
        Assert.Equal(batch.Generation, snapshot.Generation);
        Assert.Equal(batch.CapturedAtUtc, snapshot.CapturedAtUtc);
    }

    /// <summary>重複正式鍵不能去重，遇外平台、截斷、未驗資料端、溢位、過期或未來值全批拒絕。</summary>
    [Theory]
    [InlineData("duplicate")]
    [InlineData("foreign")]
    [InlineData("incomplete")]
    [InlineData("unbound")]
    [InlineData("cannot-display")]
    [InlineData("overflow")]
    [InlineData("old")]
    [InlineData("future")]
    public async Task InvalidSourcesNeverPublish(string failure)
    {
        var scope = Scope();
        var batch = Healthy(scope);
        batch = failure switch
        {
            "duplicate" => batch with { Slots = [batch.Slots[0], batch.Slots[0]] },
            "foreign" => batch with { Quotas = [batch.Quotas[0] with { Scope = Scope() }] },
            "incomplete" => batch with { IsComplete = false },
            "unbound" => batch with { DataBindingId = Guid.Empty },
            "cannot-display" => batch with { Slots = [batch.Slots[0] with { Count = DashboardSnapshotJob.MaximumDisplayCount + 1 }] },
            "overflow" => batch with { Quotas = [batch.Quotas[0] with { Count = long.MaxValue }, batch.Quotas[1]] },
            "old" => batch with { CapturedAtUtc = Now.AddHours(-27) },
            "future" => batch with { CapturedAtUtc = Now.AddMinutes(1) },
            _ => throw new InvalidOperationException("Unknown synthetic fault.")
        };
        var port = new Port(batch);
        if (failure == "overflow")
            await Assert.ThrowsAsync<OverflowException>(() => new DashboardSnapshotJob(port).RunAsync(scope, Now, CancellationToken.None));
        else
            await Assert.ThrowsAsync<InvalidOperationException>(() => new DashboardSnapshotJob(port).RunAsync(scope, Now, CancellationToken.None));
        Assert.Empty(port.Published);
    }

    /// <summary>來源讀回後若工作已取消，不發布任何快照。</summary>
    [Fact]
    public async Task CancellationBetweenReadAndPublishDoesNotPublish()
    {
        using var stop = new CancellationTokenSource();
        var scope = Scope();
        var port = new Port(Healthy(scope)) { OnRead = stop.Cancel };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new DashboardSnapshotJob(port)
            .RunAsync(scope, Now, stop.Token));
        Assert.Empty(port.Published);
    }

    /// <summary>配置獨立組織及平台帳戶，錯範圍案例不可沿用正常會話值。</summary>
    private static DashboardScope Scope() => new("GoodShepherd2", Guid.NewGuid(), Guid.NewGuid());

    /// <summary>兩份有完整正式主鍵及獨立計數的合成來源。</summary>
    private static DashboardSourceBatch Healthy(DashboardScope scope) => new(scope, Guid.NewGuid(), 41, Now.AddHours(-1), true,
        [new(Guid.NewGuid(), scope, 4), new(Guid.NewGuid(), scope, 4)],
        [new(Guid.NewGuid(), scope, 600), new(Guid.NewGuid(), scope, 115)]);

    /// <summary>單案讀資料與記發布的替身，沒有外部資源所有權、持久化或背景工作。</summary>
    private sealed class Port(DashboardSourceBatch batch) : IDashboardDataAuthority
    {
        /// <summary>供測試斷言實際送往寫入埠的完整不可變投影。</summary>
        public List<DashboardSnapshot> Published { get; } = [];

        /// <summary>在資料讀取末尾注入 caller 取消。</summary>
        public Action? OnRead { get; init; }

        /// <summary>回單案純資料，調用 on read 以驗證正常發布前取消。</summary>
        public Task<DashboardSourceBatch> ReadSourcesAsync(DashboardScope scope, CancellationToken ct)
        {
            OnRead?.Invoke();
            return Task.FromResult(batch);
        }

        /// <summary>這些 Core 案例不執行 HTTP 查閱。</summary>
        public Task<DashboardSnapshotReadback?> ReadLatestAsync(DashboardScope scope, CancellationToken ct) =>
            throw new InvalidOperationException("Unexpected synthetic snapshot query.");

        /// <summary>記一次完整發布，不在此方法實作真資料庫 CAS。</summary>
        public Task PublishAsync(DashboardSnapshot snapshot, CancellationToken ct)
        {
            Published.Add(snapshot);
            return Task.CompletedTask;
        }
    }
}
