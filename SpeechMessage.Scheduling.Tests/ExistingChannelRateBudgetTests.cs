/*
檔案整體說明
目的與定位：驗證 CX-013 專用 DI 與原 F4 額度共用同一份持久計數，且缺結構時停止。
主要功能與流程：用隨機 LocalDB 驗證兩種主機註冊互斥、作用範圍驗證、既有額度跨主機讀回、
UTC 整點、建立與刪除分區及缺結構時 SQL 208。比較資料庫表、版本及 worker 列，防止隱式安裝。
使用邊界與維護：沒有 D365 或 LINE 呼叫。每案獨占合成庫，所有 scope、主機及連線確定釋放；
故障後重新申領可辨識未歸還的執行許可，資料庫 owner 最後核對 session 並刪除檔案。
*/
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Hangfire.Storage;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling.Hangfire;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;

namespace SpeechMessage.Scheduling.Tests;

/// <summary>直接解析正式共用 DI，確認專用模式無排程工作並在既有 SQL 結構上操作。</summary>
[Trait("WP", "F4")]
public sealed class ExistingChannelRateBudgetTests
{
    /// <summary>兩種註冊順序都在變更容器前拒絕第二個 runtime。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Registrations_RejectSecondRuntime(bool budgetFirst)
    {
        var services = new ServiceCollection();
        var options = new SchedulingOptions("GoodShepherd2", Guid.NewGuid(),
            @"Server=(localdb)\MSSQLLocalDB;Database=F4Unused;Integrated Security=true;Encrypt=true");
        var configuration = new ConfigurationBuilder().Build();
        if (budgetFirst)
        {
            services.AddExistingChannelRateBudget(options, configuration);
            Assert.Throws<InvalidOperationException>(() => services.AddProductScheduling(options));
        }
        else
        {
            services.AddProductScheduling(options);
            Assert.Throws<InvalidOperationException>(() => services.AddExistingChannelRateBudget(options, configuration));
        }
        Assert.Single(services.Where(s => s.ServiceType == typeof(HangfireSchedulingRuntime)));
    }

    /// <summary>專用組合在啟動註冊時拒絕非法上限，避免站內探測採用預設值繼續。</summary>
    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("101")]
    public void InvalidLimits_FailBeforeRegisteringRuntime(string configured)
    {
        var services = new ServiceCollection();
        var options = new SchedulingOptions("GoodShepherd2", Guid.NewGuid(),
            @"Server=(localdb)\MSSQLLocalDB;Database=F4Unused;Integrated Security=true;Encrypt=true");
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["SchedulingRateLimits:GoodShepherd2:richmenu-create"] = configured
        }).Build();

        Assert.Throws<InvalidOperationException>(() => services.AddExistingChannelRateBudget(options, configuration));
        Assert.Empty(services);
    }

    /// <summary>缺結構回 SQL 208，重複故障不占滿生命週期許可，且不新增 schema 或資料表。</summary>
    [Fact]
    public async Task MissingSchema_ThrowsWithoutInstallAndReturnsPermits()
    {
        await using var database = await SchedulingDatabase.CreateAsync();
        var before = await database.ScalarAsync("SELECT COUNT(*) FROM sys.tables");
        await using (var provider = CreateProvider(database, new SchedulingClock(), new Dictionary<string, string?>()))
        {
            Assert.Empty(provider.GetServices<IHostedService>());
            Assert.Null(provider.GetService<IJobScheduler>());
            Assert.Null(provider.GetService<ScheduledJobDispatcher>());
            Assert.Null(provider.GetService<SchedulingOptions>());
            Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IChannelRateBudget>());
            for (var i = 0; i < 17; i++)
            {
                var failure = await Assert.ThrowsAsync<SqlException>(() => AcquireAsync(provider, "richmenu-create"));
                Assert.Equal(208, failure.Number);
            }
        }

        Assert.Equal(before, await database.ScalarAsync("SELECT COUNT(*) FROM sys.tables"));
        Assert.Equal(0, await database.ScalarAsync("SELECT COUNT(*) FROM sys.schemas WHERE name='scheduler_goodshepherd2'"));
        await database.AssertDrainAsync();
    }

    /// <summary>一般 F4 執行的累計對專用 DI 生效，整點轉桶且不變更版本、結構或 worker。</summary>
    [Fact]
    public async Task ExistingSchema_UsesSameLimitsAndHashesWithoutScheduling()
    {
        await using var database = await SchedulingDatabase.CreateAsync();
        var clock = new SchedulingClock(new DateTimeOffset(2037, 2, 1, 3, 59, 59, TimeSpan.Zero));
        var settings = new Dictionary<string, string?>
        {
            ["SchedulingRateLimits:GoodShepherd2:richmenu-create"] = "2",
            ["SchedulingRateLimits:GoodShepherd2:richmenu-delete"] = "1"
        };
        await using (var ordinary = await SchedulingTestHost.CreateAsync(database, new SchedulingProbe(),
            startServer: false, clock: clock, hostSettings: settings))
        {
            Assert.True(await ordinary.AcquireAsync("T01Fixture", "richmenu-create"));
        }

        var tables = await database.ScalarAsync("SELECT COUNT(*) FROM sys.tables");
        var schema = await database.ScalarAsync("SELECT Version FROM scheduler_goodshepherd2.[Schema]");
        await using (var provider = CreateProvider(database, clock, settings))
        {
            Assert.True(await AcquireAsync(provider, "richmenu-create"));
            Assert.False(await AcquireAsync(provider, "richmenu-create"));
            Assert.True(await AcquireAsync(provider, "richmenu-delete"));
            Assert.False(await AcquireAsync(provider, "richmenu-delete"));
            clock.Set(clock.UtcNow.AddSeconds(1));
            Assert.True(await AcquireAsync(provider, "richmenu-create"));
            Assert.True(await AcquireAsync(provider, "richmenu-delete"));
        }

        Assert.Equal(tables, await database.ScalarAsync("SELECT COUNT(*) FROM sys.tables"));
        Assert.Equal(schema, await database.ScalarAsync("SELECT Version FROM scheduler_goodshepherd2.[Schema]"));
        Assert.Equal(0, await database.ScalarAsync("SELECT COUNT(*) FROM scheduler_goodshepherd2.[Server]"));
        Assert.Equal(0, await database.ScalarAsync("SELECT COUNT(*) FROM scheduler_goodshepherd2.[Job]"));
        await database.AssertDrainAsync();
    }

    /// <summary>由另一 SQL 連線占住同一額度鎖，驗證逾時時沒有 Hash 半寫，放鎖後下一次可成功。</summary>
    [Fact]
    public async Task ContendedLock_LeavesHashUntouchedAndAllowsLaterAcquisition()
    {
        await using var database = await SchedulingDatabase.CreateAsync();
        var clock = new SchedulingClock(new DateTimeOffset(2037, 2, 1, 3, 25, 0, TimeSpan.Zero));
        await using (var ordinary = await SchedulingTestHost.CreateAsync(database, new SchedulingProbe(),
            startServer: false, clock: clock))
        {
            // 先用一般 Host 安裝合成結構，此回合不申領額度。
        }

        await using (var provider = CreateProvider(database, clock, new Dictionary<string, string?>()))
        {
            var runtime = provider.GetRequiredService<HangfireSchedulingRuntime>();
            var hour = (clock.UtcNow.UtcTicks / TimeSpan.TicksPerHour).ToString(CultureInfo.InvariantCulture);
            var key = "budget:" + Convert.ToHexString(SHA256.HashData(
                Encoding.UTF8.GetBytes("GoodShepherd2:T01Fixture:richmenu-create:" + hour)));
            using (var connection = runtime.Storage.GetConnection())
            using (connection.AcquireDistributedLock(key, TimeSpan.FromSeconds(5)))
            {
                await Assert.ThrowsAsync<DistributedLockTimeoutException>(() => AcquireAsync(provider, "richmenu-create"));
                Assert.Null(connection.GetAllEntriesFromHash(key));
            }
            Assert.True(await AcquireAsync(provider, "richmenu-create"));
        }
        await database.AssertDrainAsync();
    }

    /// <summary>建立專用測試容器，交由每案 owner 非同步關閉，不載入工作處理器或實機組態。</summary>
    private static ServiceProvider CreateProvider(SchedulingDatabase database, SchedulingClock clock,
        IReadOnlyDictionary<string, string?> settings)
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        services.AddSingleton<IChurchClock>(new ChurchClock(clock));
        services.AddSingleton(_ => new ExceptionDiagnostics(SchedulingDatabase.Evidence,
            outputOptions: new ExceptionOutputOptions(false, false)));
        services.AddExistingChannelRateBudget(new SchedulingOptions("GoodShepherd2", Guid.NewGuid(), database.ConnectionString), configuration);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    /// <summary>只為一次額度申領建立 scope，成功及故障都在本方法釋放。</summary>
    private static async Task<bool> AcquireAsync(ServiceProvider provider, string operation)
    {
        await using var scope = provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IChannelRateBudget>()
            .TryAcquireAsync("GoodShepherd2", "T01Fixture", operation, CancellationToken.None);
    }
}
