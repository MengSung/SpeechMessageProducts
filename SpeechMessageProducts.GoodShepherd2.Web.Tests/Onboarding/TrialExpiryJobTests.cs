/*
 * 檔案整體說明
 * 目的與定位：驗證 G1-3 試用期到期交給 F4 的穩定鍵、隔離範圍及到期處理。
 * 主要流程：用單案的排程替身，捕捉同教會重送及不同教會的工作範圍、保存期限與內容。
 * 使用邊界與維護：時間與識別皆為合成值。沒有外部 SQL、付款連線或工作執行緒。
 * 失敗驗證：錯誤組織或內容禁止到期處理，正常到期僅記錄。若試用讀取與租約清理同時出錯，保留原錯誤或取消而且零排程。
 */
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>檢查 G1-3 對 F4 的單次排程契約及到期時的處理邊界。</summary>
public sealed class TrialExpiryJobTests
{
    /// <summary>從權威試用教會讀回已保存期限並交 F4。重建處理器仍讀原期限，已換名額、缺期限或非試用不可排程。</summary>
    [Theory]
    [InlineData("valid")]
    [InlineData("different-slot")]
    [InlineData("missing-date")]
    [InlineData("other-church")]
    [InlineData("active")]
    public async Task ScheduleForActivation_UsesPersistedTrialDeadlineAndScope(string scenario)
    {
        Guid organization = Guid.NewGuid();
        Guid church = Guid.NewGuid();
        Guid slot = Guid.NewGuid();
        var expires = new DateTimeOffset(2027, 1, 3, 10, 0, 0, TimeSpan.Zero);
        var account = new Entity("account", scenario == "other-church" ? Guid.NewGuid() : church)
        {
            ["new_product"] = "GoodShepherd2",
            ["statecode"] = new OptionSetValue(0),
            ["new_istenant"] = new OptionSetValue(100000001),
            ["new_istesttenant"] = new OptionSetValue(100000001),
            ["new_lifecyclestatus"] = new OptionSetValue(scenario == "active" ? 100000003 : 100000002),
            ["new_channelslot"] = new EntityReference("new_channelslot", scenario == "different-slot" ? Guid.NewGuid() : slot)
        };
        if (scenario != "missing-date")
            account["new_trialenddate"] = DateTime.SpecifyKind(expires.UtcDateTime, DateTimeKind.Unspecified);
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.Retrieve("account", church, It.IsAny<ColumnSet>())).Returns(account);
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(value => value.Service).Returns(sdk.Object);
        lease.Setup(value => value.Dispose());
        lease.Setup(value => value.MarkFaulted());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(CancellationToken.None)).Returns(lease.Object);
        var scheduler = new Mock<IJobScheduler>(MockBehavior.Strict);
        var key = new JobKey("GoodShepherd2", "trial-expiry", church.ToString("N"));
        var scope = new JobScope("GoodShepherd2", organization, church);
        scheduler.Setup(service => service.ScheduleAsync(key, expires, scope, "{}", CancellationToken.None))
            .Callback(() => lease.Verify(value => value.Dispose(), Times.AtLeastOnce())).Returns(Task.CompletedTask);
        var job = new TrialExpiryJob(organization, scheduler.Object, NullLogger<TrialExpiryJob>.Instance);

        if (scenario == "valid")
        {
            await job.ScheduleForActivationAsync(manager.Object, church, slot, CancellationToken.None);
            var restarted = new TrialExpiryJob(organization, scheduler.Object, NullLogger<TrialExpiryJob>.Instance);
            await restarted.ScheduleForActivationAsync(manager.Object, church, slot, CancellationToken.None);
            scheduler.Verify(service => service.ScheduleAsync(key, expires, scope, "{}", CancellationToken.None), Times.Exactly(2));
            lease.Verify(value => value.Dispose(), Times.Exactly(2));
        }
        else
        {
            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await job.ScheduleForActivationAsync(manager.Object, church, slot, CancellationToken.None));
            scheduler.VerifyNoOtherCalls();
            lease.Verify(value => value.Dispose(), Times.Once);
        }
    }

    /// <summary>注入 SDK 故障或呼叫端取消，同時讓租約標記與歸還出錯。原錯誤仍須向上傳遞，且未呼叫排程。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ScheduleForActivation_LeaseCleanupPreservesOriginalFailure(bool callerCancelled)
    {
        using var signal = new CancellationTokenSource();
        Exception original = callerCancelled ? new OperationCanceledException(signal.Token) : new TimeoutException("Synthetic trial readback timeout.");
        Guid church = Guid.NewGuid();
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.Retrieve("account", church, It.IsAny<ColumnSet>())).Returns(() =>
        {
            if (callerCancelled) signal.Cancel();
            throw original;
        });
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(owner => owner.Service).Returns(sdk.Object);
        lease.Setup(owner => owner.MarkFaulted()).Throws(new InvalidOperationException("Synthetic marking fault."));
        lease.Setup(owner => owner.Dispose()).Throws(new InvalidOperationException("Synthetic release fault."));
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(owner => owner.Acquire(signal.Token)).Returns(lease.Object);
        var scheduler = new Mock<IJobScheduler>(MockBehavior.Strict);
        var job = new TrialExpiryJob(Guid.NewGuid(), scheduler.Object, NullLogger<TrialExpiryJob>.Instance);

        var failure = await Record.ExceptionAsync(() => job.ScheduleForActivationAsync(manager.Object, church, Guid.NewGuid(), signal.Token));
        Assert.Same(original, failure);
        lease.Verify(owner => owner.MarkFaulted(), callerCancelled ? Times.Never() : Times.Once());
        lease.Verify(owner => owner.Dispose(), Times.Once);
        scheduler.VerifyNoOtherCalls();
    }

    /// <summary>相同教會使用同一工作鍵，另一教會獨立，全部沿用權威的 UTC 到期時間。</summary>
    [Fact]
    public async Task TrialExpiryJob_Scheduled_OncePerTenant()
    {
        Guid organization = Guid.NewGuid();
        Guid churchA = Guid.NewGuid();
        Guid churchB = Guid.NewGuid();
        DateTimeOffset expires = DateTimeOffset.UnixEpoch.AddDays(30);
        var records = new Dictionary<JobKey, (DateTimeOffset Expires, JobScope Scope)>();
        var scheduler = new Mock<IJobScheduler>(MockBehavior.Strict);
        scheduler.Setup(s => s.ScheduleAsync(It.IsAny<JobKey>(), expires, It.IsAny<JobScope>(), "{}", CancellationToken.None))
            .Callback((JobKey key, DateTimeOffset when, JobScope scope, string _, CancellationToken _) =>
            {
                if (records.TryGetValue(key, out var previous)) Assert.Equal((when, scope), previous);
                records[key] = (when, scope);
            }).Returns(Task.CompletedTask);
        var job = new TrialExpiryJob(organization, scheduler.Object, NullLogger<TrialExpiryJob>.Instance);

        await job.ScheduleAsync(churchA, expires, CancellationToken.None);
        await job.ScheduleAsync(churchA, expires, CancellationToken.None);
        await job.ScheduleAsync(churchB, expires, CancellationToken.None);

        Assert.Equal(2, records.Count);
        foreach (Guid church in new[] { churchA, churchB })
        {
            var key = new JobKey("GoodShepherd2", job.Name, church.ToString("N"));
            Assert.Equal((expires, new JobScope("GoodShepherd2", organization, church)), records[key]);
        }
    }

    /// <summary>核對已驗範圍及固定內容，跨組織、無租戶、錯產品及帶入其他資料皆拒絕。</summary>
    [Fact]
    public async Task TrialExpiryJob_ExecutesOnlyForMatchingScopeAndDoesNotMutate()
    {
        Guid organization = Guid.NewGuid();
        var scheduler = new Mock<IJobScheduler>(MockBehavior.Strict);
        var logger = new RecordingLogger();
        var job = new TrialExpiryJob(organization, scheduler.Object, logger);
        var valid = new JobScope("GoodShepherd2", organization, Guid.NewGuid());

        await job.ExecuteAsync(valid, "{}", CancellationToken.None);
        foreach (JobScope invalid in new[] { valid with { Product = "GoodButler" },
            valid with { OrganizationId = Guid.NewGuid() }, valid with { TenantId = null } })
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await job.ExecuteAsync(invalid, "{}", CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await job.ExecuteAsync(valid, "{\"amount\":1}", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await job.ScheduleAsync(Guid.Empty, DateTimeOffset.UnixEpoch, CancellationToken.None));
        Assert.Equal("TrialExpiryRecorded", Assert.Single(logger.Events).Name);
        scheduler.VerifyNoOtherCalls();
    }

    /// <summary>單案只保留有界測試流程發出的事件代碼，用來核對有效工作確實記錄。</summary>
    private sealed class RecordingLogger : ILogger<TrialExpiryJob>
    {
        /// <summary>收集同一測試的事件代碼，不讀取或保存訊息本文。</summary>
        public List<EventId> Events { get; } = [];

        /// <summary>只開放本案要驗證的資訊層級。</summary>
        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Information;

        /// <summary>替身無需配置範圍或保存任何狀態。</summary>
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        /// <summary>記下已產生的事件識別，忽略診斷內容與格式化委派。</summary>
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Events.Add(eventId);
    }
}
