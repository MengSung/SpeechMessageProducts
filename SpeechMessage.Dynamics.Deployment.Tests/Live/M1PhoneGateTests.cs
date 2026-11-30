/*
檔案整體說明
目的與定位：驗證 M1 手機窗口只有線 B 的唯一正式完成狀態才可進入。
主要功能與流程：以合成狀態檔投影注入缺狀態、重複、進行中、看似完成及備註，確認不能用非正式欄位取代狀態。
使用邊界與維護：測試只使用操作期記憶體，不讀共享路徑、不使用連線，不保留使用者資料。正式入口另核對原機器回合已完整還原。
*/
using System;
using System.IO;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>保護 02 §8 的正式線 B 狀態，避免無意間開啟手機窗口。</summary>
[Trait("Category", "Offline")]
[Trait("WP", "M1")]
public sealed class M1PhoneGateTests
{
    /// <summary>只有一筆完整「狀態：完成」可通過；包含多筆、假前綴或不明欄位都不准進手機驗收。</summary>
    [Theory]
    [InlineData("狀態：完成", true)]
    [InlineData("步驟：完成\n狀態：進行中", false)]
    [InlineData("狀態：完成（待驗）", false)]
    [InlineData("下一步：狀態：完成", false)]
    [InlineData("狀態：完成\n狀態：進行中", false)]
    [InlineData("狀態：完成\n狀態：完成", false)]
    [InlineData(" 狀態：完成", false)]
    [InlineData("狀態：進行中", false)]
    [InlineData("", false)]
    public void OnlyExactUniqueCompletedStatusAllowsPhone(string status, bool allowed)
    {
        var source = status.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (allowed) M1PhoneGate.RequireLaneBCompleted(source);
        else Assert.Throws<InvalidDataException>(() => M1PhoneGate.RequireLaneBCompleted(source));
    }

    /// <summary>已回復的失敗能解除歷史阻擋，但不能取得手機驗收成功；缺或錯回復證據則兩者都拒絕。</summary>
    [Theory]
    [InlineData("restored")]
    [InlineData("accepted")]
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
            if (status == "accepted")
                _ = SchemaFiles.WriteNew(directory.FullName, "phone-confirmed.json", scope);

            if (status is "restored" or "accepted") M1PhoneGate.RequireNoUnrestoredPhoneRuns(history.FullName);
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
