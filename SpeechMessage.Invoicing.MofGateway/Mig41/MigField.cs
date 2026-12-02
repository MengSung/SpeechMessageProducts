/*
 * 檔案整體說明
 * 目的與定位：集中檢核 MIG 4.1 各訊息共用的文字、日期、時間、識別與金額資料元。
 * 主要功能與流程：驗證既定長度與列舉、整數及小數精度，使用固定文化輸出可重現的值。
 * 每次只處理當前訊息的一個欄位。錯誤使用不包含原內容的固定診斷，由上層拒絕產生或分類為未知。
 * 使用邊界與維護：本檔沒有連線、時計、秘密、共享狀態或外部讀取。識別值、金額只在送件或回訊
 * 完整驗證的單次操作內使用。日期時間的物件由呼叫端先換算為臺灣本地業務時間，不採主機時區。
 */
using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace SpeechMessage.Invoicing.MofGateway.Mig41;

/// <summary>驗證及格式化 MIG 基礎資料元；各訊息以章節規定決定是否必要。</summary>
internal static class MigField
{
    /// <summary>核對 XML 合法字元與 Unicode 字元數，選填空字串仍可由呼叫端依規格准駁。</summary>
    internal static string Text(string value, int minimumLength, int maximumLength)
    {
        _ = XmlConvert.VerifyXmlChars(value);
        var count = 0;
        foreach (var rune in value.EnumerateRunes())
        {
            _ = rune;
            ++count;
            if (count > maximumLength)
            {
                throw new InvalidDataException("MIG 文字欄位超過允許長度。");
            }
        }

        if (count < minimumLength)
        {
            throw new InvalidDataException("MIG 文字欄位不足最小長度。");
        }

        return value;
    }

    /// <summary>依表 4-7，BAN 是 8 到 10 個數字；營業人或 B2C 特例另由各角色核對。</summary>
    internal static string Ban(string value) => Digits(value, 8, 10);

    /// <summary>檢核數字字元與文件定義長度，保留有意義的前導零。</summary>
    internal static string Digits(string value, int minimum, int maximum)
    {
        if (value.Length < minimum || value.Length > maximum || !value.All(char.IsAsciiDigit))
        {
            throw new InvalidDataException("MIG 數字識別欄位的長度或格式不符。");
        }

        return value;
    }

    /// <summary>依表 4-10 的英文大寫二碼及流水號八碼驗證發票號碼。</summary>
    internal static string InvoiceNumber(string value)
    {
        _ = Text(value, 10, 10);
        if (value.Length != 10)
        {
            throw new InvalidDataException("MIG 發票號碼必須使用 ASCII 字元。");
        }

        _ = Track(value[..2]);
        _ = Digits(value[2..], 8, 8);
        return value;
    }

    /// <summary>表 21-3、22-2 的字軌為兩個 ASCII 英文大寫字元。</summary>
    internal static string Track(string value) =>
        value.Length == 2 && value.All(char.IsAsciiLetterUpper) ? value
            : throw new InvalidDataException("MIG 字軌須為兩個英文大寫字元。");

    /// <summary>表 21-3、22-2 的期別以民國年三位、固定偶數月兩位表示。</summary>
    internal static string Period(string value)
    {
        _ = Digits(value, 5, 5);
        if (value[3..] is not ("02" or "04" or "06" or "08" or "10" or "12"))
        {
            throw new InvalidDataException("MIG 期別月份不符。");
        }

        return value;
    }

    /// <summary>依表 4-15 驗證臺灣日期的格式及實際日曆，不接受跳過該期的無效日期。</summary>
    internal static string Date(string value) =>
        DateOnly.TryParseExact(value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
            ? value
            : throw new InvalidDataException("MIG 日期不是有效的八位西元日期。");

    /// <summary>依表 4-16 驗證 xsd:time 的詞彙；時間帶若明示則必須是臺灣偏移。</summary>
    internal static string Time(string value)
    {
        var local = value.EndsWith("+08:00", StringComparison.Ordinal) ? value[..^6] : value;
        if (!TimeOnly.TryParseExact(local, "HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out _))
        {
            throw new InvalidDataException("MIG 時間格式不符或時區不是臺灣。");
        }

        return value;
    }

    /// <summary>依明確傳入的欄位上限檢查 XSD decimal 精度及非負規則，拒絕千分位、指數、四捨五入及溢位。</summary>
    internal static string DecimalText(string value, int totalDigits, int fractionDigits, bool nonNegative)
    {
        if (!decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out var parsed) || (nonNegative && parsed < 0))
        {
            throw new InvalidDataException("MIG 小數格式或正負不符。");
        }

        var absolute = value.AsSpan().TrimStart('+').TrimStart('-');
        var point = absolute.IndexOf('.');
        var significant = point < 0 ? absolute.TrimStart('0').Length :
            absolute[..point].TrimStart('0').Length + absolute[(point + 1)..].TrimEnd('0').Length;
        var scale = point < 0 ? 0 : absolute[(point + 1)..].TrimEnd('0').Length;
        if (significant > totalDigits || scale > fractionDigits ||
            absolute.IndexOfAnyExcept("0123456789.".AsSpan()) >= 0)
        {
            throw new InvalidDataException("MIG 小數精確度超過資料元上限。");
        }

        return value;
    }

    /// <summary>產生候選時輸出固定文化的非科學記號十進位文字，再交由整份訊息的驗證器檢查各上限。</summary>
    internal static string Format(decimal value) => value.ToString("0.############################", CultureInfo.InvariantCulture);

    /// <summary>全部明細與欄位都從可信操作建立；有值才在既定次序加入選填元素。</summary>
    internal static XElement? Optional(XNamespace schema, string name, string? value) =>
        value is null ? null : new XElement(schema + name, value);
}
