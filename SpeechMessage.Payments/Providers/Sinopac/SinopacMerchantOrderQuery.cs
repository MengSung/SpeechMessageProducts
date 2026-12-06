/*
 * 檔案整體說明
 * 目的與定位：實作永豐 V2.6 §8.4 商戶單號查證，使用共同 Nonce／AES／驗簽管線。
 * 主要功能與流程：向伺服器固定的商店以原單查詢，驗簽後檢查唯一的 OrderList 列、商店、原單、付款類型、幣別及金額。只有完整證據交付可判定交易的狀態碼。缺明示幣別但已核對其餘關聯時，另外交付不含機密的有限診斷，交易仍未知。
 * 使用邊界與維護：款項資料及 profile 限當次呼叫，交易明細內不取 token、卡號或其他敏感欄位。只允許信用卡及精確 TWD；欄位缺漏或回報形狀不明即拒絕判定。
 * 資源與失敗：借用現有 HttpClient owner 與大小上限，沿用 request/response 的取消、等待與釋放。正常呼叫端取消原樣向上，逾時或供應商結果不足只交付未知證據。
 * 驗證方式：以合成加密回應檢查 §8.4 封包及多種不符，並以既有 §8.5 測試守住相容性。未接正式或沙箱商家。
 */
using System.Globalization;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using Newtonsoft.Json;
using SpeechMessage.Payments.Abstractions;
using SpeechMessage.Payments.Configuration;
using SpeechMessage.Payments.Models;

namespace SpeechMessage.Payments.Providers.Sinopac;

/// <summary>永豐商戶原單讀回只借用既有簽章傳輸，與 PayToken 查詢各走自己的請求形狀。</summary>
internal sealed partial class SinopacPaymentProvider : IPaymentMerchantOrderQueryProvider
{
    /// <summary>對可信原單進行一次唯讀查證。缺失及不符都沒有發布權威的銀行交易狀態。只有缺幣別且完整驗過原單其餘欄位時才附診斷。</summary>
    public async Task<PaymentMerchantOrderQueryResult> QueryByMerchantOrderAsync(PaymentMerchantProfile profile,
        PaymentMerchantOrderQueryRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (request.MerchantOrderNumber is not { Length: >= 1 and <= 100 } order ||
            order.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) || request.PaymentType != "C" ||
            request.ExpectedAmount.Currency != "TWD" || request.ExpectedAmount.Amount is <= 0 or > int.MaxValue / 100m)
            return QueryUnknown(PaymentErrorKind.RequestInvalid, "OrderQuery:InvalidScope");

        decimal minorAmount = request.ExpectedAmount.Amount * 100m;
        if (decimal.Truncate(minorAmount) != minorAmount)
            return QueryUnknown(PaymentErrorKind.RequestInvalid, "OrderQuery:InvalidAmount");

        try
        {
            string shop = SinopacRequestMapper.GetRequiredCredential(profile, "ShopNo");
            var response = await SendOrderAsync<MerchantOrderRequest, MerchantOrderResponse>(
                profile, new MerchantOrderRequest { ShopNo = shop, OrderNo = order },
                SinopacApiService.OrderQuery, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            if (response.ShopNo != shop || response.Status != "S" || response.OrderList is not [ { } transaction ] ||
                transaction.OrderNo != order || transaction.PayType != request.PaymentType ||
                !int.TryParse(transaction.Amount, NumberStyles.None, CultureInfo.InvariantCulture, out int paid) ||
                paid != minorAmount || transaction.PayStatus is not { Length: >= 1 and <= 16 } status ||
                status.Any(c => !char.IsAsciiLetterOrDigit(c)))
                return QueryUnknown(PaymentErrorKind.SerializationFailure, "OrderQuery:UnverifiedCorrelation");

            if (transaction.CurrencyID == request.ExpectedAmount.Currency)
                return new PaymentMerchantOrderQueryResult(true, status, PaymentError.None);

            var unknown = QueryUnknown(PaymentErrorKind.SerializationFailure, "OrderQuery:UnverifiedCorrelation");
            // 已明示不同幣別屬關聯衝突。只對缺幣別且其他關聯已驗的單筆結果附受限診斷。
            if (!string.IsNullOrEmpty(transaction.CurrencyID))
                return unknown;

            string? description = response.Description;
            if (description is not { Length: > 0 and <= 512 } || description.Any(char.IsControl) ||
                profile.Credentials.Values.Any(secret => secret is { Length: >= 4 } &&
                    description.Contains(secret, StringComparison.Ordinal)) ||
                UnsafeCreateDiagnostic().IsMatch(description))
                description = null;
            return unknown with { Diagnostics = new PaymentMerchantOrderDiagnostics(status, response.Status, description) };
        }
        catch (PaymentConfigurationException)
        {
            return QueryUnknown(PaymentErrorKind.ConfigurationInvalid, "OrderQuery:Configuration");
        }
        catch (SinopacRequestException ex)
        {
            return QueryUnknown(ex.ErrorKind, ex.DiagnosticCode);
        }
        catch (SinopacSignatureException)
        {
            return QueryUnknown(PaymentErrorKind.SignatureInvalid, "OrderQuery:Signature");
        }
        catch (Exception ex) when (ex is JsonException or CryptographicException or FormatException)
        {
            return QueryUnknown(PaymentErrorKind.SerializationFailure, "OrderQuery:Unreadable");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return QueryUnknown(PaymentErrorKind.NetworkFailure, "OrderQuery:Timeout");
        }
        catch (Exception ex) when (IsNetworkTransportException(ex))
        {
            return QueryUnknown(PaymentErrorKind.NetworkFailure, "OrderQuery:Transport");
        }
    }

    /// <summary>以固定錯誤分類與階段結束，避免回應或例外本文離開 provider。</summary>
    private static PaymentMerchantOrderQueryResult QueryUnknown(PaymentErrorKind kind, string code) =>
        new(false, null, new PaymentError { Kind = kind, Code = code, Message = code });

    /// <summary>V2.6 §8.4 只提交商店與已保存的原商戶單號。</summary>
    [DataContract]
    internal sealed class MerchantOrderRequest : ISinopacRequest
    {
        /// <summary>由伺服器固定 profile 提供的唯一商店。</summary>
        [DataMember] public string ShopNo { get; set; } = "";
        /// <summary>伺服器保存的原商戶訂單，不送 PayToken。</summary>
        [DataMember] public string OrderNo { get; set; } = "";
    }

    /// <summary>銀行外層簽章涵蓋約定的純量欄位。內層仍須在已驗 HTTPS／AES 回應內做完整關聯檢查。</summary>
    [DataContract]
    internal sealed class MerchantOrderResponse
    {
        /// <summary>銀行實際回傳的商店。缺席不可用原請求補值。</summary>
        [DataMember] public string? ShopNo { get; set; }
        /// <summary>銀行查詢時間的原值，參與外層簽章。</summary>
        [DataMember] public string? Date { get; set; }
        /// <summary>查詢服務結果，成功僅代表可解析明細。</summary>
        [DataMember] public string? Status { get; set; }
        /// <summary>銀行原查詢說明參與驗簽，僅在安全診斷守門通過時保留。</summary>
        [DataMember] public string? Description { get; set; }
        /// <summary>原單明細。個案必須恰為一列，不能從多筆中任選。</summary>
        [DataMember] public MerchantOrderRow?[]? OrderList { get; set; }
    }

    /// <summary>只映射關聯所需的五個欄位，沒有卡片或授權憑證。</summary>
    [DataContract]
    internal sealed class MerchantOrderRow
    {
        /// <summary>回傳商戶單號，須完全符合伺服器保存原值。</summary>
        [DataMember] public string? OrderNo { get; set; }
        /// <summary>回傳的銀行付款類型，須與原單一致。</summary>
        [DataMember] public string? PayType { get; set; }
        /// <summary>明示幣別；未回傳時不能以商店預設補成成功。</summary>
        [DataMember] public string? CurrencyID { get; set; }
        /// <summary>回傳最小單位整數金額，不容許重新捨入。</summary>
        [DataMember] public string? Amount { get; set; }
        /// <summary>銀行對此交易的有限狀態碼，不能由外層查詢結果推算。</summary>
        [DataMember] public string? PayStatus { get; set; }
    }
}
