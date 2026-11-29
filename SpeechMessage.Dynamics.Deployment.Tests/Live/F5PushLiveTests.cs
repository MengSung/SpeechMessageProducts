/*
檔案整體說明
目的與定位：F5 Step 4b 的實機測試入口，只在指定 Live3P／F5 下依序驗收 c121 推播與 c124 政策拒絕；另有獨立選取的 F5PhonePreflight 唯讀手機好友核對。
主要功能與流程：確認三把鎖、固定測試組織、LINE 回報的 T01 token 歸屬、手機 1 與 SQL 前置。透過 F12 建立本輪租戶，把正式範圍及寫入意圖保存後才執行。
c121 透過正式 F3 目錄與 F5 Gateway 單次推播。c124 先保存旗標並用 CAS 暫改為非測試，要求政策拒絕且 HTTP 嘗試沒有增加。
驗回同一正式發送紀錄後，用當次版本刪除，再還原旗標並委派 F12 清理。每輪清理完成後才進下一輪，不讓同一收件者同時存在於兩個測試租戶。
信任與隔離：只允固定組織及 T01，從本機交接讀指定憑據，不走其他組織、Channel 或共用帳戶目錄。LINE userId、Token、原始回應、訊息均不進日誌。
擁有權與生命週期：本測試唯一擁有三把鎖的借用 handle、User Secrets 快照、短命 HTTP／SQL／SDK、目錄及清冊。同步 SDK 返回後才排空，取消不能讓未知提交被盲目清理。每個聯絡與推播資料僅活於當次 round。獨立唯讀入口只持有交接快照、單一十二秒期限與受控 LINE HTTP client，工作完成後反序關閉，不借用 D365／SQL 或建立發送清冊。
失敗與驗證：唯讀檢查只發布固定結果或故障分類，LINE profile 本文不讀取；即使好友核對成功也仍須另跑正式 F5 驗收。任一結果未知，保留寫前清冊供精確讀回，既不更換發送鍵也不盲刪。外層報告共用安全日誌，測試輸出只顯示計數與 request-id 雜湊。離線測試和測試探索不能代替實機結果。
*/
using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Line.Messaging;
using LineMessagingProcessor.Core;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using PowerPlatform.Dataverse.Client;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessage.Dynamics.Deployment.TestTenants;
using SpeechMessage.Localization;
using ToolUtilityNameSpace.Channels;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Diagnostics;
using ToolUtilityNameSpace.LineRecipients;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>獨立選擇 T01 好友查詢，或在測試組織創建並清理兩個核定代碼。</summary>
public sealed class F5PushLiveTests(ITestOutputHelper output)
{
    private const string Organization = "goodshepherd20";
    private const string Product = F5PushLiveRecordProof.Product;
    private const string Channel = F5PushLiveRecordProof.Channel;
    private const string DeploymentPrefix = "Deployment:Organizations:goodshepherd20:";
    private const string Line = "ThreeProducts:Line:T01:";
    private const string Scheduling = "TestTenants:Products:GoodShepherd2:SchedulingConnectionString";

    /// <summary>
    /// 從當次交接快照只取 T01 設定。以官方身分及手機好友狀態作前置核對，絕不送訊息、
    /// 讀 Webhook 或接觸 D365／SQL。呼叫端需先確認 LINE 資源沒有正在進行其他驗收寫入。
    /// </summary>
    [Fact]
    [Trait("Category", "Live3P")]
    [Trait("WP", "F5PhonePreflight")]
    public async Task ReadOnly_ConfirmsT01TestPhoneFriend()
    {
        var logRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SpeechMessage", "artifacts", "f5-phone-preflight", "Logs");
        await using var diagnostics = new ExceptionDiagnostics(logRoot, outputOptions: new(true, false));
        try
        {
            using var handoff = (ConfigurationRoot)new ConfigurationBuilder()
                .AddUserSecrets("SpeechMessage.ThreeProducts.Handoff", reloadOnChange: false).Build();
            using var client = new HttpClient(NewLineTransport())
            {
                Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 64 * 1024
            };
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            await VerifyHandoffPhoneAsync(client, handoff[Line + "ChannelId"], handoff[Line + "AdminUserId"],
                handoff[Line + "ChannelAccessToken"], deadline.Token);
            output.WriteLine("F5 read-only: T01 token identity verified; test phone profile=200.");
        }
        catch (Exception failure)
        {
            _ = diagnostics.Report(failure, "Live3P.F5PhonePreflight", notify: false);
            var reason = failure is F3T02WebhookProbe.RejectedException rejection ? rejection.Reason : failure.GetType().Name;
            throw new InvalidOperationException("F5 read-only phone preflight failed (" + reason + ").");
        }
    }

    /// <summary>只有兩次正式結果及清理均確認後才發布證據。失敗把真例外交共用安全入口。</summary>
    [Fact]
    [Trait("Category", "Live3P")]
    [Trait("WP", "F5")]
    public async Task C121_PushAccepted_C124_PolicyRejected_AndBothCleaned()
    {
        var logRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SpeechMessage", "artifacts", "f5-live", "Logs");
        await using var diagnostics = new ExceptionDiagnostics(logRoot, outputOptions: new(true, false));
        try
        {
            using var locks = F5PushLiveLockLease.Acquire();
            var hash = await RunAsync(diagnostics);
            output.WriteLine("F5 verified: c121 status=200 sendRecord=1; c124 HTTP=0 rejectionRecord=1; cleanup=confirmed; request-id-sha256=" + hash);
        }
        catch (Exception failure)
        {
            _ = diagnostics.Report(failure, "Live3P.F5", notify: false);
            throw new InvalidOperationException("F5 live round failed (" + failure.GetType().Name + "); retained evidence must be reviewed.");
        }
    }

    /// <summary>先完成所有身分及外部前置，再配發。短命資源以逆序釋放，未完成回合不重送也不刪未知資料。</summary>
    private static async Task<string> RunAsync(ExceptionDiagnostics diagnostics)
    {
        var repository = DeploymentCli.FindRepositoryRoot();
        var artifactRoot = Path.Combine(repository, "artifacts");
        var catalog = OrganizationCatalog.Load(repository);
        var target = catalog.GetTest(Organization);
        if (target.Name != Organization || target.Kind != "test" || string.IsNullOrWhiteSpace(target.Host)) throw Rejected();

        using var deployment = (ConfigurationRoot)DeploymentConfiguration.Create(typeof(OrganizationCatalog).Assembly);
        using var handoff = (ConfigurationRoot)new ConfigurationBuilder().AddUserSecrets("SpeechMessage.ThreeProducts.Handoff", reloadOnChange: false).Build();
        using var host = (ConfigurationRoot)new ConfigurationBuilder().AddUserSecrets("SpeechMessage.GoodShepherd2.Web", reloadOnChange: false).Build();
        if (!Guid.TryParseExact(host["Channels:OrganizationId"], "D", out var organizationId) || organizationId == Guid.Empty ||
            handoff[Line + "ChannelId"] != Channel) throw Rejected();
        var recipient = Required(handoff, Line + "AdminUserId");
        if (recipient.Length != 33 || recipient[0] != 'U' || !recipient.Skip(1).All(char.IsAsciiHexDigitLower)) throw Rejected();
        var token = Required(handoff, Line + "ChannelAccessToken");
        _ = new LineChannelCredential(token);
        var scheduling = deployment[Scheduling] ?? Required(handoff, Scheduling);
        _ = TestTenantCli.CreateSchedulingOptions(Product, organizationId, scheduling);
        var url = Required(deployment, DeploymentPrefix + "OrganizationUrl");
        if (!Uri.TryCreate(url, UriKind.Absolute, out var address) || !address.IsWellFormedOriginalString() ||
            address.UserInfo.Length != 0 || address.Query.Length != 0 || address.Fragment.Length != 0) throw Rejected();
        using var settings = (ConfigurationRoot)new ConfigurationBuilder().AddInMemoryCollection(
        [
            new(DeploymentPrefix + "OrganizationUrl", url), new(DeploymentPrefix + "Username", Required(deployment, DeploymentPrefix + "Username")),
            new(DeploymentPrefix + "Password", Required(deployment, DeploymentPrefix + "Password")), new(Line + "ChannelId", Channel),
            new(Line + "ChannelAccessToken", token), new(Scheduling, scheduling)
        ]).Build();
        var source = new UserSecretsOrganizationConnector(settings, static (uri, user, password) =>
            new OnPremiseClient(uri, user, password) { Timeout = TimeSpan.FromSeconds(30) }, catalog);
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(8));
        var ct = deadline.Token;
        var connector = new VerifiedConnector(source, target, organizationId, ct);
        using var control = connector.Connect(Organization);
        using var membership = new DataverseRecipientMembership(control.Service, organizationId, Product);
        using var records = new DataverseSendRecordStore(control.Service, organizationId, Product);
        var channelDiagnostics = new CommonChannelDiagnostics(diagnostics);
        var channelSource = new DataverseChannelDirectorySource(Product, organizationId,
            leaseToken => new ExclusiveLease(connector.WithToken(leaseToken).Connect(Organization)), channelDiagnostics);
        var encoded = Required(host, "LineChannels:TokenKey");
        var key = Convert.FromBase64String(encoded);
        DataverseChannelDirectory directory;
        try
        {
            if (key.Length != 64 || Convert.ToBase64String(key) != encoded) throw Rejected();
            directory = new DataverseChannelDirectory(Product, organizationId, channelSource, key, new ChurchClock(), channelDiagnostics);
        }
        finally { CryptographicOperations.ZeroMemory(key); }
        await using var directoryOwner = directory;
        if (!directory.ConfiguredChannelIds.Contains(Channel, StringComparer.Ordinal)) throw Rejected();
        await VerifySqlAndPhoneAsync(scheduling, recipient, token, ct);
        RequireNoTenant(control.Service, artifactRoot, "c121", ct);
        RequireNoTenant(control.Service, artifactRoot, "c124", ct);

        using var observation = new BLinePushLiveObservation(NewLineTransport(), token);
        using var http = new HttpClient(observation, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
        var gateway = new LinePushGateway(Product, new ChannelCredentialExecutor(directory), new LinePushClient(http), membership, records,
            (failure, operation) => diagnostics.Report(failure, operation, notify: false));
        var run = Guid.NewGuid();
        var marker = run.ToString("N");
        using var journal = F5PushLiveJournal.Create(run);
        var receiptHash = "";

        async Task ExecuteTenantAsync(string code, bool accepted)
        {
            // 第一次可能寫入以前兩份清冊都要先存在：外層保存意圖，F12 保存固定正式 ID。
            journal.RecordAction(code, F5LiveAction.CreateStarted);
            await TenantCliAsync(["test-tenant", "create", "--org", Organization, "--product", Product, "--code", code,
                "--name", "測試F5-" + marker + "-" + code, "--expect-channel", Channel, "--admin", recipient],
                catalog, connector, settings, diagnostics, ct);
            var manifest = TestTenantManifest.Load(artifactRoot, Organization, code);
            if (manifest.Product != Product || manifest.CreationOutcome != TestTenantCreationOutcome.Confirmed ||
                manifest.Records.Count(row => row.EntityLogicalName == "contact") != 1 ||
                new TestTenantService(control.Service, Organization, Product, artifactRoot).ReadChannelKey(code, ct) != Channel) throw Rejected();

            var scope = journal.BindTenant(code, manifest.TenantId, Channel);
            if (!accepted)
            {
                _ = F5PushLiveTenantFlag.SetFlag(control.Service, organizationId, scope.TenantId, code, marker, true, false, journal.SaveFlag, ct);
                journal.RecordAction(code, F5LiveAction.FlagReadBack);
            }

            var before = observation.Snapshot;
            journal.RecordAction(code, F5LiveAction.SendStarted);
            var result = await gateway.SendAsync(new PushScope(Product, Channel, scope.TenantId, "", null), [recipient],
                [new TextMessage("三大產品共通層 F5 測試")], MessageCategory.Transactional, scope.CorrelationId, ct);
            var after = observation.Snapshot;
            var expectedReason = accepted ? PushRejectedReason.None : PushRejectedReason.NonTestTenant;
            if (result.RequiresReconciliation || result.RejectedReason != expectedReason ||
                result.AcceptedRecipientCount != (accepted ? 1 : 0) || result.Batches.Count != 1 ||
                after.Attempts - before.Attempts != (accepted ? 1 : 0)) throw Rejected();
            if (accepted)
            {
                if (after.Status != (int)HttpStatusCode.OK || after.RequestIds.Count != 1) throw Rejected();
                receiptHash = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(after.RequestIds[0])));
            }

            // 使用獨立身分驗證租約及同批次的精確讀回。CAS 清理只消費讀回已證實的終態與版本。
            var summary = result.Batches[0];
            using var cleanup = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            var cleanupToken = cleanup.Token;
            var cleanupConnector = connector.WithToken(cleanupToken);
            using var readback = cleanupConnector.Connect(Organization);
            var row = ReadBatch(readback.Service, scope.BatchKey, cleanupToken) ?? throw Rejected();
            var delete = F5PushLiveRecordProof.CreateDelete(scope, summary, row);
            journal.ConfirmSend(code, summary);
            journal.RecordAction(code, F5LiveAction.CleanupStarted);
            if (!accepted)
            {
                _ = F5PushLiveTenantFlag.SetFlag(readback.Service, organizationId, scope.TenantId, code, marker,
                    false, true, journal.SaveFlag, cleanupToken);
                journal.RecordAction(code, F5LiveAction.FlagReadBack);
            }
            cleanupToken.ThrowIfCancellationRequested();
            if (readback.Service.Execute(delete) is not DeleteResponse || ReadBatch(readback.Service, scope.BatchKey, cleanupToken) is not null)
                throw Rejected();

            await TenantCliAsync(["test-tenant", "cleanup", "--org", Organization, "--code", code],
                catalog, cleanupConnector, settings, diagnostics, cleanupToken);
            RequireNoTenant(readback.Service, artifactRoot, code, cleanupToken);
            journal.RecordAction(code, F5LiveAction.CleanupComplete);
        }

        await ExecuteTenantAsync("c121", accepted: true);
        await ExecuteTenantAsync("c124", accepted: false);
        return receiptHash;
    }

    /// <summary>查核絕對核定 SQL 連線與手機 1 的 LINE 會員身分，只觀察狀態，不讀取回應本文。</summary>
    private static async Task VerifySqlAndPhoneAsync(string scheduling, string recipient, string token, CancellationToken ct)
    {
        var builder = new SqlConnectionStringBuilder(scheduling) { Pooling = false, ConnectTimeout = 5 };
        await using (var sql = new SqlConnection(builder.ConnectionString))
        {
            await sql.OpenAsync(ct);
            await using var select = sql.CreateCommand();
            select.CommandText = "SELECT 1";
            select.CommandTimeout = 5;
            if (await select.ExecuteScalarAsync(ct) is not 1) throw Rejected();
        }
        using var http = new HttpClient(NewLineTransport())
        {
            Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 64 * 1024
        };
        await VerifyPhoneAsync(http, recipient, token, ct);
    }

    /// <summary>
    /// 交接資料必須符合核定 T01 與單一有界使用者 ID 形狀，符合才走共用的 LINE 身分驗證及 profile 查詢。
    /// 驗證失敗時不送後續請求，也不保存交接值。
    /// </summary>
    internal static Task VerifyHandoffPhoneAsync(HttpClient client, string? channel, string? recipient, string? token,
        CancellationToken ct)
    {
        if (channel != Channel || recipient is not { Length: 33 } || recipient[0] != 'U' ||
            !recipient.Skip(1).All(char.IsAsciiHexDigitLower) || string.IsNullOrWhiteSpace(token) || token.Length > 2048)
            throw Rejected();
        return VerifyPhoneAsync(client, recipient, token, ct);
    }

    /// <summary>向 LINE 驗證交接 token 歸屬 T01，再以同一 token 查固定手機。借用 caller 的短命傳輸，不留原始回應。</summary>
    internal static async Task VerifyPhoneAsync(HttpClient http, string recipient, string token, CancellationToken ct)
    {
        await F3T02WebhookProbe.RequireGoodShepherdTestTokenAsync(http, Channel, token, ct);
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.line.me/v2/bot/profile/" + recipient);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode != HttpStatusCode.OK) throw Rejected();
    }

    /// <summary>只在本輪使用的短命傳輸，不轉址、不帶共用 Cookie 或 OS 憑據。</summary>
    private static SocketsHttpHandler NewLineTransport() => new()
    {
        AllowAutoRedirect = false, UseCookies = false, Credentials = null, MaxConnectionsPerServer = 1,
        ConnectTimeout = TimeSpan.FromSeconds(5), MaxResponseHeadersLength = 16
    };

    /// <summary>以 canonical 唯一鍵限取兩筆，重複、分頁或 SDK 未回完整都須停下，不臆測哪列該刪。</summary>
    private static Entity? ReadBatch(IOrganizationService service, string key, CancellationToken ct)
    {
        var query = new QueryExpression(F5PushLiveRecordProof.EntityName) { ColumnSet = F5PushLiveRecordProof.Columns(), TopCount = 2 };
        query.Criteria.AddCondition("new_batchkey", ConditionOperator.Equal, key);
        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is null || rows.MoreRecords || rows.Entities.Count > 1) throw Rejected();
        return rows.Entities.SingleOrDefault();
    }

    /// <summary>使用固定代碼核對原 F12 清冊與 D365 記錄均無殘留，路徑或權限故障不視為查無。</summary>
    private static void RequireNoTenant(IOrganizationService service, string artifactRoot, string code, CancellationToken ct)
    {
        var path = Path.Combine(artifactRoot, "test-tenants", code + ".json");
        SchemaDeploymentCli.EnsureNoLinks(path);
        try { _ = File.GetAttributes(path); throw Rejected(); }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }

        var query = new QueryExpression("account") { ColumnSet = new ColumnSet("accountid"), TopCount = 2 };
        query.Criteria.AddCondition("new_tenantcode", ConditionOperator.Equal, code);
        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is null || rows.MoreRecords || rows.Entities.Count != 0) throw Rejected();
    }

    /// <summary>沿用 F12 的正式清冊、寫鎖和讀回；所有操作完成才歸還，非零不盲目重試。</summary>
    private static async Task TenantCliAsync(string[] args, OrganizationCatalog catalog, IOrganizationConnector connector,
        IConfiguration settings, ExceptionDiagnostics diagnostics, CancellationToken ct)
    {
        if (await TestTenantCli.RunAsync(args, catalog, connector, TextWriter.Null, settings,
            failure => diagnostics.Report(failure, "Live3P.F5.Tenant", notify: false), null, diagnostics, ct) != 0) throw Rejected();
    }

    /// <summary>只讀指定有界設定；不把原值加入錯誤或證據。</summary>
    private static string Required(ConfigurationRoot root, string key) =>
        root[key] is { Length: >= 1 and <= 8192 } value && !string.IsNullOrWhiteSpace(value) ? value : throw Rejected();

    /// <summary>固定訊息只分類實機失敗，不暴露供應商內容、端點或識別。</summary>
    private static InvalidDataException Rejected() => new("F5 live scope or evidence was not confirmed.");

    /// <summary>每次借用都重新查正式身分。組態由外層擁有，錯組織不建立連線。</summary>
    private sealed class VerifiedConnector(UserSecretsOrganizationConnector source, OrganizationDefinition target,
        Guid organizationId, CancellationToken ct) : IOrganizationConnector
    {
        /// <summary>清理或目錄使用各自截止時間，沒有共用可變 token 欄。</summary>
        internal VerifiedConnector WithToken(CancellationToken token) => new(source, target, organizationId, token);

        /// <summary>只發布已核對名稱及固定 GUID 的租約，任何部分失敗都釋放 SDK，保留主要例外。</summary>
        public OrganizationLease Connect(string organization)
        {
            if (organization != Organization) throw Rejected();
            ct.ThrowIfCancellationRequested();
            var lease = source.Connect(Organization);
            try
            {
                ProductionGuard.VerifyServer(lease.Service, target, ct);
                if (lease.Service.Execute(new WhoAmIRequest()) is not WhoAmIResponse identity || identity.OrganizationId != organizationId) throw Rejected();
                ct.ThrowIfCancellationRequested();
                return lease;
            }
            catch (Exception failure)
            {
                try { lease.Dispose(); }
                catch (Exception cleanup) { throw new AggregateException(failure, cleanup); }
                throw;
            }
        }
    }

    /// <summary>F3 目錄借用本輪的獨占 SDK，不把使用後的連線退回任何共用池。</summary>
    private sealed class ExclusiveLease(OrganizationLease owner) : IClientLease
    {
        /// <summary>只在 owner 尚存時借用，執行完畢由目錄退回。</summary>
        public IOrganizationService Service => owner.Service;
        /// <summary>租約沒有可再租用的池，Dispose 都會關閉連線。</summary>
        public void MarkFaulted() { }
        /// <summary>由呼叫端等待 SDK 返回，然後釋放底層 owner。</summary>
        public void Dispose() => owner.Dispose();
    }
}
