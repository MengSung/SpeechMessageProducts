/*
檔案整體說明
目的與定位：將 G1-4 單人宮格工作接上 C-038 會友授權與既有 F3 短期 LINE 租約。
主要功能與流程：F4 先核對活動容量及 D365 宮格。此轉接在 LINE 寫入前再次讀取目前教會選擇、
會友綁定與角色。同一角色判定亦供 G1-6 從持久意圖準備工作。只掛載符合原權威工作的就緒宮格。已停用且無其他有效綁定的會友，
只解除已證明屬於原教會的個人連結，讓 Channel 預設接續。在返回前讀回 LINE 結果。
使用邊界與維護：角色代碼來自固定測試部署快照。呼叫端是 LINE 租約及 Channel 閘門的唯一 owner，
處置前須完整等待 SDK 返回。此類不持有個人快取、憑證、連線或背景工作。取消、資料歧義及 LINE 結果不明
一律由 F4 回報。重試重新讀回目前連結，避免重送已完成的異動。合成測試驗證隔離、原作業重送與讀回。
*/
using Line.Messaging;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;

namespace SpeechMessageProducts.GoodShepherd2.Web.Menus;

/// <summary>將即時授權接到單一會員的 LINE 宮格更新，借用外層已核對的 Channel 租約。</summary>
internal sealed class MenuMemberSwitchOperation(MenuJobChannelAuthority authority, MenuJobMemberRoster roster,
    string groupLeaderCode) : IMenuMemberSwitchOperation
{
    /// <summary>檢查同次工作及會員，再用 D365 同教會資料與目前選擇確認切換對象和宮格。</summary>
    public Task ExecuteAsync(JobScope scope, MenuJobChannel channel, MenuJobCommand command, MenuJobSwitchMember member,
        string? tenantMenuId, ILineMessagingClient line, CancellationToken ct)
    {
        if (command.Operation != MenuJobOperation.SwitchMember || command.ChannelId != channel.Id ||
            command.ContactId != member.ContactId || command.Role is not { } role)
            throw InvalidSwitch();

        return ApplyAsync(line, member, role, tenantMenuId,
            token => roster.ReadSwitchMemberAsync(scope, channel, member.ContactId, token),
            token => ReadDecision(scope, channel, member, token),
            id =>
            {
                var snapshot = authority.ReadPublished(scope, channel.Id, ct);
                if (snapshot is null || snapshot.Channel != channel)
                    throw InvalidSwitch();
                var matches = snapshot.Menus.Where(menu => menu.RichMenuId == id).Take(2).ToArray();
                return matches is [{ State: D365MenuSetState.Ready or D365MenuSetState.Swapping or D365MenuSetState.CleanupPending }];
            }, ct);
    }

    /// <summary>從目前權威資料選擇宮格角色。停用綁定只可走共用預設解除，實際連結仍須另驗。</summary>
    internal MenuSyncDecision ReadDecision(JobScope scope, MenuJobChannel channel, MenuJobSwitchMember member,
        CancellationToken ct) => member.Enabled
        ? MenuSync.Evaluate(authority.ReadActiveMemberMenuFacts(scope, channel, member.ContactId, groupLeaderCode, ct))
        : MenuSync.Evaluate(new MenuSyncFacts(MenuChurchServiceStatus.Active, true, false, false, false,
            false, MenuSubscriptionStatus.Regular));

    /// <summary>以已授權會員及目前角色執行一次讀回、異動與確認。只有 LINE 明確查無連結才接受解除結果。</summary>
    internal static async Task ApplyAsync(ILineMessagingClient line, MenuJobSwitchMember member, MenuRole expectedRole,
        string? target, Func<CancellationToken, Task<MenuJobSwitchMember>> readMember,
        Func<CancellationToken, MenuSyncDecision> readRole, Func<string, bool> ownsExisting, CancellationToken ct)
    {
        await VerifyDecisionAsync().ConfigureAwait(false);
        var current = await ReadLinkAsync(line, member.UserId, ct).ConfigureAwait(false);
        if (member.Enabled)
        {
            if (expectedRole is < MenuRole.RegistrationReview or > MenuRole.TrialGroupLeaderAdministration ||
                !MenuBuildSession.IsProviderId(target))
                throw InvalidSwitch();
            await VerifyMenuAsync(line, target!, ct).ConfigureAwait(false);
            if (await ReadLinkAsync(line, member.UserId, ct).ConfigureAwait(false) != current)
                throw InvalidSwitch();
            await VerifyDecisionAsync().ConfigureAwait(false);
            if (current == target)
                return;
            await line.LinkRichMenuToUserAsync(member.UserId, target!).ConfigureAwait(false);
        }
        else
        {
            if (expectedRole != MenuRole.ChannelDefault || target is not null)
                throw InvalidSwitch();
            var channelDefault = await line.GetDefaultRichMenuIdAsync().ConfigureAwait(false);
            if (!MenuBuildSession.IsProviderId(channelDefault) || ownsExisting(channelDefault))
                throw InvalidSwitch();
            await VerifyMenuAsync(line, channelDefault, ct).ConfigureAwait(false);
            if (current is not null && !ownsExisting(current))
                throw InvalidSwitch();
            // 只有仍指向本次已查證的宮格才解除，避免覆蓋查核期間的外部異動。
            if (await ReadLinkAsync(line, member.UserId, ct).ConfigureAwait(false) != current)
                throw InvalidSwitch();
            await VerifyDecisionAsync().ConfigureAwait(false);
            if (current is null)
                return;
            await line.UnLinkRichMenuFromUserAsync(member.UserId).ConfigureAwait(false);
        }
        if (await ReadLinkAsync(line, member.UserId, ct).ConfigureAwait(false) != target)
            throw InvalidSwitch();
        await VerifyDecisionAsync().ConfigureAwait(false);

        async Task VerifyDecisionAsync()
        {
            ct.ThrowIfCancellationRequested();
            if (await readMember(ct).ConfigureAwait(false) != member)
                throw InvalidSwitch();
            var decision = readRole(ct);
            ct.ThrowIfCancellationRequested();
            if (decision.Role != expectedRole || decision.RemoveChurchMenuLink == member.Enabled)
                throw InvalidSwitch();
        }
    }

    /// <summary>從同 Channel 短租約確認目標仍存在。回覆的正式 ID 必須與原查詢吻合。</summary>
    private static async Task VerifyMenuAsync(ILineMessagingClient line, string id, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var menu = await line.GetRichMenuAsync(id).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (menu is not ResponseRichMenu response || response.RichMenuId != id)
            throw InvalidSwitch();
    }

    /// <summary>只把既有 SDK 的明確 404 當成未設定個人宮格，其他傳輸故障由排程接收。</summary>
    private static async Task<string?> ReadLinkAsync(ILineMessagingClient line, string userId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            var actual = await line.GetRichMenuIdOfUserAsync(userId).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return MenuBuildSession.IsProviderId(actual) ? actual : throw InvalidSwitch();
        }
        catch (Exception exception) when (MenuBuildSession.IsProviderNotFound(exception))
        {
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }

    /// <summary>向 F4 傳遞固定失配錯誤，避免將會員、教會或 LINE 資料列帶入診斷。</summary>
    private static InvalidOperationException InvalidSwitch() =>
        new("The authorized member menu or LINE readback could not be confirmed.");
}
