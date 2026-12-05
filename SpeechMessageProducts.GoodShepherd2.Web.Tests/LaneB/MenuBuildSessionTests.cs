/*
檔案整體說明
目的與定位：驗證 G1-4 的具體建立工作如何使用持久帳與 LINE SDK 契約。以固定教會與 Channel、
合成 SDK 及本機圖片串流驗證原始回覆逾時的續跑、圖片不符及 alias 衝突時的拒絕路徑。
主要功能與流程：在首次建立或換版別名更新時模擬 LINE 已接收但確認遺失，第二次以同一份帳
及新工作讀回。驗證不重複建立或更新，且下載的圖片串流回收後才發布。外來前版、別名與錯誤圖片均不得發布。
合成半途或 LINE 目錄讀取失敗時，斷言已完成圖面的串流全部釋放。
另以真實 F7 發布及合成器驗證七張首次或換版候選的固定角色與別名，並查核來源隔離、摘要衝突及原圖檔案釋放。
使用邊界與維護：替身與本機串流由單次測試管理，已開啟的工作負責其合成輸出。沒有遠端
連線、共用租戶資料或背景工作。F4 速率與 D365 交易本身由相鄰測試驗證。
*/
using System.Net;
using System.Security.Cryptography;
using Line.Messaging;
using LineMessagingProcessor.RichMenus;
using Moq;
using SixLabors.Fonts;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SpeechMessage.Assets;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.LaneB;

/// <summary>以權威帳替身及 LINE SDK 替身驗證原作業重送與資源釋放。</summary>
public sealed class MenuBuildSessionTests
{
    /// <summary>LINE 已建立但呼叫逾時，以同作業名稱讀回，補圖並確認 alias 後才發布。</summary>
    [Fact]
    public async Task MenuBuild_Rerun_NoDuplicate()
    {
        var fixture = new Fixture();
        var budget = new Mock<IChannelRateBudget>(MockBehavior.Strict);
        budget.Setup(x => x.TryAcquireAsync("GoodShepherd2", fixture.ChannelId.ToString("N"),
            "richmenu-create", CancellationToken.None)).ReturnsAsync(true);
        var batch = new MenuBuildBatch(new MenuBuildRateBudget(budget.Object));
        await using (var first = await fixture.OpenAsync())
        {
            await Assert.ThrowsAsync<TimeoutException>(() => batch.RunAsync(first.Candidate, first, default));
        }
        Assert.False(fixture.Pictures[0].CanRead);
        Assert.Null(fixture.Attempt!.RichMenuId);

        await using (var retry = await fixture.OpenAsync())
        {
            Assert.True(await batch.RunAsync(retry.Candidate, retry, default));
        }

        budget.VerifyAll();
        budget.Verify(x => x.TryAcquireAsync("GoodShepherd2", fixture.ChannelId.ToString("N"),
            "richmenu-create", CancellationToken.None), Times.Once);
        fixture.Line.Verify(line => line.CreateRichMenuAsync(It.IsAny<RichMenu>()), Times.Once);
        fixture.Line.Verify(line => line.UploadRichMenuPngImageAsync(It.IsAny<Stream>(), Fixture.MenuId), Times.Once);
        fixture.Line.Verify(line => line.CreateRichMenuAliasAsync(Fixture.MenuId, Fixture.Alias), Times.Once);
        Assert.Equal(Fixture.MenuId, fixture.Attempt.RichMenuId);
        Assert.Equal(new D365PreparedMenu("⑤", Fixture.MenuId, Fixture.Alias, fixture.Digest),
            Assert.Single(fixture.Published));
        Assert.All(fixture.Pictures, image => Assert.False(image.CanRead));
        Assert.All(fixture.Downloads, image => Assert.False(image.CanRead));
    }

    /// <summary>持久帳已有發起但 LINE 讀無宮格時須保留未知，不能再建立。</summary>
    [Fact]
    public async Task MenuBuild_UnknownAttemptDoesNotCreate()
    {
        var fixture = new Fixture();
        fixture.AddRecordedAttempt();
        await using var session = await fixture.OpenAsync();
        Assert.Equal(MenuBuildReadbackStatus.Unknown, (await session.ReadAsync(fixture.Entry, default)).Status);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.CreateAsync(fixture.Entry, default));
        fixture.Line.Verify(line => line.CreateRichMenuAsync(It.IsAny<RichMenu>()), Times.Never);
        Assert.Empty(fixture.Published);
    }

    /// <summary>LINE 在回覆正式 ID 後若沒有讀回同一版面，保持發起帳並拒絕建立別名或發布。</summary>
    [Fact]
    public async Task MenuBuild_FreshCreateDoesNotPublishWrongProviderLayout()
    {
        var fixture = new Fixture { LoseCreateResponse = false };
        await using var session = await fixture.OpenAsync();
        await session.ReadAsync(fixture.Entry, default);
        await session.MarkCreateAttemptedAsync(fixture.Entry, default);
        var id = await session.CreateAsync(fixture.Entry, default);
        await session.ConfirmReadyAsync(fixture.Entry, id, default);
        fixture.ProviderMenu!.ChatBarText = "異動圖面";

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            session.PublishAsync([new(fixture.Entry.TemplateId, id)], default));
        fixture.Line.Verify(line => line.CreateRichMenuAliasAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        Assert.Empty(fixture.Published);
    }

    /// <summary>候選 alias 被別組使用或既有圖面雜湊不符時停止，排空已借的圖片。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MenuBuild_RejectsForeignAliasOrWrongImage(bool wrongAlias)
    {
        var fixture = new Fixture();
        fixture.AddRecordedAttempt(Fixture.MenuId);
        fixture.ProviderMenu = fixture.Definition.ToResponseRichMenu(Fixture.MenuId);
        fixture.ProviderAlias = wrongAlias ? "richmenu-foreign" : null;
        fixture.ProviderImage = [0xff];
        await using var session = await fixture.OpenAsync();
        if (wrongAlias)
            await Assert.ThrowsAsync<InvalidOperationException>(() => session.ReadAsync(fixture.Entry, default));
        else
        {
            Assert.Equal(MenuBuildReadbackStatus.Found, (await session.ReadAsync(fixture.Entry, default)).Status);
            await Assert.ThrowsAsync<InvalidOperationException>(() => session.ConfirmReadyAsync(fixture.Entry, Fixture.MenuId, default));
        }
        fixture.Line.Verify(line => line.CreateRichMenuAsync(It.IsAny<RichMenu>()), Times.Never);
        fixture.Line.Verify(line => line.UploadRichMenuPngImageAsync(It.IsAny<Stream>(), It.IsAny<string>()), Times.Never);
        fixture.Line.Verify(line => line.CreateRichMenuAliasAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        Assert.All(fixture.Downloads, image => Assert.False(image.CanRead));
        Assert.Empty(fixture.Published);
    }

    /// <summary>LINE 已改別名但回覆遺失時，以同一持久前版續跑。外來前版或別名指向外來宮格則停止。</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task MenuBuild_AliasHandoffRequiresSameChurchAndRecoversLostReply(bool foreignChurch, bool foreignMenu)
    {
        const string previousId = "richmenu-previous";
        var previousOperation = Guid.ParseExact("3437ec57cbd540edb7a3a43a08552a4f", "N");
        var fixture = new Fixture { LoseCreateResponse = false };
        var previous = new D365MenuSetRecord(Guid.NewGuid(), foreignChurch ? Guid.NewGuid() : fixture.ChurchId,
            fixture.ChannelId, "⑤", previousOperation.ToString("N"), previousId, Fixture.Alias, fixture.Digest, D365MenuSetState.Ready, null);
        (Guid OperationId, IReadOnlyList<D365MenuSetRecord> Menus) predecessor = (previousOperation, [previous]);
        fixture.ProviderAlias = foreignMenu ? "richmenu-foreign" : previousId;
        fixture.Line.Setup(line => line.GetRichMenuAliasAsync(Fixture.Alias)).ReturnsAsync(() =>
            new RichMenuAlias { RichMenuAliasId = Fixture.Alias, RichMenuId = fixture.ProviderAlias! });
        fixture.Line.Setup(line => line.UpdateRichMenuAliasAsync(Fixture.Alias, Fixture.MenuId)).Returns(() =>
        {
            fixture.ProviderAlias = Fixture.MenuId;
            return Task.FromException(new TimeoutException("合成 LINE 別名更新回覆遺失"));
        });
        var budget = new Mock<IChannelRateBudget>(MockBehavior.Strict);
        budget.Setup(x => x.TryAcquireAsync("GoodShepherd2", fixture.ChannelId.ToString("N"),
            "richmenu-create", CancellationToken.None)).ReturnsAsync(true);
        var batch = new MenuBuildBatch(new MenuBuildRateBudget(budget.Object));

        if (foreignChurch)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.OpenAsync(predecessor));
        }
        else
        {
            await using var first = await fixture.OpenAsync(predecessor);
            if (foreignMenu)
                await Assert.ThrowsAsync<InvalidOperationException>(() => batch.RunAsync(first.Candidate, first, default));
            else
                await Assert.ThrowsAsync<TimeoutException>(() => batch.RunAsync(first.Candidate, first, default));
        }
        Assert.Empty(fixture.Published);
        if (!foreignChurch && !foreignMenu)
        {
            await using var retry = await fixture.OpenAsync(predecessor);
            Assert.True(await batch.RunAsync(retry.Candidate, retry, default));
            Assert.Equal(Fixture.MenuId, Assert.Single(fixture.Published).RichMenuId);
        }

        fixture.Line.Verify(line => line.UpdateRichMenuAliasAsync(Fixture.Alias, Fixture.MenuId),
            foreignChurch || foreignMenu ? Times.Never() : Times.Once());
        fixture.Line.Verify(line => line.CreateRichMenuAsync(It.IsAny<RichMenu>()),
            foreignChurch || foreignMenu ? Times.Never() : Times.Once());
        fixture.Line.Verify(line => line.CreateRichMenuAliasAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        Assert.All(fixture.Pictures, image => Assert.False(image.CanRead));
        Assert.All(fixture.Downloads, image => Assert.False(image.CanRead));
    }

    /// <summary>依序產生兩張圖。中途故障或開啟失敗會釋放圖面，成功時則由建置工作接手。</summary>
    [Theory]
    [InlineData("compose")]
    [InlineData("open")]
    [InlineData("success")]
    public async Task MenuBuild_ComposedCandidateTransfersOrReleasesEveryPicture(string scenario)
    {
        var fixture = new Fixture();
        var second = new MenuSetTemplateEntry(Guid.NewGuid(), MenuRole.Member, "會友", null);
        var candidate = MenuSetPlanner.BuildCandidate(fixture.ChannelId, fixture.ChurchId, [fixture.Entry, second], 12);
        var pictures = new List<MemoryStream>();
        if (scenario == "open")
            fixture.Line.Setup(line => line.GetRichMenuListAsync()).ThrowsAsync(new TimeoutException("合成 LINE 目錄逾時"));

        if (scenario == "success")
        {
            await using (var session = await MenuBuildSession.OpenComposedAsync(candidate, Compose,
                fixture, fixture.Line.Object, default))
            {
                Assert.Same(candidate, session.Candidate);
                Assert.Equal(2, pictures.Count);
                Assert.All(pictures, picture => Assert.True(picture.CanRead));
            }
        }
        else
        {
            await Assert.ThrowsAsync<TimeoutException>(() => MenuBuildSession.OpenComposedAsync(candidate,
                Compose, fixture, fixture.Line.Object, default));
            Assert.Equal(scenario == "compose" ? 1 : 2, pictures.Count);
        }
        Assert.All(pictures, picture => Assert.False(picture.CanRead));
        fixture.Line.Verify(line => line.GetRichMenuListAsync(), scenario == "compose" ? Times.Never() : Times.Once());
        fixture.Line.Verify(line => line.CreateRichMenuAsync(It.IsAny<RichMenu>()), Times.Never());

        Task<MenuComposition> Compose(MenuSetTemplateEntry entry, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (scenario == "compose" && pictures.Count == 1)
                throw new TimeoutException("合成第二張圖時逾時");
            var png = new MemoryStream([1, 2, 3], writable: false);
            pictures.Add(png);
            return Task.FromResult(new MenuComposition(
                new RichMenu { Name = "gs2_" + new string(entry.Role == MenuRole.Member ? 'b' : 'a', 64) },
                png, fixture.Digest));
        }
    }

    /// <summary>使用真實合成器覆蓋已發布 F7 圖片與 C-052 無 Logo。首次與主題色換版均可無 Logo 且成功產生七張，異來源、教會或內容在 LINE I/O 前拒絕。</summary>
    [Theory]
    [InlineData("accepted")]
    [InlineData("initial-trial")]
    [InlineData("initial-neutral")]
    [InlineData("theme-without-logo")]
    [InlineData("digest")]
    [InlineData("origin")]
    [InlineData("church")]
    public async Task MenuBuild_UsesVerifiedF7LogoForCompleteComposition(string scenario)
    {
        var fixture = new Fixture();
        var root = Directory.CreateTempSubdirectory("gs2-menu-logo-");
        try
        {
            var options = new AssetOptions(root.FullName, new Uri("https://assets.example/assets/"));
            await using var store = new FileSystemPublicAssetStore(options);
            using var png = new MemoryStream();
            using (var picture = new Image<Rgba32>(32, 32, new Rgba32(219, 55, 87)))
                await picture.SaveAsPngAsync(png);
            png.Position = 0;
            var asset = await store.PutTenantLogoAsync(new AssetScope("GoodShepherd2", fixture.ChurchId), png, default);
            var file = Path.Combine(root.FullName, "GoodShepherd2", fixture.ChurchId.ToString("N"),
                Path.GetFileName(asset.Url.AbsolutePath));

            var catalog = MenuTemplateCatalog.Load(Path.Combine(AppContext.BaseDirectory, "Menus", "Templates"));
            var composer = new MenuComposer(catalog,
                new RichMenuBrandRenderer(SystemFonts.CreateFont("Microsoft JhengHei", 80)), "12345678", "abcdefgh");
            var preparation = new MenuLogoJobPreparation(options, composer);
            var oldOperation = Guid.NewGuid();
            var neutral = scenario is "initial-neutral" or "theme-without-logo";
            var trial = scenario is "initial-trial" or "initial-neutral";
            var brand = new MenuJobBrand(Guid.NewGuid(), fixture.ChurchId, Guid.NewGuid(),
                new MenuJobChannel(fixture.ChannelId, "1234"), "g201", "測試教會", scenario == "theme-without-logo" ? "#2F5F4F" : "#2F3C7E", neutral ? null : asset,
                scenario == "initial-neutral" ? 0 : 2,
                trial ? MenuSubscriptionStatus.Trial : MenuSubscriptionStatus.Regular);
            (Guid OperationId, IReadOnlyList<D365MenuSetRecord> Menus) previous = (oldOperation,
            [
                new(Guid.NewGuid(), fixture.ChurchId, fixture.ChannelId, "②", oldOperation.ToString("N"), "richmenu-old",
                    null, fixture.Digest, D365MenuSetState.Ready, null)
            ]);

            switch (scenario)
            {
                case "accepted":
                case "initial-trial":
                case "initial-neutral":
                case "theme-without-logo":
                    if (neutral) File.Delete(file);
                    await using (var session = await preparation.OpenAsync(brand, 12, fixture, fixture.Line.Object,
                        trial ? null : previous, default))
                    {
                        var entries = session.Candidate.Entries.ToDictionary(item => item.Role);
                        Assert.Equal(7, entries.Count);
                        Assert.Null(entries[MenuRole.RegistrationReview].Alias);
                        Assert.Null(entries[MenuRole.Member].Alias);
                        Assert.Null(entries[MenuRole.GroupLeader].Alias);
                        Assert.Equal("g201-staff-m", entries[MenuRole.StaffMemberService].Alias);
                        Assert.Equal("g201-lead-m", entries[MenuRole.GroupLeaderMemberService].Alias);
                        Assert.Equal("g201-staff-a", entries[trial ? MenuRole.TrialStaffAdministration : MenuRole.StaffAdministration].Alias);
                        Assert.Equal("g201-lead-a", entries[trial ? MenuRole.TrialGroupLeaderAdministration : MenuRole.GroupLeaderAdministration].Alias);
                        if (neutral)
                            Assert.False(File.Exists(file));
                        else
                        {
                            await using var exclusive = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None);
                            Assert.True(exclusive.Length > 0);
                        }
                    }
                    fixture.Line.Verify(line => line.GetRichMenuListAsync(), Times.Once);
                    break;
                case "digest":
                    await File.WriteAllBytesAsync(file, [1, 2, 3]);
                    await Assert.ThrowsAsync<InvalidDataException>(() =>
                        preparation.OpenAsync(brand, 12, fixture, fixture.Line.Object, previous, default));
                    fixture.Line.VerifyNoOtherCalls();
                    break;
                case "origin":
                    brand = brand with { Logo = asset with { Url = new Uri(new Uri("https://other.example"), asset.Url.AbsolutePath) } };
                    await Assert.ThrowsAsync<InvalidOperationException>(() =>
                        preparation.OpenAsync(brand, 12, fixture, fixture.Line.Object, previous, default));
                    fixture.Line.VerifyNoOtherCalls();
                    break;
                case "church":
                    brand = brand with { ChurchId = Guid.NewGuid() };
                    await Assert.ThrowsAsync<InvalidOperationException>(() =>
                        preparation.OpenAsync(brand, 12, fixture, fixture.Line.Object, previous, default));
                    fixture.Line.VerifyNoOtherCalls();
                    break;
            }
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>每案獨立的 SDK 與持久帳資料，不接觸真實 LINE 或 D365。僅工作擁有圖片。</summary>
    private sealed class Fixture : IMenuBuildLedger
    {
        internal const string MenuId = "richmenu-original";
        internal const string Alias = "g201-staff-a";
        private readonly byte[] image = [0x11, 0x22, 0x33];
        private readonly MenuSetCandidate candidate;
        internal readonly Mock<ILineMessagingClient> Line = new(MockBehavior.Strict);
        internal readonly List<MemoryStream> Pictures = [];
        internal readonly List<ContentStream> Downloads = [];
        internal readonly MenuSetTemplateEntry Entry = new(Guid.NewGuid(), MenuRole.StaffAdministration, "管理中心", Alias);
        internal readonly RichMenu Definition = new()
        {
            Name = "gs2_" + new string('a', 64), Size = new ImagemapSize(2500, 1686), ChatBarText = "管理中心",
            Areas = [new ActionArea { Bounds = new ImagemapArea(0, 0, 100, 100), Action = new PostbackTemplateAction("設定", "test=1") }]
        };
        internal D365MenuSetRecord? Attempt;
        internal ResponseRichMenu? ProviderMenu;
        internal string? ProviderAlias;
        internal byte[]? ProviderImage;
        internal bool LoseCreateResponse = true;
        internal IReadOnlyList<D365PreparedMenu> Published = [];
        internal string Digest => Convert.ToHexStringLower(SHA256.HashData(image));
        internal Guid ChannelId => candidate.ChannelId;
        internal Guid ChurchId => candidate.ChurchId;

        /// <summary>LINE 替身可在建立後丟失回覆，並模擬圖片不存在與下載內容。資料帳在重開工作後保留。</summary>
        internal Fixture()
        {
            candidate = MenuSetPlanner.BuildCandidate(Guid.NewGuid(), Guid.NewGuid(), [Entry], 12);
            Line.Setup(x => x.GetRichMenuListAsync()).ReturnsAsync(() =>
                ProviderMenu is { } menu ? new List<ResponseRichMenu> { menu } : new List<ResponseRichMenu>());
            Line.Setup(x => x.GetRichMenuAliasListAsync()).ReturnsAsync(() => new RichMenuAliasList
            {
                Aliases = ProviderAlias is { } id ? [new RichMenuAlias { RichMenuAliasId = Alias, RichMenuId = id }] : []
            });
            Line.Setup(x => x.CreateRichMenuAsync(It.IsAny<RichMenu>())).Returns<RichMenu>(menu =>
            {
                ProviderMenu = menu.ToResponseRichMenu(MenuId);
                return LoseCreateResponse
                    ? Task.FromException<string>(new TimeoutException("合成 LINE 確認遺失"))
                    : Task.FromResult(MenuId);
            });
            Line.Setup(x => x.DownloadRichMenuImageAsync(MenuId)).Returns(() =>
            {
                if (ProviderImage is null)
                    return Task.FromException<ContentStream>(
                        new LineResponseException("合成未上傳") { StatusCode = HttpStatusCode.NotFound });
                var result = new ContentStream(new MemoryStream(ProviderImage, writable: false), null!);
                Downloads.Add(result);
                return Task.FromResult(result);
            });
            Line.Setup(x => x.UploadRichMenuPngImageAsync(It.IsAny<Stream>(), MenuId)).Returns(() =>
            {
                ProviderImage = image.ToArray();
                return Task.CompletedTask;
            });
            Line.Setup(x => x.CreateRichMenuAliasAsync(MenuId, Alias)).Returns(() =>
            {
                ProviderAlias = MenuId;
                return Task.CompletedTask;
            });
        }

        /// <summary>模擬提交唯一發起紀錄，持久帳持有其正式識別、候選摘要與建立狀態。</summary>
        internal void AddRecordedAttempt(string? providerId = null) =>
            Attempt = new(Guid.NewGuid(), candidate.ChurchId, candidate.ChannelId, "⑤", "v1", providerId, null, Digest,
                D365MenuSetState.Creating, null);

        /// <summary>模擬固定 Channel 權威查核，保留呼叫端取消語意。</summary>
        public void VerifyChannel(CancellationToken ct) => ct.ThrowIfCancellationRequested();

        /// <summary>驗證呼叫只讀本次角色，回傳該角色跨工作仍可辨認的帳。</summary>
        public D365MenuSetRecord? Read(string role, CancellationToken ct)
        {
            VerifyChannel(ct);
            Assert.Equal("⑤", role);
            return Attempt;
        }

        /// <summary>檢查新建只使用一次，並以完整圖面摘要儲存原發起紀錄。</summary>
        public void RecordAttempt(string role, string hash, CancellationToken ct)
        {
            Assert.Null(Read(role, ct));
            Assert.Equal(Digest, hash);
            AddRecordedAttempt();
        }

        /// <summary>只接受目前權威角色的原摘要及讀回 ID。</summary>
        public void Bind(string role, string hash, string menuId, CancellationToken ct)
        {
            var original = Assert.IsType<D365MenuSetRecord>(Read(role, ct));
            Assert.Equal(Digest, hash);
            Assert.Equal(MenuId, menuId);
            Attempt = original with { RichMenuId = MenuId };
        }

        /// <summary>記錄已確認的發布輸入，測試以圖面、alias 與資料帳斷言成功。</summary>
        public void Publish(IReadOnlyList<D365PreparedMenu> ready, CancellationToken ct)
        {
            VerifyChannel(ct);
            Published = ready;
        }

        /// <summary>提供新工作所有權，每次用同一候選內容重新製作本機串流。</summary>
        internal Task<MenuBuildSession> OpenAsync(
            (Guid OperationId, IReadOnlyList<D365MenuSetRecord> Menus)? previous = null) =>
            MenuBuildSession.OpenComposedAsync(candidate, (_, _) =>
            {
                var picture = new MemoryStream(image, writable: false);
                Pictures.Add(picture);
                return Task.FromResult(new MenuComposition(Definition, picture, Digest));
            }, this, Line.Object, default, previous);
    }
}
