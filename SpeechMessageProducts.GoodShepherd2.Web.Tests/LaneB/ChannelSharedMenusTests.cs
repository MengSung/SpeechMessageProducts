/*
檔案整體說明
目的與定位：驗證 G1-4 的 M0、S-A、S-M 是依 Channel 範圍產生的共用宮格候選，避免把教會
識別、品牌或管理員動作錯誤帶入共用資源。
主要功能與流程：使用部署模板目錄與真實 ImageSharp 合成器產生三種角色，核對固定順序、
Channel 範圍下可重現且跨 Channel 不同的 RichMenu 名稱、規劃清冊中的動作，以及候選 Dispose
後三個 PNG 串流皆關閉。所有素材均為本機核定模板，不連線 LINE 或 D365。
使用邊界與生命週期：每案獨立建立 composer 與候選，候選唯一擁有輸出串流；測試以 using
確定釋放。字型借用 Windows 已安裝的 Microsoft JhengHei，不讀取教會資料或秘密。
*/
using Line.Messaging;
using LineMessagingProcessor.RichMenus;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using SixLabors.Fonts;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.LaneB;

/// <summary>以真實部署清冊及 PNG 合成驗證 Channel 共用宮格的隔離與資源生命週期。</summary>
public sealed class ChannelSharedMenusTests
{
    private static readonly MenuRole[] ExpectedRoles =
    [
        MenuRole.ChannelDefault,
        MenuRole.ServiceSuspendedAdministrator,
        MenuRole.ServiceSuspendedMember
    ];

    /// <summary>同 Channel 重跑產生相同共用資源名稱，不同 Channel 名稱隔離且圖片及動作一致。</summary>
    [Fact]
    public async Task ComposeAsync_UsesChannelScopedStableNamesAndDisposesAllStreams()
    {
        var composer = CreateComposer();
        var menus = new ChannelSharedMenus(composer);
        var channelA = Guid.NewGuid();
        var channelB = Guid.NewGuid();

        using var first = await menus.ComposeAsync(channelA, CancellationToken.None);
        using var retry = await menus.ComposeAsync(channelA, CancellationToken.None);
        using var otherChannel = await menus.ComposeAsync(channelB, CancellationToken.None);

        Assert.Equal(ExpectedRoles, first.Entries.Select(entry => entry.Role));
        Assert.Equal(first.Entries.Select(entry => entry.Composition.RichMenu.Name),
            retry.Entries.Select(entry => entry.Composition.RichMenu.Name));
        Assert.Equal(first.Entries.Select(entry => entry.Composition.ImageHash),
            otherChannel.Entries.Select(entry => entry.Composition.ImageHash));
        Assert.NotEqual(first.Entries.Select(entry => entry.Composition.RichMenu.Name),
            otherChannel.Entries.Select(entry => entry.Composition.RichMenu.Name));
        Assert.Equal(4, first.Entries[0].Composition.RichMenu.Areas.Count);
        Assert.Equal(7, first.Entries[1].Composition.RichMenu.Areas.Count);
        Assert.Equal(3, first.Entries[2].Composition.RichMenu.Areas.Count);
        Assert.All(first.Entries, entry => Assert.False(entry.Composition.RichMenu.Selected));

        var ownedStreams = first.Entries.Select(entry => entry.Composition.Png).ToArray();
        first.Dispose();
        Assert.All(ownedStreams, stream => Assert.False(stream.CanRead));
    }

    /// <summary>M0 與 S-M 僅含會友固定路徑，S-A 才含核定的管理員恢復及帳務路徑。</summary>
    [Fact]
    public async Task ComposeAsync_UsesRoleSpecificApprovedActions()
    {
        var menus = new ChannelSharedMenus(CreateComposer());
        using var candidate = await menus.ComposeAsync(Guid.NewGuid(), CancellationToken.None);

        var m0Uris = candidate.Entries[0].Composition.RichMenu.Areas
            .Select(area => Assert.IsType<UriTemplateAction>(area.Action).Uri).ToArray();
        string[] expectedM0Uris =
        [
            "https://liff.line.me/12345678/join",
            "https://liff.line.me/12345678/about-goodshepherd",
            "https://liff.line.me/12345678/faq",
            "https://liff.line.me/12345678/support"
        ];
        Assert.Equal(expectedM0Uris, m0Uris);

        var adminUris = candidate.Entries[1].Composition.RichMenu.Areas
            .Select(area => Assert.IsType<UriTemplateAction>(area.Action).Uri).ToArray();
        Assert.Contains("https://liff.line.me/abcdefgh/admin/resume", adminUris);
        Assert.Contains("https://liff.line.me/abcdefgh/admin/card", adminUris);

        var memberUris = candidate.Entries[2].Composition.RichMenu.Areas
            .Select(area => Assert.IsType<UriTemplateAction>(area.Action).Uri).ToArray();
        Assert.Equal(3, memberUris.Length);
        Assert.DoesNotContain(memberUris,
            uri => uri.Contains("/admin/", StringComparison.Ordinal) ||
                   uri.Contains("/pricing", StringComparison.Ordinal) ||
                   uri.Contains("/card", StringComparison.Ordinal));
    }

    /// <summary>拒絕空 Channel 與預先取消，避免輸出候選在未授權或取消工作中發布。</summary>
    [Fact]
    public async Task ComposeAsync_RejectsEmptyChannelAndPreCancelledRequest()
    {
        var menus = new ChannelSharedMenus(CreateComposer());
        await Assert.ThrowsAsync<ArgumentException>(() => menus.ComposeAsync(Guid.Empty, CancellationToken.None));

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            menus.ComposeAsync(Guid.NewGuid(), cancellation.Token));
    }

    private static MenuComposer CreateComposer()
    {
        var catalog = MenuTemplateCatalog.Load(LocateTemplates());
        return new MenuComposer(catalog, new RichMenuBrandRenderer(SystemFonts.CreateFont("Microsoft JhengHei", 80)),
            "12345678", "abcdefgh");
    }

    private static string LocateTemplates()
    {
        var deployed = Path.Combine(AppContext.BaseDirectory, "Menus", "Templates");
        if (Directory.Exists(deployed)) return deployed;
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var path = Path.Combine(directory.FullName, "SpeechMessageProducts.GoodShepherd2.Web", "Menus", "Templates");
            if (Directory.Exists(path)) return path;
        }
        throw new DirectoryNotFoundException("The approved template folder was not found.");
    }
}
