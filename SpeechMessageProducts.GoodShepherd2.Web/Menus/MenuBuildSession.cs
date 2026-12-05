/*
檔案整體說明
目的與定位：G1-4 的 F4 建立工作使用此單次 session 將 C-020 發起帳與已核對 Channel 的 LINE SDK 組合。
主要功能與流程：先核對權威範圍，再依序合成並驗證整組圖面，LINE 目錄讀回成功才交由工作接手。
合成或開啟途中失敗會釋放所有已產生的圖面。以四欄帳與作業名稱確認同一張宮格。新建必須先取得持久
發起權。收到未知結果時只進行讀回，既有圖片必須與候選摘要相符，只有明確缺圖才補傳。所有圖片皆
確認後才建立缺少的別名。換版只允許從權威前版的同教會、同 Channel、同角色宮格接手別名，
更新前再讀單一別名，重讀完整別名組後才交付整組 D365 交易。回覆不明由原作業讀回續跑。
使用邊界與維護：外層工作在取得 Channel 閘門後開啟一次工作，傳入已重新授權的帳與借用的 LINE
client。寫 LINE 前再次由權威帳查核 Channel。session 是合成輸出 owner，最多十二張、各 1 MiB，
Host 完成開啟後可移交 LINE 短期租約，同一工作完成時連同合成輸出釋放。
遠端清單受單一 Channel 上限約束，不跨工作快取憑證、資料或請求。本工作由 F4 單一執行序依序 await，
釋放前必須排空，LINE SDK 呼叫沿用外層 client 的傳輸期限。媒體回應有獨立十五秒讀取期限，讀完
或出錯都釋放串流，最多讀 1 MiB 加一個位元組。任何衝突或未知結果均停止並交既有 F4 共用告警。
*/
using System.Buffers;
using System.Net;
using System.Security.Cryptography;
using Line.Messaging;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;

namespace SpeechMessageProducts.GoodShepherd2.Web.Menus;

/// <summary>一組已驗範圍的同步持久帳。每次操作須等待租約歸還，禁止將 SDK 參照交給 LINE 作業。</summary>
internal interface IMenuBuildLedger
{
    /// <summary>重新確認目前教會仍屬同一受測 Channel，失配時停止任何後續 LINE 寫入。</summary>
    void VerifyChannel(CancellationToken ct);
    /// <summary>以固定四欄鍵讀取作業版本中該角色的發起紀錄，只有完整空結果才回 null。</summary>
    D365MenuSetRecord? Read(string role, CancellationToken ct);
    /// <summary>確認持久新增發起權，衝突或回覆不明須阻擋 LINE 建立。</summary>
    void RecordAttempt(string role, string hash, CancellationToken ct);
    /// <summary>以候選摘要及列版本綁定讀回的正式 LINE 資源。</summary>
    void Bind(string role, string hash, string menuId, CancellationToken ct);
    /// <summary>同一筆交易將完整確認的版本標為可用。</summary>
    void Publish(IReadOnlyList<D365PreparedMenu> ready, CancellationToken ct);
}

/// <summary>具體建立階段。每個 session 由持鎖 F4 工作單獨擁有，借用 LINE client 與持久帳。</summary>
internal sealed class MenuBuildSession : IMenuBuildSession
{
    private const int MaximumImageBytes = 1024 * 1024;
    private static readonly SearchValues<char> LowerHex = SearchValues.Create("0123456789abcdef");
    private readonly Dictionary<Guid, MenuComposition> compositions;
    private readonly IMenuBuildLedger ledger;
    private readonly ILineMessagingClient line;
    private readonly Dictionary<string, List<ResponseRichMenu>> menusByName;
    private readonly Dictionary<string, string> initialAliases;
    private readonly Dictionary<string, (string Role, string Id)> previousAliases;
    private readonly HashSet<Guid> eligible = [];
    private readonly HashSet<Guid> confirmedAttempts = [];
    private readonly Dictionary<Guid, string> recognized = [];
    private readonly Dictionary<Guid, D365PreparedMenu> ready = [];
    private bool disposed;
    private IMenuJobLineLease? ownedLine;

    /// <summary>已移交的同 Channel 租約，換版借用到單次工作結束。</summary>
    internal IMenuJobLineLease OwnedLine => ownedLine ?? throw new InvalidOperationException("The menu job has no owned LINE lease.");

    /// <summary>整組開啟成功後取得唯一所有權，確認租約提供先前核對的 client。</summary>
    internal void AdoptLine(IMenuJobLineLease owner)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (ownedLine is not null || !ReferenceEquals(owner.Client, line) || owner.Channel.Id != ChannelId)
            throw InvalidCandidate();
        ownedLine = owner;
    }

    /// <summary>完成驗證並由目前工作持有的完整模板組。</summary>
    public MenuSetCandidate Candidate { get; }
    /// <summary>已核對且受 F4 閘門保護的 LINE Channel。</summary>
    public Guid ChannelId => Candidate.ChannelId;
    /// <summary>單一工作所允許的正式教會。</summary>
    public Guid ChurchId => Candidate.ChurchId;

    /// <summary>接手已驗證的輸出與借入依賴。只有整組開啟成功才接手輸出所有權。</summary>
    private MenuBuildSession(MenuSetCandidate candidate, Dictionary<Guid, MenuComposition> compositions,
        IMenuBuildLedger ledger, ILineMessagingClient line, Dictionary<string, List<ResponseRichMenu>> menusByName,
        Dictionary<string, string> aliases, Dictionary<string, (string Role, string Id)> previousAliases)
    {
        Candidate = candidate;
        this.compositions = compositions;
        this.ledger = ledger;
        this.line = line;
        this.menusByName = menusByName;
        initialAliases = aliases;
        this.previousAliases = previousAliases;
    }

    /// <summary>依已核准的固定候選組逐張合成，整組成功後才交付建置工作。合成或開啟失敗時歸還所有已交付圖面。</summary>
    /// <param name="candidate">權威教會與 Channel 核對後建立的完整模板組。</param>
    /// <param name="compose">同一次作業的圖面合成入口。每次成功須交付獨立且可處置的圖面，失敗須自行釋放未交付的資源。</param>
    /// <param name="ledger">同作用範圍且可重入的宮格資料帳。</param>
    /// <param name="line">本次 Channel 借用的有界 LINE SDK。</param>
    /// <param name="ct">F4 工作取消權杖，已發起的作業完整等候後再釋放。</param>
    /// <param name="previous">換版時由持久容量帳與權威宮格快照確認的前版證據。</param>
    internal static async Task<MenuBuildSession> OpenComposedAsync(MenuSetCandidate candidate,
        Func<MenuSetTemplateEntry, CancellationToken, Task<MenuComposition>> compose, IMenuBuildLedger ledger,
        ILineMessagingClient line, CancellationToken ct,
        (Guid OperationId, IReadOnlyList<D365MenuSetRecord> Menus)? previous = null)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(compose);
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(line);
        if (candidate.Entries.Count is 0 or > 12)
            throw InvalidCandidate();

        var previousAliases = ReadVersionAliases(candidate.ChurchId, candidate.ChannelId, previous, allowCleanupStates: true);
        ledger.VerifyChannel(ct);
        var pictures = new Dictionary<Guid, MenuComposition>(candidate.Entries.Count);
        var streams = new HashSet<Stream>(ReferenceEqualityComparer.Instance);
        var names = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            foreach (var entry in candidate.Entries)
            {
                ct.ThrowIfCancellationRequested();
                _ = RoleCode(entry.Role);
                if (entry.Alias is { } alias && !IsAlias(alias))
                    throw InvalidCandidate();
                var picture = await compose(entry, ct).ConfigureAwait(false) ?? throw InvalidCandidate();
                if (!streams.Add(picture.Png))
                    throw InvalidCandidate();
                pictures.Add(entry.TemplateId, picture);
                if (picture.RichMenu.Name is not { Length: 68 } name || !name.StartsWith("gs2_", StringComparison.Ordinal) ||
                    !IsLowerHex(name.AsSpan(4)) || !names.Add(name) ||
                    picture.ImageHash is not { Length: 64 } hash || !IsLowerHex(hash) ||
                    !picture.Png.CanRead || !picture.Png.CanSeek || picture.Png.Length is <= 0 or > MaximumImageBytes)
                    throw InvalidCandidate();
            }

            ledger.VerifyChannel(ct);
            var menus = await ReadMenusAsync(line, names, ct).ConfigureAwait(false);
            var aliases = await ReadAliasesAsync(line, ct).ConfigureAwait(false);
            return new MenuBuildSession(candidate, pictures, ledger, line, menus, aliases, previousAliases);
        }
        catch
        {
            foreach (var picture in pictures.Values)
                picture.Dispose();
            throw;
        }
    }

    /// <summary>驗證同範圍的單一版本，僅就緒版本能提供可移轉或保留的別名所有權。</summary>
    /// <remarks>原版已進清理時仍可驗證版本並讀回新版。此時不再允許由舊版改指向別名。</remarks>
    internal static Dictionary<string, (string Role, string Id)> ReadVersionAliases(Guid churchId, Guid channelId,
        (Guid OperationId, IReadOnlyList<D365MenuSetRecord> Menus)? versionEvidence, bool allowCleanupStates)
    {
        var aliases = new Dictionary<string, (string Role, string Id)>(StringComparer.Ordinal);
        if (versionEvidence is not { } source)
            return aliases;
        if (source.OperationId == Guid.Empty || source.Menus is not { Count: > 0 and <= 12 } ||
            source.Menus[0] is not { } first ||
            (first.State != D365MenuSetState.Ready && (!allowCleanupStates ||
                first.State is not (D365MenuSetState.CleanupPending or D365MenuSetState.Cleaned))))
            throw InvalidInventory();

        var version = source.OperationId.ToString("N");
        var rows = new HashSet<Guid>();
        var roles = new HashSet<string>(StringComparer.Ordinal);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in source.Menus)
        {
            if (row is null || row.TenantId != churchId || row.ChannelId != channelId ||
                row.TemplateVersion != version || row.State != first.State || row.Id == Guid.Empty || !rows.Add(row.Id) ||
                !roles.Add(row.RoleCode) || row.RichMenuId is not { } id || !IsProviderId(id) || !ids.Add(id))
                throw InvalidInventory();
            if (row.AliasId is { } alias && (!IsAlias(alias) || !aliases.TryAdd(alias, (row.RoleCode, id))))
                throw InvalidInventory();
        }
        if (first.State != D365MenuSetState.Ready)
            aliases.Clear();
        return aliases;
    }

    /// <summary>以持久帳、預期內容及 LINE 清單判斷是否允許開始。異主 alias 或不明結果不得繼續。</summary>
    public Task<MenuBuildReadback> ReadAsync(MenuSetTemplateEntry entry, CancellationToken ct)
    {
        var picture = ValidateEntry(entry, ct);
        var row = ledger.Read(RoleCode(entry.Role), ct);
        menusByName.TryGetValue(picture.RichMenu.Name, out var matches);
        if (matches is { Count: > 1 })
            throw InvalidInventory();
        var match = matches?.SingleOrDefault();
        if (entry.Alias is { } alias && initialAliases.TryGetValue(alias, out var target) &&
            (row is null || match is null || target != match.RichMenuId) &&
            !WasOwnedByPreviousRole(alias, RoleCode(entry.Role), target))
            throw new InvalidOperationException("The LINE alias is owned by a different menu.");

        if (row is null && match is null)
        {
            eligible.Add(entry.TemplateId);
            return Task.FromResult(new MenuBuildReadback(MenuBuildReadbackStatus.NeverAttempted, null));
        }

        if (row is null || row.TenantId != ChurchId || row.ChannelId != ChannelId || row.RoleCode != RoleCode(entry.Role) ||
            row.ImageHash != picture.ImageHash || row.State is not (D365MenuSetState.Creating or D365MenuSetState.Ready) ||
            (row.AliasId is not null && row.AliasId != entry.Alias) || match is null ||
            (row.RichMenuId is not null && row.RichMenuId != match.RichMenuId) ||
            !MatchesLayout(picture.RichMenu, match))
            return Task.FromResult(new MenuBuildReadback(MenuBuildReadbackStatus.Unknown, null));

        recognized.Add(entry.TemplateId, match.RichMenuId);
        return Task.FromResult(new MenuBuildReadback(MenuBuildReadbackStatus.Found, match.RichMenuId));
    }

    /// <summary>以本次完整讀回確認未發起後才寫唯一發起紀錄，失敗即棄用本次寫入資格。</summary>
    public Task MarkCreateAttemptedAsync(MenuSetTemplateEntry entry, CancellationToken ct)
    {
        var picture = ValidateEntry(entry, ct);
        if (!eligible.Remove(entry.TemplateId))
            throw new InvalidOperationException("The menu was not confirmed eligible for creation.");
        ledger.RecordAttempt(RoleCode(entry.Role), picture.ImageHash, ct);
        confirmedAttempts.Add(entry.TemplateId);
        return Task.CompletedTask;
    }

    /// <summary>消耗本次唯一發起資格才提交一次 LINE 建立。逾時的資格不會恢復。</summary>
    public async Task<string> CreateAsync(MenuSetTemplateEntry entry, CancellationToken ct)
    {
        var picture = ValidateEntry(entry, ct);
        if (!confirmedAttempts.Remove(entry.TemplateId))
            throw new InvalidOperationException("The menu creation attempt is not confirmed.");
        ledger.VerifyChannel(ct);
        var id = await line.CreateRichMenuAsync(picture.RichMenu).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (!IsProviderId(id))
            throw InvalidInventory();
        recognized.Add(entry.TemplateId, id);
        return id;
    }

    /// <summary>核對已辨認 ID 的圖片，僅在 404 時補傳，必須重新下載並比對完整內容才可發布。</summary>
    public async Task ConfirmReadyAsync(MenuSetTemplateEntry entry, string providerId, CancellationToken ct)
    {
        var picture = ValidateEntry(entry, ct);
        if (!recognized.TryGetValue(entry.TemplateId, out var id) || id != providerId)
            throw InvalidInventory();
        ledger.Bind(RoleCode(entry.Role), picture.ImageHash, id, ct);
        if (!await VerifyImageAsync(id, picture.ImageHash, ct).ConfigureAwait(false))
        {
            ledger.VerifyChannel(ct);
            picture.Png.Position = 0;
            await line.UploadRichMenuPngImageAsync(picture.Png, id).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (!await VerifyImageAsync(id, picture.ImageHash, ct).ConfigureAwait(false))
                throw new InvalidOperationException("LINE did not confirm the uploaded menu image.");
        }
        ready.Add(entry.TemplateId, new D365PreparedMenu(RoleCode(entry.Role), id, entry.Alias, picture.ImageHash));
    }

    /// <summary>圖片全部確認後才補或接手 alias，最後以再次讀回的完整組提交持久發布。</summary>
    public async Task PublishAsync(IReadOnlyList<MenuBuildReadyItem> confirmed, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(confirmed);
        if (confirmed.Count != compositions.Count || ready.Count != confirmed.Count)
            throw InvalidCandidate();
        var published = new List<D365PreparedMenu>(confirmed.Count);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in confirmed)
        {
            if (!ready.TryGetValue(item.TemplateId, out var menu) || menu.RichMenuId != item.ProviderId ||
                !ids.Add(item.ProviderId))
                throw InvalidCandidate();
            published.Add(menu);
        }

        ledger.VerifyChannel(ct);
        var names = compositions.Values.Select(picture => picture.RichMenu.Name).ToHashSet(StringComparer.Ordinal);
        var current = await ReadMenusAsync(line, names, ct).ConfigureAwait(false);
        foreach (var item in confirmed)
        {
            var definition = compositions[item.TemplateId].RichMenu;
            if (!current.TryGetValue(definition.Name, out var matches) ||
                matches is not [var match] || match.RichMenuId != item.ProviderId || !MatchesLayout(definition, match))
                throw InvalidInventory();
        }

        var aliases = await ReadAliasesAsync(line, ct).ConfigureAwait(false);
        var missing = new List<D365PreparedMenu>();
        var handoffs = new List<(D365PreparedMenu Menu, string PreviousId)>();
        foreach (var menu in published)
        {
            if (menu.AliasId is not { } alias)
                continue;
            if (!aliases.TryGetValue(alias, out var target))
                missing.Add(menu);
            else if (target != menu.RichMenuId)
            {
                if (!WasOwnedByPreviousRole(alias, menu.RoleCode, target))
                    throw new InvalidOperationException("The LINE alias target changed before group publication.");
                handoffs.Add((menu, target));
            }
        }

        foreach (var menu in missing)
        {
            ledger.VerifyChannel(ct);
            await line.CreateRichMenuAliasAsync(menu.RichMenuId, menu.AliasId!).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
        }

        foreach (var (menu, previousId) in handoffs)
            await HandoffAliasAsync(menu, previousId, ct).ConfigureAwait(false);

        if (missing.Count != 0 || handoffs.Count != 0)
        {
            aliases = await ReadAliasesAsync(line, ct).ConfigureAwait(false);
            if (published.Any(menu => menu.AliasId is { } alias &&
                (!aliases.TryGetValue(alias, out var id) || id != menu.RichMenuId)))
                throw new InvalidOperationException("LINE did not confirm the complete menu alias group.");
        }

        ledger.Publish(published.AsReadOnly(), ct);
    }

    /// <summary>別名與角色均須對上原版帳列，以免把另一個角色或外教會的資源視為合法前版。</summary>
    private bool WasOwnedByPreviousRole(string alias, string role, string target) =>
        previousAliases.TryGetValue(alias, out var expected) && expected == (role, target);

    /// <summary>在持有 Channel 閘門時重讀正式別名。只更新證實屬於同角色原版的指向。</summary>
    private async Task HandoffAliasAsync(D365PreparedMenu menu, string previousId, CancellationToken ct)
    {
        var alias = menu.AliasId!;
        ledger.VerifyChannel(ct);
        var actual = await line.GetRichMenuAliasAsync(alias).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (actual is null || actual.RichMenuAliasId != alias)
            throw InvalidInventory();
        if (actual.RichMenuId == menu.RichMenuId)
            return;
        if (actual.RichMenuId != previousId)
            throw InvalidInventory();

        ledger.VerifyChannel(ct);
        await line.UpdateRichMenuAliasAsync(alias, menu.RichMenuId).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
    }

    /// <summary>單一工作已排空後釋放圖面、私有索引與已經移交的 LINE 租約。</summary>
    public ValueTask DisposeAsync()
    {
        if (disposed)
            return ValueTask.CompletedTask;
        disposed = true;
        foreach (var picture in compositions.Values)
            picture.Dispose();
        compositions.Clear();
        menusByName.Clear();
        initialAliases.Clear();
        previousAliases.Clear();
        eligible.Clear();
        confirmedAttempts.Clear();
        recognized.Clear();
        ready.Clear();
        var owner = ownedLine;
        ownedLine = null;
        return owner?.DisposeAsync() ?? ValueTask.CompletedTask;
    }

    /// <summary>只許操作本次候選持有的原模板列，不接受同 ID 但不同角色或別名的外來候選。</summary>
    private MenuComposition ValidateEntry(MenuSetTemplateEntry entry, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(entry);
        if (!Candidate.Entries.Contains(entry) || !compositions.TryGetValue(entry.TemplateId, out var composition))
            throw InvalidCandidate();
        return composition;
    }

    /// <summary>下載持有者由本方法釋放，限制讀取的時間與位元組數，僅真正的 404 表示缺圖。</summary>
    private async Task<bool> VerifyImageAsync(string id, string expected, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ContentStream download;
        try { download = await line.DownloadRichMenuImageAsync(id).ConfigureAwait(false); }
        catch (Exception exception) when (IsProviderNotFound(exception))
        {
            ct.ThrowIfCancellationRequested();
            return false;
        }

        using (download)
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct))
        using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
        {
            deadline.CancelAfter(TimeSpan.FromSeconds(15));
            var buffer = new byte[16 * 1024];
            var length = 0;
            try
            {
                while (true)
                {
                    var count = await download.ReadAsync(buffer.AsMemory(0,
                        Math.Min(buffer.Length, MaximumImageBytes + 1 - length)), deadline.Token).ConfigureAwait(false);
                    if (count == 0)
                        break;
                    length += count;
                    if (length > MaximumImageBytes)
                        throw InvalidInventory();
                    hash.AppendData(buffer.AsSpan(0, count));
                }
                deadline.Token.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException exception) when (deadline.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                throw new TimeoutException("The LINE menu image readback exceeded its deadline.", exception);
            }
            ct.ThrowIfCancellationRequested();
            if (length == 0 || !string.Equals(Convert.ToHexStringLower(hash.GetHashAndReset()), expected, StringComparison.Ordinal))
                throw new InvalidOperationException("The LINE menu image differs from the prepared content.");
        }
        return true;
    }

    /// <summary>保留本作業所需的 LINE 版面，完整確認清單識別。相同名稱的不同 ID 會一併留下供衝突判定。</summary>
    private static async Task<Dictionary<string, List<ResponseRichMenu>>> ReadMenusAsync(ILineMessagingClient line,
        HashSet<string> expectedNames, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var inventory = await line.GetRichMenuListAsync().ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (inventory is null || inventory.Count > MenuBudget.PlatformChannelLimit)
            throw InvalidInventory();
        var menus = new Dictionary<string, List<ResponseRichMenu>>(StringComparer.Ordinal);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var menu in inventory)
        {
            if (menu is null || !IsProviderId(menu.RichMenuId) || !ids.Add(menu.RichMenuId))
                throw InvalidInventory();
            if (menu.Name is not { } name || !expectedNames.Contains(name))
                continue;
            if (!menus.TryGetValue(name, out var matches))
                menus.Add(name, matches = []);
            matches.Add(menu);
        }
        return menus;
    }

    /// <summary>完整讀回 Channel 別名，拒絕重複正式識別或無效歸屬。</summary>
    internal static async Task<Dictionary<string, string>> ReadAliasesAsync(ILineMessagingClient line, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var response = await line.GetRichMenuAliasListAsync().ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (response?.Aliases is not { Count: <= MenuBudget.PlatformChannelLimit } list)
            throw InvalidInventory();
        var result = new Dictionary<string, string>(list.Count, StringComparer.Ordinal);
        foreach (var alias in list)
            if (alias is null || !IsAlias(alias.RichMenuAliasId) || !IsProviderId(alias.RichMenuId) ||
                !result.TryAdd(alias.RichMenuAliasId, alias.RichMenuId))
                throw InvalidInventory();
        return result;
    }

    /// <summary>比對影像之外的必要圖面與實際熱區動作，避免把同名資源誤認為原作業。</summary>
    private static bool MatchesLayout(RichMenu expected, RichMenu actual)
    {
        if (expected.Size is not { } size || actual.Size is not { } other ||
            size.Width != other.Width || size.Height != other.Height || expected.Selected != actual.Selected ||
            expected.ChatBarText != actual.ChatBarText || expected.Areas is not { } areas ||
            actual.Areas is not { } remote || areas.Count != remote.Count)
            return false;

        for (var index = 0; index < areas.Count; index++)
        {
            var first = areas[index];
            var second = remote[index];
            if (first?.Bounds is not { } bounds || second?.Bounds is not { } remoteBounds ||
                bounds.X != remoteBounds.X || bounds.Y != remoteBounds.Y || bounds.Width != remoteBounds.Width ||
                bounds.Height != remoteBounds.Height || !MatchesAction(first.Action, second.Action))
                return false;
        }
        return true;
    }

    /// <summary>只比對核定模板支援的 LINE 動作欄位。LINE 宮格回傳的可選展示標籤不作身分。</summary>
    private static bool MatchesAction(ITemplateAction first, ITemplateAction second) => (first, second) switch
    {
        (UriTemplateAction a, UriTemplateAction b) => a.Uri == b.Uri,
        (PostbackTemplateAction a, PostbackTemplateAction b) => a.Data == b.Data && a.DisplayText == b.DisplayText,
        (RichMenuSwitchTemplateAction a, RichMenuSwitchTemplateAction b) =>
            a.RichMenuAliasId == b.RichMenuAliasId && a.Data == b.Data,
        _ => false
    };

    /// <summary>將固定教會角色投影成 C-020 四欄鍵的原始角色碼，共用角色使用另一流程。</summary>
    internal static string RoleCode(MenuRole role) => role switch
    {
        MenuRole.RegistrationReview => "①",
        MenuRole.Member => "②",
        MenuRole.GroupLeader => "③",
        MenuRole.StaffMemberService => "④",
        MenuRole.StaffAdministration => "⑤",
        MenuRole.GroupLeaderMemberService => "⑥",
        MenuRole.GroupLeaderAdministration => "⑦",
        MenuRole.TrialStaffAdministration => "⑤T",
        MenuRole.TrialGroupLeaderAdministration => "⑦T",
        _ => throw InvalidCandidate()
    };

    /// <summary>LINE SDK 和 HTTP 傳輸都只接受明確的 404。其他狀態仍由原呼叫端處理。</summary>
    internal static bool IsProviderNotFound(Exception error) =>
        error is LineResponseException { StatusCode: HttpStatusCode.NotFound } or
            HttpRequestException { StatusCode: HttpStatusCode.NotFound };

    /// <summary>堅持 LINE ID 的既有字元邊界，禁止輸入被解讀成 SDK 路徑結構。</summary>
    internal static bool IsProviderId(string? id) => id is { Length: > 9 and <= 100 } &&
        id.StartsWith("richmenu-", StringComparison.Ordinal) &&
        id.All(character => char.IsAsciiLetterOrDigit(character) || character == '-');

    /// <summary>只接受 LINE 既有別名形狀並限制回覆大小。</summary>
    internal static bool IsAlias(string? alias) => alias is { Length: > 0 and <= MenuAliasNaming.MaximumAliasLength } &&
        alias.All(character => character is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_');

    /// <summary>供應商指紋及圖片摘要使用固定小寫十六進位。</summary>
    private static bool IsLowerHex(ReadOnlySpan<char> value) =>
        !value.ContainsAnyExcept(LowerHex);

    /// <summary>固定診斷不包含帳、圖片與憑證資料。</summary>
    private static InvalidOperationException InvalidCandidate() => new("The church menu build candidate is invalid.");

    /// <summary>固定診斷不包含遠端回應或個資。</summary>
    private static InvalidOperationException InvalidInventory() => new("The LINE channel menu readback is inconsistent.");
}
