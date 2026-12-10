/*
 * 檔案整體說明
 *
 * 目的與定位：G4-2 保留期滿的精確教會資源清理協調器，只操作權威凍結清單內同教會及原世代的資源。
 *
 * 主要功能與流程：取得耐久清理計畫與嘗試權，完整檢查世代、操作識別、租約 fence、清單歸屬、名額、
 * 資源實體邏輯名稱、識別、數量及唯一性。
 * 依序解除同教會連結、停掉同租戶排程、移除教會專用 alias／宮格，再核對 Channel 帳實並釋放原名額。
 *
 * 使用邊界與維護：開始前用當前保留狀態 CAS；每一步依不可重用世代與資源所有權 fence 交給權威重驗，
 * 應由權威操作排空，失敗後保留原計畫和進度。沒有跨租戶清除、共享 Channel 資源、Session 或長效記憶體。
 * 技術故障記入異常 outbox 後保留原例外；受控擁有權搶占應保持可重試而不消費舊權限。
 */
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.Lifecycle;

/// <summary>只能由權威同教會清單提供的動作，順序由清理服務決定，不能從外部工作本文指定。</summary>
public enum CleanupResourceKind
{
    /// <summary>解除原教會關聯已核實的宮格連結，不以整個 Channel 的好友名單解除。</summary>
    UnlinkMenu,
    /// <summary>停止同產品、同組織及教會原營運世代的權威工作。</summary>
    CancelJob,
    /// <summary>只移除原教會擁有的 alias，不影響 Channel 的共用 alias。</summary>
    DeleteAlias,
    /// <summary>只刪除原教會的專用宮格，不觸碰 M0 等 Channel 預設。</summary>
    DeleteMenu,
    /// <summary>由權威完成 Channel 帳實驗證後，釋放同一原名額。</summary>
    ReleaseSlot
}

/// <summary>精確清理身分，ResourceId 是權威正式記錄的主鍵，供 provider 以受保護映射解析外部資源。</summary>
public readonly record struct CleanupResource(LifecycleScope Scope, Guid TrialId, Guid ChannelId, Guid SlotId,
    CleanupResourceKind Kind, Guid ResourceId)
{
    /// <summary>資源所在 Dataverse 實體的邏輯名稱，使正式 GUID 不會脫離實體型別而被錯誤解讀。</summary>
    public string EntityLogicalName { get; init; } = string.Empty;
}

/// <summary>權威擷取的同教會有界清理清單，完成後以原 ClaimId 對照封存。</summary>
public sealed record TenantCleanupPlan(TrialLifecycleSnapshot Trial, Guid ClaimId, IReadOnlyList<CleanupResource> Resources)
{
    /// <summary>此清理 claim 持久化的試用世代，必須與帳戶快照一致且大於零。</summary>
    public long Generation { get; init; }

    /// <summary>由伺服器建立且同一清理意圖重播固定沿用的 operation ID。</summary>
    public Guid OperationId { get; init; }

    /// <summary>由耐久權威單調遞增配置的 fencing token，保護跨主機清理接手。</summary>
    public long Fence { get; init; }

    /// <summary>UTC 租約期限；過期 plan 不可觸碰清單資源，須先取得新 fence。</summary>
    public DateTimeOffset LeaseExpiresAtUtc { get; init; }
}

/// <summary>到期 CAS 的結果，只有可執行的持有者才取得完整清單。</summary>
public sealed record TenantCleanupClaimResult(TrialLifecycleOutcome Outcome, TenantCleanupPlan? Plan = null);

/// <summary>權威清理必須具備每一資源的產品、組織、教會、原案及世代隔離，亦包含傳輸與並行資源的所有權。</summary>
public interface ITenantCleanupAuthority
{
    /// <summary>
    /// 在保留期到達且仍由原教會持有原名額時，原子取得清理嘗試權，凍結完整清單；
    /// 重試只回讀相同版本清單與已完成步驟，以租約或等效 fence 避免多個 worker 同時擁有資源。
    /// </summary>
    Task<TenantCleanupClaimResult> ClaimCleanupAsync(LifecycleScope scope, Guid expectedTrialId, DateTimeOffset nowUtc,
        CancellationToken cancellationToken);

    /// <summary>
    /// 只在此 claim 當下持有且該資源仍屬於同教會、原世代、原名額及 Channel 時執行和記錄原鍵冪等處理。
    /// ReleaseSlot 必須再查所有前步完成、Channel 帳上與供應商數量相符，才在同一權威交易依當下
    /// 名額擁有人及清理 fence 更新為已釋放和清理已結束。共用資源、他教會及已重新配發名額不可變更。
    /// </summary>
    Task<TrialLifecycleOutcome> ProcessResourceAsync(TenantCleanupPlan plan, CleanupResource resource,
        CancellationToken cancellationToken);

    /// <summary>
    /// 以原 claim、教會及原資源鍵將故障及可重試狀態留在耐久異常 outbox，正常呼叫端取消仍由租約到期恢復。
    /// 若持有權已轉移，僅可留診斷，不動新 owner 的進度。
    /// </summary>
    Task RecordCleanupFailureAsync(TenantCleanupPlan plan, LifecycleAnomaly anomaly, CancellationToken cancellationToken);
}

/// <summary>在一次呼叫中有序等待同教會的有限清理步驟，沒有建立自行重試的 worker。</summary>
/// <param name="authority">重驗名額資料、每一資源 ownership 及有界交易的權威執行服務。</param>
/// <param name="utcNow">主機 UTC 時計，對照權威已保存的期限。</param>
public sealed class TenantCleanupService(ITenantCleanupAuthority authority, Func<DateTimeOffset> utcNow)
{
    private const int MaximumResources = 4096;

    /// <summary>保留期滿才允許原案清理；每步失敗會停止並記錄異常，只有全部核對成功才會放回原名額。</summary>
    public async Task<TrialLifecycleOutcome> RunAsync(LifecycleScope scope, Guid expectedTrialId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!scope.IsValid || expectedTrialId == Guid.Empty)
            return TrialLifecycleOutcome.Invalid;

        var now = utcNow().ToUniversalTime();
        var claimed = await authority.ClaimCleanupAsync(scope, expectedTrialId, now, cancellationToken).ConfigureAwait(false);
        if (claimed.Plan is not { } plan)
            return claimed.Outcome;
        // 不可將其他租戶的無效快照用來建立本租戶的正常異常占用，交由主機監控並避免接觸任何資源。
        if (!RetentionService.MatchesScope(plan.Trial, scope) || plan.Trial.TrialId != expectedTrialId || plan.ClaimId == Guid.Empty ||
            plan.Trial.Generation <= 0 || plan.Generation <= 0 || plan.Generation != plan.Trial.Generation ||
            plan.OperationId == Guid.Empty || plan.Fence <= 0 || plan.LeaseExpiresAtUtc.Offset != TimeSpan.Zero ||
            plan.LeaseExpiresAtUtc == default || plan.LeaseExpiresAtUtc <= now)
            throw new InvalidOperationException("The authorized trial cleanup scope is invalid.");

        if (claimed.Outcome != TrialLifecycleOutcome.Processing || plan.Trial.State != TrialLifecycleState.CleanupPending ||
            plan.Trial.RetainUntilUtc is not { } deadline || deadline.Offset != TimeSpan.Zero || deadline == default || deadline > now)
            throw new InvalidOperationException("The authorized trial cleanup plan is not due.");

        var resources = ValidateResources(plan);

        Guid? currentResource = null;
        var recordingFailure = false;
        try
        {
            foreach (var resource in resources)
            {
                currentResource = resource.ResourceId;
                cancellationToken.ThrowIfCancellationRequested();
                var result = await authority.ProcessResourceAsync(plan, resource, cancellationToken).ConfigureAwait(false);
                if (result is TrialLifecycleOutcome.Applied or TrialLifecycleOutcome.AlreadyApplied)
                    continue;
                if (result != TrialLifecycleOutcome.Processing)
                {
                    recordingFailure = true;
                    await RecordFailureAsync(plan, currentResource, cancellationToken).ConfigureAwait(false);
                }

                return result;
            }

            return TrialLifecycleOutcome.Applied;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception failure) when (!recordingFailure)
        {
            try
            {
                await RecordFailureAsync(plan, currentResource, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception outboxFailure)
            {
                throw new AggregateException("Tenant cleanup and its anomaly record failed.", failure, outboxFailure);
            }

            throw;
        }
    }

    /// <summary>在執行任何對外動作前完整驗證資源清冊，回傳已分離、有序且穩定的本次操作陣列。</summary>
    private static CleanupResource[] ValidateResources(TenantCleanupPlan plan)
    {
        if (plan.Resources.Count is < 1 or > MaximumResources)
            throw new InvalidOperationException("The trial cleanup manifest exceeds its resource bounds.");

        var planned = new CleanupResource[plan.Resources.Count];
        var seen = new HashSet<(CleanupResourceKind Kind, string EntityLogicalName, Guid Id)>();
        var release = 0;
        for (var index = 0; index < planned.Length; index++)
        {
            var candidate = plan.Resources[index];
            if (candidate.Scope != plan.Trial.Scope || candidate.TrialId != plan.Trial.TrialId ||
                candidate.SlotId != plan.Trial.SlotId || candidate.ChannelId != plan.Trial.ChannelId ||
                candidate.ResourceId == Guid.Empty || !IsValidEntityLogicalName(candidate.EntityLogicalName) ||
                candidate.Kind is < CleanupResourceKind.UnlinkMenu or > CleanupResourceKind.ReleaseSlot ||
                !seen.Add((candidate.Kind, candidate.EntityLogicalName, candidate.ResourceId)))
                throw new InvalidOperationException("The trial cleanup manifest has an invalid or repeated resource.");

            if (candidate.Kind == CleanupResourceKind.ReleaseSlot)
            {
                if (candidate.ResourceId != plan.Trial.SlotId)
                    throw new InvalidOperationException("The trial cleanup manifest requests a different slot.");
                release++;
            }

            planned[index] = candidate;
        }

        if (release != 1)
            throw new InvalidOperationException("The trial cleanup manifest must identify one exact slot.");

        Array.Sort(planned, static (left, right) =>
        {
            var kindOrder = left.Kind.CompareTo(right.Kind);
            return kindOrder != 0 ? kindOrder : left.ResourceId.CompareTo(right.ResourceId);
        });
        return planned;
    }

    /// <summary>只接受有界的小寫 Dataverse 邏輯名稱字元，權威轉接仍須將名稱映射至固定實體。</summary>
    private static bool IsValidEntityLogicalName(string? value)
    {
        if (value is null || string.IsNullOrWhiteSpace(value) || value.Length > 64 || value[0] is < 'a' or > 'z')
            return false;

        foreach (var character in value)
        {
            if (!(character is >= 'a' and <= 'z' or >= '0' and <= '9' or '_'))
                return false;
        }

        return true;
    }

    /// <summary>以同教會及原案精確寫異常，記錄資源 ID 但不保存例外訊息或完整權威資料。</summary>
    private Task RecordFailureAsync(TenantCleanupPlan plan, Guid? resourceId, CancellationToken cancellationToken) =>
        authority.RecordCleanupFailureAsync(plan,
            new LifecycleAnomaly(plan.Trial.Scope, plan.Trial.TrialId, LifecycleAnomalyKind.CleanupFailed, resourceId),
            cancellationToken);
}
