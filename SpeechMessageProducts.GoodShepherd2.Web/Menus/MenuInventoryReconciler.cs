/*
檔案整體說明
目的與定位：在建立 G1-4 的 C-012 Channel 容量帳前，比對 LINE 實際宮格、別名及權威所有權盤點。
主要功能與流程：先驗證完整 D365 教會宮格組及 Channel 共用資源的正式識別，再依序讀 LINE 宮格、別名與預設。
兩邊 ID 集合、別名指向及預設歸屬必須相符，才在受鎖維運入口安裝資料表並以候選初始化容量帳。已存在的容量帳不重寫，
返回前仍須以本次盤點逐筆確認該帳。拒絕重複、未知歸屬、
跨 Channel 與仍在建立、換版或待清理的帳。顯示名稱不參與身分或容量計算。
已安裝結構的站內入口先保存已對帳的盤點摘要才寫 SQL。驗收基線也核對實際 SQL 活動帳，以同一摘要比較清理前後。
信任邊界與生命週期：初始化先核對固定 SQL 組織和組織級維運範圍，再從 D365 讀回教會宮格。
呼叫端須於完整盤點與初始化期間阻止該 Channel 的其他寫入。共用資源的正式 ID 與別名來自已核對的維運帳。
LINE client 只借自同 Channel 的短期租約，呼叫端負責設定有界 HTTP 期限及釋放。SDK 不支援 caller 取消時仍完整 await，
取消後停止下一個呼叫或發布。暫存僅限本次兩份有界投影，不留憑證、重新整理工作或共享快取。
*/
using System.Security.Cryptography;
using System.Text.Json;
using Line.Messaging;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;

namespace SpeechMessageProducts.GoodShepherd2.Web.Menus;

/// <summary>已核對的 D365 宮格資料列與容量帳作業識別，兩者須由同一權威作業關聯證明。</summary>
internal readonly record struct MenuInventoryBinding(D365MenuSetRecord Row, Guid OperationId);

/// <summary>由 Channel 維運帳確認的共用宮格及其可選別名。共用宮格不扣教會活動容量。</summary>
internal readonly record struct SystemMenuInventoryEntry(string MenuId, string? AliasId);

/// <summary>單一測試部署的可比對基線。每次皆重讀權威來源，回執不含會友或秘密。</summary>
/// <param name="OrganizationId">查核過的部署組織，防止不同環境互相比對。</param>
/// <param name="ChannelId">查核過的正式 Channel 識別。</param>
/// <param name="MenuCount">LINE 已對帳的教會及共用宮格總數。</param>
/// <param name="AliasCount">已核對指向的 alias 數量。</param>
/// <param name="ActiveMenuCount">已對帳的平台 SQL 教會活動宮格張數。</param>
/// <param name="InventorySha256">固定排序的宮格、別名、預設及 D365 正式識別摘要。</param>
internal sealed record MenuChannelBaseline(Guid OrganizationId, Guid ChannelId, int MenuCount, int AliasCount,
    int ActiveMenuCount, string InventorySha256);

/// <summary>在單次受控 Channel 盤點中核對完整 LINE 資源並建立 SQL 容量帳的輸入。</summary>
internal static class MenuInventoryReconciler
{
    /// <summary>
    /// 在已限制 Channel 寫入的部署盤點中，從權威來源取教會宮格，比對 LINE 清單、別名與預設歸屬後才初始化。
    /// SDK 不會離開原租約。此方法只借用 LINE 租約，首次安裝資料表須使用已核定的測試平台 SQL。
    /// 資料表及 Channel 帳各只建立一次。重跑會保留原帳，
    /// 並在驗證原帳與本次盤點完全一致後才回傳 false。
    /// </summary>
    internal static Task<bool> InitializeAsync(JobScope scope, MenuJobChannel channel,
        MenuJobChannelAuthority authority, IMenuJobLineLease line, IReadOnlyList<SystemMenuInventoryEntry> systemMenus,
        SqlMenuCapacityStore capacity, CancellationToken cancellationToken) =>
        InitializeCoreAsync(scope, channel, authority, line, systemMenus, capacity, installSchema: true, beforeWrite: null, cancellationToken);

    /// <summary>
    /// 在既有 C-012 結構中初始化 Channel。呼叫端先確認結構與權限，並在 beforeWrite 同步保存盤點摘要。
    /// 回執寫入失敗時停在 SQL 寫入前。回傳前逐筆讀回活動帳，讓呼叫端辨識已確認的初始化結果。
    /// </summary>
    internal static Task<bool> InitializeInstalledAsync(JobScope scope, MenuJobChannel channel,
        MenuJobChannelAuthority authority, IMenuJobLineLease line, IReadOnlyList<SystemMenuInventoryEntry> systemMenus,
        SqlMenuCapacityStore capacity, Action<MenuChannelBaseline> beforeWrite, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(beforeWrite);
        return InitializeCoreAsync(scope, channel, authority, line, systemMenus, capacity, installSchema: false,
            beforeWrite, cancellationToken);
    }

    /// <summary>兩種入口共用同一盤點及容量帳讀回。只有部署入口有結構安裝責任。</summary>
    private static async Task<bool> InitializeCoreAsync(JobScope scope, MenuJobChannel channel,
        MenuJobChannelAuthority authority, IMenuJobLineLease line, IReadOnlyList<SystemMenuInventoryEntry> systemMenus,
        SqlMenuCapacityStore capacity, bool installSchema, Action<MenuChannelBaseline>? beforeWrite,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(capacity);
        ArgumentNullException.ThrowIfNull(authority);
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(systemMenus);
        cancellationToken.ThrowIfCancellationRequested();
        capacity.VerifyInitializationScope(scope);
        if (line.Channel != channel || systemMenus.Count > capacity.SystemReservedMenus)
            throw InvalidInventory();

        var shared = systemMenus.ToArray();
        var churchMenus = authority.ReadInitializationMenus(scope, channel, cancellationToken);
        var candidate = await ReadAsync(channel.Id, line.Client, churchMenus, shared, cancellationToken)
            .ConfigureAwait(false);
        var defaultMenu = await ReadVerifiedDefaultAsync(line.Client, shared, cancellationToken).ConfigureAwait(false);
        beforeWrite?.Invoke(BuildBaseline(scope, channel, churchMenus, shared, candidate, defaultMenu, cancellationToken));
        if (installSchema)
            await capacity.InstallSchemaAsync(scope, cancellationToken).ConfigureAwait(false);
        var created = await capacity.InitializeChannelAsync(channel.Id, candidate, cancellationToken).ConfigureAwait(false);
        if (!created || beforeWrite is not null)
            await capacity.VerifyQuiescentInventoryAsync(scope, channel.Id, candidate, cancellationToken).ConfigureAwait(false);
        return created;
    }

    /// <summary>在已隔離寫入的同一測試窗口取樣，確認三方活動帳一致且無待處理換版或清理後，再發布同版可比較回執。</summary>
    internal static async Task<MenuChannelBaseline> CaptureBaselineAsync(JobScope scope, MenuJobChannel channel,
        MenuJobChannelAuthority authority, IMenuJobLineLease line, IReadOnlyList<SystemMenuInventoryEntry> systemMenus,
        SqlMenuCapacityStore capacity, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(capacity);
        ArgumentNullException.ThrowIfNull(authority);
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(systemMenus);
        ct.ThrowIfCancellationRequested();
        capacity.VerifyInitializationScope(scope);
        if (line.Channel != channel || systemMenus.Count > capacity.SystemReservedMenus)
            throw InvalidInventory();

        var shared = systemMenus.ToArray();
        var churchMenus = authority.ReadInitializationMenus(scope, channel, ct);
        var client = line.Client;
        var inventory = await ReadAsync(channel.Id, client, churchMenus, shared, ct).ConfigureAwait(false);
        var defaultMenu = await ReadVerifiedDefaultAsync(client, shared, ct).ConfigureAwait(false);
        await capacity.VerifyQuiescentInventoryAsync(scope, channel.Id, inventory, ct).ConfigureAwait(false);
        return BuildBaseline(scope, channel, churchMenus, shared, inventory, defaultMenu, ct);
    }

    /// <summary>將已核對的 D365 與 LINE 盤點投影為固定摘要。此純函式不讀寫 SQL 或外部服務。</summary>
    private static MenuChannelBaseline BuildBaseline(JobScope scope, MenuJobChannel channel,
        IReadOnlyList<MenuInventoryBinding> churchMenus, SystemMenuInventoryEntry[] shared,
        IReadOnlyList<MenuCapacityInventoryItem> inventory, string? defaultMenu, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // 欄位順序以此回執版本為準。只納入已對帳的正式身分與狀態，不保留供應商回覆或顯示名稱。
        var contents = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Version = 1,
            Default = defaultMenu,
            Shared = shared.OrderBy(row => row.MenuId, StringComparer.Ordinal).ToArray(),
            Churches = churchMenus.OrderBy(item => item.Row.Id).Select(item => new
            {
                item.Row.Id, item.Row.TenantId, item.OperationId, item.Row.RoleCode, item.Row.RichMenuId,
                item.Row.AliasId, item.Row.ImageHash
            }).ToArray()
        });
        ct.ThrowIfCancellationRequested();
        return new MenuChannelBaseline(scope.OrganizationId, channel.Id, churchMenus.Count + shared.Length,
            churchMenus.Count(item => item.Row.AliasId is not null) + shared.Count(item => item.AliasId is not null),
            inventory.Sum(item => item.Quantity), Convert.ToHexString(SHA256.HashData(contents)));
    }

    /// <summary>只把明確 404 當成沒有預設宮格。已送出的 SDK 呼叫先排空，取消後不發布推測結果。</summary>
    private static async Task<string?> ReadVerifiedDefaultAsync(ILineMessagingClient client,
        IReadOnlyList<SystemMenuInventoryEntry> shared, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            var value = await client.GetDefaultRichMenuIdAsync().ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return MenuBuildSession.IsProviderId(value) && shared.Any(menu => menu.MenuId == value)
                ? value : throw InvalidInventory();
        }
        catch (Exception exception) when (MenuBuildSession.IsProviderNotFound(exception))
        {
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }

    /// <summary>
    /// 讀取完整 LINE 宮格與別名。只有全部資源都與指定 Channel 的已核對帳一致，才回傳容量候選。
    /// 已清理的歷史列須在上游先依權威狀態分類，仍存在於 LINE 的無主宮格會使此讀取失敗。
    /// </summary>
    internal static async Task<IReadOnlyList<MenuCapacityInventoryItem>> ReadAsync(Guid channelId,
        ILineMessagingClient client, IReadOnlyList<MenuInventoryBinding> churchMenus,
        IReadOnlyList<SystemMenuInventoryEntry> systemMenus, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(channelId, Guid.Empty);
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(churchMenus);
        ArgumentNullException.ThrowIfNull(systemMenus);
        cancellationToken.ThrowIfCancellationRequested();
        if (churchMenus.Count > MenuBudget.PlatformChannelLimit ||
            systemMenus.Count > MenuBudget.PlatformChannelLimit - churchMenus.Count)
            throw InvalidInventory();

        var expectedMenus = new HashSet<string>(StringComparer.Ordinal);
        var expectedAliases = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var system in systemMenus)
            AddOwnership(expectedMenus, expectedAliases, system.MenuId, system.AliasId);

        var rowIds = new HashSet<Guid>();
        var alternateKeys = new HashSet<(Guid Tenant, string Version, string Role)>();
        var byOperation = new Dictionary<(Guid Tenant, Guid Operation), (string Version, int Count)>();
        foreach (var binding in churchMenus)
        {
            var row = binding.Row;
            if (row is null || row.ChannelId != channelId || row.TenantId == Guid.Empty || binding.OperationId == Guid.Empty ||
                row.Id == Guid.Empty || !rowIds.Add(row.Id) || row.State != D365MenuSetState.Ready ||
                string.IsNullOrWhiteSpace(row.RoleCode) || string.IsNullOrWhiteSpace(row.TemplateVersion) ||
                !alternateKeys.Add((row.TenantId, row.TemplateVersion.ToUpperInvariant(), row.RoleCode)))
                throw InvalidInventory();

            var key = (row.TenantId, binding.OperationId);
            if (byOperation.TryGetValue(key, out var group) &&
                !string.Equals(group.Version, row.TemplateVersion, StringComparison.Ordinal))
                throw InvalidInventory();

            AddOwnership(expectedMenus, expectedAliases, row.RichMenuId, row.AliasId);
            byOperation[key] = (row.TemplateVersion, group.Count + 1);
        }

        var providerMenus = await client.GetRichMenuListAsync().ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (providerMenus is null || providerMenus.Count != expectedMenus.Count)
            throw InvalidInventory();
        foreach (var menu in providerMenus)
        {
            if (menu?.RichMenuId is not string id || !expectedMenus.Remove(id))
                throw InvalidInventory();
        }
        if (expectedMenus.Count != 0)
            throw InvalidInventory();

        var providerAliases = await client.GetRichMenuAliasListAsync().ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (providerAliases?.Aliases is not { } aliases || aliases.Count != expectedAliases.Count)
            throw InvalidInventory();
        foreach (var alias in aliases)
        {
            if (alias?.RichMenuAliasId is not string id || !expectedAliases.Remove(id, out var target) ||
                !string.Equals(alias.RichMenuId, target, StringComparison.Ordinal))
                throw InvalidInventory();
        }
        if (expectedAliases.Count != 0)
            throw InvalidInventory();

        var candidate = byOperation.Select(group =>
            new MenuCapacityInventoryItem(group.Key.Tenant, group.Key.Operation, group.Value.Count)).ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        return Array.AsReadOnly(candidate);
    }

    /// <summary>驗證每筆正式宮格及 alias 唯一且可比較，不以顯示名稱清洗、合併或猜測所有權。</summary>
    private static void AddOwnership(HashSet<string> menus, Dictionary<string, string> aliases, string? menuId,
        string? aliasId)
    {
        const string prefix = "richmenu-";
        if (menuId is null || menuId.Length <= prefix.Length || menuId.Length > 100 ||
            !menuId.StartsWith(prefix, StringComparison.Ordinal) ||
            !menuId.All(character => char.IsAsciiLetterOrDigit(character) || character == '-') || !menus.Add(menuId))
            throw InvalidInventory();
        if (aliasId is not null &&
            (aliasId.Length is 0 or > MenuAliasNaming.MaximumAliasLength ||
             !aliasId.All(character => character is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_') ||
             !aliases.TryAdd(aliasId, menuId)))
            throw InvalidInventory();
    }

    /// <summary>只回固定拒絕理由，避免診斷輸出外部資源識別或租戶資料。</summary>
    private static InvalidOperationException InvalidInventory() =>
        new("The LINE menu inventory and the authoritative Channel ledger do not match.");
}
