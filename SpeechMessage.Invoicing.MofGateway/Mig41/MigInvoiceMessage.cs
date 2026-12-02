/*
 * 檔案整體說明
 * 目的與定位：產生 MIG 4.1 F0401 的國內新臺幣發票存證訊息，並驗證同一組受支援資料元。
 * 主要功能與流程：單次操作傳入已核對的參與方、開立時間、載具或捐贈選擇及明細和彙總。
 * 依表 15-1 產生固定順序，驗證器再逐組消費 XML，確認身分型態、欄位長度、小數精度及明細識別。
 * 使用邊界與維護：以設定中的命名空間識別文件，沒有設定時拒絕產生。所有資料留在當次操作，
 * 呼叫端不得跨賣方組合或在轉換期間改寫明細。此檔無持久化、共享資料、I/O 或計時器；
 * 失敗不發布部分文件，固定錯誤訊息不包含參與方、載具或金額。以合成 Golden 與反例測試核對。
 */
using System.Globalization;
using System.Xml.Linq;

namespace SpeechMessage.Invoicing.MofGateway.Mig41;

/// <summary>已從同一授權範圍取得的單次交易角色資料。</summary>
/// <param name="Identifier">營業人的統編，或 B2C 買方的十個零。</param>
/// <param name="Name">營業人名稱，或為全民稽核用途提供的消費者名稱或識別碼。</param>
/// <param name="Address">賣方必填，買方只在已允許使用時傳入。</param>
internal sealed record MigParty(string Identifier, string Name, string? Address = null)
{
    /// <summary>避免診斷透過記錄型別的預設輸出包含角色資料。</summary>
    public override string ToString() => nameof(MigParty);

    /// <summary>依表 4-2 寫角色必要欄位及地址；名稱與地址不進診斷。</summary>
    internal XElement Write(XNamespace ns, string name) =>
        new(ns + name, new XElement(ns + "Identifier", Identifier), new XElement(ns + "Name", Name),
            MigField.Optional(ns, "Address", Address));

    /// <summary>依表 4-2、4-7 驗證角色形狀並回傳是否為消費者；兩種角色不得以空值互換。</summary>
    internal static bool Validate(XElement element, bool seller, bool roleRemark)
    {
        using var fields = new MigElements(element);
        var id = MigXml.Value(fields.Required("Identifier"));
        var name = MigField.Text(MigXml.Value(fields.Required("Name")), 1, 60);
        var consumer = !seller && id == "0000000000";
        if (!consumer)
        {
            _ = MigField.Digits(id, 8, 8);
        }
        else if (name is "0" or "00" or "000" or "0000")
        {
            throw new InvalidDataException("MIG 消費者名稱或識別碼不符。");
        }

        if (seller)
        {
            _ = MigField.Text(MigXml.Value(fields.Required("Address")), 1, 100);
        }
        else
        {
            MigInvoiceMessage.CheckOptionalText(fields, "Address", 100);
        }

        MigInvoiceMessage.CheckOptionalText(fields, "PersonInCharge", 30);
        MigInvoiceMessage.CheckOptionalText(fields, "TelephoneNumber", 26);
        MigInvoiceMessage.CheckOptionalText(fields, "FacsimileNumber", 26);
        MigInvoiceMessage.CheckOptionalText(fields, "EmailAddress", 400);
        MigInvoiceMessage.CheckOptionalText(fields, "CustomerNumber", 20);
        if (roleRemark && fields.Optional("RoleRemark") is { } remark)
        {
            _ = MigField.Text(MigXml.Value(remark), 40, 40);
        }

        fields.Complete();
        return consumer;
    }
}

/// <summary>F0401 單次開立的主檔及已選定的交付資訊。時間已由呼叫端轉為臺灣業務時間。</summary>
/// <param name="Number">權威開立服務配給本張發票的號碼。</param>
/// <param name="Date">臺灣開立日期。</param>
/// <param name="Time">臺灣開立時刻。</param>
/// <param name="Seller">本次已驗證的賣方資料。</param>
/// <param name="Buyer">本次已確認可使用的買方資料。</param>
/// <param name="Type">07 一般稅額，08 特種稅額。</param>
/// <param name="Print">是否印製電子發票證明聯。</param>
/// <param name="Donation">選擇直接捐贈時的捐贈碼或受捐贈對象統編。</param>
/// <param name="CarrierType">手機條碼或自然人憑證的代碼。</param>
/// <param name="CarrierId1">載具顯碼，只隨本訊息輸出。</param>
/// <param name="CarrierId2">載具隱碼，只隨本訊息輸出。</param>
/// <param name="RandomNumber">開立服務於交易當下產生的四位數防偽碼。</param>
/// <param name="ZeroTaxReason">零稅率時依表 4-19 提供原因。</param>
internal sealed record MigInvoiceHeader(string Number, DateOnly Date, TimeOnly Time, MigParty Seller,
    MigParty Buyer, string Type, bool Print, string? Donation = null, string? CarrierType = null,
    string? CarrierId1 = null, string? CarrierId2 = null, string? RandomNumber = null, string? ZeroTaxReason = null)
{
    /// <summary>只顯示資料分類，避免寫入發票、買方或載具內容。</summary>
    public override string ToString() => nameof(MigInvoiceHeader);
}

/// <summary>代表明細的權威排列序號、品名、數量、單價及金額；同名商品可各有不同序號。</summary>
/// <param name="Sequence">本張發票中的穩定明細序號。</param>
/// <param name="Description">商品品名。</param>
/// <param name="Quantity">交易數量。</param>
/// <param name="UnitPrice">權威金額明細的單價。</param>
/// <param name="TaxType">本列適用課稅別。</param>
/// <param name="Amount">權威金額明細的金額。</param>
/// <param name="Unit">選填計量單位。</param>
internal sealed record MigInvoiceItem(string Sequence, string Description, decimal Quantity, decimal UnitPrice,
    string TaxType, decimal Amount, string? Unit = null)
{
    /// <summary>不將品名或金額帶進一般物件診斷。</summary>
    public override string ToString() => nameof(MigInvoiceItem);
}

/// <summary>F0401 的新臺幣彙總金額與稅率，由核心業務服務確認後傳給轉換層。</summary>
/// <param name="Sales">應稅銷售額合計。</param>
/// <param name="TaxFree">免稅銷售額合計。</param>
/// <param name="ZeroRated">零稅率銷售額合計。</param>
/// <param name="TaxType">彙總課稅別。</param>
/// <param name="TaxRate">千分位精度的適用稅率。</param>
/// <param name="Tax">營業稅額。</param>
/// <param name="Total">發票總計。</param>
/// <param name="Discount">有獨立折扣註記時的折扣金額。</param>
internal sealed record MigInvoiceAmount(decimal Sales, decimal TaxFree, decimal ZeroRated, string TaxType,
    decimal TaxRate, decimal Tax, decimal Total, decimal? Discount = null)
{
    /// <summary>不從一般物件診斷輸出交易金額。</summary>
    public override string ToString() => nameof(MigInvoiceAmount);
}

/// <summary>按 MIG 4.1 第拾伍章讀寫 F0401，輸出只供目前這次送件候選使用。</summary>
internal static class MigInvoiceMessage
{
    /// <summary>產生欄位順序固定的完整候選，驗證後才傳回；不接觸送件端點或金鑰。</summary>
    internal static XElement Write(MigNamespaces namespaces, MigInvoiceHeader header,
        IReadOnlyList<MigInvoiceItem> items, MigInvoiceAmount amount)
    {
        var ns = namespaces.For("F0401");
        if (items.Count is < 1 or > 9999)
        {
            throw new InvalidDataException("MIG 發票明細筆數不符。");
        }

        // 表 15-1、15-3：固定主檔次序，選填欄不應佔用其他資料元。
        var root = new XElement(ns + "Invoice",
            new XElement(ns + "Main",
                new XElement(ns + "InvoiceNumber", header.Number),
                new XElement(ns + "InvoiceDate", header.Date.ToString("yyyyMMdd", CultureInfo.InvariantCulture)),
                new XElement(ns + "InvoiceTime", header.Time.ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture)),
                header.Seller.Write(ns, "Seller"), header.Buyer.Write(ns, "Buyer"),
                new XElement(ns + "InvoiceType", header.Type),
                new XElement(ns + "DonateMark", header.Donation is null ? "0" : "1"),
                MigField.Optional(ns, "CarrierType", header.CarrierType),
                MigField.Optional(ns, "CarrierId1", header.CarrierId1),
                MigField.Optional(ns, "CarrierId2", header.CarrierId2),
                new XElement(ns + "PrintMark", header.Print ? "Y" : "N"),
                MigField.Optional(ns, "NPOBAN", header.Donation),
                MigField.Optional(ns, "RandomNumber", header.RandomNumber),
                MigField.Optional(ns, "ZeroTaxRateReason", header.ZeroTaxReason)),
            new XElement(ns + "Details", items.Select(item => WriteItem(ns, item))),
            new XElement(ns + "Amount",
                Number(ns, "SalesAmount", amount.Sales), Number(ns, "FreeTaxSalesAmount", amount.TaxFree),
                Number(ns, "ZeroTaxSalesAmount", amount.ZeroRated), new XElement(ns + "TaxType", amount.TaxType),
                Number(ns, "TaxRate", amount.TaxRate), Number(ns, "TaxAmount", amount.Tax),
                Number(ns, "TotalAmount", amount.Total),
                amount.Discount is { } discount ? Number(ns, "DiscountAmount", discount) : null));
        Validate(namespaces, root);
        return root;
    }

    /// <summary>拒絕不完整、錯序、錯命名空間或重複明細的文件，包括上層產生的候選。</summary>
    internal static void Validate(MigNamespaces namespaces, XElement root)
    {
        if (root.Name != namespaces.For("F0401") + "Invoice")
        {
            throw new InvalidDataException("MIG 開立發票根元素或命名空間不符。");
        }

        using var fields = new MigElements(root);
        var zeroTaxReason = ValidateHeader(fields.Required("Main"));
        ValidateDetails(fields.Required("Details"));
        ValidateAmount(fields.Required("Amount"), zeroTaxReason);
        fields.Complete();
    }

    /// <summary>表 15-3 主檔欄位須按次序出現，並依列印和捐贈選擇核對載具與隨機碼。</summary>
    private static bool ValidateHeader(XElement main)
    {
        using var fields = new MigElements(main);
        _ = MigField.InvoiceNumber(MigXml.Value(fields.Required("InvoiceNumber")));
        _ = MigField.Date(MigXml.Value(fields.Required("InvoiceDate")));
        _ = MigField.Time(MigXml.Value(fields.Required("InvoiceTime")));
        _ = MigParty.Validate(fields.Required("Seller"), seller: true, roleRemark: true);
        var isConsumer = MigParty.Validate(fields.Required("Buyer"), seller: false, roleRemark: true);
        CheckOptionalEnum(fields, "BuyerRemark", "1", "2", "3", "4");
        CheckOptionalText(fields, "MainRemark", 200);
        CheckOptionalEnum(fields, "CustomsClearanceMark", "1", "2");
        CheckOptionalText(fields, "Category", 2);
        CheckOptionalText(fields, "RelateNumber", 20);
        RequireEnum(MigXml.Value(fields.Required("InvoiceType")), "07", "08");
        CheckOptionalEnum(fields, "GroupMark", "*");
        var donate = MigXml.Value(fields.Required("DonateMark"));
        RequireEnum(donate, "0", "1");
        var carrierType = OptionalValue(fields, "CarrierType");
        var carrierId1 = OptionalValue(fields, "CarrierId1");
        var carrierId2 = OptionalValue(fields, "CarrierId2");
        var print = MigXml.Value(fields.Required("PrintMark"));
        RequireEnum(print, "Y", "N");
        var donation = OptionalValue(fields, "NPOBAN");
        var random = OptionalValue(fields, "RandomNumber");
        if (donate == "1" && (print == "Y" || donation is null) || donate == "0" && donation is not null)
        {
            throw new InvalidDataException("MIG 捐贈與列印資料不符。");
        }

        if (donation is not null)
        {
            _ = MigField.Digits(donation, 3, 8);
        }

        ValidateCarrier(carrierType, carrierId1, carrierId2, print);
        if (random is not null || isConsumer)
        {
            _ = MigField.Digits(random ?? "", 4, 4);
        }

        CheckOptionalEnum(fields, "BondedAreaConfirm", "1", "2", "3", "4");
        var reason = OptionalValue(fields, "ZeroTaxRateReason");
        if (reason is not null)
        {
            RequireEnum(reason, "71", "72", "73", "74", "75", "76", "77", "78", "79");
        }

        CheckOptionalText(fields, "Reserved1", 20);
        CheckOptionalText(fields, "Reserved2", 100);
        fields.Complete();
        return reason is not null;
    }

    /// <summary>表 4-13、15-3：送件只支援目前計畫允許的兩種載具，三個欄位一起存在並不得夾空白。</summary>
    private static void ValidateCarrier(string? type, string? first, string? second, string print)
    {
        if (type is null && first is null && second is null)
        {
            return;
        }

        if (type is not ("3J0002" or "CQ0001") || print == "Y" || first is null || second is null ||
            first.Length != first.Trim().Length || second.Length != second.Trim().Length)
        {
            throw new InvalidDataException("MIG 載具與列印欄位不符。");
        }

        _ = MigField.Text(first, 1, 400);
        _ = MigField.Text(second, 1, 400);
    }

    /// <summary>依表 15-5 產生一筆明細。以權威序號保存同名商品的差異。</summary>
    private static XElement WriteItem(XNamespace ns, MigInvoiceItem item) =>
        new(ns + "ProductItem", new XElement(ns + "Description", item.Description),
            Number(ns, "Quantity", item.Quantity), MigField.Optional(ns, "Unit", item.Unit),
            Number(ns, "UnitPrice", item.UnitPrice), new XElement(ns + "TaxType", item.TaxType),
            Number(ns, "Amount", item.Amount), new XElement(ns + "SequenceNumber", item.Sequence));

    /// <summary>表 15-4、15-5：逐筆讀取且限制明細總數，重複識別不能發布整份 XML。</summary>
    private static void ValidateDetails(XElement details)
    {
        using var rows = new MigElements(details);
        var identities = new HashSet<string>(StringComparer.Ordinal);
        while (rows.Optional("ProductItem") is { } row)
        {
            using var fields = new MigElements(row);
            _ = MigField.Text(MigXml.Value(fields.Required("Description")), 1, 500);
            _ = MigField.DecimalText(MigXml.Value(fields.Required("Quantity")), 20, 7, false);
            CheckOptionalText(fields, "Unit", 6);
            _ = MigField.DecimalText(MigXml.Value(fields.Required("UnitPrice")), 20, 7, false);
            RequireEnum(MigXml.Value(fields.Required("TaxType")), "1", "2", "3", "4");
            _ = MigField.DecimalText(MigXml.Value(fields.Required("Amount")), 20, 7, false);
            var identity = MigField.Text(MigXml.Value(fields.Required("SequenceNumber")), 1, 4);
            if (identities.Count >= 9999 || !identities.Add(identity))
            {
                throw new InvalidDataException("MIG 發票明細筆數或排列序號不符。");
            }

            CheckOptionalText(fields, "Remark", 120);
            CheckOptionalText(fields, "RelateNumber", 50);
            fields.Complete();
        }

        rows.Complete();
        if (identities.Count == 0)
        {
            throw new InvalidDataException("MIG 開立發票須含至少一筆明細。");
        }
    }

    /// <summary>表 15-6：本計畫的新臺幣彙總均為非負整數，稅率依表 4-18 的列舉核對。</summary>
    private static void ValidateAmount(XElement amount, bool zeroTaxReason)
    {
        using var fields = new MigElements(amount);
        ReadWholeAmount(fields, "SalesAmount");
        ReadWholeAmount(fields, "FreeTaxSalesAmount");
        ReadWholeAmount(fields, "ZeroTaxSalesAmount");
        var taxType = MigXml.Value(fields.Required("TaxType"));
        RequireEnum(taxType, "1", "2", "3", "4", "9");
        if (taxType == "2" && !zeroTaxReason)
        {
            throw new InvalidDataException("MIG 零稅率發票須提供原因。");
        }

        var rate = MigField.DecimalText(MigXml.Value(fields.Required("TaxRate")), 4, 3, true);
        if (decimal.Parse(rate, CultureInfo.InvariantCulture) is not (0m or 0.01m or 0.02m or 0.05m or 0.15m or 0.25m))
        {
            throw new InvalidDataException("MIG 稅率超出允許範圍。");
        }

        ReadWholeAmount(fields, "TaxAmount");
        ReadWholeAmount(fields, "TotalAmount");
        if (fields.Optional("DiscountAmount") is { } discount)
        {
            _ = MigField.DecimalText(MigXml.Value(discount), 20, 0, true);
        }

        fields.Complete();
    }

    /// <summary>讀取並檢查已由業務計算的正整數或零金額，不在協定層四捨五入。</summary>
    internal static void ReadWholeAmount(MigElements fields, string name) =>
        _ = MigField.DecimalText(MigXml.Value(fields.Required(name)), 20, 0, true);

    /// <summary>以 XML 十進位詞彙建立欄位，精度和是否可負由各訊息的檢查決定。</summary>
    internal static XElement Number(XNamespace ns, string name, decimal value) => new(ns + name, MigField.Format(value));

    /// <summary>檢核已存在的選填文字欄，空字串依資料元規定處理。</summary>
    internal static void CheckOptionalText(MigElements fields, string name, int maximum)
    {
        if (OptionalValue(fields, name) is { } value)
        {
            _ = MigField.Text(value, 0, maximum);
        }
    }

    /// <summary>讀出目前位置的單值選填資料元。</summary>
    internal static string? OptionalValue(MigElements fields, string name) =>
        fields.Optional(name) is { } element ? MigXml.Value(element) : null;

    /// <summary>檢核存在的選填列舉，未知值以固定診斷拒絕。</summary>
    private static void CheckOptionalEnum(MigElements fields, string name, params string[] allowed)
    {
        if (OptionalValue(fields, name) is { } value)
        {
            RequireEnum(value, allowed);
        }
    }

    /// <summary>以規格中的字元及大小寫核對列舉，不使用文化轉換或回顯服務輸入。</summary>
    internal static void RequireEnum(string value, params string[] allowed)
    {
        if (!allowed.Contains(value, StringComparer.Ordinal))
        {
            throw new InvalidDataException("MIG 列舉欄位值不符。");
        }
    }
}
