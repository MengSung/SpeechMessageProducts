/*
 * 檔案整體說明
 * 目的與定位：提供選擇性的商戶原單唯讀查詢，讓建單回覆遺失時能沿伺服器產生的訂單號查證。
 * 主要功能與流程：Gateway 用固定部署 profile 選定適用 provider；提供原單、付款類型及金額的查證條件。只有完整驗簽及關聯的唯一結果可發布。
 * 使用邊界與維護：輸入不帶銀行 PayToken、卡號、金鑰或自訂網址。輸出缺完整證據時表示未知，其次要傳輸錯誤分類不得作交易失敗。已驗簽且其餘原單關聯完整時可附受限診斷，診斷不替代幣別證據。
 * 資源與驗證：本檔為純值和介面，不持有憑證或資源。實作者負責 request、response 與有界取消。測試使用合成傳輸及簽章。
 */
using SpeechMessage.Localization;
using SpeechMessage.Payments.Configuration;
using SpeechMessage.Payments.Models;

namespace SpeechMessage.Payments.Abstractions;

/// <summary>由伺服器固定 profile 與原付款意圖建立的唯讀查詢條件。</summary>
/// <param name="ProfileName">伺服器指定的商店 profile 名稱，不包含銀行憑證。</param>
/// <param name="MerchantOrderNumber">付款意圖已保存的原商戶訂單號，不在此產生新單號。</param>
/// <param name="PaymentType">銀行規格付款類型，現有可選實作只接受一般信用卡 C。</param>
/// <param name="ExpectedAmount">保存於原付款意圖的精確金額與幣別。</param>
public sealed record PaymentMerchantOrderQueryRequest(string ProfileName, string MerchantOrderNumber,
    string PaymentType, Money ExpectedAmount);

/// <summary>可供產品判讀的已驗原單投影。幣別證據與其他原單關聯分開交付，缺欄時不得由查詢條件補入。</summary>
/// <param name="Verified">驗簽及商店、原單、付款類型與金額關聯均確認才為 true；不代表已驗幣別。</param>
/// <param name="ProviderStatus">已確認且格式受限的銀行交易狀態碼，未知或缺欄時可為 null。</param>
/// <param name="Error">唯讀查證失敗的有限分類，不能據此推論銀行交易失敗。</param>
public sealed record PaymentMerchantOrderQueryResult(bool Verified, string? ProviderStatus, PaymentError Error)
{
    /// <summary>僅在供應商文件明確提供且回覆已驗簽時填入的幣別；沒有欄位時必須保持 null。</summary>
    public string? VerifiedCurrency { get; init; }

    /// <summary>已驗原單的受限診斷。診斷不代表可確認付款終態。</summary>
    public PaymentMerchantOrderDiagnostics? Diagnostics { get; init; }
}

/// <summary>已驗簽且其餘原單關聯均相符的純診斷欄位。供已授權的原單查詢消費，無持有、連線或資料落地行為。</summary>
/// <param name="ProviderStatus">銀行原交易狀態碼，必須符合有限的 ASCII 格式。</param>
/// <param name="ProviderCode">銀行查詢服務回覆代碼，不代表交易終態。</param>
/// <param name="ProviderMessage">符合長度與敏感資料守門的原文，無法安全保留時為 null。</param>
public sealed record PaymentMerchantOrderDiagnostics(string ProviderStatus, string ProviderCode, string? ProviderMessage);

/// <summary>以伺服器提供的原商戶單號唯讀確認，保留既有 PayToken 查詢契約。</summary>
public interface IPaymentMerchantOrderQueryGateway
{
    /// <summary>將查詢交給固定 profile 的可選 provider，無完整銀行證據時不得推論交易失敗。</summary>
    Task<PaymentMerchantOrderQueryResult> QueryByMerchantOrderAsync(PaymentMerchantOrderQueryRequest request,
        CancellationToken cancellationToken = default);
}

/// <summary>由 Gateway 在解析固定 profile 後呼叫的 provider 專用入口。</summary>
internal interface IPaymentMerchantOrderQueryProvider
{
    /// <summary>僅使用傳入的組合根 profile，借用原有 provider HTTP 生命週期。</summary>
    Task<PaymentMerchantOrderQueryResult> QueryByMerchantOrderAsync(PaymentMerchantProfile profile,
        PaymentMerchantOrderQueryRequest request, CancellationToken cancellationToken);
}
