/*
 * 檔案整體說明
 *
 * 目的與定位：執行 G4-2 轉正後的無間隙換版意圖，使用線 B 的權威宮格換版邊界，與付款送出獨立。
 *
 * 主要功能與流程：只處理同教會、原試用、名額及已入帳轉正之換版。先取得已產製且可用的正式目的地，
 * 再連結並核對 alias 與會友可用性；只有得到該階段的權威確認，才能退役同一租戶原宮格。
 *
 * 使用邊界與維護：呼叫端不傳入 Channel、目的地、使用者、憑證或實際 LINE 名稱。權威決定每一階段
 * 可用性、預算、權限與已確認結果；變更都需要同一世代及嘗試 fence。逾時留待原鍵重試及異常，並保留
 * 已可用的來源或目的地；本服務不擁有網路資源、跨請求狀態或長時間作業。
 */
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.Lifecycle;

/// <summary>轉正專屬域及原版／正式版的權威目標，實際供應商名稱只能由轉接依正式識別查出。</summary>
public sealed record TrialMenuSwapPlan(LifecycleScope Scope, Guid TrialId, Guid SlotId, Guid ChannelId, Guid SwapId,
    Guid TrialMenuSetId, Guid ActiveMenuSetId)
{
    /// <summary>此換版 saga 的試用世代，重播必須沿用同一值而不得作用於新世代。</summary>
    public long Generation { get; init; }

    /// <summary>由伺服器建立且同一 saga 重播固定沿用的 operation ID。</summary>
    public Guid OperationId { get; init; }

    /// <summary>由耐久權威單調遞增的 fencing token，確保被接手的舊 worker 不再連結或退役宮格。</summary>
    public long Fence { get; init; }

    /// <summary>短效 UTC 權威租約期限，過期前須重取同一 saga 並取得新 fence。</summary>
    public DateTimeOffset LeaseExpiresAtUtc { get; init; }
}

/// <summary>換版授權結果。只有實際綁定原世代與新舊宮格、且可執行時才能交回計畫。</summary>
public sealed record TrialMenuSwapClaim(TrialLifecycleOutcome Outcome, TrialMenuSwapPlan? Plan = null);

/// <summary>持久化換版意圖的權威轉接，其每個階段須重驗當前教會、已入帳狀態、名額及世代。</summary>
public interface ITrialMenuSwapAuthority
{
    /// <summary>
    /// 確認同一已入帳轉正、Channel 容量與正式宮格可用後原子取得當前換版 fence；未完成前保留原宮格。
    /// 重入以原 Saga 取得進度與相同目的地，不能選到不同教會、共用預設或不同世代。
    /// </summary>
    Task<TrialMenuSwapClaim> PrepareDestinationAsync(LifecycleScope scope, Guid trialId, CancellationToken cancellationToken);

    /// <summary>先連結新目的地，讀回所有受影響 alias 及連結能持續使用才保存確認；有部分失敗必須保留原宮格。</summary>
    Task<TrialLifecycleOutcome> LinkAndVerifyAsync(TrialMenuSwapPlan plan, CancellationToken cancellationToken);

    /// <summary>
    /// 以同一 fence 及已耐久確認的現行目的地覆核仍有效才退役原宮格，並提交完成。
    /// 尚有使用者繫結原宮格即不刪；舊工作及不同試用世代不得移除任何宮格。
    /// </summary>
    Task<TrialLifecycleOutcome> RetireOriginalAsync(TrialMenuSwapPlan plan, CancellationToken cancellationToken);

    /// <summary>以同教會及同原試用的意圖記錄異常，不加入 Token、使用者或任意供應商地址。</summary>
    Task RecordSwapFailureAsync(TrialMenuSwapPlan plan, LifecycleAnomaly anomaly, CancellationToken cancellationToken);
}

/// <summary>依安全順序等待正式目的地與連結確認，Core 永遠不自行解析 LINE 或更動既有 Card。</summary>
/// <param name="authority">借用的換版權威，擁有外部傳輸、原子進度及短效 fence。</param>
/// <param name="utcNow">可注入 UTC 時計，僅供比較權威租約期限，不建立長效 timer。</param>
public sealed class TrialMenuSwapService(ITrialMenuSwapAuthority authority, Func<DateTimeOffset>? utcNow = null)
{
    private readonly Func<DateTimeOffset> _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);

    /// <summary>同一教會同一轉正世代可安全恢復換版，不必重送金流操作或檢查其他教會。</summary>
    public async Task<TrialLifecycleOutcome> RunAsync(LifecycleScope scope, Guid expectedTrialId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!scope.IsValid || expectedTrialId == Guid.Empty)
            return TrialLifecycleOutcome.Invalid;

        var claimed = await authority.PrepareDestinationAsync(scope, expectedTrialId, cancellationToken).ConfigureAwait(false);
        if (claimed.Plan is not { } plan)
            return claimed.Outcome;
        if (claimed.Outcome != TrialLifecycleOutcome.Processing || plan.Scope != scope || plan.TrialId != expectedTrialId ||
            plan.SlotId == Guid.Empty || plan.ChannelId == Guid.Empty || plan.SwapId == Guid.Empty ||
            plan.TrialMenuSetId == Guid.Empty || plan.ActiveMenuSetId == Guid.Empty || plan.TrialMenuSetId == plan.ActiveMenuSetId ||
            plan.Generation <= 0 || plan.OperationId == Guid.Empty || plan.Fence <= 0 ||
            plan.LeaseExpiresAtUtc.Offset != TimeSpan.Zero || plan.LeaseExpiresAtUtc == default ||
            plan.LeaseExpiresAtUtc <= _utcNow().ToUniversalTime())
            throw new InvalidOperationException("The authorized trial menu swap plan is invalid.");

        TrialLifecycleOutcome outcome;
        try
        {
            outcome = await authority.LinkAndVerifyAsync(plan, cancellationToken).ConfigureAwait(false);
            if (outcome is TrialLifecycleOutcome.Applied or TrialLifecycleOutcome.AlreadyApplied)
                outcome = await authority.RetireOriginalAsync(plan, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception failure)
        {
            try
            {
                await RecordAsync(plan, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception outboxFailure)
            {
                throw new AggregateException("Trial menu swap and its anomaly record failed.", failure, outboxFailure);
            }

            throw;
        }

        if (outcome is not (TrialLifecycleOutcome.Applied or TrialLifecycleOutcome.AlreadyApplied or TrialLifecycleOutcome.Processing))
            await RecordAsync(plan, cancellationToken).ConfigureAwait(false);
        return outcome;
    }

    /// <summary>以正式原版宮格組合鍵記錄可重試異常，避免保存原始外部回覆或認證資訊。</summary>
    private Task RecordAsync(TrialMenuSwapPlan plan, CancellationToken cancellationToken) =>
        authority.RecordSwapFailureAsync(plan,
            new LifecycleAnomaly(plan.Scope, plan.TrialId, LifecycleAnomalyKind.MenuSwapFailed, plan.TrialMenuSetId),
            cancellationToken);
}
