/*
 * 檔案整體說明
 *
 * 目的與定位：G4-2 保留期內的同名額恢復服務。取消／暫停後的資料仍由權威保存，期內恢復不得新配發。
 *
 * 主要功能與流程：重新驗證固定組織及教會資料、保留期限、原試用世代及原名額，將當前版本交權威交易。
 * 交易復查驗證後同工、可恢復入帳與名額所有權，成功才排原名額的恢復及取消同世代待清理工作。
 *
 * 使用邊界與維護：時間窗採半開區間，滿期後不進入恢復。權威清理及恢復共享狀態 CAS，無法同時取得處理權。
 * 類別沒有計時器、快取、外部連線或可重用登入，錯誤與資源由借用的權威 Store 保留與回收。
 */
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.Lifecycle;

/// <summary>恢復在限期內的原教會及原名額，只產生同一世代的 CAS 操作。</summary>
/// <param name="store">負責權威同工／結算／名額所有權及競爭交易的借用 Store。</param>
/// <param name="utcNow">主機 UTC 時計，用於嚴格保留期限比較。</param>
public sealed class RetentionService(IRetentionStore store, Func<DateTimeOffset> utcNow)
{
    /// <summary>讀取同教會的保留資料，期內採原案及原名額恢復；沒有現行結清或當下授權就不產生成功結果。</summary>
    public async Task<TrialLifecycleOutcome> RestoreAsync(LifecycleScope scope, Guid authenticatedActorId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!scope.IsValid || authenticatedActorId == Guid.Empty)
            return TrialLifecycleOutcome.Invalid;

        var trial = await store.ReadAsync(scope, authenticatedActorId, cancellationToken).ConfigureAwait(false);
        if (trial is null)
            return TrialLifecycleOutcome.NotFound;
        if (!MatchesScope(trial, scope))
            throw new InvalidOperationException("The trial snapshot does not match the restoration scope.");
        if (trial.State != TrialLifecycleState.Retained)
            return TrialLifecycleOutcome.Conflict;

        var now = utcNow().ToUniversalTime();
        if (trial.RetainUntilUtc is not { } deadline || deadline.Offset != TimeSpan.Zero || deadline == default)
            throw new InvalidOperationException("The trial retention deadline is invalid.");
        if (now >= deadline)
            return TrialLifecycleOutcome.NotDue;

        return await store.TryRestoreAsync(trial, authenticatedActorId, now, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>驗證資料層回讀有同教會及正式名額與世代，避免借用跨教會快照。</summary>
    internal static bool MatchesScope(TrialLifecycleSnapshot snapshot, LifecycleScope scope) =>
        snapshot.Scope == scope && snapshot.TrialId != Guid.Empty && snapshot.SlotId != Guid.Empty &&
        snapshot.ChannelId != Guid.Empty && !string.IsNullOrWhiteSpace(snapshot.Version);
}
