/*
檔案整體說明
目的與定位：具名 M1 兩支手機的驗收入口，不包含機器預演或任何正式資源。
主要功能與流程：要求獨立的機器及手機回合、線 B 完成和原三鎖。在固定證據根拒絕任何未清理的舊手機回合；開啟兩產品獨立前置才交付手機流程。依手機可用時間加獨立清理預算，全部回覆、伺服器讀回及基線還原才發布成功。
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
    public async Task BothPhones_ConfirmIsolationDeliveryAndRestoreBaselines()
    {
        var machine = M1MachineGate.RequireMachineRunId(Environment.GetEnvironmentVariable("SPEECHMESSAGE_M1_ACCEPTED_MACHINE_RUN_ID"));
        var run = M1MachineGate.RequireMachineRunId(Environment.GetEnvironmentVariable("SPEECHMESSAGE_M1_PHONE_RUN_ID"));
        if (machine == run) throw new InvalidDataException("M1 phone and machine must be separate rounds.");
        var repository = DeploymentCli.FindRepositoryRoot();
        M1PhoneGate.RequireReady(repository, machine);
        using var window = F5PushLiveLockLease.AcquireM1();
        M1PhoneGate.RequireReady(repository, machine);
        var evidence = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage", "evidence");
        var history = Path.Combine(evidence, "m1-phone-runs");
        M1PhoneGate.RequireNoUnrestoredPhoneRuns(history);
        var root = Path.Combine(history, run.ToString("N"));
        if (M1MachineGate.EvidenceDirectoryExists(root)) throw new InvalidDataException("M1 phone run already exists.");
        await using var diagnostics = new ExceptionDiagnostics(Path.Combine(evidence, "m1-phone-diagnostics"), outputOptions: new(false, false));
        using var overall = new CancellationTokenSource(TimeSpan.FromMinutes(40));
        using var phone = CancellationTokenSource.CreateLinkedTokenSource(overall.Token);
        phone.CancelAfter(TimeSpan.FromMinutes(32));
        try
        {
            using (var environment = await M1MachineEnvironment.OpenAsync(window, diagnostics, overall.Token, phone.Token))
            {
                M1PhonePrivateDirectory.Create(root);
                await M1PhoneFlow.RunAsync(root, run, machine, environment, diagnostics, window, phone.Token, overall.Token);
            }
            M1PhoneGate.RequirePhoneRestored(root, run, requireAccepted: true);
            output.WriteLine("M1 phone acceptance: six operator confirmations matched the server workflow and both original baselines were restored.");
        }
        catch (Exception failure)
        {
            _ = diagnostics.Report(failure, "Live3P.M1.PhoneAcceptance", notify: false);
            throw new InvalidOperationException("M1 phone acceptance was not confirmed (" + failure.GetType().Name + ").");
        }
    }
}
