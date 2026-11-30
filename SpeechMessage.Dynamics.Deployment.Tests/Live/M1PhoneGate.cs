/*
檔案整體說明
目的與定位：M1 手機窗口的本機唯讀入場，落實 02 §8 的前置條件。
主要功能與流程：讀固定 ProgramData 線 B 狀態，要求唯一明確完成；再讀原成功且基線已還原的機器回合，回復失敗的收據不能當作成功。此入口不發 QR 或請使用者操作。
使用邊界與維護：固定共享路徑不接受連結。借用方案根與公開回合鍵，不讀秘密。串流有界且離開即釋放；狀態不明時在外部接線前拒絕，離線案例驗證缺欄、重複及真假狀態。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using SpeechMessage.Dynamics.Deployment.Schema;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>手機前置只信已確認的機器回合及線 B 正式狀態欄。</summary>
internal static class M1PhoneGate
{
    /// <summary>手機回復與成功證據必須完全吻合原 scope，不接受未知或缺失欄位。</summary>
    private static readonly JsonSerializerOptions StrictReceipt = new(SchemaFiles.Json)
    {
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    /// <summary>在任一手機窗口寫入前核對 1.3 相依、嚴格狀態及已還原的成功機器回合。</summary>
    internal static void RequireReady(string repository, Guid machineRun)
    {
        M1MachineGate.RequireDependencies(repository);
        if (machineRun == Guid.Empty) throw Rejected();
        var application = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        var path = Path.Combine(application, "lanes", "lane-B.md");
        SchemaDeploymentCli.EnsureNoLinks(path);
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (stream.Length is <= 0 or > 8192) throw Rejected();
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: false);
            RequireLaneBCompleted(ReadLines(reader));
        }

        var history = Path.Combine(application, "evidence", "m1-machine-runs");
        M1MachineGate.RequireNoOutstandingMachineRuns(history);
        M1MachineRun.RequireClosedMachineRun(Path.Combine(history, machineRun.ToString("N")), machineRun);
    }

    /// <summary>只解析既定狀態欄，不從段落、備註或缺檔推論線 B 已完成。</summary>
    internal static void RequireLaneBCompleted(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var seen = false;
        foreach (var line in lines)
        {
            if (!line.StartsWith("狀態：", StringComparison.Ordinal)) continue;
            if (seen || line != "狀態：完成") throw Rejected();
            seen = true;
        }
        if (!seen) throw Rejected();
    }

    /// <summary>已持外側三鎖才巡檢，最多 64 個回合；未確認回復不能開新回合。</summary>
    internal static void RequireNoUnrestoredPhoneRuns(string history)
    {
        if (!M1MachineGate.EvidenceDirectoryExists(history)) return;
        var count = 0;
        foreach (var directory in Directory.EnumerateFileSystemEntries(history))
        {
            if (++count > 64 || !M1MachineGate.EvidenceDirectoryExists(directory)) throw Rejected();
            var run = M1MachineGate.RequireMachineRunId(Path.GetFileName(directory));
            using var contents = Directory.EnumerateFileSystemEntries(directory).GetEnumerator();
            if (contents.MoveNext()) RequirePhoneRestored(directory, run, requireAccepted: false);
        }
    }

    /// <summary>只有整輪清理收據吻合，才可對已結束的手機回合放行；清理不等同人工驗收。</summary>
    internal static void RequirePhoneRestored(string root, Guid run, bool requireAccepted)
    {
        var original = Read("phone-intent.json");
        if (original.Run != run || original.Run == Guid.Empty || original.MachineRun == Guid.Empty ||
            original.MachineRun == run || original.Shepherd == Guid.Empty || original.Butler == Guid.Empty ||
            original.Shepherd == original.Butler || Read("phone-cleanup-intent.json") != original ||
            Read("phone-cleanup-confirmed.json") != original ||
            !M1TenantCleanupBinding.Exists(Path.Combine(root, $"{run:N}.f12-cleanup-after.json")) ||
            (requireAccepted && Read("phone-confirmed.json") != original)) throw Rejected();

        PhoneReceipt Read(string name)
        {
            var path = Path.Combine(root, name);
            if (!M1TenantCleanupBinding.Exists(path)) throw Rejected();
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (stream.Length is <= 0 or > 1024) throw Rejected();
                using var json = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 2, AllowDuplicateProperties = false });
                return json.RootElement.Deserialize<PhoneReceipt>(StrictReceipt) ?? throw Rejected();
            }
            catch (JsonException) { throw Rejected(); }
        }
    }

    /// <summary>只保存回合、原機器回合與兩個正式測試組織的純值，不含人員或 QR。</summary>
    internal sealed record PhoneReceipt(Guid Run, Guid MachineRun, Guid Shepherd, Guid Butler);

    /// <summary>只在固定小檔讀者存在時逐行解碼，不保留跨回合或共享狀態。</summary>
    private static IEnumerable<string> ReadLines(StreamReader reader)
    {
        while (reader.ReadLine() is { } line) yield return line;
    }

    /// <summary>固定拒絕文字，不回顯線 B 或證據檔內容。</summary>
    private static InvalidDataException Rejected() => new("M1 phone acceptance requires a successful restored machine run and completed lane B.");
}
