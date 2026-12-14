/*
 * 檔案整體說明
 * 已驗同原單明確拒絕允許缺幣別，但明示異幣仍屬未知。成功或取消須明示一致的幣別。
 *
 * 目的與定位：G4-2 試用期滿立即請款與停止原單的協調器；G1-3 既有 F4 入口可在驗證固定產品與教會後注入。
 *
 * 主要功能與流程：期限工作只請款，已驗同工要求只停止。權威以同原試用世代與商戶單原子鎖定一種命令，
 * 只有首次持有者送出。驗簽、命令、原單、金額及明示幣別吻合才接受終態，未知固定查原單並交權威異常及排程。
 *
 * 使用邊界與維護：沒有登入、Session、商戶秘密或持有跨請求的租約；銀行及資料層是各次 I/O 唯一擁有者。
 * 呼叫端取消交回原取消，已占用的原單由耐久查詢恢復；技術故障保留實際例外並寫入受控異常。
 * 不建立新付款、不重送維護，不以已確認請款為由直接開新單；只原子排定後續正式版及 REGULAR 意圖。
 */
using System;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessageProducts.GoodShepherd.Core.Activation;

namespace SpeechMessageProducts.GoodShepherd.Core.Lifecycle;

/// <summary>處理以同商戶原單為主的唯一維護及付費確認，只有權威資料層確認狀態後才回報成功。</summary>
/// <param name="store">掌管資料庫 CAS、單次送出權及原單恢復意圖的權威邊界。</param>
/// <param name="gateway">依伺服器驗證的商戶設定執行單次維護及原單查詢，擁有網路資源。</param>
/// <param name="utcNow">提供主機 UTC 當下時間，測試可用合成時鐘。</param>
public sealed class TrialConversionService(ITrialMaintenanceStore store, ITrialMaintenanceGateway gateway,
    Func<DateTimeOffset> utcNow) : ITrialExpiryProcessor
{
    /// <summary>G1-3 既有 F4 到期處理器呼叫此契約；未知依已保存原單查詢工作恢復。</summary>
    public Task ProcessAsync(Guid organizationId, Guid tenantId, CancellationToken cancellationToken) =>
        RunAsync(organizationId, tenantId, cancellationToken);

    /// <summary>由已驗 F4 到期範圍採用 P，仍須透過權威查同教會、試用期限及原單。</summary>
    public Task<TrialLifecycleOutcome> RunAsync(Guid organizationId, Guid tenantId, CancellationToken cancellationToken) =>
        ExecuteAsync(new LifecycleScope(organizationId, tenantId), TrialMaintenanceAction.Capture, null, cancellationToken);

    /// <summary>由外圍已驗同工明示停止，權威於占用交易重查當下權限及原案，並且只用 C。</summary>
    public Task<TrialLifecycleOutcome> StopAsync(LifecycleScope scope, Guid authenticatedActorId, CancellationToken cancellationToken) =>
        ExecuteAsync(scope, TrialMaintenanceAction.Cancel, authenticatedActorId, cancellationToken);

    /// <summary>
    /// F4 單一查詢工作專用；以精確教會及試用世代查原 claim，永遠不能觸發新的 P/C 送出。
    /// 權威應控制重試間隔及追查次數，仍無法確認則保留異常且不進行有副作用的流程。
    /// </summary>
    public async Task<TrialLifecycleOutcome> ReconcileAsync(LifecycleScope scope, Guid trialId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!scope.IsValid || trialId == Guid.Empty)
            return TrialLifecycleOutcome.Invalid;

        var claim = await store.ReadPendingClaimAsync(scope, trialId, cancellationToken).ConfigureAwait(false);
        if (claim is null)
            return TrialLifecycleOutcome.NotFound;
        ValidateClaim(claim, scope, claim.Action);
        if (claim.Trial.TrialId != trialId)
            throw new InvalidOperationException("The trial reconciliation claim belongs to an unexpected generation.");

        return await ResolveAsync(claim, maySubmit: false, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>只相信權威 CAS 產生的一次性佔用，已嘗試時查原單，不發送第二個維護操作。</summary>
    private async Task<TrialLifecycleOutcome> ExecuteAsync(LifecycleScope scope, TrialMaintenanceAction action, Guid? actorId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!scope.IsValid || actorId == Guid.Empty)
            return TrialLifecycleOutcome.Invalid;

        var now = utcNow().ToUniversalTime();
        var result = await store.ClaimAsync(scope, action, actorId, now, cancellationToken).ConfigureAwait(false);
        if (result.Claim is not { } claim)
        {
            if (result.MaySubmit)
                throw new InvalidOperationException("A trial maintenance submission grant contains no original claim.");
            return result.Outcome;
        }

        ValidateClaim(claim, scope, action);
        if (result.MaySubmit && claim.LeaseExpiresAtUtc <= now)
            throw new InvalidOperationException("The trial maintenance submission lease is no longer valid.");
        if (result.Outcome != TrialLifecycleOutcome.Processing ||
            (result.MaySubmit && action == TrialMaintenanceAction.Capture && now < claim.Trial.TrialEndsAtUtc))
            throw new InvalidOperationException("The trial maintenance claim was returned outside its authority contract.");

        return await ResolveAsync(claim, result.MaySubmit, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>先處理唯一送出或查詢，再以原 claim 原子記錄證據。未知送出回覆也保存原文並嘗試查同原單。</summary>
    private async Task<TrialLifecycleOutcome> ResolveAsync(TrialMaintenanceClaim claim, bool maySubmit, CancellationToken ct)
    {
        if (maySubmit)
        {
            var submitted = await ReadEvidenceAsync(claim, submit: true, ct).ConfigureAwait(false);
            var decision = Classify(claim, submitted);
            var recorded = await RecordAsync(claim, decision, submitted, ct).ConfigureAwait(false);
            if (recorded != TrialLifecycleOutcome.Unknown || decision != TrialLifecycleOutcome.Unknown)
                return recorded;
        }

        var queried = await ReadEvidenceAsync(claim, submit: false, ct).ConfigureAwait(false);
        return await RecordAsync(claim, Classify(claim, queried), queried, ct).ConfigureAwait(false);
    }

    /// <summary>記錄真實技術故障的原單異常，兩層均失敗時保留當前異常與寫入故障，以利統一報警。</summary>
    private async Task<TrialBankEvidence?> ReadEvidenceAsync(TrialMaintenanceClaim claim, bool submit, CancellationToken ct)
    {
        try
        {
            return submit
                ? await gateway.SubmitAsync(claim, ct).ConfigureAwait(false)
                : await gateway.QueryAsync(claim, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception failure)
        {
            try
            {
                await store.RecordAsync(claim, TrialLifecycleOutcome.Unknown, null, null, ct).ConfigureAwait(false);
            }
            catch (Exception outboxFailure)
            {
                throw new AggregateException("Trial maintenance and its anomaly record failed.", failure, outboxFailure);
            }

            throw;
        }
    }

    /// <summary>權威確認 C 成功的同一次交易必須保存 30 天保留期限；晚到結果不得覆寫已提交狀態。</summary>
    private Task<TrialLifecycleOutcome> RecordAsync(TrialMaintenanceClaim claim, TrialLifecycleOutcome outcome,
        TrialBankEvidence? evidence, CancellationToken ct)
    {
        DateTimeOffset? retainUntil = outcome == TrialLifecycleOutcome.Applied && claim.Action == TrialMaintenanceAction.Cancel
            ? utcNow().ToUniversalTime().AddDays(30) : null;
        // 任何不可與同原商戶單關聯的回應，連供應商原文也不能放入本教會的異常列。
        var currentEvidence = evidence is { Authenticated: true } &&
            evidence.PaymentProfileId == claim.Trial.PaymentProfileId &&
            string.Equals(evidence.OrderNumber, claim.Trial.OriginalOrderNumber, StringComparison.Ordinal)
            ? evidence : null;
        return store.RecordAsync(claim, outcome, currentEvidence, retainUntil, ct);
    }

    /// <summary>原單關聯必須完整；拒絕可缺幣別但不能矛盾，成功必須有銀行幣別證明。</summary>
    private static TrialLifecycleOutcome Classify(TrialMaintenanceClaim claim, TrialBankEvidence? evidence)
    {
        if (evidence is not { Authenticated: true } || evidence.Action != claim.Action ||
            evidence.PaymentProfileId != claim.Trial.PaymentProfileId ||
            !string.Equals(evidence.OrderNumber, claim.Trial.OriginalOrderNumber, StringComparison.Ordinal) ||
            evidence.Amount != claim.Trial.Amount ||
            (evidence.Currency is not null && !string.Equals(evidence.Currency, claim.Trial.Currency, StringComparison.Ordinal)))
            return TrialLifecycleOutcome.Unknown;
        if (evidence.State == TrialBankState.ExplicitlyRejected && evidence.KnownRejection &&
            !string.IsNullOrWhiteSpace(evidence.ProviderStatus) && !string.IsNullOrWhiteSpace(evidence.ProviderCode))
            return TrialLifecycleOutcome.Rejected;
        if (evidence.Currency is null) return TrialLifecycleOutcome.Unknown;
        return (claim.Action == TrialMaintenanceAction.Capture && evidence.State == TrialBankState.Captured) ||
            (claim.Action == TrialMaintenanceAction.Cancel && evidence.State == TrialBankState.Cancelled)
            ? TrialLifecycleOutcome.Applied
            : TrialLifecycleOutcome.Unknown;
    }

    /// <summary>確認同一權威快照沒有缺損組織、名額、Channel、原單、幣別或試用世代；錯誤直接封閉。</summary>
    private static void ValidateClaim(TrialMaintenanceClaim claim, LifecycleScope scope, TrialMaintenanceAction action)
    {
        var trial = claim.Trial;
        if (!RetentionService.MatchesScope(trial, scope) || claim.ClaimId == Guid.Empty ||
            action is not (TrialMaintenanceAction.Capture or TrialMaintenanceAction.Cancel) || claim.Action != action ||
            claim.OperationId == Guid.Empty || claim.Generation <= 0 || claim.Generation != trial.Generation || claim.Fence <= 0 ||
            claim.LeaseExpiresAtUtc == default || claim.LeaseExpiresAtUtc.Offset != TimeSpan.Zero ||
            trial.OriginalOrderNumber is not { Length: > 0 and <= 64 } || trial.Amount <= 0 ||
            trial.PaymentProfileId == Guid.Empty || trial.State is not (TrialLifecycleState.Trial or TrialLifecycleState.MaintenancePending) ||
            !string.Equals(trial.Currency, "TWD", StringComparison.Ordinal) || trial.TrialEndsAtUtc == default ||
            trial.TrialEndsAtUtc.Offset != TimeSpan.Zero)
            throw new InvalidOperationException("The authoritative trial maintenance claim is invalid.");
    }
}
