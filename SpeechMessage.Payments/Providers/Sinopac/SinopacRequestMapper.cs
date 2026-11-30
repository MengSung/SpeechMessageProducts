/*
 * 檔案整體說明
 *
 * 目的與定位：將中立付款及撥款請求轉成永豐 QPay 建單／付款查詢／撥款查詢 payload。QPay 欄位與最小單位換算僅留在 provider core，
 * 宿主產品不直接建立 CreOrderReq。
 *
 * 主要功能與流程：
 * 本檔宣告 SinopacRequestMapper。
 * 主要操作入口包含 MapCreateRequest、MapOrderPayQuery、MapAllotQuery、GetRequiredCredential、GetXKeyId、TryGetCredential、ToMinorUnit、
 * NormalizeCurrency、ResolvePayType、ParseExpBillingDays；其餘入口見下方成員契約。
 *
 * 使用邊界與維護：
 * 建單金額由 PaymentCreateRequest.Total.Amount 轉為整數分，幣別取 Money.Currency；profile 憑證只在單次 mapping 取用，不由 mapper 保存。
 * 本檔不執行網路或跨請求共享狀態；延後請款天數若有提供，必須符合永豐 V2.6 的 1–30 範圍且在傳輸前拒絕無效值。
 * DateTime.Now 到期日既有行為不在 P4-02 修改範圍。
 * 可沿 SpeechMessage.Payments.Tests/Providers/Sinopac/SinopacProviderTests.cs、
 * SpeechMessage.Payments/Providers/Sinopac/SinopacCrypto.cs、
 * SpeechMessage.Payments/Providers/Sinopac/SinopacPaymentProvider.cs 追查目前工作樹中的合作／使用位置。
 */
using System.Globalization;
using SpeechMessage.Payments.Configuration;
using SpeechMessage.Payments.Models;

namespace SpeechMessage.Payments.Providers.Sinopac;

/// <summary>
/// 將通用付款請求轉成永豐 QPay 建單/查詢 payload。
/// QPay 欄位名稱仍保留在 provider core 內，宿主產品不再直接建立 CreOrderReq。
/// </summary>
internal static class SinopacRequestMapper
{
    /// <summary>將已由 Gateway 驗證為 provider 支援幣別的 Money 請求映射成永豐建單 payload。</summary>
    /// <param name="profile">resolver 選定且含必要商店欄位的 profile；只在此映射期間讀取。</param>
    /// <param name="request">付款請求；金額來源固定為 Total，不讀取 obsolete Amount／Currency。</param>
    /// <returns>永豐協定建單資料，金額以最小單位整數表示。</returns>
    public static SinopacOrderCreateRequest MapCreateRequest(
        PaymentMerchantProfile profile,
        PaymentCreateRequest request)
    {
        var payType = ResolvePayType(request);
        var payload = new SinopacOrderCreateRequest
        {
            ShopNo = GetRequiredCredential(profile, "ShopNo"),
            OrderNo = request.ProductOrderId,
            Amount = ToMinorUnit(request.Total.Amount),
            CurrencyID = NormalizeCurrency(request.Total.Currency),
            PrdtName = request.Description,
            ReturnURL = FirstNonEmpty(request.Callbacks.ReturnUrl, request.Callbacks.SuccessUrl),
            BackendURL = request.Callbacks.BackendUrl,
            PayType = payType,
            Memo = GetMetadata(request, "Memo"),
            Param1 = GetMetadata(request, "Param1", "FeeId"),
            Param2 = GetMetadata(request, "Param2", "Organization"),
            Param3 = GetMetadata(request, "Param3", "Category", "CreditCategory")
        };

        if (string.Equals(payType, "A", StringComparison.OrdinalIgnoreCase))
        {
            // ATM/匯款走 ATMParam；到期日未提供時沿用舊版預設十天。
            payload.ATMParam = new SinopacOrderCreateAtmRequest
            {
                ExpireDate = FirstNonEmpty(
                    GetMetadata(request, "ExpireDate"),
                    DateTime.Now.AddDays(10).ToLocalTime().ToString("yyyyMMdd", CultureInfo.InvariantCulture))
            };
        }
        else
        {
            // 信用卡/行動支付/LinePay 仍使用 CardParam。定期定額預設由宿主產品 adapter 補齊。
            payload.CardParam = new SinopacOrderCreateCardRequest
            {
                AutoBilling = FirstNonEmpty(GetMetadata(request, "AutoBilling"), "Y"),
                ExpBillingDays = ParseExpBillingDays(GetMetadata(request, "ExpBillingDays")),
                ExpMinutes = ParseNullableInt(GetMetadata(request, "ExpMinutes")),
                PayTypeSub = FirstNonEmpty(
                    request.PaymentMethodSubType,
                    GetMetadata(request, "PayTypeSub"),
                    "ONE"),
                Staging = GetMetadata(request, "Staging"),
                DeductTotalNum = ParseNullableInt(GetMetadata(request, "DeductTotalNum")),
                PeriodType = GetMetadata(request, "PeriodType"),
                DeductFreq = ParseNullableInt(GetMetadata(request, "DeductFreq")),
                CCToken = GetMetadata(request, "CCToken")
            };
        }

        return payload;
    }

    /// <summary>將中立付款查詢參照映射成永豐 PayToken 查詢 payload。</summary>
    /// <param name="profile">resolver 選定的永豐商店 profile。</param>
    /// <param name="request">含產品訂單與 provider 交易參照的查詢請求。</param>
    /// <returns>不含宿主型別的永豐查詢 payload。</returns>
    public static SinopacOrderPayQueryRequest MapOrderPayQuery(
        PaymentMerchantProfile profile,
        PaymentQueryRequest request)
    {
        return new SinopacOrderPayQueryRequest
        {
            ShopNo = GetRequiredCredential(profile, "ShopNo"),
            PayToken = request.ProviderOrderRef
        };
    }

    /// <summary>
    /// 將中立撥款查詢映射成永豐舊協定欄位；日期固定為 invariant yyyyMMdd，付款類型只接受 C、M、A。
    /// 商店編號僅從 resolver 選出的 profile 讀取，不接受 request 覆寫。
    /// </summary>
    /// <param name="profile">本次操作選定的永豐 profile，credential 只在 mapping 時讀取。</param>
    /// <param name="request">包含日期區間及受限付款類型的中立撥款請求。</param>
    /// <returns>具備 ShopNo、AllotDateS、AllotDateE、PayType 的永豐內部 request DTO。</returns>
    /// <exception cref="ArgumentException">日期區間倒置或付款類型不在核准集合。</exception>
    public static SinopacAllotQueryRequest MapAllotQuery(
        PaymentMerchantProfile profile,
        PaymentAllotQueryRequest request)
    {
        if (request.FromDate > request.ToDate)
        {
            throw new ArgumentException("Allot query date range is invalid.", nameof(request));
        }

        if (request.PaymentType is not ("C" or "M" or "A"))
        {
            throw new ArgumentException("Allot query payment type is invalid.", nameof(request));
        }

        return new SinopacAllotQueryRequest
        {
            ShopNo = GetRequiredCredential(profile, "ShopNo"),
            AllotDateS = request.FromDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture),
            AllotDateE = request.ToDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture),
            PayType = request.PaymentType
        };
    }

    /// <summary>取得非空的指定永豐憑證；訊息只回報 profile 名稱及缺少的鍵名，不回報憑證值。</summary>
    /// <param name="profile">本次操作選定的永豐 profile。</param>
    /// <param name="key">必要憑證鍵名。</param>
    /// <returns>該憑證值，供呼叫端即時使用。</returns>
    internal static string GetRequiredCredential(PaymentMerchantProfile profile, string key)
    {
        if (TryGetCredential(profile, key, out var value))
        {
            return value;
        }

        throw new PaymentConfigurationException($"Sinopac profile '{profile.Name}' is missing credential '{key}'.");
    }

    /// <summary>取得永豐 X-KeyID 標頭值，接受舊設定鍵大小寫別名但不輸出憑證。</summary>
    /// <param name="profile">本次操作選定的永豐 profile。</param>
    /// <returns>本次 HTTP 請求所需的 X-KeyID。</returns>
    internal static string GetXKeyId(PaymentMerchantProfile profile)
    {
        if (TryGetCredential(profile, "XKeyId", out var value) ||
            TryGetCredential(profile, "XKeyID", out value))
        {
            return value;
        }

        throw new PaymentConfigurationException($"Sinopac profile '{profile.Name}' is missing credential 'XKeyId'.");
    }

    private static bool TryGetCredential(
        PaymentMerchantProfile profile,
        string key,
        out string value)
    {
        if (profile.Credentials.TryGetValue(key, out value!) &&
            !string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        value = string.Empty;
        return false;
    }

    private static int ToMinorUnit(decimal amount)
    {
        return decimal.ToInt32(decimal.Round(amount * 100m, 0, MidpointRounding.AwayFromZero));
    }

    private static string NormalizeCurrency(string currency)
    {
        return string.IsNullOrWhiteSpace(currency) ? "TWD" : currency;
    }

    /// <summary>以相同優先序判定永豐付款類型，供定期入口及一般建單映射共用。</summary>
    /// <param name="request">本次付款資料；Metadata 明確指定的 PayType 優先於中立付款方法。</param>
    /// <returns>目前請求實際會交給 QPay 的付款類型；未指定時由既有中立映射推導。</returns>
    internal static string ResolvePayType(PaymentCreateRequest request)
    {
        // 宿主產品 adapter 可能明確帶 PayType；若沒有，neutral PaymentMethod 再轉成 QPay PayType。
        var configuredPayType = GetMetadata(request, "PayType");
        if (!string.IsNullOrWhiteSpace(configuredPayType))
        {
            return configuredPayType;
        }

        if (string.Equals(request.PaymentMethod, "ATM", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(request.PaymentMethod, "A", StringComparison.OrdinalIgnoreCase))
        {
            return "A";
        }

        return "C";
    }

    private static int? ParseNullableInt(string value)
    {
        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }

    /// <summary>
    /// 驗證選用的延後請款天數並回傳整數值。V2.6 限定 1–30；空白表示不指定，
    /// 格式錯誤或超界則在建立 HTTP 請求前 fail closed，避免銀行忽略無效的請款排程。
    /// </summary>
    /// <param name="value">中立請求提供的十進位天數字串，不包含任何秘密或跨請求狀態。</param>
    /// <returns>未指定時為 null；有效時為 1 至 30 的原始整數值。</returns>
    /// <exception cref="ArgumentOutOfRangeException">值不是純十進位整數或不在 1–30 範圍。</exception>
    private static int? ParseExpBillingDays(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var days) ||
            days is < 1 or > 30)
        {
            throw new ArgumentOutOfRangeException(
                "ExpBillingDays",
                "Sinopac delayed capture days must be between 1 and 30.");
        }

        return days;
    }

    private static string GetMetadata(PaymentCreateRequest request, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (request.Metadata.TryGetValue(key, out var value) &&
                !string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }

        return string.Empty;
    }

    private static string FirstNonEmpty(params string[] values)
    {
        return values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? string.Empty;
    }
}
