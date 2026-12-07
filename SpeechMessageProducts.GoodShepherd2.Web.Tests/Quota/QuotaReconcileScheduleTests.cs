/*
檔案整體說明
目的與定位：驗證 G4-3 每日對帳接到正式 F4 處理器時的固定組織、台北日及 F3 Channel 名冊契約。
主要功能與流程：以真處理器、真對帳規則及合成時鐘／目錄／帳本，核對跨日、同日重播、
可服務狀態、重複鍵、異組織和取消。合成回放用同日鍵驗快照一致，不能視為正式資料庫原子寫入。
使用邊界與維護：各案例獨立持有替身與目錄租約，斷言先歸還租約才進對帳端。
沒有真 SQL、LINE、CRM 或持久排程，不保留憑證、背景工作或跨測試狀態。
*/
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Moq;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Quota;
using SpeechMessageProducts.GoodShepherd2.Web.Quota;
using ToolUtilityNameSpace.Channels;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Quota;

/// <summary>用具名工作執行同一台北日及已驗證目錄；範圍錯誤在借用資料前拒絕。</summary>
public sealed class QuotaReconcileScheduleTests
{
    /// <summary>當兩次屬同一台北日，只有營運中與已滿的 Channel 重放同一鍵。目錄先回收才讀帳本。</summary>
    [Fact]
    public async Task Quota_DailyScheduleUsesOneTaipeiDayAndReturnsDirectoryLease()
    {
        var fixture = new Fixture();
        fixture.Rows = [Row("10001"), Row("10002", DirectoryChannelStatus.Full), Row("10003", DirectoryChannelStatus.Disabled)];
        await fixture.Job.ExecuteAsync(fixture.Scope, "{}", default);
        await fixture.Job.ExecuteAsync(fixture.Scope, "{}", default);

        Assert.Equal(2, fixture.ClosedLeases);
        Assert.Collection(fixture.Snapshots, first => Assert.Equal("10001", first.Scope.ChannelKey),
            second => Assert.Equal("10002", second.Scope.ChannelKey));
        Assert.All(fixture.Snapshots, snapshot =>
        {
            Assert.Equal(20261208, snapshot.Scope.TaipeiDay);
            Assert.Equal(fixture.Scope.OrganizationId, snapshot.Scope.OrganizationId);
            Assert.True(snapshot.NeedsAlert);
        });
    }

    /// <summary>第二列有重複鍵或產品漂移時，即使第一列合法，本輪仍需零對帳及釋放唯一目錄租約。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Quota_DuplicateOrForeignDirectoryRefusesWholeBatch(bool duplicate)
    {
        var fixture = new Fixture();
        fixture.Rows = [Row("10001"), duplicate ? Row("10001") : Row("10002", product: "OtherProduct")];
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Job.ExecuteAsync(fixture.Scope, "{}", default));
        Assert.Equal(1, fixture.ClosedLeases);
        Assert.Empty(fixture.Snapshots);
    }

    /// <summary>別部署、擅附教會與 payload 均拒絕；正常取消也在借用目錄前結束。</summary>
    [Fact]
    public async Task Quota_ForeignScopeAndCancellationNeverAcquireDirectory()
    {
        var fixture = new Fixture();
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Job.ExecuteAsync(
            fixture.Scope with { OrganizationId = Guid.NewGuid() }, "{}", default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Job.ExecuteAsync(
            fixture.Scope with { TenantId = Guid.NewGuid() }, "{}", default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Job.ExecuteAsync(fixture.Scope, "[]", default));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Job.ExecuteAsync(fixture.Scope, "{}", cancelled.Token));
        Assert.Equal(0, fixture.OpenedLeases);
    }

    /// <summary>目錄查詢和歸還同時失敗時保留兩個原例外，且不使用任何快照結果。</summary>
    [Fact]
    public async Task Quota_DirectoryReadAndReleaseFailuresKeepBothOriginalExceptions()
    {
        var fixture = new Fixture
        {
            ReadFailure = new IOException("synthetic-directory-read"),
            ReleaseFailure = new InvalidOperationException("synthetic-directory-release")
        };
        var failure = await Assert.ThrowsAsync<AggregateException>(() => fixture.Job.ExecuteAsync(fixture.Scope, "{}", default));
        Assert.Collection(failure.InnerExceptions, first => Assert.Same(fixture.ReadFailure, first),
            second => Assert.Same(fixture.ReleaseFailure, second));
        Assert.Equal(1, fixture.ClosedLeases);
        Assert.Empty(fixture.Snapshots);
    }

    /// <summary>以真註冊描述子驗開關預設關閉，明確啟用但缺權威來源時啟動拒絕。</summary>
    [Fact]
    public void Quota_DailyScheduleNeedsAuthoritativePorts()
    {
        var builder = WebApplication.CreateBuilder();
        try
        {
            builder.Configuration["Quota:ReconcileEnabled"] = "false";
            QuotaReconcileSchedule.Add(builder);
            Assert.DoesNotContain(builder.Services, descriptor => descriptor.ServiceType == typeof(IScheduledJobHandler));
            builder.Configuration["Quota:ReconcileEnabled"] = "true";
            Assert.Throws<InvalidOperationException>(() => QuotaReconcileSchedule.Add(builder));
        }
        finally
        {
            ((IDisposable)builder.Configuration).Dispose();
        }
    }

    /// <summary>建立合成但完整的正式組合，驗啟動兩次使用同一組織鍵與空內容，組織漂移在 F4 呼叫前被拒絕。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Quota_RegistrationPreservesStableRecurringKey(bool matchingOrganization)
    {
        var builder = WebApplication.CreateBuilder();
        var org = Guid.NewGuid();
        var options = new SchedulingOptions("GoodShepherd2", org,
            "Data Source=(localdb)\\MSSQLLocalDB;Initial Catalog=Gs2OfflineFixture;Integrated Security=true;Encrypt=true;TrustServerCertificate=false");
        var directory = new Mock<IChannelDirectorySource>(MockBehavior.Strict);
        directory.SetupGet(value => value.Product).Returns(options.Product);
        directory.SetupGet(value => value.OrganizationId).Returns(matchingOrganization ? org : Guid.NewGuid());
        var scheduler = new Mock<IJobScheduler>(MockBehavior.Strict);
        var key = new JobKey(options.Product, "quota-reconcile", $"daily-{org:N}");
        var scope = new JobScope(options.Product, org, null);
        scheduler.Setup(value => value.ScheduleRecurringAsync(key, "30 3 * * *", "Asia/Taipei", scope, "{}", default))
            .Returns(Task.CompletedTask);
        await using var diagnostics = new ExceptionDiagnostics(Path.GetTempPath(), outputOptions: new(false, false));

        try
        {
            builder.Configuration["Quota:ReconcileEnabled"] = "true";
            builder.Services.AddSingleton(options);
            builder.Services.AddSingleton(directory.Object);
            builder.Services.AddSingleton(scheduler.Object);
            builder.Services.AddSingleton(Mock.Of<IChurchClock>());
            builder.Services.AddSingleton(diagnostics);
            builder.Services.AddScoped<IQuotaReconcilePort>(_ => throw new InvalidOperationException("Startup must not resolve the ledger."));
            QuotaReconcileSchedule.Add(builder);
            Assert.Throws<InvalidOperationException>(() => QuotaReconcileSchedule.Add(builder));
            await using var services = builder.Services.BuildServiceProvider();
            var registration = Assert.Single(services.GetServices<IHostedService>());
            if (matchingOrganization)
            {
                await registration.StartAsync(default);
                await registration.StartAsync(default);
                scheduler.Verify(value => value.ScheduleRecurringAsync(key, "30 3 * * *", "Asia/Taipei", scope, "{}", default),
                    Times.Exactly(2));
            }
            else
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() => registration.StartAsync(default));
                scheduler.VerifyNoOtherCalls();
            }
            await registration.StopAsync(default);
            directory.Verify(value => value.OpenAsync(It.IsAny<CancellationToken>()), Times.Never);
        }
        finally
        {
            ((IDisposable)builder.Configuration).Dispose();
        }
    }

    /// <summary>建立合成 Channel 中繼資料；個案獨立的正式主鍵、名稱鍵及狀態用於拒絕測試。</summary>
    private static ChannelDirectoryRecord Row(string key, DirectoryChannelStatus status = DirectoryChannelStatus.Operating,
        string product = "GoodShepherd2") => new(Guid.NewGuid(), product, key, status, "1",
        new DateTime(2026, 12, 7, 16, 0, 0, DateTimeKind.Utc));

    /// <summary>每案獨有的合成目錄與對帳端。來源借用及歸還即時完成，寫入保留同鍵且不啟動實機。</summary>
    private sealed class Fixture : IQuotaReconcilePort
    {
        /// <summary>本案合成讀取故障，測試不得將故障降級為空目錄。</summary>
        internal Exception? ReadFailure { get; init; }

        /// <summary>本案合成租約歸還故障，仍須保留讀取故障。</summary>
        internal Exception? ReleaseFailure { get; init; }

        /// <summary>只保存本案例資料，不持有 token 或共享目錄快照。</summary>
        internal ChannelDirectoryRecord[] Rows { get; set; } = [];

        /// <summary>僅用於驗 scope 拒絕沒有借用資料來源。</summary>
        internal int OpenedLeases { get; private set; }

        /// <summary>在對帳端執行時須與取得數相符。</summary>
        internal int ClosedLeases { get; private set; }

        /// <summary>模擬正式快照的同日鍵，輸出只用於本案例斷言。</summary>
        internal List<QuotaUsageSnapshot> Snapshots { get; } = [];

        /// <summary>以本案例唯一組織和無教會的固定排程隔離。</summary>
        internal JobScope Scope { get; } = new("GoodShepherd2", Guid.NewGuid(), null);

        /// <summary>借用本案例替身的正式處理器，不持有獨立背景工作。</summary>
        internal QuotaReconcileScheduledJob Job { get; }

        /// <summary>時鐘替身只認台北時區，來源的每次借用及歸還均單獨計數。</summary>
        internal Fixture()
        {
            var directory = new Mock<IChannelDirectorySource>(MockBehavior.Strict);
            directory.SetupGet(source => source.Product).Returns(Scope.Product);
            directory.SetupGet(source => source.OrganizationId).Returns(Scope.OrganizationId);
            directory.Setup(source => source.OpenAsync(It.IsAny<CancellationToken>())).Returns((CancellationToken token) =>
            {
                token.ThrowIfCancellationRequested();
                OpenedLeases++;
                var lease = new Mock<IChannelDirectorySourceLease>(MockBehavior.Strict);
                lease.Setup(value => value.ReadAsync(false, token)).Returns(() => ReadFailure is null
                    ? Task.FromResult<IReadOnlyList<ChannelDirectoryRecord>>(Rows)
                    : Task.FromException<IReadOnlyList<ChannelDirectoryRecord>>(ReadFailure));
                lease.Setup(value => value.DisposeAsync()).Returns(() =>
                {
                    ClosedLeases++;
                    return ReleaseFailure is null ? ValueTask.CompletedTask : ValueTask.FromException(ReleaseFailure);
                });
                return ValueTask.FromResult(lease.Object);
            });

            var clock = new Mock<IChurchClock>(MockBehavior.Strict);
            clock.Setup(value => value.TodayInChurch("Asia/Taipei")).Returns(new DateTime(2026, 12, 8));
            Job = new QuotaReconcileScheduledJob(Scope.OrganizationId, directory.Object, new QuotaReconcileJob(this), clock.Object);
        }

        /// <summary>同案缺少目錄歸還時直接失敗，並核對 4％ 差異走業務告警。</summary>
        public Task<QuotaUsageReading> ReadAsync(QuotaChannelDay scope, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal(OpenedLeases, ClosedLeases);
            return Task.FromResult(new QuotaUsageReading(scope, 104, 100));
        }

        /// <summary>以同日鍵比較重送快照，回傳前完成同步觀察，沒有待清工作。</summary>
        public Task PublishAsync(QuotaUsageSnapshot snapshot, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var existing = Snapshots.SingleOrDefault(value => value.Scope == snapshot.Scope);
            if (existing is null)
                Snapshots.Add(snapshot);
            else
                Assert.Equal(existing, snapshot);
            return Task.CompletedTask;
        }
    }
}
