/*
檔案整體說明
目的與定位：共通核心的開立意圖及發票快照，連接產品提供的業務來源、交易資料與通道訊息映射。
主要功能與流程：IssueRequest 使用不可變明細及買方快照。持久化後由 InvoiceSnapshot 帶有效賣方、穩定發票 ID、業務意圖對應的唯一通道訂單與時間，供操作流程及依法授權的查詢使用。
使用邊界與維護：買方姓名、電子郵件、載具等只供當次授權處理；文字表示不輸出原值，主機須另外投影後發布，不直接序列化此模型。明細集合及資料欄位無連線／Session 參照；持久化及資料保留期由其服務管理。輸入範圍、金額對帳、資料互斥與關聯由實際驗證及 SQL 測試。
*/
using System.Collections.Immutable;

namespace SpeechMessage.Invoicing.Models;

/// <summary>買受人於本張發票的輸入或可信快照，包含不可進日誌或一般後台回覆的欄位。</summary>
/// <param name="Choice">交付方式，對應載具、紙本、捐贈或統編。</param>
/// <param name="Name">已授權的買受人名稱。</param>
/// <param name="TaxId">公司開票時的買受人統編。</param>
/// <param name="Email">買受人的通知地址，與通道訊息用途分離。</param>
/// <param name="CarrierCode">依交付方式提供的完整載具碼。</param>
/// <param name="DonationCode">選擇捐贈時使用的碼。</param>
/// <param name="PrintRequested">是否在訊息上標記列印。</param>
public sealed record BuyerInfo(
    CarrierChoice Choice,
    string? Name = null,
    string? TaxId = null,
    string? Email = null,
    string? CarrierCode = null,
    string? DonationCode = null,
    bool PrintRequested = false)
{
    /// <summary>刻意不展開姓名、統編、信箱或任何載具資料。</summary>
    public override string ToString() => nameof(BuyerInfo);
}

/// <summary>發票穩定序號下的明細快照，金額用新臺幣元，單價及數量保留所需精度。</summary>
/// <param name="Sequence">一張發票內的穩定明細序號，範圍 1 到 9999。</param>
/// <param name="Description">待映射到電子發票的品名或摘要。</param>
/// <param name="Quantity">明細計量數量。</param>
/// <param name="UnitPrice">單位未捨入金額。</param>
/// <param name="Amount">明細小計的新臺幣元。</param>
/// <param name="Unit">選填計量單位。</param>
/// <param name="TaxType">通道需要區分的明細課稅別；未提供時使用發票課稅別。</param>
public sealed record InvoiceLine(
    short Sequence,
    string Description,
    decimal Quantity,
    decimal UnitPrice,
    decimal Amount,
    string? Unit = null,
    byte? TaxType = null)
{
    /// <summary>避免把可能含當事人資料的品名或摘要帶進診斷。</summary>
    public override string ToString() => nameof(InvoiceLine);
}

/// <summary>業務來源要求開票的請求，只提供資料，授權範圍由伺服器服務另解析。</summary>
/// <param name="SourceKind">伺服器業務來源類型的穩定識別。</param>
/// <param name="SourceId">伺服器業務來源的持久識別，重試須維持相同。</param>
/// <param name="Buyer">本張發票使用的買方快照。</param>
/// <param name="Lines">不可變明細陣列，保留每個合法的穩定序號。</param>
/// <param name="TotalAmount">應等於明細小計相加的總額。</param>
/// <param name="SalesAmount">應稅銷售額。</param>
/// <param name="FreeTaxSalesAmount">免稅銷售額。</param>
/// <param name="ZeroTaxSalesAmount">零稅銷售額。</param>
/// <param name="TaxAmount">稅額彙總。</param>
/// <param name="DiscountAmount">折扣彙總。</param>
/// <param name="TaxType">整張發票課稅別。</param>
/// <param name="TaxRate">依官方訊息定義表示的稅率。</param>
public sealed record IssueRequest(
    string SourceKind,
    string SourceId,
    BuyerInfo Buyer,
    ImmutableArray<InvoiceLine> Lines,
    decimal TotalAmount,
    decimal SalesAmount = 0,
    decimal FreeTaxSalesAmount = 0,
    decimal ZeroTaxSalesAmount = 0,
    decimal TaxAmount = 0,
    decimal DiscountAmount = 0,
    byte TaxType = 1,
    decimal TaxRate = 0)
{
    /// <summary>不顯示業務鍵、買方與明細原始資料。</summary>
    public override string ToString() => nameof(IssueRequest);
}

/// <summary>已持久化發票的單次讀取快照，供工作與授權投影使用。</summary>
/// <param name="InvoiceId">由伺服器建立的不可變發票主鍵。</param>
/// <param name="Scope">服務解析並用於讀取發票的賣方。</param>
/// <param name="ChannelOrderNo">由發票主鍵推導、重試不變的通道訂單編號。</param>
/// <param name="State">與此版本資料一致的持久化狀態。</param>
/// <param name="Request">已驗證的業務來源、金額及買方欄位。</param>
/// <param name="CreatedAtUtc">意圖登錄的 UTC 時間。</param>
/// <param name="InvoiceNumber">有權威證據時的發票號碼。</param>
/// <param name="RandomCode">通道確認開立時回覆的隨機碼。</param>
/// <param name="IssuedAtUtc">權威開立的 UTC 時間。</param>
/// <param name="DepositedAtUtc">權威存證的 UTC 時間。</param>
/// <param name="DepositDueAtUtc">開立後換算的存證截止 UTC 時間。</param>
/// <param name="Version">SQL 樂觀並行用的不可變版本資料。</param>
public sealed record InvoiceSnapshot(
    Guid InvoiceId,
    SellerScope Scope,
    string ChannelOrderNo,
    InvoiceState State,
    IssueRequest Request,
    DateTimeOffset CreatedAtUtc,
    string? InvoiceNumber = null,
    string? RandomCode = null,
    DateTimeOffset? IssuedAtUtc = null,
    DateTimeOffset? DepositedAtUtc = null,
    DateTimeOffset? DepositDueAtUtc = null,
    ImmutableArray<byte> Version = default)
{
    /// <summary>避免診斷自動輸出發票號碼、隨機碼或完整買方資料。</summary>
    public override string ToString() => nameof(InvoiceSnapshot);
}
