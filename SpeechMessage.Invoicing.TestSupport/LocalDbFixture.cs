/*
檔案整體說明
目的與定位：電子發票 EiSql 自動測試的唯一 LocalDB 資料庫擁有者，讓兩條線及稽核在固定本機 SQL 執行個體各用自己的合成庫。
主要功能與流程：核對環境指定庫名，以 master 的非集區連線取得該名稱的工作階段鎖，確認名稱未被佔用才建立。每次測試查詢自行擁有非集區連線、命令與讀取器。使用後先核對測試工作階段回到零，再刪除本夾具建立的資料庫，確認 SQL 與資料檔零殘留，最後關閉 master 連線釋放鎖。
使用邊界與維護：伺服器固定為 MSSQLLocalDB，使用 Windows 本機驗證，不接收任意位址、庫名、帳密或正式資料。不刪測試前已存在的庫，不清其他元件的集區，不停止共用 LocalDB。命令、連線建立及鎖等待均有上限，取消不放棄本次清理。呼叫端須排空所有背景工作後再釋放夾具；若發現仍連線、刪除失敗或檔案殘留，測試一律失敗。這些結果只代表離線測試。
*/
using System.Data;
using Microsoft.Data.SqlClient;

namespace SpeechMessage.Invoicing.TestSupport;

/// <summary>
/// 隔離各線與稽核的合成 LocalDB 資料庫。每次建立成功後，呼叫端以 await using 保持唯一擁有權，
/// 所有使用該庫的測試工作須在 DisposeAsync 之前完成。
/// </summary>
public sealed class LocalDbFixture : IAsyncDisposable
{
    /// <summary>固定本機 master，停用集區與自動重連；不從組態取得遠端平台位置或秘密。</summary>
    private const string Master = "Server=(localdb)\\MSSQLLocalDB;Database=master;Integrated Security=true;Encrypt=true;TrustServerCertificate=false;Pooling=false;Connect Timeout=30;ConnectRetryCount=0;Enlist=false";

    /// <summary>本次的唯一控制連線。應用鎖與此工作階段同生共滅，絕不交給測試呼叫端。</summary>
    private readonly SqlConnection master = new(Master);

    /// <summary>由固定清單驗證的測試線資料庫名稱，僅供當次建立及清理使用。</summary>
    private readonly string name;

    /// <summary>捕捉 SQL 回報的兩個實體檔路徑，清理後必須都消失。</summary>
    private readonly List<string> physicalFiles = [];

    /// <summary>確定原庫不存在且持有本線鎖後才設定；遇到建立結果不明仍可安全清理。</summary>
    private bool ownsName;

    /// <summary>相同夾具最多清理一次，避免同名下次執行已接棒時再次刪除。</summary>
    private int disposed;

    /// <summary>建立本次擁有者與無集區的合成資料庫連線參數；此時尚未開啟資源。</summary>
    /// <param name="name">經建立入口確認的線 A、線 B 或稽核資料庫名稱。</param>
    private LocalDbFixture(string name)
    {
        this.name = name;
        ConnectionString = new SqlConnectionStringBuilder(Master) { InitialCatalog = name }.ConnectionString;
    }

    /// <summary>固定本機合成庫的連線字串，供測試服務建立短生命週期連線。正式產品不得引用此庫。</summary>
    public string ConnectionString { get; }

    /// <summary>
    /// 建立指定線的合成資料庫，沒有指定核定名稱即報錯。相同庫名稱由 SQL 工作階段鎖序列化，
    /// 不同線的資料庫互不影響；初始化中途失敗亦先釋放夾具。
    /// </summary>
    /// <param name="cancellationToken">停止本次建立要求，後續清理由夾具另行有界完成。</param>
    /// <returns>呼叫端擁有、必須非同步釋放的測試資料庫。</returns>
    public static async Task<LocalDbFixture> CreateAsync(CancellationToken cancellationToken = default)
    {
        var name = Environment.GetEnvironmentVariable("EINVOICE_TEST_DB");
        if (name is not ("EInvoice_LaneA_Test" or "EInvoice_LaneB_Test" or "EInvoice_Audit_Test"))
        {
            throw new InvalidOperationException("EINVOICE_TEST_DB must identify an approved local invoicing test database.");
        }

        var fixture = new LocalDbFixture(name);
        try
        {
            await fixture.InitializeAsync(cancellationToken).ConfigureAwait(false);
            return fixture;
        }
        catch (Exception failure)
        {
            try
            {
                await fixture.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception cleanup)
            {
                throw new AggregateException("Invoicing test database initialization and cleanup failed.", failure, cleanup);
            }

            throw;
        }
    }

    /// <summary>取得同名合成庫的工作階段鎖，確認無先前資料後建立並收齊其實體檔路徑。</summary>
    private async Task InitializeAsync(CancellationToken cancellationToken)
    {
        await master.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = master.CreateCommand();
        command.CommandTimeout = 65;
        command.Parameters.Add("@lock", SqlDbType.NVarChar, 255).Value = "SpeechMessage.Invoicing.LocalDb." + name;
        command.Parameters.Add("@name", SqlDbType.NVarChar, 128).Value = name;
        command.CommandText =
            """
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock
                @Resource = @lock, @LockMode = 'Exclusive', @LockOwner = 'Session', @LockTimeout = 60000;
            IF @result < 0
                THROW 51001, 'Unable to acquire the invoicing test database lock.', 1;
            SELECT DB_ID(@name);
            """;
        if (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not DBNull)
        {
            throw new InvalidOperationException("The approved invoicing test database already exists. Existing data was preserved.");
        }

        // 持有本名稱的跨程序鎖，建立逾時後仍須清理可能已成功建立的合成庫。
        ownsName = true;
        command.CommandText = "CREATE DATABASE [" + name + "]";
        command.CommandTimeout = 30;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        command.CommandText = "SELECT physical_name FROM sys.master_files WHERE database_id = DB_ID(@name)";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            physicalFiles.Add(reader.GetString(0));
        }

        if (physicalFiles.Count != 2)
        {
            throw new InvalidOperationException("Expected exactly two owned invoicing test data files.");
        }
    }

    /// <summary>
    /// 在擁有本名稱的前提下檢查測試已排空，刪除合成庫與自身檔案。任何故障均先關閉唯一控制連線，
    /// 再回報給 xUnit。取消的測試仍會觸發本方法，清理不使用該取消權杖。
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        try
        {
            if (ownsName)
            {
                await DropOwnedDatabaseAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            await master.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>讀取尚未排空的工作階段數，無論數量如何皆清理合成庫並分別驗證 SQL 與檔案殘留。</summary>
    private async Task DropOwnedDatabaseAsync()
    {
        await using var command = master.CreateCommand();
        command.CommandTimeout = 25;
        command.Parameters.Add("@name", SqlDbType.NVarChar, 128).Value = name;
        command.CommandText = "SELECT COUNT(*) FROM sys.dm_exec_sessions WHERE database_id = DB_ID(@name) AND is_user_process = 1";
        var activeSessions = -1;
        Exception? drainFailure = null;
        using (var drainDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(3)))
        {
            try
            {
                while (true)
                {
                    activeSessions = (int)(await command.ExecuteScalarAsync(drainDeadline.Token).ConfigureAwait(false) ?? -1);
                    if (activeSessions == 0)
                    {
                        break;
                    }

                    await Task.Delay(25, drainDeadline.Token).ConfigureAwait(false);
                }
            }
            catch (Exception failure) when (failure is SqlException ||
                (failure is OperationCanceledException && drainDeadline.IsCancellationRequested))
            {
                // SqlClient 可用 SQL 例外回報伺服器已接收的取消。檢查失敗也要先嘗試清除本次擁有的庫。
                drainFailure = failure;
            }
        }

        // 庫名只能來自固定清單，且本工作階段仍持有建立前取得的獨占鎖。
        command.CommandText = "IF DB_ID(@name) IS NOT NULL BEGIN ALTER DATABASE [" + name +
            "] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [" + name + "]; END; SELECT DB_ID(@name);";
        object? residual;
        try
        {
            residual = await command.ExecuteScalarAsync().ConfigureAwait(false);
        }
        catch (SqlException dropFailure) when (drainFailure is not null)
        {
            throw new AggregateException("Invoicing test database drain and cleanup failed.", drainFailure, dropFailure);
        }

        var residualFileCount = physicalFiles.Count(File.Exists);
        if (drainFailure is not null || activeSessions != 0 || residual is not DBNull || residualFileCount != 0)
        {
            throw new InvalidOperationException(
                $"Invoicing LocalDB baseline: sessions={activeSessions}, SQL residual={residual is not DBNull}, file residual={residualFileCount}.",
                drainFailure);
        }
    }
}
