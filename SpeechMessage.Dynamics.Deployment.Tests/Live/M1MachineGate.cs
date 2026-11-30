/*
檔案整體說明
目的與定位：M1 機器實機入口的唯讀前置，檢查 1.3 清冊是否具備五項依賴的確認狀態。
主要功能與流程：只讀目前方案中的固定 90 檔案，依表格契約定位工作包與狀態欄。每包只接受一筆，缺項、重複或實機待補一律拒絕。只有相依通過才允許後續獨立檢查測試組織、資源鎖和 runtime 設定。
使用邊界與維護：本檔不讀設定秘密、環境標記、D365、SQL 或 LINE。唯讀檔案與解析集合只屬該次呼叫，錯誤不回顯整份清冊。離線測試驗證完成階梯與缺少證據時的拒絕，不能作為任何實機包已通過的證據。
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
