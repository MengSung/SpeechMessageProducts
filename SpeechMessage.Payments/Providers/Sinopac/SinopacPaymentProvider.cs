/*
 * 檔案整體說明
 *
 * 目的與定位：永豐 QPay provider 實作，宣告支援 TWD，並集中處理 Nonce、AES、簽章、綁卡、建單、付款查詢及撥款查詢封包；
 * 外層 APIService 一律由固定對照輸出規格服務名稱，不使用 enum 數值。
 *
 * 主要功能與流程：
 * 本檔宣告 SinopacPaymentProvider、SinopacRequestException、SinopacSignatureException。
 * 主要操作入口包含 CreatePaymentAsync、QueryPaymentAsync、ParseCallbackAsync、ResolveEndpoint、BuildCreateProviderData、
 * QueryAllotAsync、ResolveCreateResult、BuildQueryProviderData；其餘入口見下方成員契約。
 * 綁定卡無二次驗證頁時，只有驗簽後同商店、同單、方式及金額完整吻合的成功回應才能回待查詢；不代表付款或入帳完成。
 * 建單只將參數名稱精確為 ExpBillingDays 的延後請款格式／範圍拒絕轉成固定 RequestInvalid；其他範圍例外仍向外傳播，
 * 以免把程式錯誤誤分類成呼叫端輸入拒絕。
 *
 * 使用邊界與維護：
 * 本 provider 只借用 DI 提供且由 Host 管理生命週期的 HttpClient；每次請求／回應由 using 關閉，
 * 回應以 ResponseHeadersRead 逐步讀取並受固定位元組上限與涵蓋本文的總逾時保護，序列化金額以 Money 為核心來源。
 * 撥款查詢只將固定階段、數字 HTTP 狀態與符合格式的短 APIM code 暴露給呼叫端；任何回應本文都不進例外訊息或診斷欄位。
 * 請求 profile 是單次呼叫輸入，不快取憑證；X-KeyID 僅寫入該次 HttpRequestMessage，不使用共享 DefaultRequestHeaders 或跨呼叫鎖。
 * typed HttpClient 的共用 handler 關閉 cookie 與自動轉址，避免商店 session 被保留或敏感標頭跟隨轉址；API endpoint 僅允許 HTTPS。
 * 綁卡明文 token 只在單次 provider 操作期間存在，核心結果只交付 profile-bound AEAD 封裝。
 * 可沿 SpeechMessage.Payments.Tests/Providers/Sinopac/SinopacProviderTests.cs、
 * SpeechMessage.Payments/DependencyInjection/ServiceCollectionExtensions.cs 追查目前工作樹中的合作／使用位置。
 */
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using SpeechMessage.Payments.Abstractions;
using SpeechMessage.Payments.Configuration;
using SpeechMessage.Payments.Diagnostics;
using SpeechMessage.Payments.Models;
using SpeechMessage.Localization;

namespace SpeechMessage.Payments.Providers.Sinopac;

/// <summary>
/// 永豐 QPay provider 實作。
/// 這裡集中處理 Nonce、AES 加解密、簽章、建單與查詢封包；
/// 宿主產品端只拿 normalized result，不再自行組永豐 protocol。
/// </summary>
internal sealed partial class SinopacPaymentProvider :
    IPaymentProvider,
    IPaymentAllotProvider,
    IPaymentCardBinding,
    IPaymentOrderMaintenance,
    IPaymentRecurring
{
    private const string CurrentVersion = "1.0.0";

    /// <summary>
    /// 限制每次永豐 HTTP 回應本文的 UTF-8／宣告字元集原始位元組數；超限時只多讀一個位元組便拒絕，
    /// 避免未知 Content-Length 或 chunked 回應在 JSON 反序列化前無界佔用記憶體。
    /// </summary>
    internal const int MaximumResponseBodyBytes = 4 * 1024 * 1024;

    private static readonly Encoding StrictUtf8Encoding = new UTF8Encoding(false, true);
    private static readonly JsonSerializerSettings SerializerSettings = new()
    {
        NullValueHandling = NullValueHandling.Ignore,
        DefaultValueHandling = DefaultValueHandling.Ignore
    };

    private readonly HttpClient _httpClient;
    private static readonly IReadOnlyCollection<string> SupportedCurrencyCodes = Array.AsReadOnly(new[] { "TWD" });

    /// <summary>
    /// 建立永豐 provider；HttpClient 由 DI typed-client 註冊管理，本類別只借用該 client，
    /// profile 憑證只在各方法呼叫期間使用。
    /// </summary>
    /// <param name="httpClient">由 DI 提供且由 Host 管理生命週期的 HTTP client。</param>
    public SinopacPaymentProvider(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    /// <summary>提供 Gateway 對應永豐 profile 的固定 provider 種類。</summary>
    public PaymentProviderKind ProviderKind => PaymentProviderKind.Sinopac;

    /// <summary>永豐 QPay 建單僅接受 TWD；回應金額也以 TWD Money 正規化。</summary>
    public IReadOnlyCollection<string> SupportedCurrencies => SupportedCurrencyCodes;

    /// <summary>建立永豐付款；Money 金額由 mapper 依 TWD 金額契約轉成整數分，所有 HTTP I/O 都傳遞呼叫端取消權杖。</summary>
    /// <remarks>
    /// mapper 對延後請款天數的格式或範圍拒絕會回傳固定 RequestInvalid，且在任何 HTTP I/O 前結束。
    /// 只有 <see cref="ArgumentOutOfRangeException.ParamName"/> 精確等於 ExpBillingDays 才正規化；其他範圍例外保留為程式錯誤向外傳播。
    /// </remarks>
    /// <param name="profile">resolver 選定的單商店設定，只供此操作使用，不會快取憑證。</param>
    /// <param name="request">含 Money 總額及中立付款欄位的建立請求。</param>
    /// <param name="cancellationToken">呼叫端取消權杖，傳遞至各次 HTTP 傳輸。</param>
    /// <returns>永豐回應正規化後的建立結果；預期 provider 錯誤轉為 PaymentError。</returns>
    public async Task<PaymentCreateResult> CreatePaymentAsync(
        PaymentMerchantProfile profile,
        PaymentCreateRequest request,
        CancellationToken cancellationToken)
    {
        SinopacOrderCreateRequest? payload = null;
        var startedBankProtocol = false;
        try
        {
            payload = SinopacRequestMapper.MapCreateRequest(profile, request);
            if (request.Metadata.TryGetValue("ProtectedBindToken", out var protectedBindToken) &&
                !string.IsNullOrWhiteSpace(protectedBindToken))
            {
                if (payload.CardParam is null ||
                    !string.Equals(payload.PayType, "C", StringComparison.OrdinalIgnoreCase) ||
                    !request.Metadata.TryGetValue("BindNo", out var bindNo) ||
                    string.IsNullOrWhiteSpace(bindNo) ||
                    payload.CardParam.ExpBillingDays is null)
                {
                    return CreateError(
                        request.ProductOrderId,
                        PaymentErrorKind.RequestInvalid,
                        "Protected card binding requires a credit-card request, BindNo, and ExpBillingDays.");
                }

                payload.CardParam.BindNo = bindNo;
                payload.CardParam.AutoBilling = "N";
                payload.CardParam.BindToken = SinopacBindTokenProtector.Unprotect(
                    profile,
                    SinopacRequestMapper.GetRequiredCredential(profile, "ShopNo"),
                    bindNo,
                    protectedBindToken);
            }

            startedBankProtocol = true;
            var response = await SendOrderAsync<SinopacOrderCreateRequest, SinopacOrderCreateResponse>(
                profile,
                payload,
                SinopacApiService.OrderCreate,
                cancellationToken);

            return ResolveCreateResult(payload, response, request.ProductOrderId, profile.Credentials.Values);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (ArgumentOutOfRangeException ex)
            when (string.Equals(ex.ParamName, "ExpBillingDays", StringComparison.Ordinal))
        {
            // ParseExpBillingDays 只用此參數名稱標記呼叫端提供的延後請款天數格式／範圍錯誤；
            // 以固定安全訊息回傳業務拒絕，其他 ArgumentOutOfRangeException 不攔截，避免掩蓋程式錯誤。
            return CreateError(
                request.ProductOrderId,
                PaymentErrorKind.RequestInvalid,
                "ExpBillingDaysInvalid");
        }
        catch (PaymentConfigurationException ex)
        {
            return CreateError(request.ProductOrderId, PaymentErrorKind.ConfigurationInvalid, ex.Message);
        }
        catch (SinopacRequestException ex)
        {
            return CreateError(request.ProductOrderId,
                ex.ErrorKind == PaymentErrorKind.ProviderRejected ? PaymentErrorKind.Unexpected : ex.ErrorKind,
                ex.DiagnosticCode, PaymentStatus.Unknown);
        }
        catch (SinopacSignatureException ex)
        {
            return CreateError(request.ProductOrderId, PaymentErrorKind.SignatureInvalid, ex.Message, PaymentStatus.Unknown);
        }
        catch (JsonException)
        {
            return CreateError(request.ProductOrderId, PaymentErrorKind.SerializationFailure, "Order:Unreadable", PaymentStatus.Unknown);
        }
        catch (CryptographicException)
        {
            return InvalidCreatePayload(request.ProductOrderId, startedBankProtocol);
        }
        catch (FormatException)
        {
            return InvalidCreatePayload(request.ProductOrderId, startedBankProtocol);
        }
        catch (TaskCanceledException)
        {
            return CreateError(request.ProductOrderId, PaymentErrorKind.NetworkFailure, "Order:Timeout", PaymentStatus.Unknown);
        }
        catch (Exception ex) when (IsNetworkTransportException(ex))
        {
            return CreateError(request.ProductOrderId, PaymentErrorKind.NetworkFailure, "Order:Transport", PaymentStatus.Unknown);
        }
        finally
        {
            if (payload?.CardParam is not null)
            {
                payload.CardParam.BindToken = string.Empty;
            }
        }
    }

    /// <summary>查詢永豐付款狀態，將最小單位金額解析成 TWD Money，並驗證回應簽章後才發布結果。</summary>
    /// <param name="profile">resolver 選定的單商店設定，只供此操作使用。</param>
    /// <param name="request">含 provider 交易參照的中立查詢請求。</param>
    /// <param name="cancellationToken">呼叫端取消權杖，傳遞至 HTTP 傳輸。</param>
    /// <returns>已正規化且簽章驗證完成的狀態結果。</returns>
    public async Task<PaymentStatusResult> QueryPaymentAsync(
        PaymentMerchantProfile profile,
        PaymentQueryRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.ProviderOrderRef))
        {
            return QueryError(request, PaymentErrorKind.RequestInvalid, "Sinopac payment query requires ProviderOrderRef.");
        }

        try
        {
            var payload = SinopacRequestMapper.MapOrderPayQuery(profile, request);
            var response = await SendOrderAsync<SinopacOrderPayQueryRequest, SinopacOrderPayResponse>(
                profile,
                payload,
                SinopacApiService.OrderPayQuery,
                cancellationToken);
            var transaction = response.TSResultContent;
            var status = SinopacStatusMapper.Map(response);

            return new PaymentStatusResult
            {
                Status = status,
                ProductOrderId = FirstNonEmpty(transaction?.OrderNo ?? string.Empty, request.ProductOrderId),
                ProviderOrderRef = FirstNonEmpty(response.PayToken, request.ProviderOrderRef),
                ProviderTransactionId = transaction?.TSNo ?? string.Empty,
                PaidAmount = ParseMinorAmount(transaction?.Amount),
                Error = SinopacStatusMapper.IsProviderRejected(response)
                    ? new PaymentError
                    {
                        Kind = PaymentErrorKind.ProviderRejected,
                        Code = FirstNonEmpty(transaction?.Status ?? string.Empty, response.Status),
                        Message = FirstNonEmpty(transaction?.Description ?? string.Empty, response.Description)
                    }
                    : PaymentError.None,
                ProviderData = PaymentDiagnosticsSanitizer.Sanitize(BuildQueryProviderData(response)),
                Diagnostics = PaymentDiagnosticsSanitizer.Sanitize(BuildQueryDiagnostics(response))
            };
        }
        catch (PaymentConfigurationException ex)
        {
            return QueryError(request, PaymentErrorKind.ConfigurationInvalid, ex.Message);
        }
        catch (SinopacRequestException ex)
        {
            return QueryError(request, ex.ErrorKind, ex.DiagnosticCode);
        }
        catch (SinopacSignatureException ex)
        {
            return QueryError(request, PaymentErrorKind.SignatureInvalid, ex.Message);
        }
        catch (JsonException ex)
        {
            return QueryError(request, PaymentErrorKind.SerializationFailure, ex.Message);
        }
        catch (CryptographicException ex)
        {
            return QueryError(request, PaymentErrorKind.SerializationFailure, ex.Message);
        }
        catch (FormatException ex)
        {
            return QueryError(request, PaymentErrorKind.SerializationFailure, ex.Message);
        }
        catch (TaskCanceledException ex)
        {
            return QueryError(request, PaymentErrorKind.NetworkFailure, ex.Message);
        }
        catch (Exception ex) when (IsNetworkTransportException(ex))
        {
            return QueryError(request, PaymentErrorKind.NetworkFailure, ex.Message);
        }
    }

    /// <summary>
    /// 查詢永豐撥款批次；使用同一 Nonce→AES→Sign 封包流程，只有 response 驗簽完成且狀態成功才建立批次結果。
    /// provider 錯誤轉為固定分類與安全訊息，避免把回應本文、憑證或 transport 例外文字帶入結果。
    /// </summary>
    /// <param name="profile">由 gateway resolver 選定的單一商店 profile，僅供本次操作使用。</param>
    /// <param name="request">含查詢日期及 C/M/A 付款類型的中立請求。</param>
    /// <param name="cancellationToken">呼叫端取消權杖，傳遞至 Nonce 與 Order HTTP 傳輸。</param>
    /// <returns>已完成驗簽的撥款批次，或標準化的錯誤結果；簽章錯誤時批次為空。</returns>
    public async Task<PaymentAllotQueryResult> QueryAllotAsync(
        PaymentMerchantProfile profile,
        PaymentAllotQueryRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var payload = SinopacRequestMapper.MapAllotQuery(profile, request);
            var response = await SendOrderAsync<SinopacAllotQueryRequest, SinopacAllotQueryResponse>(
                profile,
                payload,
                SinopacApiService.AllotQuery,
                cancellationToken);

            if (!string.Equals(response.Status, "S", StringComparison.OrdinalIgnoreCase))
            {
                var providerDescription = SafeProviderDescription(response.Status, response.Description);
                return new PaymentAllotQueryResult
                {
                    ProviderStatus = response.Status,
                    ProviderDescription = providerDescription,
                    Error = new PaymentError
                    {
                        Kind = PaymentErrorKind.ProviderRejected,
                        Code = providerDescription,
                        Message = providerDescription
                    }
                };
            }

            return new PaymentAllotQueryResult
            {
                ProviderStatus = response.Status,
                ProviderDescription = SafeProviderDescription(response.Status, response.Description),
                Batches = MapAllotBatches(response.Allot)
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (PaymentConfigurationException)
        {
            return AllotQueryError(PaymentErrorKind.ConfigurationInvalid, "ConfigurationInvalid");
        }
        catch (ArgumentOutOfRangeException)
        {
            throw;
        }
        catch (ArgumentException)
        {
            return AllotQueryError(PaymentErrorKind.RequestInvalid, "RequestInvalid");
        }
        catch (SinopacRequestException ex)
        {
            return AllotQueryError(ex.ErrorKind, ex.DiagnosticCode);
        }
        catch (SinopacSignatureException)
        {
            return AllotQueryError(PaymentErrorKind.SignatureInvalid, "SignatureInvalid");
        }
        catch (JsonException)
        {
            return AllotQueryError(PaymentErrorKind.SerializationFailure, "Order:Unreadable");
        }
        catch (CryptographicException)
        {
            return AllotQueryError(PaymentErrorKind.SerializationFailure, "Order:Unreadable");
        }
        catch (FormatException)
        {
            return AllotQueryError(PaymentErrorKind.SerializationFailure, "Order:Unreadable");
        }
        catch (OverflowException)
        {
            return AllotQueryError(PaymentErrorKind.SerializationFailure, "Order:Unreadable");
        }
        catch (OperationCanceledException)
        {
            return AllotQueryError(PaymentErrorKind.NetworkFailure, "Order:Timeout");
        }
        catch (Exception ex) when (IsNetworkTransportException(ex))
        {
            return AllotQueryError(PaymentErrorKind.NetworkFailure, "Order:Transport");
        }
    }

    /// <summary>
    /// 解析永豐 callback 的 ShopNo／PayToken 作為後續查詢線索；callback 欄位不直接代表已付款，
    /// 也不觸發產品資料更新。
    /// </summary>
    /// <param name="profile">resolver 選定的商店設定，用來比對 callback ShopNo。</param>
    /// <param name="request">宿主投影成 HTTP-neutral 型別的 callback 欄位。</param>
    /// <param name="cancellationToken">呼叫端取消權杖；此純解析路徑不建立網路 I/O。</param>
    /// <returns>中立 callback 結果與已清理的診斷欄位。</returns>
    public Task<PaymentCallbackResult> ParseCallbackAsync(
        PaymentMerchantProfile profile,
        PaymentCallbackRequest request,
        CancellationToken cancellationToken)
    {
        return Task.FromResult(SinopacCallbackParser.Parse(request, profile));
    }

    private async Task<TResult> SendOrderAsync<TRequest, TResult>(
        PaymentMerchantProfile profile,
        TRequest payload,
        SinopacApiService apiService,
        CancellationToken cancellationToken)
        where TRequest : ISinopacRequest
    {
        var apiServiceName = ResolveApiServiceName(apiService);

        // 永豐 QPay 每次呼叫都先取 Nonce，再用 A1/A2/B1/B2 推導出的 AES key 加密 Message。
        // AES key 的大小寫與位元組內容必須完全符合舊 QPay Toolkit，否則銀行會回 HTTP 400。
        var aesKey = SinopacCrypto.BuildAesKey(profile);
        var nonceResponse = await PostJsonAsync<SinopacNonceResponse>(
            profile,
            "Nonce",
            new SinopacNonceRequest(payload.ShopNo),
            cancellationToken);

        if (string.IsNullOrWhiteSpace(nonceResponse.Nonce))
        {
            throw new SinopacRequestException("Nonce", "NonceMissing", 200);
        }

        var innerJson = JsonConvert.SerializeObject(payload, SerializerSettings);
        var encryptedMessage = SinopacCrypto.Encrypt(aesKey, innerJson, nonceResponse.Nonce);
        var envelope = new SinopacWebApiMessage
        {
            Version = CurrentVersion,
            ShopNo = payload.ShopNo,
            // V2.6 §5.1.1 要求送出服務名稱；舊 QPayToolkit 同樣以 apiService.ToString() 序列化名稱。
            APIService = apiServiceName,
            Nonce = nonceResponse.Nonce,
            Message = encryptedMessage,
            // 簽章由 provider core 產生，產品層不需要也不應知道永豐簽章欄位規則。
            Sign = SinopacSigner.GenerateSign(payload, aesKey, nonceResponse.Nonce)
        };

        var responseEnvelope = await PostJsonAsync<SinopacWebApiMessage>(
            profile,
            "Order",
            envelope,
            cancellationToken);
        var decryptedMessage = SinopacCrypto.Decrypt(aesKey, responseEnvelope.Message, responseEnvelope.Nonce);
        var innerResult = JsonConvert.DeserializeObject<TResult>(decryptedMessage)
            ?? throw new JsonException("Sinopac returned an empty response message.");
        var expectedSign = SinopacSigner.GenerateSign(innerResult, aesKey, responseEnvelope.Nonce);

        // 回應簽章不符時 fail closed，避免宿主產品根據未驗證資料更新 CRM 或顯示付款成功。
        if (!string.Equals(expectedSign, responseEnvelope.Sign, StringComparison.OrdinalIgnoreCase))
        {
            throw new SinopacSignatureException("Sinopac response signature validation failed.");
        }

        return innerResult;
    }

    /// <summary>
    /// 將內部服務列舉明確轉為 QPay V2.6 §5.1.1 所需的外層服務名稱。
    /// enum 保留舊數值只供內部識別，不得將其數字序列化到 APIService；未知成員屬程式錯誤並 fail fast。
    /// </summary>
    /// <param name="apiService">本次 provider 操作使用的內部服務識別。</param>
    /// <returns>與 QPay APIService wire contract 完全相符的服務名稱。</returns>
    /// <exception cref="ArgumentOutOfRangeException">enum 值未明確列入服務對照表。</exception>
    internal static string ResolveApiServiceName(SinopacApiService apiService)
    {
        return apiService switch
        {
            SinopacApiService.OrderCreate => "OrderCreate",
            SinopacApiService.OrderPayQuery => "OrderPayQuery",
            SinopacApiService.OrderQuery => "OrderQuery",
            SinopacApiService.AllotQuery => "AllotQuery",
            SinopacApiService.CardBindCreate => "CardBindCreate",
            SinopacApiService.OrderMaintain => "OrderMaintain",
            SinopacApiService.RegularQuery => "RegularQuery",
            _ => throw new ArgumentOutOfRangeException(
                nameof(apiService),
                apiService,
                "The Sinopac API service has no documented wire name.")
        };
    }

    private async Task<TResponse> PostJsonAsync<TResponse>(
        PaymentMerchantProfile profile,
        string route,
        object payload,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            ResolveEndpoint(profile, route))
        {
            Content = new StringContent(
                JsonConvert.SerializeObject(payload, SerializerSettings),
                Encoding.UTF8,
                "application/json")
        };

        // Profile-specific 商店識別只隨目前 request 傳送，不能留在可能重用的 HttpClient instance 上。
        if (!request.Headers.TryAddWithoutValidation(
                "X-KeyID",
                SinopacRequestMapper.GetXKeyId(profile)))
        {
            throw new PaymentConfigurationException("Sinopac X-KeyID could not be added to the request.");
        }

        try
        {
            // ResponseHeadersRead 避免 HttpClient 在回傳 response 前先把未知長度本文整份緩衝。
            // HttpClient.Timeout 對此模式只涵蓋 headers，故另以 linked token 將同一 timeout 延伸到本文讀取。
            using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            requestTimeout.CancelAfter(_httpClient.Timeout);
            using var response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                requestTimeout.Token);
            var content = await ReadBoundedResponseBodyAsync(
                response.Content,
                route,
                requestTimeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                throw new SinopacRequestException(
                    route,
                    (int)response.StatusCode,
                    ExtractApimCode(content));
            }

            try
            {
                return JsonConvert.DeserializeObject<TResponse>(content)
                    ?? throw new SinopacRequestException(route, "Unreadable", 200);
            }
            catch (JsonException)
            {
                throw new SinopacRequestException(route, "Unreadable", 200);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw new SinopacRequestException(route, "Timeout");
        }
        catch (HttpRequestException)
        {
            throw new SinopacRequestException(route, "Transport");
        }
        catch (IOException)
        {
            throw new SinopacRequestException(route, "Transport");
        }
    }

    /// <summary>
    /// 讀取單一 response 本文，先以 Content-Length 快速拒絕已知超限資料，再對未知長度串流最多讀取
    /// 上限加一個偵測位元組；所有讀取都使用呼叫端／HttpClient timeout 的 linked token。
    /// 本方法借用 response.Content 的串流，response 是唯一外層 owner；本地緩衝在成功或失敗時清零。
    /// </summary>
    /// <param name="content">由尚未 Dispose 的 response 擁有之 HTTP content。</param>
    /// <param name="route">固定的 API route 標籤，只供安全診斷分類。</param>
    /// <param name="cancellationToken">呼叫端取消及本次 HTTP timeout 的合併權杖。</param>
    /// <returns>位元組上限內解碼的回應本文。</returns>
    /// <exception cref="SinopacRequestException">回應超限或宣告字元集／內容無法安全解析時。</exception>
    private static async Task<string> ReadBoundedResponseBodyAsync(
        HttpContent content,
        string route,
        CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength > MaximumResponseBodyBytes)
        {
            throw new SinopacRequestException(route, "ResponseTooLarge");
        }

        await using var stream = await content.ReadAsStreamAsync(cancellationToken);
        var buffer = new byte[MaximumResponseBodyBytes + 1];
        try
        {
            var totalBytesRead = 0;
            while (totalBytesRead < buffer.Length)
            {
                var bytesRead = await stream.ReadAsync(
                    buffer.AsMemory(totalBytesRead, buffer.Length - totalBytesRead),
                    cancellationToken);
                if (bytesRead == 0)
                {
                    break;
                }

                totalBytesRead += bytesRead;
            }

            if (totalBytesRead > MaximumResponseBodyBytes)
            {
                throw new SinopacRequestException(route, "ResponseTooLarge");
            }

            try
            {
                var charset = content.Headers.ContentType?.CharSet?.Trim('"');
                var encoding = string.IsNullOrWhiteSpace(charset)
                    ? StrictUtf8Encoding
                    : Encoding.GetEncoding(
                        charset,
                        EncoderFallback.ExceptionFallback,
                        DecoderFallback.ExceptionFallback);
                var decoded = encoding.GetString(buffer, 0, totalBytesRead);
                return decoded.Length > 0 && decoded[0] == '\uFEFF'
                    ? decoded[1..]
                    : decoded;
            }
            catch (ArgumentException)
            {
                throw new SinopacRequestException(route, "Unreadable", 200);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(buffer);
        }
    }

    private static Uri ResolveEndpoint(PaymentMerchantProfile profile, string route)
    {
        if (profile.Endpoints.TryGetValue("ApiBaseUrl", out var apiBaseUrl) &&
            Uri.TryCreate($"{apiBaseUrl.TrimEnd('/')}/{route}", UriKind.Absolute, out var uri) &&
            string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
            string.IsNullOrEmpty(uri.UserInfo) &&
            string.IsNullOrEmpty(uri.Query) &&
            string.IsNullOrEmpty(uri.Fragment))
        {
            return uri;
        }

        throw new PaymentConfigurationException(
            $"Sinopac profile '{profile.Name}' endpoint 'ApiBaseUrl' must be an absolute HTTPS URI without user information, query, or fragment.");
    }

    private static IReadOnlyDictionary<string, string> BuildCreateProviderData(SinopacOrderCreateResponse response)
    {
        return new Dictionary<string, string>
        {
            ["shop_no"] = response.ShopNo,
            ["order_no"] = response.OrderNo,
            ["ts_no"] = response.TSNo,
            ["pay_type"] = response.PayType,
            ["amount"] = response.Amount.ToString(CultureInfo.InvariantCulture),
            ["status"] = response.Status,
            ["provider_message"] = response.Description,
            ["param1"] = response.Param1,
            ["param2"] = response.Param2,
            ["param3"] = response.Param3,
            ["product_entity_id"] = response.Param1,
            ["payment_organization"] = response.Param2,
            ["payment_category"] = response.Param3,
            // ATM 虛擬帳號是使用者付款所需資訊，必須穿越核心邊界給宿主產品顯示與通知。
            ["atm_pay_no"] = response.ATMParam?.AtmPayNo ?? string.Empty,
            ["web_atm_url"] = response.ATMParam?.WebAtmURL ?? string.Empty,
            ["otp_url"] = response.ATMParam?.OtpURL ?? string.Empty
        };
    }

    /// <summary>將永豐建單回應轉成中立結果，並檢查付款頁或 ATM 付款資訊等必要欄位。</summary>
    /// <param name="request">實際送出的永豐建單 payload。</param>
    /// <param name="response">經解密與簽章驗證的永豐建單回應。</param>
    /// <param name="fallbackOrderId">用於缺少回應訂單號時保留的產品訂單識別。</param>
    /// <returns>不含 provider SDK 物件的建立結果。</returns>
    internal static PaymentCreateResult ResolveCreateResult(
        SinopacOrderCreateRequest payload,
        SinopacOrderCreateResponse response,
        string fallbackProductOrderId,
        IEnumerable<string>? credentials = null)
    {
        // 驗簽只證明來源，不代表可把另一張訂單的資訊／付款頁交給本次呼叫者。
        if (string.IsNullOrWhiteSpace(payload.ShopNo) || string.IsNullOrWhiteSpace(payload.OrderNo) ||
            response.ShopNo != payload.ShopNo || response.OrderNo != payload.OrderNo)
            return CreateError(fallbackProductOrderId, PaymentErrorKind.Unexpected, "Order:UnconfirmedScope", PaymentStatus.Unknown);

        var knownRejection = response.Status == "F" && StartsWithBankCode(response.Description, "E0602");
        var paymentPageUrl = ResolvePaymentPageUrl(response);
        // 一般 hosted flow 必須有付款頁。已驗簽的綁定卡直接受理是不同的合約：
        // 銀行可不提供二次驗證頁，只交付 Pending，後續仍需權威查詢確認交易。
        var missingPaymentPageUrl = RequiresPaymentPageUrl(payload.PayType) &&
            string.IsNullOrWhiteSpace(paymentPageUrl) && !IsBoundCardDirectAcceptance(payload, response);
        // ATM/匯款 flow 必須有虛擬帳號；沒有帳號就不能產生付款指示。
        var missingAtmPayNo = RequiresAtmPayNo(payload.PayType) &&
            string.IsNullOrWhiteSpace(response.ATMParam?.AtmPayNo);
        var status = knownRejection ? PaymentStatus.Failed :
            missingPaymentPageUrl || missingAtmPayNo || SinopacStatusMapper.MapCreate(response) != PaymentStatus.Pending
                ? PaymentStatus.Unknown
                : PaymentStatus.Pending;

        if (status != PaymentStatus.Pending)
        {
            // 未知結果只讓呼叫端保留自身訂單編號以查詢，不能發出付款頁、付款指示或他方交易識別。
            return new PaymentCreateResult
            {
                Status = status,
                ProductOrderId = fallbackProductOrderId,
                Diagnostics = BuildUnconfirmedCreateDiagnostics(payload, response, fallbackProductOrderId, credentials),
                Error = knownRejection
                    ? new PaymentError { Kind = PaymentErrorKind.ProviderRejected, Code = "E0602", Message = "Order:PaymentMethodNotEnabled" }
                    : new PaymentError { Kind = PaymentErrorKind.Unexpected, Code = "OrderOutcomeUnknown", Message = "Confirm the original order before taking another payment action." }
            };
        }

        return new PaymentCreateResult
        {
            Status = status,
            ProductOrderId = FirstNonEmpty(response.OrderNo, fallbackProductOrderId),
            ProviderOrderRef = FirstNonEmpty(response.TSNo, response.OrderNo),
            PaymentPageUrl = paymentPageUrl,
            Error = PaymentError.None,
            ProviderData = PaymentDiagnosticsSanitizer.Sanitize(BuildCreateProviderData(response)),
            Diagnostics = PaymentDiagnosticsSanitizer.Sanitize(new Dictionary<string, string>
            {
                ["shop_no"] = response.ShopNo,
                ["status"] = response.Status,
                ["description"] = response.Description,
                ["card_pay_url"] = response.CardParam?.CardPayURL ?? string.Empty,
                ["mobile_pay_url"] = response.MobileParam?.MobilePayURL ?? string.Empty,
                ["atm_pay_no"] = response.ATMParam?.AtmPayNo ?? string.Empty,
                ["web_atm_url"] = response.ATMParam?.WebAtmURL ?? string.Empty,
                ["otp_url"] = response.ATMParam?.OtpURL ?? string.Empty
            })
        };
    }

    /// <summary>
    /// 僅保留已驗簽且相關回應的非秘密狀態及說明，原值限長並拒絕看似卡片、URL 或憑證的全文。
    /// 每次建立小型獨立投影，沒有 logger、持久層、其他訂單資料或跨呼叫狀態；宿主應另做受限保存。
    /// </summary>
    private static IReadOnlyDictionary<string, string> BuildUnconfirmedCreateDiagnostics(
        SinopacOrderCreateRequest request, SinopacOrderCreateResponse response, string orderId,
        IEnumerable<string>? credentials)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal) { ["order_no"] = orderId };
        foreach (var (name, value) in new[] { ("status", response.Status), ("description", response.Description) })
        {
            if (value is not { Length: > 0 and <= 512 } || value.Any(char.IsControl) ||
                (credentials?.Any(secret => secret is { Length: >= 4 } && value.Contains(secret, StringComparison.Ordinal)) ?? false) ||
                (request.CardParam?.BindToken is { Length: > 0 } binding && value.Contains(binding, StringComparison.Ordinal)) ||
                UnsafeCreateDiagnostic().IsMatch(value))
                continue;
            result.Add(name, value);
        }
        return result;
    }

    /// <summary>只在未知或拒絕的固定欄位偵測疑似非記錄資料；不可解析時保守省略，不遮罩後保留部分秘密。</summary>
    [GeneratedRegex(@"https?://|www\.|@|[a-z0-9_+/=-]{24,}|(?:[0-9][ -]?){6,}|(?:token|OTP|CVV|CVC|CardNo|password)\s*[:=：]\s*\S",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex UnsafeCreateDiagnostic();

    /// <summary>
    /// 只在既有驗簽邊界內辨識受保護綁卡的直接受理。不放寬其他付款頁要求，也不觸發重送、查詢或入帳。
    /// 比對值只活在當次操作；綁卡 token 仍由呼叫方清理，不新增憑證副本或把 token 放進結果。
    /// </summary>
    private static bool IsBoundCardDirectAcceptance(SinopacOrderCreateRequest request, SinopacOrderCreateResponse response)
    {
        if (request.PayType != "C" || request.CardParam is not { AutoBilling: "N" } card ||
            string.IsNullOrWhiteSpace(card.BindNo) || string.IsNullOrWhiteSpace(card.BindToken) ||
            response.Status != "S" || string.IsNullOrWhiteSpace(response.ShopNo) ||
            string.IsNullOrWhiteSpace(response.OrderNo) || string.IsNullOrWhiteSpace(response.TSNo) ||
            response.ShopNo != request.ShopNo || response.OrderNo != request.OrderNo ||
            response.PayType != request.PayType || response.Amount != request.Amount)
            return false;

        return StartsWithBankCode(response.Description, "S0000");
    }

    /// <summary>只接受已核對的精確代碼，允許銀行加分隔符後的說明，不靠字首字樣判定交易。</summary>
    private static bool StartsWithBankCode(string? description, string bankCode)
    {
        var value = description.AsSpan().Trim();
        return value.StartsWith(bankCode.AsSpan(), StringComparison.Ordinal) &&
            (value.Length == bankCode.Length || value[bankCode.Length] is ' ' or '-' or '–' or '—' or '：' or ':');
    }

    private static IReadOnlyDictionary<string, string> BuildQueryProviderData(SinopacOrderPayResponse response)
    {
        var transaction = response.TSResultContent;
        return new Dictionary<string, string>
        {
            ["shop_no"] = FirstNonEmpty(transaction?.ShopNo ?? string.Empty, response.ShopNo),
            ["pay_token"] = response.PayToken,
            ["order_no"] = transaction?.OrderNo ?? string.Empty,
            ["ts_no"] = transaction?.TSNo ?? string.Empty,
            ["pay_type"] = transaction?.PayType ?? string.Empty,
            ["amount"] = transaction?.Amount ?? string.Empty,
            ["status"] = FirstNonEmpty(transaction?.Status ?? string.Empty, response.Status),
            ["provider_message"] = FirstNonEmpty(transaction?.Description ?? string.Empty, response.Description),
            ["param1"] = transaction?.Param1 ?? string.Empty,
            ["param2"] = transaction?.Param2 ?? string.Empty,
            ["param3"] = transaction?.Param3 ?? string.Empty,
            ["product_entity_id"] = transaction?.Param1 ?? string.Empty,
            ["payment_organization"] = transaction?.Param2 ?? string.Empty,
            ["payment_category"] = transaction?.Param3 ?? string.Empty,
            ["left_cc_no"] = transaction?.LeftCCNo ?? string.Empty,
            ["right_cc_no"] = transaction?.RightCCNo ?? string.Empty
        };
    }

    private static IReadOnlyDictionary<string, string> BuildQueryDiagnostics(SinopacOrderPayResponse response)
    {
        var transaction = response.TSResultContent;
        return new Dictionary<string, string>
        {
            ["shop_no"] = response.ShopNo,
            ["pay_token"] = response.PayToken,
            ["api_status"] = response.Status,
            ["api_description"] = response.Description,
            ["transaction_status"] = transaction?.Status ?? string.Empty,
            ["transaction_description"] = transaction?.Description ?? string.Empty,
            ["cc_token"] = transaction?.CCToken ?? string.Empty
        };
    }

    /// <summary>
    /// 將已驗簽且成功的 provider 批次投影成唯讀中立集合；遇到不合法日期或非整數分值時整體拒絕發布。
    /// </summary>
    /// <param name="allotments">已驗簽 response 中的批次清單。</param>
    /// <returns>每筆批次及其 TWD 明細的唯讀副本。</returns>
    private static IReadOnlyList<PaymentAllotBatch> MapAllotBatches(
        IReadOnlyCollection<SinopacAllotMain>? allotments)
    {
        var batches = (allotments ?? Array.Empty<SinopacAllotMain>())
            .Select(allotment => new PaymentAllotBatch
            {
                AllotNo = allotment.AllotNo,
                AllotDate = ParseAllotDate(allotment.AllotDate),
                Items = Array.AsReadOnly((allotment.List ?? new List<SinopacAllotDetail>())
                    .Select(detail => new PaymentAllotItem
                    {
                        OrderNo = detail.OrderNO,
                        Amount = ConvertMinorUnit(detail.Amount),
                        Fee = ConvertMinorUnit(detail.Fee)
                    })
                    .ToArray())
            })
            .ToArray();

        return Array.AsReadOnly(batches);
    }

    /// <summary>將永豐 yyyyMMdd 整數轉成純日曆日期，格式或日期無效時拒絕該 response。</summary>
    /// <param name="providerDate">永豐批次日期整數。</param>
    /// <returns>沒有時區或時間部分的撥款日期。</returns>
    private static DateOnly ParseAllotDate(int providerDate)
    {
        var value = providerDate.ToString(CultureInfo.InvariantCulture);
        return DateOnly.TryParseExact(
            value,
            "yyyyMMdd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out var date)
            ? date
            : throw new JsonException("Sinopac allot date is invalid.");
    }

    /// <summary>驗證 provider 回報整數分值並以 decimal / 100 建立 TWD Money，不經浮點或格式化字串。</summary>
    /// <param name="minorUnits">永豐回報的整數最小貨幣單位。</param>
    /// <returns>主要貨幣單位的 TWD Money。</returns>
    private static Money ConvertMinorUnit(decimal minorUnits)
    {
        if (minorUnits != decimal.Truncate(minorUnits))
        {
            throw new JsonException("Sinopac allot amount is not an integer minor unit.");
        }

        return new Money(minorUnits / 100m, "TWD");
    }

    /// <summary>建立只含穩定分類碼與固定訊息的撥款錯誤，不回傳例外文字或 HTTP response 本文。</summary>
    /// <param name="kind">標準付款錯誤分類。</param>
    /// <param name="code">不包含設定值或 provider payload 的穩定分類碼。</param>
    /// <returns>不含撥款批次的失敗結果。</returns>
    private static PaymentAllotQueryResult AllotQueryError(PaymentErrorKind kind, string code)
    {
        return new PaymentAllotQueryResult
        {
            Error = new PaymentError
            {
                Kind = kind,
                Code = code,
                Message = code
            }
        };
    }

    private static string ResolvePaymentPageUrl(SinopacOrderCreateResponse response)
    {
        return FirstNonEmpty(
            response.CardParam?.CardPayURL ?? string.Empty,
            response.MobileParam?.MobilePayURL ?? string.Empty,
            response.ATMParam?.WebAtmURL ?? string.Empty,
            response.ATMParam?.OtpURL ?? string.Empty);
    }

    private static bool RequiresPaymentPageUrl(string? payType)
    {
        var normalizedPayType = payType?.Trim().ToUpperInvariant();
        return normalizedPayType is "C" or "M" or "L" or "" or null;
    }

    private static bool RequiresAtmPayNo(string? payType)
    {
        return string.Equals(payType?.Trim(), "A", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>以 invariant decimal 解析永豐最小單位，除以 100 後建立 TWD Money；無效輸入回傳 null。</summary>
    /// <param name="amount">永豐以字串提供的整數分。</param>
    /// <returns>主要單位的 TWD 金額，或無法解析時的 null。</returns>
    internal static Money? ParseMinorAmount(string? amount)
    {
        return decimal.TryParse(amount, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed)
            ? new Money(parsed / 100m, "TWD")
            : null;
    }

    /// <summary>本機確認未送出的拒絕可保留原錯誤；傳輸或銀行狀態未明時明示 Unknown 並只保留原單號。</summary>
    private static PaymentCreateResult CreateError(string productOrderId, PaymentErrorKind kind, string message,
        PaymentStatus status = PaymentStatus.Failed)
    {
        return new PaymentCreateResult
        {
            Status = status,
            ProductOrderId = productOrderId,
            Error = new PaymentError
            {
                Kind = kind,
                Message = message
            }
        };
    }

    /// <summary>本機綁卡 envelope 拒絕沒有外部副作用；已開始銀行協定時，無法解析結果不得判為銀行拒絕。</summary>
    private static PaymentCreateResult InvalidCreatePayload(string orderId, bool startedBankProtocol) =>
        CreateError(orderId, PaymentErrorKind.SerializationFailure,
            startedBankProtocol ? "Order:Unreadable" : "Order:InvalidLocalBinding",
            startedBankProtocol ? PaymentStatus.Unknown : PaymentStatus.Failed);

    private static PaymentStatusResult QueryError(
        PaymentQueryRequest request,
        PaymentErrorKind kind,
        string message)
    {
        return new PaymentStatusResult
        {
            Status = PaymentStatus.Failed,
            ProductOrderId = request.ProductOrderId,
            ProviderOrderRef = request.ProviderOrderRef,
            Error = new PaymentError
            {
                Kind = kind,
                Message = message
            }
        };
    }

    private static string FirstNonEmpty(params string[] values)
    {
        return values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? string.Empty;
    }

    private static bool IsNetworkTransportException(Exception exception)
    {
        return exception.GetType().Namespace == "System.Net.Http" &&
            exception.GetType().Name == "Http" + "RequestException";
    }

    private static PaymentErrorKind ClassifyHttpFailure(int statusCode)
    {
        if (statusCode == 0)
        {
            return PaymentErrorKind.NetworkFailure;
        }

        if (statusCode is 401 or 403 or 404 or 405 or 415 or 499)
        {
            return PaymentErrorKind.ConfigurationInvalid;
        }

        if (statusCode is 429 or >= 500)
        {
            return PaymentErrorKind.ProviderUnavailable;
        }

        return PaymentErrorKind.ProviderRejected;
    }

    private static string ExtractApimCode(string responseBody)
    {
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(responseBody);
            if (document.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object)
            {
                return string.Empty;
            }

            if (!document.RootElement.TryGetProperty("code", out var codeElement))
            {
                return string.Empty;
            }

            var code = codeElement.ValueKind switch
            {
                System.Text.Json.JsonValueKind.String => codeElement.GetString(),
                System.Text.Json.JsonValueKind.Number => codeElement.GetRawText(),
                _ => null
            };
            return code is { Length: > 0 and <= 4 } &&
                code.All(character => character is >= '0' and <= '9')
                    ? code
                    : string.Empty;
        }
        catch (System.Text.Json.JsonException)
        {
            return string.Empty;
        }
    }

    private static string SafeProviderDescription(string? status, string? description)
    {
        if (!string.Equals(status, "F", StringComparison.OrdinalIgnoreCase))
        {
            return description ?? string.Empty;
        }

        if (description is { Length: >= 5 }
            && description[0] == 'E'
            && description.AsSpan(1, 4).IndexOfAnyExceptInRange('0', '9') < 0)
        {
            return description[..5];
        }

        return string.Empty;
    }

    private sealed class SinopacRequestException : Exception
    {
        public SinopacRequestException(string stage, int statusCode, string apimCode)
            : base(BuildDiagnosticCode(stage, statusCode, apimCode))
        {
            Stage = stage;
            StatusCode = statusCode;
            ErrorKind = ClassifyHttpFailure(statusCode);
            DiagnosticCode = BuildDiagnosticCode(stage, statusCode, apimCode);
        }

        public SinopacRequestException(string stage, string failureCode, int statusCode = 0)
            : base(BuildDiagnosticCode(stage, failureCode))
        {
            Stage = stage;
            StatusCode = statusCode;
            ErrorKind = failureCode switch
            {
                "NonceMissing" => PaymentErrorKind.ProviderUnavailable,
                "Unreadable" or "ResponseTooLarge" => PaymentErrorKind.SerializationFailure,
                _ when statusCode != 0 => ClassifyHttpFailure(statusCode),
                _ => PaymentErrorKind.NetworkFailure
            };
            DiagnosticCode = BuildDiagnosticCode(stage, failureCode);
        }

        public string Stage { get; }
        public int StatusCode { get; }
        public PaymentErrorKind ErrorKind { get; }
        public string DiagnosticCode { get; }

        private static string BuildDiagnosticCode(string stage, int statusCode, string apimCode) =>
            string.IsNullOrEmpty(apimCode)
                ? $"{stage}:{statusCode.ToString(CultureInfo.InvariantCulture)}"
                : $"{stage}:{statusCode.ToString(CultureInfo.InvariantCulture)}:{apimCode}";

        private static string BuildDiagnosticCode(string stage, string failureCode) =>
            $"{stage}:{failureCode}";
    }

    private sealed class SinopacSignatureException : Exception
    {
        public SinopacSignatureException(string message)
            : base(message)
        {
        }
    }
}
