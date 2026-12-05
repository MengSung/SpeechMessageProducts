/*
檔案整體說明
目的與定位：將固定伺服器模板熱區轉成 LINE SDK DTO 及本次教會合成圖片，交給唯一 F4 工作執行外部佈建。
主要功能與流程：熱區目錄先驗角色、路徑、動作和來源雜湊；對純教會宮格再疊加已讀回品牌。LIFF 路徑
只透過固定 Host LIFF ID，postback 與 alias 依原封閉清冊轉換。申請 LIFF 僅供 S-A，缺席時拒絕該宮格。取得的 DTO、暫存底圖和像素工作全屬單次呼叫。
F4 作業使用含組織、教會、Channel、作業與內容的固定供應商名稱，以便重啟後辨認同次建立候選。
整組教會候選依權威試用或正式狀態選擇七張圖，四個別名由教會代碼及固定角色槽位產生。
使用邊界與維護：教會、Channel、Contact 與 Alias 的所有權及使用者授權由呼叫端及即時 F4 worker 重驗，
不是靠任意輸入或 LIFF URL 推導。D365 schema 不在本線寫入。本 composer 不建立、指派、刪除、
發布或保存 LINE 資源。PNG 和 renderer 借用依賴用畢確定關閉，不背景化未完成 I/O。真實合成測試
驗證固定尺寸、熱區、PNG／LINE 模型與 image hash；不宣稱 LINE 或 D365 已實機驗收。
*/
using System.Security.Cryptography;
using Line.Messaging;
using LineMessagingProcessor.RichMenus;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace SpeechMessageProducts.GoodShepherd2.Web.Menus;

/// <summary>依可信的部署模板與品牌資料建置 DTO 及臨時 PNG；本類別不執行任何 LINE 外部動作。</summary>
internal sealed class MenuComposer
{
    private readonly MenuTemplateCatalog catalog;
    private readonly RichMenuBrandRenderer imageRenderer;
    private readonly string churchLiffId;
    private readonly string? applyLiffId;

    /// <summary>DI 擁有固定清冊、字型圖面演算法和 Options 快照；跨教會不保存可變內容。</summary>
    internal MenuComposer(MenuTemplateCatalog catalog, RichMenuBrandRenderer imageRenderer,
        string churchLiffId, string? applyLiffId)
    {
        this.catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        this.imageRenderer = imageRenderer ?? throw new ArgumentNullException(nameof(imageRenderer));
        this.churchLiffId = ValidateLiffId(churchLiffId);
        this.applyLiffId = string.IsNullOrEmpty(applyLiffId) ? null : ValidateLiffId(applyLiffId);
    }

    /// <summary>依權威教會狀態及部署模板規劃七張候選，試用行政頁沿用同一個教會的行政別名槽位。</summary>
    internal MenuSetCandidate PlanChurchCandidate(MenuJobBrand brand, int perChurchLimit)
    {
        ArgumentNullException.ThrowIfNull(brand);
        var (staff, leader) = brand.Subscription switch
        {
            MenuSubscriptionStatus.Trial => (MenuRole.TrialStaffAdministration, MenuRole.TrialGroupLeaderAdministration),
            MenuSubscriptionStatus.Regular => (MenuRole.StaffAdministration, MenuRole.GroupLeaderAdministration),
            _ => throw new InvalidOperationException("The church menu subscription status is invalid.")
        };
        MenuSetTemplateEntry Entry(MenuRole role, MenuAliasRole? aliasRole = null)
        {
            var template = catalog[role];
            var alias = aliasRole is { } slot ? MenuAliasNaming.BuildChurchAlias(brand.TenantCode, slot) : null;
            return new MenuSetTemplateEntry(template.Id, role, template.ChatBarText, alias);
        }

        return MenuSetPlanner.BuildCandidate(brand.Channel.Id, brand.ChurchId,
        [
            Entry(MenuRole.RegistrationReview), Entry(MenuRole.Member), Entry(MenuRole.GroupLeader),
            Entry(MenuRole.StaffMemberService, MenuAliasRole.StaffMemberService),
            Entry(MenuRole.GroupLeaderMemberService, MenuAliasRole.GroupLeaderMemberService),
            Entry(staff, MenuAliasRole.StaffAdministration), Entry(leader, MenuAliasRole.GroupLeaderAdministration)
        ], perChurchLimit);
    }

    /// <summary>為 Channel 中該教會且角色匹配的唯一模板產生 DTO 與有界 PNG；成功結果由呼叫者 Dispose。</summary>
    internal async Task<MenuComposition> ComposeAsync(Guid churchId, MenuSetTemplateEntry entry,
        string churchName, Stream? logo, string backgroundHex, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (churchId == Guid.Empty)
            throw new ArgumentException("A server-verified church identity is required.", nameof(churchId));
        ArgumentNullException.ThrowIfNull(entry);
        if (IsChannelSharedRole(entry.Role))
            throw new InvalidDataException("A Channel-shared menu must be composed from its Channel scope.");
        var template = catalog[entry.Role];
        if (entry.TemplateId != template.Id || logo is null || !logo.CanSeek || !logo.CanRead ||
            logo.Length - logo.Position is < 1 or > 1024 * 1024)
            throw new InvalidDataException("The requested role or brand is outside the approved menu template.");

        return await ComposeTemplateAsync(template, churchId, isChannelShared: false, churchName, logo,
            backgroundHex, entry.Alias, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>為已核對的 F4 作業合成教會宮格，產生供應商讀回時使用的穩定名稱。</summary>
    /// <param name="organizationId">部署與當次租約確認的 D365 組織。</param>
    /// <param name="channelId">F4 閘門重驗的 LINE Channel 正式識別。</param>
    /// <param name="churchId">當次核對的教會識別，與 Channel 一併參與命名。</param>
    /// <param name="operationId">同一建立或換版意圖在所有重試沿用的伺服器作業識別。</param>
    /// <param name="entry">伺服器模板與已核對的固定別名槽位。</param>
    /// <param name="churchName">權威教會品牌文字，只用於圖面。</param>
    /// <param name="logo">借用的品牌圖片，由呼叫端負責關閉。</param>
    /// <param name="backgroundHex">權威品牌色，沿用相同圖片驗證。</param>
    /// <param name="ct">傳入單次合成，失敗時先釋放候選。</param>
    /// <returns>由呼叫端唯一擁有的宮格內容。名稱只提供關聯，讀回還須核對供應商及帳上識別。</returns>
    internal async Task<MenuComposition> ComposeForJobAsync(Guid organizationId, Guid channelId, Guid churchId,
        Guid operationId, MenuSetTemplateEntry entry, string churchName, Stream logo, string backgroundHex,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfEqual(organizationId, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(channelId, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(operationId, Guid.Empty);
        var composition = await ComposeAsync(churchId, entry, churchName, logo, backgroundHex, ct)
            .ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            // 教會工作只會產生教會 LIFF 路由。日後啟用 S-A 不得改變已發起工作的讀回提示。
            var claim = $"{organizationId:N}:{channelId:N}:{operationId:N}:{composition.RichMenu.Name}:{churchLiffId}:{entry.Alias}";
            composition.RichMenu.Name = "gs2_" + Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(claim)));
            return composition;
        }
        catch
        {
            composition.Dispose();
            throw;
        }
    }

    /// <summary>以固定 Channel 範圍產生 M0、S-A 或 S-M，不讀取任何教會品牌或租戶識別。</summary>
    /// <param name="channelId">由伺服器權威設定重驗的 Channel 主鍵。</param>
    /// <param name="role">三種固定 Channel 共用角色之一。</param>
    /// <param name="cancellationToken">目前 F4 工作的取消權杖。</param>
    /// <returns>由呼叫端持有並須釋放的 RichMenu DTO 與 PNG。</returns>
    /// <exception cref="ArgumentException">Channel GUID 為空。</exception>
    /// <exception cref="ArgumentOutOfRangeException">角色不是 Channel 共用角色。</exception>
    /// <exception cref="InvalidOperationException">管理員暫停宮格需要已核定的申請 LIFF。</exception>
    internal Task<MenuComposition> ComposeChannelSharedAsync(Guid channelId, MenuRole role,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (channelId == Guid.Empty)
            throw new ArgumentException("A server-verified Channel identity is required.", nameof(channelId));
        if (!IsChannelSharedRole(role))
            throw new ArgumentOutOfRangeException(nameof(role));

        if (role == MenuRole.ServiceSuspendedAdministrator && applyLiffId is null)
            throw new InvalidOperationException("The suspended administrator menu requires the approved apply LIFF application.");

        var template = catalog[role];
        return ComposeTemplateAsync(template, channelId, isChannelShared: true, "好牧人服務", null,
            "#FFFFFF", alias: null, cancellationToken);
    }

    /// <summary>建立一個 Channel 範圍的候選內容並由呼叫端擁有輸出串流。</summary>
    /// <param name="template">已驗證部署目錄的固定模板。</param>
    /// <param name="scopeId">已驗證的 Channel 或教會識別。</param>
    /// <param name="isChannelShared">決定命名範圍與是否保留通用頁首。</param>
    /// <param name="churchName">教會宮格使用已核准教會名稱；共用宮格只使用固定產品名稱。</param>
    /// <param name="logo">教會宮格借用的 PNG；Channel 共用宮格為 null。</param>
    /// <param name="backgroundHex">教會品牌色；Channel 共用宮格不使用租戶色。</param>
    /// <param name="alias">模板切換動作所屬範圍的核准 alias。</param>
    /// <param name="cancellationToken">目前 F4 工作的取消權杖。</param>
    /// <returns>呼叫端唯一擁有的組合與 PNG。</returns>
    private async Task<MenuComposition> ComposeTemplateAsync(MenuTemplate template, Guid scopeId,
        bool isChannelShared, string churchName, Stream? logo, string backgroundHex, string? alias,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var areas = new ActionArea[template.Areas.Count];
        for (var index = 0; index < areas.Length; index++)
        {
            var definition = template.Areas[index];
            areas[index] = new ActionArea
            {
                Bounds = new ImagemapArea(definition.Bounds.X, definition.Bounds.Y,
                    definition.Bounds.Width, definition.Bounds.Height),
                Action = CreateAction(definition, alias)
            };
        }

        var preserveHeader = isChannelShared || template.Role is MenuRole.ChannelDefault or MenuRole.ServiceSuspendedMember;
        var color = preserveHeader ? Color.White : ParseOpaqueHex(backgroundHex);
        await using var templateStream = new FileStream(template.SourceFile, FileMode.Open, FileAccess.Read,
            FileShare.Read, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var backdrop = await imageRenderer.RenderAsync(templateStream, logo,
            new RichMenuBrandStyle(churchName, color, FindBrandLayout(template), preserveHeader), cancellationToken)
            .ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            var imageHash = Convert.ToHexStringLower(SHA256.HashData(backdrop));
            backdrop.Position = 0;
            var scope = isChannelShared ? $"channel:{scopeId:N}" : scopeId.ToString("N");
            var richMenu = new RichMenu
            {
                Size = new ImagemapSize(2500, 1686),
                Name = "gs2_" + Convert.ToHexStringLower(SHA256.HashData(
                    System.Text.Encoding.UTF8.GetBytes($"{template.Id:N}:{template.Version}:{scope}:{imageHash}"))),
                ChatBarText = SafeChatBar(template.ChatBarText),
                Selected = false,
                Areas = areas
            };
            return new MenuComposition(richMenu, backdrop, imageHash);
        }
        catch
        {
            await backdrop.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static bool IsChannelSharedRole(MenuRole role) => role is MenuRole.ChannelDefault or
        MenuRole.ServiceSuspendedAdministrator or MenuRole.ServiceSuspendedMember;

    private ITemplateAction CreateAction(MenuTemplateArea definition, string? alias) => definition.Action switch
    {
        "churchLiff" => new UriTemplateAction(definition.Label,
            $"https://liff.line.me/{churchLiffId}{definition.Target}"),
        "applyLiff" => new UriTemplateAction(definition.Label,
            $"https://liff.line.me/{applyLiffId}{definition.Target}"),
        "postback" => new PostbackTemplateAction(definition.Label, definition.Target),
        "switch" => RichMenuActionFactory.SwitchToAlias(ResolveSwitchAlias(definition.Target,
                alias ?? throw new InvalidDataException("A switch action requires an owned alias.")),
            "switch=" + definition.Target, definition.Label),
        _ => throw new InvalidDataException("An unrecognized menu template action was encountered.")
    };

    private static RichMenuBrandLayout FindBrandLayout(MenuTemplate template)
    {
        if (template.Role == MenuRole.ChannelDefault)
            return new RichMenuBrandLayout(new Rectangle(0, 0, 2500, 240), new Rectangle(46, 30, 180, 180),
                new Rectangle(300, 30, 900, 180), new Rectangle(0, 240, 2500, 1446), Color.ParseHex("#ECF1F4"),
                [new RichMenuBrandTileLabel(new Rectangle(40, 300, 1170, 663), "加入我的教會", Color.White, Color.Black),
                 new RichMenuBrandTileLabel(new Rectangle(1290, 300, 1170, 663), "好牧人介紹", Color.White, Color.Black),
                 new RichMenuBrandTileLabel(new Rectangle(40, 993, 1170, 663), "常見問題", Color.White, Color.Black),
                 new RichMenuBrandTileLabel(new Rectangle(1290, 993, 1170, 663), "聯絡客服", Color.White, Color.Black)],
                [new RichMenuImageFill(new Rectangle(1450, 30, 1050, 210), Color.ParseHex("#2F3C7E"))]);

        if (template.Role == MenuRole.ServiceSuspendedMember)
            return new RichMenuBrandLayout(new Rectangle(0, 0, 2500, 240), new Rectangle(46, 30, 180, 180),
                new Rectangle(300, 30, 900, 180), new Rectangle(0, 240, 2500, 1446), Color.ParseHex("#E8F1EF"),
                [new RichMenuBrandTileLabel(new Rectangle(50, 270, 2400, 438), "服務暫停說明", Color.White, Color.Black),
                 new RichMenuBrandTileLabel(new Rectangle(50, 723, 2400, 438), "聯絡教會", Color.White, Color.Black),
                 new RichMenuBrandTileLabel(new Rectangle(50, 1176, 2400, 438), "常見問題", Color.White, Color.Black)],
                [new RichMenuImageFill(new Rectangle(300, 170, 2200, 70), Color.ParseHex("#4F5D66"))]);

        var title = template.Role == MenuRole.RegistrationReview
            ? new Rectangle(300, 30, 900, 180)
            : new Rectangle(318, 45, 800, 150);
        return new RichMenuBrandLayout(new Rectangle(0, 0, 2500, 240), new Rectangle(46, 30, 180, 180), title);
    }

    private static Color ParseOpaqueHex(string value)
    {
        if (value is null || value.Length != 7 || value[0] != '#' ||
            value.Skip(1).Any(character => !char.IsAsciiHexDigit(character)))
            throw new ArgumentException("The authoritative church brand color must be #RRGGBB.", nameof(value));
        return Color.ParseHex(value);
    }

    private static string ValidateLiffId(string value)
    {
        // 與 F6 主機採用相同識別字元，仍拒絕路徑、查詢及片段分隔字元。
        if (value is null || value.Length is < 8 or > 128 ||
            value.Any(character => !(char.IsAsciiLetterOrDigit(character) || character is '-' or '_')))
            throw new InvalidOperationException("The host LIFF application id is invalid.");
        return value;
    }

    private static string SafeChatBar(string value) => value.Length <= 14 ? value : value[..14];

    private static string ResolveSwitchAlias(string target, string currentAlias)
    {
        var aliases = new[] { "staff-m", "staff-a", "lead-m", "lead-a" };
        var currentSuffix = aliases.FirstOrDefault(suffix => currentAlias.EndsWith("-" + suffix,
            StringComparison.Ordinal));
        var nextSuffix = target switch
        {
            "staff-m" => "staff-m",
            "staff-a" => "staff-a",
            "lead-m" => "lead-m",
            "lead-a" => "lead-a",
            _ => null
        };
        if (currentSuffix is null || nextSuffix is null)
            throw new InvalidDataException("The menu switch alias slot is invalid.");
        var tenantCode = currentAlias[..^(currentSuffix.Length + 1)];
        if (tenantCode.Length is < 1 or > MenuAliasNaming.MaximumTenantCodeLength ||
            !tenantCode.All(character => char.IsAsciiLetterLower(character) || char.IsAsciiDigit(character) || character == '-'))
            throw new InvalidDataException("The current menu alias does not contain a valid tenant code.");
        return MenuAliasNaming.BuildChurchAlias(tenantCode, nextSuffix switch
        {
            "staff-m" => MenuAliasRole.StaffMemberService,
            "staff-a" => MenuAliasRole.StaffAdministration,
            "lead-m" => MenuAliasRole.GroupLeaderMemberService,
            "lead-a" => MenuAliasRole.GroupLeaderAdministration,
            _ => throw new InvalidDataException("The target menu alias slot is invalid.")
        });
    }
}

/// <summary>單次建置的 LINE 定義及 PNG stream 共同 owner；外部 client 僅可在此生命週期內 await 讀取。</summary>
internal sealed class MenuComposition(RichMenu richMenu, Stream png, string imageHash) : IDisposable
{
    /// <summary>固定 LINE 建立 API 的待佈建版面；個人 alias 由四個核定切換槽位另行管理。</summary>
    internal RichMenu RichMenu { get; } = richMenu;
    /// <summary>已完成 PNG，由此 composition 唯一擁有至呼叫端釋放。</summary>
    internal Stream Png { get; } = png;
    /// <summary>正規化內容的 SHA-256 指紋。</summary>
    internal string ImageHash { get; } = imageHash;

    /// <summary>確定釋放本次像素，不處置 Host renderer 或 LINE client。</summary>
    public void Dispose() => Png.Dispose();
}
