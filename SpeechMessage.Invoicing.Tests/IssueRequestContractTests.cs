/*
檔案整體說明
目的與定位：保護 E2 上傳前的金額、明細及買方選項驗證，和伺服器通道訂單識別穩定性。
主要功能與流程：以合成買受人及發票明細呼叫正式驗證器，故意注入負彙總、明細加總不符、捐贈與紙本同時開啟，及不合法載具。另核對同樣發票識別的編號不變，不同來源的穩定發票 ID 產生不同編號。
使用邊界與維護：案例無真實買方、資料庫、平台、憑證或秘密；不可變選項和金額僅由當次測試持有。故障由診斷碼斷言，不記錄完整載具或買方身分；這些離線測試不代表平台接受。
*/
using SpeechMessage.Invoicing.Domain;
using SpeechMessage.Invoicing.Models;
using SpeechMessage.Invoicing.Validation;
using Xunit;

namespace SpeechMessage.Invoicing.Tests;

/// <summary>按計畫的 F0401 範圍驗證輸入及伺服器業務識別，不呼叫實際通道。</summary>
public sealed class IssueRequestContractTests
{
    /// <summary>每一個彙總金額各自注入負值，必須在 SQL／通道之前以金額錯誤拒絕。</summary>
    /// <param name="invalidField">六類彙總中要故障注入的一欄。</param>
    [Theory]
    [InlineData("Total")]
    [InlineData("Sales")]
    [InlineData("FreeTax")]
    [InlineData("ZeroTax")]
    [InlineData("Tax")]
    [InlineData("Discount")]
    public void Validation_NegativeTotals_Rejected(string invalidField)
    {
        var request = PaperRequest();
        request = invalidField switch
        {
            "Total" => request with { TotalAmount = -1 },
            "Sales" => request with { SalesAmount = -1 },
            "FreeTax" => request with { FreeTaxSalesAmount = -1 },
            "ZeroTax" => request with { ZeroTaxSalesAmount = -1 },
            "Tax" => request with { TaxAmount = -1 },
            "Discount" => request with { DiscountAmount = -1 },
            _ => throw new InvalidOperationException("Unknown test field.")
        };
        Assert.Equal("Amounts", Assert.Throws<InvalidIssueRequestException>(() =>
            IssueRequestValidator.Validate(request)).Code);
    }

    /// <summary>總計格式正確但比明細多一元，應精確命中已不一致的總額規則。</summary>
    [Fact]
    public void Validation_LineSumMismatch_Rejected()
    {
        var request = PaperRequest() with { TotalAmount = 2 };
        Assert.Equal("LineSum", Assert.Throws<InvalidIssueRequestException>(() =>
            IssueRequestValidator.Validate(request)).Code);
    }

    /// <summary>
    /// 同一發票各次只換交付方式，檢查選項對載具代碼、捐贈碼、統編及列印的互斥規則。
    /// 資料均源自合成字元，由當次測試產生，無外部測試值。
    /// </summary>
    /// <param name="choice">買受人的一種交付選項。</param>
    /// <param name="print">嘗試使用的列印註記。</param>
    /// <param name="carrier">是否給牽涉測試的合成載具。</param>
    /// <param name="donation">是否提供形狀合格的合成捐贈碼。</param>
    /// <param name="taxId">是否給形狀合格的合成統編。</param>
    /// <param name="valid">根據所選交付方式預期是否通過。</param>
    [Theory]
    [InlineData(CarrierChoice.Paper, true, false, false, false, true)]
    [InlineData(CarrierChoice.Paper, true, true, false, false, false)]
    [InlineData(CarrierChoice.MobileBarcode, false, true, false, false, true)]
    [InlineData(CarrierChoice.MobileBarcode, true, true, false, false, false)]
    [InlineData(CarrierChoice.MobileBarcode, false, false, false, false, false)]
    [InlineData(CarrierChoice.CitizenCertificate, false, true, false, false, true)]
    [InlineData(CarrierChoice.Donation, false, false, true, false, true)]
    [InlineData(CarrierChoice.Donation, true, false, true, false, false)]
    [InlineData(CarrierChoice.Donation, false, false, false, false, false)]
    [InlineData(CarrierChoice.CompanyTaxId, true, false, false, true, true)]
    [InlineData(CarrierChoice.CompanyTaxId, true, false, true, true, false)]
    [InlineData(CarrierChoice.CompanyTaxId, false, true, false, true, false)]
    public void Validation_CarrierDonatePrint_Rules(CarrierChoice choice, bool print,
        bool carrier, bool donation, bool taxId, bool valid)
    {
        var carrierValue = choice == CarrierChoice.CitizenCertificate ? "ZZ" + new string('9', 14) : "/" + new string('Z', 7);
        var buyer = new BuyerInfo(choice, TaxId: taxId ? new string('9', 8) : null,
            CarrierCode: carrier ? carrierValue : null, DonationCode: donation ? "999" : null, PrintRequested: print);
        var request = PaperRequest() with { Buyer = buyer };
        if (valid)
        {
            IssueRequestValidator.Validate(request);
        }
        else
        {
            Assert.Equal("BuyerSelection", Assert.Throws<InvalidIssueRequestException>(() =>
                IssueRequestValidator.Validate(request)).Code);
        }
    }

    /// <summary>相同已驗證產品及發票 ID 必須產生同一編號，兩個 ID 穩定不互相重疊。</summary>
    [Fact]
    public void ChannelOrderNo_SameInvoice_SameIdentifier()
    {
        var id = new Guid("b52d97c0-b7f9-4498-a102-924791286243");
        var number = ChannelOrderNoGenerator.Create("GS", id);
        Assert.Equal("GSb52d97c0b7f94498a102924791286243", number);
        Assert.Equal(number, ChannelOrderNoGenerator.Create("GS", id));
        Assert.NotEqual(number, ChannelOrderNoGenerator.Create("GS", Guid.NewGuid()));
        Assert.Matches("^[a-zA-Z0-9]{1,50}$", number);
    }

    /// <summary>建立單一純合成基準，各失敗案例僅調整所保護的欄位。</summary>
    private static IssueRequest PaperRequest() =>
        new("Charge", "test-source", new BuyerInfo(CarrierChoice.Paper, PrintRequested: true),
            [new InvoiceLine(1, "合成明細", 1, 1, 1)], TotalAmount: 1, SalesAmount: 1);
}
