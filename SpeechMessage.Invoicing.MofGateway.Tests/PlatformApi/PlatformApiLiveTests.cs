/*
 * 檔案整體說明
 * 目的與定位：E8 四支 API 的獨立測試平台驗收，僅在 E0 證據齊備且取得測試鎖後由專用篩選執行。
 * 主要功能與流程：從交接用 User Secrets 讀取合成測試值及測試部署設定，經相同組合根建立客戶端，
 * 查證存在與不存在，或接收方式的 200 與可解析狀態。任何設定缺漏以不含原值的固定錯誤失敗。
 * 使用邊界與維護：資料庫只供經核對的測試 AppID 持久序號，重複檢測也不歸零；
 * 每個案例短期持有配置、DI 與診斷，依序釋放 HTTP 交換、主機服務及秘密 provider。
 * 實機原始告警只寫專用排除路徑，不送 LINE，不寫入秘密或查詢輸入。
 */
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SpeechMessage.Invoicing.Models;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;

namespace SpeechMessage.Invoicing.MofGateway.PlatformApi;

/// <summary>僅以財政部已核對測試平台回覆當作實機證據；合成離線案例由另外的類別執行。</summary>
[Trait("Category", "LiveEI")]
[Trait("WP", "E8")]
public sealed class PlatformApiLiveTests
{
    /// <summary>以測試載具驗證平台正式分類的存在與不存在；斷言只顯示結論。</summary>
    [Fact]
    public Task LiveEI_MobileBarcode_TestPlatform() => CheckPairAsync("MobileBarcode",
        (client, value) => client.CheckMobileBarcodeAsync(value));

    /// <summary>用 E0 的兩個合成捐贈碼驗證 lookup 結論與回覆關聯相符。</summary>
    [Fact]
    public Task LiveEI_DonateCode_TestPlatform() => CheckPairAsync("DonateCode",
        (client, value) => client.CheckDonationCodeAsync(value));

    /// <summary>用 E0 確認可用的合成統編驗證簽名查詢的營業人與非營業人回覆。</summary>
    [Fact]
    public Task LiveEI_BanUnitType_TestPlatform() => CheckPairAsync("BanUnitType",
        (client, value) => client.QueryBusinessTypeAsync(value));

    /// <summary>以測試統編驗證回覆已關聯、回應碼是 200，並明確解析接收方式 Y 或 N。</summary>
    [Fact]
    public Task LiveEI_ReceiveRoute_TestPlatform() => WithClientAsync(async (client, secrets) =>
    {
        var result = await client.QueryReceiveRouteAsync(Require(secrets, "BanUnitType:Exists"));
        Assert.Equal("200", result.KnownCode);
        Assert.True(result.Status is PlatformQueryStatus.Positive or PlatformQueryStatus.Negative);
    });

    /// <summary>只將需要的合成查詢值交給當次請求；失敗輸出不含輸入或平台原文。</summary>
    private static Task CheckPairAsync(string fixture, Func<PlatformApiClient, string, Task<PlatformQueryResult>> query) =>
        WithClientAsync(async (client, secrets) =>
        {
            Assert.Equal(PlatformQueryStatus.Positive, (await query(client, Require(secrets, fixture + ":Exists"))).Status);
            Assert.Equal(PlatformQueryStatus.Negative, (await query(client, Require(secrets, fixture + ":Missing"))).Status);
        });

    /// <summary>公開測試配置由借用的 User Secrets 提供；測試結束釋放容器和其診斷 owner。</summary>
    private static async Task WithClientAsync(Func<PlatformApiClient, IConfiguration, Task> run)
    {
        using var secrets = (ConfigurationRoot)new ConfigurationBuilder()
            .AddUserSecrets(PlatformApiRegistration.UserSecretsId).Build();
        var inputs = secrets.GetSection(PlatformApiRegistration.ConfigurationPath + ":Live");
        using var configuration = (ConfigurationRoot)new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                [PlatformApiRegistration.ConfigurationPath + ":TestEndpoint"] = Require(inputs, "TestEndpoint"),
            }).Build();

        var services = new ServiceCollection();
        services.AddSingleton(_ => new ExceptionDiagnostics(
            Path.Combine(Path.GetTempPath(), "speechmessage-ei-live", Guid.NewGuid().ToString("N")),
            outputOptions: new ExceptionOutputOptions(writeExceptionLog: true, sendLine: false)));
        services.AddMofPlatformQueries(configuration, Require(inputs, "SerialAuthorityConnectionString"),
            new SellerScope(Guid.NewGuid(), "E8TestPlatform", SellerKind.Platform, null));
        await using var provider = services.BuildServiceProvider();
        await run(provider.GetRequiredService<PlatformApiClient>(), inputs);
    }

    /// <summary>只有固定測試欄位名稱可以進例外；絕不輸出欄位值或秘密檔案位置。</summary>
    private static string Require(IConfiguration settings, string key) =>
        settings[key] is { Length: > 0 } value ? value
            : throw new InvalidOperationException("缺少 E8 測試平台必要設定：" + key);
}
