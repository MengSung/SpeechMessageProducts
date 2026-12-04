/*
檔案整體說明

目的與定位：驗證 G1-6 設定讀取契約的教會識別、版本和功能預設值能以不可變的資料交給
訊息與管理中心。測試使用合成組織、教會與資料，未啟動主機或連接 D365。

主要功能與流程：建立兩個教會設定快照，修改建構用字典後並行讀取；同時查詢錯誤組織與錯誤
教會，並注入預取消。斷言相同教會只能取得自己的完整版本，原始字典變動無法污染既有快照，
且預取消不會被當成查無資料。

使用邊界與維護：測試範圍只驗證離線契約分區，F6／F8 授權和持久化由 Host 測試另驗。
測試方法擁有全部合成快照，取消來源以 using 釋放，所有讀取工作均由測試直接等待。
*/
using SpeechMessageProducts.GoodShepherd.Core.TenantSettings;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.TenantSettings;

/// <summary>鎖定設定讀取器的完整分區、版本發布及取消行為。</summary>
public sealed class TenantSettingsReaderTests
{
    /// <summary>交錯讀取 A/B 與錯誤範圍，證明資料只回到屬於同一組織及教會的查詢且保留版本。</summary>
    [Fact]
    public async Task Settings_TenantA_CannotReadTenantB()
    {
        var organization = Guid.NewGuid();
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var defaults = new Dictionary<string, string>(StringComparer.Ordinal) { ["blessing"] = "{\"enabled\":true}" };
        var readerA = new InMemoryTenantSettingsReader(
            new TenantSettingsSnapshot(organization, a, 17, "晨光", "logo-2", "晨光教會敬上", defaults));
        var readerB = new InMemoryTenantSettingsReader(
            new TenantSettingsSnapshot(organization, b, 21, "活水", null, "活水教會敬上",
                new Dictionary<string, string>(StringComparer.Ordinal)));
        defaults["blessing"] = "{\"enabled\":false}";

        var reads = await Task.WhenAll(
            Task.Run(() => readerA.ReadAsync(organization, a, CancellationToken.None)),
            Task.Run(() => readerB.ReadAsync(organization, b, CancellationToken.None)),
            Task.Run(() => readerA.ReadAsync(organization, b, CancellationToken.None)),
            Task.Run(() => readerB.ReadAsync(Guid.NewGuid(), b, CancellationToken.None)));

        var snapshotA = Assert.IsType<TenantSettingsSnapshot>(reads[0]);
        var snapshotB = Assert.IsType<TenantSettingsSnapshot>(reads[1]);
        Assert.Equal(17L, snapshotA.Version);
        Assert.Equal("晨光", snapshotA.ChurchName);
        Assert.Equal("logo-2", snapshotA.LogoVersion);
        Assert.Equal("晨光教會敬上", snapshotA.Signature);
        Assert.Equal("{\"enabled\":true}", snapshotA.FeatureDefaults["blessing"]);
        Assert.Equal(21L, snapshotB.Version);
        Assert.Equal("活水", snapshotB.ChurchName);
        Assert.Empty(snapshotB.FeatureDefaults);
        Assert.Null(reads[2]);
        Assert.Null(reads[3]);
    }

    /// <summary>將已取消的權杖傳入讀取器；呼叫須通知取消並保留同範圍的原快照供下次讀取。</summary>
    [Fact]
    public async Task Settings_CancelledRead_CanRetry()
    {
        var snapshot = new TenantSettingsSnapshot(Guid.NewGuid(), Guid.NewGuid(), 1, "晨光", null, null,
            new Dictionary<string, string>(StringComparer.Ordinal));
        var reader = new InMemoryTenantSettingsReader(snapshot);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await reader.ReadAsync(snapshot.OrganizationId, snapshot.ChurchId, cancellation.Token));
        Assert.Same(snapshot, await reader.ReadAsync(snapshot.OrganizationId, snapshot.ChurchId, CancellationToken.None));
    }
}
