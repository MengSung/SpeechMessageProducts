/*
 * 檔案整體說明
 * 目的與定位：保護 MIG 4.1 的 ProcessResult、SummaryResult、配號及中獎清冊讀取契約。
 * 主要功能與流程：測試本身建立最小完整的合成 XML，逐表核對順序及回傳候選；注入 DTD、
 * 錯序、重複資料及他人範圍，確認解析器不發布不完整或不相符的結果。
 * 使用邊界與維護：測試不接觸任何平台、正式字軌或真實識別。記憶體串流歸各案例所有，
 * 用完立即關閉。成功資料是待上層核對來源的候選；未知時不從內含代碼推論已拒絕。
 */
using System.Text;
using System.Xml.Linq;
using Xunit;

namespace SpeechMessage.Invoicing.MofGateway.Mig41;

/// <summary>驗證外部 XML 的有界、不可變候選，以及失敗時的一致未知路徑。</summary>
public sealed class MigInboundTests
{
    private const string Reference = "ZZ00000001";
    private const string SellerBan = "00000000";
    private const string HeadBan = "00000001";

    /// <summary>保留成功與錯誤描述中的原始代碼和參數位置，仍由後續通道驗證來源。</summary>
    [Fact]
    public void ProcessResult_Parse_GoodAndFailedInfos()
    {
        XNamespace ns = "urn:test:ProcessResult";
        using var input = Open(new XElement(ns + "ProcessResult", Routing(ns), Packet(ns, "MessageInfo"),
            new XElement(ns + "Result",
                new XElement(ns + "Info", new XElement(ns + "Code", "offline-success")),
                new XElement(ns + "Info", new XElement(ns + "Code", "offline-error"),
                    new XElement(ns + "Description", "合成訊息"),
                    new XElement(ns + "Parameter2", "位置二")))));
        var result = MigProcessResultReader.Read(input, ns);
        Assert.NotNull(result);
        Assert.Equal("packet-test-1", result.MessageId);
        Assert.Equal("F0401", result.MessageType);
        Assert.Collection(result.Infos,
            info => Assert.Equal("offline-success", info.Code),
            info =>
            {
                Assert.Equal("offline-error", info.Code);
                Assert.Equal("合成訊息", info.Description);
                Assert.Null(info.Parameters[1]);
                Assert.Equal("位置二", info.Parameters[2]);
            });
        Assert.True(input.CanRead);
    }

    /// <summary>摘要計數必須對得上，且不能用同封包名稱重複發布。</summary>
    [Fact]
    public void SummaryResult_Parse_Counts()
    {
        XNamespace ns = "urn:test:SummaryResult";
        var message = new XElement(ns + "Message", Packet(ns, "Info"),
            new XElement(ns + "ResultType", ResultDetail(ns, "Total", 3),
                ResultDetail(ns, "Good", 2), ResultDetail(ns, "Failed", 1)));
        var root = new XElement(ns + "SummaryResult", Routing(ns), new XElement(ns + "DetailList", message));
        using var input = Open(root);
        var result = MigSummaryResultReader.Read(input, ns);
        Assert.NotNull(result);
        var single = Assert.Single(result.Value);
        Assert.Equal((3, 2, 1), (single.Total, single.Good, single.Failed));
        root.Element(ns + "DetailList")!.Add(new XElement(message));
        using var duplicate = Open(root);
        Assert.Null(MigSummaryResultReader.Read(duplicate, ns));
    }

    /// <summary>配號檔保留期別及前導零，只能由該次授權營業人讀取。</summary>
    [Fact]
    public void E0501_Parse_AssignedRanges()
    {
        XNamespace ns = "urn:test:E0501";
        var root = new XElement(ns + "InvoiceAssignNo",
            new XElement(ns + "Ban", SellerBan), new XElement(ns + "InvoiceType", "07"),
            new XElement(ns + "YearMonth", "11512"), new XElement(ns + "InvoiceTrack", "ZZ"),
            new XElement(ns + "InvoiceBeginNo", "00000040"), new XElement(ns + "InvoiceEndNo", "00000059"),
            new XElement(ns + "InvoiceBooklet", "1"));
        using var input = Open(root);
        Assert.Equal(new MigAssignedRange("07", "11512", "ZZ", "00000040", "00000059", 1),
            MigDownloadedMessages.ReadAssignedRange(input, ns, SellerBan));
        using var otherSeller = Open(root);
        Assert.Null(MigDownloadedMessages.ReadAssignedRange(otherSeller, ns, HeadBan));
    }

    /// <summary>四種官方清冊值各自解析，錯範圍與重複發票列均視為未知。</summary>
    [Theory]
    [InlineData("A")]
    [InlineData("Y")]
    [InlineData("Z")]
    [InlineData("X")]
    public void E0504_Parse_AwardListTypes_AYZX(string type)
    {
        XNamespace ns = "urn:test:E0504";
        var row = AwardRow(ns);
        var root = new XElement(ns + "Award",
            new XElement(ns + "Main", new XElement(ns + "HeadBan", HeadBan),
                new XElement(ns + "YearMonth", "11512"), new XElement(ns + "AwardListType", type),
                new XElement(ns + "TotalRecordCnt", "1"), new XElement(ns + "TotalPrizeAmount", "200"),
                new XElement(ns + "RecAwardBegin", "1160206"), new XElement(ns + "RecAwardEnd", "1160505")),
            new XElement(ns + "Details", row));
        using var input = Open(root);
        var result = MigDownloadedMessages.ReadAwardList(input, ns, HeadBan);
        Assert.NotNull(result);
        Assert.Equal(type, result.ListType);
        Assert.Equal(new DateOnly(2027, 2, 6), result.ClaimBegin);
        Assert.Equal(new MigAwardLine(SellerBan, Reference, "20261202", "A", 200), Assert.Single(result.Rows));

        using var otherHead = Open(root);
        Assert.Null(MigDownloadedMessages.ReadAwardList(otherHead, ns, SellerBan));
        root.Element(ns + "Main")!.Element(ns + "TotalRecordCnt")!.Value = "2";
        root.Element(ns + "Main")!.Element(ns + "TotalPrizeAmount")!.Value = "400";
        root.Element(ns + "Details")!.Add(new XElement(row));
        using var duplicate = Open(root);
        Assert.Null(MigDownloadedMessages.ReadAwardList(duplicate, ns, HeadBan));
    }

    /// <summary>失敗代碼包在錯形狀或 DTD 文件裡，不能取得結果候選；原串流仍歸呼叫端。</summary>
    [Theory]
    [InlineData("<ProcessResult xmlns='urn:test:ProcessResult'><Failed><Code>1</Code></Failed></ProcessResult>")]
    [InlineData("<!DOCTYPE ProcessResult [<!ENTITY synthetic 'a'>]><ProcessResult xmlns='urn:test:ProcessResult'/>")]
    [InlineData("<ProcessResult xmlns='urn:test:other'/>")]
    public void Parser_UnknownShape_IsUnknownNotRejected(string text)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(text));
        Assert.Null(MigProcessResultReader.Read(stream, "urn:test:ProcessResult"));
        Assert.True(stream.CanRead);
    }

    /// <summary>建立表 26-3、27-3 的四個合成繞送資料元。</summary>
    private static XElement Routing(XNamespace ns) =>
        new(ns + "RoutingInfo",
            new XElement(ns + "From", new XElement(ns + "PartyId", HeadBan)),
            new XElement(ns + "FromVAC", new XElement(ns + "RoutingId", "test-from")),
            new XElement(ns + "To", new XElement(ns + "PartyId", SellerBan)),
            new XElement(ns + "ToVAC", new XElement(ns + "RoutingId", "test-to")));

    /// <summary>建立表 4-25 與 26-4 共有的合成封包形狀。</summary>
    private static XElement Packet(XNamespace ns, string name) =>
        new(ns + name, new XElement(ns + "Id", "packet-test-1"), new XElement(ns + "Size", "139"),
            new XElement(ns + "MessageType", "F0401"), new XElement(ns + "Service", "S"),
            new XElement(ns + "Action", "B2S"));

    /// <summary>建立表 4-29、4-30 的摘要明細，不依賴解析器反向產生。</summary>
    private static XElement ResultDetail(XNamespace ns, string name, int count) =>
        new(ns + name, new XElement(ns + "Count", count),
            new XElement(ns + "Invoices", new XElement(ns + "ReferenceNumber", Reference),
                new XElement(ns + "Invoices", "20261202")));

    /// <summary>依表 25-5 完整建立一筆不含真實買方資料的領獎候選。</summary>
    private static XElement AwardRow(XNamespace ns) =>
        new(ns + "PrizeInvoice",
            new XElement(ns + "InvTrack", "ZZ"), new XElement(ns + "InvoiceNumber", Reference),
            new XElement(ns + "InvoiceDate", "20261202"), new XElement(ns + "Seller",
                new XElement(ns + "Identifier", SellerBan), new XElement(ns + "Name", "測試賣方"),
                new XElement(ns + "Address", "測試路 1 號")), new XElement(ns + "BuyerId", "00000002"),
            new XElement(ns + "TotalAmount", "105"), new XElement(ns + "PrizeType", "A"),
            new XElement(ns + "PrizeAmount", "200"), new XElement(ns + "DepositMark", "N"),
            new XElement(ns + "RedeemDataType", "Y"), new XElement(ns + "PrizeDataSource", "10"),
            new XElement(ns + "PrintType", "T7"));

    /// <summary>回傳案例單獨擁有的記憶體串流，由呼叫測試關閉。</summary>
    private static MemoryStream Open(XElement document) => new(Encoding.UTF8.GetBytes(document.ToString()));
}
