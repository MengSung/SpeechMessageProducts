/*
檔案整體說明
目的與定位：產生同一 LINE Channel 共用的 M0、S-A、S-M 宮格候選，與教會專屬的九種宮格分開。
主要功能與流程：依固定角色順序呼叫 MenuComposer 的 Channel 範圍入口，完整取得三張候選後才
回傳唯讀集合。任一張合成失敗或工作取消時，先前成功產生的所有 PNG 由本次候選組裝器釋放。
使用邊界與生命週期：範圍只接受伺服器重驗後的 Channel GUID，不接受 Church、Contact、名稱、
Logo 或 caller alias。成功後候選物件是三個 RichMenu DTO 與串流的唯一 owner，呼叫端須以 using
釋放；三張影像各自不超過 renderer 的 1 MiB 上限，總暫存 PNG 上限為 3 MiB。此檔不連線 LINE、
不寫 D365、不保存跨工作狀態，讀取失敗即整組失敗而不發布部分集合。
維護與驗證：角色集合依 01B 與決策 C-011 固定為 M0、S-A、S-M；測試以部署圖稿驗證 Channel
識別、角色動作、重跑穩定性、取消及確定釋放，不代表 LINE 或 D365 實機驗收。
*/
using System.Collections.ObjectModel;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;

namespace SpeechMessageProducts.GoodShepherd2.Web.Menus;

/// <summary>單一 Channel 的固定共用角色及其待佈建內容，PNG 由候選 owner 管理。</summary>
internal sealed record ChannelSharedMenuEntry(MenuRole Role, MenuComposition Composition);

/// <summary>完成三種固定共用宮格的候選；是所有輸出 RichMenu 與 PNG stream 的唯一 owner。</summary>
internal sealed class ChannelSharedMenuCandidate : IDisposable
{
    private readonly ReadOnlyCollection<ChannelSharedMenuEntry> entries;
    private int disposed;

    /// <summary>本候選所屬的伺服器重驗 Channel。</summary>
    internal Guid ChannelId { get; }

    /// <summary>依 M0、S-A、S-M 固定順序建立的唯讀三筆候選。</summary>
    internal IReadOnlyList<ChannelSharedMenuEntry> Entries => entries;

    /// <summary>封裝已完整建立的三張 Channel 共用宮格。</summary>
    /// <param name="channelId">已由伺服器重新核對的 Channel GUID。</param>
    /// <param name="items">本操作產生且由候選接手擁有的三張組合。</param>
    internal ChannelSharedMenuCandidate(Guid channelId, ChannelSharedMenuEntry[] items)
    {
        if (channelId == Guid.Empty) throw new ArgumentException("A Channel identity is required.", nameof(channelId));
        ArgumentNullException.ThrowIfNull(items);
        if (items.Length != ChannelSharedMenus.RequiredRoles.Count)
            throw new ArgumentException("All Channel-shared menu roles are required.", nameof(items));
        for (var index = 0; index < items.Length; index++)
            if (items[index] is null || items[index].Role != ChannelSharedMenus.RequiredRoles[index])
                throw new ArgumentException("Channel-shared menus must use the fixed complete role order.", nameof(items));

        ChannelId = channelId;
        entries = Array.AsReadOnly(items);
    }

    /// <summary>冪等釋放本次所有 PNG，不處置 DI 擁有的模板、字型或影像 renderer。</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        for (var index = entries.Count - 1; index >= 0; index--)
            entries[index].Composition.Dispose();
    }
}

/// <summary>依核定的固定角色一次產生一個 Channel 的完整共用候選，不保留教會或會友狀態。</summary>
internal sealed class ChannelSharedMenus(MenuComposer composer)
{
    private static readonly ReadOnlyCollection<MenuRole> roles = Array.AsReadOnly(
    [
        MenuRole.ChannelDefault,
        MenuRole.ServiceSuspendedAdministrator,
        MenuRole.ServiceSuspendedMember
    ]);

    /// <summary>三種平台共用角色及其必要順序。</summary>
    internal static IReadOnlyList<MenuRole> RequiredRoles => roles;

    /// <summary>完整合成 M0、S-A、S-M；失敗、取消時釋放已完成的中間輸出。</summary>
    /// <param name="channelId">已由伺服器部署設定與權威 Channel 關聯重新核對的 GUID。</param>
    /// <param name="cancellationToken">目前 F4 工作提供的取消權杖。</param>
    /// <returns>呼叫端擁有且須 Dispose 的完整三筆 Channel 候選。</returns>
    /// <exception cref="ArgumentException">Channel GUID 為空。</exception>
    /// <exception cref="OperationCanceledException">在每張圖合成前或完整發布候選前取消。</exception>
    internal async Task<ChannelSharedMenuCandidate> ComposeAsync(Guid channelId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (channelId == Guid.Empty)
            throw new ArgumentException("A server-verified Channel identity is required.", nameof(channelId));

        var entries = new List<ChannelSharedMenuEntry>(roles.Count);
        try
        {
            foreach (var role in roles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var composition = await composer.ComposeChannelSharedAsync(channelId, role, cancellationToken)
                    .ConfigureAwait(false);
                entries.Add(new ChannelSharedMenuEntry(role, composition));
            }

            cancellationToken.ThrowIfCancellationRequested();
            return new ChannelSharedMenuCandidate(channelId, entries.ToArray());
        }
        catch
        {
            for (var index = entries.Count - 1; index >= 0; index--)
                entries[index].Composition.Dispose();
            throw;
        }
    }
}
