/*
檔案整體說明
目的與定位：G1-4 的 F4 清理階段依本教會持久版本清除 LINE 舊宮格。外層工作先持有 Channel 閘門
並在 C-012 帳取得清理資格。只有本階段確認全數消失後，外層才可歸還容量。
主要功能與流程：先用 C-012 原作業張數核對完整 D365 目標，再讀回 LINE 宮格、別名及預設，並要求
上游權威確認已無會員引用。C-053 查證可變更個人連結，先核對 LINE 目錄才可發起，查證返回後重新驗證目錄。
確認完整後標記待清理，逐張按 F4 剩餘額度刪除。LINE 清單缺少的目標另依正式 ID 查證，只有明確不存在
才視為消失。相同角色在新版沿用的別名須先確認已交接，清理期間保留並重驗。最後重讀 LINE 確認目標
及應清除的別名皆已消失、沿用的別名仍指向新版，再標記已清理。
使用邊界與維護：清理只接受相同教會、Channel 和作業的十二張以內的已確認資源，拒絕外來別名、
使用中的預設及不確定的所有權。每次 LINE 寫入前重驗作用範圍，遠端帳以單一 Channel 上限檢查。
獨立清理在所有 I/O 返回後歸還移交的 LINE 租約。換版的 client 由父工作釋放。此類不建計時器、連線或背景操作，取消後不會啟動新
I/O；已送出的 SDK 操作保留原傳輸期限及原錯誤，重試重新查詢，不會重扣已確定消失的宮格。
*/
using Line.Messaging;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;

namespace SpeechMessageProducts.GoodShepherd2.Web.Menus;

/// <summary>已核對同一作業範圍的清理帳。每次寫入須重驗完整版本及列版本。</summary>
internal interface IMenuCleanupLedger
{
    /// <summary>讀取本作業的完整權威集合，只交付已歸還租約的純值。</summary>
    IReadOnlyList<D365MenuSetRecord> Read(CancellationToken ct);
    /// <summary>在每次 LINE 寫入前重驗工作 Channel 與教會歸屬。</summary>
    void VerifyChannel(CancellationToken ct);
    /// <summary>在供應商刪除前將同次完整候選標為待清理，阻擋原建立工作接續。</summary>
    void MarkPending(IReadOnlyList<D365MenuSetRecord> target, CancellationToken ct);
    /// <summary>已確認供應商資源消失後才以交易結束資料帳清理。</summary>
    void MarkCleaned(IReadOnlyList<D365MenuSetRecord> target, CancellationToken ct);
}

/// <summary>單次 F4 清理工作借入已核對的帳及 LINE client，不接管其生命週期。</summary>
/// <param name="channelId">F4 閘門重驗的正式 Channel 識別。</param>
/// <param name="churchId">權威資料確認的教會識別。</param>
/// <param name="targetOperationId">C-012 確認的活動版本，不取自使用者輸入。</param>
/// <param name="ledger">同範圍且可重入的 D365 清理帳。</param>
/// <param name="line">本次 Channel 借用的有界 LINE SDK。</param>
/// <param name="verifyNoMemberReferences">上游確認已無權威會員引用的工作，未知或未切換須拒絕。</param>
/// <param name="successor">換版時傳入容量帳綁定且已發布的新版快照，獨立清理不提供。</param>
/// <param name="ownedLine">獨立清理接管的 LINE 租約。換版清理由父工作繼續持有。</param>
internal sealed class MenuCleanupSession(Guid channelId, Guid churchId, Guid targetOperationId,
    IMenuCleanupLedger ledger, ILineMessagingClient line,
    Func<IReadOnlySet<string>, CancellationToken, Task> verifyNoMemberReferences,
    (Guid OperationId, IReadOnlyList<D365MenuSetRecord> Menus)? successor = null,
    IMenuJobLineLease? ownedLine = null) : IMenuCleanupSession
{
    private bool disposed;
    /// <summary>此工作由 F4 重驗過的 Channel。</summary>
    public Guid ChannelId => channelId;
    /// <summary>允許清理的單一教會。</summary>
    public Guid ChurchId => churchId;
    /// <summary>會在確認清理後由 F4 歸還容量的原活動作業。</summary>
    public Guid TargetOperationId => targetOperationId;

    /// <summary>確認版本、引用及 LINE 目錄後逐張清理，傳輸不明保留原帳並等待下次讀回。</summary>
    /// <returns>只有完整證實供應商資源消失且成功更新權威帳才為 true，額度延期回 false。</returns>
    public async Task<bool> DeleteAndConfirmAsync(MenuBuildRateBudget rate, int expectedQuantity, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(rate);
        if (channelId == Guid.Empty || churchId == Guid.Empty || targetOperationId == Guid.Empty)
            throw InvalidInventory();
        var target = ledger.Read(ct);
        if (target is null || target.Count != expectedQuantity)
            throw InvalidInventory();
        var (menuIds, ownedAliases) = ValidateTarget(target);
        var preserved = ReadTransferredAliases(target, menuIds);
        ledger.VerifyChannel(ct);
        _ = await ReadProviderAsync(menuIds, ownedAliases, preserved, ct).ConfigureAwait(false);
        await verifyNoMemberReferences(menuIds, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        ledger.VerifyChannel(ct);
        var (existingMenus, aliases) = await ReadProviderAsync(menuIds, ownedAliases, preserved, ct).ConfigureAwait(false);
        if (target[0].State == D365MenuSetState.Cleaned)
        {
            EnsureAbsent(existingMenus, aliases, ownedAliases, preserved);
            return true;
        }

        ledger.MarkPending(target, ct);
        foreach (var row in target)
        {
            var id = row.RichMenuId!;
            var exists = existingMenus.Contains(id);
            if (exists && !await rate.TryAcquireDeleteAsync(channelId, ct).ConfigureAwait(false))
                return false;
            if (row.AliasId is { } alias)
            {
                ledger.VerifyChannel(ct);
                if (await HasOwnedAliasAsync(alias, id, preserved.GetValueOrDefault(alias), ct).ConfigureAwait(false))
                {
                    await line.DeleteRichMenuAliasAsync(alias).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                }
            }
            if (exists)
            {
                ledger.VerifyChannel(ct);
                await line.DeleteRichMenuAsync(id).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
            }
        }

        ledger.VerifyChannel(ct);
        (existingMenus, aliases) = await ReadProviderAsync(menuIds, ownedAliases, preserved, ct).ConfigureAwait(false);
        EnsureAbsent(existingMenus, aliases, ownedAliases, preserved);
        ledger.MarkCleaned(target, ct);
        return true;
    }

    /// <summary>清理排空後只歸還本工作接管的租約，換版借用的 client 仍由父工作釋放。</summary>
    public ValueTask DisposeAsync()
    {
        if (disposed)
            return ValueTask.CompletedTask;
        disposed = true;
        return ownedLine?.DisposeAsync() ?? ValueTask.CompletedTask;
    }

    /// <summary>在刪除前重讀單一別名。只清理仍指向原宮格者，明確不存在時可略過。</summary>
    private async Task<bool> HasOwnedAliasAsync(string alias, string id, string? transferredId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            var actual = await line.GetRichMenuAliasAsync(alias).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (actual is null || actual.RichMenuAliasId != alias || actual.RichMenuId != (transferredId ?? id))
                throw InvalidInventory();
            return transferredId is null;
        }
        catch (Exception exception) when (transferredId is null && MenuBuildSession.IsProviderNotFound(exception))
        {
            ct.ThrowIfCancellationRequested();
            return false;
        }
    }

    /// <summary>驗證單一原版本、同範圍、不可重複的正式 LINE ID 及別名所有權。</summary>
    private (HashSet<string> Menus, Dictionary<string, string> Aliases) ValidateTarget(
        IReadOnlyList<D365MenuSetRecord> target)
    {
        if (target is null || target.Count is 0 or > 12 || target[0] is not { } first ||
            first.State is not (D365MenuSetState.Ready or D365MenuSetState.CleanupPending or D365MenuSetState.Cleaned))
            throw InvalidInventory();
        var version = targetOperationId.ToString("N");
        var rows = new HashSet<Guid>();
        var roles = new HashSet<string>(StringComparer.Ordinal);
        var menus = new HashSet<string>(StringComparer.Ordinal);
        var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in target)
        {
            if (row is null || row.TenantId != churchId || row.ChannelId != channelId ||
                row.TemplateVersion != version || row.State != first.State || row.Id == Guid.Empty || !rows.Add(row.Id) ||
                !roles.Add(row.RoleCode) || row.RichMenuId is not { } id || !MenuBuildSession.IsProviderId(id) || !menus.Add(id))
                throw InvalidInventory();
            if (row.AliasId is { } alias && (!MenuBuildSession.IsAlias(alias) || !aliases.TryAdd(alias, id)))
                throw InvalidInventory();
        }
        return (menus, aliases);
    }

    /// <summary>從權威新版中找出兩版共有的同角色別名。新版的正式宮格不得與原版重疊。</summary>
    private Dictionary<string, string> ReadTransferredAliases(IReadOnlyList<D365MenuSetRecord> target,
        HashSet<string> targetMenuIds)
    {
        var preserved = new Dictionary<string, string>(StringComparer.Ordinal);
        if (successor is not { } allowed)
            return preserved;
        var newAliases = MenuBuildSession.ReadVersionAliases(churchId, channelId, successor, allowCleanupStates: false);
        if (allowed.OperationId == targetOperationId || allowed.Menus.Any(row => targetMenuIds.Contains(row.RichMenuId!)))
            throw InvalidInventory();

        foreach (var row in target)
        {
            if (row.AliasId is not { } alias || !newAliases.TryGetValue(alias, out var transfer))
                continue;
            if (transfer.Role != row.RoleCode)
                throw InvalidInventory();
            preserved.Add(alias, transfer.Id);
        }
        return preserved;
    }

    /// <summary>讀回 LINE 完整目錄，僅接受權威帳擁有的 alias。未知的預設或別名皆會阻擋清理。</summary>
    private async Task<(HashSet<string> VisibleTargets, Dictionary<string, string> Aliases)> ReadProviderAsync(
        HashSet<string> target, Dictionary<string, string> ownedAliases, Dictionary<string, string> preserved,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var listed = await line.GetRichMenuListAsync().ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (listed is null || listed.Count > MenuBudget.PlatformChannelLimit)
            throw InvalidInventory();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var menu in listed)
            if (menu is null || !MenuBuildSession.IsProviderId(menu.RichMenuId) || !ids.Add(menu.RichMenuId))
                throw InvalidInventory();

        var aliases = await MenuBuildSession.ReadAliasesAsync(line, ct).ConfigureAwait(false);
        foreach (var (alias, id) in aliases)
        {
            if (ownedAliases.TryGetValue(alias, out var owner))
            {
                if ((preserved.GetValueOrDefault(alias) ?? owner) != id) throw InvalidInventory();
            }
            else if (target.Contains(id))
                throw InvalidInventory();
        }
        if (preserved.Any(pair => !ids.Contains(pair.Value) ||
            !aliases.TryGetValue(pair.Key, out var id) || id != pair.Value))
            throw InvalidInventory();

        ct.ThrowIfCancellationRequested();
        try
        {
            var defaultMenu = await line.GetDefaultRichMenuIdAsync().ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (!MenuBuildSession.IsProviderId(defaultMenu) || !ids.Contains(defaultMenu) || target.Contains(defaultMenu))
                throw InvalidInventory();
        }
        catch (Exception exception) when (MenuBuildSession.IsProviderNotFound(exception))
        {
            // LINE 的 404 明確表示此 Channel 無預設。其他故障保留原樣，不能推定無引用。
            ct.ThrowIfCancellationRequested();
        }

        ids.IntersectWith(target);
        foreach (var id in target)
        {
            if (ids.Contains(id))
                continue;
            ct.ThrowIfCancellationRequested();
            try
            {
                var match = await line.GetRichMenuAsync(id).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if (match is not ResponseRichMenu response || response.RichMenuId != id)
                    throw InvalidInventory();
                ids.Add(id);
            }
            catch (Exception exception) when (MenuBuildSession.IsProviderNotFound(exception))
            {
                // LINE 清單可能省略尚未完成的宮格；只有指定正式識別的 404 可確認不存在。
                ct.ThrowIfCancellationRequested();
            }
        }
        return (ids, aliases);
    }

    /// <summary>只在本次負責的宮格與別名都已實際消失時允許結帳。</summary>
    private static void EnsureAbsent(HashSet<string> existingMenus, Dictionary<string, string> aliases,
        Dictionary<string, string> ownedAliases, Dictionary<string, string> preserved)
    {
        if (existingMenus.Count != 0 || ownedAliases.Keys.Any(alias => !preserved.ContainsKey(alias) && aliases.ContainsKey(alias)))
            throw InvalidInventory();
    }

    /// <summary>固定拒絕訊息，防止例外帶入他教會資料或 LINE 回覆。</summary>
    private static InvalidOperationException InvalidInventory() => new("The church menu cleanup is not confirmed safe.");
}
