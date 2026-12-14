/*
 * 檔案整體說明
 * 同原單明確拒絕的兩種幣別資料形狀均不可重送，成功則仍須明示幣別。
 *
 * 目的與定位：以合成權威及假時鐘驗證 G4-2 的一單一次維護、同名額恢復、精確清理與不中斷換版。
 *
 * 主要功能與流程：行為測試重疊期滿與停止、注入缺幣別付款或清理故障，確認不知道結果時只查原單；
 * 同一 Channel 的兩間教會各保留自己的資源，換版先確認新目的地才允許移除舊宮格。
 *
 * 使用邊界與維護：每個測試獨自擁有合成識別及順序記錄，無銀行、LINE、D365、真實教會或連線；
 * 非同步併發閘門由測試完成並排空。以實際核心決策及權威替身是否發布相符的效果為斷言。
 */
using SpeechMessageProducts.GoodShepherd.Core.Lifecycle;
using System.Reflection;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Lifecycle;

/// <summary>以當案可控狀態測試原單維護、保留、清理與轉正換版，不借用產品的外部服務。</summary>
public sealed class TrialLifecycleTests
{
    /// <summary>並行期滿及停止只能送出權威限定的一個指令；另一條案例明確停止，守住原單與 30 天保留。</summary>
    [Fact]
    public async Task Trial_Expiry_ChargesOnceOrStops()
    {
        var fixture = new LifecycleFixture();
        var ct = CancellationToken.None;
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Authority.BlockSubmission = async () =>
        {
            started.TrySetResult(true);
            await release.Task;
        };

        var expire = fixture.Conversion.RunAsync(fixture.Scope.OrganizationId, fixture.Scope.TenantId, ct);
        try
        {
            Assert.Same(started.Task, await Task.WhenAny(started.Task, expire));
            Assert.Equal(TrialLifecycleOutcome.Conflict, await fixture.Conversion.StopAsync(fixture.Scope, fixture.ActorId, ct));
        }
        finally
        {
            release.TrySetResult(true);
            await expire;
        }

        Assert.Equal(TrialLifecycleOutcome.Applied, await expire);
        var capture = Assert.Single(fixture.Authority.Submitted);
        Assert.Equal(TrialMaintenanceAction.Capture, capture.Action);
        Assert.Equal(fixture.Trial.OriginalOrderNumber, capture.Trial.OriginalOrderNumber);
        Assert.Equal(TrialLifecycleOutcome.AlreadyApplied,
            await fixture.Conversion.RunAsync(fixture.Scope.OrganizationId, fixture.Scope.TenantId, ct));
        Assert.Single(fixture.Authority.Submitted);

        var stop = new LifecycleFixture();
        stop.Now = stop.Trial.TrialEndsAtUtc.AddHours(-1);
        Assert.Equal(TrialLifecycleOutcome.Applied, await stop.Conversion.StopAsync(stop.Scope, stop.ActorId, ct));
        Assert.Equal(TrialMaintenanceAction.Cancel, Assert.Single(stop.Authority.Submitted).Action);
        Assert.Equal(stop.Trial.OriginalOrderNumber, Assert.Single(stop.Authority.Submitted).Trial.OriginalOrderNumber);
        Assert.Equal(stop.Now.AddDays(30), stop.Authority.Current.RetainUntilUtc);
        Assert.Equal(stop.Trial.SlotId, stop.Authority.Current.SlotId);
        stop.Now = stop.Trial.TrialEndsAtUtc;
        await stop.Conversion.RunAsync(stop.Scope.OrganizationId, stop.Scope.TenantId, ct);
        Assert.Single(stop.Authority.Submitted);
    }

    /// <summary>缺耐久世代、操作鍵、正 fence 或有效送出租約的 claim 必須在銀行閘道前拒絕。</summary>
    [Theory]
    [InlineData("OperationId")]
    [InlineData("Generation")]
    [InlineData("Fence")]
    [InlineData("LeaseExpiresAtUtc")]
    public async Task Trial_IncompleteMaintenanceFence_RejectsBeforeBankSubmission(string missingField)
    {
        var fixture = new LifecycleFixture();
        fixture.Authority.RewriteMaintenanceClaim = claim => missingField switch
        {
            "OperationId" => SetProperty(claim, "OperationId", Guid.Empty),
            "Generation" => SetProperty(claim, "Generation", 0L),
            "Fence" => SetProperty(claim, "Fence", 0L),
            "LeaseExpiresAtUtc" => SetProperty(claim, "LeaseExpiresAtUtc", fixture.Now),
            _ => throw new ArgumentOutOfRangeException(nameof(missingField))
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Conversion.RunAsync(
            fixture.Scope.OrganizationId, fixture.Scope.TenantId, CancellationToken.None));

        Assert.Empty(fixture.Authority.Submitted);
        Assert.Empty(fixture.Authority.Queried);
    }

    /// <summary>缺幣別的已驗回覆不能成功；補查只使用相同原單，且權威未允許時不得依 UI 重送維護。</summary>
    [Fact]
    public async Task Trial_MissingCurrencyStaysUnknown_QueriesOriginal()
    {
        var fixture = new LifecycleFixture();
        fixture.Authority.MissingCurrency = true;
        var ct = CancellationToken.None;
        Assert.Equal(TrialLifecycleOutcome.Unknown,
            await fixture.Conversion.RunAsync(fixture.Scope.OrganizationId, fixture.Scope.TenantId, ct));
        var attempted = Assert.Single(fixture.Authority.Submitted);
        Assert.Equal(TrialLifecycleState.MaintenancePending, fixture.Authority.Current.State);
        Assert.Contains(fixture.Authority.Anomalies, item => item.Kind == LifecycleAnomalyKind.MaintenanceUnknown);
        Assert.All(fixture.Authority.Queried, claim => Assert.Equal(attempted, claim));

        fixture.Authority.MissingCurrency = false;
        fixture.Authority.WrongPaymentProfile = true;
        Assert.Equal(TrialLifecycleOutcome.Unknown,
            await fixture.Conversion.RunAsync(fixture.Scope.OrganizationId, fixture.Scope.TenantId, ct));
        Assert.Single(fixture.Authority.Submitted);
        Assert.NotEmpty(fixture.Authority.Queried);
        Assert.All(fixture.Authority.Queried, claim => Assert.Equal(attempted, claim));
        fixture.Authority.WrongPaymentProfile = false;
        Assert.Equal(TrialLifecycleOutcome.Applied,
            await fixture.Conversion.RunAsync(fixture.Scope.OrganizationId, fixture.Scope.TenantId, ct));
        Assert.Single(fixture.Authority.Submitted);
        Assert.All(fixture.Authority.Queried, claim => Assert.Equal(attempted, claim));
        Assert.Equal(TrialLifecycleState.Active, fixture.Authority.Current.State);
    }

    /// <summary>已送出之後注入逾時，保留真例外及原案異常，後續只允許同案查詢直到確認成功。</summary>
    [Fact]
    public async Task Trial_TimeoutAfterSubmission_RecordsAndOnlyQueriesOriginal()
    {
        var fixture = new LifecycleFixture();
        fixture.Authority.TimeoutAfterSubmit = true;
        var ct = CancellationToken.None;
        await Assert.ThrowsAsync<TimeoutException>(() => fixture.Conversion.RunAsync(
            fixture.Scope.OrganizationId, fixture.Scope.TenantId, ct));
        Assert.Equal(TrialLifecycleState.MaintenancePending, fixture.Authority.Current.State);
        Assert.Equal(LifecycleAnomalyKind.MaintenanceUnknown, Assert.Single(fixture.Authority.Anomalies).Kind);
        Assert.Equal(TrialLifecycleOutcome.Applied, await fixture.Conversion.ReconcileAsync(fixture.Scope, fixture.Trial.TrialId, ct));
        Assert.Equal(Assert.Single(fixture.Authority.Submitted), Assert.Single(fixture.Authority.Queried));
    }

    /// <summary>只有相符已驗的拒絕能進欠費；重播同一拒絕不回成功，且沒有第二次銀行指令。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Trial_KnownCaptureRejection_EntersDelinquencyOnce(bool missingCurrency)
    {
        var fixture = new LifecycleFixture();
        fixture.Authority.MissingCurrency = missingCurrency;
        fixture.Authority.KnownRejection = true;
        var ct = CancellationToken.None;
        Assert.Equal(TrialLifecycleOutcome.Rejected, await fixture.Conversion.RunAsync(
            fixture.Scope.OrganizationId, fixture.Scope.TenantId, ct));
        Assert.Equal(TrialLifecycleState.Delinquent, fixture.Authority.Current.State);
        Assert.Equal(TrialLifecycleOutcome.Rejected, await fixture.Conversion.RunAsync(
            fixture.Scope.OrganizationId, fixture.Scope.TenantId, ct));
        Assert.Single(fixture.Authority.Submitted);
        Assert.Empty(fixture.Authority.Queried);
    }

    /// <summary>停止回應尚無明確證據時，原世代補查可確認 C，期限工作不能偷偷送出 P。</summary>
    [Fact]
    public async Task Trial_UnknownStopReconcilesExactGeneration_WithoutCapture()
    {
        var fixture = new LifecycleFixture();
        fixture.Now = fixture.Trial.TrialEndsAtUtc.AddHours(-1);
        fixture.Authority.MissingCurrency = true;
        var ct = CancellationToken.None;
        Assert.Equal(TrialLifecycleOutcome.NotDue, await fixture.Conversion.RunAsync(
            fixture.Scope.OrganizationId, fixture.Scope.TenantId, ct));
        Assert.Equal(TrialLifecycleOutcome.Unknown, await fixture.Conversion.StopAsync(fixture.Scope, fixture.ActorId, ct));
        Assert.Equal(TrialLifecycleOutcome.NotFound, await fixture.Conversion.ReconcileAsync(fixture.Scope, Guid.NewGuid(), ct));
        Assert.Equal(TrialLifecycleOutcome.NotFound, await fixture.Conversion.ReconcileAsync(
            fixture.Scope with { OrganizationId = Guid.NewGuid() }, fixture.Trial.TrialId, ct));

        fixture.Now = fixture.Trial.TrialEndsAtUtc;
        Assert.Equal(TrialLifecycleOutcome.Conflict, await fixture.Conversion.RunAsync(
            fixture.Scope.OrganizationId, fixture.Scope.TenantId, ct));
        fixture.Authority.MissingCurrency = false;
        Assert.Equal(TrialLifecycleOutcome.Applied, await fixture.Conversion.ReconcileAsync(fixture.Scope, fixture.Trial.TrialId, ct));
        var claim = Assert.Single(fixture.Authority.Submitted);
        Assert.Equal(TrialMaintenanceAction.Cancel, claim.Action);
        Assert.All(fixture.Authority.Queried, query => Assert.Equal(claim, query));
        Assert.Equal(TrialLifecycleState.Retained, fixture.Authority.Current.State);
    }

    /// <summary>恢復需權威當下結清且同一名額，不接受期限到達或另一個教會的嘗試。</summary>
    [Fact]
    public async Task Retention_RestoreWithinPeriod_SameSlot()
    {
        var fixture = LifecycleFixture.Retained();
        var ct = CancellationToken.None;
        fixture.Now = fixture.Authority.Current.RetainUntilUtc!.Value.AddTicks(-1);
        var service = new RetentionService(fixture.Authority, () => fixture.Now);

        Assert.Equal(TrialLifecycleOutcome.NotFound,
            await service.RestoreAsync(fixture.Scope with { TenantId = Guid.NewGuid() }, fixture.ActorId, ct));
        fixture.Authority.RecoveryAuthorized = false;
        Assert.Equal(TrialLifecycleOutcome.Forbidden, await service.RestoreAsync(fixture.Scope, fixture.ActorId, ct));
        fixture.Authority.RecoveryAuthorized = true;
        var slot = fixture.Trial.SlotId;
        Assert.Equal(TrialLifecycleOutcome.Applied, await service.RestoreAsync(fixture.Scope, fixture.ActorId, ct));
        Assert.Equal(slot, fixture.Authority.Current.SlotId);
        Assert.Equal(TrialLifecycleState.Active, fixture.Authority.Current.State);

        var expired = LifecycleFixture.Retained();
        expired.Now = expired.Authority.Current.RetainUntilUtc!.Value;
        var expiredService = new RetentionService(expired.Authority, () => expired.Now);
        Assert.Equal(TrialLifecycleOutcome.NotDue, await expiredService.RestoreAsync(expired.Scope, expired.ActorId, ct));
    }

    /// <summary>同一 Channel 另一教會的完整資源仍可使用；只清除已到期的該教會，加上過期 F4 世代拒絕。</summary>
    [Fact]
    public async Task Cleanup_OnlyThisChurchMenus()
    {
        var fixture = LifecycleFixture.Retained();
        var others = LifecycleFixture.Retained(fixture.Trial.ChannelId, fixture.Scope.OrganizationId);
        fixture.Now = fixture.Authority.Current.RetainUntilUtc!.Value;
        var service = new TenantCleanupService(fixture.Authority, () => fixture.Now);
        var ct = CancellationToken.None;
        Assert.Equal(TrialLifecycleOutcome.NotFound, await service.RunAsync(fixture.Scope, Guid.NewGuid(), ct));

        var foreign = Assert.Single(others.Authority.RemainingResources, item => item.Kind == CleanupResourceKind.DeleteMenu);
        fixture.Authority.InvalidManifestItem = foreign;
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RunAsync(fixture.Scope, fixture.Trial.TrialId, ct));
        Assert.Empty(fixture.Authority.ProcessedResources);
        Assert.Contains(foreign, others.Authority.RemainingResources);

        fixture = LifecycleFixture.Retained(fixture.Trial.ChannelId, fixture.Scope.OrganizationId);
        fixture.Now = fixture.Authority.Current.RetainUntilUtc!.Value;
        service = new TenantCleanupService(fixture.Authority, () => fixture.Now);
        fixture.Authority.ChannelInventoryMatches = false;
        Assert.Equal(TrialLifecycleOutcome.Conflict, await service.RunAsync(fixture.Scope, fixture.Trial.TrialId, ct));
        Assert.Equal(CleanupResourceKind.ReleaseSlot, Assert.Single(fixture.Authority.RemainingResources).Kind);
        fixture.Authority.ChannelInventoryMatches = true;
        Assert.Equal(TrialLifecycleOutcome.Applied, await service.RunAsync(fixture.Scope, fixture.Trial.TrialId, ct));
        Assert.Empty(fixture.Authority.RemainingResources);
        Assert.NotEmpty(others.Authority.RemainingResources);
        Assert.Equal(TrialLifecycleState.Retained, others.Authority.Current.State);
        Assert.Equal(TrialLifecycleState.Closed, fixture.Authority.Current.State);
        Assert.All(fixture.Authority.ProcessedResources, item => Assert.Equal(fixture.Scope, item.Scope));
        var processed = fixture.Authority.ProcessedResources;
        Assert.Equal(CleanupResourceKind.ReleaseSlot, processed[processed.Count - 1].Kind);
    }

    /// <summary>故障先記同教會異常、不得提前釋放名額，重試只恢復同清單；同 Channel 他教會不受影響。</summary>
    [Fact]
    public async Task Cleanup_Failure_GoesToAnomaly_NoImpactOthers()
    {
        var fixture = LifecycleFixture.Retained();
        var others = LifecycleFixture.Retained(fixture.Trial.ChannelId, fixture.Scope.OrganizationId);
        fixture.Now = fixture.Authority.Current.RetainUntilUtc!.Value;
        fixture.Authority.FailCleanupAlias = true;
        var service = new TenantCleanupService(fixture.Authority, () => fixture.Now);
        var ct = CancellationToken.None;
        await Assert.ThrowsAsync<IOException>(() => service.RunAsync(fixture.Scope, fixture.Trial.TrialId, ct));
        Assert.Equal(TrialLifecycleState.CleanupPending, fixture.Authority.Current.State);
        var issue = Assert.Single(fixture.Authority.Anomalies);
        Assert.Equal(LifecycleAnomalyKind.CleanupFailed, issue.Kind);
        Assert.Equal(fixture.Scope, issue.Scope);
        Assert.DoesNotContain(fixture.Authority.ProcessedResources, item => item.Kind == CleanupResourceKind.ReleaseSlot);
        Assert.Empty(others.Authority.ProcessedResources);
        Assert.NotEmpty(others.Authority.RemainingResources);

        fixture.Authority.FailCleanupAlias = false;
        Assert.Equal(TrialLifecycleOutcome.Applied, await service.RunAsync(fixture.Scope, fixture.Trial.TrialId, ct));
        Assert.Empty(fixture.Authority.RemainingResources);
        Assert.Single(fixture.Authority.ProcessedResources, item => item.Kind == CleanupResourceKind.ReleaseSlot);
    }

    /// <summary>注入缺世代、原操作、fence、有效租約或 typed resource identity，確認清理前 fail closed。</summary>
    [Theory]
    [InlineData("Generation")]
    [InlineData("TrialGeneration")]
    [InlineData("OperationId")]
    [InlineData("Fence")]
    [InlineData("LeaseExpiresAtUtc")]
    [InlineData("EntityLogicalName")]
    public async Task Cleanup_IncompleteDurableAuthorityPlan_RejectsBeforeResourceSideEffects(string missingField)
    {
        var fixture = LifecycleFixture.Retained();
        fixture.Now = fixture.Authority.Current.RetainUntilUtc!.Value;
        fixture.Authority.RewriteCleanupPlan = plan => PrepareCleanupPlan(plan, missingField, fixture.Now);
        var service = new TenantCleanupService(fixture.Authority, () => fixture.Now);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.RunAsync(fixture.Scope, fixture.Trial.TrialId, CancellationToken.None));

        Assert.Equal(0, fixture.Authority.CleanupResourceCalls);
        Assert.Equal(0, fixture.Authority.CleanupFailureCalls);
        Assert.Empty(fixture.Authority.ProcessedResources);
        Assert.Empty(fixture.Authority.Anomalies);
    }

    /// <summary>缺世代、原操作、fence 或有效租約的換版計畫不得連結新宮格、退役舊宮格或落異常。</summary>
    [Theory]
    [InlineData("Generation")]
    [InlineData("OperationId")]
    [InlineData("Fence")]
    [InlineData("LeaseExpiresAtUtc")]
    public async Task MenuSwap_IncompleteDurableAuthorityPlan_RejectsBeforeMenuSideEffects(string missingField)
    {
        var fixture = new LifecycleFixture();
        Assert.Equal(TrialLifecycleOutcome.Applied, await fixture.Conversion.RunAsync(
            fixture.Scope.OrganizationId, fixture.Scope.TenantId, CancellationToken.None));
        fixture.Authority.RewriteMenuSwapPlan = plan => PrepareMenuSwapPlan(plan, missingField, fixture.Now);
        var service = new TrialMenuSwapService(fixture.Authority, () => fixture.Now);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.RunAsync(fixture.Scope, fixture.Trial.TrialId, CancellationToken.None));

        Assert.Equal(0, fixture.Authority.MenuLinkCalls);
        Assert.Equal(0, fixture.Authority.MenuRetireCalls);
        Assert.Equal(0, fixture.Authority.MenuFailureCalls);
        Assert.True(fixture.Authority.OldMenuAvailable);
        Assert.False(fixture.Authority.NewMenuLinked);
    }

    /// <summary>建立除指定故障外其餘欄位完整的清理候選，使用 reflection 讓測試可先於新增契約欄位編譯。</summary>
    private static TenantCleanupPlan PrepareCleanupPlan(TenantCleanupPlan plan, string missingField, DateTimeOffset nowUtc)
    {
        var trial = SetProperty(plan.Trial, "Generation", 1L);
        plan = plan with { Trial = trial };
        plan = SetProperty(plan, "Generation", 1L);
        plan = SetProperty(plan, "OperationId", Guid.NewGuid());
        plan = SetProperty(plan, "Fence", 1L);
        plan = SetProperty(plan, "LeaseExpiresAtUtc", nowUtc.AddMinutes(10));

        var resources = new CleanupResource[plan.Resources.Count];
        for (var index = 0; index < resources.Length; index++)
            resources[index] = SetProperty(plan.Resources[index], "EntityLogicalName", "account");
        plan = plan with { Resources = Array.AsReadOnly(resources) };

        return missingField switch
        {
            "Generation" => SetProperty(plan, "Generation", 0L),
            "TrialGeneration" => plan with { Trial = SetProperty(plan.Trial, "Generation", 0L) },
            "OperationId" => SetProperty(plan, "OperationId", Guid.Empty),
            "Fence" => SetProperty(plan, "Fence", 0L),
            "LeaseExpiresAtUtc" => SetProperty(plan, "LeaseExpiresAtUtc", nowUtc),
            "EntityLogicalName" => WithEmptyEntityName(plan, resources),
            _ => throw new ArgumentOutOfRangeException(nameof(missingField))
        };
    }

    /// <summary>只移除首筆資源的實體型別，保留其他清冊列作為有效對照。</summary>
    private static TenantCleanupPlan WithEmptyEntityName(TenantCleanupPlan plan, CleanupResource[] resources)
    {
        resources[0] = SetProperty(resources[0], "EntityLogicalName", string.Empty);
        return plan with { Resources = Array.AsReadOnly(resources) };
    }

    /// <summary>建立除指定故障外均完整的換版候選；期限使用 fixture 時計，測試不受系統時間影響。</summary>
    private static TrialMenuSwapPlan PrepareMenuSwapPlan(TrialMenuSwapPlan plan, string missingField, DateTimeOffset nowUtc)
    {
        plan = SetProperty(plan, "Generation", 1L);
        plan = SetProperty(plan, "OperationId", Guid.NewGuid());
        plan = SetProperty(plan, "Fence", 1L);
        plan = SetProperty(plan, "LeaseExpiresAtUtc", nowUtc.AddMinutes(10));

        return missingField switch
        {
            "Generation" => SetProperty(plan, "Generation", 0L),
            "OperationId" => SetProperty(plan, "OperationId", Guid.Empty),
            "Fence" => SetProperty(plan, "Fence", 0L),
            "LeaseExpiresAtUtc" => SetProperty(plan, "LeaseExpiresAtUtc", nowUtc),
            _ => throw new ArgumentOutOfRangeException(nameof(missingField))
        };
    }

    /// <summary>以反射設定尚待新增的 init-only 契約欄位，欄位不存在時測試會明確失敗而非編譯失敗。</summary>
    private static T SetProperty<T>(T target, string propertyName, object value)
    {
        var property = typeof(T).GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public);
        Assert.NotNull(property);
        object boxed = target!;
        property!.SetValue(boxed, value);
        return (T)boxed;
    }

    /// <summary>
    /// 同組織、同 Channel 的兩教會經同一 Core 服務同時進入，A 等待外部連結解除時 B 可完整清理，
    /// A 重入須取得進行中，等原操作排空後兩教會各只釋放原名額。
    /// </summary>
    [Fact]
    public async Task Cleanup_ParallelTenants_DrainIndependentScopes()
    {
        var first = LifecycleFixture.Retained();
        var second = LifecycleFixture.Retained(first.Trial.ChannelId, first.Scope.OrganizationId);
        var now = first.Authority.Current.RetainUntilUtc!.Value;
        var authority = new SharedChannelCleanupFake(first, second);
        var service = new TenantCleanupService(authority, () => now);
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        authority.PauseBeforeUnlink = async () =>
        {
            entered.TrySetResult(true);
            await release.Task;
        };

        var ct = CancellationToken.None;
        var firstRun = service.RunAsync(first.Scope, first.Trial.TrialId, ct);
        try
        {
            Assert.Same(entered.Task, await Task.WhenAny(entered.Task, firstRun));
            Assert.Equal(TrialLifecycleOutcome.Processing, await service.RunAsync(first.Scope, first.Trial.TrialId, ct));
            Assert.Equal(TrialLifecycleOutcome.Applied, await service.RunAsync(second.Scope, second.Trial.TrialId, ct));
            Assert.Empty(first.Authority.ProcessedResources);
            Assert.Empty(second.Authority.RemainingResources);
            Assert.Equal(second.Trial.SlotId, Assert.Single(second.Authority.ProcessedResources,
                resource => resource.Kind == CleanupResourceKind.ReleaseSlot).ResourceId);
        }
        finally
        {
            release.TrySetResult(true);
            await firstRun;
        }

        Assert.Equal(TrialLifecycleOutcome.Applied, await firstRun);
        Assert.Empty(first.Authority.RemainingResources);
        Assert.Equal(first.Trial.SlotId, Assert.Single(first.Authority.ProcessedResources,
            resource => resource.Kind == CleanupResourceKind.ReleaseSlot).ResourceId);
    }

    /// <summary>驗證前缺乏目的地時維持舊宮格；連結及逐一覆核完成才退役舊宮格，重跑不會再次刪除。</summary>
    [Fact]
    public async Task Trial_Conversion_MenuSwappedNoGap()
    {
        var fixture = new LifecycleFixture();
        var ct = CancellationToken.None;
        Assert.Equal(TrialLifecycleOutcome.Applied,
            await fixture.Conversion.RunAsync(fixture.Scope.OrganizationId, fixture.Scope.TenantId, ct));
        var menus = new TrialMenuSwapService(fixture.Authority);
        fixture.Authority.MenuDestinationReady = false;
        Assert.Equal(TrialLifecycleOutcome.Processing, await menus.RunAsync(fixture.Scope, fixture.Trial.TrialId, ct));
        Assert.True(fixture.Authority.OldMenuAvailable);
        Assert.False(fixture.Authority.NewMenuLinked);

        fixture.Authority.MenuDestinationReady = true;
        fixture.Authority.CannotVerifyNewLinks = true;
        Assert.Equal(TrialLifecycleOutcome.Unknown, await menus.RunAsync(fixture.Scope, fixture.Trial.TrialId, ct));
        Assert.True(fixture.Authority.OldMenuAvailable);
        Assert.Equal(LifecycleAnomalyKind.MenuSwapFailed, Assert.Single(fixture.Authority.Anomalies).Kind);

        fixture.Authority.CannotVerifyNewLinks = false;
        Assert.Equal(TrialLifecycleOutcome.Applied, await menus.RunAsync(fixture.Scope, fixture.Trial.TrialId, ct));
        Assert.True(fixture.Authority.NewMenuLinked);
        Assert.False(fixture.Authority.OldMenuAvailable);
        Assert.Equal(TrialLifecycleOutcome.AlreadyApplied, await menus.RunAsync(fixture.Scope, fixture.Trial.TrialId, ct));
        Assert.Equal(1, fixture.Authority.MenuRetirements);
    }
}
