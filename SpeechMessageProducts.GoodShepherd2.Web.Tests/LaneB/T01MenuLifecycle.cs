/*
檔案整體說明
目的與定位：供 G1-4 的 T01 整組驗收依正式工作契約建立、重送、換版及清理單一測試教會的宮格。
主要功能與流程：確認目標教會起初沒有活動宮格，保留 Channel 基線及歷史列。每次工作完成後重讀
D365 與 LINE／C-012 對帳，核對精確作業、角色、正式宮格及清理狀態。階段交付本輪的正式列，回執保存失敗停止後續命令。延期或未知結果立即停止，
保留原作業識別，由呼叫者核對持久帳後處理。最終確認歷史列完整與 Channel 資源回到基線。
使用邊界與維護：本檔借用受控測試窗口的 handler、讀回及品牌準備操作。呼叫者須持 G1-4 三把測試鎖、
驗過組織及 T01、事先落盤保存三個伺服器作業識別，並在整個流程結束後歸還資源。此處只保留單次
有界且唯讀的資料投影，每階段最多十二筆舊版與十二筆新版，依序等候且在下次寫入前再確認取消。回執同步交給同一次測試的檔案擁有者保存，沒有憑證、背景工作、使用者資料或全域快取。
*/
using System.Text.Json;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.LaneB;

/// <summary>以既有工作及權威讀回執行一次整組驗收，錯誤或延期時絕不自行重試或清理不明資源。</summary>
internal static class T01MenuLifecycle
{
    /// <summary>
    /// 執行建立、同鍵重送、換版和精確清理。呼叫端事先核定角色及來源品牌，提供同一工作窗口
    /// 的權威教會與 Channel 讀回。建立與換版的已查證主鍵須先進受限回執才執行下一個命令。
    /// 清理後必須核對同一批列仍在且標為已清理，並驗證 LINE 與容量恢復基線後才交付終態。
    /// </summary>
    /// <remarks>呼叫端的同步回執擁有者僅收到這次驗收已驗證的唯讀狀態。保存故障沿原例外返回。</remarks>
    internal static async Task<MenuChannelBaseline> RunAsync(IScheduledJobHandler handler, JobScope scope,
        MenuJobChannel channel, (Guid Build, Guid Swap, Guid Cleanup) operation,
        IReadOnlyList<MenuRole> expectedRoles, Func<CancellationToken, MenuJobInventory?> readChurch,
        Func<CancellationToken, Task<MenuChannelBaseline>> captureChannel,
        Func<CancellationToken, Task> prepareSwap, Action<string, IReadOnlyList<D365MenuSetRecord>> saveReadback,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(saveReadback);
        if (scope.Product != GoodShepherd2Product.Name || scope.OrganizationId == Guid.Empty ||
            scope.TenantId is not Guid tenant || tenant == Guid.Empty || channel.Id == Guid.Empty ||
            handler.Name != MenuSetService.HandlerName || operation.Build == Guid.Empty ||
            operation.Swap == Guid.Empty || operation.Cleanup == Guid.Empty ||
            operation.Build == operation.Swap || operation.Build == operation.Cleanup ||
            operation.Swap == operation.Cleanup || expectedRoles.Count is < 1 or > 12)
            throw Reject();

        var roles = expectedRoles.Select(MenuBuildSession.RoleCode).ToHashSet(StringComparer.Ordinal);
        if (roles.Count != expectedRoles.Count)
            throw Reject();
        var historical = Read();
        if (historical.Any(row => row.State != D365MenuSetState.Cleaned ||
            row.TemplateVersion == operation.Build.ToString("N") || row.TemplateVersion == operation.Swap.ToString("N") ||
            row.TemplateVersion == operation.Cleanup.ToString("N")))
            throw Reject();
        var baseline = await CaptureAsync().ConfigureAwait(false);

        await ExecuteAsync("build", operation.Build).ConfigureAwait(false);
        var builtRows = Read();
        var original = RequireReady(builtRows, historical, operation.Build);
        var built = await CaptureAsync().ConfigureAwait(false);
        RequireCountDelta(baseline, built, original);
        saveReadback("built", Array.AsReadOnly(original));

        await ExecuteAsync("build", operation.Build).ConfigureAwait(false);
        if (!Read().SequenceEqual(builtRows) || await CaptureAsync().ConfigureAwait(false) != built)
            throw Reject();

        ct.ThrowIfCancellationRequested();
        await prepareSwap(ct).ConfigureAwait(false);
        await ExecuteAsync("swap", operation.Swap).ConfigureAwait(false);
        var originalCleaned = original.Select(row => row with { State = D365MenuSetState.Cleaned }).ToArray();
        D365MenuSetRecord[] retired = [.. historical, .. originalCleaned];
        var replacement = RequireReady(Read(), retired, operation.Swap);
        if (replacement.Select(row => row.RichMenuId).Intersect(original.Select(row => row.RichMenuId), StringComparer.Ordinal).Any())
            throw Reject();
        RequireCountDelta(baseline, await CaptureAsync().ConfigureAwait(false), replacement);
        D365MenuSetRecord[] swapped = [.. originalCleaned, .. replacement];
        saveReadback("swapped", Array.AsReadOnly(swapped));

        await ExecuteAsync("cleanup", operation.Cleanup).ConfigureAwait(false);
        D365MenuSetRecord[] cleaned = [.. originalCleaned, .. replacement.Select(row => row with
        {
            State = D365MenuSetState.Cleaned
        })];
        if (!Read().SequenceEqual(historical.Concat(cleaned).OrderBy(row => row.Id)) ||
            await CaptureAsync().ConfigureAwait(false) != baseline)
            throw Reject();
        ct.ThrowIfCancellationRequested();
        saveReadback("cleaned", Array.AsReadOnly(cleaned));
        return baseline;

        // 每次都取得脫離 SDK 的候選。以正式主鍵比較，不依賴讀回順序。
        D365MenuSetRecord[] Read()
        {
            ct.ThrowIfCancellationRequested();
            var result = readChurch(ct);
            ct.ThrowIfCancellationRequested();
            if (result is null || result.Channel != channel || result.Menus.Count > 4096 ||
                result.Menus.Any(row => row.Id == Guid.Empty || row.TenantId != tenant || row.ChannelId != channel.Id))
                throw Reject();
            var sorted = result.Menus.OrderBy(row => row.Id).ToArray();
            if (sorted.Select(row => row.Id).Distinct().Count() != sorted.Length)
                throw Reject();
            return sorted;
        }

        async Task<MenuChannelBaseline> CaptureAsync()
        {
            ct.ThrowIfCancellationRequested();
            var value = await captureChannel(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (value.OrganizationId != scope.OrganizationId || value.ChannelId != channel.Id)
                throw Reject();
            return value;
        }

        async Task ExecuteAsync(string verb, Guid id)
        {
            ct.ThrowIfCancellationRequested();
            var payload = new MenuSetJobPayload(1, verb, channel.Id.ToString("N"), id.ToString("N"), null, null);
            await handler.ExecuteAsync(scope, JsonSerializer.Serialize(payload, JsonSerializerOptions.Web), ct)
                .ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
        }

        D365MenuSetRecord[] RequireReady(D365MenuSetRecord[] snapshot, D365MenuSetRecord[] prior, Guid id)
        {
            var version = id.ToString("N");
            var ready = snapshot.Where(row => row.TemplateVersion == version).ToArray();
            if (ready.Length != roles.Count || !roles.SetEquals(ready.Select(row => row.RoleCode)) ||
                !snapshot.Where(row => row.TemplateVersion != version).SequenceEqual(prior.OrderBy(row => row.Id)))
                throw Reject();
            _ = MenuBuildSession.ReadVersionAliases(tenant, channel.Id, (id, ready), allowCleanupStates: false);
            return ready;
        }
    }

    /// <summary>對帳後確認整個 Channel 只增加本案的宮格、別名及活動容量。</summary>
    private static void RequireCountDelta(MenuChannelBaseline baseline, MenuChannelBaseline current,
        D365MenuSetRecord[] ready)
    {
        if (current.MenuCount - baseline.MenuCount != ready.Length ||
            current.ActiveMenuCount - baseline.ActiveMenuCount != ready.Length ||
            current.AliasCount - baseline.AliasCount != ready.Count(row => row.AliasId is not null))
            throw Reject();
    }

    /// <summary>回傳固定說明，診斷以原作業回執處理，錯誤不帶教會或供應商資源識別。</summary>
    private static InvalidOperationException Reject() =>
        new("The T01 church menu lifecycle could not be verified against its authoritative baseline.");
}
