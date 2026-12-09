/*
 * 檔案整體說明
 * 目的與定位：驗證 G4-2 權威持久化契約尚未讀回時，Web adapter 對四個 Core 權威介面一律 fail closed。
 * 主要流程：逐一呼叫原單維護、保留恢復、租戶清理及宮格換版介面的所有方法，確認不回傳查無、終態或成功；
 * 再以已取消的呼叫端權杖逐方法注入取消，確認取消優先於契約錯誤。
 * 使用邊界與不變條件：測試只建立無狀態 adapter 與合成 GUID，沒有 Dataverse、SQL、付款或 LINE client；
 * adapter 不具備這些依賴，因此不能在 schema 缺口期間產生任何外部副作用。
 * 故障注入與決定性斷言：缺少持久化 schema／交易讀回是固定故障條件；每個正常呼叫須丟出同型別、同固定訊息，
 * 每個預先取消呼叫須丟出 OperationCanceledException。反射亦確認 adapter 無建構子依賴或 instance state。
 * 資源生命週期：案例不開 Host、連線、租約或背景工作，不建立需清理的外部資源。
 */
using System.Reflection;
using SpeechMessageProducts.GoodShepherd.Core.Lifecycle;
using SpeechMessageProducts.GoodShepherd2.Web.Billing;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Billing;

/// <summary>保護 G4-2 schema 缺口期間所有權威入口均拒絕且不假報業務結果。</summary>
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

    /// <summary>四個介面的讀取與寫入方法都回固定契約例外，不得把缺欄或未讀回冒充查無或成功。</summary>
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
}
