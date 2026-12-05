/*
檔案整體說明
目的與定位：負責 G1-4 的單一教會候選依 Channel 預算循序建立與續跑。外層工作須持有經驗證的
Channel 分批執行權，並完成租戶、容量及 alias 檢查；本檔只借用本次工作內的持久帳與供應商動作。
主要功能與流程：先讀完候選的權威帳及 LINE 識別，再對未建立的項目逐張扣額、持久標記已發起
及呼叫 LINE。已發起但無法讀回的項目拒絕盲目重送；可核對的正式 ID 直接續跑。額度耗盡立即
返回以使用同一 F4 scope 的延期；只有全部圖面、正式 ID 與供應商讀回確認成功才交付唯讀候選。
使用邊界與維護：同一次工作擁有目標 Channel 及教會，不接受外部請求以識別取代授權。此組裝器
最多保留一組候選與其識別，不保留圖片、使用者、憑證、SDK client、Session、背景工作或計時器。
成功與故障皆等待所有借用 I/O 結束，原例外交 F4；外層工作負責釋放持久帳、Channel 權限與 LINE
傳輸。定向測試驗證不確定回覆、重跑、隔離及有界時段。
*/
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;

namespace SpeechMessageProducts.GoodShepherd2.Web.Menus;

/// <summary>同一組候選在本次重驗後，供應商與持久帳對該張宮格的已知狀態。</summary>
internal enum MenuBuildReadbackStatus
{
    /// <summary>曾發起但權威資料尚無法釐清結果，停止重送。</summary>
    Unknown,
    /// <summary>核對帳與供應商後確認尚未發起，允許先為同一項持久化標記。</summary>
    NeverAttempted,
    /// <summary>供應商已讀回屬於本候選的唯一正式識別，可重入確認圖片與 alias。</summary>
    Found
}

/// <summary>供應商的讀回狀態；只有已核對取得正式宮格時可攜帶其識別。</summary>
/// <param name="Status">本次權威讀回結論。</param>
/// <param name="ProviderId">已核對權威歸屬的 LINE richMenuId，無結果或未知時為 null。</param>
internal readonly record struct MenuBuildReadback(MenuBuildReadbackStatus Status, string? ProviderId);

/// <summary>已確認可在單一 Channel／教會候選中發布的項目純值。</summary>
/// <param name="TemplateId">伺服器擁有的穩定模板識別。</param>
/// <param name="ProviderId">本次核對完成的供應商 ID。</param>
internal readonly record struct MenuBuildReadyItem(Guid TemplateId, string ProviderId);

/// <summary>借用由外層工作獨占的執行邊界，持久帳與 LINE I/O 只可觸及本次已重新授權的教會。</summary>
internal interface IMenuBuildRun
{
    /// <summary>依權威伺服器關聯重新核對，且持有分批執行權的 Channel。</summary>
    Guid ChannelId { get; }

    /// <summary>從可信伺服器資料重新核對且限定於本次工作範圍的教會。</summary>
    Guid ChurchId { get; }

    /// <summary>依教會、版本、模板及確定性 LINE 識別讀回；衝突或未知不得回 NeverAttempted。</summary>
    Task<MenuBuildReadback> ReadAsync(MenuSetTemplateEntry entry, CancellationToken cancellationToken);

    /// <summary>以已驗證替代鍵持久標記發起；並行條件衝突或寫入不明時必須阻擋供應商建立。</summary>
    Task MarkCreateAttemptedAsync(MenuSetTemplateEntry entry, CancellationToken cancellationToken);

    /// <summary>只在本次取得額度且前置標記已確認後提交一次 LINE 建立，等待傳輸到終點。</summary>
    Task<string> CreateAsync(MenuSetTemplateEntry entry, CancellationToken cancellationToken);

    /// <summary>核對已知 ID 與候選圖面；只補齊同一物件的圖片或讀回狀態，不再次建立。</summary>
    Task ConfirmReadyAsync(MenuSetTemplateEntry entry, string providerId, CancellationToken cancellationToken);

    /// <summary>在全部候選完成後原子發布整組；重跑同版沿用已確認內容，不能覆寫新版或部分發布。</summary>
    Task PublishAsync(IReadOnlyList<MenuBuildReadyItem> ready, CancellationToken cancellationToken);
}

/// <summary>以 F4 的同 scope Channel 速率額度，推進一組已驗證的教會建立候選。</summary>
/// <param name="rate">向共用 SQL 計數器借用的本次 F4 工作額度入口。</param>
internal sealed class MenuBuildBatch(MenuBuildRateBudget rate)
{
    /// <summary>
    /// 逐張建立或續跑。回傳 true 表示完整候選已發布，false 表示 F4 已要求下一小時延期。任何已執行的
    /// 部分只留在可重入的持久帳，且不會以不完整候選更新使用者連結。
    /// </summary>
    internal async Task<bool> RunAsync(MenuSetCandidate candidate, IMenuBuildRun run,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(run);
        if (run.ChannelId != candidate.ChannelId || run.ChurchId != candidate.ChurchId)
            throw new InvalidOperationException("The menu build candidate is outside the verified execution scope.");

        var ready = new MenuBuildReadyItem[candidate.Entries.Count];
        var usedProviderIds = new HashSet<string>(StringComparer.Ordinal);

        // 權威帳只在持有 Channel 執行權時讀。先看完本組，避免後段衝突出現前又建立一張。
        for (var index = 0; index < candidate.Entries.Count; index++)
        {
            var entry = candidate.Entries[index];
            var current = await run.ReadAsync(entry, cancellationToken).ConfigureAwait(false);
            if (current.Status == MenuBuildReadbackStatus.Found)
                ready[index] = Found(entry, current.ProviderId, usedProviderIds);
            else if (current.Status != MenuBuildReadbackStatus.NeverAttempted || current.ProviderId is not null)
                throw new InvalidOperationException("A menu create attempt is unresolved and cannot be reissued.");
        }

        for (var index = 0; index < candidate.Entries.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = candidate.Entries[index];
            if (ready[index].TemplateId == Guid.Empty)
            {
                if (!await rate.TryAcquireCreateAsync(candidate.ChannelId, cancellationToken).ConfigureAwait(false))
                    return false;

                await run.MarkCreateAttemptedAsync(entry, cancellationToken).ConfigureAwait(false);
                var id = await run.CreateAsync(entry, cancellationToken).ConfigureAwait(false);
                ready[index] = Found(entry, id, usedProviderIds);
            }

            await run.ConfirmReadyAsync(entry, ready[index].ProviderId, cancellationToken).ConfigureAwait(false);
        }

        cancellationToken.ThrowIfCancellationRequested();
        await run.PublishAsync(Array.AsReadOnly(ready), cancellationToken).ConfigureAwait(false);
        return true;
    }

    private static MenuBuildReadyItem Found(MenuSetTemplateEntry entry, string? id, HashSet<string> usedProviderIds)
    {
        if (id is null || !id.StartsWith("richmenu-", StringComparison.Ordinal) || id.Length > 100 ||
            id.Length == "richmenu-".Length || !id.All(character => char.IsAsciiLetterOrDigit(character) || character == '-') ||
            !usedProviderIds.Add(id))
            throw new InvalidOperationException("The provider menu identity is invalid or duplicated in the candidate.");
        return new MenuBuildReadyItem(entry.TemplateId, id);
    }
}
