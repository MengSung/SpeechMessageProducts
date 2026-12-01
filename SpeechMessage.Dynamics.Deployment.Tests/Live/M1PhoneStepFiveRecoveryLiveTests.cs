/*
檔案整體說明
目的與定位：僅恢復經使用者 18:45 核定之既有手機回合的好管家第 5 步，不重播邀請、甲乙推播、審核或 webhook。
主要功能與流程：首寫前重核三鎖、固定舊輪、原基線、核定三個 webhook 與一個決定，讀回精確清冊及清理候選。兩筆好管家驗收均走原 F5 入口，依同輪獨占人工回覆後清理。每筆候選都重驗正式 ID 或 RowVersion；有不確定結果保留原鎖。
使用邊界與維護：僅固定核定兩測試組織及頻道，歷史收據只接受固定摘要。使用暫時外側限源窗口；唯一測試 owner 管理 SDK、SQL、LINE、回覆、逾時與獨立清理。無秘密落盤，不可將手機或 SQL 證明冒充另一筆。
*/
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Assets;
using SpeechMessage.Dynamics.Deployment.Live;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessage.Dynamics.Deployment.TestTenants;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>有名且隔離的實機恢復入口；任何一般測試及完整手機回合都不會選取。</summary>
[Trait("Category", "Live3P")]
[Trait("WP", "M1PhoneRecovery")]
public sealed class M1PhoneStepFiveRecoveryLiveTests(ITestOutputHelper output)
{
    /// <summary>固定核准的副檔名讀取契約，不默許額外欄位或預設布林值。</summary>
    private static readonly JsonSerializerOptions Strict = new(SchemaFiles.Json)
    {
        PropertyNameCaseInsensitive = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    /// <summary>先驗固定回合與兩產品清理前置，僅向好管家原兩個租戶送各一則並等待真人；最後清理全部已確認資料。</summary>
    [Fact]
    public async Task RetainedRound_SendButlerAndRestoreOnly()
    {
        var run = Guid.ParseExact("1f6843402f4349e98f53c5c7e1d2853d", "N");
        var machine = Guid.ParseExact("74531e0b30144a6489b1b21fa8c71567", "N");
        M1PhoneCorrelation.RequirePlatformAdmission(run, Environment.GetEnvironmentVariable("SPEECHMESSAGE_M1_PHONE_PLATFORM_VERIFIED"));
        if (Environment.GetEnvironmentVariable("SPEECHMESSAGE_M1_PHONE_RUN_ID") != run.ToString("N")) throw Rejected();
        var repository = DeploymentCli.FindRepositoryRoot();
        var freeze = M1PhoneGate.RequireReady(repository, machine, run,
            Environment.GetEnvironmentVariable("SPEECHMESSAGE_M1_PHONE_ADMISSION_SHA256"), laneBCompleted: true);
        using var window = F5PushLiveLockLease.AcquireM1();
        var application = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        var evidence = Path.Combine(application, "evidence", "m1-phone-runs", run.ToString("N"));
        var artifacts = Path.Combine(repository, "artifacts");
        const string proofSha = "820F6383C559E6EB14F5184FB87985F8C87CB079277B25FABFA20A6B721E9F3F";
        var proof = Read<EventProof>(evidence, "step-04-06-three-events-approved-readonly.json", proofSha);
        if (proof.Run != run.ToString("N") || !proof.D365ReadOnly || !proof.SqlReadOnly || !proof.ApprovedSqlIdentityVerified ||
            !proof.OneDecisionUnchanged || !proof.SecondPressNotRequired || proof.Events is not { Length: 3 } ||
            proof.Events[0].Kind != "Applied" || proof.Events[1].Kind != "AlreadyDecided" || proof.Events[2].Kind != "AlreadyDecided" ||
            proof.Events.Any(item => item.LedgerRows != 1) || proof.F11CorrelationSha256 != proof.Events[0].CorrelationHash)
            throw Rejected();
        var hashes = proof.Events.Select(item => item.CorrelationHash).ToArray();
        var scope = Read<M1PhoneGate.PhoneReceipt>(evidence, "phone-intent.json");
        if (scope.Run != run || scope.MachineRun != machine || Read<M1PhoneGate.PhoneReceipt>(evidence, "phone-cleanup-intent.json") != scope ||
            !M1PhoneGate.FreezeStillActive(freeze, TimeProvider.System.GetUtcNow()))
            throw Rejected();
        var baseline = M1CleanupBaseline.LoadBefore(evidence, run);
        var a = TestTenantManifest.Load(artifacts, "goodshepherd20", "c001");
        var b = TestTenantManifest.Load(artifacts, "goodshepherd20", "c002");
        var x = TestTenantManifest.Load(artifacts, "construction", "b001");
        var y = TestTenantManifest.Load(artifacts, "construction", "b002");
        var firstLogo = Logo(a);
        var secondLogo = Logo(b);
        var approver = a.Records.Single(item => item.EntityLogicalName == "contact").Id;
        // 空間及批准收據就緒才開啟產品預檢；取消與清理獨立有界。
        using var total = new CancellationTokenSource(TimeSpan.FromMinutes(35));
        using var phone = CancellationTokenSource.CreateLinkedTokenSource(total.Token);
        phone.CancelAfter(TimeSpan.FromMinutes(25));
        await using var diagnostics = new ExceptionDiagnostics(Path.Combine(application, "evidence", "m1-phone-diagnostics"),
            outputOptions: new(false, false));
        using var environment = await M1MachineEnvironment.OpenAsync(window, diagnostics, total.Token, phone.Token);
        if (scope.Shepherd != environment.ShepherdId || scope.Butler != environment.ButlerId || !M1PhoneGate.FreezeStillActive(freeze, TimeProvider.System.GetUtcNow()))
            throw Rejected();
        await M1PhoneCorrelation.VerifyPlatformReadyAsync(environment.Settings, run, scope.Shepherd, run.ToString("N"), phone.Token);
        var original = M1ShepherdApprovalRun.Load(evidence, run, scope.Shepherd, a.TenantId, approver);
        M1ShepherdApprovalRun.ReplyKey[] repliesBefore;
        using (var lease = M1ShepherdMachinePush.OpenVerified(environment.Connector, environment.Shepherd, scope.Shepherd, phone.Token))
        {
            var read = new ReadOnlyOrganizationService(lease.Service);
            _ = original.PrepareApprovedDelete(read.RetrieveMultiple(original.QueryEvent()));
            _ = original.RequireOriginalDeliveryDelete(read.RetrieveMultiple(original.QueryDelivery()));
            repliesBefore = original.RequireRecoveredReplyCleanup(read.RetrieveMultiple(original.QueryReplies(4)), hashes);
        }

        _ = SchemaFiles.WriteNew(evidence, "phone-step5-resume-intent.json", new { Run = run, PriorProofSha256 = proofSha });
        // 首筆開始後若推播結果未明，不進清理；外層僅在單一成功收據和防火牆回收同時成立才移除實體三鎖。
        await M1MachineFlow.WithGatewayAsync(environment, diagnostics, window, false, async (credentials, membership, records, observation, token) =>
        {
            _ = await M1GoodButlerGatewayRun.RunAsync(evidence, artifacts, run, environment.Butler, environment.ButlerId,
                environment.ButlerChannel, environment.ButlerPhone, environment.Connector, credentials, membership, records,
                observation, (error, operation) => _ = diagnostics.Report(error, operation, notify: false), token);
        }, phone.Token);

        var handoff = new M1PhoneHandoff(evidence, run, continuation: true);
        bool accepted = false;
        try
        {
            accepted = await handoff.WaitAsync(M1PhoneWorkflow.Stage.ButlerDisplay, phone.Token);
        }
        finally
        {
            using var cleanup = CancellationTokenSource.CreateLinkedTokenSource(total.Token);
            cleanup.CancelAfter(TimeSpan.FromMinutes(8));
            var ct = cleanup.Token;
            window.RequireActiveM1();
            original.DeleteConfirmedPhoneRecords(environment.Shepherd, environment.Connector, ct, hashes, repliesBefore);
            M1GoodButlerCleanupTransaction.ExecuteStandalone(evidence, run, environment.Butler, environment.ButlerId,
                environment.ButlerChannel, x.TenantId, y.TenantId, environment.Connector, ct);
            await M1ShepherdLogoRun.CleanupLiveAsync(evidence, run, environment.Shepherd, environment.ShepherdId,
                environment.Connector, window, a, firstLogo, b, secondLogo, ct);
            await M1TenantSetup.CleanupF12Async(evidence, run, baseline.Shepherd, baseline.Butler, environment.Catalog,
                environment.Connector, environment.Settings, diagnostics, environment.ShepherdLine, environment.ButlerLine, window, ct);
            _ = SchemaFiles.WriteNew(evidence, "phone-cleanup-confirmed.json", scope);
        }
        if (!accepted) throw Rejected();
        _ = SchemaFiles.WriteNew(evidence, "phone-f11-correlation-confirmed.json", new M1PhoneGate.PhoneCorrelationReceipt(scope, proof.F11CorrelationSha256));
        _ = SchemaFiles.WriteNew(evidence, "phone-continuation-confirmed.json", scope);
        M1PhoneGate.RequirePhoneRestored(evidence, run, requireAccepted: true, continuation: true);
        output.WriteLine("M1 phone platform preflight: deployed test configuration and SQL webhook ledger matched.");
        output.WriteLine("M1 retained round: step 5 confirmed; steps 4 and 6 adopted from matched same-round evidence; both baselines restored.");

        PublicAsset Logo(TestTenantManifest manifest)
        {
            var receipt = Read<LogoReceipt>(evidence, $"{run:N}-{manifest.Code}.logo-confirmed.json");
            if (receipt.Run != run || receipt.Organization != scope.Shepherd || receipt.Tenant != manifest.TenantId || receipt.Code != manifest.Code)
                throw Rejected();
            return new(new Uri(receipt.Url, UriKind.Absolute), receipt.Sha256);
        }
    }

    /// <summary>以秒級且小額讀取固定路徑的單一證據；摘要同一批位元組驗後才反序列化，失敗讀者釋放。</summary>
    private static T Read<T>(string root, string name, string? sha = null) where T : class
    {
        var path = Path.Combine(root, name);
        SchemaDeploymentCli.EnsureNoLinks(path);
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length is <= 0 or > 8192) throw Rejected();
        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1 || (sha is not null && Convert.ToHexString(SHA256.HashData(bytes)) != sha)) throw Rejected();
        using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 8, AllowDuplicateProperties = false });
        return document.RootElement.Deserialize<T>(Strict) ?? throw Rejected();
    }

    /// <summary>三個已驗回覆的清理邊界是事件摘要，同輪讀回不再存原 LINE ID。</summary>
    private sealed record EventProof(string Run, bool D365ReadOnly, bool SqlReadOnly, bool ApprovedSqlIdentityVerified,
        bool OneDecisionUnchanged, bool SecondPressNotRequired, Event[] Events, string F11CorrelationSha256);
    /// <summary>只記核定的分組、接收時刻及 SQL 唯一性。</summary>
    private sealed record Event(string Kind, string CorrelationHash, int LedgerRows, DateTimeOffset ReceivedUtc);
    /// <summary>已保存的原公開測試圖，不可從手機或自由網址選取。</summary>
    private sealed record LogoReceipt(Guid Run, Guid Organization, string Code, Guid Tenant, string Url, string Sha256);
    /// <summary>對外不回顯正式鍵、設定或手機資料。</summary>
    private static InvalidDataException Rejected() => new("M1 retained round was not confirmed.");
}
