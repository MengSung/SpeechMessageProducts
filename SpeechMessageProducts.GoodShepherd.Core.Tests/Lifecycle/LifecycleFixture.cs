/*
 * 檔案整體說明
 *
 * 目的與定位：提供 G4-2 試用生命週期測試的合成權威、銀行及宮格替身，沒有任何實際帳戶、使用者或外部環境。
 *
 * 主要功能與流程：以同一鎖保護每個測試的資料快照及 claim，模擬 P/C 互斥、原單寫入終態、保留、
 * 原資源作用及同版本確認。測試可注入已送出後延遲、缺幣別、撤權或刪除失敗；清理依實際資源順序驗證。
 *
 * 使用邊界與維護：替身只屬單一測試，沒有 Session、長效計時器、連線或全域資料。呼叫端提供的測試
 * 閘門須由測試排空。資料集合保存有限合成動作，並以唯讀投影驗證是否誤跨同 Channel 的別間教會。
 */
using SpeechMessageProducts.GoodShepherd.Core.Lifecycle;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Lifecycle;

/// <summary>每個測試獨有的可控 UTC 時計、正式識別與短命合成權威。</summary>
internal sealed class LifecycleFixture
{
    /// <summary>初始化合成試用及權威資源。同 Channel 可建立獨立 fixture 模擬跨教會共享。</summary>
    internal LifecycleFixture(Guid? channelId = null, Guid? organizationId = null)
    {
        Trial = new TrialLifecycleSnapshot(new LifecycleScope(organizationId ?? Guid.NewGuid(), Guid.NewGuid()), Guid.NewGuid(), Guid.NewGuid(),
            channelId ?? Guid.NewGuid(), "GS2TestOriginal01", 1m, "TWD", Now, null, "1", TrialLifecycleState.Trial)
            { PaymentProfileId = Guid.NewGuid(), Generation = 1 };
        Authority = new LifecycleAuthorityFake(Trial, ActorId);
        Conversion = new TrialConversionService(Authority, Authority, () => Now);
    }

    /// <summary>每個測試可以推進時計，注入假時間不建立 timer。</summary>
    internal DateTimeOffset Now { get; set; } = new(2026, 12, 6, 0, 0, 0, TimeSpan.Zero);

    /// <summary>由該測試權威承認的合成同工。</summary>
    internal Guid ActorId { get; } = Guid.NewGuid();

    /// <summary>固定測試教會及原試用範圍。</summary>
    internal LifecycleScope Scope => Trial.Scope;

    /// <summary>只保存本測試的原始正式快照，核對原名額、原號與時間。</summary>
    internal TrialLifecycleSnapshot Trial { get; }

    /// <summary>同一測試的資料層及銀行替身，由測試持有。</summary>
    internal LifecycleAuthorityFake Authority { get; }

    /// <summary>以合成資料與時鐘執行真實核心流程。</summary>
    internal TrialConversionService Conversion { get; }

    /// <summary>建構已保留、仍持有原名額的合成測試案例。</summary>
    internal static LifecycleFixture Retained(Guid? channelId = null, Guid? organizationId = null)
    {
        var fixture = new LifecycleFixture(channelId, organizationId);
        fixture.Authority.Current = fixture.Trial with
        {
            State = TrialLifecycleState.Retained,
            Version = "2",
            RetainUntilUtc = fixture.Now.AddDays(30),
        };
        return fixture;
    }
}

/// <summary>模擬單一教會的耐久權威及銀行，由測試本身擁有，沒有真實資源需要清理。</summary>
internal sealed class LifecycleAuthorityFake : ITrialMaintenanceStore, ITrialMaintenanceGateway, IRetentionStore,
    ITenantCleanupAuthority, ITrialMenuSwapAuthority
{
    private readonly object _gate = new();
    private readonly Guid _actor;
    private readonly CleanupResource[] _resources;
    private readonly HashSet<CleanupResource> _remaining;
    private readonly List<CleanupResource> _processed = [];
    private readonly List<TrialMaintenanceClaim> _submitted = [];
    private readonly List<TrialMaintenanceClaim> _queried = [];
    private readonly List<LifecycleAnomaly> _anomalies = [];
    private Guid? _cleanupClaim;
    private readonly Guid _oldMenu = Guid.NewGuid();
    private readonly Guid _newMenu = Guid.NewGuid();
    private readonly Guid _swapId = Guid.NewGuid();
    private TrialMaintenanceClaim? _claim;
    private TrialLifecycleOutcome? _terminal;

    /// <summary>建立限定教會、原案、名額及資源的合成權威。</summary>
    internal LifecycleAuthorityFake(TrialLifecycleSnapshot trial, Guid actor)
    {
        Current = trial;
        _actor = actor;
        _resources =
        [
            Resource(CleanupResourceKind.ReleaseSlot, trial.SlotId),
            Resource(CleanupResourceKind.DeleteMenu, _oldMenu),
            Resource(CleanupResourceKind.DeleteAlias, Guid.NewGuid()),
            Resource(CleanupResourceKind.CancelJob, Guid.NewGuid()),
            Resource(CleanupResourceKind.UnlinkMenu, Guid.NewGuid()),
        ];
        _remaining = new HashSet<CleanupResource>(_resources);

        CleanupResource Resource(CleanupResourceKind kind, Guid id) =>
            new CleanupResource(trial.Scope, trial.TrialId, trial.ChannelId, trial.SlotId, kind, id)
            {
                EntityLogicalName = kind switch
                {
                    CleanupResourceKind.UnlinkMenu or CleanupResourceKind.DeleteMenu => "new_menuset",
                    CleanupResourceKind.CancelJob => "asyncoperation",
                    CleanupResourceKind.DeleteAlias => "new_alias",
                    CleanupResourceKind.ReleaseSlot => "account",
                    _ => throw new ArgumentOutOfRangeException(nameof(kind))
                }
            };
    }

    /// <summary>讀回本案例唯一資料列；狀態操作在替身鎖內發布，fixture 初始化時可設定。</summary>
    internal TrialLifecycleSnapshot Current { get; set; }

    /// <summary>在送出後阻塞，供測試注入真實並行時序且必須於測試中排空。</summary>
    internal Func<Task>? BlockSubmission { get; set; }

    /// <summary>只供故障注入：在權威回傳首次 claim 前改寫欄位，確認 Core 不會在缺 fence 時呼叫銀行。</summary>
    internal Func<TrialMaintenanceClaim, TrialMaintenanceClaim>? RewriteMaintenanceClaim { get; set; }

    /// <summary>在第一次命令已傳送後模擬網路逾時，不能將未見回覆當成未送出。</summary>
    internal bool TimeoutAfterSubmit { get; set; }

    /// <summary>由合成銀行給出符合原單完整關聯的已知拒絕代碼。</summary>
    internal bool KnownRejection { get; set; }

    /// <summary>注入缺少幣別的已驗回應，模擬待查狀態。</summary>
    internal bool MissingCurrency { get; set; }

    /// <summary>注入供應商切換商戶設定的跨商戶回應。</summary>
    internal bool WrongPaymentProfile { get; set; }

    /// <summary>決定本案例是否具有同教會授權及結算。</summary>
    internal bool RecoveryAuthorized { get; set; } = true;

    /// <summary>使原案 alias 操作拋出技術故障，避免提前完成其他步驟。</summary>
    internal bool FailCleanupAlias { get; set; }

    /// <summary>額外注入來自其他租戶或重複的權限錯誤清冊項目。</summary>
    internal CleanupResource? InvalidManifestItem { get; set; }

    /// <summary>測試可破壞權威回傳的清理計畫，以確認服務在外部資源操作前拒絕不完整 fence。</summary>
    internal Func<TenantCleanupPlan, TenantCleanupPlan>? RewriteCleanupPlan { get; set; }

    /// <summary>測試可破壞權威換版計畫，以確認失效世代或租約不會連結或退役宮格。</summary>
    internal Func<TrialMenuSwapPlan, TrialMenuSwapPlan>? RewriteMenuSwapPlan { get; set; }

    /// <summary>觀察清理權威收到的資源操作數，判定計畫驗證是否先於所有外部副作用。</summary>
    internal int CleanupResourceCalls { get; private set; }

    /// <summary>觀察清理權威收到的異常寫入數，無效計畫不得被記成可執行失敗。</summary>
    internal int CleanupFailureCalls { get; private set; }

    /// <summary>觀察換版權威收到的目的宮格連結數。</summary>
    internal int MenuLinkCalls { get; private set; }

    /// <summary>觀察換版權威收到的原宮格退役數。</summary>
    internal int MenuRetireCalls { get; private set; }

    /// <summary>觀察換版權威收到的異常寫入數。</summary>
    internal int MenuFailureCalls { get; private set; }

    /// <summary>模擬 Channel 實際宮格數仍不一致，避免把名額提早釋放。</summary>
    internal bool ChannelInventoryMatches { get; set; } = true;

    /// <summary>模擬無法完成全部新宮格與 alias 連結的權威證據。</summary>
    internal bool CannotVerifyNewLinks { get; set; }

    /// <summary>模擬後續正式版目的地是否已完成準備。</summary>
    internal bool MenuDestinationReady { get; set; } = true;

    /// <summary>舊宮格退役前始終維持可用。</summary>
    internal bool OldMenuAvailable { get; private set; } = true;

    /// <summary>正式宮格是否已連結並驗證。</summary>
    internal bool NewMenuLinked { get; private set; }

    /// <summary>確認同鍵重試不重複退役宮格。</summary>
    internal int MenuRetirements { get; private set; }

    /// <summary>取得已排空測試的實際提交快照。</summary>
    internal IReadOnlyList<TrialMaintenanceClaim> Submitted { get { lock (_gate) return _submitted.ToArray(); } }

    /// <summary>取得已排空測試的實際查詢快照。</summary>
    internal IReadOnlyList<TrialMaintenanceClaim> Queried { get { lock (_gate) return _queried.ToArray(); } }

    /// <summary>取得同案已記錄的異常快照。</summary>
    internal IReadOnlyList<LifecycleAnomaly> Anomalies { get { lock (_gate) return _anomalies.ToArray(); } }

    /// <summary>取得未完成資源的本次合成快照。</summary>
    internal IReadOnlyList<CleanupResource> RemainingResources { get { lock (_gate) return _remaining.ToArray(); } }

    /// <summary>取得已套用的動作，避免把冪等重入誤判為重複卸載。</summary>
    internal IReadOnlyList<CleanupResource> ProcessedResources { get { lock (_gate) return _processed.ToArray(); } }

    /// <summary>以同一權威鎖取得 P 或 C 不可換指令的唯一送出權。</summary>
    public Task<TrialClaimResult> ClaimAsync(LifecycleScope scope, TrialMaintenanceAction action, Guid? actorId,
        DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (scope != Current.Scope)
                return Task.FromResult(new TrialClaimResult(TrialLifecycleOutcome.NotFound));
            if (action == TrialMaintenanceAction.Cancel && actorId != _actor)
                return Task.FromResult(new TrialClaimResult(TrialLifecycleOutcome.Forbidden));
            if (_claim is { } existing)
                return Task.FromResult(existing.Action != action
                    ? new TrialClaimResult(TrialLifecycleOutcome.Conflict)
                    : _terminal is { } terminal ? new TrialClaimResult(PriorOutcome(terminal))
                    : new TrialClaimResult(TrialLifecycleOutcome.Processing, existing));
            if (Current.State != TrialLifecycleState.Trial ||
                (action == TrialMaintenanceAction.Capture ? nowUtc < Current.TrialEndsAtUtc : nowUtc >= Current.TrialEndsAtUtc))
                return Task.FromResult(new TrialClaimResult(TrialLifecycleOutcome.NotDue));

            _claim = new TrialMaintenanceClaim(Current, Guid.NewGuid(), action)
            {
                OperationId = Guid.NewGuid(),
                Generation = Current.Generation,
                Fence = 1,
                LeaseExpiresAtUtc = DateTimeOffset.MaxValue
            };
            if (RewriteMaintenanceClaim is not null)
                _claim = RewriteMaintenanceClaim(_claim);
            Current = Current with { State = TrialLifecycleState.MaintenancePending, Version = "2" };
            return Task.FromResult(new TrialClaimResult(TrialLifecycleOutcome.Processing, _claim, MaySubmit: true));
        }
    }

    /// <summary>只回讀同教會同世代的未完成 claim，沒有發送許可。</summary>
    public Task<TrialMaintenanceClaim?> ReadPendingClaimAsync(LifecycleScope scope, Guid trialId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
            return Task.FromResult(scope == Current.Scope && trialId == Current.TrialId && _terminal is null ? _claim : null);
    }

    /// <summary>以同一 claim 寫入原案終態，先前成功永久禁止後續未知或其他意圖覆寫。</summary>
    public Task<TrialLifecycleOutcome> RecordAsync(TrialMaintenanceClaim claim, TrialLifecycleOutcome outcome, TrialBankEvidence? evidence,
        DateTimeOffset? retainUntilUtc, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_claim != claim)
                return Task.FromResult(TrialLifecycleOutcome.Conflict);
            if (_terminal is { } terminal)
                return Task.FromResult(PriorOutcome(terminal));

            if (outcome == TrialLifecycleOutcome.Unknown)
            {
                var anomaly = new LifecycleAnomaly(claim.Trial.Scope, claim.Trial.TrialId, LifecycleAnomalyKind.MaintenanceUnknown);
                if (!_anomalies.Contains(anomaly))
                    _anomalies.Add(anomaly);
                return Task.FromResult(outcome);
            }

            var state = (claim.Action, outcome) switch
            {
                (TrialMaintenanceAction.Capture, TrialLifecycleOutcome.Applied) => TrialLifecycleState.Active,
                (TrialMaintenanceAction.Capture, TrialLifecycleOutcome.Rejected) => TrialLifecycleState.Delinquent,
                (TrialMaintenanceAction.Cancel, TrialLifecycleOutcome.Applied) => TrialLifecycleState.Retained,
                (TrialMaintenanceAction.Cancel, TrialLifecycleOutcome.Rejected) => TrialLifecycleState.Trial,
                _ => throw new InvalidOperationException("Invalid synthetic payment terminal state."),
            };
            Current = Current with { State = state, RetainUntilUtc = retainUntilUtc, Version = "3" };
            _terminal = outcome;
            return Task.FromResult(outcome);
        }
    }

    /// <summary>記錄合成一次銀行維護，測試嘗試重複送出會獨立計數。</summary>
    public async Task<TrialBankEvidence?> SubmitAsync(TrialMaintenanceClaim claim, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
            _submitted.Add(claim);
        if (BlockSubmission is { } pause)
            await pause();
        if (TimeoutAfterSubmit)
            throw new TimeoutException("Synthetic payment timeout after dispatch.");

        return Evidence(claim);
    }

    /// <summary>記錄每次受控原單查詢並回傳相同合成商戶的證據。</summary>
    public Task<TrialBankEvidence?> QueryAsync(TrialMaintenanceClaim claim, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
            _queried.Add(claim);
        return Task.FromResult<TrialBankEvidence?>(Evidence(claim));
    }

    /// <summary>只讀本案，不會把另間教會的快照用於恢復。</summary>
    public Task<TrialLifecycleSnapshot?> ReadAsync(LifecycleScope scope, Guid actorId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
            return Task.FromResult(scope == Current.Scope && actorId == _actor ? Current : null);
    }

    /// <summary>確認期內狀態及同工授權，恢復只保留過去同一名額。</summary>
    public Task<TrialLifecycleOutcome> TryRestoreAsync(TrialLifecycleSnapshot expected, Guid actorId,
        DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (actorId != _actor || !RecoveryAuthorized)
                return Task.FromResult(TrialLifecycleOutcome.Forbidden);
            if (expected != Current || Current.State != TrialLifecycleState.Retained || nowUtc >= Current.RetainUntilUtc)
                return Task.FromResult(TrialLifecycleOutcome.Conflict);

            Current = Current with { State = TrialLifecycleState.Active, Version = "4" };
            return Task.FromResult(TrialLifecycleOutcome.Applied);
        }
    }

    /// <summary>固定原案、期限與完整清單，重試讀取合成相同計畫。</summary>
    public Task<TenantCleanupClaimResult> ClaimCleanupAsync(LifecycleScope scope, Guid expectedTrialId, DateTimeOffset nowUtc,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (scope != Current.Scope || expectedTrialId != Current.TrialId)
                return Task.FromResult(new TenantCleanupClaimResult(TrialLifecycleOutcome.NotFound));
            if (Current.State == TrialLifecycleState.Closed)
                return Task.FromResult(new TenantCleanupClaimResult(TrialLifecycleOutcome.AlreadyApplied));
            if (Current.State is not (TrialLifecycleState.Retained or TrialLifecycleState.CleanupPending) ||
                nowUtc < Current.RetainUntilUtc)
                return Task.FromResult(new TenantCleanupClaimResult(TrialLifecycleOutcome.NotDue));

            if (_cleanupClaim.HasValue)
                return Task.FromResult(new TenantCleanupClaimResult(TrialLifecycleOutcome.Processing));

            var claim = Guid.NewGuid();
            _cleanupClaim = claim;
            Current = Current with { State = TrialLifecycleState.CleanupPending, Version = "5" };
            var resources = InvalidManifestItem is { } invalid ? _resources.Append(invalid).ToArray() : _resources;
            var plan = new TenantCleanupPlan(Current, claim, Array.AsReadOnly(resources))
            {
                Generation = Current.Generation,
                OperationId = Guid.NewGuid(),
                Fence = 1,
                LeaseExpiresAtUtc = DateTimeOffset.MaxValue
            };
            if (RewriteCleanupPlan is { } rewrite)
                plan = rewrite(plan);
            return Task.FromResult(new TenantCleanupClaimResult(TrialLifecycleOutcome.Processing, plan));
        }
    }

    /// <summary>只套用本案擁有且屬於目前清單的資源；原名額必須為最後處理。</summary>
    public Task<TrialLifecycleOutcome> ProcessResourceAsync(TenantCleanupPlan plan, CleanupResource resource,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CleanupResourceCalls++;
        lock (_gate)
        {
            if (plan.ClaimId != _cleanupClaim || plan.Trial != Current || !_resources.Contains(resource))
                return Task.FromResult(TrialLifecycleOutcome.Conflict);
            if (FailCleanupAlias && resource.Kind == CleanupResourceKind.DeleteAlias)
                throw new IOException("Synthetic alias cleanup fault.");
            if (!_remaining.Contains(resource))
                return Task.FromResult(TrialLifecycleOutcome.AlreadyApplied);
            if (resource.Kind == CleanupResourceKind.ReleaseSlot && (_remaining.Count != 1 || !ChannelInventoryMatches))
                return Task.FromResult(TrialLifecycleOutcome.Conflict);

            _remaining.Remove(resource);
            _processed.Add(resource);
            if (resource.Kind == CleanupResourceKind.ReleaseSlot)
            {
                Current = Current with { State = TrialLifecycleState.Closed, Version = "6" };
                _cleanupClaim = null;
            }
            return Task.FromResult(TrialLifecycleOutcome.Applied);
        }
    }

    /// <summary>只記原案及該步驟的異常，不能修改另一教會的資源。</summary>
    public Task RecordCleanupFailureAsync(TenantCleanupPlan plan, LifecycleAnomaly anomaly, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CleanupFailureCalls++;
        lock (_gate)
        {
            if (plan.ClaimId == _cleanupClaim && anomaly.Scope == Current.Scope)
            {
                _anomalies.Add(anomaly);
                _cleanupClaim = null;
            }
        }

        return Task.CompletedTask;
    }

    /// <summary>正式宮格確實可用才回傳同案換版準備。</summary>
    public Task<TrialMenuSwapClaim> PrepareDestinationAsync(LifecycleScope scope, Guid trialId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (scope != Current.Scope || trialId != Current.TrialId || Current.State != TrialLifecycleState.Active)
            return Task.FromResult(new TrialMenuSwapClaim(TrialLifecycleOutcome.NotFound));
        if (!OldMenuAvailable)
            return Task.FromResult(new TrialMenuSwapClaim(TrialLifecycleOutcome.AlreadyApplied));
        if (!MenuDestinationReady)
            return Task.FromResult(new TrialMenuSwapClaim(TrialLifecycleOutcome.Processing));

        var plan = new TrialMenuSwapPlan(scope, trialId, Current.SlotId, Current.ChannelId, _swapId, _oldMenu, _newMenu)
        {
            Generation = Current.Generation,
            OperationId = Guid.NewGuid(),
            Fence = 1,
            LeaseExpiresAtUtc = DateTimeOffset.MaxValue
        };
        if (RewriteMenuSwapPlan is { } rewrite)
            plan = rewrite(plan);
        return Task.FromResult(new TrialMenuSwapClaim(TrialLifecycleOutcome.Processing, plan));
    }

    /// <summary>新目的地取得可確認連結之前，保持舊宮格可用。</summary>
    public Task<TrialLifecycleOutcome> LinkAndVerifyAsync(TrialMenuSwapPlan plan, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        MenuLinkCalls++;
        if (!MenuDestinationReady || plan.SwapId != _swapId || !OldMenuAvailable)
            return Task.FromResult(TrialLifecycleOutcome.Conflict);
        if (CannotVerifyNewLinks)
            return Task.FromResult(TrialLifecycleOutcome.Unknown);

        NewMenuLinked = true;
        return Task.FromResult(TrialLifecycleOutcome.Applied);
    }

    /// <summary>以同一試用範圍留下舊版宮格直到所有連結驗證成功。</summary>
    public Task<TrialLifecycleOutcome> RetireOriginalAsync(TrialMenuSwapPlan plan, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        MenuRetireCalls++;
        if (!NewMenuLinked || !MenuDestinationReady || plan.SwapId != _swapId)
            return Task.FromResult(TrialLifecycleOutcome.Conflict);

        OldMenuAvailable = false;
        MenuRetirements++;
        return Task.FromResult(TrialLifecycleOutcome.Applied);
    }

    /// <summary>在測試範圍內保存同一異常，不觸發任何真正通知。</summary>
    public Task RecordSwapFailureAsync(TrialMenuSwapPlan plan, LifecycleAnomaly anomaly, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        MenuFailureCalls++;
        lock (_gate)
        {
            if (plan.SwapId == _swapId && anomaly.Scope == Current.Scope)
                _anomalies.Add(anomaly);
        }

        return Task.CompletedTask;
    }

    /// <summary>已確定拒絕重播仍為拒絕，只有已完成的有利終態可回報先前成功。</summary>
    private static TrialLifecycleOutcome PriorOutcome(TrialLifecycleOutcome terminal) =>
        terminal == TrialLifecycleOutcome.Applied ? TrialLifecycleOutcome.AlreadyApplied : terminal;

    /// <summary>回傳假銀行已驗原單，缺幣測試留空而非推測幣別，已知拒絕同時帶確定代碼。</summary>
    private TrialBankEvidence Evidence(TrialMaintenanceClaim claim) =>
        new(true, claim.Trial.OriginalOrderNumber, claim.Action, claim.Trial.Amount, MissingCurrency ? null : "TWD",
            KnownRejection ? TrialBankState.ExplicitlyRejected :
                claim.Action == TrialMaintenanceAction.Capture ? TrialBankState.Captured : TrialBankState.Cancelled,
            KnownRejection, KnownRejection ? "F" : "S", KnownRejection ? "E0602" : "S0000")
            { PaymentProfileId = WrongPaymentProfile ? Guid.NewGuid() : claim.Trial.PaymentProfileId };
}

/// <summary>經單一清理權威分派同 Channel 的兩個合成教會。只在一個測試內保存固定對象及由測試排空的閘門。</summary>
internal sealed class SharedChannelCleanupFake(LifecycleFixture first, LifecycleFixture second) : ITenantCleanupAuthority
{
    /// <summary>只將第一教會的合成解除連結停住，測試在 finally 釋放，沒有額外 timer 或工作。</summary>
    internal Func<Task>? PauseBeforeUnlink { get; set; }

    /// <summary>由教會加組織完整決定分派，未知範圍返回無權威資料。</summary>
    public Task<TenantCleanupClaimResult> ClaimCleanupAsync(LifecycleScope scope, Guid expectedTrialId, DateTimeOffset nowUtc,
        CancellationToken cancellationToken) =>
        Find(scope)?.ClaimCleanupAsync(scope, expectedTrialId, nowUtc, cancellationToken) ??
        Task.FromResult(new TenantCleanupClaimResult(TrialLifecycleOutcome.NotFound));

    /// <summary>控制第一教會在原案動作前停住，第二教會可以繼續；每個資源仍由原權威重驗。</summary>
    public async Task<TrialLifecycleOutcome> ProcessResourceAsync(TenantCleanupPlan plan, CleanupResource resource,
        CancellationToken cancellationToken)
    {
        if (plan.Trial.Scope == first.Scope && resource.Kind == CleanupResourceKind.UnlinkMenu && PauseBeforeUnlink is { } pause)
            await pause();

        return await (Find(plan.Trial.Scope)?.ProcessResourceAsync(plan, resource, cancellationToken) ??
            Task.FromResult(TrialLifecycleOutcome.NotFound));
    }

    /// <summary>失敗資料只交回精確教會的權威測試替身，不會累積到 Channel 共用清單。</summary>
    public Task RecordCleanupFailureAsync(TenantCleanupPlan plan, LifecycleAnomaly anomaly, CancellationToken cancellationToken) =>
        Find(plan.Trial.Scope)?.RecordCleanupFailureAsync(plan, anomaly, cancellationToken) ?? Task.CompletedTask;

    /// <summary>只映射兩組穩定的完整測試範圍，沒有查不到時的跨教會 fallback。</summary>
    private LifecycleAuthorityFake? Find(LifecycleScope scope) =>
        scope == first.Scope ? first.Authority : scope == second.Scope ? second.Authority : null;
}
