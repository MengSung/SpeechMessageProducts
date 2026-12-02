/*
 * 檔案整體說明
 * 目的與定位：保護電子發票閘道的 MIG 4.1 出站格式。
 * 主要功能與流程：從隨方案複製的人工 Golden 檔核對 XML 序列化位元組；
 * 另注入負金額、錯序、過多或重複明細，以及缺少命名空間等失敗。
 * 使用邊界與維護：日期、識別、字軌及品項均為離線合成，Golden 以替代符保留載具位置。
 * 測試逐次擁有 XML 及記憶體，讀檔完成即關閉，不開資料庫或網路。斷言完整拒絕無效候選，
 * 並保留同名而有不同權威排列序號的交易明細。
 */
using System.Text;
using System.Xml.Linq;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace SpeechMessage.Invoicing.MofGateway.Mig41;

/// <summary>用獨立保留的預期 XML 保護各出站訊息的順序與必要欄位。</summary>
public sealed class MigOutboundTests
{
    private static readonly DateOnly InvoiceDate = new(2026, 12, 2);
    private static readonly MigParty Seller = new("00000000", "測試賣方", "測試路 1 號");
    private static readonly MigParty Consumer = new("0000000000", "測試買受人");
    private static readonly MigParty Business = new("00000001", "測試買受人");
    private static readonly MigInvoiceHeader Header = new("ZZ00000001", InvoiceDate, new(13, 5), Seller,
        Consumer, "07", Print: true, RandomNumber: "0012");
    private static readonly MigInvoiceItem Item = new("1", "合成服務", 2, 50, "1", 100, "件");
    private static readonly MigInvoiceAmount Amount = new(100, 0, 0, "1", 0.05m, 5, 105);

    /// <summary>手機條碼顯碼與隱碼均在正確位置，且不宣告已列印。</summary>
    [Fact]
    public void F0401_Golden_B2CMobileBarcode()
    {
        var barcode = string.Concat("/", new string('Z', 7));
        var header = Header with { Print = false, CarrierType = "3J0002", CarrierId1 = barcode, CarrierId2 = barcode };
        var invoice = MigInvoiceMessage.Write(Namespaces(), header, [Item], Amount);
        CompareGolden("F0401-B2CMobileBarcode.xml", invoice, barcode);
    }

    /// <summary>記載營業人識別、不要求消費者專用防偽碼。</summary>
    [Fact]
    public void F0401_Golden_B2BWithBan()
    {
        var header = Header with { Print = false, Buyer = Business, RandomNumber = null };
        CompareGolden("F0401-B2BWithBan.xml", MigInvoiceMessage.Write(Namespaces(), header, [Item], Amount));
    }

    /// <summary>捐贈旗標與合成捐贈碼均存在，不要求列印。</summary>
    [Fact]
    public void F0401_Golden_Donate()
    {
        var header = Header with { Print = false, Donation = "000" };
        CompareGolden("F0401-Donate.xml", MigInvoiceMessage.Write(Namespaces(), header, [Item], Amount));
    }

    /// <summary>紙本列印的欄位序列含消費者防偽碼，並省略未用載具欄位。</summary>
    [Fact]
    public void F0401_Golden_PaperPrint() =>
        CompareGolden("F0401-PaperPrint.xml", MigInvoiceMessage.Write(Namespaces(), Header, [Item], Amount));

    /// <summary>任一負的彙總資料元或折扣會使整份候選拒絕。</summary>
    [Theory]
    [InlineData("SalesAmount")]
    [InlineData("FreeTaxSalesAmount")]
    [InlineData("ZeroTaxSalesAmount")]
    [InlineData("TaxAmount")]
    [InlineData("TotalAmount")]
    [InlineData("DiscountAmount")]
    public void F0401_Validate_NegativeAmount_Fails(string field)
    {
        var namespaces = Namespaces();
        var invoice = MigInvoiceMessage.Write(namespaces, Header, [Item], Amount with { Discount = 0 });
        invoice.Element(invoice.Name.Namespace + "Amount")!.Element(invoice.Name.Namespace + field)!.Value = "-1";
        Assert.Throws<InvalidDataException>(() => MigInvoiceMessage.Validate(namespaces, invoice));
    }

    /// <summary>保留所有元素但改動順序，驗證不能用無序字典接受錯誤 XML。</summary>
    [Fact]
    public void F0401_Validate_ElementOrder_Fails()
    {
        var namespaces = Namespaces();
        var invoice = MigInvoiceMessage.Write(namespaces, Header, [Item], Amount);
        var details = invoice.Element(invoice.Name.Namespace + "Details")!;
        details.Remove();
        invoice.AddFirst(details);
        Assert.Throws<InvalidDataException>(() => MigInvoiceMessage.Validate(namespaces, invoice));
    }

    /// <summary>提供 10000 筆，超過表 15-4 的上限即拒絕。</summary>
    [Fact]
    public void F0401_Validate_Over9999Lines_Fails()
    {
        var items = Enumerable.Repeat(Item, 10000).ToArray();
        Assert.Throws<InvalidDataException>(() => MigInvoiceMessage.Write(Namespaces(), Header, items, Amount));
    }

    /// <summary>同品名異識別保留兩列，同一權威排列序號重複則停止發布。</summary>
    [Fact]
    public void F0401_Validate_RepeatedIdentityRejectsAndSameNamePreserved()
    {
        var namespaces = Namespaces();
        var root = MigInvoiceMessage.Write(namespaces, Header, [Item, Item with { Sequence = "2" }], Amount);
        Assert.Equal(2, root.Descendants(root.Name.Namespace + "ProductItem").Count());
        Assert.Throws<InvalidDataException>(() => MigInvoiceMessage.Write(namespaces, Header, [Item, Item], Amount));
    }

    /// <summary>折讓固定型態 2，注入不同型態後完整驗證失敗。</summary>
    [Fact]
    public void G0401_AllowanceTypeAlways2()
    {
        var namespaces = Namespaces();
        var allowance = Allowance(namespaces);
        var type = allowance.Descendants(allowance.Name.Namespace + "AllowanceType").Single();
        Assert.Equal("2", type.Value);
        type.Value = "1";
        Assert.Throws<InvalidDataException>(() => MigAllowanceMessage.Validate(namespaces, allowance));
    }

    /// <summary>有原始買賣方時保留於表 18-3 指定位置，缺值時不產生空元素。</summary>
    [Fact]
    public void G0401_OriginalPartyIds_EmittedWhenProvided()
    {
        var namespaces = Namespaces();
        var absent = Allowance(namespaces);
        var present = Allowance(namespaces, "00000002", "00000003");
        var ns = present.Name.Namespace;
        var main = present.Element(ns + "Main")!;
        Assert.Equal("00000002", main.Element(ns + "OriginalInvoiceSellerId")?.Value);
        Assert.Equal("00000003", main.Element(ns + "OriginalInvoiceBuyerId")?.Value);
        Assert.Null(absent.Element(ns + "Main")?.Element(ns + "OriginalInvoiceSellerId"));
        Assert.Null(absent.Element(ns + "Main")?.Element(ns + "OriginalInvoiceBuyerId"));
    }

    /// <summary>驗證四個簡式訊息的根、原開立與操作日期，以及空白字軌確定的順序。</summary>
    [Fact]
    public void F0501_F0701_G0501_E0402_Golden()
    {
        var namespaces = Namespaces();
        var reversal = new MigReversal("ZZ00000001", InvoiceDate, Business.Identifier, Seller.Identifier,
            new DateOnly(2026, 12, 3), new TimeOnly(14, 1, 2), "離線驗收");
        CompareGolden("F0501.xml", MigSimpleMessages.CancelInvoice(namespaces, reversal));
        CompareGolden("F0701.xml", MigSimpleMessages.VoidInvoice(namespaces, reversal));
        CompareGolden("G0501.xml", MigSimpleMessages.CancelAllowance(namespaces, reversal with { Reference = "TEST-1" }));
        CompareGolden("E0402.xml", MigSimpleMessages.UnusedTracks(namespaces, Seller.Identifier, Business.Identifier,
            "07", "11512", "ZZ", [new("00000040", "00000059"), new("00000010", "00000029")]));
    }

    /// <summary>不設官方 URI 或測試值，建立對應的適配層快照立即失敗。</summary>
    [Fact]
    public void Mig_NamespaceMissing_FailsClosed()
    {
        var config = new ConfigurationBuilder().Build();
        Assert.Throws<InvalidOperationException>(() => new MigNamespaces(config, ["F0401"]));
    }

    /// <summary>每個訊息以明確的合成 URI 配置，測試與部署入口使用相同的驗證。</summary>
    private static MigNamespaces Namespaces()
    {
        string[] messages = ["F0401", "G0401", "F0501", "F0701", "G0501", "E0402"];
        var config = new ConfigurationBuilder().AddInMemoryCollection(messages.ToDictionary(
            message => "Invoicing:Mig:Namespaces:" + message, message => (string?)("urn:test:" + message))).Build();
        return new MigNamespaces(config, messages);
    }

    /// <summary>提供折讓固定的合成主檔及交易細節，原始角色由測試案例各自決定。</summary>
    private static XElement Allowance(MigNamespaces namespaces, string? seller = null, string? buyer = null) =>
        MigAllowanceMessage.Write(namespaces, new MigAllowanceHeader("TEST-1", InvoiceDate, Seller, Business, seller, buyer),
            [new(InvoiceDate, Header.Number, "1", "合成服務", 1, 50, 50, 3, "1", "1", "件")], 3, 50);

    /// <summary>直接比較 UTF-8 位元組。載具 Golden 先填入當次合成值，其他案例保留磁碟原始位元組。</summary>
    private static void CompareGolden(string file, XElement actual, string? barcode = null)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Golden", file);
        var expected = barcode is null
            ? File.ReadAllBytes(path)
            : Encoding.UTF8.GetBytes(File.ReadAllText(path, Encoding.UTF8)
                .Replace("{合成載具}", barcode, StringComparison.Ordinal));
        Assert.Equal(expected, Encoding.UTF8.GetBytes(actual.ToString(SaveOptions.DisableFormatting) + "\r\n"));
    }
}
