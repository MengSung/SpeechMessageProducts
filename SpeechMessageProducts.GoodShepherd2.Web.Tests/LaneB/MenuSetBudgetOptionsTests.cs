/*
檔案整體說明

目的與定位：驗證線 B 宮格預算 Options 經 LaneBComposition 註冊後的部署設定繫結與失敗邊界。
測試只使用 ASP.NET Core 真實組態／Options／DI 和合成記憶體設定，不啟動 HTTP listener，
不連 D365、SQL、LINE 或測試站。

主要功能與流程：驗證預算等式 20 + 20 × 12 + 12 = 272與 500 人批次
上限可由設定載入；故障案例注入不相符的 Channel 預算、超出 API 上限的批次，以及超額
換版暫存，確認在取得可用容量快照前 fail closed。

保護契約與故障注入：`OptionsValidationException` 是無效部署設定的決定性斷言；暫存超量必須
在呼叫 Core 預算前拒絕。每案建立自己的 WebApplicationBuilder、Host、Options 與組態來源，
`using` 釋放已建主機，不保留跨案服務或設定。離線 Options 測試不代表 Host 部署、LINE 限流探測
或實機容量驗收。

使用邊界與維護：設定來源僅供合成測試，未注入 User Secrets、連線字串、userId 或租戶資料。
新增預算數值時同步核對 appsettings、MenuSetBudgetOptions、Core 快照和本測試的完整公式。
*/
using System;
using System.Collections.Generic;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.LaneB;

/// <summary>以真實 Options 與合成組態驗證線 B 宮格預算設定及啟動拒絕條件。</summary>
public sealed class MenuSetBudgetOptionsTests
{
    /// <summary>載入計畫預設值並形成 Core 容量快照，所有設定數值均來自組態。</summary>
    [Fact]
    public void MenuBudget_ValidSettings_BindAndCreateSnapshot()
    {
        var builder = CreateBuilder();
        using var host = builder.Build();
        var options = host.Services.GetRequiredService<IOptions<MenuSetBudgetOptions>>().Value;

        Assert.Equal(272, options.ChannelBudget);
        Assert.Equal(500, options.BulkLinkBatchSize);
        var snapshot = options.CreateSnapshot(239, 11, 12, 1);
        MenuBudget.EnsureCanAllocate(snapshot);
    }

    /// <summary>Channel 預算與其保留／教會／換版設定不相符時，Options 取得即拒絕。</summary>
    [Fact]
    public void MenuBudget_InconsistentCapacityFormula_FailsClosed()
    {
        var builder = CreateBuilder(channelBudget: 271);
        using var host = builder.Build();

        Assert.Throws<OptionsValidationException>(() =>
            host.Services.GetRequiredService<IOptions<MenuSetBudgetOptions>>().Value);
    }

    /// <summary>Bulk link 人數超出 LINE API 單批上限時拒絕設定，而不切分成未受控同步操作。</summary>
    [Fact]
    public void MenuBudget_BulkLinkAboveApiLimit_FailsClosed()
    {
        var builder = CreateBuilder(bulkLinkBatchSize: 501);
        using var host = builder.Build();

        Assert.Throws<OptionsValidationException>(() =>
            host.Services.GetRequiredService<IOptions<MenuSetBudgetOptions>>().Value);
    }

    /// <summary>實際換版暫存超出部署容量時，在取得候選預算前拒絕。</summary>
    [Fact]
    public void MenuBudget_SwapTemporaryUsageAboveSetting_IsRejected()
    {
        var builder = CreateBuilder();
        using var host = builder.Build();
        var options = host.Services.GetRequiredService<IOptions<MenuSetBudgetOptions>>().Value;

        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            _ = options.CreateSnapshot(239, 11, 13, 1);
        });
    }

    private static WebApplicationBuilder CreateBuilder(int channelBudget = 272, int bulkLinkBatchSize = 500)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = Array.Empty<string>(),
            EnvironmentName = "Testing"
        });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["MenuSets:Budget:ChannelBudget"] = channelBudget.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["MenuSets:Budget:SystemReservedMenus"] = "20",
            ["MenuSets:Budget:ChurchesPerChannel"] = "20",
            ["MenuSets:Budget:PerChurchLimit"] = "12",
            ["MenuSets:Budget:SwapTemporaryMenus"] = "12",
            ["MenuSets:Budget:BulkLinkBatchSize"] = bulkLinkBatchSize.ToString(System.Globalization.CultureInfo.InvariantCulture)
        });
        LaneBComposition.AddLaneB(builder);
        return builder;
    }
}
