/*
檔案整體說明
目的與定位：F9 Step 4b 的唯一 Live3P 入口，執行指定 goodshepherd20／c122 兩次並行決定及第二張卡片的 T01 推播，手機畫面另由 M1 驗收。
主要功能與流程：依序持D365／SQL／LINE三鎖，再驗精確組織、測試Channel、清理組態與發布能力。由F12建立本輪租戶，F8即時核對角色、F9使用真CAS、F5重驗收件人及保存批次；只發布單次HTTP200及安全識別。
使用邊界與維護：認證僅讀固定User Secrets，不回顯，所有SDK、HTTP、SQL及臨時token只在當次執行存續；無正式環境、替代Channel、跳過F5或盲目重送。同步SDK合作逾時後仍須返回，等待兩操作真正完成才釋放資源。
失敗與驗證：先flush只含本輪穩定識別的清冊，再作遠端變更；不確定結果保留復原證據，不自動重跑、接手或刪資料。成功時獨立新SDK驗所有權與三列版本，原子條件刪除並讀回零列，再執行F12及驗證租戶清理。真正失敗交共用安全日誌、測試輸出只保留例外型別，不輸出任何秘密。
*/
using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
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
using SpeechMessage.Access;
using SpeechMessage.Approvals;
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

/// <summary>測試程式擁有所有借用資源，單一已驗證回合才能建立或清理自己的c122。</summary>
public sealed class F9ApprovalLiveTests(ITestOutputHelper output)
{
    private const string Organization = "goodshepherd20";
    private const string Product = "GoodShepherd2";
    private const string Code = "c122";
    private const string Channel = "2012804957";
    private const string Feature = "f9_live_approvals";
    private const string Scheduling = "TestTenants:Products:GoodShepherd2:SchedulingConnectionString";
    private const string Line = "ThreeProducts:Line:T01:";

    /// <summary>由明確Live3P／F9及三鎖保護的實機回合；缺任何前件直接失敗且不宣稱跳過為通過。</summary>
    [Fact]
    [Trait("Category", "Live3P")]
    [Trait("WP", "F9")]
    public async Task C122_OneConcurrentWinner_SecondCardAccepted_ThenCleanup()
    {
        var logRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SpeechMessage", "artifacts", "f9-live", "Logs");
        await using var diagnostics = new ExceptionDiagnostics(logRoot, outputOptions: new(true, false));
        try
        {
            if (Environment.GetEnvironmentVariable("SPEECHMESSAGE_3P_LIVE_WP") != "F9") throw Rejected();
            using var locks = BProductLiveLockLease.Acquire("F9");
            var evidence = await RunAsync(diagnostics);
            output.WriteLine("F9 verified: applied=1, alreadyDecided=1, status=200, cleanup=confirmed; request-id=" + evidence);
        }
        catch (Exception failure)
        {
            _ = diagnostics.Report(failure, "Live3P.F9", notify: false);
            throw new InvalidOperationException("F9 live round failed (" + failure.GetType().Name + "); retained evidence must be reviewed.");
        }
    }

    /// <summary>組合唯一部署組織與T01，使用獨占產線SDK及F3／F5／F8服務，不建立第二個權威來源。</summary>
    private static async Task<string> RunAsync(ExceptionDiagnostics diagnostics)
    {
        string repo = DeploymentCli.FindRepositoryRoot();
        string artifactRoot = Path.Combine(repo, "artifacts");
        var catalog = OrganizationCatalog.Load(repo);
        var target = catalog.GetTest(Organization);
        if (target.Name != Organization || target.Kind != "test" || string.IsNullOrWhiteSpace(target.Host)) throw Rejected();

        using var deployment = (ConfigurationRoot)DeploymentConfiguration.Create(typeof(OrganizationCatalog).Assembly);
        using var handoff = (ConfigurationRoot)new ConfigurationBuilder().AddUserSecrets("SpeechMessage.ThreeProducts.Handoff", reloadOnChange: false).Build();
        using var host = (ConfigurationRoot)new ConfigurationBuilder().AddUserSecrets("SpeechMessage.GoodShepherd2.Web", reloadOnChange: false).Build();
        if (!Guid.TryParseExact(host["Channels:OrganizationId"], "D", out Guid organizationId) || organizationId == Guid.Empty ||
            handoff[Line + "ChannelId"] != Channel) throw Rejected();
        string admin = Required(handoff, Line + "AdminUserId");
        if (!ValidUser(admin)) throw Rejected();
        string testToken = Required(handoff, Line + "ChannelAccessToken");
        _ = new LineChannelCredential(testToken);
        string secondUser = "U" + Guid.NewGuid().ToString("N");
        if (admin == secondUser) throw Rejected();
        using var input = ProjectConfiguration(deployment, handoff, testToken);
        string schedulingConnection = Required(input, Scheduling);
        _ = TestTenantCli.CreateSchedulingOptions(Product, organizationId, schedulingConnection);
        var connector = new UserSecretsOrganizationConnector(input, static (url, user, password) =>
            new OnPremiseClient(url, user, password) { Timeout = TimeSpan.FromSeconds(30) }, catalog);
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        CancellationToken ct = deadline.Token;
        using var control = Connect(connector, target, organizationId, ct);
        var channelDiagnostics = new CommonChannelDiagnostics(diagnostics);
        var channelSource = new DataverseChannelDirectorySource(Product, organizationId,
            token => Connect(connector, target, organizationId, token), channelDiagnostics);
        byte[] key = Convert.FromBase64String(Required(host, "LineChannels:TokenKey"));
        DataverseChannelDirectory directory;
        try
        {
            if (key.Length != 64 || Convert.ToBase64String(key) != host["LineChannels:TokenKey"]) throw Rejected();
            directory = new DataverseChannelDirectory(Product, organizationId, channelSource, key, new ChurchClock(), channelDiagnostics);
        }
        finally { CryptographicOperations.ZeroMemory(key); }
        await using var directoryOwner = directory;
        if (!directory.ConfiguredChannelIds.Contains(Channel, StringComparer.Ordinal)) throw Rejected();
        // 探測只開單次連線，不讓測試程序的全域 SQL 池留住一次性部署身分。
        var probeConnection = new SqlConnectionStringBuilder(schedulingConnection) { Pooling = false, ConnectTimeout = 5 };
        await using (var sql = new SqlConnection(probeConnection.ConnectionString))
        {
            await sql.OpenAsync(ct).ConfigureAwait(false);
            await using var select = sql.CreateCommand();
            select.CommandText = "SELECT 1";
            select.CommandTimeout = 5;
            if (await select.ExecuteScalarAsync(ct).ConfigureAwait(false) is not 1) throw Rejected();
        }

        var access = new DataverseAccessPolicy(token => Connect(connector, target, organizationId, token), diagnostics, Product);
        await using var approvals = new DataverseApprovalService(token => Connect(connector, target, organizationId, token),
            access, diagnostics, Product, organizationId);
        // 呼叫純唯讀resolver以確認F9已發布的UserOwned、唯一鍵與CAS，不用寫入來試探schema能力。
        if (await approvals.ResolveAsync(Guid.NewGuid(), Channel, admin, ct).ConfigureAwait(false) is not null) throw Rejected();
        using var deliveryLease = Connect(connector, target, organizationId, ct);
        using var membership = new DataverseRecipientMembership(deliveryLease.Service, organizationId, Product);
        using var records = new DataverseSendRecordStore(deliveryLease.Service, organizationId, Product);
        string manifestPath = Path.Combine(artifactRoot, "test-tenants", Code + ".json");
        if (ManifestExists(manifestPath) || TenantCount(control.Service, ct) != 0) throw Rejected();
        using var journal = F9ApprovalLiveJournal.Create(Guid.NewGuid());
        await TenantCli(["test-tenant", "create", "--org", Organization, "--product", Product, "--code", Code,
            "--name", "測試F9審核", "--expect-channel", Channel, "--admin", admin, "--member", secondUser],
            catalog, new VerifiedConnector(connector, target, organizationId, ct), input, diagnostics, ct).ConfigureAwait(false);

        var manifest = TestTenantManifest.Load(artifactRoot, Organization, Code);
        if (manifest.Product != Product || manifest.CreationOutcome != TestTenantCreationOutcome.Confirmed) throw Rejected();
        var tenants = new TestTenantService(control.Service, Organization, Product, artifactRoot);
        if (tenants.ReadChannelKey(Code, ct) != Channel) throw Rejected();
        journal.BindTenant(manifest.TenantId);
        GrantTestRole(control.Service, manifest, ct);
        var first = await approvals.CreateAsync(Request(manifest.TenantId, journal.FirstSubjectId), ct).ConfigureAwait(false);
        journal.ConfirmFirst(first.ApprovalId);
        var actor1 = await approvals.ResolveAsync(first.ApprovalId, Channel, admin, ct).ConfigureAwait(false) ?? throw Rejected();
        var actor2 = await approvals.ResolveAsync(first.ApprovalId, Channel, secondUser, ct).ConfigureAwait(false) ?? throw Rejected();
        if (actor1.TenantId != manifest.TenantId || actor2.TenantId != manifest.TenantId || actor1.ContactId == actor2.ContactId ||
            !manifest.Records.Any(r => r.EntityLogicalName == "contact" && r.Id == actor1.ContactId) ||
            !manifest.Records.Any(r => r.EntityLogicalName == "contact" && r.Id == actor2.ContactId)) throw Rejected();
        await RaceAsync(approvals, first, actor1, actor2, control.Service, ct).ConfigureAwait(false);

        var second = await approvals.CreateAsync(Request(manifest.TenantId, journal.SecondSubjectId), ct).ConfigureAwait(false);
        journal.ConfirmSecond(second.ApprovalId);
        using var observation = new BLinePushLiveObservation(new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, Credentials = null, MaxConnectionsPerServer = 1,
            ConnectTimeout = TimeSpan.FromSeconds(5), MaxResponseHeadersLength = 16
        }, testToken);
        using var http = new HttpClient(observation, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
        var gateway = new LinePushGateway(Product, new ChannelCredentialExecutor(directory), new LinePushClient(http), membership, records,
            (exception, operation) => diagnostics.Report(exception, operation, notify: false));
        journal.MarkSendStarted();
        var sent = await gateway.SendAsync(new PushScope(Product, Channel, manifest.TenantId, "", null), [admin], second.Messages,
            MessageCategory.Transactional, journal.CorrelationId, ct).ConfigureAwait(false);
        var readback = observation.Snapshot;
        var delivery = F9ApprovalLiveEvidence.RequireDelivery(sent.AcceptedRecipientCount, sent.RequiresReconciliation, sent.RejectedReason,
            sent.Batches, readback.Attempts, readback.Status, readback.RequestIds);
        journal.ConfirmDelivery(delivery.RecordId);

        using var cleanup = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        using var verify = Connect(connector, target, organizationId, cleanup.Token);
        var owned = new F9ApprovalLiveCleanup.Identity(manifest.TenantId, first.ApprovalId, second.ApprovalId, delivery.RecordId,
            journal.FirstSubjectId, journal.SecondSubjectId, Channel, journal.CorrelationId);
        journal.MarkCleanupStarted();
        DeleteVerified(verify.Service, owned, cleanup.Token);
        await TenantCli(["test-tenant", "cleanup", "--org", Organization, "--code", Code], catalog,
            new VerifiedConnector(connector, target, organizationId, cleanup.Token), input, diagnostics, cleanup.Token).ConfigureAwait(false);
        if (ManifestExists(manifestPath) || TenantCount(verify.Service, cleanup.Token) != 0) throw Rejected();
        journal.MarkCleanupComplete();
        return delivery.RequestId;
    }

    /// <summary>只安裝本輪member角色的單一F8權限；操作前重驗manifest正式ID、角色代碼與完整租戶，F12按角色清理。</summary>
    private static void GrantTestRole(IOrganizationService service, TestTenantManifest manifest, CancellationToken ct)
    {
        Entity? member = null;
        foreach (var row in manifest.Records.Where(r => r.EntityLogicalName == "new_role"))
        {
            var role = service.Retrieve("new_role", row.Id, new ColumnSet("new_code", "new_tenantid", "statecode"));
            if (role.Id != row.Id || role.LogicalName != "new_role" || role.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
                role.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account" } tenant || tenant.Id != manifest.TenantId)
                throw Rejected();
            if (role.GetAttributeValue<string>("new_code") != "member") continue;
            if (member is not null) throw Rejected();
            member = role;
        }
        if (member is null) throw Rejected();
        ct.ThrowIfCancellationRequested();
        var permission = new Entity("new_rolepermission", Guid.NewGuid())
        {
            ["new_name"] = Feature, ["new_roleid"] = member.ToEntityReference(), ["new_feature"] = Feature,
            ["new_operation"] = new OptionSetValue(100000002), ["new_scope"] = new OptionSetValue(100000002)
        };
        if (service.Create(permission) != permission.Id) throw Rejected();
        ct.ThrowIfCancellationRequested();
    }

    /// <summary>兩個同步SDK工作分別由短命租約執行；全部返回後才可取得真勝者，失敗不連續建立或發第二張卡。</summary>
    private static async Task RaceAsync(DataverseApprovalService service, ApprovalCard card, Actor actor1, Actor actor2,
        IOrganizationService read, CancellationToken ct)
    {
        if (card.Messages.Single() is not FlexMessage { Contents: BubbleContainer bubble } ||
            bubble.Footer.Contents[0] is not ButtonComponent { Action: PostbackTemplateAction action } ||
            !ApprovalPostbackParser.TryParse(action.Data, out var decision)) throw Rejected();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<ApprovalOutcome> Start(Actor actor) => Task.Run(async () =>
        {
            await started.Task.ConfigureAwait(false);
            return await service.DecideAsync(decision, actor, ct).ConfigureAwait(false);
        }, CancellationToken.None);
        var (first, second) = (Start(actor1), Start(actor2));
        started.SetResult();
        var outcomes = await Task.WhenAll(first, second).ConfigureAwait(false);
        Guid winner = outcomes[0].Kind == ApprovalOutcomeKind.Applied ? actor1.ContactId : actor2.ContactId;
        ct.ThrowIfCancellationRequested();
        var record = read.Retrieve("new_approval", card.ApprovalId, new ColumnSet("new_status", "new_decidedby", "new_tenantid"));
        var contact = read.Retrieve("contact", winner, new ColumnSet("fullname", "parentcustomerid"));
        if (record.Id != card.ApprovalId || record.LogicalName != "new_approval" || record.GetAttributeValue<OptionSetValue>("new_status")?.Value != 100000001 ||
            record.GetAttributeValue<EntityReference>("new_decidedby") is not { LogicalName: "contact" } by || by.Id != winner ||
            record.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account" } tenant || tenant.Id != actor1.TenantId ||
            contact.Id != winner || contact.LogicalName != "contact" ||
            contact.GetAttributeValue<EntityReference>("parentcustomerid") is not { LogicalName: "account" } parent || parent.Id != actor1.TenantId)
            throw Rejected();
        ct.ThrowIfCancellationRequested();
        F9ApprovalLiveEvidence.RequireRace(outcomes[0], outcomes[1], contact.GetAttributeValue<string>("fullname") ?? "");
    }

    /// <summary>同一新控制租約先讀回精確三列與測試account，條件交易提交後逐筆確認不存在；不重送未知結果。</summary>
    private static void DeleteVerified(IOrganizationService service, F9ApprovalLiveCleanup.Identity owner, CancellationToken ct)
    {
        var approval = new ColumnSet("new_approvalid", "new_tenantid", "new_type", "new_subjectentity", "new_subjectid", "new_status");
        ct.ThrowIfCancellationRequested();
        var account = service.Retrieve("account", owner.Tenant,
            new ColumnSet("accountid", "statecode", "new_istenant", "new_istesttenant", "new_tenantcode"));
        var first = service.Retrieve("new_approval", owner.First, approval);
        var second = service.Retrieve("new_approval", owner.Second, approval);
        var sent = service.Retrieve("new_sendrecord", owner.Send,
            new ColumnSet("new_sendrecordid", "new_tenant", "new_product", "new_channelkey", "new_correlationid", "new_result"));
        var request = F9ApprovalLiveCleanup.CreateRequest(account, first, second, sent, owner);
        ct.ThrowIfCancellationRequested();
        if (service.Execute(request) is not ExecuteTransactionResponse response || response.Responses.Count != 3 ||
            response.Responses.Any(item => item is not DeleteResponse)) throw Rejected();
        foreach (var delete in request.Requests.Cast<DeleteRequest>())
        {
            ct.ThrowIfCancellationRequested();
            if (Count(service, delete.Target.LogicalName, delete.Target.LogicalName + "id", delete.Target.Id, ct) != 0) throw Rejected();
        }
    }

    /// <summary>只使用固定部署三鍵與T01白名單，不列舉、載入T02、回退正式或輸出值。</summary>
    private static ConfigurationRoot ProjectConfiguration(ConfigurationRoot deployment, ConfigurationRoot handoff, string token)
    {
        const string prefix = "Deployment:Organizations:goodshepherd20:";
        string url = Required(deployment, prefix + "OrganizationUrl");
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !uri.IsWellFormedOriginalString() ||
            uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 || uri.Query.Length != 0) throw Rejected();
        return (ConfigurationRoot)new ConfigurationBuilder().AddInMemoryCollection(
        [
            new(prefix + "OrganizationUrl", url), new(prefix + "Username", Required(deployment, prefix + "Username")),
            new(prefix + "Password", Required(deployment, prefix + "Password")), new(Line + "ChannelId", Channel),
            new(Line + "ChannelAccessToken", token), new(Scheduling, deployment[Scheduling] ?? Required(handoff, Scheduling))
        ]).Build();
    }

    /// <summary>每次開新連線先驗唯讀伺服器名稱與固定組織ID；失敗即銷毀獨占租約，不保留給另一操作。</summary>
    private static ExclusiveLease Connect(UserSecretsOrganizationConnector connector, OrganizationDefinition target, Guid organizationId, CancellationToken ct)
        => new(OpenVerified(connector, target, organizationId, ct));

    /// <summary>共用查證也供F12命令使用；只返回通過名稱與GUID雙重驗證的低層獨占owner。</summary>
    private static OrganizationLease OpenVerified(UserSecretsOrganizationConnector connector, OrganizationDefinition target, Guid organizationId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var lease = connector.Connect(Organization);
        try
        {
            ProductionGuard.VerifyServer(lease.Service, target, ct);
            if (lease.Service.Execute(new WhoAmIRequest()) is not WhoAmIResponse identity || identity.OrganizationId != organizationId) throw Rejected();
            ct.ThrowIfCancellationRequested();
            return lease;
        }
        catch (Exception primary)
        {
            try { lease.Dispose(); }
            catch (Exception cleanup) { throw new AggregateException(primary, cleanup); }
            throw;
        }
    }

    /// <summary>以既有F12 CLI執行固定建立或清理，任何非零或未知結果留證、不自動重送。</summary>
    private static async Task TenantCli(string[] args, OrganizationCatalog catalog, IOrganizationConnector connector, IConfiguration configuration,
        ExceptionDiagnostics diagnostics, CancellationToken ct)
    {
        if (await TestTenantCli.RunAsync(args, catalog, connector, TextWriter.Null, configuration,
            error => diagnostics.Report(error, "Live3P.F9.Tenant", notify: false), null, diagnostics, ct).ConfigureAwait(false) != 0)
            throw Rejected();
    }

    /// <summary>只驗本輪固定租戶代碼，拒絕截斷或重複資料，不使用名稱辨識。</summary>
    private static int TenantCount(IOrganizationService service, CancellationToken ct) => Count(service, "account", "new_tenantcode", Code, ct);
    /// <summary>精確有界查詢，最多兩筆；SDK回應頁次、表型或主鍵不完整不能當作不存在。</summary>
    private static int Count(IOrganizationService service, string entity, string field, object value, CancellationToken ct)
    {
        var query = new QueryExpression(entity) { ColumnSet = new ColumnSet(entity + "id"), TopCount = 2 };
        query.Criteria.AddCondition(field, ConditionOperator.Equal, value);
        ct.ThrowIfCancellationRequested();
        var collection = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (collection is null || collection.MoreRecords || collection.Entities.Count > 1 ||
            collection.Entities.Any(e => e.Id == Guid.Empty || e.LogicalName != entity || e.GetAttributeValue<Guid>(entity + "id") != e.Id)) throw Rejected();
        return collection.Entities.Count;
    }
    /// <summary>單純確認本輪F12檔案存在；ACL或連結錯誤不得當成空租戶。</summary>
    private static bool ManifestExists(string path)
    {
        SchemaDeploymentCli.EnsureNoLinks(path);
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }
    /// <summary>只建合成卡片及權威事件，沒有藉顯示名稱尋找資料。</summary>
    private static ApprovalRequest Request(Guid tenant, Guid subject) => new(F9ApprovalLiveCleanup.EventType, tenant,
        F9ApprovalLiveCleanup.SubjectEntity, subject, "測試審核", [], ["資料不足"], TimeSpan.FromMinutes(5), Feature);
    /// <summary>必要秘密只讀指定鍵、限制大小，拒絕時不回顯原文。</summary>
    private static string Required(ConfigurationRoot configuration, string key) =>
        configuration[key] is { Length: >= 1 and <= 8192 } value && !string.IsNullOrWhiteSpace(value) ? value : throw Rejected();
    /// <summary>收件者只接受T01交接的canonical使用者格式，不保存或輸出。</summary>
    private static bool ValidUser(string value) => value.Length == 33 && value[0] == 'U' && value.Skip(1).All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    /// <summary>固定安全錯誤，實機資訊只由受約束的共用診斷記錄。</summary>
    private static InvalidDataException Rejected() => new("F9 live scope or evidence was not confirmed.");

    /// <summary>F12子命令仍只允固定goodshepherd20，獨立驗證同一GUID；不保存該次SDK或擁有來源組態。</summary>
    private sealed class VerifiedConnector(UserSecretsOrganizationConnector source, OrganizationDefinition target,
        Guid organizationId, CancellationToken caller) : IOrganizationConnector
    {
        /// <summary>只借入本輪期限，所有正常與故障送出的操作由F12自己等待及關閉。</summary>
        public OrganizationLease Connect(string organization)
        {
            if (organization != Organization) throw Rejected();
            return OpenVerified(source, target, organizationId, caller);
        }
    }

    /// <summary>外部命令獨占一個client，沒有池可回用；F3／F8／F9各從工廠取得新的owner。</summary>
    private sealed class ExclusiveLease(OrganizationLease owner) : IClientLease, IAccessDataverseLease, IApprovalDataverseLease
    {
        /// <summary>只借用目前獨占的已驗服務，處置後原owner撤銷參照。</summary>
        public IOrganizationService Service => owner.Service;
        /// <summary>每次最終Dispose都銷毀client，因此故障亦不會流入下一次操作。</summary>
        public void MarkFaulted() { }
        /// <summary>等待SDK操作真實返回後釋放所擁有的連線，不負責外層協調。</summary>
        public void Dispose() => owner.Dispose();
    }
}
