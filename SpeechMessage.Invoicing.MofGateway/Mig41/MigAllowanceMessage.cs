/*
 * 檔案整體說明
 * 目的與定位：依 MIG 4.1 第拾捌章建立國內新臺幣的 G0401 賣方折讓證明單。
 * 主要功能與流程：接收核心核准的折讓與原發票引用，按表 18-1 的順序寫出主檔、
 * 交易項目、彙總，驗證之後傳回完整候選。折讓種類固定 2，原始買賣方識別可按規格選填。
 * 使用邊界與維護：金額、資料權限及原發票歸屬由核心確認，轉換層不代替同意或狀態判斷。
 * 目前操作獨自擁有候選，不跨操作快取、不開啟連線、檔案或計時器。格式失敗不發布任何
 * 部分文件，也不把原發票與交易內容放入例外。固定種類及選填角色由離線逐元素測試驗證。
 */
using System.Globalization;
using System.Xml.Linq;

namespace SpeechMessage.Invoicing.MofGateway.Mig41;

/// <summary>從同一賣方權限與原發票範圍取得的 G0401 主檔。</summary>
/// <param name="Number">權威業務服務保留的原折讓證明單號碼。</param>
/// <param name="Date">本次折讓的臺灣日期。</param>
/// <param name="Seller">此折讓文件的賣方。</param>
/// <param name="Buyer">此折讓文件的買方。</param>
/// <param name="OriginalSellerId">原發票賣方統編，僅於表 18-3 所載情況提供。</param>
/// <param name="OriginalBuyerId">原發票買方統編，僅於表 18-3 所載情況提供。</param>
internal sealed record MigAllowanceHeader(string Number, DateOnly Date, MigParty Seller, MigParty Buyer,
    string? OriginalSellerId = null, string? OriginalBuyerId = null)
{
    /// <summary>保護角色識別與原始折讓號碼，避免被一般記錄輸出。</summary>
    public override string ToString() => nameof(MigAllowanceHeader);
}

/// <summary>可追溯至同一賣方已核准原發票的折讓明細，所有金額由業務層提供。</summary>
/// <param name="OriginalDate">原發票臺灣開立日期。</param>
/// <param name="OriginalNumber">原發票號碼。</param>
/// <param name="OriginalSequence">選填的原發票排列序號。</param>
/// <param name="Description">原交易商品項目名稱。</param>
/// <param name="Quantity">本次折讓量。</param>
/// <param name="UnitPrice">由業務確認的單價。</param>
/// <param name="Amount">本次折讓不含稅金額。</param>
/// <param name="Tax">此筆折讓營業稅額。</param>
/// <param name="Sequence">此折讓證明單內的權威排列序號。</param>
/// <param name="TaxType">單項課稅別。</param>
/// <param name="Unit">選填的單位。</param>
internal sealed record MigAllowanceItem(DateOnly OriginalDate, string OriginalNumber, string? OriginalSequence,
    string Description, decimal Quantity, decimal UnitPrice, decimal Amount, decimal Tax, string Sequence,
    string TaxType, string? Unit = null)
{
    /// <summary>避免摘要或錯誤記錄印出原發票號碼與金額。</summary>
    public override string ToString() => nameof(MigAllowanceItem);
}

/// <summary>G0401 訊息的資料元轉換；不修改折讓或原發票狀態。</summary>
internal static class MigAllowanceMessage
{
    /// <summary>表 18-1 至 18-6：產生完整候選，檢核明細序號與影響金額的格式後才傳回。</summary>
    internal static XElement Write(MigNamespaces namespaces, MigAllowanceHeader header,
        IReadOnlyList<MigAllowanceItem> items, decimal tax, decimal total)
    {
        var ns = namespaces.For("G0401");
        if (items.Count is < 1 or > 9999)
        {
            throw new InvalidDataException("MIG 折讓明細筆數不符。");
        }

        var root = new XElement(ns + "Allowance",
            new XElement(ns + "Main",
                new XElement(ns + "AllowanceNumber", header.Number),
                new XElement(ns + "AllowanceDate", header.Date.ToString("yyyyMMdd", CultureInfo.InvariantCulture)),
                header.Seller.Write(ns, "Seller"), header.Buyer.Write(ns, "Buyer"),
                new XElement(ns + "AllowanceType", "2"),
                MigField.Optional(ns, "OriginalInvoiceSellerId", header.OriginalSellerId),
                MigField.Optional(ns, "OriginalInvoiceBuyerId", header.OriginalBuyerId)),
            new XElement(ns + "Details", items.Select(item => WriteItem(ns, item))),
            new XElement(ns + "Amount", MigInvoiceMessage.Number(ns, "TaxAmount", tax),
                MigInvoiceMessage.Number(ns, "TotalAmount", total)));
        Validate(namespaces, root);
        return root;
    }

    /// <summary>驗證同一份候選的結構和順序，錯序與未知欄位均拒絕。</summary>
    internal static void Validate(MigNamespaces namespaces, XElement root)
    {
        if (root.Name != namespaces.For("G0401") + "Allowance")
        {
            throw new InvalidDataException("MIG 折讓根元素或命名空間不符。");
        }

        using var groups = new MigElements(root);
        ValidateHeader(groups.Required("Main"));
        ValidateDetails(groups.Required("Details"));
        using var amount = new MigElements(groups.Required("Amount"));
        MigInvoiceMessage.ReadWholeAmount(amount, "TaxAmount");
        MigInvoiceMessage.ReadWholeAmount(amount, "TotalAmount");
        amount.Complete();
        groups.Complete();
    }

    /// <summary>表 18-3：檢查原始當事人識別及賣方折讓型態 2。</summary>
    private static void ValidateHeader(XElement header)
    {
        using var fields = new MigElements(header);
        _ = MigField.Text(MigXml.Value(fields.Required("AllowanceNumber")), 1, 16);
        _ = MigField.Date(MigXml.Value(fields.Required("AllowanceDate")));
        _ = MigParty.Validate(fields.Required("Seller"), seller: true, roleRemark: false);
        _ = MigParty.Validate(fields.Required("Buyer"), seller: false, roleRemark: false);
        MigInvoiceMessage.RequireEnum(MigXml.Value(fields.Required("AllowanceType")), "2");
        if (MigInvoiceMessage.OptionalValue(fields, "OriginalInvoiceSellerId") is { } sellerId)
        {
            _ = MigField.Ban(sellerId);
        }

        if (MigInvoiceMessage.OptionalValue(fields, "OriginalInvoiceBuyerId") is { } buyerId)
        {
            _ = MigField.Ban(buyerId);
        }

        fields.Complete();
    }

    /// <summary>依表 18-5 將單筆來源明細帶進折讓訊息，保留原發票與折讓自身序號。</summary>
    private static XElement WriteItem(XNamespace ns, MigAllowanceItem item) =>
        new(ns + "ProductItem",
            new XElement(ns + "OriginalInvoiceDate", item.OriginalDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture)),
            new XElement(ns + "OriginalInvoiceNumber", item.OriginalNumber),
            MigField.Optional(ns, "OriginalSequenceNumber", item.OriginalSequence),
            new XElement(ns + "OriginalDescription", item.Description),
            MigInvoiceMessage.Number(ns, "Quantity", item.Quantity), MigField.Optional(ns, "Unit", item.Unit),
            MigInvoiceMessage.Number(ns, "UnitPrice", item.UnitPrice),
            MigInvoiceMessage.Number(ns, "Amount", item.Amount), MigInvoiceMessage.Number(ns, "Tax", item.Tax),
            new XElement(ns + "AllowanceSequenceNumber", item.Sequence), new XElement(ns + "TaxType", item.TaxType));

    /// <summary>表 18-4、18-5：用每份折讓內的明細序號辨認重複，不能用商品名稱合併。</summary>
    private static void ValidateDetails(XElement details)
    {
        using var rows = new MigElements(details);
        var identities = new HashSet<string>(StringComparer.Ordinal);
        while (rows.Optional("ProductItem") is { } item)
        {
            using var field = new MigElements(item);
            _ = MigField.Date(MigXml.Value(field.Required("OriginalInvoiceDate")));
            _ = MigField.InvoiceNumber(MigXml.Value(field.Required("OriginalInvoiceNumber")));
            MigInvoiceMessage.CheckOptionalText(field, "OriginalSequenceNumber", 4);
            _ = MigField.Text(MigXml.Value(field.Required("OriginalDescription")), 1, 500);
            _ = MigField.DecimalText(MigXml.Value(field.Required("Quantity")), 20, 7, false);
            MigInvoiceMessage.CheckOptionalText(field, "Unit", 6);
            _ = MigField.DecimalText(MigXml.Value(field.Required("UnitPrice")), 20, 7, false);
            MigInvoiceMessage.ReadWholeAmount(field, "Amount");
            MigInvoiceMessage.ReadWholeAmount(field, "Tax");
            var identity = MigField.Text(MigXml.Value(field.Required("AllowanceSequenceNumber")), 1, 4);
            if (identities.Count >= 9999 || !identities.Add(identity))
            {
                throw new InvalidDataException("MIG 折讓明細筆數或排列序號不符。");
            }

            MigInvoiceMessage.RequireEnum(MigXml.Value(field.Required("TaxType")), "1", "2", "3", "4");
            field.Complete();
        }

        rows.Complete();
        if (identities.Count == 0)
        {
            throw new InvalidDataException("MIG 折讓須含至少一筆明細。");
        }
    }
}
