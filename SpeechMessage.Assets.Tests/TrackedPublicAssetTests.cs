/*
檔案整體說明
目的與定位：驗證 C-036 的 F7 固定素材入口，使用本機隔離目錄、合成 PNG 與簡單登記替身。
主要功能與流程：在發布前檢查完整素材描述已交給登記，再以新 store 恢復同一素材。
注入登記故障及同一作業重送，驗證不覆寫、不產生第二檔及不同教會不能讀回。
使用邊界與維護：fixture 只擁有本案目錄與 store，來源由測試處置。所有作業返回後確認
候選檔為零並清除專用目錄，沒有外部連線、計時器或背景工作。
*/
using SixLabors.ImageSharp;
using Xunit;

namespace SpeechMessage.Assets.Tests;

/// <summary>鎖定先登記後發布、重啟讀回及文件位置隔離的共用檔案契約。</summary>
public sealed class TrackedPublicAssetTests
{
    private const string Suffix = "0123456789abcdef";

    /// <summary>登記成功後才可看見檔案，新 owner 可用同一作業描述讀回且重送只留一份。</summary>
    [Fact]
    public async Task TrackedLogo_RecordsBeforePublishAndRestartsWithoutDuplicate()
    {
        await using var fixture = new AssetFixture();
        using var original = AssetFixture.Source(Color.Red);
        PublicAsset? recorded = null;
        var asset = await fixture.Store.PutTrackedTenantLogoAsync(fixture.Scope, original, Suffix, (candidate, _) =>
        {
            Assert.Empty(Directory.GetFiles(fixture.Root, "*", SearchOption.AllDirectories));
            recorded = candidate;
            return Task.CompletedTask;
        }, default);
        Assert.Equal(asset, recorded);
        await fixture.Store.DisposeAsync();
        await using var restarted = new FileSystemPublicAssetStore(new AssetOptions(fixture.Root, new Uri(asset.Url, "../../")));
        Assert.Equal(asset, await restarted.ReadTrackedTenantLogoAsync(fixture.Scope, Suffix, asset.Sha256, default));
        Assert.Null(await restarted.ReadTrackedTenantLogoAsync(fixture.Scope with { TenantId = Guid.NewGuid() }, Suffix, asset.Sha256, default));
        using var retry = AssetFixture.Source(Color.Red);
        Assert.Equal(asset, await restarted.PutTrackedTenantLogoAsync(fixture.Scope, retry, Suffix, (candidate, _) =>
        {
            Assert.Equal(asset, candidate);
            return Task.CompletedTask;
        }, default));
        Assert.Single(Directory.GetFiles(fixture.Root, "*", SearchOption.AllDirectories));
        Assert.True(retry.CanRead);
    }

    /// <summary>注入發布前的登記故障，原始錯誤傳出，磁碟保持無正式素材或暫存檔。</summary>
    [Fact]
    public async Task TrackedLogo_RegistrationFailureLeavesNoFile()
    {
        await using var fixture = new AssetFixture();
        using var image = AssetFixture.Source(Color.Blue);
        var failure = new IOException("合成登記故障");
        var error = await Assert.ThrowsAsync<IOException>(() => fixture.Store.PutTrackedTenantLogoAsync(
            fixture.Scope, image, Suffix, (_, _) => Task.FromException(failure), default));
        Assert.Same(failure, error);
        Assert.Empty(Directory.GetFiles(fixture.Root, "*", SearchOption.AllDirectories));
        Assert.True(image.CanRead);
    }
}
