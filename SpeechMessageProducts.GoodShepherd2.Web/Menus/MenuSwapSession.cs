/*
檔案整體說明
目的與定位：串接線 B 的新版建立、教會會員宮格切換與舊版清理。作業由 F4 單一 Channel
閘門序列化，兩版的持久作業識別由外層容量帳提供。
主要功能與流程：用 C-012 原作業張數與本次候選張數核對兩版宮格帳後，用權威會員名單查詢現有的
LINE 連結。只將指向本教會
原版的會員按同角色重新連結，每批最多使用設定值且不超過 LINE 的 500 筆。寫入前再讀該批連結，
已指向目標者跳過，異版或連結消失時停止。寫入不明時結束本次
作業，下次由供應商讀回補未切換項目。完成後重讀名單和 LINE 連結，清理入口還會再次確認無舊版引用。
使用邊界與維護：名單只含目前有權的會員。刪除另須確認原版的歷史連結都已解除；
歷史查證前後各確認一次現行 LINE 連結與名單，避免查證等待期間重掛原版後進入清理。獨立清理共用同一確認流程。
任一證據不足、名單變更、異版或供應商讀回不符一律停止清理。
每次最多保留 5,000 筆受授權會員純值，最多八路 LINE 唯讀查詢，寫入批次循序完成。
沒有跨作業快取、背景程序或會員識別紀錄。取消後不發起新工作，並完整等待已開始的 LINE
呼叫返回。Session 擁有新版合成工作，LINE client 與
資料帳由外層擁有，在 F4 完成排空後釋放。此檔不修改 D365 結構。
*/
using Line.Messaging;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;

namespace SpeechMessageProducts.GoodShepherd2.Web.Menus;

/// <summary>同一 F4 換版作業內的新版建立、會員切換與舊版清理 owner。</summary>
/// <param name="build">已驗證的同教會新版建立工作，構造成功後移交其合成資源。</param>
/// <param name="previousOperationId">由容量帳綁定的原版作業識別。</param>
/// <param name="replacementOperationId">同一換版意圖的新版作業識別。</param>
/// <param name="previousLedger">對應原版且每次操作重新授權的資料帳。</param>
/// <param name="replacementLedger">對應新版且每次操作重新授權的資料帳。</param>
/// <param name="line">本次 Channel 借用的有界 LINE client。</param>
/// <param name="readMembers">提供同一範圍目前有權會員。證據不足時須失敗，不能回傳空集合代替。</param>
/// <param name="bulkLinkBatchSize">單次供應商寫入上限，依 Host 設定限制在 1 至 500。</param>
/// <param name="confirmHistoricalReferences">依原作業確認所有舊宮格歷史連結皆已解除。未配置時禁止清理。</param>
internal sealed class MenuSwapSession(IMenuBuildSession build, Guid previousOperationId, Guid replacementOperationId,
    IMenuCleanupLedger previousLedger, IMenuCleanupLedger replacementLedger, ILineMessagingClient line,
    Func<CancellationToken, Task<IReadOnlyList<string>>> readMembers, int bulkLinkBatchSize,
    Func<IReadOnlySet<string>, CancellationToken, Task>? confirmHistoricalReferences = null) : IMenuSwapSession
{
    private const int ConcurrentAssignmentReads = 8;
    private bool switched;
    private bool disposed;

    /// <summary>新版合成工作交付的完整候選，供 F4 計算暫存預算。</summary>
    public MenuSetCandidate Candidate => build.Candidate;
    /// <summary>已核對且受 F4 閘門保護的 Channel。</summary>
    public Guid ChannelId => build.ChannelId;
    /// <summary>本次換版獲授權的唯一教會。</summary>
    public Guid ChurchId => build.ChurchId;
    /// <summary>容量帳綁定的原版，重試不可改選。</summary>
    public Guid PreviousOperationId => previousOperationId;

    /// <summary>借用新版工作讀取同一作業的原始發起狀態。</summary>
    public Task<MenuBuildReadback> ReadAsync(MenuSetTemplateEntry entry, CancellationToken ct) => build.ReadAsync(entry, ct);
    /// <summary>借用新版工作存入本次候選的唯一發起標記。</summary>
    public Task MarkCreateAttemptedAsync(MenuSetTemplateEntry entry, CancellationToken ct) =>
        build.MarkCreateAttemptedAsync(entry, ct);
    /// <summary>持久發起及預算確認後才提交單張新版建立。</summary>
    public Task<string> CreateAsync(MenuSetTemplateEntry entry, CancellationToken ct) => build.CreateAsync(entry, ct);
    /// <summary>以同一候選確認已建立的 LINE 正式識別與內容。</summary>
    public Task ConfirmReadyAsync(MenuSetTemplateEntry entry, string providerId, CancellationToken ct) =>
        build.ConfirmReadyAsync(entry, providerId, ct);
    /// <summary>新版完整讀回後發布兩版並存期間的新候選，會員仍須另行切換確認。</summary>
    public Task PublishAsync(IReadOnlyList<MenuBuildReadyItem> ready, CancellationToken ct) => build.PublishAsync(ready, ct);

    /// <summary>只替換原版已確定連結，重讀目標會員和 LINE 指向後才允許本次清理。</summary>
    public async Task SwitchAndConfirmMembersAsync(int previousQuantity, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        switched = false;
        ct.ThrowIfCancellationRequested();
        if (ChannelId == Guid.Empty || ChurchId == Guid.Empty ||
            previousOperationId == Guid.Empty || replacementOperationId == Guid.Empty ||
            previousOperationId == replacementOperationId || bulkLinkBatchSize is < 1 or > 500)
            throw InvalidScope();

        var oldMenus = previousLedger.Read(ct);
        var newMenus = replacementLedger.Read(ct);
        if (oldMenus.Count != previousQuantity || newMenus.Count != Candidate.Entries.Count)
            throw InvalidScope();
        _ = MenuBuildSession.ReadVersionAliases(ChurchId, ChannelId, (previousOperationId, oldMenus), allowCleanupStates: true);
        _ = MenuBuildSession.ReadVersionAliases(ChurchId, ChannelId, (replacementOperationId, newMenus), allowCleanupStates: false);
        var newByRole = newMenus.ToDictionary(row => row.RoleCode, row => row.RichMenuId!, StringComparer.Ordinal);
        var newIds = new HashSet<string>(newByRole.Values, StringComparer.Ordinal);
        var replacements = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var old in oldMenus)
        {
            if (newIds.Contains(old.RichMenuId!) || !newByRole.TryGetValue(old.RoleCode, out var updated))
                throw InvalidScope();
            replacements.Add(old.RichMenuId!, updated);
        }

        var originalMembers = await ReadMemberSetAsync(readMembers, ct).ConfigureAwait(false);
        var (members, assignments) = await ReadAssignmentsAsync(line, originalMembers, ct).ConfigureAwait(false);
        var affected = new Dictionary<string, string>(StringComparer.Ordinal);
        var originalByMember = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 0; index < members.Length; index++)
        {
            var actual = assignments[index];
            if (actual is not null && replacements.TryGetValue(actual, out var updated))
            {
                affected.Add(members[index], updated);
                originalByMember.Add(members[index], actual);
            }
        }

        if (affected.Count != 0 && oldMenus[0].State != D365MenuSetState.Ready)
            throw InvalidScope();

        foreach (var group in affected.GroupBy(pair => pair.Value, pair => pair.Key, StringComparer.Ordinal))
        {
            foreach (var batch in group.Chunk(bulkLinkBatchSize))
            {
                ct.ThrowIfCancellationRequested();
                if (!originalMembers.SetEquals(await ReadMemberSetAsync(readMembers, ct).ConfigureAwait(false)))
                    throw InvalidScope();
                var (batchMembers, currentAssignments) = await ReadAssignmentsAsync(line, batch, ct).ConfigureAwait(false);
                var pending = new List<string>(batchMembers.Length);
                for (var index = 0; index < batchMembers.Length; index++)
                {
                    var member = batchMembers[index];
                    var current = currentAssignments[index];
                    if (current == group.Key)
                        continue;
                    if (current != originalByMember[member])
                        throw InvalidScope();
                    pending.Add(member);
                }
                if (pending.Count == 0)
                    continue;
                replacementLedger.VerifyChannel(ct);
                ct.ThrowIfCancellationRequested();
                await line.LinkRichMenuToUsersAsync(group.Key, pending).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
            }
        }

        var confirmedMembers = await ReadMemberSetAsync(readMembers, ct).ConfigureAwait(false);
        if (!originalMembers.SetEquals(confirmedMembers))
            throw InvalidScope();
        await ConfirmAssignmentsAsync(line, readMembers, previousLedger.VerifyChannel, confirmedMembers,
            replacements.Keys.ToHashSet(StringComparer.Ordinal), affected, ct)
            .ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        switched = true;
    }

    /// <summary>由清理工作重新查證原版與新版及所有會員引用；範圍變更時保留舊版與容量帳。</summary>
    public async Task<bool> DeleteAndConfirmPreviousAsync(MenuBuildRateBudget rate, int previousQuantity, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ct.ThrowIfCancellationRequested();
        if (!switched || confirmHistoricalReferences is null)
            throw InvalidScope();
        var successor = replacementLedger.Read(ct);
        if (successor.Count != Candidate.Entries.Count)
            throw InvalidScope();
        await using var cleanup = new MenuCleanupSession(ChannelId, ChurchId, previousOperationId, previousLedger, line,
            (oldIds, token) => ConfirmUnlinkScopeAsync(line, readMembers, previousLedger.VerifyChannel,
                oldIds, confirmHistoricalReferences, token),
            (replacementOperationId, successor));
        return await cleanup.DeleteAndConfirmAsync(rate, previousQuantity, ct).ConfigureAwait(false);
    }

    /// <summary>排空後釋放新版合成工作，借用的 LINE client 仍由外層負責。</summary>
    public ValueTask DisposeAsync()
    {
        if (disposed)
            return ValueTask.CompletedTask;
        disposed = true;
        switched = false;
        return build.DisposeAsync();
    }

    /// <summary>
    /// 換版及獨立清理共用同一個即時會員快照。歷史批次可能影響原版連結，因此先確認現行會員已不再指向舊版。
    /// 歷史批次返回後再確認一次名單與連結。任何變動或不明結果都保留容量及舊版。
    /// </summary>
    internal static async Task ConfirmUnlinkScopeAsync(ILineMessagingClient line,
        Func<CancellationToken, Task<IReadOnlyList<string>>> readMembers, Action<CancellationToken> verifyChannel,
        IReadOnlySet<string> oldIds, Func<IReadOnlySet<string>, CancellationToken, Task> confirmHistory, CancellationToken ct)
    {
        var members = await ReadMemberSetAsync(readMembers, ct).ConfigureAwait(false);
        await ConfirmAssignmentsAsync(line, readMembers, verifyChannel, members, oldIds, null, ct).ConfigureAwait(false);
        await confirmHistory(oldIds, ct).ConfigureAwait(false);
        await ConfirmAssignmentsAsync(line, readMembers, verifyChannel, members, oldIds, null, ct).ConfigureAwait(false);
    }

    /// <summary>完成一輪有界唯讀查詢。每個位置只有一個寫入者，取消或故障後等待所有已開始的查詢返回。</summary>
    private static async Task<(string[] Members, string?[] Assignments)> ReadAssignmentsAsync(
        ILineMessagingClient line, IEnumerable<string> members, CancellationToken ct)
    {
        var ids = members.ToArray();
        var result = new string?[ids.Length];
        await Parallel.ForEachAsync(Enumerable.Range(0, ids.Length), new ParallelOptions
        {
            CancellationToken = ct,
            MaxDegreeOfParallelism = ConcurrentAssignmentReads
        }, async (index, token) =>
        {
            result[index] = await ReadAssignmentAsync(line, ids[index], token).ConfigureAwait(false);
        }).ConfigureAwait(false);
        return (ids, result);
    }

    /// <summary>快照只接受完整、有限且互異的正式 LINE 身分，不把重複資料合併為成功。</summary>
    private static async Task<HashSet<string>> ReadMemberSetAsync(
        Func<CancellationToken, Task<IReadOnlyList<string>>> readMembers, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var members = await readMembers(ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (members is null || members.Count > MenuJobMemberRoster.MaximumMembers)
            throw InvalidScope();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in members)
            if (member is not { Length: 33 } || member[0] != 'U' ||
                !member.Skip(1).All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f') || !ids.Add(member))
                throw InvalidScope();
        return ids;
    }

    /// <summary>讀回已連結的正式宮格。只有 LINE 404 表示個人未連結，仍不可推定其他會員狀態。</summary>
    private static async Task<string?> ReadAssignmentAsync(ILineMessagingClient line, string member, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            var id = await line.GetRichMenuIdOfUserAsync(member).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return MenuBuildSession.IsProviderId(id) ? id : throw InvalidScope();
        }
        catch (Exception exception) when (MenuBuildSession.IsProviderNotFound(exception))
        {
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }

    /// <summary>逐一確認已切換者的目標和整組舊版引用，途中結果未知或名單異動均無法清理。</summary>
    private static async Task ConfirmAssignmentsAsync(ILineMessagingClient line,
        Func<CancellationToken, Task<IReadOnlyList<string>>> readMembers, Action<CancellationToken> verifyChannel,
        HashSet<string> members, IReadOnlySet<string> oldIds, Dictionary<string, string>? expected, CancellationToken ct)
    {
        verifyChannel(ct);
        var (ids, assignments) = await ReadAssignmentsAsync(line, members, ct).ConfigureAwait(false);
        for (var index = 0; index < ids.Length; index++)
        {
            var id = assignments[index];
            if ((id is not null && oldIds.Contains(id)) ||
                (expected is not null && expected.TryGetValue(ids[index], out var target) && target != id))
                throw InvalidScope();
        }
        if (!members.SetEquals(await ReadMemberSetAsync(readMembers, ct).ConfigureAwait(false)))
            throw InvalidScope();
    }

    /// <summary>只回固定拒絕訊息，避免洩露會員識別或非作用範圍的宮格。</summary>
    private static InvalidOperationException InvalidScope() => new("The church menu swap could not confirm its membership scope.");
}
