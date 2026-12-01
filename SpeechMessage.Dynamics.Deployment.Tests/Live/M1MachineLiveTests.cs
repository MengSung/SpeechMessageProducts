/*
檔案整體說明
目的與定位：以具名 Live3P 測試執行 M1 機器預演並回復基線，不包含手機驗收。
主要功能與流程：先取得操作者明確指定的回合鍵及五包完成證據，借用原 D365、SQL、LINE 三鎖。確認本機沒有未決機器意圖後開啟兩組獨立前置，才可建立四個測試租戶、執行機器驗收及清理。最後重讀同輪完成收據才能發布測試成功標記。
使用邊界與維護：只接受固定證據根與核定測試組織、Channel 和 SQL，不呼叫正式環境、手機邀請或金流。外部操作者須先安排同一核定來源的 SQL 限時窗口及到期回收。已有未決史料或回合資料拒絕再入，不清除他人證據。
資源與驗證：十二分鐘總時限內分開配置六分鐘給準備、六分鐘給清理，同步 SDK 仍有自身的逾時；等所有工作返回，再反序處置環境、期限、例外入口與三鎖。測試輸出只留成功標記或安全分類，不回顯憑據、使用者、遠端本文或審核卡。一般測試只驗守門和合成流程。
*/
using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>只跑 M1 機器預演、精確清理與雙組織基線讀回。</summary>
[Trait("Category", "Live3P")]
[Trait("WP", "M1")]
public sealed class M1MachineLiveTests(ITestOutputHelper output)
{
    /// <summary>入口明確拒絕一般測試的無設定執行；實機結果須含本輪確認的預演及回復證據。</summary>
    [Fact]
    public async Task MachineRehearsal_RestoresBothTestOrganizations()
    {
        var run = M1MachineGate.RequireMachineRunId(Environment.GetEnvironmentVariable("SPEECHMESSAGE_M1_MACHINE_RUN_ID"));
        var repository = DeploymentCli.FindRepositoryRoot();
        M1MachineGate.RequireDependencies(repository);
        using var window = F5PushLiveLockLease.AcquireM1();
        var history = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SpeechMessage", "evidence", "m1-machine-runs");
        M1MachineGate.RequireNoOutstandingMachineRuns(history);
        var root = Path.Combine(history, run.ToString("N"));
        if (M1MachineGate.EvidenceDirectoryExists(root))
            throw new InvalidDataException("M1 machine evidence already exists.");

        // 錯誤仍集中送到例外入口；此驗收不存本文、不傳 LINE，因此不保留 SDK 值或跨產品身分。
        await using var diagnostics = new ExceptionDiagnostics(Path.Combine(Path.GetDirectoryName(history)!, "m1-machine-diagnostics"),
            outputOptions: new(false, false));
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(12));
        using var preparation = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        preparation.CancelAfter(TimeSpan.FromMinutes(6));
        try
        {
            using (var environment = await M1MachineEnvironment.OpenAsync(window, diagnostics, deadline.Token, preparation.Token))
            {
                Directory.CreateDirectory(root);
                await M1MachineFlow.RunMachineOnlyAsync(root, run, environment, diagnostics, window, preparation.Token, deadline.Token);
            }
            M1MachineRun.RequireClosedMachineRun(root, run);
            output.WriteLine("M1 machine rehearsal: both test organizations and LINE menu counts restored; no phone acceptance.");
        }
        catch (Exception failure)
        {
            _ = diagnostics.Report(failure, "Live3P.M1.MachineRehearsal", notify: false);
            var reason = failure is SqlException error
                ? string.Create(CultureInfo.InvariantCulture, $"SQL {error.Number}, state {error.State}, class {error.Class}")
                : failure.GetType().Name;
            throw new InvalidOperationException("M1 machine rehearsal could not be confirmed (" + reason + ").");
        }
    }
}
