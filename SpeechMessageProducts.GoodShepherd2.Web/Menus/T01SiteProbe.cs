/*
檔案整體說明
目的與定位：CX-007 的 GoodShepherd2Test 站內單次宮格探測，不提供 HTTP 入口。
主要功能與流程：只在固定 VM、IIS 集區及測試版路徑檢查管理員控制檔。核對控制檔期限、
F12 g201 清冊摘要、工作站同一輪三鎖的受限交接與既有 SQL 目標。工作站維運作業取得權威鎖後，
透過既有受限管道交付工作窗口收據，啟用檔綁定其雜湊。站內不接觸其他鎖根或攜帶工作站身分。
先獨占建立固定領取紀錄，再依序
以原站內身分查既有 C-012 第二版結構及所需物件權限，再保存已核對的 T01 清冊摘要，初始化並讀回容量帳，最後探測一張宮格。重啟讀到原領取檔時停止，不自動重做。
使用邊界與維護：管理員控制目錄只能由系統及管理員寫入，本站集區只可讀。回執子目錄另有
明確集區寫入權，兩處皆拒絕重導及額外允許主體。只借用原 Host 的組態與 F3 目錄，不讀取、
傳輸或匯出秘密檔。只在核定測試站的控制檔存在時，從原 Host 平台組態註冊既有 F4 預算，不準備 SQL 結構或啟用一般排程。當次背景工作由 Host
等待排空，先釋放 LINE owner 與資料 scope，再落盤作業終止回執。失敗保留意圖及固定階段與 SQL
錯誤碼，權限檢查另落固定缺項。真正例外交共用診斷。維運以相同作業核對站內終止及
入口關閉，再反序釋放權威鎖。鎖以維運作業持有與釋放的實機回執為準。
*/
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using Hangfire.Storage;
using LineMessagingProcessor.Core.ChannelPool;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using SpeechMessageProducts.GoodShepherd2.Web.Observability;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessageProducts.GoodShepherd2.Web.Menus;

/// <summary>固定維運控制檔授權單輪 CX-007。Host 停止會等待已開始的操作真正返回。</summary>
internal sealed class T01SiteProbe(IServiceScopeFactory scopes, IConfiguration configuration,
    IHostApplicationLifetime lifetime, TimeProvider clock, ExceptionDiagnostics diagnostics) : BackgroundService
{
    private const string Root = @"C:\inetpub\GoodShepherd2Test\cx007";
    private const string ChurchCode = "g201";
    private const string AuthorityMachine = "LENOVO-LEGION";
    private static readonly string[] AuthorityLocks = ["test-env-d365.lock", "test-env-sql.lock", "test-env-line.lock"];
    private const string MessagingKey = "2012804957";
    private const string SqlPin = @"C:\ProgramData\SpeechMessage\certs\d365-9.1-sql-strict-pin.cer";
    private const string ManifestHash = "383AD478C9A1FAD03EB0E50B00B7DCEBD98D9D987A66AD91FA51AAFA835C408E";
    private static readonly string[] CapacityChecks =
    [
        "C012.SchemaVersion2", "C012.Channel.Select", "C012.Channel.Insert",
        "C012.Reservation.Select", "C012.Reservation.Insert", "C012.Swap.Select"
    ];
    private static readonly Guid Organization = new("ec4d281b-bbe7-f111-8cce-00155d007916");

    /// <summary>只在核定測試程序與存在開關時註冊一次，預設沒有背景服務或網站路由。</summary>
    internal static void AddIfEnabled(WebApplicationBuilder builder)
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(Path.Combine(Root, "enable.json")))
            return;
        using var identity = WindowsIdentity.GetCurrent();
        if (!F11AcceptanceDiagnostics.ApprovedHost(builder.Environment.EnvironmentName, Environment.MachineName,
            identity.Name, builder.Environment.ContentRootPath))
            return;

        var platform = RequirePlatform(builder.Configuration);
        builder.Services.AddExistingChannelRateBudget(
            new SchedulingOptions(GoodShepherd2Product.Name, Organization, platform.ConnectionString), builder.Configuration);
        builder.Services.AddHostedService<T01SiteProbe>();
    }

    /// <summary>等既有 F3 目錄啟動後借用單一作用範圍。失敗留下階段回執且不重送。</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(12));
        var ct = deadline.Token;
        var phase = "admission";
        var operationId = Guid.Empty;
        var receipts = Path.Combine(Root, "receipts");
        try
        {
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using (lifetime.ApplicationStarted.UnsafeRegister(static value => ((TaskCompletionSource)value!).TrySetResult(), started))
                await started.Task.WaitAsync(ct).ConfigureAwait(false);
            var (request, authorityExpiry) = ReadRequest(receipts);
            var remaining = authorityExpiry - clock.GetUtcNow();
            if (remaining <= TimeSpan.Zero)
                throw Rejected();
            deadline.CancelAfter(remaining < TimeSpan.FromMinutes(12) ? remaining : TimeSpan.FromMinutes(12));
            ct.ThrowIfCancellationRequested();
            var church = ReadChurch(ReadLimited(Path.Combine(Root, "g201.json")));
            var settings = RequirePlatform(configuration);
            WriteNew(receipts, "claimed.json", new { request.OperationId, request.AuthoritySha256,
                AuthorityExpiresUtc = authorityExpiry, Church = ChurchCode, Phase = phase });
            operationId = request.OperationId;

            await using var scope = scopes.CreateAsyncScope();
            var provider = scope.ServiceProvider;
            phase = "f4-budget-registration";
            var budget = provider.GetService<MenuBuildRateBudget>()
                ?? throw new InvalidOperationException("CX-007 requires an existing F4 rate budget without starting the scheduler.");
            var liff = provider.GetRequiredService<LiffOptions>();
            if (liff.MessagingChannelKey != MessagingKey)
                throw Rejected();
            var deployment = new SchedulingOptions(GoodShepherd2Product.Name, Organization, settings.ConnectionString);
            var authority = new MenuJobChannelAuthority(provider.GetRequiredService<IDataverseConnectionManager>(), deployment, liff);
            var churchScope = new JobScope(GoodShepherd2Product.Name, Organization, church);
            var organizationScope = churchScope with { TenantId = null };
            phase = "church-and-channel";
            if (authority.ResolveRegistrationScope(ChurchCode, ct) is not { } actual ||
                actual.ChurchId != church || actual.ChannelId != request.ChannelId ||
                authority.ResolveCurrent(churchScope, ct) is not { } channel ||
                channel != new MenuJobChannel(request.ChannelId, MessagingKey))
                throw Rejected();

            var capacity = new SqlMenuCapacityStore(Organization, () => new SqlConnection(settings.ConnectionString),
                provider.GetRequiredService<IOptions<MenuSetBudgetOptions>>().Value);
            phase = "capacity-sql";
            var missing = await ReadCapacityPermissionsAsync(settings, ct).ConfigureAwait(false);
            WriteNew(receipts, "capacity-sql-preflight.json",
                new { request.OperationId, Phase = phase, Missing = missing });
            if (missing.Count != 0)
                throw new InvalidOperationException("CX-007 requires the existing C-012 schema and scoped SQL permissions.");
            using var transport = new SocketsHttpHandler
            {
                UseCookies = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(5),
                MaxConnectionsPerServer = 2
            };
            var factory = new MenuJobLineLeaseFactory(authority, provider.GetRequiredService<IChannelCredentialSource>(),
                capacity, lifetime, transport);
            phase = "line-lease";
            await using var line = await factory.OpenAsync(churchScope, channel, ct).ConfigureAwait(false);
            phase = "inventory-and-capacity";
            var initialized = await MenuInventoryReconciler.InitializeInstalledAsync(
                organizationScope, channel, authority, line, [], capacity,
                baseline => WriteNew(receipts, "capacity-initialize-intent.json", new { request.OperationId, Baseline = baseline }),
                ct).ConfigureAwait(false);
            WriteNew(receipts, "capacity-initialize-readback.json",
                new { request.OperationId, Created = initialized, InventoryVerified = true });
            phase = "f4-and-one-menu";
            await T01MenuPermissionProbe.RunReconciledAsync(organizationScope, channel, request.OperationId, receipts,
                line, authority, [], capacity, budget, ct, clock).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // 原領取與探測檔保留。正常關機取消由 Host 完成 drain。
        }
        catch (Exception exception)
        {
            diagnostics.Report(exception, "G1-4.CX007", stoppingToken, notify: false);
            if (operationId != Guid.Empty)
                WriteNew(receipts, "failure.json", new { OperationId = operationId, Phase = phase,
                    Type = exception.GetType().Name, SqlNumber = (exception as SqlException)?.Number,
                    SqlState = (exception as SqlException)?.State,
                    Code = exception is DistributedLockTimeoutException ? "F4.LockTimeout" : null });
        }
        finally
        {
            if (operationId != Guid.Empty)
                WriteNew(receipts, "settled.json", new { OperationId = operationId, Terminal = true });
        }
    }

    /// <summary>只使用網站既有固定平台組態。禁止其他組織、驗證模式、主機及憑證路徑。</summary>
    private static SqlConnectionStringBuilder RequirePlatform(IConfiguration configuration)
    {
        if (!Guid.TryParseExact(configuration["Channels:OrganizationId"], "D", out var organization) ||
            organization != Organization || configuration["CrmConnection:ServerUrl"] !=
            "https://goodshepherd20.speechmessage.com.tw/XRMServices/2011/Organization.svc")
            throw Rejected();
        var sql = new SqlConnectionStringBuilder(configuration.GetConnectionString("Platform"));
        if (sql.DataSource != "D365APP01" || sql.InitialCatalog != "GoodShepherd2Platform" ||
            !sql.IntegratedSecurity || sql.Encrypt != SqlConnectionEncryptOption.Strict || sql.TrustServerCertificate ||
            sql.UserID.Length != 0 || sql.Password.Length != 0 || sql.AttachDBFilename.Length != 0 ||
            sql.FailoverPartner.Length != 0 || sql.HostNameInCertificate.Length != 0 || sql.ServerCertificate != SqlPin)
            throw Rejected();
        sql.Pooling = false;
        sql.ConnectTimeout = 5;
        sql.ConnectRetryCount = 0;
        sql.Enlist = false;
        return sql;
    }

    /// <summary>以同一未池化連線核對實際登入，再讀 C-012 已安裝結構及必要權限。實際初次寫入另由容量帳確認。</summary>
    private static async Task<IReadOnlyList<string>> ReadCapacityPermissionsAsync(SqlConnectionStringBuilder sql, CancellationToken ct)
    {
        await using var connection = new SqlConnection(sql.ConnectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandTimeout = 5;
        command.CommandText = """
            SELECT CASE WHEN CONVERT(nvarchar(128),SERVERPROPERTY('MachineName')) = N'D365APP01'
                AND DB_NAME() = N'GoodShepherd2Platform'
                AND (SELECT original_security_id FROM sys.dm_exec_sessions WHERE session_id = @@SPID) =
                    SUSER_SID(N'IIS APPPOOL\GoodShepherd2Test')
                AND SUSER_SID() = SUSER_SID(N'IIS APPPOOL\GoodShepherd2Test') THEN 1 ELSE 0 END;
            """;
        if (await command.ExecuteScalarAsync(ct).ConfigureAwait(false) is not 1)
            throw Rejected();

        command.CommandText = """
            SELECT
                CASE WHEN EXISTS (
                    SELECT 1 FROM sys.extended_properties
                    WHERE class = 1 AND major_id = OBJECT_ID(N'dbo.Gs2MenuCapacityChannel', N'U')
                        AND minor_id = 0 AND name = N'Gs2MenuCapacitySchemaVersion'
                        AND TRY_CONVERT(int, value) = 2
                ) THEN 1 ELSE 0 END
                + 2 * COALESCE(HAS_PERMS_BY_NAME(N'dbo.Gs2MenuCapacityChannel', N'OBJECT', N'SELECT'), 0)
                + 4 * COALESCE(HAS_PERMS_BY_NAME(N'dbo.Gs2MenuCapacityChannel', N'OBJECT', N'INSERT'), 0)
                + 8 * COALESCE(HAS_PERMS_BY_NAME(N'dbo.Gs2MenuCapacityReservation', N'OBJECT', N'SELECT'), 0)
                + 16 * COALESCE(HAS_PERMS_BY_NAME(N'dbo.Gs2MenuCapacityReservation', N'OBJECT', N'INSERT'), 0)
                + 32 * COALESCE(HAS_PERMS_BY_NAME(N'dbo.Gs2MenuCapacitySwap', N'OBJECT', N'SELECT'), 0);
            """;
        return ReadMissingCapacityPermissions(await command.ExecuteScalarAsync(ct).ConfigureAwait(false));
    }

    /// <summary>只輸出固定結構與操作缺項，避免保留登入、主機或組態資訊。未知投影一律拒絕。</summary>
    internal static IReadOnlyList<string> ReadMissingCapacityPermissions(object? projection)
    {
        var complete = (1 << CapacityChecks.Length) - 1;
        if (projection is not int mask || mask < 0 || (mask & ~complete) != 0)
            return ["C012.PermissionProjection"];

        var missing = new List<string>();
        for (var index = 0; index < CapacityChecks.Length; index++)
            if ((mask & (1 << index)) == 0)
                missing.Add(CapacityChecks[index]);
        return missing.AsReadOnly();
    }

    /// <summary>原受限根的 ACL 是站內信任來源。啟用檔連結同輪工作站交接的確切位元組。</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private (ProbeRequest Request, DateTimeOffset AuthorityExpiresUtc) ReadRequest(string receipts)
    {
        var pool = (SecurityIdentifier)new NTAccount(@"IIS APPPOOL\GoodShepherd2Test").Translate(typeof(SecurityIdentifier));
        RequireAcl(new DirectoryInfo(Root), pool, writable: false);
        RequireAcl(new DirectoryInfo(receipts), pool, writable: true);
        var enable = Path.Combine(Root, "enable.json");
        RequireAcl(new FileInfo(enable), pool, writable: false);
        RequireAcl(new FileInfo(Path.Combine(Root, "g201.json")), pool, writable: false);
        var authority = Path.Combine(Root, "authority.json");
        RequireAcl(new FileInfo(authority), pool, writable: false);
        var now = clock.GetUtcNow();
        var request = ParseRequest(ReadLimited(enable), now);
        return (request, ValidateAuthority(ReadLimited(authority), request, now));
    }

    /// <summary>只有系統、系統管理員及固定集區可存取。集區只可在回執目錄寫入。</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void RequireAcl(FileSystemInfo path, SecurityIdentifier pool, bool writable)
    {
        T01MenuPermissionProbe.RequireOrdinaryPath(path.FullName);
        var acl = path is DirectoryInfo directory ? (FileSystemSecurity)directory.GetAccessControl() : ((FileInfo)path).GetAccessControl();
        if (acl.GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier owner ||
            !owner.IsWellKnown(WellKnownSidType.LocalSystemSid) && !owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid))
            throw Rejected();
        var poolAccess = false;
        foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            var sid = (SecurityIdentifier)rule.IdentityReference;
            if (rule.AccessControlType != AccessControlType.Allow)
                throw Rejected();
            if (sid.IsWellKnown(WellKnownSidType.LocalSystemSid) || sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid))
                continue;
            var allowed = (writable ? FileSystemRights.Modify : FileSystemRights.ReadAndExecute) | FileSystemRights.Synchronize;
            if (!sid.Equals(pool) || (rule.FileSystemRights & ~allowed) != 0)
                throw Rejected();
            poolAccess = true;
        }
        if (!poolAccess)
            throw Rejected();
    }

    /// <summary>嚴格解析當輪識別與 UTC 時間；控制檔沒有自選教會、外部端點或查詢。</summary>
    internal static ProbeRequest ParseRequest(ReadOnlyMemory<byte> bytes, DateTimeOffset now)
    {
        if (bytes.Length is < 2 or > 1024)
            throw Rejected();
        using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 2 });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 4 ||
            !root.TryGetProperty("OperationId", out var operation) || operation.ValueKind != JsonValueKind.String ||
            !operation.TryGetGuid(out var operationId) || operationId == Guid.Empty ||
            !root.TryGetProperty("ChannelId", out var channel) || channel.ValueKind != JsonValueKind.String ||
            !channel.TryGetGuid(out var channelId) || channelId == Guid.Empty ||
            !root.TryGetProperty("ExpiresUtc", out var expires) || expires.ValueKind != JsonValueKind.String ||
            !expires.TryGetDateTimeOffset(out var expiry) || expiry.Offset != TimeSpan.Zero ||
            expiry < now.AddMinutes(15) || expiry > now.AddMinutes(30) ||
            !root.TryGetProperty("AuthoritySha256", out var digest) || digest.ValueKind != JsonValueKind.String ||
            digest.GetString() is not { Length: 64 } hash ||
            !hash.All(static value => value is >= '0' and <= '9' or >= 'A' and <= 'F'))
            throw Rejected();
        return new ProbeRequest(operationId, channelId, expiry, hash);
    }

    /// <summary>
    /// 以原授權啟用檔核對同輪工作站交接、固定取鎖順序與期限。
    /// 收據由持鎖作業經原受限管道交付，實際持有把手及反序歸還由工作站維運作業負責。
    /// </summary>
    internal static DateTimeOffset ValidateAuthority(ReadOnlyMemory<byte> bytes, ProbeRequest request, DateTimeOffset now)
    {
        if (bytes.Length is < 2 or > 1024 ||
            Convert.ToHexString(SHA256.HashData(bytes.Span)) != request.AuthoritySha256)
            throw Rejected();

        using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 3 });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 5 ||
            !root.TryGetProperty("OperationId", out var operation) || operation.ValueKind != JsonValueKind.String ||
            !operation.TryGetGuid(out var operationId) || operationId != request.OperationId ||
            !root.TryGetProperty("Machine", out var machine) || machine.ValueKind != JsonValueKind.String ||
            !machine.ValueEquals(AuthorityMachine) ||
            !root.TryGetProperty("StartedUtc", out var start) || start.ValueKind != JsonValueKind.String ||
            !start.TryGetDateTimeOffset(out var started) || started.Offset != TimeSpan.Zero || started > now ||
            !root.TryGetProperty("ExpiresUtc", out var expires) || expires.ValueKind != JsonValueKind.String ||
            !expires.TryGetDateTimeOffset(out var expiry) || expiry.Offset != TimeSpan.Zero || expiry <= now ||
            expiry > request.ExpiresUtc || expiry - started > TimeSpan.FromMinutes(15) ||
            !root.TryGetProperty("Locks", out var locks) || locks.ValueKind != JsonValueKind.Array ||
            locks.GetArrayLength() != AuthorityLocks.Length)
            throw Rejected();

        for (var index = 0; index < AuthorityLocks.Length; index++)
        {
            if (locks[index].ValueKind != JsonValueKind.String || !locks[index].ValueEquals(AuthorityLocks[index]))
                throw Rejected();
        }

        return expiry;
    }

    /// <summary>只接受線 C 核對過的原始 F12 清冊，正式帳戶 ID 限同一次來源。</summary>
    private static Guid ReadChurch(byte[] bytes)
    {
        if (Convert.ToHexString(SHA256.HashData(bytes)) != ManifestHash)
            throw Rejected();
        using var manifest = JsonDocument.Parse(bytes);
        var account = manifest.RootElement.GetProperty("records").EnumerateArray()
            .Single(row => row.GetProperty("entity").GetString() == "account");
        return account.GetProperty("id").GetGuid();
    }

    /// <summary>使用只讀分享排除覆寫，輸入檔只在解析期間短暫存在記憶體。</summary>
    private static byte[] ReadLimited(string path)
    {
        T01MenuPermissionProbe.RequireOrdinaryPath(path);
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length is < 2 or > 8192)
            throw Rejected();
        var bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        return bytes;
    }

    /// <summary>以獨占建立、同步落盤保存固定回執。既有領取與完成檔禁止覆寫。</summary>
    private static void WriteNew<T>(string directory, string name, T value)
    {
        var path = Path.Combine(directory, name);
        T01MenuPermissionProbe.RequireOrdinaryPath(path);
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(file, value);
        file.Flush(flushToDisk: true);
    }

    /// <summary>所有輸入守門故障用固定診斷，避免呈現操作檔、組態或路徑內容。</summary>
    private static InvalidOperationException Rejected() => new("CX-007 site probe authorization or scope did not match.");

    /// <summary>已核對格式及期限的當輪識別，D365 仍須重驗正式 Channel。</summary>
    internal readonly record struct ProbeRequest(Guid OperationId, Guid ChannelId, DateTimeOffset ExpiresUtc, string AuthoritySha256);
}
