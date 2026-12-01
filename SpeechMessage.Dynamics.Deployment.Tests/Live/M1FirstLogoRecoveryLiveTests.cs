/*
檔案整體說明
目的與定位：具名 M1 回復入口，不啟動新回合、不發布或移除 Logo，也不執行任何推播。
主要功能與流程：明確選取原未決回合、取得原三把鎖的讀取租約，核對原四租戶及第一 Logo 中斷證據，重開同組雙產品前置，只以原 F12 清理與讀回證明已還原。
使用邊界與維護：固定 ProgramData 與方案唯一的兩個測試組織。窗口操作端先確認原規則已移除並唯讀確認 VM 沒有原圖檔或目錄，再開同一限源 SQL 回復窗口。未知結果不重送，既有清冊與收據不手動改寫。
資源與驗證：六分鐘總期限、單一環境及短命 SDK；等待全部返回後反序處置，不輸出連線設定或原始 SDK 回應。只有回復收據有效才輸出固定結果，不能當成預演或手機成功。
*/
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>回復第一張 Logo 寫前失敗留下的四個固定測試租戶。</summary>
[Trait("Category", "Live3P")]
[Trait("WP", "M1FirstLogoRecovery")]
public sealed class M1FirstLogoRecoveryLiveTests(ITestOutputHelper output)
{
    /// <summary>只在獨立的具名回復窗口選取；核實並還原原資料與宮格基線才發布成功證據。</summary>
    [Fact]
    public async Task OriginalFourTestTenants_RestoreBothBaselines()
    {
        var run = M1MachineGate.RequireMachineRunId(Environment.GetEnvironmentVariable("SPEECHMESSAGE_M1_RECOVERY_RUN_ID"));
        M1MachineGate.RequireDependencies(DeploymentCli.FindRepositoryRoot());
        using var window = F5PushLiveLockLease.AcquireM1();
        var evidence = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage", "evidence");
        var root = Path.Combine(evidence, "m1-machine-runs", run.ToString("N"));
        if (!M1MachineGate.EvidenceDirectoryExists(root))
            throw new InvalidDataException("M1 original recovery evidence does not exist.");
        await using var diagnostics = new ExceptionDiagnostics(Path.Combine(evidence, "m1-machine-diagnostics"), outputOptions: new(false, false));
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(6));
        try
        {
            using (var environment = await M1MachineEnvironment.OpenAsync(window, diagnostics, deadline.Token, deadline.Token))
                await M1FirstLogoRecovery.RecoverAsync(root, run, environment, diagnostics, window, deadline.Token);
            M1MachineRun.RequireRecoveredFirstLogoRun(root, run);
            output.WriteLine("M1 first-logo recovery: four test tenants removed and both original baselines restored; not machine acceptance.");
        }
        catch (Exception failure)
        {
            _ = diagnostics.Report(failure, "Live3P.M1.FirstLogoRecovery", notify: false);
            throw new InvalidOperationException("M1 exact first-logo recovery could not be confirmed (" + failure.GetType().Name + ").");
        }
    }
}
