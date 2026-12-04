/*
檔案整體說明
目的與定位：G1-8 會友匯入的純格式驗證入口，由預覽與確認共用同一份範本契約。
主要流程：限制原檔位元組、嚴格解碼 UTF-8，再驗標頭、列數、欄位寬度及檔內重複。
有錯時只交付去識別的行號與代碼，全部欄位合格才交付候選。
輸入與邊界：呼叫端在操作期間獨占原始位元組。姓名加電話僅是匯入比對值，
正式持久身分與牧養參照由後續流程核對。教會與授權皆由主機供應。
使用邊界與維護：輸入最多 2 MiB，沒有磁碟輸出或共享狀態。由本方法釋放讀取器和雜湊器，
候選及暫存字串僅供單一請求。每個資料列開始檢查取消，任何例外皆由呼叫端處理。
驗證：雙目標合成測試覆蓋同名、重複、列數、引號、非法 UTF-8 與教會欄位注入。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace SpeechMessageProducts.GoodShepherd.Core.Import;

/// <summary>以固定的會友格式驗證操作內輸入，提供同檔重送所需摘要。</summary>
public static class ImportValidator
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly string[] ExpectedHeader = MemberImportTemplate.Header.Split(',');

    /// <summary>
    /// 檢核原始位元組，不複製或留存原檔。第一個錯誤足以拒絕整批且不回傳資料值，
    /// 使超額或長列不能使錯誤摘要無界增長。有效列可能仍因教會參照而被後續流程拒絕。
    /// </summary>
    /// <param name="file">本操作擁有且驗證期間不會改寫的原始檔案。</param>
    /// <param name="rowLimit">由主機配置的正整數上限。</param>
    /// <param name="ct">當次請求的取消訊號，逐列檢查。</param>
    /// <returns>筆數、摘要與第一個可定位錯誤，或完整的格式候選。</returns>
    public static ImportPreview Validate(
        byte[] file, int rowLimit = MemberImportTemplate.DefaultRowLimit, CancellationToken ct = default)
    {
#if NETFRAMEWORK
        if (file is null) throw new ArgumentNullException(nameof(file));
        if (rowLimit < 1) throw new ArgumentOutOfRangeException(nameof(rowLimit));
#else
        ArgumentNullException.ThrowIfNull(file);
        ArgumentOutOfRangeException.ThrowIfLessThan(rowLimit, 1);
#endif
        ct.ThrowIfCancellationRequested();

        if (file.Length == 0 || file.Length > MemberImportTemplate.MaximumBytes)
            return ImportPreview.Rejected(string.Empty, 0, "file-size");

#if NETFRAMEWORK
        using var sha = SHA256.Create();
        var hash = BitConverter.ToString(sha.ComputeHash(file)).Replace("-", string.Empty);
#else
        var hash = Convert.ToHexString(SHA256.HashData(file));
#endif
        string csv;
        try
        {
            var start = file.Length >= 3 && file[0] == 0xEF && file[1] == 0xBB && file[2] == 0xBF ? 3 : 0;
            csv = StrictUtf8.GetString(file, start, file.Length - start);
        }
        catch (DecoderFallbackException)
        {
            return ImportPreview.Rejected(hash, 0, "invalid-utf8");
        }

        using var reader = new StringReader(csv);
        var header = reader.ReadLine();
        var fields = new string[ExpectedHeader.Length];
        if (header is null || !ReadColumns(header, fields) || !HeaderMatches(fields))
            return ImportPreview.Rejected(hash, 1, "invalid-header");

        var rows = new List<MemberImportRow>();
        var keys = new HashSet<(string Name, string Phone)>();
        var lineNumber = 1;
        for (var line = reader.ReadLine(); line is not null; line = reader.ReadLine())
        {
            ct.ThrowIfCancellationRequested();
            lineNumber++;
            if (rows.Count == rowLimit) return ImportPreview.Rejected(hash, lineNumber, "row-limit");
            if (!ReadColumns(line, fields)) return ImportPreview.Rejected(hash, lineNumber, "invalid-csv");
            var name = fields[0].Trim();
            var phone = NormalizePhone(fields[1]);
            var pastoralCode = fields[2].Trim();
            if (name.Length is 0 or > 50 || HasControl(name))
                return ImportPreview.Rejected(hash, lineNumber, "invalid-name");
            if (phone is null) return ImportPreview.Rejected(hash, lineNumber, "invalid-phone");
            if (pastoralCode.Length > 50 || HasControl(pastoralCode))
                return ImportPreview.Rejected(hash, lineNumber, "invalid-pastoral-code");
            if (!keys.Add((name, phone))) return ImportPreview.Rejected(hash, lineNumber, "duplicate-member");
            rows.Add(new MemberImportRow(lineNumber, name, phone, pastoralCode));
        }

        ct.ThrowIfCancellationRequested();
        return rows.Count == 0
            ? ImportPreview.Rejected(hash, 2, "missing-rows")
            : new ImportPreview(hash, Array.Empty<ImportIssue>(), rows.AsReadOnly());
    }

    /// <summary>教會欄位及未知欄會改變固定簽章，拒絕後不讀取任何資料列。</summary>
    private static bool HeaderMatches(string[] fields)
    {
        for (var i = 0; i < fields.Length; i++)
            if (!string.Equals(fields[i], ExpectedHeader[i], StringComparison.Ordinal)) return false;
        return true;
    }

    /// <summary>
    /// 各欄只允許物理單行，因姓名、電話與代碼的契約排除控制字元。
    /// 引號只可位於欄位開頭，欄內雙引號依 CSV 語意還原。
    /// </summary>
    private static bool ReadColumns(string line, string[] fields)
    {
        var offset = 0;
        for (var column = 0; column < fields.Length; column++)
        {
            if (offset < line.Length && line[offset] == '"')
            {
                if (!ReadQuoted(line, ref offset, out fields[column])) return false;
            }
            else
            {
                var start = offset;
                while (offset < line.Length && line[offset] != ',')
                {
                    if (line[offset] == '"') return false;
                    offset++;
                }
                fields[column] = line.Substring(start, offset - start);
            }

            if (column == fields.Length - 1) return offset == line.Length;
            if (offset == line.Length || line[offset] != ',') return false;
            offset++;
        }

        return false;
    }

    /// <summary>遇到單獨尾端引號才結束欄位，未閉合或錯誤結尾由上層拒絕整列。</summary>
    private static bool ReadQuoted(string line, ref int offset, out string value)
    {
        offset++;
        var buffer = new StringBuilder();
        while (offset < line.Length)
        {
            var ch = line[offset++];
            if (ch != '"')
            {
                buffer.Append(ch);
                continue;
            }

            if (offset == line.Length || line[offset] != '"')
            {
                value = buffer.ToString();
                return true;
            }

            buffer.Append('"');
            offset++;
        }

        value = string.Empty;
        return false;
    }

    /// <summary>只移除常見電話格式分隔符，保留國碼加號與前導零作為比對值。</summary>
    internal static string? NormalizePhone(string raw)
    {
        var phone = raw.Trim();
        if (phone.Length > 50) return null;
        var buffer = new StringBuilder(phone.Length);
        var digits = 0;
        foreach (var ch in phone)
        {
            if (ch is >= '0' and <= '9')
            {
                buffer.Append(ch);
                digits++;
            }
            else if (ch == '+' && buffer.Length == 0)
                buffer.Append(ch);
            else if (ch is not (' ' or '-' or '(' or ')'))
                return null;
        }

        return digits is >= 7 and <= 15 ? buffer.ToString() : null;
    }

    /// <summary>禁止控制字元進入姓名或牧養代碼，包括試算表貼上的不可見分隔值。</summary>
    private static bool HasControl(string value)
    {
        foreach (var ch in value)
            if (char.IsControl(ch)) return true;
        return false;
    }
}
