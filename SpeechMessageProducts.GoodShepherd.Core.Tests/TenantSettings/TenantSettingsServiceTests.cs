/*
檔案整體說明

目的與定位：驗證 G1-6 設定讀取投影與寫入候選的離線契約。每個案例使用測試自建的
組織及教會資料，直接呼叫純領域服務，不啟動 Host 或連接 D365。

主要功能與流程：從帶版本的教會識別與功能資料投影品牌及預設值，注入跨教會、跨組織、
舊版修改、重複鍵、錯誤版本、模糊 JSON 及超長資料。另以白字對比門檻兩側的色碼
驗證品牌資料，拒絕透明或格式不合法的顏色。失敗時服務不產生可發布的結果。

使用邊界與維護：測試方法擁有所有候選；沒有共享可變狀態、背景工作或資料庫資源。
本層驗證準備寫入的資料，後續 Host 驗收須另驗權限、原子提交及稽核紀錄。
*/
using SpeechMessageProducts.GoodShepherd.Core.Settings;
using SpeechMessageProducts.GoodShepherd.Core.TenantSettings;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.TenantSettings;

/// <summary>鎖定教會設定的完整投影、範圍驗證、穩定鍵與版本遞增。</summary>
public sealed class TenantSettingsServiceTests
{
    /// <summary>品牌及功能值來自同一完整候選，整體快照世代由權威讀取提供。</summary>
    [Fact]
    public void Settings_Project_PreservesBrandAndDefaults()
    {
        var organization = Guid.NewGuid();
        var church = new AuthorizedChurch(Guid.NewGuid());
        var identity = new TenantSettingValue(organization, church.Id, SettingKeys.ChurchIdentity, 2,
            """{"version":2,"value":{"churchName":"晨光","logoVersion":"logo-2","signature":"晨光敬上"}}""");
        var blessing = new TenantSettingValue(organization, church.Id, SettingKeys.Blessing, 4,
            """{"version":4,"value":{"enabled":true}}""");

        var snapshot = TenantSettingsService.Project(organization, church, 19, new[] { identity, blessing });

        Assert.Equal(19L, snapshot.Version);
        Assert.Equal("晨光", snapshot.ChurchName);
        Assert.Equal("logo-2", snapshot.LogoVersion);
        Assert.Equal("晨光敬上", snapshot.Signature);
        Assert.Null(snapshot.ThemeColor);
        Assert.Equal("""{"enabled":true}""", snapshot.FeatureDefaults[SettingKeys.Blessing]);
        Assert.Single(snapshot.FeatureDefaults);
    }

    /// <summary>以外部組織或教會的設定列注入讀取及修改，兩路均須拒絕。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Settings_TenantA_CannotReadOrWriteTenantB(bool changeOrganization)
    {
        var organization = Guid.NewGuid();
        var church = new AuthorizedChurch(Guid.NewGuid());
        var foreign = new TenantSettingValue(changeOrganization ? Guid.NewGuid() : organization,
            changeOrganization ? church.Id : Guid.NewGuid(), SettingKeys.Blessing, 1, """{"version":1,"value":{}}""");

        Assert.Throws<ArgumentException>(() => TenantSettingsService.Project(organization, church, 1, new[] { foreign }));
        Assert.Throws<ArgumentException>(() =>
            TenantSettingsService.PrepareWrite(organization, church, SettingKeys.Blessing, "{}", 1, foreign));
    }

    /// <summary>舊版本及重複建立遭拒，正確更新的儲存列與 JSON 版本一起加一。</summary>
    [Fact]
    public void Settings_Write_UsesExpectedVersion()
    {
        var organization = Guid.NewGuid();
        var church = new AuthorizedChurch(Guid.NewGuid());
        var first = TenantSettingsService.PrepareWrite(organization, church, SettingKeys.Blessing, "{}", 0, null);
        var next = TenantSettingsService.PrepareWrite(organization, church, SettingKeys.Blessing,
            """{"enabled":true}""", 1, first);

        Assert.Equal(1, first.Version);
        Assert.Equal(2, next.Version);
        Assert.Equal("""{"version":2,"value":{"enabled":true}}""", next.Json);
        Assert.Throws<InvalidOperationException>(() =>
            TenantSettingsService.PrepareWrite(organization, church, SettingKeys.Blessing, "{}", 0, first));
        Assert.Throws<InvalidOperationException>(() =>
            TenantSettingsService.PrepareWrite(organization, church, SettingKeys.Blessing, "{}", 1, next));
        Assert.Throws<InvalidOperationException>(() =>
            TenantSettingsService.PrepareWrite(organization, church, SettingKeys.Blessing, "{}", 1, null));
    }

    /// <summary>讀取時拒絕版本不一致、重複鍵或缺少必要的教會識別。</summary>
    [Fact]
    public void Settings_Project_RejectsConflictingOrIncompleteRows()
    {
        var organization = Guid.NewGuid();
        var church = new AuthorizedChurch(Guid.NewGuid());
        var identity = new TenantSettingValue(organization, church.Id, SettingKeys.ChurchIdentity, 2,
            """{"version":2,"value":{"churchName":"晨光"}}""");
        var badVersion = new TenantSettingValue(organization, church.Id, SettingKeys.Blessing, 3,
            """{"version":2,"value":{}}""");

        Assert.Throws<ArgumentException>(() =>
            TenantSettingsService.Project(organization, church, 1, new[] { identity, badVersion }));
        Assert.Throws<ArgumentException>(() =>
            TenantSettingsService.Project(organization, church, 1, new[] { identity, identity }));
        Assert.Throws<ArgumentException>(() =>
            TenantSettingsService.Project(organization, church, 1, Array.Empty<TenantSettingValue>()));
    }

    /// <summary>拒絕重複屬性及非結構資料，以免不同消費端解讀同一候選時出現差異。</summary>
    [Theory]
    [InlineData("{\"outer\":[{\"enabled\":true,\"Enabled\":false}]}")]
    [InlineData("null")]
    [InlineData("{")]
    public void Settings_Write_RejectsAmbiguousOrMalformedPayload(string payload)
    {
        Assert.Throws<ArgumentException>(() => TenantSettingsService.PrepareWrite(Guid.NewGuid(),
            new AuthorizedChurch(Guid.NewGuid()), SettingKeys.Blessing, payload, 0, null));
    }

    /// <summary>拒絕非核定鍵與包裝後超過 D365 容量的值，也拒絕超長教會名稱。</summary>
    [Fact]
    public void Settings_Write_RejectsUnsupportedKeyAndStorageOverflow()
    {
        var organization = Guid.NewGuid();
        var church = new AuthorizedChurch(Guid.NewGuid());
        var large = "{\"value\":\"" + new string('a', 3970) + "\"}";
        Assert.Throws<ArgumentException>(() =>
            TenantSettingsService.PrepareWrite(organization, church, "blessing ", "{}", 0, null));
        Assert.Throws<ArgumentException>(() =>
            TenantSettingsService.PrepareWrite(organization, church, SettingKeys.Blessing, large, 0, null));
        Assert.Throws<ArgumentException>(() => TenantSettingsService.PrepareWrite(organization, church,
            SettingKeys.ChurchIdentity, """{"churchName":"甲乙丙丁戊己庚辛壬癸子丑寅"}""", 0, null));
    }

    /// <summary>最深的可寫入設定可以讀回，超過封裝深度上限的候選在寫入前被拒絕。</summary>
    [Fact]
    public void Settings_Write_DepthLimitMatchesStoredEnvelope()
    {
        var organization = Guid.NewGuid();
        var church = new AuthorizedChurch(Guid.NewGuid());
        var identity = TenantSettingsService.PrepareWrite(organization, church, SettingKeys.ChurchIdentity,
            """{"churchName":"晨光"}""", 0, null);
        var payload = new string('[', 15) + "0" + new string(']', 15);
        var supported = TenantSettingsService.PrepareWrite(organization, church, SettingKeys.Blessing, payload, 0, null);
        Assert.Equal(payload, TenantSettingsService.Project(organization, church, 1, new[] { identity, supported })
            .FeatureDefaults[SettingKeys.Blessing]);
        Assert.Throws<ArgumentException>(() => TenantSettingsService.PrepareWrite(
            organization, church, SettingKeys.Blessing, "[" + payload + "]", 0, null));
    }

    /// <summary>低對比、透明或格式錯誤的主題色，在讀回與寫入兩條路徑都須拒絕。</summary>
    [Theory]
    [InlineData("#777777")]
    [InlineData("#FFFFFF")]
    [InlineData("#2F5F4F80")]
    [InlineData("# 25F4F")]
    [InlineData("#2F5G4F")]
    [InlineData("2F5F4F")]
    [InlineData("#12345\\u0000")]
    public void Settings_ThemeColor_RejectsInvalidOrInsufficientContrast(string themeColor)
    {
        var organization = Guid.NewGuid();
        var church = new AuthorizedChurch(Guid.NewGuid());
        var payload = "{\"churchName\":\"晨光\",\"themeColor\":\"" + themeColor + "\"}";
        var row = new TenantSettingValue(organization, church.Id, SettingKeys.ChurchIdentity, 1,
            "{\"version\":1,\"value\":" + payload + "}");

        Assert.Throws<ArgumentException>(() => TenantSettingsService.PrepareWrite(
            organization, church, SettingKeys.ChurchIdentity, payload, 0, null));
        Assert.Throws<ArgumentException>(() => TenantSettingsService.Project(organization, church, 1, new[] { row }));
    }

    /// <summary>寫入後投影最接近門檻的合格灰色與小寫 RGB 色碼，保留其值並統一為大寫。</summary>
    [Theory]
    [InlineData("#767676", "#767676")]
    [InlineData("#2f5f4f", "#2F5F4F")]
    public void Settings_ThemeColor_PublishesQualifiedColor(string themeColor, string expected)
    {
        var organization = Guid.NewGuid();
        var church = new AuthorizedChurch(Guid.NewGuid());
        var payload = "{\"churchName\":\"晨光\",\"themeColor\":\"" + themeColor + "\"}";
        var setting = TenantSettingsService.PrepareWrite(organization, church, SettingKeys.ChurchIdentity, payload, 0, null);

        var snapshot = TenantSettingsService.Project(organization, church, 1, new[] { setting });

        Assert.Equal(expected, snapshot.ThemeColor);
    }
}
