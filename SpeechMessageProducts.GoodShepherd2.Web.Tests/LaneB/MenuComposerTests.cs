/*
檔案整體說明
目的與定位：驗證 G1-4 圖面合成保留底圖品牌區外的像素，同時能替 M0／S-M 完整重繪安全熱區，
防止來源示範圖的錯誤動作仍露在發布圖上。
主要功能與流程：以 2500×1686 合成底圖搭配兩個合成 Logo，並在指定整頁重繪框內生成格位，解碼像素後
驗證 Logo 色、文字像素、畫布尺寸、重繪區外未變色、輸出大小及不同並行請求隔離。另注入非方形 Logo
與預取消要求，確認沒有輸出，且借用串流仍由測試 owner 持有。
另以同一圖片、模板與教會重送，驗證伺服器作業名稱可重現，換作業或 Channel 則產生另一個名稱。
注入缺少申請 LIFF 的部署設定，教會工作仍完成且命名跨部署一致，依賴申請 LIFF 的 S-A 則拒絕。
使用邊界與維護：測試各自擁有圖片、文字資料與輸入／輸出串流，全部用 using 釋放並等待 Task 結束。
測試字型使用 repo 既有第三方 Robot 純西文字形，用於固定測試文字；CJK 字型由部署 Windows 主機擁有，
不進 repo。範例圖／M2 手機實際畫質仍待另外驗收，沒有 LINE 或 D365 連線。
*/
using LineMessagingProcessor.RichMenus;
using Line.Messaging;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using SixLabors.Fonts;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.LaneB;

/// <summary>以真 ImageSharp 像素驗證品牌、區域重繪、LINE DTO 動作、取消及輸入所有權。</summary>
public sealed class MenuComposerTests
{
    private static readonly string[] ExpectedM0Uris =
    [
        "https://liff.line.me/1234567890-Ab_cd12/join",
        "https://liff.line.me/1234567890-Ab_cd12/about-goodshepherd",
        "https://liff.line.me/1234567890-Ab_cd12/faq",
        "https://liff.line.me/1234567890-Ab_cd12/support"
    ];

    /// <summary>不同教會同時產生相同尺寸圖片，Logo、品牌色與文字不跨進另一個請求。</summary>
    [Fact]
    public async Task MenuComposer_ConcurrentChurches_PreserveTemplateAndIsolateBranding()
    {
        using var backdropA = MakePng(2500, 1686, Color.SkyBlue);
        using var backdropB = MakePng(2500, 1686, Color.SkyBlue);
        using var logoA = MakePng(100, 100, Color.Red);
        using var logoB = MakePng(100, 100, Color.Green);
        var renderer = new RichMenuBrandRenderer(LoadTestFont());
        var darkBrand = new RichMenuBrandStyle("Dawn", Color.Black,
            new RichMenuBrandLayout(new Rectangle(0, 0, 2500, 240), new Rectangle(25, 25, 180, 180),
                new Rectangle(235, 45, 700, 150)));
        var lightBrand = new RichMenuBrandStyle("River", Color.White,
            new RichMenuBrandLayout(new Rectangle(0, 0, 2500, 240), new Rectangle(25, 25, 180, 180),
                new Rectangle(235, 45, 700, 150)));

        var first = renderer.RenderAsync(backdropA, logoA, darkBrand, CancellationToken.None);
        var second = renderer.RenderAsync(backdropB, logoB, lightBrand, CancellationToken.None);
        await Task.WhenAll(first, second);
        using var outputA = await first;
        using var outputB = await second;
        AssertRendered(outputA, Color.Red, Color.Black, Color.White);
        AssertRendered(outputB, Color.Green, Color.White, Color.Black);
        Assert.True(backdropA.CanRead && backdropB.CanRead && logoA.CanRead && logoB.CanRead);
    }

    /// <summary>M0 的舊六格藝術被不透明重繪區覆蓋，輸出圖面與 DTO 只有四個核定 Church 動作。</summary>
    [Fact]
    public async Task MenuComposer_M0_ContainsOnlyChurchDefaultActionsAndRedrawsBody()
    {
        var catalog = MenuTemplateCatalog.Load(LocateTemplates());
        var renderer = new RichMenuBrandRenderer(LoadWindowsCjkFont());
        var composer = new MenuComposer(catalog, renderer, "1234567890-Ab_cd12", "abcdefgh");
        using var candidate = await new ChannelSharedMenus(composer).ComposeAsync(Guid.NewGuid(),
            CancellationToken.None);
        var result = candidate.Entries[0].Composition;

        Assert.Equal(ExpectedM0Uris,
            result.RichMenu.Areas.Select(area => Assert.IsType<UriTemplateAction>(area.Action).Uri));
        using var pixels = Image.Load<Rgba32>(result.Png);
        Assert.Equal((2500, 1686), (pixels.Width, pixels.Height));
        Assert.Equal(Color.White.ToPixel<Rgba32>(), pixels[100, 500]);
        Assert.Equal(Color.ParseHex("#2F3C7E").ToPixel<Rgba32>(), pixels[1800, 80]);
        Assert.Equal(Color.ParseHex("#2F3C7E").ToPixel<Rgba32>(), pixels[2200, 100]);
        Assert.Contains(Enumerable.Range(400, 450), y => Enumerable.Range(300, 600)
            .Any(x => pixels[x, y].R < 100));
        Assert.True(result.Png.Length < 1024 * 1024);
    }

    /// <summary>原 S-A 風格只保留外框，S-M 從新生成的格位沒有付款、卡片或管理路由。</summary>
    [Fact]
    public async Task MenuComposer_SuspendedMember_RedrawsBodyWithoutAdministratorActions()
    {
        var catalog = MenuTemplateCatalog.Load(LocateTemplates());
        var composer = new MenuComposer(catalog, new RichMenuBrandRenderer(LoadWindowsCjkFont()),
            "12345678", "abcdefgh");
        using var candidate = await new ChannelSharedMenus(composer).ComposeAsync(Guid.NewGuid(),
            CancellationToken.None);
        var result = candidate.Entries[2].Composition;

        Assert.All(result.RichMenu.Areas,
            area => Assert.IsType<UriTemplateAction>(area.Action));
        Assert.DoesNotContain(result.RichMenu.Areas,
            area => ((UriTemplateAction)area.Action).Uri.Contains("pricing", StringComparison.Ordinal) ||
                    ((UriTemplateAction)area.Action).Uri.Contains("/admin/", StringComparison.Ordinal));
        Assert.Equal(3, result.RichMenu.Areas.Count);
        using var pixels = Image.Load<Rgba32>(result.Png);
        Assert.Equal(Color.ParseHex("#4F5D66").ToPixel<Rgba32>(), pixels[1000, 200]);
        Assert.Contains(Enumerable.Range(350, 350), y => Enumerable.Range(900, 700)
            .Any(x => pixels[x, y].R < 100));
    }

    /// <summary>管理頁使用核定 LIFF host、管理中心目標及本教會的另一個正式 alias 槽。</summary>
    [Fact]
    public async Task MenuComposer_Administration_UsesManagementRouteAndChurchAlias()
    {
        var catalog = MenuTemplateCatalog.Load(LocateTemplates());
        using var logo = MakePng(64, 64, Color.Gold);
        var composer = new MenuComposer(catalog, new RichMenuBrandRenderer(LoadTestFont()),
            "12345678", "abcdefgh");
        var entry = new MenuSetTemplateEntry(catalog[MenuRole.StaffAdministration].Id,
            MenuRole.StaffAdministration, "Administrative", "dawn-staff-a");

        using var result = await composer.ComposeAsync(Guid.NewGuid(), entry, "Dawn Church", logo,
            "#203050", CancellationToken.None);

        Assert.Equal(64, result.ImageHash.Length);
        var actions = result.RichMenu.Areas.Select(area => area.Action).ToArray();
        Assert.Contains(actions, action => action is UriTemplateAction
        {
            Uri: "https://liff.line.me/12345678/admin"
        });
        Assert.Contains(actions, action => action is RichMenuSwitchTemplateAction
        {
            RichMenuAliasId: "dawn-staff-m"
        });
        Assert.All(actions.OfType<UriTemplateAction>(), action => Assert.StartsWith(
            "https://liff.line.me/12345678/", action.Uri, StringComparison.Ordinal));
    }

    /// <summary>申請 LIFF 缺席時仍可建立教會宮格。補上 S-A 設定不改原教會作業識別。</summary>
    [Fact]
    public async Task ComposeForJob_WithoutApplyLiff_KeepsChurchIdentityAndRefusesSuspendedAdmin()
    {
        var catalog = MenuTemplateCatalog.Load(LocateTemplates());
        var renderer = new RichMenuBrandRenderer(LoadTestFont());
        var churchOnly = new MenuComposer(catalog, renderer, "12345678", "");
        var alsoApply = new MenuComposer(catalog, renderer, "12345678", "abcdefgh");
        var entry = new MenuSetTemplateEntry(catalog[MenuRole.Member].Id, MenuRole.Member, "Member", null);
        var organization = Guid.NewGuid();
        var church = Guid.NewGuid();
        var channel = Guid.NewGuid();
        var operation = Guid.NewGuid();
        using var firstLogo = MakePng(64, 64, Color.Gold);
        using var secondLogo = MakePng(64, 64, Color.Gold);
        using var first = await churchOnly.ComposeForJobAsync(organization, channel, church, operation,
            entry, "Dawn Church", firstLogo, "#203050", CancellationToken.None);
        using var second = await alsoApply.ComposeForJobAsync(organization, channel, church, operation,
            entry, "Dawn Church", secondLogo, "#203050", CancellationToken.None);

        Assert.Equal(first.RichMenu.Name, second.RichMenu.Name);
        Assert.Equal(first.ImageHash, second.ImageHash);
        await Assert.ThrowsAsync<InvalidOperationException>(() => churchOnly.ComposeChannelSharedAsync(
            channel, MenuRole.ServiceSuspendedAdministrator, CancellationToken.None));
    }

    /// <summary>同作業的 LINE 識別提示可讀回，其他 Channel 或操作即使圖片相同也不會混用。</summary>
    [Fact]
    public async Task ComposeForJob_SeparatesSameContentByAuthorityAndOperation()
    {
        var catalog = MenuTemplateCatalog.Load(LocateTemplates());
        var composer = new MenuComposer(catalog, new RichMenuBrandRenderer(LoadTestFont()), "12345678", "abcdefgh");
        var entry = new MenuSetTemplateEntry(catalog[MenuRole.Member].Id, MenuRole.Member, "Member", null);
        var organization = Guid.NewGuid();
        var church = Guid.NewGuid();
        var channel = Guid.NewGuid();
        var operation = Guid.NewGuid();

        async Task<(string Name, string ImageHash)> Compose(Guid selectedChannel, Guid selectedOperation)
        {
            using var logo = MakePng(64, 64, Color.Gold);
            using var menu = await composer.ComposeForJobAsync(organization, selectedChannel, church, selectedOperation,
                entry, "Dawn Church", logo, "#203050", CancellationToken.None);
            return (menu.RichMenu.Name, menu.ImageHash);
        }

        var first = await Compose(channel, operation);
        Assert.Equal(first, await Compose(channel, operation));
        var nextOperation = await Compose(channel, Guid.NewGuid());
        var nextChannel = await Compose(Guid.NewGuid(), operation);
        Assert.Equal(first.ImageHash, nextOperation.ImageHash);
        Assert.Equal(first.ImageHash, nextChannel.ImageHash);
        Assert.Equal(3, new[] { first.Name, nextOperation.Name, nextChannel.Name }.Distinct(StringComparer.Ordinal).Count());
        Assert.Matches("^gs2_[0-9a-f]{64}$", first.Name);
    }

    /// <summary>錯誤 Logo 尺寸與預取消均拒絕產圖，借用的輸入 stream 仍可供呼叫端釋放。</summary>
    [Fact]
    public async Task MenuComposer_InvalidLogoAndCancellation_RejectWithoutClosingInputs()
    {
        using var backdrop = MakePng(2500, 1686, Color.SkyBlue);
        using var logo = MakePng(50, 100, Color.Red);
        var renderer = new RichMenuBrandRenderer(LoadTestFont());
        var style = new RichMenuBrandStyle("Dawn", Color.Black,
            new RichMenuBrandLayout(new Rectangle(0, 0, 2500, 240), new Rectangle(25, 25, 180, 180),
                new Rectangle(235, 45, 700, 150)));

        await Assert.ThrowsAsync<ArgumentException>(() => renderer.RenderAsync(backdrop, logo, style, CancellationToken.None));
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            renderer.RenderAsync(backdrop, logo, style, cancellation.Token));
        Assert.True(backdrop.CanRead && logo.CanRead);
    }

    private static void AssertRendered(Stream result, Color logo, Color background, Color foreground)
    {
        Assert.Equal(0, result.Position);
        Assert.InRange(result.Length, 1, 1024 * 1024);
        using var image = Image.Load<Rgba32>(result);
        Assert.Equal((2500, 1686), (image.Width, image.Height));
        Assert.Equal(logo.ToPixel<Rgba32>(), image[115, 115]);
        Assert.Equal(background.ToPixel<Rgba32>(), image[10, 10]);
        Assert.Equal(Color.SkyBlue.ToPixel<Rgba32>(), image[1200, 300]);
        var text = foreground.ToPixel<Rgba32>();
        Assert.Contains(Enumerable.Range(45, 150), y =>
            Enumerable.Range(235, 700).Any(x => image[x, y] == text));
    }

    private static MemoryStream MakePng(int width, int height, Color color)
    {
        using var image = new Image<Rgba32>(width, height, color);
        var stream = new MemoryStream();
        image.SaveAsPng(stream);
        stream.Position = 0;
        return stream;
    }

    private static Font LoadTestFont()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var path = Path.Combine(directory.FullName, "SpeechMessageProducts.ChurchReport", "wwwroot",
                "css", "devextreme", "fonts", "Roboto-700.ttf");
            if (File.Exists(path))
                return new FontCollection().Add(path, System.Globalization.CultureInfo.InvariantCulture).CreateFont(83);
        }
        throw new FileNotFoundException("The repository's existing RichMenu test font was not found.");
    }

    private static Font LoadWindowsCjkFont()
    {
        return SystemFonts.CreateFont("Microsoft JhengHei", 80);
    }

    private static string LocateTemplates()
    {
        var deployed = Path.Combine(AppContext.BaseDirectory, "Menus", "Templates");
        if (Directory.Exists(deployed)) return deployed;
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var path = Path.Combine(directory.FullName, "SpeechMessageProducts.GoodShepherd2.Web", "Menus",
                "Templates");
            if (Directory.Exists(path)) return path;
        }
        throw new DirectoryNotFoundException("The approved template folder was not found.");
    }
}
