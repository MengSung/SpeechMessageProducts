/*
檔案整體說明
目的與定位：把 M1 兩支手機的逐步回覆接到固定測試環境的產品操作與清理。
主要功能與流程：核對相依、線 B 已完成或同輪維護承諾、原機器回合、三鎖及測試 LIFF，建立同輪四租戶和兩圖；依手機回覆執行 F12 邀請、雙教會與反例、whoami、兩次審核讀回及雙公司發送。已驗附屬紀錄先移除，最後 F12 精確清理並讀回原基線。
使用邊界與維護：固定兩測試組織及核定 Channel。回覆不是資料授權；每步的正式範圍由原清冊與獨立讀回決定。沒有可轉交的卡片或憑據；手機回合只持有自己的私密 QR 與使用者 ACL 內短碼，最後回收；報告只含分域摘要。中斷只清已辨識且無未決附屬寫入的範圍，未知結果保留同輪意圖，外側不得重送或放鎖。
資源與驗證：操作與清理受獨立期限及總期限限制，傳輸、SDK、診斷與小檔讀者由各 scope 排空並確定性釋放。一般測試只驗合成次序與守門，真手機結果須有使用者回覆和實際伺服器的同輪證據。
F11 先驗去重表可讀；第二次確認完成後以同輪核身組織、c001 與 T01 的第一次已接受 D365 發送紀錄核對 SQL 原事件。正式事件鍵只留在本操作記憶體；不匹配不採認但不妨礙已確認附屬資料走原清理。
*/
using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LineMessagingProcessor.Core;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.Xrm.Sdk;
using SpeechMessage.Access;
using SpeechMessage.Approvals;
using SpeechMessage.Assets;
using SpeechMessage.Dynamics.Deployment.Live;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessage.Dynamics.Deployment.TestTenants;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>單一手機回合 owner 的產品接線；不把回合狀態保存到共用欄位。</summary>
internal static class M1PhoneFlow
{
    /// <summary>
    /// 已核定窗口中只執行一輪手機操作。前置、已開始範圍與確認狀態都在原回合，
    /// 任何結果不明時禁止借用其他回合的資料或啟動新回合。
    /// </summary>
    internal static async Task RunAsync(string evidenceRoot, Guid run, Guid machineRun, M1MachineEnvironment environment,
        ExceptionDiagnostics diagnostics, F5PushLiveLockLease window, M1PhoneGate.FreezeApproval freeze,
        CancellationToken phone, CancellationToken overall, bool continuation = false)
    {
        var repository = DeploymentCli.FindRepositoryRoot();
        var artifactRoot = Path.Combine(repository, "artifacts");
        window.RequireActiveM1();
        if (M1PhoneGate.RequireReady(repository, machineRun, run, freeze.Sha, freeze.IsCompletedLane) != freeze) throw Rejected();
        var handoff = new M1PhoneHandoff(evidenceRoot, run, continuation);
        if (continuation) M1PhoneContinuation.RecordAdoption(evidenceRoot, run, machineRun);
        var (app, login) = await VerifyLiffAsync(repository, phone).ConfigureAwait(false);
        var bot = await environment.ShepherdLine.GetBotInfoAsync().ConfigureAwait(false);
        phone.ThrowIfCancellationRequested();
        var basic = bot?.BasicId ?? throw Rejected();
        var shepherdBefore = await M1CleanupBaseline.ReadAsync(environment.Shepherd, environment.ShepherdId,
            environment.ShepherdChannel, environment.Connector, environment.ShepherdLine, phone).ConfigureAwait(false);
        var butlerBefore = await M1CleanupBaseline.ReadAsync(environment.Butler, environment.ButlerId,
            environment.ButlerChannel, environment.Connector, environment.ButlerLine, phone).ConfigureAwait(false);
        var scope = new M1PhoneGate.PhoneReceipt(run, machineRun, environment.ShepherdId, environment.ButlerId);
        _ = SchemaFiles.WriteNew(evidenceRoot, "phone-intent.json", scope);
        using var qr = M1PhoneQr.Create(run);
        TestTenantManifest[]? tenants = null;
        (PublicAsset First, PublicAsset Second)? logos = null;
        M1ShepherdApprovalRun? approval = null;
        DateTimeOffset sentAt = default, firstReplyObservedAt = default;
        // 第一筆原回覆留在既有保護收據，第二次讀回原版本才借用其關聯。
        bool setupStarted = false, logosStarted = false, inviteStarted = false, inviteConfirmed = false;
        bool churchStarted = false, churchConfirmed = false, approvalStarted = false, approvalConfirmed = false;
        bool butlerStarted = false, butlerConfirmed = false;

        await M1PhoneWorkflow.RunAsync(new(Prepare, Invite, SendChurch, GiveWhoAmI, SendApproval,
            ReadFirstApproval, ReadSecondApproval, SendButler, handoff.WaitAsync, Restore), phone, overall,
            continuation ? VerifyContinuationProbe : null).ConfigureAwait(false);
        if (!M1PhoneGate.FreezeStillActive(freeze, TimeProvider.System.GetUtcNow())) throw Rejected();
        _ = SchemaFiles.WriteNew(evidenceRoot, continuation ? "phone-continuation-confirmed.json" : "phone-confirmed.json", scope);

        async Task Prepare(CancellationToken ct)
        {
            window.RequireActiveM1();
            setupStarted = true;
            tenants = await M1TenantSetup.RunF12Async(evidenceRoot, run, shepherdBefore, butlerBefore,
                environment.ShepherdPhone, environment.ButlerPhone, environment.Catalog, environment.Connector,
                environment.Settings, diagnostics, window, ct).ConfigureAwait(false);
            logosStarted = true;
            logos = await M1ShepherdLogoRun.PublishLiveAsync(evidenceRoot, run, environment.Shepherd, environment.ShepherdId,
                environment.Connector, window, Tenant(0), Tenant(1), ct).ConfigureAwait(false);
        }

        Task Invite(CancellationToken ct)
        {
            window.RequireActiveM1();
            inviteStarted = true;
            var invitation = M1ShepherdPhoneInvite.Issue(evidenceRoot, artifactRoot, environment.Shepherd, run,
                environment.ShepherdId, environment.Connector, TimeProvider.System, ct);
            inviteConfirmed = true;
            qr.WriteInvite(M1PhoneQr.BuildDestinations(app, login, basic, invitation, Tenant(1).TenantId, run), invitation.Token);
            return Task.CompletedTask;
        }

        async Task SendChurch(CancellationToken ct)
        {
            window.RequireActiveM1();
            churchStarted = true;
            var (first, second) = logos ?? throw Rejected();
            await M1MachineFlow.WithGatewayAsync(environment, diagnostics, window, true,
                (credentials, membership, records, _, token) => M1ShepherdPhonePush.RunAsync(
                    evidenceRoot, artifactRoot, run, environment.Shepherd, environment.ShepherdId, DateTimeOffset.UtcNow,
                    environment.ShepherdPhone, first, second, environment.Connector, credentials, membership, records,
                    environment.Settings["ThreeProducts:Line:T01:ChannelAccessToken"] ?? throw Rejected(), Report, token), ct)
                .ConfigureAwait(false);
            churchConfirmed = true;
        }

        Task GiveWhoAmI(CancellationToken ct)
        {
            window.RequireActiveM1();
            ct.ThrowIfCancellationRequested();
            qr.WriteWhoAmI(app, login, Tenant(1).TenantId);
            return Task.CompletedTask;
        }

        Task VerifyContinuationProbe(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            M1PhoneContinuation.RequireProbe(evidenceRoot, handoff.ReadOffer(M1PhoneWorkflow.Stage.WhoAmIIsolation), Tenant(1).TenantId);
            return Task.CompletedTask;
        }

        async Task SendApproval(CancellationToken ct)
        {
            window.RequireActiveM1();
            approvalStarted = true;
            var card = await M1ShepherdApprovalRun.CreateAsync(evidenceRoot, run, environment.Shepherd, environment.ShepherdId,
                artifactRoot, environment.Connector, diagnostics, ct).ConfigureAwait(false);
            var owners = Tenant(0).Records.Where(entry => entry.EntityLogicalName == "contact").Take(2).ToArray();
            if (owners.Length != 1) throw Rejected();
            var original = M1ShepherdApprovalRun.Load(evidenceRoot, run, environment.ShepherdId, Tenant(0).TenantId, owners[0].Id);
            approval = original;
            using (var before = Lease(ct))
            {
                var previous = new ReadOnlyOrganizationService(before.Service).RetrieveMultiple(original.QueryReplies());
                ct.ThrowIfCancellationRequested();
                original.RecordReplyBaseline(previous);
            }
            var access = new DataverseAccessPolicy(Lease, diagnostics, "GoodShepherd2");
            await using var resolver = new DataverseApprovalService(Lease, access, diagnostics, "GoodShepherd2", environment.ShepherdId);
            await M1MachineFlow.WithGatewayAsync(environment, diagnostics, window, true,
                async (credentials, membership, records, observation, token) =>
                {
                    using var client = new HttpClient(observation, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
                    var gateway = new LinePushGateway("GoodShepherd2", credentials, new LinePushClient(client), membership, records, Report);
                    sentAt = TimeProvider.System.GetUtcNow();
                    await original.SendCardOnceAsync(card, environment.ShepherdPhone, resolver, gateway, observation, token).ConfigureAwait(false);
                }, ct).ConfigureAwait(false);
            using var readDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            using var read = Lease(readDeadline.Token);
            var delivery = new ReadOnlyOrganizationService(read.Service).RetrieveMultiple(original.QueryDelivery());
            readDeadline.Token.ThrowIfCancellationRequested();
            original.RecordDeliveryReadback(delivery);
        }

        Task ReadFirstApproval(CancellationToken ct)
        {
            var original = approval ?? throw Rejected();
            using var read = Lease(ct);
            var service = new ReadOnlyOrganizationService(read.Service);
            var rows = service.RetrieveMultiple(original.QueryEvent());
            var replies = service.RetrieveMultiple(original.QueryReplies());
            ct.ThrowIfCancellationRequested();
            original.RecordFirstApproval(rows);
            original.RecordFirstReply(replies);
            firstReplyObservedAt = TimeProvider.System.GetUtcNow();
            return Task.CompletedTask;
        }

        async Task ReadSecondApproval(CancellationToken ct)
        {
            var original = approval ?? throw Rejected();
            var c001 = Tenant(0);
            if (c001.Code != "c001" || c001.Product != "GoodShepherd2" || environment.ShepherdChannel != "2012804957")
                throw Rejected();
            M1ShepherdApprovalRun.AcceptedReply firstReply;
            using (var read = Lease(ct))
            {
                var service = new ReadOnlyOrganizationService(read.Service);
                var rows = service.RetrieveMultiple(original.QueryEvent());
                var replies = service.RetrieveMultiple(original.QueryReplies());
                ct.ThrowIfCancellationRequested();
                _ = original.PrepareApprovedDelete(rows);
                firstReply = original.RecordSecondReply(replies);
            }
            approvalConfirmed = true;
            var correlationSha256 = await M1PhoneCorrelation.VerifyAsync(environment.Settings, run, environment.ShepherdId,
                c001.TenantId, firstReply, sentAt, firstReplyObservedAt, ct).ConfigureAwait(false);
            _ = SchemaFiles.WriteNew(evidenceRoot, "phone-f11-correlation-confirmed.json",
                new M1PhoneGate.PhoneCorrelationReceipt(scope, correlationSha256));
        }

        async Task SendButler(CancellationToken ct)
        {
            window.RequireActiveM1();
            butlerStarted = true;
            await M1MachineFlow.WithGatewayAsync(environment, diagnostics, window, false,
                async (credentials, membership, records, observation, token) =>
                    _ = await M1GoodButlerGatewayRun.RunAsync(evidenceRoot, artifactRoot, run, environment.Butler,
                        environment.ButlerId, environment.ButlerChannel, environment.ButlerPhone, environment.Connector,
                        credentials, membership, records, observation, Report, token).ConfigureAwait(false), ct).ConfigureAwait(false);
            butlerConfirmed = true;
        }

        async Task Restore(CancellationToken ct)
        {
            window.RequireActiveM1();
            _ = SchemaFiles.WriteNew(evidenceRoot, "phone-cleanup-intent.json", scope);
            // 原附屬證據不明時仍回收私密 QR（外側 owner），但不以刪租戶掩蓋未決發送、Logo 或決定。
            if ((logosStarted && logos is null) || (inviteStarted && !inviteConfirmed) ||
                (churchStarted && !churchConfirmed) || (approvalStarted && !approvalConfirmed) ||
                (butlerStarted && !butlerConfirmed)) throw Rejected();
            if (approvalConfirmed)
                approval!.DeleteConfirmedPhoneRecords(environment.Shepherd, environment.Connector, ct);
            if (churchConfirmed)
                M1ShepherdPhonePush.DeleteRecords(evidenceRoot, artifactRoot, run, environment.Shepherd, environment.ShepherdId,
                    environment.Connector, ct);
            if (butlerConfirmed)
                M1GoodButlerCleanupTransaction.ExecuteStandalone(evidenceRoot, run, environment.Butler, environment.ButlerId,
                    environment.ButlerChannel, Tenant(2).TenantId, Tenant(3).TenantId, environment.Connector, ct);
            if (logos is { } pair)
                await M1ShepherdLogoRun.CleanupLiveAsync(evidenceRoot, run, environment.Shepherd, environment.ShepherdId,
                    environment.Connector, window, Tenant(0), pair.First, Tenant(1), pair.Second, ct).ConfigureAwait(false);
            if (setupStarted)
            {
                if (!M1TenantCleanupBinding.Exists(Path.Combine(evidenceRoot, M1TenantCleanupBinding.Name(evidenceRoot, run))))
                    throw Rejected();
                await M1TenantSetup.CleanupF12Async(evidenceRoot, run, shepherdBefore, butlerBefore, environment.Catalog,
                    environment.Connector, environment.Settings, diagnostics, environment.ShepherdLine, environment.ButlerLine,
                    window, ct).ConfigureAwait(false);
            }
            qr.Dispose();
            _ = SchemaFiles.WriteNew(evidenceRoot, "phone-cleanup-confirmed.json", scope);
        }

        TestTenantManifest Tenant(int index) => tenants is { Length: 4 } ? tenants[index] : throw Rejected();
        void Report(Exception failure, string operation) => _ = diagnostics.Report(failure, operation, notify: false);
        ApprovalLease Lease(CancellationToken ct)
        {
            window.RequireActiveM1();
            return new(M1ShepherdMachinePush.OpenVerified(environment.Connector, environment.Shepherd, environment.ShepherdId, ct));
        }
    }

    /// <summary>只讀版控的公開 LIFF 三鍵及固定測試站 config；不輸出設定、URL 查詢值或網站回應。</summary>
    private static async Task<(string App, string Login)> VerifyLiffAsync(string repository, CancellationToken ct)
    {
        var path = Path.Combine(repository, "SpeechMessageProducts.GoodShepherd2.Web", "appsettings.Development.json");
        SchemaDeploymentCli.EnsureNoLinks(path);
        string app, login;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (stream.Length is <= 0 or > 65536) throw Rejected();
            using var local = await JsonDocument.ParseAsync(stream,
                new JsonDocumentOptions { MaxDepth = 16, AllowDuplicateProperties = false }, ct).ConfigureAwait(false);
            var liff = local.RootElement.GetProperty("Liff");
            app = liff.GetProperty("LiffId").GetString() ?? throw Rejected();
            login = liff.GetProperty("LoginChannelId").GetString() ?? throw Rejected();
            if (liff.GetProperty("MessagingChannelKey").GetString() != "2012804957") throw Rejected();
        }
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        using var client = F7PublicLogoProbe.CreateClient();
        client.MaxResponseContentBufferSize = 4096;
        using var response = await client.GetAsync("https://gs2-test.speechmessage.com.tw/api/liff/config", deadline.Token).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK || response.Headers.Contains("Set-Cookie")) throw Rejected();
        var body = await response.Content.ReadAsByteArrayAsync(deadline.Token).ConfigureAwait(false);
        using var remote = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 3, AllowDuplicateProperties = false });
        if (remote.RootElement.EnumerateObject().Count() != 2 || !remote.RootElement.GetProperty("isDevelopment").GetBoolean() ||
            remote.RootElement.GetProperty("liffId").GetString() != app) throw Rejected();
        return (app, login);
    }

    /// <summary>每次獨立租約由 F8／F9 服務等呼叫結束後歸還，無重用池或跨產品後備。</summary>
    private sealed class ApprovalLease(OrganizationLease owner) : IApprovalDataverseLease, IAccessDataverseLease
    {
        /// <summary>只在本次獨占呼叫期間借出 SDK。</summary>
        public IOrganizationService Service => owner.Service;
        /// <summary>故障時同樣處置；沒有池可退回，因此不額外保留故障狀態。</summary>
        public void MarkFaulted() { }
        /// <summary>由取得租約的唯一產品服務確定性關閉。</summary>
        public void Dispose() => owner.Dispose();
    }

    /// <summary>固定拒絕分類，不帶手機、憑據或未知遠端回應。</summary>
    private static InvalidDataException Rejected() => new("M1 phone scope, evidence or restoration could not be confirmed.");
}
