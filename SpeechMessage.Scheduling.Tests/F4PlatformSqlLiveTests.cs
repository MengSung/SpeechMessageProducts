/*
檔案整體說明
目的與定位：F4 的具名 Live3P 測試，在固定測試平台 SQL 上使用正式 Hangfire runtime，證明工作鍵的持久化覆寫、實際執行與跨產品隔離。
主要功能與流程：確認 D365／SQL 雙鎖、原釘選、測試 SQL 版本及 Windows 登入，先落盤本案兩 schema 不存在的基線。兩產品各用獨立的 worker、schema、池及合成工作，先重排同鍵，再驗 SQL 成功狀態、實際 handler 次數及 payload。
使用邊界與維護：不連 D365、LINE、網站或其他資料庫，不新增 SQL 帳號或授權。只建立並清除本回合新生、已落盤且以 GUID 分隔的 schema；拒絕未知表、物件及跨 schema 外鍵。既有產品 schema 與工作資料不觸碰。失敗仍先停止並釋放所有 host，才以獨立有界期限清理；寫前證據及清理結果只在 repo 外，無 token、帳密或連線字串。離線案例不跑本類別。
*/
using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hangfire;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SpeechMessage.Scheduling.Hangfire;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;

namespace SpeechMessage.Scheduling.Tests;

/// <summary>在原核定平台的兩個單輪隔離 schema 驗真 DB 與 runtime，既有網站 worker 永遠不會取得本案工作。</summary>
[Trait("Category", "Live3P")]
[Trait("WP", "F4")]
public sealed class F4PlatformSqlLiveTests
{
    private const string ApprovedPinHash = "AE5F1477F6A4F1177876883603620E28D1A1A1193D0F146E88CEAA7624C260A8";

    /// <summary>
    /// 兩個產品提交相同業務鍵；第一產品同鍵重排與完成後重送都不得增加執行，第二產品不受前者影響。
    /// 最後兩個 runtime 的 handler 與 SQL server 列歸零，並證明本輪 schema 和其表不存在。
    /// </summary>
    [Fact]
    public async Task Live_PlatformStrict_ExecutesReplacementOncePerProduct_AndCleansUp()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        var locks = Path.Combine(root, "locks");
        if (File.Exists(Path.Combine(locks, "test-env.lock"))) throw new InvalidDataException("A legacy environment lock is held.");
        using var d365 = OpenLock(locks, "d365", out var owner);
        using var sql = OpenLock(locks, "sql", out var sqlOwner);
        if (owner != sqlOwner) throw new InvalidDataException("F4 resource leases do not have a common owner.");

        var pin = new SqlConnectionStringBuilder(F4IsolatedStorageTests.ApprovedSql).ServerCertificate;
        using (var stream = File.OpenRead(pin!))
            Assert.Equal(ApprovedPinHash, Convert.ToHexString(SHA256.HashData(stream)));
        var id = Guid.NewGuid();
        var organization = Guid.NewGuid();
        var first = SchedulingOptions.CreateF4LiveFixture("GoodShepherd2", organization, F4IsolatedStorageTests.ApprovedSql, id);
        var second = SchedulingOptions.CreateF4LiveFixture("GoodButler", organization, F4IsolatedStorageTests.ApprovedSql, id);
        var receipt = Path.Combine(root, "evidence", "lane-b-f4-live", id.ToString("N"));
        Directory.CreateDirectory(receipt);
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var ct = deadline.Token;
        await using var control = await OpenControlAsync(ct);
        Assert.False(await ExistsAsync(control, first.SchemaName, ct));
        Assert.False(await ExistsAsync(control, second.SchemaName, ct));
        WriteReceipt(receipt, "baseline", new { id, organization, first = first.SchemaName, second = second.SchemaName, count = 0 });

        var a = new SchedulingProbe();
        var b = new SchedulingProbe();
        var originalSucceeded = false;
        try
        {
            await using var hostA = CreateHost(first, a, receipt);
            await using var hostB = CreateHost(second, b, receipt);
            var runtimeA = Runtime(hostA);
            var runtimeB = Runtime(hostB);
            var schedulerA = hostA.GetRequiredService<IJobScheduler>();
            var schedulerB = hostB.GetRequiredService<IJobScheduler>();
            var keyA = new JobKey(first.Product, "capture", id.ToString("N"));
            var keyB = new JobKey(second.Product, "capture", id.ToString("N"));
            var scopeA = new JobScope(first.Product, organization, null);
            var scopeB = new JobScope(second.Product, organization, null);
            var due = DateTimeOffset.UtcNow.AddSeconds(-1);
            await schedulerA.ScheduleAsync(keyA, due, scopeA, "\"first\"", ct);
            await schedulerA.ScheduleAsync(keyA, due, scopeA, "\"replacement\"", ct);
            await Assert.ThrowsAsync<ArgumentException>(() => schedulerA.ScheduleAsync(keyB, due, scopeB, "{}", ct));
            await schedulerB.ScheduleAsync(keyB, due, scopeB, "\"isolated\"", ct);
            await runtimeA.StartAsync(ct);
            await runtimeB.StartAsync(ct);
            await AwaitCompletedAsync(control, first.SchemaName, ct);
            await AwaitCompletedAsync(control, second.SchemaName, ct);
            await schedulerA.ScheduleAsync(keyA, due, scopeA, "\"too-late\"", ct);
            await runtimeB.StopAsync(CancellationToken.None);
            await runtimeA.StopAsync(CancellationToken.None);
            Assert.Equal((scopeA, "\"replacement\""), Assert.Single(a.Calls));
            Assert.Equal((scopeB, "\"isolated\""), Assert.Single(b.Calls));
            Assert.Equal(0, a.Active);
            Assert.Equal(0, b.Active);
            Assert.Equal(a.Created, a.Disposed);
            Assert.Equal(b.Created, b.Disposed);
            Assert.Equal(0L, await ScalarAsync(control, $"SELECT COUNT_BIG(*) FROM [{first.SchemaName}].[Server]", ct));
            Assert.Equal(0L, await ScalarAsync(control, $"SELECT COUNT_BIG(*) FROM [{second.SchemaName}].[Server]", ct));
            originalSucceeded = true;
            WriteReceipt(receipt, "execution", new { first = a.Calls.Count, second = b.Calls.Count, active = 0, serverRows = 0 });
        }
        finally
        {
            // 測試取消不可截斷回復；重新核對固定 SQL 身分後只清理寫前證明不存在的 schema。
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await using var verifier = await OpenControlAsync(cleanup.Token);
            await RemoveOwnedAsync(verifier, second.SchemaName, cleanup.Token);
            await RemoveOwnedAsync(verifier, first.SchemaName, cleanup.Token);
            Assert.False(await ExistsAsync(verifier, first.SchemaName, cleanup.Token));
            Assert.False(await ExistsAsync(verifier, second.SchemaName, cleanup.Token));
            WriteReceipt(receipt, "cleanup", new { originalSucceeded, schemaResidual = 0, tableResidual = 0 });
        }
    }

    /// <summary>開啟固定 SQL 並先核對執行中實例、平台庫、CU28 及核定域登入；失敗立即釋放，不允許換主機或帳號。</summary>
    private static async Task<SqlConnection> OpenControlAsync(CancellationToken ct)
    {
        var options = new SqlConnectionStringBuilder(F4IsolatedStorageTests.ApprovedSql)
        {
            Pooling = false, ConnectTimeout = 5, ConnectRetryCount = 0, Enlist = false
        };
        var connection = new SqlConnection(options.ConnectionString);
        try
        {
            await connection.OpenAsync(ct);
            const string proof = """
                SELECT CONVERT(bigint, CASE WHEN DB_NAME()=N'GoodShepherd2Platform'
                    AND CONVERT(nvarchar(128),SERVERPROPERTY('MachineName'))=N'D365APP01'
                    AND SERVERPROPERTY('InstanceName') IS NULL
                    AND CONVERT(nvarchar(64),SERVERPROPERTY('ProductVersion'))=N'16.0.4325.4'
                    AND SUSER_SNAME()=N'SPEECHMESSAGE\administrator' THEN 1 ELSE 0 END);
                """;
            if (await ScalarAsync(connection, proof, ct) != 1L) throw new InvalidDataException("F4 SQL scope mismatch.");
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    /// <summary>在已核對連線上以型別明確的參數讀 schema；此方法不建立資料物件。</summary>
    private static async Task<bool> ExistsAsync(SqlConnection connection, string schema, CancellationToken ct)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandTimeout = 5;
        cmd.CommandText = "SELECT COUNT_BIG(*) FROM sys.schemas WHERE name=@name;";
        cmd.Parameters.Add(new SqlParameter("@name", SqlDbType.NVarChar, 128) { Value = schema });
        return (long)(await cmd.ExecuteScalarAsync(ct) ?? throw new InvalidDataException("Missing schema proof.")) != 0;
    }

    /// <summary>只執行本測試固定的計數查詢；每個命令由本方法釋放。</summary>
    private static async Task<long> ScalarAsync(SqlConnection connection, string query, CancellationToken ct)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandTimeout = 5;
        cmd.CommandText = query;
        return (long)(await cmd.ExecuteScalarAsync(ct) ?? throw new InvalidDataException("Missing count."));
    }

    /// <summary>使用已核定的正式 runtime 及純合成 handler，不建立任何 D365 或 LINE client。</summary>
    private static ServiceProvider CreateHost(SchedulingOptions options, SchedulingProbe probe, string receipt)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(_ => new ExceptionDiagnostics(receipt, outputOptions: new ExceptionOutputOptions(false, false)));
        services.AddScoped<IScheduledJobScopeValidator>(_ => new SchedulingValidator(probe));
        services.AddScoped<IScheduledJobHandler>(p => new SchedulingHandler(probe, p.GetRequiredService<IChannelRateBudget>()));
        services.AddProductScheduling(options);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    /// <summary>每一測試產品只有一個 runtime；由外層 provider 擁有與非同步釋放。</summary>
    private static HangfireSchedulingRuntime Runtime(ServiceProvider host) =>
        host.GetServices<IHostedService>().OfType<HangfireSchedulingRuntime>().Single();

    /// <summary>在獨立 SQL 讀回確認恰一個成功，等待期間沿用單次驗收期限，不以記憶體計數代替。</summary>
    private static async Task AwaitCompletedAsync(SqlConnection connection, string schema, CancellationToken ct)
    {
        while (await ScalarAsync(connection, $"SELECT COUNT_BIG(*) FROM [{schema}].[Job] WHERE StateName=N'Succeeded'", ct) == 0)
            await Task.Delay(TimeSpan.FromMilliseconds(100), ct);
        Assert.Equal(1L, await ScalarAsync(connection, $"SELECT COUNT_BIG(*) FROM [{schema}].[Job] WHERE StateName=N'Succeeded'", ct));
    }

    /// <summary>
    /// 只清除這個本輪專屬 schema 中 Hangfire 已知表。交易內拒絕未知物件及跨 schema 引用；
    /// 先依賴表再 Job，既有產品 schema 或未知內容完全不做清除。
    /// </summary>
    private static async Task RemoveOwnedAsync(SqlConnection connection, string schema, CancellationToken ct)
    {
        if (!await ExistsAsync(connection, schema, ct)) return;
        var tables = new[] { "State", "JobParameter", "JobQueue", "Server", "Hash", "List", "Set", "Value", "Counter", "AggregatedCounter", "Job", "Schema" };
        if (!System.Text.RegularExpressions.Regex.IsMatch(schema, "^scheduler_f4live_[a-f0-9]{32}_(goodshepherd2|goodbutler)$",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant))
            throw new InvalidDataException("Refusing to clean an unowned schema name.");
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(ct);
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandTimeout = 10;
        cmd.Parameters.Add(new SqlParameter("@name", SqlDbType.NVarChar, 128) { Value = schema });
        var admitted = string.Join(",", tables.Select(static table => "N'" + table + "'"));
        var drops = string.Join(";\n", tables.Select(table => $"DROP TABLE IF EXISTS [{schema}].[{table}]"));
        cmd.CommandText = $"""
            SET XACT_ABORT ON;
            IF EXISTS (SELECT 1 FROM sys.objects WHERE schema_id=SCHEMA_ID(@name)
              AND (([type]='U' AND [name] NOT IN ({admitted}))
              OR [type] NOT IN ('U','PK','UQ','F','D','C')))
              THROW 51000, 'Unknown object in isolated F4 schema.', 1;
            IF EXISTS (SELECT 1 FROM sys.foreign_keys fk
              JOIN sys.tables a ON a.object_id=fk.parent_object_id
              JOIN sys.tables b ON b.object_id=fk.referenced_object_id
              WHERE (a.schema_id=SCHEMA_ID(@name) OR b.schema_id=SCHEMA_ID(@name))
              AND a.schema_id<>b.schema_id)
              THROW 51001, 'Cross-schema reference in isolated F4 fixture.', 1;
            {drops};
            DROP SCHEMA [{schema}];
            """;
        await cmd.ExecuteNonQueryAsync(ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>只借用固定外部雙鎖，讀取 handle 禁止替換；不建立或改寫鎖，失敗先釋放已開啟的檔案。</summary>
    private static FileStream OpenLock(string directory, string name, out string owner)
    {
        var path = Path.Combine(directory, $"test-env-{name}.lock");
        if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0 ||
            (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("F4 resource lease must not traverse a link.");
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (stream.Length is < 1 or > 1024) throw new InvalidDataException("F4 lock size.");
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true), true, 1024, true);
            owner = reader.ReadToEnd().Trim();
            const string prefix = "lane=B wp=F4 start=";
            if (!owner.StartsWith(prefix, StringComparison.Ordinal) ||
                !DateTimeOffset.TryParseExact(owner[prefix.Length..], "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                throw new InvalidDataException("F4 resource lease owner does not match.");
            return stream;
        }
        catch { stream.Dispose(); throw; }
    }

    /// <summary>以 CreateNew 落盤純值證據並同步 flush；不寫現場秘密、使用者資料或既有檔案。</summary>
    private static void WriteReceipt<T>(string directory, string name, T payload)
    {
        using var stream = new FileStream(Path.Combine(directory, name + ".json"), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        JsonSerializer.Serialize(stream, payload);
        stream.Flush(true);
    }
}
