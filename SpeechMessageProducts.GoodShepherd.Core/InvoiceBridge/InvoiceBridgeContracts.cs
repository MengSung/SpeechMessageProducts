/*
檔案整體說明
目的與定位：定義 G4-5 帳務至共通電子發票的離線核心邊界，配接者將已入帳事件投影至此，並由正式帳務、
共通發票 SQL 與帳期投影分別證明各自資料的權威性。
主要功能與流程：同一組織、教會的正式帳期是唯一開立來源，事件及付款原單只用來查證，不用於產生第二個
來源。付款權威回讀明示原商店、已驗證入帳證據與本次可用測試賣方。正式來源先由帳期權威原子固定原
賣方，再由共通層原子建立或回讀一個意圖，產生並保存它的通道原號。賣方設定異動不能替原帳期新增意圖。
結果未明時只讀回原號，帳期投影只接受通過比對的正式發票狀態與版次。
使用邊界與維護：本檔只宣告不可變資料及非同步合約，不擁有 Session、連線、背景程序或快取。主機解析
產品、部署、組織、教會與賣方，資料讀寫的取消與排空由實作者負責，傳輸不在本橋執行。每次作業
借用已去除敏感欄位的快照到作業結束。資料持久化與保留期由各正式擁有者按業務契約管理。
*/
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.InvoiceBridge;

/// <summary>權威 outbox 的單次已付款通知純值，仍須對照伺服器入帳證據。</summary>
/// <param name="EventId">原交易持久事件識別，重播須相同。</param>
/// <param name="TenantId">通知所屬教會，用來限制權威查詢，不授予權限。</param>
/// <param name="BillId">正式已付款帳單識別，未必等於帳期識別。</param>
/// <param name="OrderNumber">通知指向的付款商戶原單。</param>
/// <param name="Amount">通知聲稱的精確入帳金額。</param>
/// <param name="Currency">通知明示的交易幣別。</param>
/// <param name="PaidAtUtc">通知的已入帳 UTC 時間。</param>
public sealed record BillingPaidNotice(
    Guid EventId, Guid TenantId, Guid BillId, string OrderNumber, decimal Amount, string Currency, DateTimeOffset PaidAtUtc)
{
    /// <summary>一般診斷只顯示型別，避免輸出原單、金額與教會資料。</summary>
    public override string ToString() => nameof(BillingPaidNotice);
}

/// <summary>共通發票來源以正式帳期為主鍵，固定使用組織與教會隔離平台賣方下的不同資料。</summary>
/// <param name="OrganizationId">組織的正式識別，必須等於固定部署。</param>
/// <param name="TenantId">帳期的正式教會識別。</param>
/// <param name="BillingPeriodId">權威讀回的正式帳期識別，因重試或憑據輪替保持不變。</param>
public readonly record struct BillingInvoiceSource(Guid OrganizationId, Guid TenantId, Guid BillingPeriodId)
{
    /// <summary>對應共通發票來源種類，獨立於付款商與發票通道。</summary>
    public const string SourceKind = "GoodShepherd2.BillingPeriod";

    /// <summary>供共通層來源唯一索引使用，三個原鍵均保留，格式固定且低於 180 字元上限。</summary>
    public string SourceId => OrganizationId.ToString("N") + ":" + TenantId.ToString("N") + ":" +
        BillingPeriodId.ToString("N");
}

/// <summary>由帳務唯一擁有者提供的已核對原帳單、原帳期與入帳證據。</summary>
/// <param name="Source">原帳期的正式組織、教會及主鍵。</param>
/// <param name="EventId">在同一原入帳交易保存的事件識別。</param>
/// <param name="BillId">屬於該帳期的正式應收帳單。</param>
/// <param name="SellerId">主機確認可用的原發票賣方識別，已綁定的帳期不可改綁到另一賣方。</param>
/// <param name="IsTestSeller">確認賣方及其通道在核定的測試邊界，未知時一律為 false。</param>
/// <param name="MerchantId">原付款帳單所綁定的商店識別。</param>
/// <param name="OrderNumber">由帳務持有的原付款商戶訂單。</param>
/// <param name="Amount">權威應收的精確金額，不換匯或捨入。</param>
/// <param name="Currency">權威應收的明示幣別。</param>
/// <param name="IsCommitted">已確定原應收與已付款事件同交易提交。</param>
/// <param name="Evidence">供應商原入帳回執的去敏核驗結果，缺漏時為空。</param>
public sealed record BillingInvoicePayment(
    BillingInvoiceSource Source, Guid EventId, Guid BillId, Guid SellerId, bool IsTestSeller,
    string MerchantId, string OrderNumber, decimal Amount, string Currency, bool IsCommitted,
    BillingPaymentEvidence? Evidence)
{
    /// <summary>一般診斷不展開帳務、證據或賣方資料。</summary>
    public override string ToString() => nameof(BillingInvoicePayment);
}

/// <summary>付款擁有者從已驗證的供應商證據抽出的去敏入帳最小值。</summary>
/// <param name="TenantId">已經由帳務綁定證據範圍的正式教會。</param>
/// <param name="MerchantId">供應商證據所指向的原商店。</param>
/// <param name="OrderNumber">供應商證據所指向的原商戶訂單。</param>
/// <param name="Amount">供應商明示的精確入帳金額。</param>
/// <param name="Currency">供應商明示的幣別。</param>
/// <param name="PaidAtUtc">權威已入帳時間，使用 UTC。</param>
/// <param name="IsVerified">已通過供應商真實性驗證，不能由回跳值產生。</param>
/// <param name="IsSettled">具有明確的最終成功入帳證據，已受理或未知一律為 false。</param>
public sealed record BillingPaymentEvidence(
    Guid TenantId, string MerchantId, string OrderNumber, decimal Amount, string Currency,
    DateTimeOffset PaidAtUtc, bool IsVerified, bool IsSettled)
{
    /// <summary>一般診斷不展開原始帳務證據。</summary>
    public override string ToString() => nameof(BillingPaymentEvidence);
}

/// <summary>帳務端權威讀回，實作須在完整組織與教會範圍內定位原交易事件。</summary>
public interface IBillingInvoiceAuthority
{
    /// <summary>核對同組織、教會、事件與帳單後讀回原帳期及證據。無法證實時回空，不以通知補寫資料。</summary>
    Task<BillingInvoicePayment?> ReadAsync(
        Guid organizationId, Guid tenantId, Guid eventId, Guid billId, CancellationToken cancellationToken);
}

/// <summary>比對成功後才能傳入共通電子發票的業務輸入。賣方及付款關聯均須來自正式權威。</summary>
/// <param name="Source">原帳期唯一開立來源。</param>
/// <param name="SellerId">伺服器核驗的既有賣方。</param>
/// <param name="BillId">已核驗的正式應收帳單，不能當成帳期唯一鍵。</param>
/// <param name="MerchantId">已與原支付證據完全關聯的商店。</param>
/// <param name="BillingOrderNumber">已與原支付證據完全關聯的商戶原單，非發票通道原號。</param>
/// <param name="Amount">已核驗的精確金額。</param>
/// <param name="Currency">已核驗的明示幣別。</param>
public sealed record BillingInvoiceIntent(
    BillingInvoiceSource Source, Guid SellerId, Guid BillId, string MerchantId, string BillingOrderNumber,
    decimal Amount, string Currency)
{
    /// <summary>不將帳務關聯與金額串入日誌文字。</summary>
    public override string ToString() => nameof(BillingInvoiceIntent);
}

/// <summary>共通發票層已持久化並完成通道證據分類的開立／存證狀態。</summary>
public enum BillingInvoiceState
{
    /// <summary>意圖已保存或通道已受理，未取得可確認開立的證據。</summary>
    Pending = 0,
    /// <summary>開立結果不明。只查共通層已記錄的原通道號碼。</summary>
    Unknown = 1,
    /// <summary>確認開立且具正式發票編號，平台存證尚未確認。</summary>
    Issued = 2,
    /// <summary>確認原發票已完成平台存證。</summary>
    Deposited = 3,
    /// <summary>共通層確認已驗證、關聯相符且代碼明確的拒絕。</summary>
    NeedsFix = 4,
    /// <summary>共通層確認無法自動收斂，保留原操作供人工核對。</summary>
    ManualReview = 5
}

/// <summary>正式發票擁有者提供的單一意圖快照，版次依同一發票持久更新順序單調遞增。</summary>
/// <param name="Intent">提交時原始業務關聯，供租戶、賣方與支付證據交叉核對。</param>
/// <param name="InvoiceId">發票正式主鍵，重播不得變更。</param>
/// <param name="ChannelOrderNumber">共通發票規則首筆提交保存的原通道編號，未知時不得重新產生。</param>
/// <param name="State">共通發票依權威證據分類的目前持久狀態。</param>
/// <param name="Revision">正式發票快照屬於同一意圖的單調版次。</param>
/// <param name="InvoiceNumber">只有已開立或已存證的快照帶已確認正式發票號碼。</param>
public sealed record InvoiceIssueSnapshot(
    BillingInvoiceIntent Intent, Guid InvoiceId, string ChannelOrderNumber,
    BillingInvoiceState State, ulong Revision, string? InvoiceNumber = null)
{
    /// <summary>一般診斷不展開發票或通道號碼。</summary>
    public override string ToString() => nameof(InvoiceIssueSnapshot);
}

/// <summary>共通電子發票配接邊界，其唯一擁有者保留原來源、原通道號與原佇列。</summary>
public interface IBillingInvoiceLedger
{
    /// <summary>依完整原帳期範圍解析已固定的賣方並查原意圖。只有已證實尚未建立意圖時回空，查詢不明須中止。</summary>
    Task<InvoiceIssueSnapshot?> FindBySourceAsync(BillingInvoiceSource source, CancellationToken cancellationToken);

    /// <summary>
    /// 用正式帳期在資料庫先原子固定唯一賣方，再以共通層來源索引原子建立意圖與佇列，或讀回原意圖。
    /// 兩個呼叫同時查無時仍須收斂到原賣方。發現賣方已有綁定時讀回同教會原意圖或安全中止，不能向第二個
    /// 賣方建立。若帳期先固定但共通層提交不明，重播保留固定賣方與來源，沿共通層原意圖重讀。本呼叫不送件。
    /// </summary>
    Task<InvoiceIssueSnapshot> CreateOrReadAsync(BillingInvoiceIntent intent, CancellationToken cancellationToken);

    /// <summary>以同賣方、同來源、同正式發票及原通道號向權威發票擁有者唯讀查回，不能呼叫建立或重送。</summary>
    /// <returns>證據可核對時回原意圖快照。查無或無法確認時回空，讓橋保留未知。</returns>
    Task<InvoiceIssueSnapshot?> ReadOriginalAsync(InvoiceIssueSnapshot original, CancellationToken cancellationToken);
}
