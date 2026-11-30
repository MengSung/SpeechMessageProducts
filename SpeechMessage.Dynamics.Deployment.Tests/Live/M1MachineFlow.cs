/*
檔案整體說明
目的與定位：將 M1 核定的測試資源和正式機器預演步驟接成同一輪，不代管手機回覆。
主要功能與流程：依已完成相依、現行三鎖、兩組前置與基線，呼叫原 F12、Logo、兩產品 Gateway、F9 審核。單做機器預演時，以原四清冊及收據精確清理待審單、發送、圖片和租戶，最後驗回兩個基線。不對手機送出審核卡。
使用邊界與維護：呼叫者持核定窗口並擁有外層環境，必須等所有傳輸與 SDK 排空才釋放。每個產品的推播資源由當步獨立持有及反序關閉，不能借用另一產品。卡片只活在記憶體，不記明文、不置入證據。中斷保留既有寫前意圖，交由原步驟精確對帳，不重送租戶或推播。
驗證方式：機器流程只在產品步驟都取得獨立讀回時生成完成收據；離線順序與各模組案例不能代替測試環境寫入或手機驗收。
*/
using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using LineMessagingProcessor.Core;
using LineMessagingProcessor.Core.ChannelPool;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.Xrm.Sdk;
using SpeechMessage.Approvals;
using SpeechMessage.Assets;
using SpeechMessage.Dynamics.Deployment.TestTenants;
using SpeechMessage.Localization;
using ToolUtilityNameSpace.Channels;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.Diagnostics;
using ToolUtilityNameSpace.LineRecipients;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>核定現場的同輪 M1 組合，等待各步完成才發布機器結果。</summary>
internal static class M1MachineFlow
{
    /// <summary>操作專屬狀態只供後續手機窗口和清理使用，卡片保留於本次呼叫者記憶體。</summary>
    internal sealed record Result(M1CleanupBaseline ShepherdBefore, M1CleanupBaseline ButlerBefore,
        TestTenantManifest FirstChurch, TestTenantManifest SecondChurch, TestTenantManifest FirstCompany,
        TestTenantManifest SecondCompany, PublicAsset FirstLogo, PublicAsset SecondLogo, ApprovalCard Card);

    /// <summary>
    /// 機器預演與精確清理須共用同一個核定窗口。只在五步皆獨立確認後開始逐類清理，
    /// 並保留原始意圖供中斷後對帳；不執行手機送卡、手機推播或邀請。
    /// </summary>
    internal static Task RunMachineOnlyAsync(string evidenceRoot, Guid run, M1MachineEnvironment environment,
        ExceptionDiagnostics diagnostics, F5PushLiveLockLease window, CancellationToken preparation, CancellationToken overall) =>
        M1MachineRun.CompleteWithinSeparateCleanupBudgetAsync(
            token => RunAsync(evidenceRoot, run, environment, diagnostics, window, token),
            (result, token) => CleanupMachineOnlyAsync(evidenceRoot, run, environment, diagnostics, window, result, token),
            preparation, overall);

    /// <summary>執行完整預演之後的固定回復鏈，借用外側環境與獨立清理期限；明文卡片不交付、不落檔。</summary>
    private static async Task CleanupMachineOnlyAsync(string evidenceRoot, Guid run, M1MachineEnvironment environment,
        ExceptionDiagnostics diagnostics, F5PushLiveLockLease window, Result result, CancellationToken ct)
    {
        var artifactRoot = Path.Combine(DeploymentCli.FindRepositoryRoot(), "artifacts");
        await M1MachineRun.FinishMachineOnlyAsync(evidenceRoot, run, result.ShepherdBefore, result.ButlerBefore,
            DeleteApproval, DeleteShepherdRecords, DeleteButlerRecords, DeleteLogos, DeleteTenants, ct).ConfigureAwait(false);

        Task DeleteApproval(CancellationToken token)
        {
            window.RequireActiveM1();
            var contacts = result.FirstChurch.Records.Where(record => record.EntityLogicalName == "contact").Take(2).ToArray();
            if (contacts.Length != 1) throw Rejected();
            var original = M1ShepherdApprovalRun.Load(evidenceRoot, run, environment.ShepherdId, result.FirstChurch.TenantId, contacts[0].Id);
            original.DeleteMachinePending(environment.Shepherd, environment.Connector, token);
            return Task.CompletedTask;
        }

        Task DeleteShepherdRecords(CancellationToken token)
        {
            window.RequireActiveM1();
            M1ShepherdMachinePush.DeleteMachineRecords(evidenceRoot, artifactRoot, run, environment.Shepherd,
                environment.ShepherdId, environment.Connector, token);
            return Task.CompletedTask;
        }

        Task DeleteButlerRecords(CancellationToken token)
        {
            window.RequireActiveM1();
            M1GoodButlerCleanupTransaction.ExecuteMachineOnly(evidenceRoot, run, environment.Butler, environment.ButlerId,
                environment.ButlerChannel, result.FirstCompany.TenantId, result.SecondCompany.TenantId, environment.Connector, token);
            return Task.CompletedTask;
        }

        Task DeleteLogos(CancellationToken token) => M1ShepherdLogoRun.CleanupLiveAsync(evidenceRoot, run, environment.Shepherd,
            environment.ShepherdId, environment.Connector, window, result.FirstChurch, result.FirstLogo,
            result.SecondChurch, result.SecondLogo, token);

        Task DeleteTenants(CancellationToken token) => M1TenantSetup.CleanupF12Async(evidenceRoot, run, result.ShepherdBefore,
            result.ButlerBefore, environment.Catalog, environment.Connector, environment.Settings, diagnostics,
            environment.ShepherdLine, environment.ButlerLine, window, token);
    }

    /// <summary>在原始 M1 操作窗口内依序核對整體相依、兩組基線與五個機器步驟。</summary>
    internal static async Task<Result> RunAsync(string evidenceRoot, Guid run, M1MachineEnvironment environment,
        ExceptionDiagnostics diagnostics, F5PushLiveLockLease window, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        window.RequireActiveM1();
        var repository = DeploymentCli.FindRepositoryRoot();
        M1MachineGate.RequireDependencies(repository);
        var artifactRoot = Path.Combine(repository, "artifacts");
        var shepherd = await M1CleanupBaseline.ReadAsync(environment.Shepherd, environment.ShepherdId,
            environment.ShepherdChannel, environment.Connector, environment.ShepherdLine, ct).ConfigureAwait(false);
        var butler = await M1CleanupBaseline.ReadAsync(environment.Butler, environment.ButlerId,
            environment.ButlerChannel, environment.Connector, environment.ButlerLine, ct).ConfigureAwait(false);
        TestTenantManifest[]? tenants = null;
        (PublicAsset First, PublicAsset Second)? logos = null;
        ApprovalCard? card = null;
        await M1MachineRun.ExecuteAsync(evidenceRoot, run, shepherd, butler, Setup, Logos, ShepherdPush, ButlerPush, Approval, ct)
            .ConfigureAwait(false);

        return new(shepherd, butler, Tenant(0), Tenant(1), Tenant(2), Tenant(3), logos!.Value.First, logos.Value.Second,
            card ?? throw Rejected());

        async Task Setup(CancellationToken token)
        {
            tenants = await M1TenantSetup.RunF12Async(evidenceRoot, run, shepherd, butler, environment.ShepherdPhone,
                environment.ButlerPhone, environment.Catalog, environment.Connector, environment.Settings, diagnostics, window, token)
                .ConfigureAwait(false);
        }

        async Task Logos(CancellationToken token)
        {
            logos = await M1ShepherdLogoRun.PublishLiveAsync(evidenceRoot, run, environment.Shepherd, environment.ShepherdId,
                environment.Connector, window, Tenant(0), Tenant(1), token).ConfigureAwait(false);
        }

        Task ShepherdPush(CancellationToken token) => WithGatewayAsync(environment, diagnostics, window, true,
            async (credentials, membership, records, observation, cancellation) =>
            {
                using var http = new HttpClient(observation, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
                var gateway = new LinePushGateway("GoodShepherd2", credentials, new LinePushClient(http), membership, records,
                    (failure, operation) => { _ = diagnostics.Report(failure, operation, notify: false); });
                _ = await M1ShepherdMachinePush.RunAsync(evidenceRoot, artifactRoot, run, environment.Shepherd, environment.ShepherdId,
                    environment.ShepherdPhone, environment.Connector, gateway, observation, cancellation).ConfigureAwait(false);
            }, token);

        Task ButlerPush(CancellationToken token) => WithGatewayAsync(environment, diagnostics, window, false,
            async (credentials, membership, records, observation, cancellation) =>
            {
                _ = await M1GoodButlerGatewayRun.RunAsync(evidenceRoot, artifactRoot, run, environment.Butler, environment.ButlerId,
                    environment.ButlerChannel, environment.ButlerPhone, environment.Connector, credentials, membership, records,
                    observation, (failure, operation) => { _ = diagnostics.Report(failure, operation, notify: false); }, cancellation)
                    .ConfigureAwait(false);
            }, token);

        async Task Approval(CancellationToken token)
        {
            window.RequireActiveM1();
            card = await M1ShepherdApprovalRun.CreateAsync(evidenceRoot, run, environment.Shepherd, environment.ShepherdId,
                artifactRoot, environment.Connector, diagnostics, token).ConfigureAwait(false);
        }

        TestTenantManifest Tenant(int index) => tenants is { Length: 4 } ? tenants[index] : throw Rejected();
    }

    /// <summary>以單次產品控制租約與借用的核定金鑰組裝 F3/F5；呼叫完成即排空目錄及 LINE 觀察器。</summary>
    internal static async Task WithGatewayAsync(M1MachineEnvironment environment, ExceptionDiagnostics diagnostics,
        F5PushLiveLockLease window, bool shepherd,
        Func<IChannelCredentialSource, IRecipientMembership, ISendRecordStore, BLinePushLiveObservation, CancellationToken, Task> action,
        CancellationToken ct)
    {
        window.RequireActiveM1();
        ct.ThrowIfCancellationRequested();
        var product = shepherd ? "GoodShepherd2" : "GoodButler";
        var target = shepherd ? environment.Shepherd : environment.Butler;
        var id = shepherd ? environment.ShepherdId : environment.ButlerId;
        var channel = shepherd ? environment.ShepherdChannel : environment.ButlerChannel;
        using var control = environment.Connector.Connect(target.Name);
        using var membership = new DataverseRecipientMembership(control.Service, id, product);
        using var records = new DataverseSendRecordStore(control.Service, id, product);
        var channelDiagnostics = new CommonChannelDiagnostics(diagnostics);
        var channelSource = new DataverseChannelDirectorySource(product, id, Lease, channelDiagnostics);
        await using var directory = environment.UseChannelCredentials(product, (_, key) =>
            new DataverseChannelDirectory(product, id, channelSource, key, new ChurchClock(), channelDiagnostics));
        if (!directory.ConfiguredChannelIds.Contains(channel, StringComparer.Ordinal)) throw Rejected();
        using var observation = environment.UseChannelCredentials(product, (token, _) => new BLinePushLiveObservation(new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, Credentials = null, MaxConnectionsPerServer = 1,
            ConnectTimeout = TimeSpan.FromSeconds(5), MaxResponseHeadersLength = 16
        }, token));
        await action(new ChannelCredentialExecutor(directory), membership, records, observation, ct).ConfigureAwait(false);

        IClientLease Lease(CancellationToken cancellation)
        {
            window.RequireActiveM1();
            cancellation.ThrowIfCancellationRequested();
            return new ExclusiveLease(environment.Connector.Connect(target.Name));
        }
    }

    /// <summary>借用該產品獨占的 Dataverse 租約；不支持池化或重新交給別的租戶。</summary>
    private sealed class ExclusiveLease(OrganizationLease owner) : IClientLease
    {
        /// <summary>只在目前租約存活時借用 SDK。</summary>
        public IOrganizationService Service => owner.Service;

        /// <summary>沒有回收池，因此故障同樣於 Dispose 直接關閉。</summary>
        public void MarkFaulted() { }

        /// <summary>等待同步 SDK 返回後即關閉這份唯一租約。</summary>
        public void Dispose() => owner.Dispose();
    }

    /// <summary>回報固定拒絕分類，不帶組織原始回應、使用者或任何憑據。</summary>
    private static InvalidDataException Rejected() => new("M1 machine operation was not confirmed.");
}
