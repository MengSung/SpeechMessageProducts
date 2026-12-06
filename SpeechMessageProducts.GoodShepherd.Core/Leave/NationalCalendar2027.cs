/*
 * 檔案整體說明
 *
 * 目的與定位：將政府資料開放平臺 14718 的民國 116 年辦公日曆接入 G3-4 的全國行事曆層。
 * 主要功能與流程：首次使用從固定組件資源載入全年四欄，核對來源、365 個連續日期、星期與原始 CSV SHA-256，
 * 再擷取國定假日和可能的補班日。辦公日曆的未加註週末屬原週班表層，仍可由核定教會及個人班表決定工時。
 * 使用邊界與維護：程序只共用固定且唯讀的公開例外日期。教會及員工資料每案另建快照，不進入共享資源或驗證結果。
 * 失敗與驗證：出處、覆蓋或資料核對失敗即拒絕使用年度；組件資料流、JSON 文件及舊目標雜湊器由首次載入作業即時 Dispose。
 */
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SpeechMessageProducts.GoodShepherd.Core.Leave;

/// <summary>驗證後的民國 116 年官方辦公日曆。只共用固定公開資料，租戶與班表從呼叫端另行提供。</summary>
public static class NationalCalendar2027
{
    private const string ResourceName = "SpeechMessageProducts.GoodShepherd.Core.Leave.NationalCalendar2027.json";
    private const string DatasetUrl = "https://data.gov.tw/dataset/14718";
    private const string SourceCsvUrl = "https://www.dgpa.gov.tw/FileConversion?filename=" +
        "dgpa/files/202607/f538b1ff-ba60-4c63-9477-10db8e6612d1.csv&nfix=&name=" +
        "116%e5%b9%b4%e4%b8%ad%e8%8f%af%e6%b0%91%e5%9c%8b%e6%94%bf%e5%ba%9c%e8%a1%8c" +
        "%e6%94%bf%e6%a9%9f%e9%97%9c%e8%be%a6%e5%85%ac%e6%97%a5%e6%9b%86%e8%a1%a8_utf8bom.csv";
    private const string SourceCsvSha256 = "E30DF188649BF5347DB3EC43FA989AF2CC8D93D793FBE5C9891601E6CCE4ACF3";
    private const string ChineseWeekdays = "日一二三四五六";
    private const int Year = 2027;
    private const int DaysInYear = 365;
    private static readonly DateTime FirstDay = new(Year, 1, 1);
    private static readonly DateTime LastDay = new(Year, 12, 31);
    private static readonly Lazy<ReadOnlyDictionary<DateTime, LeaveNationalDay>> NationalExceptions = new(ReadNationalExceptions);

    /// <summary>把已驗的公開年度例外與當次教會及同工班表合成快照，僅涵蓋 2027 年本地日期。</summary>
    /// <param name="ordinaryWeek">權威已驗的教會一般班段。</param>
    /// <param name="churchDays">同教會即時日期覆蓋，含禁休日及手動停班。</param>
    /// <param name="employeeDays">同教會該員工已核定的個人日期覆蓋。</param>
    /// <param name="followsNationalMakeUp">依教會設定是否跟隨公務補班，未選用時維持原週班。</param>
    /// <param name="makeUpPeriods">核定選用公務補班時使用的班段；未選用可省略。</param>
    public static LeaveCalendarSnapshot CreateSnapshot(
        IReadOnlyDictionary<DayOfWeek, IReadOnlyList<LeaveWorkPeriod>> ordinaryWeek,
        IReadOnlyDictionary<DateTime, LeaveDayOverride> churchDays,
        IReadOnlyDictionary<DateTime, LeaveDayOverride> employeeDays,
        bool followsNationalMakeUp = false, IReadOnlyList<LeaveWorkPeriod>? makeUpPeriods = null) =>
        new(FirstDay, LastDay, ordinaryWeek, NationalExceptions.Value, churchDays, employeeDays,
            followsNationalMakeUp, makeUpPeriods ?? Array.Empty<LeaveWorkPeriod>());

    /// <summary>首次載入時比對固定來源與原始位元組，只發行不可變的公開日期例外集合。</summary>
    private static ReadOnlyDictionary<DateTime, LeaveNationalDay> ReadNationalExceptions()
    {
        using var stream = typeof(NationalCalendar2027).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("The official 2027 national calendar resource is missing.");
        using var document = JsonDocument.Parse(stream);
        var root = document.RootElement;
        if (root.GetProperty("year").GetInt32() != Year ||
            !string.Equals(root.GetProperty("datasetUrl").GetString(), DatasetUrl, StringComparison.Ordinal) ||
            !string.Equals(root.GetProperty("sourceCsvUrl").GetString(), SourceCsvUrl, StringComparison.Ordinal) ||
            !string.Equals(root.GetProperty("sourceCsvSha256").GetString(), SourceCsvSha256, StringComparison.Ordinal))
            throw new InvalidOperationException("The official 2027 national calendar provenance does not match.");

        var rows = root.GetProperty("rows");
        if (rows.GetArrayLength() != DaysInYear)
            throw new InvalidOperationException("The official 2027 national calendar coverage is incomplete.");

        var csv = new StringBuilder(7000).Append("\uFEFF西元日期,星期,是否放假,備註\r\n");
        var nationalDays = new Dictionary<DateTime, LeaveNationalDay>();
        var index = 0;
        foreach (var row in rows.EnumerateArray())
        {
            AddValidatedDay(row, FirstDay.AddDays(index), csv, nationalDays);
            index++;
        }

        if (!string.Equals(HashAsHex(Encoding.UTF8.GetBytes(csv.ToString())), SourceCsvSha256, StringComparison.Ordinal))
            throw new InvalidOperationException("The official 2027 national calendar source bytes do not match.");

        return new ReadOnlyDictionary<DateTime, LeaveNationalDay>(nationalDays);
    }

    /// <summary>核對日期順序、星期與日別來源，並保留原四欄重建 CSV；一般未命名週末不覆蓋教會週班。</summary>
    private static void AddValidatedDay(JsonElement row, DateTime date, StringBuilder csv,
        Dictionary<DateTime, LeaveNationalDay> nationalDays)
    {
        if (row.GetArrayLength() != 4)
            throw new InvalidOperationException("The official 2027 national calendar row is invalid.");
        var sourceDate = row[0].GetString();
        var weekday = row[1].GetString();
        var flag = row[2].GetString();
        var note = row[3].GetString();
        if (!string.Equals(sourceDate, date.ToString("yyyyMMdd", CultureInfo.InvariantCulture), StringComparison.Ordinal) ||
            weekday is not { Length: 1 } || weekday[0] != ChineseWeekdays[(int)date.DayOfWeek] ||
            flag is not ("0" or "2") || note is null)
            throw new InvalidOperationException("The official 2027 national calendar contains an invalid date or status.");

        csv.Append(sourceDate).Append(',').Append(weekday).Append(',').Append(flag).Append(',').Append(note).Append("\r\n");
        bool weekend = date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
        if (flag == "2" && (!weekend || note.Length > 0))
            nationalDays.Add(date, LeaveNationalDay.Holiday);
        else if (flag == "0" && weekend)
            nationalDays.Add(date, LeaveNationalDay.MakeUpWorkDay);
    }

    /// <summary>兩個目標產生同樣的大寫雜湊；舊框架的 SHA 實例由這次同步驗證獨占並釋放。</summary>
    private static string HashAsHex(byte[] source)
    {
#if NET10_0_OR_GREATER
        return Convert.ToHexString(SHA256.HashData(source));
#else
        using var hash = SHA256.Create();
        return string.Concat(hash.ComputeHash(source).Select(value => value.ToString("X2", CultureInfo.InvariantCulture)));
#endif
    }
}
