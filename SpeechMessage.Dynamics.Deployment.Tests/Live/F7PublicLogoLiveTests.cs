/*
檔案整體說明
目的與定位：本檔執行 F7 Step 4b 的 c123 實機測試。流程經 F12 建立租戶，使用共用圖片儲存服務產生公開 Logo，透過固定 VM 檔案入口發布，再從 HTTPS 讀回確認。
主要功能與流程：帳戶 Logo 欄位以條件更新寫入。同一租戶的唯一收件人須經 F5 驗證，實際請求需包含剛確認的 iconUrl，平台狀態與正式發送紀錄均須確認。
使用邊界與維護：操作前須持有 D365、SQL 與 LINE 測試資源鎖。每輪獨占測試組織連線、單次傳輸及本機暫存目錄，敏感值只在呼叫期間使用。記錄已確認身分及階段，未知結果保留清冊，等待核對。
已完成推播時從新租約核對正式發送紀錄、清理該 PNG 及 F12 租戶。發送前確定失敗或 F5 明確拒絕且零傳輸時，按已確認階段回復。結果不明時保留寫前清冊。所有發送、檔案程序和借入資源由外層等待、釋放，測試輸出只列公開證據。
*/
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Line.Messaging;
using LineMessagingProcessor.Core;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SpeechMessage.Assets;
using SpeechMessage.Dynamics.Deployment.Schema;
using ToolUtilityNameSpace.Channels;
using ToolUtilityNameSpace.Diagnostics;
using ToolUtilityNameSpace.LineRecipients;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>驗收公開 PNG、F5 收件人與品牌範圍、平台接受及本輪清理。</summary>
public sealed class F7PublicLogoLiveTests(ITestOutputHelper output)
{
    private const string Code = "c123";
    private static readonly Uri AssetsUrl = new("https://gs2-test.speechmessage.com.tw/assets/");

    /// <summary>選取 Live3P／F7 後先持三鎖，在固定測試組織及 T01 完成測試。</summary>
    [Fact]
    [Trait("Category", "Live3P")]
    [Trait("WP", "F7")]
    public async Task C123_PublicPngAndIconPush_ThenCleanup()
    {
        var logRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SpeechMessage", "artifacts", "f7-live", "Logs");
        await using var diagnostics = new ExceptionDiagnostics(logRoot, outputOptions: new(true, false));
        try
        {
            using var locks = BProductLiveLockLease.Acquire("F7");
            var proof = await RunAsync(diagnostics);
            output.WriteLine($"F7 verified PNG 640x640, sha256={proof.Sha256}, LINE status 200, request-id={proof.RequestId}, cleanup confirmed.");
        }
        catch (Exception failure)
        {
            _ = diagnostics.Report(failure, "Live3P.F7", notify: false);
            throw new InvalidOperationException("F7 live round failed (" + failure.GetType().Name + "); retained evidence must be reviewed.");
        }
    }

    /// <summary>完成或保留本輪狀態，再按外部操作與本機資源的所有權依序關閉。</summary>
    private static async Task<(string Sha256, string RequestId)> RunAsync(ExceptionDiagnostics diagnostics)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(6));
        CancellationToken ct = deadline.Token;
        await using var environment = await BProductLiveEnvironment.OpenAsync("F7", Code, diagnostics, ct).ConfigureAwait(false);
        await F7VmLogoBridge.ProbeAsync(environment.Repository, ct).ConfigureAwait(false);
        environment.RequireUnusedTenant(ct);
        Guid run = Guid.NewGuid();
        using var journal = new F7LogoLiveJournal(run);
        var manifest = await environment.CreateTenantAsync("測試F7公開圖示", ct).ConfigureAwait(false);
        Guid tenant = manifest.TenantId;
        bool publicationAttempted = false;
        bool published = false;
        bool logoUpdateAttempted = false;
        bool logoUpdated = false;
        bool sendAttempted = false;
        Guid? rejectedRecord = null;
        PublicAsset? asset = null;
        try
        {
            journal.BindTenant(tenant);
            // 暫存根只包含公開合成 PNG，產品 store 唯一擁有圖像配置與候選檔案。
            using var fixture = new FixtureDirectory(run);
            asset = await CreateFixtureAsync(fixture.Root, tenant, ct).ConfigureAwait(false);
            string file = F7PublicLogoProbe.RequirePublishedPath(asset, tenant);
            string source = Path.Combine(fixture.Root, BProductLiveEnvironment.Product, tenant.ToString("N"), file);
            journal.BeginPublication(asset);
            publicationAttempted = true;
            await F7VmLogoBridge.PublishAsync(environment.Repository, asset, tenant, source, ct).ConfigureAwait(false);
            published = true;
            using var publicClient = F7PublicLogoProbe.CreateClient();
            await F7PublicLogoProbe.VerifyAsync(publicClient, asset, tenant, ct).ConfigureAwait(false);
            var account = ReadAccount(environment.Control, tenant, ct);
            var update = F7LogoLiveRows.CreateLogoUpdate(account, tenant, asset);
            ct.ThrowIfCancellationRequested();
            logoUpdateAttempted = true;
            if (environment.Control.Execute(update) is not UpdateResponse) throw Rejected();
            F7LogoLiveRows.RequirePublishedAccount(ReadAccount(environment.Control, tenant, ct), tenant, asset);
            logoUpdated = true;
            journal.ConfirmPublication();

            var proof = await SendAsync(environment, tenant, asset, journal, diagnostics, () => sendAttempted = true,
                record => rejectedRecord = record, ct).ConfigureAwait(false);
            using var cleanup = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            CancellationToken cleanupToken = cleanup.Token;
            using var verified = environment.Acquire(cleanupToken);
            journal.BeginCleanup();
            DeleteSendRecord(verified.Service, proof.RecordId, tenant, run, cleanupToken);
            await F7VmLogoBridge.RemoveAsync(environment.Repository, asset, tenant, cleanupToken).ConfigureAwait(false);
            await ConfirmPublicAbsenceAsync(publicClient, asset.Url, cleanupToken).ConfigureAwait(false);
            await environment.CleanupTenantAsync(cleanupToken).ConfigureAwait(false);
            environment.RequireUnusedTenant(cleanupToken, verified.Service);
            journal.ConfirmCleanup();
            return (asset.Sha256, proof.RequestId);
        }
        catch (Exception failure)
        {
            if (F7PublicLogoFailurePolicy.CanCompensate(true, publicationAttempted, published,
                logoUpdateAttempted, logoUpdated, sendAttempted && !rejectedRecord.HasValue))
            {
                try
                {
                    journal.BeginCompensation(rejectedRecord);
                    await CleanupKnownFailureAsync(environment, tenant, run, asset, published, logoUpdated,
                        rejectedRecord.GetValueOrDefault()).ConfigureAwait(false);
                    journal.ConfirmCompensation();
                }
                catch (Exception cleanup)
                {
                    throw new AggregateException(failure, cleanup);
                }
            }
            throw;
        }
    }

    /// <summary>以新的逾時和租約清理由本輪確定完成的步驟，未知發布／寫入／發送不會進入此路徑。</summary>
    private static async Task CleanupKnownFailureAsync(BProductLiveEnvironment environment, Guid tenant, Guid run, PublicAsset? asset,
        bool published, bool logoUpdated, Guid rejectedRecord)
    {
        if ((published || logoUpdated) && asset is null) throw Rejected();
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        CancellationToken ct = deadline.Token;
        if (rejectedRecord != Guid.Empty || logoUpdated)
        {
            using var lease = environment.Acquire(ct);
            if (rejectedRecord != Guid.Empty)
                DeleteSendRecord(lease.Service, rejectedRecord, tenant, run, ct, SendRecordOutcome.Rejected);
            if (logoUpdated)
            {
                var account = ReadAccount(lease.Service, tenant, ct);
                var clear = F7LogoLiveRows.CreateLogoClear(account, tenant, asset ?? throw Rejected());
                ct.ThrowIfCancellationRequested();
                if (lease.Service.Execute(clear) is not UpdateResponse) throw Rejected();
                if (!string.IsNullOrEmpty(ReadAccount(lease.Service, tenant, ct).GetAttributeValue<string>("new_logourl")))
                    throw Rejected();
            }
        }
        if (published)
        {
            PublicAsset owned = asset ?? throw Rejected();
            await F7VmLogoBridge.RemoveAsync(environment.Repository, owned, tenant, ct).ConfigureAwait(false);
            using var client = F7PublicLogoProbe.CreateClient();
            await ConfirmPublicAbsenceAsync(client, owned.Url, ct).ConfigureAwait(false);
        }
        await environment.CleanupTenantAsync(ct).ConfigureAwait(false);
        using var verified = environment.Acquire(ct);
        environment.RequireUnusedTenant(ct, verified.Service);
    }

    /// <summary>使用正式 F5 授權與記錄元件，各自關閉 HTTP、紀錄、收件人及 SDK 租約。</summary>
    private static async Task<(Guid RecordId, string RequestId)> SendAsync(BProductLiveEnvironment environment, Guid tenant,
        PublicAsset asset, F7LogoLiveJournal journal, ExceptionDiagnostics diagnostics, Action start,
        Action<Guid> reject, CancellationToken ct)
    {
        using var lease = environment.Acquire(ct);
        using var membership = new DataverseRecipientMembership(lease.Service, environment.OrganizationId, BProductLiveEnvironment.Product);
        using var records = new DataverseSendRecordStore(lease.Service, environment.OrganizationId, BProductLiveEnvironment.Product);
        var observation = new BLinePushLiveObservation(new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, Credentials = null, MaxConnectionsPerServer = 1,
            ConnectTimeout = TimeSpan.FromSeconds(5), MaxResponseHeadersLength = 16
        }, environment.TestToken);
        using var http = new HttpClient(new F7LogoPushBodyProof(observation, asset.Url)) { Timeout = Timeout.InfiniteTimeSpan };
        var gateway = new LinePushGateway(BProductLiveEnvironment.Product, new ChannelCredentialExecutor(environment.Directory),
            new LinePushClient(http), membership, records, (error, operation) => diagnostics.Report(error, operation, notify: false));
        journal.BeginSend();
        start();
        var sent = await gateway.SendAsync(new PushScope(BProductLiveEnvironment.Product, BProductLiveEnvironment.Channel, tenant, "", null),
            [environment.TestRecipient], [new TextMessage("測試F7公開圖示")], MessageCategory.Transactional,
            journal.CorrelationId, ct).ConfigureAwait(false);
        var observed = observation.Snapshot;
        if (F7PublicLogoFailurePolicy.TryGetRejectedRecord(sent.AcceptedRecipientCount, sent.RequiresReconciliation,
            sent.RejectedReason, sent.Batches, observed.Attempts, out Guid rejected))
        {
            reject(rejected);
            throw Rejected();
        }
        var proof = F9ApprovalLiveEvidence.RequireDelivery(sent.AcceptedRecipientCount, sent.RequiresReconciliation,
            sent.RejectedReason, sent.Batches, observed.Attempts, observed.Status, observed.RequestIds);
        journal.ConfirmSend(proof.RecordId);
        return proof;
    }

    /// <summary>以共用 Store 處理一次合成來源，將輸出路徑與內容雜湊交給外層發布。</summary>
    private static async Task<PublicAsset> CreateFixtureAsync(string root, Guid tenant, CancellationToken ct)
    {
        using var source = new MemoryStream();
        using (var logo = new Image<Rgba32>(257, 143, new Rgba32(29, 100, 150, 255)))
            await logo.SaveAsPngAsync(source, ct).ConfigureAwait(false);
        source.Position = 0;
        await using var store = new FileSystemPublicAssetStore(new AssetOptions(root, AssetsUrl));
        return await store.PutTenantLogoAsync(new AssetScope(BProductLiveEnvironment.Product, tenant), source, ct).ConfigureAwait(false);
    }

    /// <summary>只選取 Logo 寫入與測試範圍需要的正式欄位。</summary>
    private static Entity ReadAccount(IOrganizationService service, Guid id, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var account = service.Retrieve("account", id, new ColumnSet("accountid", "new_tenantcode", "statecode",
            "new_istenant", "new_istesttenant", "new_logourl", "versionnumber"));
        ct.ThrowIfCancellationRequested();
        return account;
    }

    /// <summary>新 SDK 租約驗回精確本輪發送記錄，按版本刪除後讀回零筆。</summary>
    private static void DeleteSendRecord(IOrganizationService service, Guid record, Guid tenant, Guid run, CancellationToken ct,
        SendRecordOutcome expected = SendRecordOutcome.Accepted)
    {
        ct.ThrowIfCancellationRequested();
        var row = service.Retrieve("new_sendrecord", record, new ColumnSet("new_sendrecordid", "new_tenant",
            "new_product", "new_channelkey", "new_correlationid", "new_result", "new_recipientcount", "new_messagecount", "versionnumber"));
        var request = F7LogoLiveRows.CreateSendDelete(row, record, tenant, run, expected);
        ct.ThrowIfCancellationRequested();
        if (service.Execute(request) is not DeleteResponse) throw Rejected();
        var query = new QueryExpression("new_sendrecord") { ColumnSet = new ColumnSet("new_sendrecordid"), TopCount = 2 };
        query.Criteria.AddCondition("new_sendrecordid", ConditionOperator.Equal, record);
        ct.ThrowIfCancellationRequested();
        var result = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (result is null || result.MoreRecords || result.Entities.Count != 0) throw Rejected();
    }

    /// <summary>向同一公開 URI 要求重新驗證，精確核對站台已不再服務本輪圖示。</summary>
    private static async Task ConfirmPublicAbsenceAsync(HttpClient client, Uri asset, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Head, asset);
        request.Headers.CacheControl = new() { NoCache = true, NoStore = true };
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.NotFound || response.RequestMessage?.RequestUri != asset) throw Rejected();
    }

    /// <summary>固定證據分類，沒有租戶資料和原始回應。</summary>
    private static InvalidDataException Rejected() => new("F7 live scope or evidence was not confirmed.");

    /// <summary>唯一暫存目錄 owner，只允許清理自身隨機識別的子目錄。</summary>
    private sealed class FixtureDirectory : IDisposable
    {
        private readonly string parent = Path.GetFullPath(Path.GetTempPath());
        /// <summary>一次合成檔案的專用實體根。</summary>
        internal string Root { get; }
        /// <summary>建立並檢查位於本機暫存根下的新目錄。</summary>
        internal FixtureDirectory(Guid run)
        {
            Root = Path.Combine(parent, "f7-logo-" + run.ToString("N"));
            SchemaDeploymentCli.EnsureNoLinks(Root);
            if (Path.Exists(Root)) throw Rejected();
            System.IO.Directory.CreateDirectory(Root);
        }

        /// <summary>發送與 VM 複製完成後確認路徑，清理本輪合成檔案。</summary>
        public void Dispose()
        {
            SchemaDeploymentCli.EnsureNoLinks(Root);
            if (Path.GetDirectoryName(Root) != Path.TrimEndingDirectorySeparator(parent) ||
                !Path.GetFileName(Root).StartsWith("f7-logo-", StringComparison.Ordinal)) throw Rejected();
            System.IO.Directory.Delete(Root, recursive: true);
        }
    }
}
