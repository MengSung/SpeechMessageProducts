/*
檔案整體說明
目的與定位：本檔為線 B 的公開測試租戶實機流程取得一次性的固定組織、T01 目錄及清理資料。呼叫端必須在載入任何設定前持有該工作包的三把資源鎖。
主要功能與流程：先核對名稱、固定 GUID、SQL 嚴格憑證與已發布的 F5 資料能力，再允許 F12 建立本輪測試租戶。讀回配發 Channel、正式主鍵與清冊才能移交租戶。
使用邊界與維護：只有一次性實機流程能借用這些資料。各 Dataverse 服務從只允許經驗證測試組織的 connector 取得獨立租約，沒有正式組織、任意 Channel 或共享 Session 路徑。LINE 傳輸另以獨立交接值和固定端點核對。
組態、目錄與控制租約均由單次 scope 擁有，最後按順序排空及釋放。取消合作進行，已發出的同步 SDK 呼叫一定等待完成。失敗保留原始例外交診斷，部分初始化仍關閉已取得資源。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using LineMessagingProcessor.Core;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using PowerPlatform.Dataverse.Client;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessage.Dynamics.Deployment.TestTenants;
using SpeechMessage.Localization;
using ToolUtilityNameSpace.Channels;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Diagnostics;
using ToolUtilityNameSpace.LineRecipients;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>只有本輪驗收擁有的固定測試組織與 T01 資料，不提供產品請求介面。</summary>
internal sealed class BProductLiveEnvironment : IAsyncDisposable
{
    internal const string Product = "GoodShepherd2";
    internal const string Channel = "2012804957";
    private const string Organization = "goodshepherd20";
    private const string Scheduling = "TestTenants:Products:GoodShepherd2:SchedulingConnectionString";
    private const string HandoffPrefix = "ThreeProducts:Line:T01:";
    private const string DeploymentPrefix = "Deployment:Organizations:goodshepherd20:";

    private readonly List<Func<ValueTask>> releases = [];
    private readonly string tenantCode;
    private readonly OrganizationCatalog catalog;
    private readonly VerifiedConnector connector;
    private readonly ConfigurationRoot input;
    private readonly UniqueLease control;
    private readonly ExceptionDiagnostics diagnostics;
    private bool disposed;

    /// <summary>本輪固定核定組織識別，來自部署值且每次連線重驗。</summary>
    internal Guid OrganizationId { get; }
    /// <summary>方案內的受版本管理衍生路徑根。</summary>
    internal string Repository { get; }
    /// <summary>只供精確 F12 清冊路徑及建立、清理驗證。</summary>
    private string ArtifactRoot => Path.Combine(Repository, "artifacts");
    /// <summary>本輪唯一核定 LINE 收件人，方法及診斷不可保留或回顯。</summary>
    internal string TestRecipient { get; }
    /// <summary>與出站 HTTP 當次憑證精確比對，不寫入任何頭部預設或記錄。</summary>
    internal string TestToken { get; }
    /// <summary>依正式 D365 Channel 目錄核驗和解密憑證，擁有順序在全部用戶工作後釋放。</summary>
    internal DataverseChannelDirectory Directory { get; private set; } = null!;
    /// <summary>本輪序列化控制查詢，其他並行 SDK 應各取得獨立租約。</summary>
    internal IOrganizationService Control => control.Service;

    /// <summary>只在前置驗證中使用，呼叫者成功取得環境前不發布任何資源。</summary>
    private BProductLiveEnvironment(string tenantCode, string repository, OrganizationCatalog catalog,
        VerifiedConnector connector, ConfigurationRoot input, UniqueLease control, Guid organizationId,
        string testRecipient, string testToken, ExceptionDiagnostics diagnostics)
    {
        this.tenantCode = tenantCode;
        this.catalog = catalog;
        this.connector = connector;
        this.input = input;
        this.control = control;
        this.diagnostics = diagnostics;
        Repository = repository;
        OrganizationId = organizationId;
        TestRecipient = testRecipient;
        TestToken = testToken;
    }

    /// <summary>只接受計畫核定的 c123，部分成功時照已取得物件逐一釋放，外層保有三把鎖。</summary>
    internal static async Task<BProductLiveEnvironment> OpenAsync(string package, string code, ExceptionDiagnostics diagnostics, CancellationToken ct)
    {
        if (package != "F7" || code != "c123") throw Invalid();
        ct.ThrowIfCancellationRequested();
        string repo = DeploymentCli.FindRepositoryRoot();
        var catalog = OrganizationCatalog.Load(repo);
        var target = catalog.GetTest(Organization);
        if (target.Name != Organization || target.Kind != "test" || string.IsNullOrWhiteSpace(target.Host)) throw Invalid();
        using var deployment = (ConfigurationRoot)DeploymentConfiguration.Create(typeof(OrganizationCatalog).Assembly);
        using var handoff = (ConfigurationRoot)new ConfigurationBuilder().AddUserSecrets("SpeechMessage.ThreeProducts.Handoff", reloadOnChange: false).Build();
        using var host = (ConfigurationRoot)new ConfigurationBuilder().AddUserSecrets("SpeechMessage.GoodShepherd2.Web", reloadOnChange: false).Build();
        if (!Guid.TryParseExact(host["Channels:OrganizationId"], "D", out Guid organizationId) || organizationId == Guid.Empty ||
            handoff[HandoffPrefix + "ChannelId"] != Channel) throw Invalid();
        string recipient = Required(handoff, HandoffPrefix + "AdminUserId");
        if (recipient.Length != 33 || recipient[0] != 'U' || !recipient.Skip(1).All(char.IsAsciiHexDigitLower)) throw Invalid();
        string token = Required(handoff, HandoffPrefix + "ChannelAccessToken");
        _ = new LineChannelCredential(token);
        string scheduling = deployment[Scheduling] ?? Required(handoff, Scheduling);
        _ = TestTenantCli.CreateSchedulingOptions(Product, organizationId, scheduling);
        string url = Required(deployment, DeploymentPrefix + "OrganizationUrl");
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !uri.IsWellFormedOriginalString() || uri.UserInfo.Length != 0) throw Invalid();
        var input = (ConfigurationRoot)new ConfigurationBuilder().AddInMemoryCollection(
        [
            new(DeploymentPrefix + "OrganizationUrl", url), new(DeploymentPrefix + "Username", Required(deployment, DeploymentPrefix + "Username")),
            new(DeploymentPrefix + "Password", Required(deployment, DeploymentPrefix + "Password")), new(HandoffPrefix + "ChannelId", Channel),
            new(HandoffPrefix + "ChannelAccessToken", token), new(Scheduling, scheduling)
        ]).Build();
        var connector = new VerifiedConnector(new UserSecretsOrganizationConnector(input,
            static (address, user, password) => new OnPremiseClient(address, user, password) { Timeout = TimeSpan.FromSeconds(30) }, catalog),
            target, organizationId, ct);
        UniqueLease? control = null;
        BProductLiveEnvironment? prepared = null;
        try
        {
            control = new UniqueLease(connector.Acquire(ct));
            prepared = new(code, repo, catalog, connector, input, control, organizationId, recipient, token, diagnostics);
            prepared.releases.Add(() => { input.Dispose(); return ValueTask.CompletedTask; });
            prepared.releases.Add(() => { control.Dispose(); return ValueTask.CompletedTask; });
            var channelDiagnostics = new CommonChannelDiagnostics(diagnostics);
            var owner = prepared;
            var source = new DataverseChannelDirectorySource(Product, organizationId, owner.Acquire, channelDiagnostics);
            string encoded = Required(host, "LineChannels:TokenKey");
            byte[] key = Convert.FromBase64String(encoded);
            try
            {
                if (key.Length != 64 || Convert.ToBase64String(key) != encoded) throw Invalid();
                owner.Directory = new DataverseChannelDirectory(Product, organizationId, source, key, new ChurchClock(), channelDiagnostics);
                owner.releases.Add(owner.Directory.DisposeAsync);
            }
            finally { CryptographicOperations.ZeroMemory(key); }
            if (!owner.Directory.ConfiguredChannelIds.Contains(Channel, StringComparer.Ordinal)) throw Invalid();
            using var capability = new DataverseSendRecordStore(owner.Control, organizationId, Product);
            await ConfirmSqlAsync(scheduling, ct).ConfigureAwait(false);
            return owner;
        }
        catch (Exception primary)
        {
            try
            {
                if (prepared is not null) await prepared.DisposeAsync().ConfigureAwait(false);
                else
                {
                    try { control?.Dispose(); }
                    finally { input.Dispose(); }
                }
            }
            catch (Exception cleanup) { throw new AggregateException(primary, cleanup); }
            throw;
        }
    }

    /// <summary>先查正式測試租戶記錄與清冊均不存在，任何不完整讀取視為未核驗。</summary>
    internal void RequireUnusedTenant(CancellationToken ct, IOrganizationService? service = null)
    {
        string path = Path.Combine(ArtifactRoot, "test-tenants", tenantCode + ".json");
        SchemaDeploymentCli.EnsureNoLinks(path);
        try { _ = File.GetAttributes(path); throw Invalid(); }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        var query = new QueryExpression("account") { ColumnSet = new ColumnSet("accountid"), TopCount = 2 };
        query.Criteria.AddCondition("new_tenantcode", ConditionOperator.Equal, tenantCode);
        ct.ThrowIfCancellationRequested();
        var result = (service ?? Control).RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (result is null || result.MoreRecords || result.Entities.Count != 0) throw Invalid();
    }

    /// <summary>透過既有 F12 建立回合的唯一租戶，由權威清冊與測試 Channel 配發讀回確認。</summary>
    internal async Task<TestTenantManifest> CreateTenantAsync(string display, CancellationToken ct)
    {
        RequireUnusedTenant(ct);
        await InvokeTenantCliAsync(["test-tenant", "create", "--org", Organization, "--product", Product, "--code", tenantCode,
            "--name", display, "--expect-channel", Channel, "--admin", TestRecipient], ct).ConfigureAwait(false);
        var manifest = TestTenantManifest.Load(ArtifactRoot, Organization, tenantCode);
        var tenants = new TestTenantService(Control, Organization, Product, ArtifactRoot);
        if (manifest.Product != Product || manifest.CreationOutcome != TestTenantCreationOutcome.Confirmed ||
            tenants.ReadChannelKey(tenantCode, ct) != Channel || manifest.Records.Count(row => row.EntityLogicalName == "contact") != 1) throw Invalid();
        return manifest;
    }

    /// <summary>只在外層完成並驗回非 F12 物件清理後使用既有 F12 工具。</summary>
    internal Task CleanupTenantAsync(CancellationToken ct) =>
        InvokeTenantCliAsync(["test-tenant", "cleanup", "--org", Organization, "--code", tenantCode], ct);

    /// <summary>傳送命令只用本次有界 token，SDK 名稱與固定組織 GUID 一律再次核對。</summary>
    private async Task InvokeTenantCliAsync(string[] args, CancellationToken ct)
    {
        var verified = connector.WithToken(ct);
        if (await TestTenantCli.RunAsync(args, catalog, verified, TextWriter.Null, input,
            error => diagnostics.Report(error, "Live3P.F7.Tenant", notify: false), null, diagnostics, ct).ConfigureAwait(false) != 0)
            throw Invalid();
    }

    /// <summary>驗證嚴格 TLS 的單次 SQL 查詢，連線關閉後不得保存於程序連線池。</summary>
    private static async Task ConfirmSqlAsync(string connectionString, CancellationToken ct)
    {
        var candidate = new SqlConnectionStringBuilder(connectionString) { Pooling = false, ConnectTimeout = 5 };
        await using var sql = new SqlConnection(candidate.ConnectionString);
        await sql.OpenAsync(ct).ConfigureAwait(false);
        await using var command = sql.CreateCommand();
        command.CommandText = "SELECT 1";
        command.CommandTimeout = 5;
        if (await command.ExecuteScalarAsync(ct).ConfigureAwait(false) is not 1) throw Invalid();
    }

    /// <summary>借一筆新的獨占租約。每次都先驗安全範圍，操作完成才由使用者釋放。</summary>
    internal IClientLease Acquire(CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        return new UniqueLease(connector.Acquire(ct));
    }

    /// <summary>所有工作均已回到呼叫端後，依目錄、控制租約、組態順序釋放。</summary>
    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        disposed = true;
        List<Exception>? errors = null;
        for (int i = releases.Count - 1; i >= 0; i--)
        {
            try { await releases[i]().ConfigureAwait(false); }
            catch (Exception failure) { (errors ??= []).Add(failure); }
        }
        releases.Clear();
        if (errors is not null) throw new AggregateException(errors);
    }

    /// <summary>只讀單一固定設定鍵，缺值或過大拒絕。</summary>
    private static string Required(ConfigurationRoot source, string key) => source[key] is { Length: >= 1 and <= 8192 } value &&
        !string.IsNullOrWhiteSpace(value) ? value : throw Invalid();
    /// <summary>固定失敗訊息不附任何部署資料。</summary>
    private static InvalidDataException Invalid() => new("F7 live deployment scope is not verified.");

    /// <summary>同一固定測試組織的個別租約，conn owner 不可跨工作保留被借出的服務。</summary>
    private sealed class VerifiedConnector(UserSecretsOrganizationConnector source, OrganizationDefinition target,
        Guid organizationId, CancellationToken ownerToken) : IOrganizationConnector
    {
        /// <summary>清理使用新時限，重建純組態委派以驗證後續連線。</summary>
        internal VerifiedConnector WithToken(CancellationToken token) => new(source, target, organizationId, token);
        /// <summary>供 F12 驗證固定名稱後借用。</summary>
        public OrganizationLease Connect(string organization) => organization == Organization ? Acquire(ownerToken) : throw Invalid();
        /// <summary>組織名稱和正式組織 ID 均在第一次可能執行寫入前讀回。</summary>
        internal OrganizationLease Acquire(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var lease = source.Connect(Organization);
            try
            {
                ProductionGuard.VerifyServer(lease.Service, target, token);
                if (lease.Service.Execute(new WhoAmIRequest()) is not WhoAmIResponse identity || identity.OrganizationId != organizationId) throw Invalid();
                token.ThrowIfCancellationRequested();
                return lease;
            }
            catch (Exception error)
            {
                try { lease.Dispose(); }
                catch (Exception cleanup) { throw new AggregateException(error, cleanup); }
                throw;
            }
        }
    }

    /// <summary>一次性 SDK owner，任何結果都關閉本租約，因此故障的 SDK 也無法流入下次操作。</summary>
    private sealed class UniqueLease(OrganizationLease lease) : IClientLease
    {
        /// <summary>只在本輪借入使用。</summary>
        public IOrganizationService Service => lease.Service;
        /// <summary>本租約從未用於跨操作資源池，故障須照常等返回後 dispose。</summary>
        public void MarkFaulted() { }
        /// <summary>由操作完成方關閉借入的獨占租約。</summary>
        public void Dispose() => lease.Dispose();
    }
}
