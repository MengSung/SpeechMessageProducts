/*
檔案整體說明
目的與定位：驗證 T00 A0 RichMenu catalog 只輸出規劃書核定的五個固定入口、預設選單及確定來源圖稿。
主要流程：每案建立獨立 IConfiguration、WebRoot PhysicalFileProvider 與 IWebHostEnvironment mock，直接讀取真實產品 catalog；不啟動 Host provisioning，不呼叫 LINE API。
故障注入與決定性斷言：LIFF ID 含 URL 控制字元時目錄拒絕；有效設定只回一個 A0 default、五個 URI action 與同尺寸區域；PNG stream 簽章及 2500×1686 維持一致；不同呼叫取得不同 RichMenu 與獨立可讀 stream。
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
using SpeechMessageProducts.GoodShepherd2.Web.Webhooks.AudioTech;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Webhooks.AudioTech;

/// <summary>驗證 A0 catalog 的固定目標、純設定信任邊界及 PNG 資源生命週期。</summary>
public sealed class AudioTechA0RichMenuCatalogTests
{
    private const string LiffId = "synthetic-audio-tech-liff-id";

    /// <summary>catalog 只產生單一 A0 default，所有五個 action 精確指向申請 LIFF 固定路由鍵。</summary>
    [Fact]
    public async Task Catalog_ReturnsOneDefaultA0WithFiveFixedDestinations()
    {
        using var assets = CreateAssets(LiffId, out var catalog);

        var definition = Assert.Single(await catalog.GetDefinitionsAsync());
        Assert.Equal("A0", definition.MenuKey);
        Assert.Equal("audiotech-a0", definition.AliasId);
        Assert.True(definition.IsDefault);
        Assert.Equal(2500, definition.RichMenu.Size.Width);
        Assert.Equal(1686, definition.RichMenu.Size.Height);

        var actions = definition.RichMenu.Areas.ToDictionary(
            area => Assert.IsType<UriTemplateAction>(area.Action).Label,
            area => Assert.IsType<UriTemplateAction>(area.Action).Uri,
            StringComparer.Ordinal);
        Assert.Equal("https://liff.line.me/" + LiffId + "/apply", actions["申請好牧人"]);
        Assert.Equal("https://liff.line.me/" + LiffId + "/pricing", actions["方案與費用"]);
        Assert.Equal("https://liff.line.me/" + LiffId + "/trial-help", actions["試用說明"]);
        Assert.Equal("https://liff.line.me/" + LiffId + "/faq", actions["常見問題"]);
        Assert.Equal("https://liff.line.me/" + LiffId + "/contact", actions["聯絡我們"]);
    }

    /// <summary>圖稿 stream 每次各自開啟；PNG 固定尺寸與 RichMenu 碰撞區域一致並可重複讀取。</summary>
    [Fact]
    public async Task Catalog_ImageStream_IsIndependentAndMatchesLongMenuDimensions()
    {
        using var assets = CreateAssets(LiffId, out var catalog);
        var first = Assert.Single(await catalog.GetDefinitionsAsync());
        var second = Assert.Single(await catalog.GetDefinitionsAsync());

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

    /// <summary>為單一測試建立獨立設定與檔案提供者；回傳 owner 會確定釋放它們。</summary>
    private static OwnedAssets CreateAssets(string liffId, out AudioTechA0RichMenuCatalog catalog)
    {
        var root = new ConfigurationBuilder().AddInMemoryCollection(new[]
        {
            new System.Collections.Generic.KeyValuePair<string, string?>(
                "ThreeProducts:Line:AudioTechLogin:LiffId", liffId)
        }).Build();
        var fileProvider = new PhysicalFileProvider(FindWebRoot());
        var environment = new Mock<IWebHostEnvironment>(MockBehavior.Strict);
        environment.SetupGet(value => value.WebRootFileProvider).Returns(fileProvider);
        catalog = new AudioTechA0RichMenuCatalog(root, environment.Object);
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
