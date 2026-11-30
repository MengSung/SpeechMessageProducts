/*
檔案整體說明
目的與定位：M1 機器實機入口的唯讀前置，核對明確回合、既往未決及五項計畫依賴。
主要功能與流程：驗證本次操作者指定的正規回合 GUID，並有限列舉固定證據根，拒絕未有整輪清理收據的原意圖。讀固定 90 清冊確認五包各有唯一完成狀態，才允許後續另驗測試組織及實際鎖。
使用邊界與維護：本檔不讀秘密或呼叫 D365、SQL、LINE。串流和目錄列舉器僅本次使用、離開即釋放，不接受連結或將相依、回合字串當作寫入授權。錯誤不回顯清冊或歷史證據；測試使用合成清冊、空暫存目錄及待查意圖。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using SpeechMessage.Dynamics.Deployment.Schema;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>在任何外部驗收路徑之前檢查 M1 的版本化相依狀態。</summary>
internal static class M1MachineGate
{
    private const string Checklist = "文件/規劃設計書/產品規劃書/只有三大產品共通的底層/實作計畫-三大產品共通層-1.3/90_工作包清冊.md";

    /// <summary>只接受非空、小寫 N 格式的回合鍵；缺值或任意路徑不可進入後續實機檢查。</summary>
    internal static Guid RequireMachineRunId(string? value) =>
        Guid.TryParseExact(value, "N", out var run) && run != Guid.Empty && value == run.ToString("N")
            ? run : throw new InvalidDataException("M1 machine execution requires an explicit run identifier.");

    /// <summary>
    /// 已持三鎖時有限列舉本機已開過的機器回合；遇未決立即停止，不允許以另一個 GUID
    /// 重新執行建立或發送。空目錄代表尚未啟動任何外部步驟，不假認為曾完成。
    /// </summary>
    internal static void RequireNoOutstandingMachineRuns(string historyRoot)
    {
        if (!Path.IsPathFullyQualified(historyRoot)) throw Rejected();
        if (!EvidenceDirectoryExists(historyRoot)) return;
        var count = 0;
        foreach (var directory in Directory.EnumerateFileSystemEntries(historyRoot))
        {
            if (++count > 64) throw Rejected();
            if (!EvidenceDirectoryExists(directory)) throw Rejected();
            var run = RequireMachineRunId(Path.GetFileName(directory));
            using var contents = Directory.EnumerateFileSystemEntries(directory).GetEnumerator();
            if (!contents.MoveNext()) continue;
            if (M1TenantCleanupBinding.Exists(Path.Combine(directory, $"{run:N}.first-logo-recovery-confirmed.json")))
                M1MachineRun.RequireRecoveredFirstLogoRun(directory, run);
            else M1MachineRun.RequireClosedMachineRun(directory, run);
        }
    }

    /// <summary>只接受不含重解析點的目錄；沒有存取權、同名檔案或狀態不明時不視為缺席。</summary>
    internal static bool EvidenceDirectoryExists(string path)
    {
        SchemaDeploymentCli.EnsureNoLinks(path);
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.Directory) == 0) throw Rejected();
            return true;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    /// <summary>讀取版本化清冊；不從環境變數載入另一張清冊，也不讓鎖代替依賴證據。</summary>
    internal static void RequireDependencies(string repository)
    {
        if (!Path.IsPathFullyQualified(repository)) throw Rejected();
        string path = Path.Combine(repository, Checklist);
        SchemaDeploymentCli.EnsureNoLinks(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is <= 0 or > 1024 * 1024) throw Rejected();
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: false);
        RequireDependencies(ReadLines(reader));
    }

    /// <summary>只取固定表格欄位。備註、其他工作包、字首相符或重複列都不會放行。</summary>
    internal static void RequireDependencies(IEnumerable<string> lines)
    {
        var pending = new HashSet<string>(StringComparer.Ordinal) { "F5", "F6", "F7", "F9", "F12" };
        foreach (var line in lines)
        {
            if (!line.StartsWith('|')) continue;
            // 清冊預期欄用 <br> 而非未跳脫的直線；讀到第十段後，備註不參與判斷。
            var columns = line.Split('|', 11, StringSplitOptions.TrimEntries);
            if (columns.Length < 2 || columns[1] is not ("F5" or "F6" or "F7" or "F9" or "F12")) continue;
            if (columns.Length != 11 || !pending.Remove(columns[1]) ||
                columns[9] is not ("完成" or "完成（測試環境驗證）")) throw Rejected();
        }
        if (pending.Count != 0) throw Rejected();
    }

    /// <summary>只在目前開啟的檔案期間列舉，不保留整份清冊，也不移交 reader 所有權。</summary>
    private static IEnumerable<string> ReadLines(StreamReader reader)
    {
        while (reader.ReadLine() is { } line) yield return line;
    }

    /// <summary>固定錯誤，不包含清冊內容或外部環境資訊。</summary>
    private static InvalidDataException Rejected() => new("M1 integration dependencies have not all completed.");
}
