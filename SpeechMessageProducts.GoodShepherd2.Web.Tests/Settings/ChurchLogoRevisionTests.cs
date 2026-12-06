/*
檔案整體說明
目的與定位：驗證教會 Logo 的持久版本資料及交給 F4 的冪等換版請求。輸入只用合成教會、
素材網址和設定列，F4 使用測試替身，沒有 D365、LINE、磁碟或網路資源。
主要功能與流程：更新前保留既有品牌欄位，將同一次 Logo 版本及作業識別寫入設定 JSON。
模擬 F4 首次失敗，從已提交資料重建後確認仍用同一教會、Channel 和作業識別。另注入
跨教會素材、外部參數及資料列不符，斷言拒絕。
使用邊界與維護：測試完全等待每個工作，JSON 文件由單案 using 釋放。這些證據只涵蓋
設定版本與排入的契約，真實 F4 執行、LINE 換版及營運清理另行驗證。
*/
using System.Text.Json;
using Moq;
using SpeechMessage.Assets;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd.Core.Settings;
using SpeechMessageProducts.GoodShepherd.Core.TenantSettings;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Settings;

/// <summary>鎖定 Logo 權威識別、保存其他設定及可恢復的宮格換版請求。</summary>
public sealed class ChurchLogoRevisionTests
{
    /// <summary>首次排程故障後，從已提交的設定讀回，再沿用同一作業 ID 排入，且保留品牌原值。</summary>
    [Fact]
    public async Task LogoRevision_ReadsCommittedOperationAfterSchedulingFailure()
    {
        var org = Guid.NewGuid();
        var church = new AuthorizedChurch(Guid.NewGuid());
        var channel = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var current = TenantSettingsService.PrepareWrite(org, church, SettingKeys.ChurchIdentity,
            """{"churchName":"晨光教會","signature":"晨光敬上","themeColor":"#2F5F4F"}""", 0, null);
        var asset = AssetFor(church.Id);
        var revision = ChurchLogoRevision.FromPublished(church.Id, asset, operation);
        var committed = TenantSettingsService.PrepareWrite(org, church, SettingKeys.ChurchIdentity,
            revision.Merge(current), 1, current);
        using var representation = JsonDocument.Parse(committed.Json);
        var value = representation.RootElement.GetProperty("value");
        Assert.Equal("晨光教會", value.GetProperty("churchName").GetString());
        Assert.Equal("晨光敬上", value.GetProperty("signature").GetString());
        Assert.Equal("#2F5F4F", value.GetProperty("themeColor").GetString());
        Assert.Equal(asset.Url.AbsoluteUri, value.GetProperty("logoUrl").GetString());
        Assert.Equal(asset.Sha256, value.GetProperty("logoVersion").GetString());

        var menus = new Mock<IMenuSetService>(MockBehavior.Strict);
        menus.SetupSequence(x => x.SwapForChurchAsync(It.Is<MenuSetOperationRequest>(request =>
                request.ChannelId == channel && request.ChurchId == church.Id && request.IdempotencyKey == operation),
            CancellationToken.None)).ThrowsAsync(new TimeoutException()).ReturnsAsync(operation);

        var first = ChurchLogoRevision.ReadCommitted(org, church.Id, committed);
        await Assert.ThrowsAsync<TimeoutException>(() => first.EnqueueAsync(menus.Object, channel, CancellationToken.None));
        var resumed = ChurchLogoRevision.ReadCommitted(org, church.Id, committed);
        Assert.Equal(operation, await resumed.EnqueueAsync(menus.Object, channel, CancellationToken.None));
        menus.VerifyAll();
    }

    /// <summary>HTTPS 素材必須有 F7 產生的正確教會目錄、內容雜湊前綴與 PNG 檔名。</summary>
    [Fact]
    public void LogoRevision_RejectsWrongChurchAndUnexpectedResource()
    {
        var church = Guid.NewGuid();
        var asset = AssetFor(church);
        Assert.Throws<InvalidOperationException>(() => ChurchLogoRevision.FromPublished(Guid.NewGuid(), asset, Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(() => ChurchLogoRevision.FromPublished(church,
            asset with { Url = new Uri(asset.Url.AbsoluteUri + "?unexpected=value") }, Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(() => ChurchLogoRevision.FromPublished(church,
            asset with { Sha256 = new string('b', 64) }, Guid.NewGuid()));
    }

    /// <summary>讀回舊設定若未記錄換版作業，拒絕排入，亦不能以外部組織的有效設定冒充。</summary>
    [Fact]
    public void LogoRevision_RejectsMissingIntentOrForeignRow()
    {
        var org = Guid.NewGuid();
        var church = new AuthorizedChurch(Guid.NewGuid());
        var current = TenantSettingsService.PrepareWrite(org, church, SettingKeys.ChurchIdentity,
            """{"churchName":"晨光教會"}""", 0, null);
        var revision = ChurchLogoRevision.FromPublished(church.Id, AssetFor(church.Id), Guid.NewGuid());
        var committed = TenantSettingsService.PrepareWrite(org, church, SettingKeys.ChurchIdentity,
            revision.Merge(current), 1, current);

        Assert.Throws<InvalidOperationException>(() => ChurchLogoRevision.ReadCommitted(org, church.Id, current));
        Assert.Throws<InvalidOperationException>(() => ChurchLogoRevision.ReadCommitted(Guid.NewGuid(), church.Id, committed));
        Assert.Throws<InvalidOperationException>(() => ChurchLogoRevision.ReadCommitted(org, Guid.NewGuid(), committed));
    }

    /// <summary>由單案教會識別建立符合 F7 路徑契約的純值，網址未被連線。</summary>
    private static PublicAsset AssetFor(Guid church) =>
        new(new Uri($"https://assets.example/assets/GoodShepherd2/{church:N}/aaaaaaaaaaaaaaaa-0123456789abcdef.png"),
            new string('a', 64));
}
