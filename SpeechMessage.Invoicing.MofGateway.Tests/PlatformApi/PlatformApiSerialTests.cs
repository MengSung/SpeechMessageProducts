/*
 * 檔案整體說明
 * 目的與定位：驗收 API 已配置序號跨連線、應用與重啟的一致性，實際連線本機 LocalDB。
 * 主要功能與流程：為工作線建立獨立測試庫，兩次套用同一遷移；發出一百筆並行配置，
 * 驗證完整序列，再建立新 store 驗剩餘值、不同應用分區與極限溢位拒絕。
 * 使用邊界與維護：共用夾具只接納三個已登記的本機測試庫名，以 SQL 鎖避免兩個測試程序同時擁有同一庫。
 * 測試釋放所有連線與命令後，由夾具檢查沒有工作階段或檔案殘留，再釋放本庫的啟用權。
 * 合成 AppID 只用來比對索引行及取得序號，不接觸秘密或實機設定。
 */
using Microsoft.Data.SqlClient;
using SpeechMessage.Invoicing.TestSupport;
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
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await using var database = await LocalDbFixture.CreateAsync(timeout.Token);
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync(timeout.Token);
        var migration = await File.ReadAllTextAsync(
            Path.Combine(AppContext.BaseDirectory, "Database", "010_PlatformApiSerial.sql"), timeout.Token);
        await ExecuteAsync(connection, migration, timeout.Token);
        var store = new SqlPlatformApiSerialStore(database.ConnectionString);
        var results = await Task.WhenAll(Enumerable.Range(0, 100)
            .Select(_ => store.NextAsync("synthetic-serial-a", timeout.Token)));
        var expected = Enumerable.Range(1, 100)
            .Select(value => value.ToString("D10", System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(expected, results.Order(StringComparer.Ordinal));

        await ExecuteAsync(connection, migration, timeout.Token);
        var restarted = new SqlPlatformApiSerialStore(database.ConnectionString);
        Assert.Equal("0000000101", await restarted.NextAsync("synthetic-serial-a", timeout.Token));
        Assert.Equal("0000000001", await restarted.NextAsync("synthetic-serial-b", timeout.Token));

        // 以可控制的應用鎖阻塞查詢，取消後不能消耗尚未配置的序號。
        await AssertCancellationLeavesSerialUnchangedAsync(connection, restarted, timeout.Token);
        Assert.Equal("0000000102", await restarted.NextAsync("synthetic-serial-a", timeout.Token));
        await ExecuteAsync(connection,
            "UPDATE einv.PlatformApiSerial SET LastSerial = 9999999998 WHERE LastSerial = 102;", timeout.Token);
        Assert.Equal("9999999999", await restarted.NextAsync("synthetic-serial-a", timeout.Token));
        var failure = await Assert.ThrowsAsync<SqlException>(() =>
            restarted.NextAsync("synthetic-serial-a", timeout.Token));
        Assert.Equal(51001, failure.Number);
        Assert.Equal("0000000002", await restarted.NextAsync("synthetic-serial-b", timeout.Token));
    }

    /// <summary>占用相同交易鎖，讓第二個連線卡在配置前。取消後先等待配置結束，再收回測試鎖。</summary>
    private static async Task AssertCancellationLeavesSerialUnchangedAsync(
        SqlConnection connection, SqlPlatformApiSerialStore store, CancellationToken cancellationToken)
    {
        var identity = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes("synthetic-serial-a"));
        var resource = "einv.PlatformApiSerial." + Convert.ToHexString(identity);
        await ExecuteAsync(connection, "EXEC sys.sp_getapplock @Resource=N'" + resource +
            "', @LockMode='Exclusive', @LockOwner='Session', @LockTimeout=1000;", cancellationToken);
        try
        {
            using var canceled = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var pending = store.NextAsync("synthetic-serial-a", canceled.Token);
            canceled.CancelAfter(TimeSpan.FromMilliseconds(150));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        }
        finally
        {
            await ExecuteAsync(connection, "EXEC sys.sp_releaseapplock @Resource=N'" + resource +
                "', @LockOwner='Session';", CancellationToken.None);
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
