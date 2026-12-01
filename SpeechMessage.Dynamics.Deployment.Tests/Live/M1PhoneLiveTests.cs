/*
檔案整體說明
目的與定位：具名 M1 兩支手機的驗收入口，不包含機器預演或任何正式資源。
主要功能與流程：要求獨立的機器及手機回合、線 B 正式已完成或本輪不部署／重啟承諾、原三鎖及已部署 Webhook 平台前置；去重表未證明前不建立本輪資料或提供 QR。在固定證據根拒絕任何未清理的舊手機回合；承諾撤回或到期只取消手機步驟，仍保留原清理。全部回覆、伺服器讀回及基線還原才發布成功。
使用邊界與維護：只有操作員確定兩支手機在場、已核定並可完成本機交接時才選取。操作員須提供單一外側限源窗口、回收證明與未決留鎖，不借短時機器或 SQL 唯讀窗口。測試輸出沒有密鑰、個資或卡片；獨占依賴於工作排空後逆序確定性釋放。
*/
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>明確選取的手機驗收，不與一般或機器包篩選共用。</summary>
[Trait("Category", "Live3P")]
[Trait("WP", "M1Phone")]
public sealed class M1PhoneLiveTests(ITestOutputHelper output)
{
    /// <summary>只執行原電話驗收及同輪復原，成功標記須在資源排空後才發布。</summary>
    [Fact]
    public Task BothPhones_ConfirmIsolationDeliveryAndRestoreBaselines()
        => RunAsync(continuation: false);

    /// <summary>只接 18:06 核定的延續輪，不發布六步全新通過；仍要求正式清理與 F11。</summary>
    [Fact]
    public async Task ContinueStepsThreeToSix_ConfirmAndRestoreBaselines()
        => await RunAsync(continuation: true);

    /// <summary>測試依賴由唯一入口建立，手機、監看與獨立回收期限用完均排空。</summary>
    private async Task RunAsync(bool continuation)
    {
        var machine = M1MachineGate.RequireMachineRunId(Environment.GetEnvironmentVariable("SPEECHMESSAGE_M1_ACCEPTED_MACHINE_RUN_ID"));
        var run = M1MachineGate.RequireMachineRunId(Environment.GetEnvironmentVariable("SPEECHMESSAGE_M1_PHONE_RUN_ID"));
        if (machine == run) throw new InvalidDataException("M1 phone and machine must be separate rounds.");
        var platformMarker = Environment.GetEnvironmentVariable("SPEECHMESSAGE_M1_PHONE_PLATFORM_VERIFIED");
        M1PhoneCorrelation.RequirePlatformAdmission(run, platformMarker);
        var repository = DeploymentCli.FindRepositoryRoot();
        var admissionSha = Environment.GetEnvironmentVariable("SPEECHMESSAGE_M1_PHONE_ADMISSION_SHA256");
        var completedLane = Environment.GetEnvironmentVariable("SPEECHMESSAGE_M1_PHONE_COMPLETED_LANE_B") == "1";
        var freeze = M1PhoneGate.RequireReady(repository, machine, run, admissionSha, completedLane);
        using var window = F5PushLiveLockLease.AcquireM1();
        if (M1PhoneGate.RequireReady(repository, machine, run, admissionSha, completedLane) != freeze)
            throw new InvalidDataException("M1 phone maintenance admission changed during lock acquisition.");
        var evidence = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage", "evidence");
        var history = Path.Combine(evidence, "m1-phone-runs");
        M1PhoneGate.RequireNoUnrestoredPhoneRuns(history);
        var root = Path.Combine(history, run.ToString("N"));
        if (M1MachineGate.EvidenceDirectoryExists(root)) throw new InvalidDataException("M1 phone run already exists.");
        await using var diagnostics = new ExceptionDiagnostics(Path.Combine(evidence, "m1-phone-diagnostics"), outputOptions: new(false, false));
        if (continuation && !completedLane) throw new InvalidDataException("Continuation requires completed lane B.");
        using var overall = new CancellationTokenSource(TimeSpan.FromMinutes(continuation ? 68 : 40));
        using var freezeLost = new CancellationTokenSource();
        using var phone = CancellationTokenSource.CreateLinkedTokenSource(overall.Token, freezeLost.Token);
        phone.CancelAfter(TimeSpan.FromMinutes(continuation ? 60 : 32));
        using var monitorShutdown = new CancellationTokenSource();
        var monitor = M1PhoneGate.MonitorFreezeAsync(freeze, TimeProvider.System, freezeLost, monitorShutdown.Token);
        try
        {
            if (!M1PhoneGate.FreezeStillActive(freeze, TimeProvider.System.GetUtcNow()))
                throw new InvalidDataException("M1 phone maintenance admission was withdrawn or changed.");
            using (var environment = await M1MachineEnvironment.OpenAsync(window, diagnostics, overall.Token, phone.Token))
            {
                await M1PhoneCorrelation.VerifyPlatformReadyAsync(environment.Settings, run, environment.ShepherdId,
                    platformMarker, phone.Token);
                output.WriteLine("M1 phone platform preflight: deployed test configuration and SQL webhook ledger matched.");
                M1PhonePrivateDirectory.Create(root);
                await M1PhoneFlow.RunAsync(root, run, machine, environment, diagnostics, window, freeze, phone.Token, overall.Token, continuation);
            }
            M1PhoneGate.RequirePhoneRestored(root, run, requireAccepted: true, continuation: continuation);
            if (!M1PhoneGate.FreezeStillActive(freeze, TimeProvider.System.GetUtcNow()))
                throw new InvalidDataException("M1 phone maintenance admission was withdrawn or changed.");
            await monitorShutdown.CancelAsync();
            await monitor;
            freezeLost.Token.ThrowIfCancellationRequested();
            output.WriteLine(continuation
                ? "M1 phone continuation: steps 3-6 confirmed with original steps 1-2 cited separately; both baselines restored."
                : "M1 phone acceptance: six operator confirmations matched the server workflow and both original baselines were restored.");
        }
        catch (Exception failure)
        {
            _ = diagnostics.Report(failure, "Live3P.M1.PhoneAcceptance", notify: false);
            throw new InvalidOperationException("M1 phone acceptance was not confirmed (" + failure.GetType().Name + ").");
        }
        finally
        {
            // 先排空唯一承諾監看者，再由外層釋放 phone token 及三把共享資源鎖。
            await monitorShutdown.CancelAsync();
            await monitor;
        }
    }
}
