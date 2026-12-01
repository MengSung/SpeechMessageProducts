/*
檔案整體說明
目的與定位：M1 四租戶建立或清理前的唯讀 SQL 預檢，另保留單獨診斷好管家的原入口。驗證實際執行 F12 清理的 Windows 身分能使用核定測試平台。
主要功能與流程：同輪先驗兩組不同的已核身組織及兩份專屬設定，重用 F12 的主機、資料庫、整合登入及 Strict 公鑰釘選守門。解析設定主機後拒絕非核定位址；每組開新 SQL 連線，以同一連線驗實際 TCP 兩端、原始與有效登入、資料庫。兩組各自完整才成功。
使用邊界與隔離：可信 M1 組合入口須先核對固定測試組織，並以之後清理所用的 Windows 執行環境及設定快照呼叫。Windows 認證管理員可為網路連線採用不同於本機互動登入的身分；因此由 SQL 伺服器解析核准網域帳號的 SID，不比較本地登入，也不借用站台集區或替代身分。不在兩組間 fallback、不做清理或寫入。固定 SQL 批次不傳用戶端參數，不輸出或保存登入名稱、SID 及連線字串。
資源與驗證：每組操作十五秒、連線八秒、命令五秒。首組失敗或取消即結束，不開次組；兩組不併行，也不共享連線。無連線池、交易 enlist 或連線重試。SQL reader、命令及連線等待完成並反序釋放，外層再處置取消來源。測試使用合成資料列與委派核對登入、拒絕順序、部分證明及晚到取消。離線結果不構成真實 SQL 或清理驗收。
手機觀測另可借同一套驗證開啟好牧人唯讀連線；先在該連線核對身分與實體 TCP，再移交本輪 F11 呼叫端確定性關閉，失敗不移交。
*/
using System;
using System.Data;
using System.Data.Common;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using SpeechMessage.Dynamics.Deployment.TestTenants;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>
/// 同輪兩產品建立／清理與單獨好管家診斷的 SQL 前置。組合入口交付已核身的固定組織 GUID，
/// SQL 層只檢查與實際清理入口共用的部署設定及呼叫身分。
/// </summary>
internal static class M1GoodButlerSqlPreflight
{
    private const string SchedulingConfiguration = "TestTenants:Products:GoodButler:SchedulingConnectionString";
    private const string GoodShepherdProduct = "GoodShepherd2";
    private const string GoodShepherdConfiguration = "TestTenants:Products:GoodShepherd2:SchedulingConnectionString";
    private const int CompleteProof = 15;
    /// <summary>解析與限源窗口共用的核定測試 VM IPv4，不可從秘密或外部回應重設。</summary>
    private static readonly IPAddress ApprovedSqlAddress = IPAddress.Parse("192.168.50.20");

    /// <summary>互通測試只接受使用者核定的網域身分；不能由組態或其他產品覆寫。</summary>
    private const string ApprovedLogin = @"SPEECHMESSAGE\administrator";

    /// <summary>固定唯讀批次從同一 SQL 連線取得登入名稱及核准身分／資料庫旗標；核准帳號的 SID 由伺服器解析，不傳送用戶端參數。</summary>
    internal const string ReadProofSql = """
        DECLARE @approvedSid varbinary(85) = SUSER_SID(N'SPEECHMESSAGE\administrator');
        SELECT 1 AS reachable, SUSER_SNAME() AS login_name,
            CASE WHEN (SELECT original_security_id FROM sys.dm_exec_sessions WHERE session_id = @@SPID) = @approvedSid THEN 1 ELSE 0 END +
            CASE WHEN SUSER_SID() = @approvedSid THEN 2 ELSE 0 END +
            CASE WHEN DB_NAME() = N'GoodShepherd2Platform' THEN 4 ELSE 0 END +
            CASE WHEN CONNECTIONPROPERTY('physical_net_transport') = N'TCP'
                     AND CONNECTIONPROPERTY('local_net_address') = '192.168.50.20'
                     AND CONNECTIONPROPERTY('local_tcp_port') = 1433
                     AND CONNECTIONPROPERTY('client_net_address') = '192.168.50.1' THEN 8 ELSE 0 END AS proof
        """;

    /// <summary>
    /// 先委派 F12 驗證單一產品設定，再以有界唯讀查詢取得全部證明。
    /// 設定借用至本次返回。探測委派僅供合成測試，實機由本檔持有 SQL 資源。
    /// </summary>
    internal static async Task VerifyAsync(IConfiguration settings, Guid organization,
        Func<SqlConnectionStringBuilder, CancellationToken, Task<int>>? probe, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ct.ThrowIfCancellationRequested();
        var connection = RequireConnection(settings, SchedulingConfiguration, M1GoodButlerSendProof.Product);
        var options = BuildOptions(connection, M1GoodButlerSendProof.Product, organization);
        await ProbeAsync(options, M1GoodButlerSendProof.Product, probe, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 驗證本輪兩組固定產品的 SQL 前置。先讀取並驗證兩份專屬設定，確認各自綁定不同的
    /// 已核身組織，才按順序取得獨立證明。首組未排空或失敗，不開次組連線。
    /// </summary>
    internal static async Task VerifyPairAsync(IConfiguration settings, Guid shepherd, Guid butler,
        Func<SqlConnectionStringBuilder, CancellationToken, Task<int>>? probe, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ct.ThrowIfCancellationRequested();
        if (shepherd == Guid.Empty || butler == Guid.Empty || shepherd == butler)
            throw new InvalidDataException("M1 SQL cleanup requires two distinct verified organizations.");

        var shepherdConnection = RequireConnection(settings, GoodShepherdConfiguration, GoodShepherdProduct);
        var butlerConnection = RequireConnection(settings, SchedulingConfiguration, M1GoodButlerSendProof.Product);
        var shepherdOptions = BuildOptions(shepherdConnection, GoodShepherdProduct, shepherd);
        var butlerOptions = BuildOptions(butlerConnection, M1GoodButlerSendProof.Product, butler);
        await ProbeAsync(shepherdOptions, GoodShepherdProduct, probe, ct).ConfigureAwait(false);
        await ProbeAsync(butlerOptions, M1GoodButlerSendProof.Product, probe, ct).ConfigureAwait(false);
    }

    /// <summary>只從好牧人專屬設定開線；同一物理連線證實原始與有效 SID、資料庫及 TCP 兩端後才交付。</summary>
    /// <returns>由 F11 讀者持有並在命令及讀者排空後釋放的短命連線；失敗時本方法釋放。</returns>
    internal static async Task<SqlConnection> OpenShepherdVerifiedAsync(IConfiguration settings, Guid organization,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ct.ThrowIfCancellationRequested();
        return await OpenVerifiedAsync(
            BuildOptions(RequireConnection(settings, GoodShepherdConfiguration, GoodShepherdProduct),
                GoodShepherdProduct, organization), ct).ConfigureAwait(false);
    }

    /// <summary>只取呼叫流程的固定產品鍵，缺值立即拒絕；不得使用全域平台或另一產品的設定補缺。</summary>
    private static string RequireConnection(IConfiguration settings, string key, string product)
    {
        var connection = settings[key];
        if (string.IsNullOrWhiteSpace(connection))
            throw new InvalidDataException($"M1 {product} requires its approved F12 Scheduling configuration.");
        return connection;
    }

    /// <summary>重用 F12 釘選及核定邊界，再為本組唯讀證明建立短命、不共用的連線選項。</summary>
    private static SqlConnectionStringBuilder BuildOptions(string connection, string product, Guid organization)
    {
        _ = TestTenantCli.CreateSchedulingOptions(product, organization, connection);
        return new SqlConnectionStringBuilder(connection)
        {
            // 探測須使用新物理連線，不能把原有登入或環境交易當成當次清理身分的證明。
            ApplicationName = $"3P-M1-{product}-CleanupPreflight",
            Pooling = false,
            Enlist = false,
            ConnectTimeout = 8,
            ConnectRetryCount = 0
        };
    }

    /// <summary>一次只擁有一個探測期限；所有 I/O 排空後才 Dispose，不接納遲到取消的證明。</summary>
    private static async Task ProbeAsync(SqlConnectionStringBuilder options, string product,
        Func<SqlConnectionStringBuilder, CancellationToken, Task<int>>? probe, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        deadline.Token.ThrowIfCancellationRequested();
        var proof = await (probe ?? ReadIdentityAsync)(options, deadline.Token).ConfigureAwait(false);
        deadline.Token.ThrowIfCancellationRequested();
        if (proof != CompleteProof)
            throw new InvalidDataException($"M1 {product} SQL identity or database proof is incomplete.");
    }

    /// <summary>
    /// 僅在目前 Windows 執行環境下開線，由組合入口沿用核定連線設定。
    /// 伺服器以固定批次讀回網路登入並比較 SID。傳輸或取消故障保留原例外給外層診斷。
    /// </summary>
    private static async Task<int> ReadIdentityAsync(SqlConnectionStringBuilder options, CancellationToken ct)
    {
        await using var connection = await OpenVerifiedAsync(options, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return CompleteProof;
    }

    /// <summary>連線建立至證明完成由本方法擁有；不回傳尚未證實的連線或讓另一個程序重用。</summary>
    private static async Task<SqlConnection> OpenVerifiedAsync(SqlConnectionStringBuilder options, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("M1 cleanup must use its Windows execution environment.");

        ct.ThrowIfCancellationRequested();
        RequireApprovedResolution(await Dns.GetHostAddressesAsync(options.DataSource, ct).ConfigureAwait(false));
        ct.ThrowIfCancellationRequested();
        var connection = new SqlConnection(options.ConnectionString);
        try
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = ReadProofSql;
                command.CommandTimeout = 5;
                await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SingleResult, ct).ConfigureAwait(false);
                if (await ReadResultAsync(reader, ct).ConfigureAwait(false) != CompleteProof)
                    throw new InvalidDataException("M1 SQL identity or database proof is incomplete.");
            }
            ct.ThrowIfCancellationRequested();
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>必須只有一個核定 IPv4，並且沒有另一個可路由位址。允許名稱登錄本地 IPv6；連線後仍須由 SQL 證明使用核定 IPv4。</summary>
    internal static void RequireApprovedResolution(ReadOnlySpan<IPAddress> addresses)
    {
        var approvedIpv4 = 0;
        foreach (var address in addresses)
        {
            if (address.Equals(ApprovedSqlAddress)) approvedIpv4++;
            else if (address.AddressFamily != AddressFamily.InterNetworkV6 || !address.IsIPv6LinkLocal)
                throw new InvalidDataException("M1 SQL DNS resolution did not match the approved test VM.");
        }
        if (approvedIpv4 != 1) throw new InvalidDataException("M1 SQL DNS resolution did not match the approved test VM.");
    }

    /// <summary>只接受一列包含常數 1、核准 SQL 登入與整數旗標的結果。呼叫端擁有 reader；不回顯或保留回傳的名稱。</summary>
    internal static async Task<int> ReadResultAsync(DbDataReader reader, CancellationToken ct)
    {
        if (reader.FieldCount != 3 || !await reader.ReadAsync(ct).ConfigureAwait(false) ||
            reader.GetValue(0) is not 1 || reader.GetValue(1) is not string login ||
            !string.Equals(login, ApprovedLogin, StringComparison.OrdinalIgnoreCase) ||
            reader.GetValue(2) is not int proof || await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            throw new InvalidDataException("M1 SQL identity proof row was refused.");
        }

        return proof;
    }
}
