/*
 * 檔案整體說明
 * 目的與定位：產生 MIG 4.1 的 F0501 作廢、F0701 註銷、G0501 折讓作廢與 E0402 空白字軌訊息。
 * 主要功能與流程：呼叫端提供同賣方原票或原折讓的編號、日期及操作理由；依規格分別寫入原日期和操作日期。
 * E0402 使用已核對期別與區間，先檢查重疊與數量，再依固定順序產生；來源清單從不原地改寫。
 * 使用邊界與維護：僅轉換已授權的單次資料，不查詢或保留其來源，不開啟檔案、連線或計時器。
 * 入口只產生離線 XML 候選，不賦予實際傳輸資格。欄位不合法即停止，不回傳部分 XML 或把來源值寫入診斷。
 */
using System.Globalization;
using System.Xml.Linq;

namespace SpeechMessage.Invoicing.MofGateway.Mig41;

/// <summary>一筆使用臺灣日期與時間的作廢或註銷候選資料。不包含憑證及任何 I/O 擁有權。</summary>
/// <param name="Reference">原發票或原折讓編號；上層須用持久化識別載入。</param>
/// <param name="OriginalDate">原始發票或折讓的開立日期。</param>
/// <param name="BuyerId">此筆文件上的買方識別。</param>
/// <param name="SellerId">已驗證賣方的統編。</param>
/// <param name="OperationDate">本次實際執行日期。</param>
/// <param name="OperationTime">已換算臺灣時間的本次執行時刻。</param>
/// <param name="Reason">有長度限制的作廢或註銷理由。</param>
/// <param name="Remark">選填資料，只隨授權訊息發出。</param>
/// <param name="ApprovalNumber">F0501 專案作廢核准文號，僅在提供時寫入。</param>
internal sealed record MigReversal(string Reference, DateOnly OriginalDate, string BuyerId, string SellerId,
    DateOnly OperationDate, TimeOnly OperationTime, string Reason, string? Remark = null,
    string? ApprovalNumber = null)
{
    /// <summary>避免非訊息輸出將原文件編號或理由自動記錄。</summary>
    public override string ToString() => nameof(MigReversal);
}

/// <summary>一段固定大寫字軌下的起訖流水號，使用字串保存前導零。</summary>
/// <param name="Begin">八碼起號，含此筆。</param>
/// <param name="End">八碼迄號，含此筆。</param>
internal readonly record struct MigTrackRange(string Begin, string End);

/// <summary>提供輸入欄位已預先驗證的 MIG 訊息建構入口。</summary>
internal static class MigSimpleMessages
{
    /// <summary>依表 16-1／16-2 產生 F0501，原開立資料與本次作廢資料必須各自明確提供。</summary>
    internal static XElement CancelInvoice(MigNamespaces namespaces, MigReversal reversal)
    {
        var schema = namespaces.For("F0501");
        return new XElement(schema + "CancelInvoice",
            new XElement(schema + "CancelInvoiceNumber", MigField.InvoiceNumber(reversal.Reference)),
            new XElement(schema + "InvoiceDate", Date(reversal.OriginalDate)),
            new XElement(schema + "BuyerId", MigField.Ban(reversal.BuyerId)),
            new XElement(schema + "SellerId", MigField.Ban(reversal.SellerId)),
            new XElement(schema + "CancelDate", Date(reversal.OperationDate)),
            new XElement(schema + "CancelTime", Time(reversal.OperationTime)),
            new XElement(schema + "CancelReason", MigField.Text(reversal.Reason, 1, 20)),
            Optional(schema, "ReturnTaxDocumentNumber", reversal.ApprovalNumber, 60),
            Optional(schema, "Remark", reversal.Remark, 200));
    }

    /// <summary>依表 17-1／17-2 產生 F0701，保持原號和原日期，業務可否註銷由核心判斷。</summary>
    internal static XElement VoidInvoice(MigNamespaces namespaces, MigReversal reversal)
    {
        var schema = namespaces.For("F0701");
        return new XElement(schema + "VoidInvoice",
            new XElement(schema + "VoidInvoiceNumber", MigField.InvoiceNumber(reversal.Reference)),
            new XElement(schema + "InvoiceDate", Date(reversal.OriginalDate)),
            new XElement(schema + "BuyerId", MigField.Ban(reversal.BuyerId)),
            new XElement(schema + "SellerId", MigField.Ban(reversal.SellerId)),
            new XElement(schema + "VoidDate", Date(reversal.OperationDate)),
            new XElement(schema + "VoidTime", Time(reversal.OperationTime)),
            new XElement(schema + "VoidReason", MigField.Text(reversal.Reason, 1, 20)),
            Optional(schema, "Remark", reversal.Remark, 200));
    }

    /// <summary>依表 19-1／19-2，以賣方型態 2 產生 G0501，保留原折讓號碼與日期。</summary>
    internal static XElement CancelAllowance(MigNamespaces namespaces, MigReversal reversal)
    {
        var schema = namespaces.For("G0501");
        return new XElement(schema + "CancelAllowance",
            new XElement(schema + "CancelAllowanceNumber", MigField.Text(reversal.Reference, 1, 16)),
            new XElement(schema + "AllowanceType", "2"),
            new XElement(schema + "AllowanceDate", Date(reversal.OriginalDate)),
            new XElement(schema + "BuyerId", MigField.Ban(reversal.BuyerId)),
            new XElement(schema + "SellerId", MigField.Ban(reversal.SellerId)),
            new XElement(schema + "CancelDate", Date(reversal.OperationDate)),
            new XElement(schema + "CancelTime", Time(reversal.OperationTime)),
            new XElement(schema + "CancelReason", MigField.Text(reversal.Reason, 1, 20)),
            Optional(schema, "Remark", reversal.Remark, 200));
    }

    /// <summary>依表 21-1 至 21-5 產生 E0402，範圍須完整且不重疊，沒有送件或重送行為。</summary>
    internal static XElement UnusedTracks(MigNamespaces namespaces, string headBan, string branchBan,
        string invoiceType, string period, string track, IReadOnlyList<MigTrackRange> ranges)
    {
        var schema = namespaces.For("E0402");
        if (invoiceType is not ("07" or "08") || ranges.Count is < 1 or > 10000)
        {
            throw new InvalidDataException("MIG 空白字軌類別或明細筆數不符。");
        }

        var candidates = ranges
            .Select(range => new MigTrackRange(MigField.Digits(range.Begin, 8, 8), MigField.Digits(range.End, 8, 8)))
            .OrderBy(range => range.Begin, StringComparer.Ordinal)
            .ToArray();
        string? previousEnd = null;
        var details = new XElement(schema + "Details");
        foreach (var range in candidates)
        {
            if (string.CompareOrdinal(range.Begin, range.End) > 0 ||
                (previousEnd is not null && string.CompareOrdinal(range.Begin, previousEnd) <= 0))
            {
                throw new InvalidDataException("MIG 空白字軌重疊或起訖不符。");
            }

            details.Add(new XElement(schema + "BranchTrackBlankItem",
                new XElement(schema + "InvoiceBeginNo", range.Begin),
                new XElement(schema + "InvoiceEndNo", range.End)));
            previousEnd = range.End;
        }

        return new XElement(schema + "BranchTrackBlank",
            new XElement(schema + "Main",
                new XElement(schema + "HeadBan", MigField.Ban(headBan)),
                new XElement(schema + "BranchBan", MigField.Ban(branchBan)),
                new XElement(schema + "InvoiceType", invoiceType),
                new XElement(schema + "YearMonth", MigField.Period(period)),
                new XElement(schema + "InvoiceTrack", MigField.Track(track))),
            details);
    }

    /// <summary>以表 4-15 的日期詞彙輸出呼叫端已核對的臺灣業務日期。</summary>
    private static string Date(DateOnly value) => value.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

    /// <summary>表 4-16 以臺灣本地時間，保留來源提供的秒以下精度。</summary>
    private static string Time(TimeOnly value) => value.ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture);

    /// <summary>驗證允許為空的選填資料；缺項對應不產生 XML 節點。</summary>
    private static XElement? Optional(XNamespace schema, string name, string? value, int maximum) =>
        value is null ? null : new XElement(schema + name, MigField.Text(value, 0, maximum));
}
