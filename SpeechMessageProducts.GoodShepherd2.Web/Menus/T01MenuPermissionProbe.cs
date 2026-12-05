/*
檔案整體說明
目的與定位：供 G1-4 驗收及 CX-007 測試站內的受控工作借用已驗證的 LINE Channel 及 F4 預算，
探測一張宮格的建立與刪除權限。此檔不註冊入口或自行決定操作者。
主要功能與流程：以同一已驗證的 LINE 租約及共用宮格清單讀 D365、LINE 與平台 SQL 的權威基線，
再讀 LINE 宮格清冊及檢查剩餘名額。
先將原基線與一次性建立意圖落盤，再申領建立及刪除額度。兩種額度確認後另存同輪回執，
才可呼叫 LINE 建立。建立回覆、權威歸屬確認、刪除回覆及基線恢復分開落盤。只有新增且與意圖吻合的唯一正式 ID 可刪除，不上傳圖片、不改別名或連結。
使用邊界與維護：呼叫端是測試窗口鎖、證據根、截止時間及已核對 T01 短期 LINE 租約的唯一擁有者。
本檔不讀憑證、不開外部傳輸、不寫 D365，沒有 Session、背景工作或回覆快取。檔案把手及暫存資料只活在
當次工作。同步落盤須先完成才可送出建立，SDK 則完整等候再傳遞取消。結果不明會保留意圖及已知證據，
相同證據目錄不得重送。需由核定維運另查明原作業，才能處理殘留。合成測試核對順序、額度及出錯後範圍。
*/
using System.Text.Json;
using Line.Messaging;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
namespace SpeechMessageProducts.GoodShepherd2.Web.Menus;

/// <summary>單次受控測試的宮格權限探測，只消費呼叫端已授權的固定 Channel 與容量帳。</summary>
internal static class T01MenuPermissionProbe
{
    /// <summary>
    /// 使用 C-012 的權威比對作為探測前後基線。先核對組織及完整 Channel 識別，再借同一租約的 SDK。
    /// 呼叫端持有測試鎖與租約，須等待本方法完成後才反序釋放。正式共用宮格清單在本次開始時固定，
    /// 後續讀回與刪除不得混入其他 Channel 或另一次盤點的資源。
    /// </summary>
    internal static Task RunReconciledAsync(JobScope scope, MenuJobChannel channel, Guid operation,
        string evidenceRoot, IMenuJobLineLease line, MenuJobChannelAuthority authority,
        IReadOnlyList<SystemMenuInventoryEntry> systemMenus, SqlMenuCapacityStore capacity,
        MenuBuildRateBudget rate, CancellationToken ct, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(authority);
        ArgumentNullException.ThrowIfNull(systemMenus);
        ArgumentNullException.ThrowIfNull(capacity);
        ct.ThrowIfCancellationRequested();
        capacity.VerifyInitializationScope(scope);
        if (line.Channel != channel || systemMenus.Count > capacity.SystemReservedMenus)
            throw InvalidProbe();

        var shared = systemMenus.ToArray();
        return RunAsync(channel.Id, operation, evidenceRoot, line.Client, rate,
            token => MenuInventoryReconciler.CaptureBaselineAsync(scope, channel, authority, line, shared, capacity, token),
            ct, clock);
    }

    /// <summary>
    /// 以專用證據目錄執行一次探測。呼叫端須在原 T01 寫入鎖與適用的 SQL／D365 鎖內執行，
    /// 並在整段期間保持原短期 LINE 租約及權威基線讀取。失敗意圖禁止在此入口重新建立。
    /// </summary>
    internal static async Task RunAsync(Guid channel, Guid operation, string evidenceRoot, ILineMessagingClient client,
        MenuBuildRateBudget rate, Func<CancellationToken, Task<MenuChannelBaseline>> captureBaseline, CancellationToken ct,
        TimeProvider? clock = null)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(channel, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(operation, Guid.Empty);
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(rate);
        ArgumentNullException.ThrowIfNull(captureBaseline);
        ct.ThrowIfCancellationRequested();
        RequireOrdinaryPath(evidenceRoot);
        var intentPath = Path.Combine(evidenceRoot, "menu-probe-intent.json");
        if (File.Exists(intentPath) || Directory.Exists(intentPath))
            throw new InvalidOperationException("The T01 menu attempt is already journaled and needs reconciliation.");

        var baseline = await captureBaseline(ct).ConfigureAwait(false);
        if (baseline.ChannelId != channel || baseline.OrganizationId == Guid.Empty ||
            baseline.MenuCount is < 0 or >= MenuBudget.PlatformChannelLimit)
            throw InvalidProbe();
        var name = $"gs2-t01-probe-{operation:N}";
        var previous = await ReadMenusAsync(client, ct).ConfigureAwait(false);
        if (previous.Count != baseline.MenuCount ||
            previous.Values.Any(menu => string.Equals(menu.Name, name, StringComparison.Ordinal)))
            throw InvalidProbe();

        // F4 額度也可能已扣但回覆遺失，先落盤原作業與 UTC 時段，讓維運能對帳。
        clock ??= TimeProvider.System;
        var hour = clock.GetUtcNow().UtcTicks / TimeSpan.TicksPerHour;
        Save(intentPath, new { OperationId = operation, Name = name, Baseline = baseline, BudgetHourUtc = hour });

        // 先確認能清理才開始建立。額度回執缺失時，這次工作尚未送出 LINE 建立。
        RequireSameHour(hour, clock, ct);
        if (!await rate.TryAcquireDeleteAsync(channel, ct).ConfigureAwait(false))
            throw new InvalidOperationException("The T01 menu probe has no delete budget.");

        // 刪除額度的回覆可能跨整點。保留已落盤的作業，停止在下一筆額度前，避免跨時段混用。
        RequireSameHour(hour, clock, ct);
        if (!await rate.TryAcquireCreateAsync(channel, ct).ConfigureAwait(false))
            throw new InvalidOperationException("The T01 menu probe has no create budget.");
        RequireSameHour(hour, clock, ct);
        Save(Path.Combine(evidenceRoot, "menu-probe-budget.json"),
            new { OperationId = operation, BudgetHourUtc = hour, DeleteConfirmed = true, CreateConfirmed = true });

        RequireSameHour(hour, clock, ct);
        var createdId = await client.CreateRichMenuAsync(BuildMenu(name)).ConfigureAwait(false);
        var validId = MenuBuildSession.IsProviderId(createdId);
        // 供應商已返回時先留存已知結果，取消或下一次讀取故障仍可由原意圖對帳。此檔不授權刪除。
        Save(Path.Combine(evidenceRoot, "menu-probe-create-response.json"),
            new { OperationId = operation, MenuId = validId ? createdId : null, ValidId = validId });
        ct.ThrowIfCancellationRequested();
        if (!validId || previous.ContainsKey(createdId))
            throw InvalidProbe();

        var observed = await ReadMenusAsync(client, ct).ConfigureAwait(false);
        if (observed.Count != previous.Count + 1 || previous.Keys.Any(id => !observed.ContainsKey(id)) ||
            !observed.TryGetValue(createdId, out var created) || created.Name != name ||
            observed.Values.Count(menu => menu.Name == name) != 1)
            throw InvalidProbe();
        Save(Path.Combine(evidenceRoot, "menu-probe-created.json"), new { OperationId = operation, MenuId = createdId });

        RequireSameHour(hour, clock, ct);
        await client.DeleteRichMenuAsync(createdId).ConfigureAwait(false);
        Save(Path.Combine(evidenceRoot, "menu-probe-delete-response.json"), new { OperationId = operation, MenuId = createdId });
        ct.ThrowIfCancellationRequested();
        var restored = await captureBaseline(ct).ConfigureAwait(false);
        if (restored != baseline)
            throw InvalidProbe();
        ct.ThrowIfCancellationRequested();
        Save(Path.Combine(evidenceRoot, "menu-probe-final.json"), new { OperationId = operation, Baseline = restored });
    }

    /// <summary>LINE 回覆大小與正式 ID 皆須在已知範圍。最多保留一個 Channel 的讀回集合。</summary>
    private static async Task<Dictionary<string, ResponseRichMenu>> ReadMenusAsync(ILineMessagingClient client,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var source = await client.GetRichMenuListAsync().ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (source is null || source.Count > MenuBudget.PlatformChannelLimit)
            throw InvalidProbe();
        var result = new Dictionary<string, ResponseRichMenu>(source.Count, StringComparer.Ordinal);
        foreach (var menu in source)
        {
            if (menu is null || !MenuBuildSession.IsProviderId(menu.RichMenuId) || !result.TryAdd(menu.RichMenuId, menu))
                throw InvalidProbe();
        }
        return result;
    }

    /// <summary>使用固定合規尺寸及不可對外掛載的合成圖層，只測試宮格建立權限。</summary>
    private static RichMenu BuildMenu(string name) => new()
    {
        Name = name,
        ChatBarText = "測試宮格",
        Size = new ImagemapSize(2500, 843),
        Areas = [new ActionArea
        {
            Bounds = new ImagemapArea(0, 0, 2500, 843),
            Action = new MessageTemplateAction("測試", "G1-4")
        }]
    };

    /// <summary>避免跨 UTC 小時使用過期 F4 額度，且不在呼叫端取消後再發起供應商寫入。</summary>
    private static void RequireSameHour(long hour, TimeProvider clock, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (clock.GetUtcNow().UtcTicks / TimeSpan.TicksPerHour != hour)
            throw InvalidProbe();
    }

    /// <summary>以獨占新檔落盤並重讀確認。發起意圖一律保留，連結或半寫入不會授權後續 SDK 呼叫。</summary>
    private static void Save<T>(string path, T receipt)
    {
        RequireOrdinaryPath(path);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(receipt);
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        file.Write(bytes);
        file.Flush(flushToDisk: true);
        file.Position = 0;
        var observed = new byte[bytes.Length];
        file.ReadExactly(observed);
        if (file.Length != bytes.Length || !observed.AsSpan().SequenceEqual(bytes))
            throw new IOException("The T01 menu probe evidence could not be verified.");
    }

    /// <summary>檢查目標及所有上層。缺項由獨占建立處理，連結須在任何讀寫前拒絕。</summary>
    internal static void RequireOrdinaryPath(string path)
    {
        for (string? current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
        {
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("The T01 evidence path cannot be redirected.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    /// <summary>固定拒絕訊息，排查時只使用受控目錄中的原作業證據。</summary>
    private static InvalidOperationException InvalidProbe() =>
        new("The T01 menu probe scope, ownership or baseline could not be verified.");
}
