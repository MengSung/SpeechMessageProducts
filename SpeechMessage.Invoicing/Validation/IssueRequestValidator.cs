/*
檔案整體說明
目的與定位：在共通發票服務開始 SQL 交易前，驗證開立意圖的業務來源、金額、明細與買方選項。
主要功能與流程：以不可變請求為輸入，依核定計畫及 MIG 4.1 表 15-3、15-5、15-6 檢查形狀、整數金額、明細序號和彙總，以及目前使用的五種交付選項。成功讓呼叫端繼續，失敗只傳回固定錯誤分類。
使用邊界與維護：本檔不授予賣方身分、查詢平台或報告載具原文，不保存請求、時鐘、連線或快取。明細驗證上限 9999，一次走訪並用堆疊位元檢查序號。新選項必須有核定依據及相應正反例；資料格式通過仍須依通道邊界驗證。
*/
using System.Buffers;
using SpeechMessage.Invoicing.Models;

namespace SpeechMessage.Invoicing.Validation;

/// <summary>開立資料無法滿足本計畫的本機驗證，訊息與代碼只含固定規則分類。</summary>
public sealed class InvalidIssueRequestException : Exception
{
    /// <summary>由本機驗證器建立錯誤，診斷不持有原請求與個人資料。</summary>
    /// <param name="code">本機固定驗證規則識別。</param>
    internal InvalidIssueRequestException(string code) : base("Invoice issue input did not pass its validation contract.")
    {
        Code = code;
    }

    /// <summary>呼叫端可安全辨認的失敗代碼，用來定位驗證欄位。</summary>
    public string Code { get; }
}

/// <summary>驗證本計畫的開立輸入。已過驗證的資料仍須依可信呼叫端範圍授權。</summary>
public static class IssueRequestValidator
{
    /// <summary>對應 F0401 表 15-6 中總位數為 20 的新臺幣整數欄位上限。</summary>
    private const decimal MaxWholeAmount = 99_999_999_999_999_999_999m;

    /// <summary>對應 F0401 表 15-5 中上限 20 位、最多 7 位小數的 SQL 儲存界線。</summary>
    private const decimal MaxFractionalAmount = 9_999_999_999_999.9999999m;

    /// <summary>明細序號及數量上限，保持與 F0401 格式及資料表一致。</summary>
    private const int MaxLines = 9999;

    /// <summary>固定的手機條碼字元集合，供每次驗證重用，不保存任何使用者輸入。</summary>
    private static readonly SearchValues<char> MobileBarcodeCharacters =
        SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789+-.");

    /// <summary>在執行 SQL 或啟動工作前檢查來源、明細、金額與已選的交付方式。</summary>
    /// <param name="request">產品持久來源與此次開立資料。</param>
    /// <exception cref="InvalidIssueRequestException">任一驗證項目失敗；不收集原始欄位值。</exception>
    public static void Validate(IssueRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.SourceKind) || request.SourceKind.Length > 64 ||
            string.IsNullOrWhiteSpace(request.SourceId) || request.SourceId.Length > 180)
        {
            throw new InvalidIssueRequestException("SourceIdentity");
        }

        if (!IsNonnegativeWhole(request.TotalAmount) || !IsNonnegativeWhole(request.SalesAmount) ||
            !IsNonnegativeWhole(request.FreeTaxSalesAmount) || !IsNonnegativeWhole(request.ZeroTaxSalesAmount) ||
            !IsNonnegativeWhole(request.TaxAmount) || !IsNonnegativeWhole(request.DiscountAmount))
        {
            throw new InvalidIssueRequestException("Amounts");
        }

        // MIG 4.1 表 4-18、15-6 的稅率為非負、最多五位小數；拒絕 SQL 捨入的輸入。
        if (request.TaxRate is < 0 or > 1 || decimal.Round(request.TaxRate, 5) != request.TaxRate)
        {
            throw new InvalidIssueRequestException("TaxRate");
        }

        ValidateLines(request);
        ValidateBuyer(request.Buyer);
    }

    /// <summary>依表 15-6 驗證新臺幣整元彙總，避免 SQL 將合法性不明的小數靜默捨入。</summary>
    private static bool IsNonnegativeWhole(decimal value) =>
        value is >= 0 and <= MaxWholeAmount && decimal.Truncate(value) == value;

    /// <summary>依表 15-5 驗證數量、單價精度、獨立序號及明細總額。驗證後仍保有合法的同名明細。</summary>
    private static void ValidateLines(IssueRequest request)
    {
        if (request.Lines.IsDefaultOrEmpty || request.Lines.Length > MaxLines)
        {
            throw new InvalidIssueRequestException("Lines");
        }

        Span<uint> seen = stackalloc uint[(MaxLines + 32) / 32];
        seen.Clear();
        decimal sum = 0;
        foreach (var line in request.Lines)
        {
            if (line is null || line.Sequence is < 1 or > MaxLines ||
                string.IsNullOrWhiteSpace(line.Description) || line.Description.Length > 500 ||
                line.Unit?.Length > 6 || !IsValidFraction(line.Quantity) || !IsValidFraction(line.UnitPrice) ||
                line.Amount is < -MaxWholeAmount or > MaxWholeAmount || decimal.Truncate(line.Amount) != line.Amount)
            {
                throw new InvalidIssueRequestException("Lines");
            }

            var word = line.Sequence / 32;
            var mask = 1u << (line.Sequence % 32);
            if ((seen[word] & mask) != 0)
            {
                throw new InvalidIssueRequestException("LineSequence");
            }

            seen[word] |= mask;
            sum += line.Amount;
        }

        if (sum != request.TotalAmount)
        {
            throw new InvalidIssueRequestException("LineSum");
        }
    }

    /// <summary>比對有效值的小數位，容許無影響的尾端零，拒絕必須捨入或溢位的輸入。</summary>
    private static bool IsValidFraction(decimal value) =>
        value is >= -MaxFractionalAmount and <= MaxFractionalAmount && decimal.Round(value, 7) == value;

    /// <summary>
    /// 按表 15-3 的捐贈及 PrintMark、CarrierId1／2 備註，檢查本產品限定的五種買方選項。
    /// 產品以五種選項表達核定情境，不把一般 MIG 的其他載具或混合情境放進開立路徑。
    /// </summary>
    private static void ValidateBuyer(BuyerInfo buyer)
    {
        ArgumentNullException.ThrowIfNull(buyer);
        var noCarrier = string.IsNullOrEmpty(buyer.CarrierCode);
        var noDonation = string.IsNullOrEmpty(buyer.DonationCode);
        var noTaxId = string.IsNullOrEmpty(buyer.TaxId);
        var valid = buyer.Choice switch
        {
            CarrierChoice.Paper => buyer.PrintRequested && noCarrier && noDonation && noTaxId,
            CarrierChoice.MobileBarcode => !buyer.PrintRequested && noDonation && noTaxId &&
                IsMobileBarcode(buyer.CarrierCode),
            CarrierChoice.CitizenCertificate => !buyer.PrintRequested && noDonation && noTaxId &&
                IsCitizenCertificate(buyer.CarrierCode),
            CarrierChoice.Donation => !buyer.PrintRequested && noCarrier && noTaxId &&
                buyer.DonationCode is { Length: >= 3 and <= 7 } donation && donation.All(char.IsAsciiDigit),
            CarrierChoice.CompanyTaxId => noCarrier && noDonation &&
                buyer.TaxId is { Length: 8 } taxId && taxId.All(char.IsAsciiDigit) && taxId != "00000000",
            _ => false
        };

        if (!valid || buyer.Name?.Length > 120 || buyer.Email?.Length > 254)
        {
            throw new InvalidIssueRequestException("BuyerSelection");
        }
    }

    /// <summary>手機條碼使用斜線加七個半形大寫英數或允許符號，不做字首／尾修正。</summary>
    private static bool IsMobileBarcode(string? code) =>
        code is { Length: 8 } && code[0] == '/' &&
        code.AsSpan(1).IndexOfAnyExcept(MobileBarcodeCharacters) < 0;

    /// <summary>自然人憑證使用兩位大寫字母及十四位數字，不裁切輸入或記錄任何字元。</summary>
    private static bool IsCitizenCertificate(string? code) =>
        code is { Length: 16 } && char.IsAsciiLetterUpper(code[0]) && char.IsAsciiLetterUpper(code[1]) &&
        code.AsSpan(2).IndexOfAnyExceptInRange('0', '9') < 0;
}
