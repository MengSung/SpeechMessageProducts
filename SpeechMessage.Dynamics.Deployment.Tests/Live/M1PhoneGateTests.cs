/*
檔案整體說明
目的與定位：驗證 M1 手機窗口只接納線 B 正式完成快照或對同輪有效的不部署／不重啟承諾。
主要功能與流程：以合成承諾注入缺漏、換輪、到期與撤回，另以合成狀態快照核對精確完成及撤回；獨立暫存檔改動後監看只取消手機，清理仍有獨立權限；另核對舊手機清理與成功收據不能混用。
使用邊界與維護：不讀共享路徑或連實機。暫存檔、timer、token 及監看工作都由單案擁有，在 finally 排空後刪除；不保留人員資料。
*/
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>保護 02 §8 與 11:10 決策核定的本輪維護窗口與回復邊界。</summary>
[Trait("Category", "Offline")]
[Trait("WP", "M1")]
public sealed class M1PhoneGateTests
{
    /// <summary>固定時窗內只接受本輪完整原文；缺欄、換輪、未開始、逾時、逾限或縮短清理預算皆拒絕。</summary>
    [Theory]
    [InlineData("valid", true)]
    [InlineData("other-round", false)]
    [InlineData("future", false)]
    [InlineData("expired", false)]
    [InlineData("over-limit", false)]
    [InlineData("short", false)]
    [InlineData("revoked", false)]
    [InlineData("duplicate", false)]
    [InlineData("bad-zone", false)]
    [InlineData("missing", false)]
    public void OnlyCanonicalCurrentFreezeAllowsPhone(string shape, bool allowed)
    {
        var run = Guid.Parse("714293a13e194fb599686519c45c8bed");
        var now = DateTimeOffset.Parse("2026-12-01T03:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        var first = shape == "future" ? "2026-12-01T03:01:00Z" : "2026-12-01T02:59:00Z";
        var last = shape switch
        {
            "expired" => "2026-12-01T03:00:00Z",
            "short" => "2026-12-01T03:39:59Z",
            "over-limit" => "2026-12-01T04:29:01Z",
            "bad-zone" => "2026-12-01T04:00:00+00:00",
            _ => "2026-12-01T04:00:00Z"
        };
        var key = shape == "other-round" ? Guid.NewGuid() : run;
        var record = $"m1-phone-freeze-v1|B|{key:N}|{first}|{last}|no-deploy|no-restart";
        if (shape == "revoked") record = record.Replace("no-restart", "revoked", StringComparison.Ordinal);
        if (shape == "duplicate") record += "\n" + record;
        if (shape == "missing") record = "";
        if (allowed) Assert.Equal(DateTimeOffset.Parse(last, System.Globalization.CultureInfo.InvariantCulture), M1PhoneGate.RequireFreeze(record, run, now, TimeSpan.FromMinutes(40)));
        else Assert.Throws<InvalidDataException>(() => M1PhoneGate.RequireFreeze(record, run, now, TimeSpan.FromMinutes(40)));
    }

    /// <summary>原 §8 已完成分支只接受固定八欄的精確「完成」，不把進行中、複合欄或錯序當成完成。</summary>
    [Theory]
    [InlineData("完成", true)]
    [InlineData("進行中", false)]
    [InlineData("完成（等待手機）", false)]
    [InlineData("完成\n狀態：進行中", false)]
    [InlineData("完成 ", false)]
    public void CompletedLaneBRequiresCanonicalSnapshot(string status, bool accepted)
    {
        var run = Guid.NewGuid();
        var directory = Directory.CreateTempSubdirectory("speechmessage-m1-completed-lane-");
        var path = Path.Combine(directory.FullName, "lane-B.md");
        var lines = new[] { "更新：2026-12-01 12:35 Asia/Taipei (UTC+08:00)", "工作包：結案",
            "本包起點：起點", "步驟：完成結案", "預計修改的既有檔案：無", $"狀態：{status}", "最後合併：末端", "下一步：無" };
        try
        {
            File.WriteAllLines(path, lines, new UTF8Encoding(false, true));
            if (!accepted)
            {
                Assert.Throws<InvalidDataException>(() => M1PhoneGate.ReadCompletedLane(path, run));
                return;
            }
            var proof = M1PhoneGate.ReadCompletedLane(path, run);
            Assert.Equal(run, proof.Run);
            Assert.True(M1PhoneGate.FreezeStillActive(proof, DateTimeOffset.UtcNow));
            lines[5] = "狀態：進行中";
            File.WriteAllLines(path, lines, new UTF8Encoding(false, true));
            Assert.False(M1PhoneGate.FreezeStillActive(proof, DateTimeOffset.UtcNow));
        }
        finally
        {
            File.Delete(path);
            directory.Delete();
        }
    }

    /// <summary>撤回或換檔後監看須取消手機、排空自身工作，且不能取消回復使用的另一個 token。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FreezeWithdrawalCancelsPhoneWithoutCancellingCleanup(bool remove)
    {
        var directory = Directory.CreateTempSubdirectory("m1-phone-freeze-");
        var file = Path.Combine(directory.FullName, "freeze.txt");
        var run = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var from = now.AddMinutes(-1).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
        var until = now.AddHours(1).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
        var text = $"m1-phone-freeze-v1|B|{run:N}|{from}|{until}|no-deploy|no-restart";
        var bytes = Encoding.UTF8.GetBytes(text);
        File.WriteAllBytes(file, bytes);
        var approval = new M1PhoneGate.FreezeApproval(file, run, Convert.ToHexString(SHA256.HashData(bytes)),
            M1PhoneGate.RequireFreeze(text, run, now, TimeSpan.Zero));
        using var withdrawn = new CancellationTokenSource();
        using var phone = CancellationTokenSource.CreateLinkedTokenSource(withdrawn.Token);
        using var cleanup = new CancellationTokenSource();
        using var shutdown = new CancellationTokenSource();
        var monitor = M1PhoneGate.MonitorFreezeAsync(approval, TimeProvider.System, withdrawn, shutdown.Token);
        try
        {
            Assert.True(M1PhoneGate.FreezeStillActive(approval, now));
            if (remove) File.Delete(file);
            else File.AppendAllText(file, "\n");
            await monitor.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(phone.IsCancellationRequested);
            Assert.False(cleanup.IsCancellationRequested);
            Assert.False(M1PhoneGate.FreezeStillActive(approval, now));
        }
        finally
        {
            await shutdown.CancelAsync();
            await monitor;
            File.Delete(file);
            directory.Delete();
        }
    }

    /// <summary>已回復的失敗能解除歷史阻擋，但不能取得手機驗收成功；缺或錯回復證據則兩者都拒絕。</summary>
    [Theory]
    [InlineData("restored")]
    [InlineData("accepted")]
    [InlineData("missing-correlation")]
    [InlineData("wrong-correlation-scope")]
    [InlineData("wrong-recovery")]
    [InlineData("missing-f12")]
    public void PhoneHistorySeparatesRestorationFromAcceptance(string status)
    {
        var history = Directory.CreateTempSubdirectory("m1-phone-history-");
        var run = Guid.NewGuid();
        var directory = history.CreateSubdirectory(run.ToString("N"));
        try
        {
            var scope = new M1PhoneGate.PhoneReceipt(run, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
            _ = SchemaFiles.WriteNew(directory.FullName, "phone-intent.json", scope);
            _ = SchemaFiles.WriteNew(directory.FullName, "phone-cleanup-intent.json", scope);
            _ = SchemaFiles.WriteNew(directory.FullName, "phone-cleanup-confirmed.json",
                status == "wrong-recovery" ? scope with { Run = Guid.NewGuid() } : scope);
            if (status != "missing-f12")
                _ = SchemaFiles.WriteNew(directory.FullName, $"{run:N}.f12-cleanup-after.json", new { Run = run });
            if (status is "accepted" or "missing-correlation" or "wrong-correlation-scope")
                _ = SchemaFiles.WriteNew(directory.FullName, "phone-confirmed.json", scope);
            if (status is "accepted" or "wrong-correlation-scope")
                _ = SchemaFiles.WriteNew(directory.FullName, "phone-f11-correlation-confirmed.json",
                    new M1PhoneGate.PhoneCorrelationReceipt(
                        status == "accepted" ? scope : scope with { Run = Guid.NewGuid() }, new string('A', 64)));

            if (status is "restored" or "accepted" or "missing-correlation" or "wrong-correlation-scope")
                M1PhoneGate.RequireNoUnrestoredPhoneRuns(history.FullName);
            else Assert.Throws<InvalidDataException>(() => M1PhoneGate.RequireNoUnrestoredPhoneRuns(history.FullName));
            if (status == "accepted") M1PhoneGate.RequirePhoneRestored(directory.FullName, run, requireAccepted: true);
            else Assert.Throws<InvalidDataException>(() => M1PhoneGate.RequirePhoneRestored(directory.FullName, run, requireAccepted: true));
        }
        finally
        {
            foreach (var file in directory.EnumerateFiles()) file.Delete();
            directory.Delete();
            history.Delete();
        }
    }
}
