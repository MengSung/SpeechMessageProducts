/*
檔案整體說明
目的與定位：驗證 T00 A0 RichMenu catalog 輸出 A0 的五個固定入口與 3a 啟用入口，並維持唯一預設選單與確定來源圖稿。
主要流程：每案建立獨立 IConfiguration、WebRoot PhysicalFileProvider 與 IWebHostEnvironment mock，直接讀取真實產品 catalog；另以合成 LINE adapter 驗證共用 provisioning 確實建立 A0 並指為預設。
故障注入與決定性斷言：LIFF ID 含 URL 控制字元時目錄拒絕；有效設定只回一個 A0 default 與一張非預設 3a，A0 有五個以目錄斜線結尾的固定 URI action 與同尺寸區域；結尾斜線確保資訊頁相對導覽留在 LIFF app base path；PNG stream 簽章及 2500×1686 維持一致；不同呼叫取得不同 RichMenu 與獨立可讀 stream。
資源與隔離：每個案例擁有 ConfigurationRoot、PhysicalFileProvider、definition 與圖片 stream，using／await using 關閉所有 owner；不保存 request、申請人或租戶資料，也不連 T00、D365、SQL 或金流。
*/
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Threading;
using Line.Messaging;
using LineMessagingProcessor.RichMenus;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Moq;
using SpeechMessageProducts.GoodShepherd2.Web.Webhooks.SpeechMessageOa;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Webhooks.SpeechMessageOa;

/// <summary>驗證 A0 與 3a 的固定目標、純設定信任邊界及 PNG 資源生命週期。</summary>
public sealed class SpeechMessageOaA0RichMenuCatalogTests
{
    private const string LiffId = "synthetic-speechmessage-liff-id";

    /// <summary>catalog 只將 A0 設為預設，所有五個 action 精確指向申請 LIFF 固定路由鍵。</summary>
    [Fact]
    public async Task Catalog_ReturnsOneDefaultA0WithFiveFixedDestinations()
    {
        using var assets = CreateAssets(LiffId, out var catalog);

        var definition = Assert.Single(await catalog.GetDefinitionsAsync(), menu => menu.IsDefault);
        Assert.Equal("A0", definition.MenuKey);
        Assert.Equal("speechmessage-oa-a0", definition.AliasId);
        Assert.True(definition.IsDefault);
        Assert.Equal(2500, definition.RichMenu.Size.Width);
        Assert.Equal(1686, definition.RichMenu.Size.Height);

        var actions = definition.RichMenu.Areas.ToDictionary(
            area => Assert.IsType<UriTemplateAction>(area.Action).Label,
            area => Assert.IsType<UriTemplateAction>(area.Action).Uri,
            StringComparer.Ordinal);
        Assert.Equal("https://liff.line.me/" + LiffId + "/apply/", actions["申請好牧人"]);
        Assert.Equal("https://liff.line.me/" + LiffId + "/pricing/", actions["方案與費用"]);
        Assert.Equal("https://liff.line.me/" + LiffId + "/trial-help/", actions["試用說明"]);
        Assert.Equal("https://liff.line.me/" + LiffId + "/faq/", actions["常見問題"]);
        Assert.Equal("https://liff.line.me/" + LiffId + "/contact/", actions["聯絡我們"]);
    }

    /// <summary>驗證 3a 僅在兩個方案熱區進入獨立頁，連結不含案件；圖稿有界且與 2500×1686 熱區一致。</summary>
    [Fact]
    public async Task Catalog_ActivationMenuUsesSameLiffAndIsNeverDefault()
    {
        using var assets = CreateAssets(LiffId, out var catalog);
        var menus = await catalog.GetDefinitionsAsync();
        Assert.Equal(2, menus.Count);
        var activation = Assert.Single(menus, menu => menu.MenuKey == "3a");
        Assert.False(activation.IsDefault);
        Assert.Equal(7, activation.RichMenu.Areas.Count);

        var urls = activation.RichMenu.Areas.Select(area => Assert.IsType<UriTemplateAction>(area.Action).Uri).ToArray();
        Assert.Contains($"https://liff.line.me/{LiffId}/activate/?mode=trial", urls);
        Assert.Contains($"https://liff.line.me/{LiffId}/activate/?mode=paid", urls);
        Assert.All(urls, url => Assert.StartsWith($"https://liff.line.me/{LiffId}/", url, StringComparison.Ordinal));
        await using var image = await activation.PngImageStreamFactory(CancellationToken.None);
        Assert.InRange(image.Length, 25, 1_000_000);
        var header = new byte[24];
        await image.ReadExactlyAsync(header);
        Assert.Equal(2500, BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(16, 4)));
        Assert.Equal(1686, BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(20, 4)));
    }

    /// <summary>圖稿 stream 每次各自開啟；PNG 固定尺寸與 RichMenu 碰撞區域一致並可重複讀取。</summary>
    [Fact]
    public async Task Catalog_ImageStream_IsIndependentAndMatchesLongMenuDimensions()
    {
        using var assets = CreateAssets(LiffId, out var catalog);
        var first = Assert.Single(await catalog.GetDefinitionsAsync(), menu => menu.IsDefault);
        var second = Assert.Single(await catalog.GetDefinitionsAsync(), menu => menu.IsDefault);

        Assert.NotSame(first.RichMenu, second.RichMenu);
        await using var firstImage = await first.PngImageStreamFactory(CancellationToken.None);
        await using var secondImage = await second.PngImageStreamFactory(CancellationToken.None);
        Assert.NotSame(firstImage, secondImage);
        var header = new byte[24];
        Assert.Equal(header.Length, await firstImage.ReadAsync(header));
        Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, header[..8]);
        Assert.Equal(2500, BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(16, 4)));
        Assert.Equal(1686, BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(20, 4)));
        Assert.True(secondImage.CanRead);
    }

    /// <summary>LIFF ID 是部署設定，不得接受斜線或 query 片段形成外站或額外路由。</summary>
    [Theory]
    [InlineData("https://attacker.invalid")]
    [InlineData("id?next=attacker")]
    [InlineData("id/other")]
    public async Task Catalog_InvalidLiffId_FailsBeforeReadingAsset(string invalidLiffId)
    {
        using var assets = CreateAssets(invalidLiffId, out var catalog);

        await Assert.ThrowsAsync<InvalidOperationException>(() => catalog.GetDefinitionsAsync());
    }

    /// <summary>產品 A0 定義通過共用佈建，先上傳可讀的實際 PNG，再設預設，操作完成後釋放借用串流。</summary>
    [Fact]
    public async Task SpeechMessageOaA0_Provisioning_AssignsDefaultAfterUpload()
    {
        using var assets = CreateAssets(LiffId, out var catalog);
        const string menuId = "synthetic-a0-menu";
        var processor = new Mock<ILineRichMenuProcessor>(MockBehavior.Strict);
        var sequence = new MockSequence();
        Stream? uploaded = null;
        processor.InSequence(sequence).Setup(value => value.GetRichMenuListAsync()).ReturnsAsync(new List<ResponseRichMenu>());
        processor.InSequence(sequence).Setup(value => value.CreateRichMenuAsync(It.Is<RichMenu>(menu => menu.Areas.Count == 5)))
            .ReturnsAsync(menuId);
        processor.InSequence(sequence).Setup(value => value.UploadRichMenuPngImageAsync(menuId, It.IsAny<Stream>()))
            .Callback<string, Stream>((_, stream) =>
            {
                Assert.True(stream.CanRead);
                Assert.Equal(137, stream.ReadByte());
                uploaded = stream;
            }).Returns(Task.CompletedTask);
        processor.InSequence(sequence).Setup(value => value.GetRichMenuAliasAsync("speechmessage-oa-a0"))
            .ThrowsAsync(new LineRichMenuAliasNotFoundException("speechmessage-oa-a0"));
        processor.InSequence(sequence).Setup(value => value.CreateRichMenuAliasAsync(menuId, "speechmessage-oa-a0"))
            .Returns(Task.CompletedTask);
        processor.InSequence(sequence).Setup(value => value.SetDefaultRichMenuAsync(menuId)).Returns(Task.CompletedTask);

        var preview = await catalog.GetDefinitionsAsync();
        var defaultOnly = new Mock<ILineRichMenuCatalog>(MockBehavior.Strict);
        defaultOnly.Setup(value => value.GetDefinitionsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { Assert.Single(preview, menu => menu.IsDefault) });
        var workflow = new LineRichMenuProvisioningWorkflow(defaultOnly.Object, processor.Object, new InMemoryLineRichMenuIdCache());
        var result = await workflow.SyncAsync();

        Assert.Equal(LineRichMenuSyncOutcome.Created, Assert.Single(result.Items).Outcome);
        Assert.NotNull(uploaded);
        Assert.False(uploaded.CanRead);
        processor.Verify(value => value.SetDefaultRichMenuAsync(menuId), Times.Once);
    }

    /// <summary>為單一測試建立獨立設定與檔案提供者；回傳 owner 會確定釋放它們。</summary>
    private static OwnedAssets CreateAssets(string liffId, out SpeechMessageOaA0RichMenuCatalog catalog)
    {
        var root = new ConfigurationBuilder().AddInMemoryCollection(new[]
        {
            new System.Collections.Generic.KeyValuePair<string, string?>(
                "ThreeProducts:Line:SpeechMessageLogin:LiffId", liffId)
        }).Build();
        var fileProvider = new PhysicalFileProvider(FindWebRoot());
        var environment = new Mock<IWebHostEnvironment>(MockBehavior.Strict);
        environment.SetupGet(value => value.WebRootFileProvider).Returns(fileProvider);
        catalog = new SpeechMessageOaA0RichMenuCatalog(root, environment.Object);
        return new OwnedAssets(fileProvider);
    }

    /// <summary>沿測試組件位置尋找同一方案的靜態 WebRoot，不搜尋其他工作樹。</summary>
    private static string FindWebRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "SpeechMessageProducts.sln")))
                return Path.Combine(directory.FullName, "SpeechMessageProducts.GoodShepherd2.Web", "wwwroot");
        throw new DirectoryNotFoundException("The GoodShepherd2 solution root was not found.");
    }

    /// <summary>測試案例唯一擁有的組態與檔案 provider，完成後確定關閉。</summary>
    private sealed class OwnedAssets(IDisposable fileProvider) : IDisposable
    {
        /// <summary>本案唯一可觀察資源為固定檔案 provider，Dispose 後不保留 watcher。</summary>
        public void Dispose() => fileProvider.Dispose();
    }
}
