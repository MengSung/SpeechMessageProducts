/*
 * 檔案整體說明
 * 目的與定位：驗證 G4-2 精確 Published 欄位與 Active 替代鍵尚未讀回時，Web adapter 對四個 Core 權威介面一律 fail closed。
 * 主要流程：逐一呼叫原單維護、保留恢復、租戶清理及宮格換版介面的所有方法，確認不回傳查無、終態或成功；
 * 再以已取消的呼叫端權杖逐方法注入取消，確認取消優先於契約錯誤。
 * 使用邊界與不變條件：CR-A 候選與來源碼都不是 Published metadata 證據。測試只建立無狀態 adapter 與合成 GUID，
 * 沒有 Dataverse、SQL、付款或 LINE client；缺任何欄位／Active key 的契約期間，adapter 不讀寫資料，也不產生外部副作用。
 * 故障注入與決定性斷言：缺少持久化 schema／交易讀回是固定故障條件；每個正常呼叫須丟出同型別、同固定訊息，
 * 每個預先取消呼叫須丟出 OperationCanceledException。反射亦確認 adapter 無建構子依賴或 instance state。
 * 資源生命週期：Program Host 案例只使用 127.0.0.1 動態埠與獨立合成服務，驗證回應後 Stop／Dispose 並核對埠釋放；
 * 其他案例不開連線、租約或背景工作。離線結果不代表 goodshepherd20 的 metadata 讀回或 LiveGS2 驗收。
 */
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SpeechMessage.Access;
using SpeechMessage.Scheduling;
using SpeechMessage.Tenancy;
using SpeechMessageProducts.GoodShepherd.Core.Lifecycle;
using SpeechMessageProducts.GoodShepherd2.Web.Billing;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using ToolUtilityNameSpace.Channels;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Billing;

/// <summary>保護 G4-2 schema 缺口期間所有權威入口均拒絕且不假報業務結果。</summary>
[Collection("F2Host")]
public sealed class LifecyclePersistenceContractAdapterTests
{
    private static readonly LifecycleScope Scope = new(Guid.NewGuid(), Guid.NewGuid());
    private static readonly Guid TrialId = Guid.NewGuid();
    private static readonly Guid ActorId = Guid.NewGuid();
    private static readonly TrialLifecycleSnapshot Snapshot = new(Scope, TrialId, Guid.NewGuid(), Guid.NewGuid(),
        "SYNTHETIC-ORDER", 1m, "TWD", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddDays(30),
        "1", TrialLifecycleState.Retained);
    private static readonly TrialMaintenanceClaim MaintenanceClaim = new(Snapshot, Guid.NewGuid(),
        TrialMaintenanceAction.Cancel);
    private static readonly TenantCleanupPlan CleanupPlan = new(Snapshot, Guid.NewGuid(),
        Array.Empty<CleanupResource>());
    private static readonly TrialMenuSwapPlan MenuSwapPlan = new(Scope, TrialId, Snapshot.SlotId, Snapshot.ChannelId,
        Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
    private static readonly CleanupResource CleanupResource = new(Scope, TrialId, Snapshot.ChannelId, Snapshot.SlotId,
        CleanupResourceKind.UnlinkMenu, Guid.NewGuid());
    private static readonly LifecycleAnomaly Anomaly = new(Scope, TrialId, LifecycleAnomalyKind.CleanupFailed);

    /// <summary>缺少精確 Published 欄位及 Active 替代鍵讀回時，四介面的讀寫方法都須拒絕且不得假報結果。</summary>
    [Fact]
    public async Task EveryAuthorityMethod_FailsWithSameContractError()
    {
        var adapter = new LifecyclePersistenceContractAdapter();
        var calls = CreateCalls(adapter, CancellationToken.None);

        Assert.Equal(12, calls.Count);
        foreach (var call in calls)
        {
            var failure = await Assert.ThrowsAsync<LifecyclePersistenceContractException>(call);
            Assert.Equal(LifecyclePersistenceContractException.SafeMessage, failure.Message);
        }
    }

    /// <summary>
    /// 真正 Program.BuildApplication Host 必須註冊四個相同的 scoped fail-closed adapter；
    /// 有效合成 F6/F8 身分抵達兩條端點時，缺少 Published metadata／Active key 證據只能產生受控失敗，不能回 503、查無或成功。
    /// LIFF 身分解析會各借用並歸還一個合成 SDK lease；G4-2 adapter 本身不得再取得 lease 或呼叫生命週期 gateway。
    /// </summary>
    [Fact]
    public async Task ProgramHost_ResolvesLifecycleAuthorities_AndUnavailablePublishedContractDoesNotReturn503()
    {
        const string product = "GoodShepherd2";
        var organizationId = Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916");
        var access = CreateAllowedAccessPolicy();
        var gateway = new Moq.Mock<ITrialMaintenanceGateway>(Moq.MockBehavior.Strict);
        var scheduler = new Moq.Mock<IJobScheduler>(Moq.MockBehavior.Strict);
        scheduler.Setup(owner => owner.ScheduleAsync(Moq.It.IsAny<JobKey>(), Moq.It.IsAny<DateTimeOffset>(),
                Moq.It.IsAny<JobScope>(), Moq.It.IsAny<string>(), Moq.It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        scheduler.Setup(owner => owner.ScheduleRecurringAsync(Moq.It.IsAny<JobKey>(), Moq.It.IsAny<string>(),
                Moq.It.IsAny<string>(), Moq.It.IsAny<JobScope>(), Moq.It.IsAny<string>(),
                Moq.It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        scheduler.Setup(owner => owner.CancelAsync(Moq.It.IsAny<JobKey>(), Moq.It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        var host = new GoodShepherd2TestHost(services =>
            {
                services.RemoveAll<LineMessagingProcessor.Core.Gateway.ILinePushGateway>();
                services.AddSingleton<IChannelDirectorySource>(new EmptyChannelDirectorySource(organizationId));
                services.AddSingleton<IAccessPolicy>(access.Object);
                services.AddSingleton(new SchedulingOptions(product, organizationId,
                    "Server=unopened.example;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true"));
                services.AddSingleton<ITrialMaintenanceGateway>(gateway.Object);
                services.AddSingleton<IJobScheduler>(scheduler.Object);
                services.AddSingleton<IChannelRateBudget>(
                    new Moq.Mock<IChannelRateBudget>(Moq.MockBehavior.Strict).Object);
            },
            new Dictionary<string, string?>
            {
                ["Channels:OrganizationId"] = organizationId.ToString("D"),
                ["LineChannels:TokenKey"] = Convert.ToBase64String(new byte[64]),
                ["ConnectionStrings:Platform"] =
                    "Server=unopened.example;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true",
                ["PublicAssets:RootPath"] = Path.GetTempPath(),
                ["PublicAssets:PublicBaseUrl"] = "https://assets.example/assets/"
            });

        try
        {
            await host.InitializeAsync();
            using (var scope = host.Services.CreateScope())
            {
                var adapter = Assert.IsType<LifecyclePersistenceContractAdapter>(
                    scope.ServiceProvider.GetRequiredService<ITrialMaintenanceStore>());
                Assert.Same(adapter, scope.ServiceProvider.GetRequiredService<IRetentionStore>());
                Assert.Same(adapter, scope.ServiceProvider.GetRequiredService<ITenantCleanupAuthority>());
                Assert.Same(adapter, scope.ServiceProvider.GetRequiredService<ITrialMenuSwapAuthority>());
            }

            var paths = new[] { "/api/lifecycle/stop-trial", "/api/lifecycle/restore" };
            foreach (var path in paths)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, path);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "synthetic-token-a");
                using var response = await host.SendAsync(request);

                Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
                Assert.NotEqual(HttpStatusCode.ServiceUnavailable, response.StatusCode);
                Assert.True(response.Headers.CacheControl?.NoStore);
                Assert.DoesNotContain(LifecyclePersistenceContractException.SafeMessage,
                    await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            }

            Assert.Equal(2, host.LeaseAcquires);
            Assert.Equal(2, host.LeaseReleases);
            Assert.Equal(0, host.ActiveLeases);
            access.Verify(policy => policy.AuthorizeAsync(
                    Moq.It.Is<Actor>(actor => actor.ContactId != Guid.Empty &&
                        actor.TenantId == GoodShepherd2TestHost.ChurchA && actor.Product == product),
                    "billing_lifecycle_manage", AccessOperation.Update,
                    new DataScope(GoodShepherd2TestHost.ChurchA, null, null),
                    Moq.It.IsAny<CancellationToken>()), Moq.Times.Exactly(2));
            gateway.VerifyNoOtherCalls();
        }
        finally
        {
            await host.DisposeAsync();
        }

        Assert.True(host.HostStopped);
        Assert.True(host.PortReleased);
        Assert.False(Directory.Exists(host.ContentRootPath));
    }

    /// <summary>每個 authority method 都先尊重呼叫端取消，不轉成 schema 錯誤或繼續執行工作。</summary>
    [Fact]
    public async Task EveryAuthorityMethod_PropagatesCallerCancellation()
    {
        var adapter = new LifecyclePersistenceContractAdapter();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var calls = CreateCalls(adapter, cancellation.Token);

        Assert.Equal(12, calls.Count);
        foreach (var call in calls)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(call);
    }

    /// <summary>此暫時 adapter 不持有 SDK、HTTP、LINE、資料連線或可變狀態，確保 schema 缺口無外部呼叫路徑。</summary>
    [Fact]
    public void Adapter_HasNoExternalDependenciesOrInstanceState()
    {
        var constructor = Assert.Single(typeof(LifecyclePersistenceContractAdapter)
            .GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic));

        Assert.Empty(constructor.GetParameters());
        Assert.Empty(typeof(LifecyclePersistenceContractAdapter)
            .GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic));
    }

    /// <summary>建立每個 Core authority 方法各一個呼叫，避免只驗證路由或部分寫入操作。</summary>
    private static IReadOnlyList<Func<Task>> CreateCalls(LifecyclePersistenceContractAdapter adapter,
        CancellationToken cancellationToken) =>
    [
        () => adapter.ClaimAsync(Scope, TrialMaintenanceAction.Cancel, ActorId, DateTimeOffset.UnixEpoch, cancellationToken),
        () => adapter.ReadPendingClaimAsync(Scope, TrialId, cancellationToken),
        () => adapter.RecordAsync(MaintenanceClaim, TrialLifecycleOutcome.Unknown, null, null, cancellationToken),
        () => adapter.ReadAsync(Scope, ActorId, cancellationToken),
        () => adapter.TryRestoreAsync(Snapshot, ActorId, DateTimeOffset.UnixEpoch, cancellationToken),
        () => adapter.ClaimCleanupAsync(Scope, TrialId, DateTimeOffset.UnixEpoch, cancellationToken),
        () => adapter.ProcessResourceAsync(CleanupPlan, CleanupResource, cancellationToken),
        () => adapter.RecordCleanupFailureAsync(CleanupPlan, Anomaly, cancellationToken),
        () => adapter.PrepareDestinationAsync(Scope, TrialId, cancellationToken),
        () => adapter.LinkAndVerifyAsync(MenuSwapPlan, cancellationToken),
        () => adapter.RetireOriginalAsync(MenuSwapPlan, cancellationToken),
        () => adapter.RecordSwapFailureAsync(MenuSwapPlan, Anomaly, cancellationToken)
    ];

    /// <summary>只允許本案合成教會 A 的 F8 更新權限，避免 Host 測試借用或共用真實授權狀態。</summary>
    private static Moq.Mock<IAccessPolicy> CreateAllowedAccessPolicy()
    {
        var policy = new Moq.Mock<IAccessPolicy>(Moq.MockBehavior.Strict);
        policy.Setup(item => item.AuthorizeAsync(
                Moq.It.Is<Actor>(actor => actor.ContactId != Guid.Empty &&
                    actor.TenantId == GoodShepherd2TestHost.ChurchA && actor.Product == "GoodShepherd2"),
                "billing_lifecycle_manage", AccessOperation.Update,
                new DataScope(GoodShepherd2TestHost.ChurchA, null, null),
                Moq.It.IsAny<CancellationToken>()))
            .Returns(Task.FromResult(new AccessDecision(true, ScopeLevel.Tenant, "Synthetic")));
        return policy;
    }

    /// <summary>只供此 Host 案例使用的空 F3 來源，讓正式 Channel resolver 完整啟動而不連 D365。</summary>
    /// <remarks>來源沒有快取、timer、租約或可變跨請求狀態；每次 Open 都建立一次性空 lease，呼叫端 await 後立即 Dispose。</remarks>
    private sealed class EmptyChannelDirectorySource(Guid organizationId) : IChannelDirectorySource
    {
        /// <summary>回報本案例唯一固定的測試組織。</summary>
        public Guid OrganizationId { get; } = organizationId;

        /// <summary>只允許 GoodShepherd2 正式 resolver 消費此空目錄。</summary>
        public string Product => "GoodShepherd2";

        /// <summary>建立不含列、不連外的當次 lease；呼叫取消會在交付前傳播。</summary>
        public ValueTask<IChannelDirectorySourceLease> OpenAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<IChannelDirectorySourceLease>(new EmptyChannelDirectorySourceLease());
        }
    }

    /// <summary>此 Host 唯一擁有的空目錄 lease，不持有連線或外部資源。</summary>
    private sealed class EmptyChannelDirectorySourceLease : IChannelDirectorySourceLease
    {
        /// <summary>傳回不可變空列清冊，未發生 SDK 或網路讀取。</summary>
        public Task<IReadOnlyList<ChannelDirectoryRecord>> ReadAsync(bool includeCredentials,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<ChannelDirectoryRecord>>(Array.Empty<ChannelDirectoryRecord>());
        }

        /// <summary>空目錄不允許健康寫入，避免測試誤把未知來源當成已驗 Channel。</summary>
        public Task WriteHealthAsync(ChannelDirectoryRecord channel, ChannelHealthResult result, bool disable,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new InvalidOperationException("An empty test channel directory cannot write health data.");
        }

        /// <summary>lease 沒有外部資源；仍以 async Dispose 契約確定釋放本次借用。</summary>
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
