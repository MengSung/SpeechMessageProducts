/*
檔案整體說明
目的與定位：保護 M1 整輪機器驗收的步驟固定順序、故障截斷及收據生命週期。
主要功能與流程：用受控的合成步驟驗證操作意圖先落檔，建立、Logo、教會發送、好管家發送、審核依序執行，並對中間故障、取消、重入斷言不發布成功。
使用邊界與維護：個案只擁有自己的暫存根和本機收據，不用認證或外部環境，沒有背景工作；結果只驗流程控制，不能當成 D365、LINE 或手機成果。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>離線確認整輪機器收據只在五項工作同一次全部成功時發布。</summary>
[Trait("Category", "Offline")]
[Trait("WP", "M1")]
public sealed class M1MachineRunTests
{
    /// <summary>中間故障及晚取消不允許後續操作；已有原意圖時再次啟動必須在任何步驟前拒絕。</summary>
    [Theory]
    [InlineData("pass", "setup,logos,shepherd,butler,approval")]
    [InlineData("fail", "setup,logos,shepherd")]
    [InlineData("cancel", "setup,logos,shepherd,butler")]
    public async Task MachineRun_OnlyConfirmsCompleteOrderedRun(string scenario, string expected)
    {
        var root = Directory.CreateTempSubdirectory("speechmessage-m1-machine-");
        try
        {
            using var stop = new CancellationTokenSource();
            var run = Guid.NewGuid();
            var first = new M1CleanupBaseline("goodshepherd20", Guid.NewGuid(), "2012804957", 0, 0, 1, 0, 0, 0, 0, 0);
            var second = new M1CleanupBaseline("construction", Guid.NewGuid(), "2000000001", 0, 0, 1, 0, 0, 0, 0, 0);
            var steps = new List<string>();
            Task Step(string name, CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                Assert.Single(Directory.GetFiles(root.FullName, "*.machine-intent.json"));
                steps.Add(name);
                if (name == "shepherd" && scenario == "fail") throw new IOException("Synthetic readback failure.");
                if (name == "butler" && scenario == "cancel") stop.Cancel();
                return Task.CompletedTask;
            }

            Task Execute(CancellationToken ct) => M1MachineRun.ExecuteAsync(root.FullName, run, first, second,
                token => Step("setup", token), token => Step("logos", token), token => Step("shepherd", token),
                token => Step("butler", token), token => Step("approval", token), ct);
            switch (scenario)
            {
                case "pass": await Execute(stop.Token); break;
                case "fail": await Assert.ThrowsAsync<IOException>(() => Execute(stop.Token)); break;
                default: await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Execute(stop.Token)); break;
            }
            Assert.Equal(expected, string.Join(',', steps));
            Assert.Equal(scenario == "pass" ? 1 : 0, Directory.GetFiles(root.FullName, "*.machine-confirmed.json").Length);
            await Assert.ThrowsAnyAsync<IOException>(() => Execute(CancellationToken.None));
            Assert.Equal(expected, string.Join(',', steps));
        }
        finally { root.Delete(recursive: true); }
    }
}
