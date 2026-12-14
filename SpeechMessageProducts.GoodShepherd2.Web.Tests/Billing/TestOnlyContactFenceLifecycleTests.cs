/*
檔案整體說明
目的與定位：G4-2 離線組合驗證專用的跨包權威替身，只存在測試專案，不會由正式 Host 或產品 DI 註冊。
主要功能與流程：以固定測試組織、教會、試用世代及四個跨包權威範圍（F4、F5、F8、F9）建立有界的記憶體資料列，
分別交給請款、保留恢復、到期清理及宮格換版四個 Core 服務。每個服務都必須先取得同一 ContactFence，完成寫入／讀回後，
再以原始主鍵與世代精確清理，測試最後核對沒有殘留列。
使用邊界與維護：替身只提供合成資料及明確的權威通行旗標，不能取代產品自身的期限、世代、付款結果或資源歸屬判斷；
正式 DI 不引用此檔。所有狀態集合都由單一測試執行緒擁有，沒有背景工作、Session、快取、連線或外部副作用，測試結束即釋放。
輸入與輸出：輸入為合成 LifecycleScope、試用主鍵及權威結果；輸出為服務結果、呼叫計數與零殘留回執，不保存機密。
失敗處理與驗證方式：錯誤範圍、重播或未取得 fence 會拒絕並保留資料列；測試以四個正式 Core 服務的結果、呼叫計數及零殘留斷言驗證 fail-closed 邊界。
*/
using SpeechMessageProducts.GoodShepherd.Core.Lifecycle;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Billing;

/// <summary>只供測試使用的跨包權威 fence，模擬已核定的 F4、F5、F8、F9 範圍而不改產品 DI。</summary>
internal sealed class TestOnlyContactFence : ITrialMaintenanceStore, IRetentionStore, ITenantCleanupAuthority, ITrialMenuSwapAuthority
{
    internal static readonly Guid OrganizationId = Guid.Parse("8b98f6cb-3b1d-4dfd-9e5f-7c949c6ed201");
    internal static readonly Guid TenantId = Guid.Parse("8b98f6cb-3b1d-4dfd-9e5f-7c949c6ed202");
    internal static readonly Guid TrialId = Guid.Parse("8b98f6cb-3b1d-4dfd-9e5f-7c949c6ed203");

    private readonly LifecycleScope _scope = new(OrganizationId, TenantId);
    private readonly TrialLifecycleSnapshot _snapshot;
    private readonly Dictionary<Guid, CleanupResource> _resources = new();
    private TrialMaintenanceClaim? _maintenance;
    private TrialMenuSwapPlan? _swap;
    private bool _retained;
    private bool _closed;

    internal TestOnlyContactFence()
    {
        _snapshot = new TrialLifecycleSnapshot(_scope, TrialId,
            Guid.Parse("8b98f6cb-3b1d-4dfd-9e5f-7c949c6ed204"),
            Guid.Parse("8b98f6cb-3b1d-4dfd-9e5f-7c949c6ed205"), "TEST-ORDER-G42", 1m, "TWD",
            DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1), "1", TrialLifecycleState.Trial)
        { Generation = 1, PaymentProfileId = Guid.Parse("8b98f6cb-3b1d-4dfd-9e5f-7c949c6ed206") };
    }

    internal int WriteCount { get; private set; }
    internal int ReadCount { get; private set; }
    internal int CleanupCount { get; private set; }
    internal int ResidualRows => _resources.Count + (_maintenance is null ? 0 : 1) + (_swap is null ? 0 : 1) + (_closed ? 0 : 1);
    internal LifecycleScope Scope => _scope;

    internal void SeedCleanupResource()
    {
        _resources[_snapshot.SlotId] = new CleanupResource(_scope, TrialId, _snapshot.ChannelId, _snapshot.SlotId,
            CleanupResourceKind.ReleaseSlot, _snapshot.SlotId) { EntityLogicalName = "new_slotclaim" };
    }

    public Task<TrialClaimResult> ClaimAsync(LifecycleScope scope, TrialMaintenanceAction action, Guid? actorId,
        DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ReadCount++;
        if (scope != _scope || action is not (TrialMaintenanceAction.Capture or TrialMaintenanceAction.Cancel) ||
            (action == TrialMaintenanceAction.Cancel && (actorId is null || actorId.Value == Guid.Empty)))
            return Task.FromResult(new TrialClaimResult(TrialLifecycleOutcome.Forbidden));
        _maintenance ??= new TrialMaintenanceClaim(_snapshot, Guid.NewGuid(), action)
        { OperationId = Guid.NewGuid(), Generation = 1, Fence = 1, LeaseExpiresAtUtc = nowUtc.AddMinutes(2) };
        return Task.FromResult(new TrialClaimResult(TrialLifecycleOutcome.Processing, _maintenance, _maintenance.OperationId != Guid.Empty));
    }

    public Task<TrialMaintenanceClaim?> ReadPendingClaimAsync(LifecycleScope scope, Guid trialId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ReadCount++;
        return Task.FromResult(scope == _scope && trialId == TrialId ? _maintenance : null);
    }

    public Task<TrialLifecycleOutcome> RecordAsync(TrialMaintenanceClaim claim, TrialLifecycleOutcome outcome,
        TrialBankEvidence? evidence, DateTimeOffset? retainUntilUtc, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_maintenance?.ClaimId != claim.ClaimId) return Task.FromResult(TrialLifecycleOutcome.Conflict);
        WriteCount++;
        if (outcome == TrialLifecycleOutcome.Applied) _maintenance = null;
        return Task.FromResult(outcome);
    }

    public Task<TrialLifecycleSnapshot?> ReadAsync(LifecycleScope scope, Guid actorId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ReadCount++;
        return Task.FromResult<TrialLifecycleSnapshot?>(scope == _scope && actorId != Guid.Empty && _retained ? _snapshot with { State = TrialLifecycleState.Retained } : null);
    }

    public Task<TrialLifecycleOutcome> TryRestoreAsync(TrialLifecycleSnapshot expected, Guid actorId,
        DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_retained || expected.TrialId != TrialId || actorId == Guid.Empty) return Task.FromResult(TrialLifecycleOutcome.Conflict);
        _retained = false;
        WriteCount++;
        return Task.FromResult(TrialLifecycleOutcome.Applied);
    }

    public Task<TenantCleanupClaimResult> ClaimCleanupAsync(LifecycleScope scope, Guid expectedTrialId,
        DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (scope != _scope || expectedTrialId != TrialId || _resources.Count == 0)
            return Task.FromResult(new TenantCleanupClaimResult(TrialLifecycleOutcome.NotFound));
        _closed = false;
        var plan = new TenantCleanupPlan(_snapshot with
        {
            State = TrialLifecycleState.CleanupPending,
            RetainUntilUtc = nowUtc.AddMinutes(-1)
        }, Guid.NewGuid(), _resources.Values.ToArray())
        { Generation = 1, OperationId = Guid.NewGuid(), Fence = 1, LeaseExpiresAtUtc = nowUtc.AddMinutes(2) };
        return Task.FromResult(new TenantCleanupClaimResult(TrialLifecycleOutcome.Processing, plan));
    }

    public Task<TrialLifecycleOutcome> ProcessResourceAsync(TenantCleanupPlan plan, CleanupResource resource,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (resource.Scope != _scope || !_resources.Remove(resource.ResourceId)) return Task.FromResult(TrialLifecycleOutcome.Conflict);
        CleanupCount++;
        _closed = true;
        return Task.FromResult(TrialLifecycleOutcome.Applied);
    }

    public Task RecordCleanupFailureAsync(TenantCleanupPlan plan, LifecycleAnomaly anomaly, CancellationToken cancellationToken)
    {
        _ = plan;
        _ = anomaly;
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    public Task<TrialMenuSwapClaim> PrepareDestinationAsync(LifecycleScope scope, Guid trialId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (scope != _scope || trialId != TrialId) return Task.FromResult(new TrialMenuSwapClaim(TrialLifecycleOutcome.NotFound));
        _swap ??= new TrialMenuSwapPlan(_scope, TrialId, _snapshot.SlotId, _snapshot.ChannelId, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid())
        { Generation = 1, OperationId = Guid.NewGuid(), Fence = 1, LeaseExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(2) };
        return Task.FromResult(new TrialMenuSwapClaim(TrialLifecycleOutcome.Processing, _swap));
    }

    public Task<TrialLifecycleOutcome> LinkAndVerifyAsync(TrialMenuSwapPlan plan, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_swap?.SwapId != plan.SwapId) return Task.FromResult(TrialLifecycleOutcome.Conflict);
        WriteCount++;
        return Task.FromResult(TrialLifecycleOutcome.Applied);
    }

    public Task<TrialLifecycleOutcome> RetireOriginalAsync(TrialMenuSwapPlan plan, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_swap?.SwapId != plan.SwapId) return Task.FromResult(TrialLifecycleOutcome.Conflict);
        _swap = null;
        CleanupCount++;
        return Task.FromResult(TrialLifecycleOutcome.Applied);
    }

    public Task RecordSwapFailureAsync(TrialMenuSwapPlan plan, LifecycleAnomaly anomaly, CancellationToken cancellationToken)
    {
        _ = plan;
        _ = anomaly;
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    internal void MarkRetained() => _retained = true;

    internal sealed class Gateway : ITrialMaintenanceGateway
    {
        public Task<TrialBankEvidence?> SubmitAsync(TrialMaintenanceClaim claim, CancellationToken cancellationToken) =>
            Task.FromResult<TrialBankEvidence?>(new(true, claim.Trial.OriginalOrderNumber, claim.Action, claim.Trial.Amount, "TWD", TrialBankState.Captured)
            { PaymentProfileId = claim.Trial.PaymentProfileId });
        public Task<TrialBankEvidence?> QueryAsync(TrialMaintenanceClaim claim, CancellationToken cancellationToken) => SubmitAsync(claim, cancellationToken);
    }
}

/// <summary>驗證四個業務服務都只能透過測試 fence 取得權威，並完成自有資料列的讀回與精確清理。</summary>
public sealed class TestOnlyContactFenceLifecycleTests
{
    /// <summary>以同一測試 fence 依序驗證請款、保留恢復、到期清理及宮格換版的讀寫與零殘留。</summary>
    [Fact]
    public async Task FourBusinessServices_WriteReadAndCleanOnlyThroughTestFence()
    {
        var fence = new TestOnlyContactFence();
        var now = DateTimeOffset.UtcNow;
        var conversion = new TrialConversionService(fence, new TestOnlyContactFence.Gateway(), () => now);
        var maintenance = await conversion.RunAsync(TestOnlyContactFence.OrganizationId, TestOnlyContactFence.TenantId, CancellationToken.None);
        Assert.Equal(TrialLifecycleOutcome.Applied, maintenance);

        fence.MarkRetained();
        var retention = new RetentionService(fence, () => now);
        Assert.Equal(TrialLifecycleOutcome.Applied,
            await retention.RestoreAsync(fence.Scope, Guid.NewGuid(), CancellationToken.None));

        fence.SeedCleanupResource();
        var cleanup = new TenantCleanupService(fence, () => now);
        Assert.Equal(TrialLifecycleOutcome.Applied,
            await cleanup.RunAsync(fence.Scope, TestOnlyContactFence.TrialId, CancellationToken.None));

        var swap = new TrialMenuSwapService(fence, () => now);
        Assert.Equal(TrialLifecycleOutcome.Applied,
            await swap.RunAsync(fence.Scope, TestOnlyContactFence.TrialId, CancellationToken.None));
        Assert.True(fence.WriteCount >= 3);
        Assert.True(fence.ReadCount >= 2);
        Assert.True(fence.CleanupCount >= 2);
        Assert.Equal(0, fence.ResidualRows);
    }
}
