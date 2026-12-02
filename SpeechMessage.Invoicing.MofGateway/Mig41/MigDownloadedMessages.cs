/*
 * 檔案整體說明
 * 目的與定位：讀取 MIG 4.1 第貳拾貳章配號與第貳拾伍章中獎清冊，有效候選才可交上層使用。
 * 主要功能與流程：按指定命名空間與規格順序解析配號起迄及清冊種類、期間與中獎列；
 * 驗證當次授權的配號或總公司識別、清冊總量、日期及重複列。回傳不可變候選，格式不符則為未知。
 * 使用邊界與維護：外部檔案不受信。呼叫端持有串流並負責來源與賣方授權。只保存對接和追溯所需的
 * 發票識別與獎金，不從清冊候選回傳載具、隨機碼、買方或賣方聯絡資料，也不保留原始 XML。
 * 解析器不寫資料、不連網、沒有共享狀態。測試使用合成資料驗證四種清冊及未知格式拒絕發布。
 */
using System.Collections.Immutable;
using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace SpeechMessage.Invoicing.MofGateway.Mig41;

/// <summary>同一次核定配號匯入的已驗證範圍，字軌與起迄流水號共同識別範圍。</summary>
/// <param name="InvoiceType">07 一般或 08 特種稅額。</param>
/// <param name="Period">五碼民國雙月期別。</param>
/// <param name="Track">兩碼大寫字軌。</param>
/// <param name="Begin">八碼起始號。</param>
/// <param name="End">八碼結束號。</param>
/// <param name="Booklets">來源檔案的本組數。</param>
internal sealed record MigAssignedRange(string InvoiceType, string Period, string Track, string Begin,
    string End, long Booklets);

/// <summary>完成格式驗證的中獎清冊候選。應用程式另需核對每筆發票所屬賣方後才可發布。</summary>
/// <param name="Period">來源表頭的雙月期別。</param>
/// <param name="ListType">A、Y、Z 或 X 的清冊型態。</param>
/// <param name="ClaimBegin">臺灣領獎開始日。</param>
/// <param name="ClaimEnd">臺灣領獎結束日。</param>
/// <param name="Rows">不可變的完整清冊明細。</param>
internal sealed record MigAwardList(string Period, string ListType, DateOnly ClaimBegin, DateOnly ClaimEnd,
    ImmutableArray<MigAwardLine> Rows);

/// <summary>具備來源穩定識別及獎金的候選列，不保存買方或載具資料。</summary>
/// <param name="SellerBan">來源列的賣方統編，只供同一授權範圍比對。</param>
/// <param name="InvoiceNumber">含字軌原發票號碼。</param>
/// <param name="InvoiceDate">臺灣開立日期。</param>
/// <param name="PrizeType">來源獎別資料元。</param>
/// <param name="PrizeAmount">來源的整數新臺幣獎金。</param>
internal sealed record MigAwardLine(string SellerBan, string InvoiceNumber, string InvoiceDate,
    string PrizeType, long PrizeAmount)
{
    /// <summary>例外與追蹤只顯示型別，避免帶進可對應的發票資料。</summary>
    public override string ToString() => nameof(MigAwardLine);
}

/// <summary>依 MIG 文件格式讀取配號或中獎候選，關聯不明時整份視為未知。</summary>
internal static class MigDownloadedMessages
{
    /// <summary>表 22-1 與該章資料元表：只接受授權營業人的一段正向含首尾範圍。</summary>
    internal static MigAssignedRange? ReadAssignedRange(Stream source, XNamespace schema, string expectedBan)
    {
        try
        {
            using var fields = new MigElements(MigXml.Read(source, schema + "InvoiceAssignNo"));
            var ban = MigField.Digits(MigXml.Value(fields.Required("Ban")), 8, 8);
            var invoiceType = MigXml.Value(fields.Required("InvoiceType"));
            MigInvoiceMessage.RequireEnum(invoiceType, "07", "08");
            var period = MigField.Period(MigXml.Value(fields.Required("YearMonth")));
            var track = MigField.Track(MigXml.Value(fields.Required("InvoiceTrack")));
            var begin = MigField.Digits(MigXml.Value(fields.Required("InvoiceBeginNo")), 8, 8);
            var end = MigField.Digits(MigXml.Value(fields.Required("InvoiceEndNo")), 8, 8);
            var booklets = ReadAmount(fields.Required("InvoiceBooklet"), 10);
            fields.Complete();
            return string.Equals(ban, expectedBan, StringComparison.Ordinal) &&
                string.CompareOrdinal(begin, end) <= 0 ? new(invoiceType, period, track, begin, end, booklets) : null;
        }
        catch (Exception error) when (error is XmlException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>依表 25-1 至 25-5 完整驗證該授權總公司的清冊，總筆數或獎金不合時不發布。</summary>
    internal static MigAwardList? ReadAwardList(Stream source, XNamespace schema, string expectedHeadBan)
    {
        try
        {
            using var groups = new MigElements(MigXml.Read(source, schema + "Award"));
            using var main = new MigElements(groups.Required("Main"));
            var headBan = MigField.Digits(MigXml.Value(main.Required("HeadBan")), 8, 8);
            if (!string.Equals(headBan, expectedHeadBan, StringComparison.Ordinal))
            {
                return null;
            }

            var period = MigField.Period(MigXml.Value(main.Required("YearMonth")));
            var listType = MigXml.Value(main.Required("AwardListType"));
            MigInvoiceMessage.RequireEnum(listType, "A", "Y", "Z", "X");
            var count = ReadAmount(main.Required("TotalRecordCnt"), 7);
            var amount = ReadAmount(main.Required("TotalPrizeAmount"), 15);
            var begin = ReadRocDate(main.Required("RecAwardBegin"));
            var end = ReadRocDate(main.Required("RecAwardEnd"));
            main.Complete();
            if (count is < 1 or > 9999 || begin > end)
            {
                return null;
            }

            var rows = ReadAwardRows(groups.Required("Details"), (int)count, amount);
            groups.Complete();
            return rows.IsDefault ? null : new(period, listType, begin, end, rows);
        }
        catch (Exception error) when (error is XmlException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>以內含賣方、發票號及開立日作為清冊來源識別。合法同號的不同賣方仍為不同列。</summary>
    private static ImmutableArray<MigAwardLine> ReadAwardRows(XElement details, int expectedCount, long expectedAmount)
    {
        using var fields = new MigElements(details);
        var rows = ImmutableArray.CreateBuilder<MigAwardLine>(expectedCount);
        var identities = new HashSet<(string, string, string)>();
        long amount = 0;
        while (fields.Optional("PrizeInvoice") is { } element)
        {
            var row = ReadAwardRow(element);
            if (rows.Count == expectedCount || !identities.Add((row.SellerBan, row.InvoiceNumber, row.InvoiceDate)))
            {
                return default;
            }

            rows.Add(row);
            amount += row.PrizeAmount;
        }

        fields.Complete();
        return rows.Count == expectedCount && amount == expectedAmount ? rows.MoveToImmutable() : default;
    }

    /// <summary>表 25-5：核對單筆中獎項目；消費者、載具等欄位只驗證，禁止保留到結果。</summary>
    private static MigAwardLine ReadAwardRow(XElement element)
    {
        using var row = new MigElements(element);
        var track = MigField.Track(MigXml.Value(row.Required("InvTrack")));
        var number = MigField.InvoiceNumber(MigXml.Value(row.Required("InvoiceNumber")));
        if (!number.StartsWith(track, StringComparison.Ordinal))
        {
            throw new InvalidDataException("MIG 清冊字軌與發票號碼不符。");
        }

        var date = MigField.Date(MigXml.Value(row.Required("InvoiceDate")));
        if (MigInvoiceMessage.OptionalValue(row, "InvoiceTime") is { } time)
        {
            _ = MigField.Time(time);
        }

        var seller = row.Required("Seller");
        _ = MigParty.Validate(seller, seller: true, roleRemark: true);
        var sellerBan = MigXml.Value(seller.Element(seller.Name.Namespace + "Identifier")!);
        var buyer = MigField.Ban(MigXml.Value(row.Required("BuyerId")));
        _ = MigField.DecimalText(MigXml.Value(row.Required("TotalAmount")), 20, 7, false);
        if (MigInvoiceMessage.OptionalValue(row, "CarrierType") is { } type)
        {
            if (type.Length != 6 || !type.All(char.IsAsciiLetterOrDigit))
            {
                throw new InvalidDataException("MIG 清冊載具種類格式不符。");
            }
        }

        MigInvoiceMessage.CheckOptionalText(row, "CarrierTypeName", 60);
        MigInvoiceMessage.CheckOptionalText(row, "CarrierId1", 400);
        MigInvoiceMessage.CheckOptionalText(row, "CarrierId2", 400);
        var random = MigInvoiceMessage.OptionalValue(row, "RandomNumber");
        if (random is not null || buyer == "0000000000")
        {
            _ = MigField.Digits(random ?? "", 4, 4);
        }

        var prizeType = MigField.Text(MigXml.Value(row.Required("PrizeType")), 1, 1);
        var amount = ReadAmount(row.Required("PrizeAmount"), 10);
        MigInvoiceMessage.RequireEnum(MigXml.Value(row.Required("DepositMark")), "Y", "N");
        MigInvoiceMessage.RequireEnum(MigXml.Value(row.Required("RedeemDataType")), "A", "B", "C", "D", "E", "F", "X", "Y");
        MigInvoiceMessage.RequireEnum(MigXml.Value(row.Required("PrizeDataSource")), "10", "40");
        MigInvoiceMessage.RequireEnum(MigXml.Value(row.Required("PrintType")), "T7", "T8");
        row.Complete();
        return new(sellerBan, number, date, prizeType, amount);
    }

    /// <summary>按表中的完整長度讀取非負整數。固定字元集及有界長度確保轉換不溢位。</summary>
    private static long ReadAmount(XElement element, int maximumDigits)
    {
        var value = MigField.Digits(MigXml.Value(element), 1, maximumDigits);
        return long.Parse(value, CultureInfo.InvariantCulture);
    }

    /// <summary>檢查來源民國年月日的實際日曆有效性，轉換後供臺灣業務流程比對。</summary>
    private static DateOnly ReadRocDate(XElement element)
    {
        var value = MigField.Digits(MigXml.Value(element), 7, 7);
        var year = int.Parse(value.AsSpan(0, 3), CultureInfo.InvariantCulture) + 1911;
        return DateOnly.TryParseExact(year.ToString("D4", CultureInfo.InvariantCulture) + value[3..],
            "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : throw new InvalidDataException("MIG 清冊領獎日期無效。");
    }
}
