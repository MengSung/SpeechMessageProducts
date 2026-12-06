/*
檔案整體說明

目的與定位：驗證 G1-6 教會設定的 Logo 來源限制與 F7 借用契約。每案使用合成教會和
記憶體串流。以測試儲存器觀察輸入，再用真正的 F7 檔案儲存器驗證本機發布與教會目錄
隔離。所有素材均為合成輸入，沒有網路或真實使用者資料。

主要功能與流程：直接產生 PNG 和 JPEG，另外注入截斷、正方形尺寸不符、超過 1 MiB
及預取消。驗證合法資料不改位元組，F7 僅取得固定產品及已授權教會，拒絕時不返回素材。

使用邊界與維護：測試方法唯一擁有來源、影像、取消來源與替身。影像以 using 釋放；
測試等待整個發布方法，F7 替身不持有 Stream。真實 F7 案例在結束前排空並 Dispose
儲存器，finally 移除本案建立的專用暫存目錄。
*/
using Moq;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SpeechMessage.Assets;
using SpeechMessageProducts.GoodShepherd.Core.Settings;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Settings;

/// <summary>鎖定教會 Logo 發布的格式、大小、教會隔離及串流所有權。</summary>
public sealed class LogoChangeHandlerTests
{
    /// <summary>正方形 PNG 以原始位元組送入固定 F7 範圍，來源串流仍由呼叫端管理。</summary>
    [Fact]
    public async Task Logo_Publish_PreservesBytesScopeAndOwnership()
    {
        var church = new AuthorizedChurch(Guid.NewGuid());
        using var source = await CreateImageAsync(8, 8, png: true);
        var original = source.ToArray();
        var asset = new PublicAsset(new Uri("https://assets.example/logo.png"), new string('a', 64));
        var store = new Mock<IPublicAssetStore>(MockBehavior.Strict);
        store.Setup(x => x.PutTenantLogoAsync(It.IsAny<AssetScope>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .Returns(async (AssetScope scope, Stream stream, CancellationToken token) =>
            {
                Assert.Equal(new AssetScope("GoodShepherd2", church.Id), scope);
                using var captured = new MemoryStream();
                await stream.CopyToAsync(captured, 5, token);
                Assert.Equal(original, captured.ToArray());
                return asset;
            });

        var result = await new LogoChangeHandler(store.Object).PublishAsync(church, source, CancellationToken.None);

        Assert.Same(asset, result);
        Assert.True(source.CanRead);
        store.Verify(x => x.PutTenantLogoAsync(It.IsAny<AssetScope>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>以真實 F7 並行發布兩間教會的素材，同一輸入雜湊只在各自教會目錄產生一個檔案。</summary>
    [Fact]
    public async Task Logo_Publish_RealF7SeparatesConcurrentChurches()
    {
        var root = Directory.CreateTempSubdirectory("gs2-logo-");
        try
        {
            await using var store = new FileSystemPublicAssetStore(new AssetOptions(root.FullName,
                new Uri("https://assets.example/assets/")));
            var handler = new LogoChangeHandler(store);
            var first = new AuthorizedChurch(Guid.NewGuid());
            var second = new AuthorizedChurch(Guid.NewGuid());
            using var sourceA = await CreateImageAsync(8, 8, png: true);
            using var sourceB = await CreateImageAsync(8, 8, png: true);
            var assets = await Task.WhenAll(handler.PublishAsync(first, sourceA, CancellationToken.None),
                handler.PublishAsync(second, sourceB, CancellationToken.None));

            Assert.StartsWith($"/assets/GoodShepherd2/{first.Id:N}/", assets[0].Url.AbsolutePath, StringComparison.Ordinal);
            Assert.StartsWith($"/assets/GoodShepherd2/{second.Id:N}/", assets[1].Url.AbsolutePath, StringComparison.Ordinal);
            Assert.Equal(assets[0].Sha256, assets[1].Sha256);
            Assert.Single(Directory.GetFiles(Path.Combine(root.FullName, "GoodShepherd2", first.Id.ToString("N"))));
            Assert.Single(Directory.GetFiles(Path.Combine(root.FullName, "GoodShepherd2", second.Id.ToString("N"))));
            Assert.True(sourceA.CanRead);
            Assert.True(sourceB.CanRead);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>JPEG、非正方形與截斷 PNG 即使經過 F7 讀取，仍只回傳預期輸入拒絕。</summary>
    [Theory]
    [InlineData(true, 9, 8, false)]
    [InlineData(false, 8, 8, false)]
    [InlineData(true, 8, 8, true)]
    public async Task Logo_Publish_RejectsInvalidHeader(bool png, int width, int height, bool truncate)
    {
        using var source = await CreateImageAsync(width, height, png);
        if (truncate)
            source.SetLength(23);
        var store = CreateReadingStore();

        await Assert.ThrowsAsync<ArgumentException>(() => new LogoChangeHandler(store.Object)
            .PublishAsync(new AuthorizedChurch(Guid.NewGuid()), source, CancellationToken.None));

        Assert.True(source.CanRead);
    }

    /// <summary>來源超出 1 MiB 時最多辨識一個超額位元組，F7 不會取得可發布的完整候選。</summary>
    [Fact]
    public async Task Logo_Publish_RejectsOversizeWhileReading()
    {
        const int maximumBytes = 1024 * 1024;
        using var source = await CreateImageAsync(8, 8, png: true);
        source.SetLength(maximumBytes + 42);
        var store = CreateReadingStore();

        await Assert.ThrowsAsync<ArgumentException>(() => new LogoChangeHandler(store.Object)
            .PublishAsync(new AuthorizedChurch(Guid.NewGuid()), source, CancellationToken.None));

        Assert.Equal(maximumBytes + 1L, source.Position);
        Assert.True(source.CanRead);
    }

    /// <summary>預取消在讀取及交給 F7 前結束，呼叫端仍可自行存取或處置來源。</summary>
    [Fact]
    public async Task Logo_Publish_PreCancelledDoesNotEnterF7()
    {
        using var source = await CreateImageAsync(8, 8, png: true);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var store = new Mock<IPublicAssetStore>(MockBehavior.Strict);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new LogoChangeHandler(store.Object)
            .PublishAsync(new AuthorizedChurch(Guid.NewGuid()), source, cancellation.Token));

        Assert.Empty(store.Invocations);
        Assert.Equal(0, source.Position);
        Assert.True(source.CanRead);
    }

    /// <summary>建立實際影像的可重設來源，成功時由測試方法處置，編碼失敗時先在此釋放。</summary>
    private static async Task<MemoryStream> CreateImageAsync(int width, int height, bool png)
    {
        using var image = new Image<Rgba32>(width, height);
        var stream = new MemoryStream();
        try
        {
            if (png)
                await image.SaveAsPngAsync(stream);
            else
                await image.SaveAsJpegAsync(stream);
            stream.Position = 0;
            return stream;
        }
        catch
        {
            await stream.DisposeAsync();
            throw;
        }
    }

    /// <summary>模擬 F7 完整讀取後才發布。測試替身不保存任何來源參考或額外的位元組。</summary>
    private static Mock<IPublicAssetStore> CreateReadingStore()
    {
        var store = new Mock<IPublicAssetStore>(MockBehavior.Strict);
        store.Setup(x => x.PutTenantLogoAsync(It.IsAny<AssetScope>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .Returns(async (AssetScope _, Stream stream, CancellationToken token) =>
            {
                await stream.CopyToAsync(Stream.Null, token);
                throw new InvalidOperationException("不合規的輸入不應完成 F7 讀取。");
            });
        return store;
    }
}
