/*
檔案整體說明
目的與定位：P0／F2 平台 SQL 的方案內唯讀診斷入口，依 02A §10.4 取代臨時 PowerShell 載入 SqlClient 或另建診斷專案，供測試 VM 驗證嚴格 TLS 憑證釘選、SELECT 1、SQL 登入名稱、F11 每日排程及核定 CU28 的參數化 RPC。
主要功能與流程：先經 ProductionGuard 檢查組織，再以精確語法只接受 goodshepherd20 測試範圍、master 或 GoodShepherd2Platform，以及三個固定 pin 案例。一般模式使用目前 Windows 整合身分；AppPool 模式只允許平台資料庫，並在固定測試 VM 借用唯一 GoodShepherd2Test 工作程序的 Windows 身分，不接受 PID／帳密且不得退回管理員。另有 F5 專用身分前置命令，只接受 goodshepherd20、GoodShepherd2Platform 與核定正確 pin，固定查詢 SELECT 1 與 SUSER_SNAME()，只接受 SQL 回報的 SPEECHMESSAGE\administrator。SQL 主機固定 D365APP01、Encrypt=Strict、TrustServerCertificate=false；正確 pin 指向已核定公鑰，wrong 指向原 fallback 公鑰，missing 指向固定刻意不存在的檔案。一般模式執行 SELECT 1；集區模式以同一個固定 SELECT 的 CASE 分別核對原始及有效登入 SID 與平台資料庫，只有三個位元皆成立（七）才成功。F11 模式必須同一連線的三位元先全符，才借給固定排程唯讀查詢，僅憑完整六位元發布登錄證據。CU28 模式沿用同一集區證明，另固定 TCP、平台庫與正確釘選，借用該連線核對正在運行的版本並完成真正 NVARCHAR RPC，不能用一般批次成功代替。這讓成功證據來自 SQL 端而非本機 token 標記；沒有任意 SQL、不變更憑證、信任庫、資料庫、角色或 D365 資料。
使用邊界與維護：外層 Program 擁有共用例外診斷及取消 owner；本檔只借用 writer、catalog 與 caller token。每個 SQL 連線停用池化及自動重連，連線八秒、查詢五秒、整次十五秒；所有 SqlConnection、SqlCommand、reader 及 linked cancellation source 都在同一 awaited 操作內確定釋放，不建立背景工作、共用 mutable 狀態或跨命令保留憑證／登入名稱。命令摘要只輸出固定白名單資料庫、pin 案例、工作與時區常值、允許的 SQL 登入名稱及數值結果；真正故障將原 Exception 交回 Program 記錄，SQL 只補數值錯碼，不展開訊息、連線字串或例外本文。
驗證方式：PlatformSqlReadOnlyCliTests 使用合成 catalog 與單次純值查詢委派驗 parser、固定 TLS 設定、正式與任意資料庫拒絕、取消及錯誤 scalar 不發布；離線測試後才在已核對 VM 執行真實命令。SQL 登入失敗不能當作錯誤 pin 成功拒絕的證據，三個 pin 案例須以同身分、同資料庫逐一核對。
*/
using System;
using System.Data;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;

namespace SpeechMessage.Dynamics.Deployment;

/// <summary>固定測試 VM 的唯讀 SQL 子命令；命令列不接受任意主機、SQL、路徑或密碼。</summary>
internal static class PlatformSqlReadOnlyCli
{
    /// <summary>F5 身分前置唯一允許的 SQL：在同一個唯讀結果列回傳常數 1 及 SQL Server 端登入名稱。</summary>
    internal const string IdentityQueryText = "SELECT 1, SUSER_SNAME()";

    /// <summary>完整驗語法與測試組織後，借用單次查詢範圍；只在核對模式指定的證明與取消檢查通過後輸出成功。</summary>
    /// <param name="args">固定順序的七個參數，不回顯未知值。</param>
    /// <param name="catalog">Program 本次載入的核定組織 catalog，不跨命令快取。</param>
    /// <param name="output">由 Program 或測試擁有的有限摘要 writer。</param>
    /// <param name="query">離線測試使用的查詢接縫；正式入口傳 null，使用固定的真 SQL 驗證，排程只在同一連線通過身分核對後查詢。</param>
    /// <param name="cancellationToken">明確 caller 取消；內部十五秒逾時仍交外層當真正故障記錄。</param>
    /// <param name="runAsAppPool">僅供離線測試替換 Windows 身分範圍；正式入口傳 null，由唯一短期 token owner 執行。</param>
    /// <returns>成功為零、語法或組織拒絕為二；其他故障保持真實例外供外層記錄。</returns>
    internal static async Task<int> RunAsync(string[] args, OrganizationCatalog catalog, TextWriter output,
        Func<SqlConnectionStringBuilder, CancellationToken, Task<int>>? query, CancellationToken cancellationToken,
        Func<Func<CancellationToken, Task<int>>, CancellationToken, Task<int>>? runAsAppPool = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryParse(args, catalog, cancellationToken, out var database, out var pin))
        {
            output.WriteLine("Platform SQL read-only arguments rejected.");
            return 2;
        }
        var options = CreateOptions(database, pin);
        var schedule = args[0] == PlatformSqlDailySchedule.CommandName;
        var cu28Rpc = args[0] == PlatformSqlCu28Rpc.CommandName;
        var appPool = schedule || cu28Rpc || args[0] == "platform-sql-verify-app-pool";
        if (cu28Rpc)
            options.DataSource = "tcp:D365APP01,1433";
        Func<SqlConnectionStringBuilder, CancellationToken, Task<int>> read = query ??
            ((settings, token) => ReadOneAsync(settings, appPool, schedule, cu28Rpc, token));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        int scalar;
        try
        {
            if (appPool)
            {
                Func<CancellationToken, Task<int>> operation = token => read(options, token);
                scalar = runAsAppPool is null
                    ? await PlatformSqlAppPoolIdentity.RunAsync(operation, deadline.Token).ConfigureAwait(false)
                    : await runAsAppPool(operation, deadline.Token).ConfigureAwait(false);
            }
            else
                scalar = await read(options, deadline.Token).ConfigureAwait(false);
        }
        catch (SqlException exception)
        {
            output.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "PLATFORM-SQL FAILURE number={0}; state={1}; class={2}",
                exception.Number, exception.State, exception.Class));
            throw;
        }
        deadline.Token.ThrowIfCancellationRequested();
        if (cu28Rpc)
        {
            if (scalar != PlatformSqlCu28Rpc.CompleteProof)
                throw new InvalidOperationException("Platform SQL CU28 RPC proof was incomplete.");
            output.WriteLine("PLATFORM-SQL CU28-RPC=verified; version=" + PlatformSqlCu28Rpc.EngineVersion +
                "; type=nvarchar; size=128");
            return 0;
        }
        if (schedule)
        {
            if (scalar is >= 0 and <= PlatformSqlDailySchedule.CompleteProof)
                output.WriteLine("PLATFORM-SQL daily-schedule-proof-flags=" + scalar.ToString(CultureInfo.InvariantCulture));
            if (scalar != PlatformSqlDailySchedule.CompleteProof)
                throw new InvalidOperationException("Platform SQL daily schedule registration proof was incomplete.");
            output.WriteLine("PLATFORM-SQL registered=" + PlatformSqlDailySchedule.JobKey + "; local-time=03:00; time-zone=Asia/Taipei");
            return 0;
        }
        if (appPool && scalar is >= 0 and <= 7)
            output.WriteLine("PLATFORM-SQL identity-proof-flags=" + scalar.ToString(CultureInfo.InvariantCulture));
        if (scalar != (appPool ? 7 : 1))
            throw new InvalidOperationException("Platform SQL SELECT 1 returned an unexpected value.");
        output.WriteLine((appPool ? "PLATFORM-SQL IDENTITY-AND-DB-PROOF=7; database=" : "PLATFORM-SQL SELECT1=1; database=") + database + "; pin-case=" + pin +
            (appPool ? "; sql-identity-and-database-verified=GoodShepherd2Test" : ""));
        return 0;
    }

    /// <summary>
    /// 以目前 Windows 整合身分唯讀驗證 F5 前置條件。此模式固定核定測試組織、平台資料庫及正確 Strict 憑證 pin，
    /// 在一條未池化連線上取得 SELECT 1 與 SQL Server 回報的登入名稱；只接受 SPEECHMESSAGE\administrator。
    /// </summary>
    /// <param name="args">固定順序的七個參數，不回顯未知值。</param>
    /// <param name="catalog">Program 本次載入的核定組織 catalog，不跨命令快取。</param>
    /// <param name="output">由 Program 或測試擁有的有限摘要 writer。</param>
    /// <param name="query">離線測試替換單次真實查詢；正式入口傳 null。</param>
    /// <param name="cancellationToken">明確 caller 取消；內部期限仍作為真正故障傳回。</param>
    /// <returns>成功為零、語法或組織拒絕為二；其他故障保持真實例外供外層記錄。</returns>
    internal static async Task<int> RunIdentityAsync(string[] args, OrganizationCatalog catalog, TextWriter output,
        Func<SqlConnectionStringBuilder, CancellationToken, Task<(int Verification, string? LoginName)>>? query,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryParseIdentity(args, catalog, cancellationToken))
        {
            output.WriteLine("Platform SQL identity arguments rejected.");
            return 2;
        }

        var options = CreateOptions("GoodShepherd2Platform", "correct");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        (int Verification, string? LoginName) result;
        try
        {
            result = query is null
                ? await ReadIdentityAsync(options, deadline.Token).ConfigureAwait(false)
                : await query(options, deadline.Token).ConfigureAwait(false);
        }
        catch (SqlException exception)
        {
            output.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "PLATFORM-SQL FAILURE number={0}; state={1}; class={2}",
                exception.Number, exception.State, exception.Class));
            throw;
        }

        deadline.Token.ThrowIfCancellationRequested();
        if (result.Verification != 1 ||
            !string.Equals(result.LoginName, @"SPEECHMESSAGE\administrator", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Platform SQL identity proof was incomplete.");
        }

        output.WriteLine("PLATFORM-SQL READONLY-ID=verified; select1=1; login=" + result.LoginName +
            "; database=GoodShepherd2Platform; pin-case=correct");
        return 0;
    }

    /// <summary>只接受 F5 核定測試組織、平台資料庫與正確 pin；正式環境或任何可變 SQL／連線目標皆在 I/O 前拒絕。</summary>
    private static bool TryParseIdentity(string[] args, OrganizationCatalog catalog, CancellationToken cancellationToken)
    {
        if (args.Length != 7 || args[0] != "platform-sql-verify-identity" || args[1] != "--org" ||
            args[2] != "goodshepherd20" || args[3] != "--database" || args[4] != "GoodShepherd2Platform" ||
            args[5] != "--pin" || args[6] != "correct")
        {
            return false;
        }

        try
        {
            var target = ProductionGuard.Inspect(args, catalog, cancellationToken).Organization;
            return target.Kind == "test" && target.Name == "goodshepherd20";
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    /// <summary>先用現有正式組織守門，再拒絕非核定測試目標及任何未列入固定語法的參數。</summary>
    private static bool TryParse(string[] args, OrganizationCatalog catalog, CancellationToken cancellationToken,
        out string database, out string pin)
    {
        database = ""; pin = "";
        if (args.Length != 7 || args[0] is not ("platform-sql-verify" or "platform-sql-verify-app-pool" or PlatformSqlDailySchedule.CommandName or PlatformSqlCu28Rpc.CommandName) || args[1] != "--org" ||
            args[3] != "--database" || args[5] != "--pin" ||
            args[4] is not ("master" or "GoodShepherd2Platform") || args[6] is not ("correct" or "wrong" or "missing"))
            return false;
        if ((args[0] != "platform-sql-verify" && args[4] != "GoodShepherd2Platform") ||
            ((args[0] is PlatformSqlDailySchedule.CommandName or PlatformSqlCu28Rpc.CommandName) && args[6] != "correct"))
            return false;
        try
        {
            var target = ProductionGuard.Inspect(args, catalog, cancellationToken).Organization;
            if (target.Kind != "test" || target.Name != "goodshepherd20")
                return false;
        }
        catch (InvalidDataException) { return false; }
        database = args[4]; pin = args[6];
        return true;
    }

    /// <summary>只從固定白名單建立單次連線參數；wrong／missing 不會改寫或替代正確公鑰檔。</summary>
    private static SqlConnectionStringBuilder CreateOptions(string database, string pin) => new()
    {
        DataSource = "D365APP01",
        InitialCatalog = database,
        IntegratedSecurity = true,
        Encrypt = SqlConnectionEncryptOption.Strict,
        TrustServerCertificate = false,
        ServerCertificate = pin switch
        {
            "correct" => @"C:\ProgramData\SpeechMessage\certs\d365-9.1-sql-strict-pin.cer",
            "wrong" => @"C:\ProgramData\SpeechMessage\certs\d365-9.1-sql.cer",
            "missing" => @"C:\ProgramData\SpeechMessage\certs\d365-9.1-sql-intentionally-missing.cer",
            _ => throw new InvalidOperationException("An approved certificate case is required.")
        },
        Pooling = false,
        Enlist = false,
        ConnectTimeout = 8,
        ConnectRetryCount = 0,
        ApplicationName = "3P-PlatformSql-ReadOnly"
    };

    /// <summary>唯一真實 I/O：以 await using 關閉未池化連線與五秒命令；集區 SID 與資料庫由同一 SQL 連線核對。只有核對通過才借用該連線做排程讀回或 CU28 真參數化 RPC，不執行任意 SQL、重連或重試。</summary>
    private static async Task<int> ReadOneAsync(SqlConnectionStringBuilder options, bool appPool, bool schedule, bool cu28Rpc, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(options.ConnectionString);
        cancellationToken.ThrowIfCancellationRequested();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        await using var command = connection.CreateCommand();
        command.CommandText = QueryText(appPool);
        command.CommandTimeout = 5;
        var scalar = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (scalar is not int value)
            throw new InvalidOperationException("Platform SQL SELECT 1 returned an invalid scalar.");
        if (value != 7)
            return value;
        cancellationToken.ThrowIfCancellationRequested();
        if (cu28Rpc)
            return await PlatformSqlCu28Rpc.ReadAsync(connection, cancellationToken).ConfigureAwait(false);
        return schedule
            ? await PlatformSqlDailySchedule.ReadAsync(connection, cancellationToken).ConfigureAwait(false)
            : value;
    }

    /// <summary>唯一身分前置 I/O：固定 query、五秒命令與同一連線，確定性關閉 reader、command、connection。</summary>
    private static async Task<(int Verification, string? LoginName)> ReadIdentityAsync(
        SqlConnectionStringBuilder options, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(options.ConnectionString);
        cancellationToken.ThrowIfCancellationRequested();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        await using var command = connection.CreateCommand();
        command.CommandText = IdentityQueryText;
        command.CommandTimeout = 5;
        await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SingleResult, cancellationToken).ConfigureAwait(false);
        if (reader.FieldCount != 2 || !await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ||
            reader.IsDBNull(0) || reader.GetInt32(0) != 1 || reader.IsDBNull(1))
        {
            throw new InvalidOperationException("Platform SQL identity query returned an invalid proof row.");
        }

        var loginName = reader.GetString(1);
        if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("Platform SQL identity query returned multiple rows.");
        }

        return (1, loginName);
    }

    /// <summary>一般驗證與 AppPool 模式的固定唯讀查詢；集區模式以本連線 DMV 的原始登入 SID、有效登入 SID、平台資料庫分別回傳位元一／二／四，只有七才成功。SID 是權威身分而非顯示名稱；失敗只輸出有界位元，不回傳帳號或個資。</summary>
    internal static string QueryText(bool appPool) => appPool
        ? @"SELECT CASE WHEN (SELECT original_security_id FROM sys.dm_exec_sessions WHERE session_id = @@SPID) = SUSER_SID(N'IIS APPPOOL\GoodShepherd2Test') THEN 1 ELSE 0 END + CASE WHEN SUSER_SID() = SUSER_SID(N'IIS APPPOOL\GoodShepherd2Test') THEN 2 ELSE 0 END + CASE WHEN DB_NAME() = N'GoodShepherd2Platform' THEN 4 ELSE 0 END"
        : "SELECT 1";
}
