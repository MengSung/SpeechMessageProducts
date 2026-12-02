/*
 * 檔案整體說明
 * 目的與定位：驗收 API 已配置序號跨連線、應用與重啟的一致性，實際連線本機 LocalDB。
 * 主要功能與流程：為工作線建立獨立測試庫，兩次套用同一遷移；發出一百筆並行配置，
 * 驗證完整序列，再建立新 store 驗剩餘值、不同應用分區與極限溢位拒絕。
 * 使用邊界與維護：只允許三個已登記的本機測試資料庫名，拒絕已有的資料庫。
 * 此測試是唯一建立及刪除它的 owner；所有連線及命令前置釋放，測試池先清除才刪除。
 * 合成 AppID 只用來比對索引行及取得序號，不接觸秘密或實機設定。
 */
using Microsoft.Data.SqlClient;
using Xunit;

namespace SpeechMessage.Invoicing.MofGateway.PlatformApi;

/// <summary>用本機 SQL 執行資料表、連線、交易鎖與配置序列的整合驗證。</summary>
public sealed class PlatformApiSerialTests
{
    /// <summary>確認同一應用的並行提交恰好取得一到一百，重啟延續且不同應用從一重新開始。</summary>
    [Fact]
    [Trait("Category", "EiSql")]
    public async Task Serial_ConcurrentRequests_UniqueAndMonotonic()
    {
        var databaseName = Environment.GetEnvironmentVariable("EINVOICE_TEST_DB") ?? "EInvoice_LaneB_Test";
        if (databaseName is not ("EInvoice_LaneA_Test" or "EInvoice_LaneB_Test" or "EInvoice_Audit_Test"))
        {
            throw new InvalidOperationException("執行 E8 序號驗收必須指定已核定的本機測試資料庫名。");
        }
        var connectionString = new SqlConnectionStringBuilder
        {
            DataSource = @"(localdb)\MSSQLLocalDB",
            InitialCatalog = "master",
            IntegratedSecurity = true,
            TrustServerCertificate = true,
            ConnectRetryCount = 0,
            Enlist = false,
            ConnectTimeout = 10,
            Pooling = false,
            ApplicationName = "SpeechMessage.EiSerialTests",
        };
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await using var master = new SqlConnection(connectionString.ConnectionString);
        await master.OpenAsync(timeout.Token);

        // CREATE 只有在名稱不存在時才能成功；已存在的資料庫不會進入下方清理區段。
        await ExecuteAsync(master, $"CREATE DATABASE [{databaseName}];", timeout.Token);
        connectionString.InitialCatalog = databaseName;
        connectionString.Pooling = true;
        connectionString.MaxPoolSize = 16;
        await using var testDatabase = new SqlConnection(connectionString.ConnectionString);
        try
        {
            await testDatabase.OpenAsync(timeout.Token);
            var migration = await File.ReadAllTextAsync(
                Path.Combine(AppContext.BaseDirectory, "Database", "010_PlatformApiSerial.sql"), timeout.Token);
            await ExecuteAsync(testDatabase, migration, timeout.Token);
            var store = new SqlPlatformApiSerialStore(connectionString.ConnectionString);
            var results = await Task.WhenAll(Enumerable.Range(0, 100)
                .Select(_ => store.NextAsync("synthetic-serial-a", timeout.Token)));
            var expected = Enumerable.Range(1, 100)
                .Select(value => value.ToString("D10", System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal(expected, results.Order(StringComparer.Ordinal));

            await ExecuteAsync(testDatabase, migration, timeout.Token);
            var restarted = new SqlPlatformApiSerialStore(connectionString.ConnectionString);
            Assert.Equal("0000000101", await restarted.NextAsync("synthetic-serial-a", timeout.Token));
            Assert.Equal("0000000001", await restarted.NextAsync("synthetic-serial-b", timeout.Token));

            await ExecuteAsync(testDatabase,
                "UPDATE einv.PlatformApiSerial SET LastSerial = 9999999998 WHERE LastSerial = 101;", timeout.Token);
            Assert.Equal("9999999999", await restarted.NextAsync("synthetic-serial-a", timeout.Token));
            var failure = await Assert.ThrowsAsync<SqlException>(() =>
                restarted.NextAsync("synthetic-serial-a", timeout.Token));
            Assert.Equal(51001, failure.Number);
            Assert.Equal("0000000002", await restarted.NextAsync("synthetic-serial-b", timeout.Token));
        }
        finally
        {
            await testDatabase.CloseAsync();
            // 夾具與 store 必須使用相同連線字串；清理其他池會讓資料庫仍被占用。
            SqlConnection.ClearPool(testDatabase);
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await ExecuteAsync(master, $"DROP DATABASE [{databaseName}];", cleanup.Token);
        }
    }

    /// <summary>執行固定遷移、故障注入或清理命令，連線仍由測試持有，命令與持有時間有界。</summary>
    private static async Task ExecuteAsync(SqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 30;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
