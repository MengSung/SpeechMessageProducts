/*
 * 檔案整體說明
 * 目的與定位：將四種營業人查詢接到使用部署固定設定的財政部測試端點，將可信回覆轉成有限結論。
 * 主要功能與流程：查詢值由已授權呼叫端提供；固定 POST 依規格送表單，對簽名的查詢先保留永久序號，
 * 再從注入時鐘取時間。以關聯和已知規格碼判斷，逾時、傳輸與解析故障保留為未知並走共用例外告警。
 * 使用邊界與維護：物件只持有一個已配置的測試應用身分，呼叫端無法改網址或金鑰；客戶端不索取或保存
 * 賣方的使用者身分、設定、Cookie、回傳原文或查詢快取。每次操作擁有表單、回覆、取消來源和有界緩衝；
 * 先釋放回覆，再釋放請求、HTTP 包裝與取消來源。連線池及借入的診斷入口由主機容器釋放。
 */
using System.Net;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using ToolUtilityNameSpace.Diagnostics;

namespace SpeechMessage.Invoicing.MofGateway.PlatformApi;

/// <summary>查詢營業人應用 API 1.8；只在明確的測試配置下建立，不處理發票送件。</summary>
internal sealed class PlatformApiClient
{
    internal const string ClientName = "Invoicing.MofGateway.PlatformApi";
    private const int MaximumResponseBytes = 16 * 1024;
    private readonly IHttpClientFactory _httpClients;
    private readonly IPlatformApiSerialStore _serials;
    private readonly ExceptionDiagnostics _diagnostics;
    private readonly TimeProvider _time;
    private readonly Uri _endpoint;
    private readonly string _appId;
    private readonly string _apiKey;
    private readonly int _timestampOffset;
    private readonly TimeSpan _timeout;

    /// <summary>借用工廠、序號權威庫、時鐘與共用告警。機密只可由組合根從專用 User Secrets 提供。</summary>
    internal PlatformApiClient(IHttpClientFactory httpClients, IPlatformApiSerialStore serials,
        ExceptionDiagnostics diagnostics, TimeProvider time, Uri endpoint, string appId, string apiKey,
        int timestampOffset, TimeSpan timeout)
    {
        _endpoint = ValidateTestEndpoint(endpoint);
        _ = PlatformApiProtocol.Timestamp(DateTimeOffset.UnixEpoch, timestampOffset);
        if (timeout <= TimeSpan.Zero || timeout > TimeSpan.FromSeconds(30))
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), "財政部查詢逾時必須大於零且不超過 30 秒。");
        }

        if (string.IsNullOrWhiteSpace(appId) || string.IsNullOrWhiteSpace(apiKey) ||
            appId.Length > 256 || apiKey.Length > 1024)
        {
            throw new InvalidOperationException("財政部測試應用憑證缺漏或長度超過上限。");
        }

        _httpClients = httpClients;
        _serials = serials;
        _diagnostics = diagnostics;
        _time = time;
        _appId = appId;
        _apiKey = apiKey;
        _timestampOffset = timestampOffset;
        _timeout = timeout;
    }

    /// <summary>依貳之一查詢手機條碼的存在狀態，原值只在單次表單傳輸中使用。</summary>
    public Task<PlatformQueryResult> CheckMobileBarcodeAsync(string barcode, CancellationToken cancellationToken = default) =>
        QueryAsync(PlatformApiAction.MobileBarcode, barcode, cancellationToken);

    /// <summary>依貳之二查詢捐贈碼的存在狀態，僅在版本與 TxID 相符時採用回覆。</summary>
    public Task<PlatformQueryResult> CheckDonationCodeAsync(string donationCode, CancellationToken cancellationToken = default) =>
        QueryAsync(PlatformApiAction.Donation, donationCode, cancellationToken);

    /// <summary>依貳之十四查詢統編是否屬於營業人，並驗證本次序號的回覆摘要。</summary>
    public Task<PlatformQueryResult> QueryBusinessTypeAsync(string ban, CancellationToken cancellationToken = default) =>
        QueryAsync(PlatformApiAction.BusinessType, ban, cancellationToken);

    /// <summary>依貳之十三查詢該統編接收方式是否已設定，並驗證本次序號的回覆摘要。</summary>
    public Task<PlatformQueryResult> QueryReceiveRouteAsync(string ban, CancellationToken cancellationToken = default) =>
        QueryAsync(PlatformApiAction.ReceiveRoute, ban, cancellationToken);

    /// <summary>只接受維護人員核對過的 HTTPS 測試設定，任何環境都拒絕正式主機及可夾帶身分的網址。</summary>
    internal static Uri ValidateTestEndpoint(Uri? endpoint)
    {
        if (endpoint is null || !endpoint.IsAbsoluteUri || endpoint.Scheme != Uri.UriSchemeHttps ||
            endpoint.HostNameType != UriHostNameType.Dns || endpoint.UserInfo.Length != 0 ||
            endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0 || IsProductionHost(endpoint.IdnHost))
        {
            throw new InvalidOperationException("財政部查詢需要已核定的 HTTPS 測試網址。");
        }

        return endpoint;
    }

    /// <summary>比較 DNS 規範化後的主機，包含大小寫與根網域點的常見等價形式。</summary>
    private static bool IsProductionHost(string host)
    {
        var canonical = host.TrimEnd('.');
        return string.Equals(canonical, "www-vc.einvoice.nat.gov.tw", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(canonical, "einvoice.nat.gov.tw", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>供命名工廠重用無身分的 TLS 連線；禁止重導、Cookie 和代理，取消或截斷時不排讀剩餘回覆。</summary>
    internal static SocketsHttpHandler CreateHandler() => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        ActivityHeadersPropagator = null,
        MaxResponseDrainSize = 0,
        MaxResponseHeadersLength = 16,
        MaxConnectionsPerServer = 32,
        ConnectTimeout = TimeSpan.FromSeconds(5),
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
    };

    /// <summary>依固定動作產生本次表單並處理一次交換。所有可取消 I/O 共用同一上限，沒有自動重試。</summary>
    internal async Task<PlatformQueryResult> QueryAsync(
        PlatformApiAction action, string value, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(value) || value.Length > 128 ||
            (action is PlatformApiAction.BusinessType or PlatformApiAction.ReceiveRoute &&
                (value.Length != 8 || !value.All(char.IsAsciiDigit))))
        {
            return new(PlatformQueryStatus.InvalidInput);
        }

        using var deadline = new CancellationTokenSource(_timeout, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        try
        {
            var (actionName, inputName) = action switch
            {
                PlatformApiAction.MobileBarcode => ("bcv", "barCode"),
                PlatformApiAction.Donation => ("preserveCodeCheck", "pCode"),
                PlatformApiAction.BusinessType => ("qryBanUnitTp", "ban"),
                _ => ("qryRecvRout", "ban"),
            };
            var fields = new Dictionary<string, string>(8, StringComparer.Ordinal)
            {
                ["version"] = PlatformApiProtocol.Version,
                ["action"] = actionName,
                [inputName] = value,
                ["appId"] = _appId,
            };
            string correlation;
            if (action is PlatformApiAction.BusinessType or PlatformApiAction.ReceiveRoute)
            {
                correlation = await _serials.NextAsync(_appId, linked.Token).ConfigureAwait(false);
                fields["serial"] = correlation;
                fields["timeStamp"] = PlatformApiProtocol.Timestamp(_time.GetUtcNow(), _timestampOffset);
                if (action == PlatformApiAction.ReceiveRoute)
                {
                    fields["TxID"] = Guid.NewGuid().ToString("N");
                }

                fields["signature"] = PlatformApiProtocol.Sign(fields, _apiKey);
            }
            else
            {
                correlation = Guid.NewGuid().ToString("N");
                fields["TxID"] = correlation;
            }

            using var client = _httpClients.CreateClient(ClientName);
            using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint);
            request.Content = new FormUrlEncodedContent(fields);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token)
                .ConfigureAwait(false);
            linked.Token.ThrowIfCancellationRequested();
            if (response.StatusCode != HttpStatusCode.OK)
            {
                return Report(action, new HttpRequestException("財政部查詢 HTTP 回覆未成功。"), cancellationToken);
            }

            if (response.Content.Headers.ContentLength > MaximumResponseBytes)
            {
                return Report(action, new InvalidDataException("財政部查詢回覆超過允許大小。"), cancellationToken);
            }

            var result = await ParseBoundedResponseAsync(response.Content, action, correlation, linked.Token)
                .ConfigureAwait(false);
            linked.Token.ThrowIfCancellationRequested();
            if (result.Status is PlatformQueryStatus.Unknown or PlatformQueryStatus.ConfigurationError)
            {
                _diagnostics.Report(
                    new InvalidDataException("財政部查詢回覆無法確認或設定異常。"), Operation(action), cancellationToken);
            }

            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is HttpRequestException or IOException or InvalidDataException or JsonException or SqlException or System.Data.DataException or
                TimeoutException or OperationCanceledException)
        {
            return Report(action, exception, cancellationToken);
        }
    }

    /// <summary>限定回覆讀取量和 JSON 深度。Buffer 最多大上限一位元組，用來辨別恰好達上限或已超過。</summary>
    private async Task<PlatformQueryResult> ParseBoundedResponseAsync(
        HttpContent content, PlatformApiAction action, string correlation, CancellationToken cancellationToken)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var bytes = new byte[MaximumResponseBytes + 1];
        var length = await stream.ReadAtLeastAsync(bytes, bytes.Length, false, cancellationToken)
            .ConfigureAwait(false);
        if (length > MaximumResponseBytes)
        {
            throw new InvalidDataException("財政部查詢回覆超過允許大小。");
        }

        return PlatformApiProtocol.Parse(bytes.AsMemory(0, length), action, correlation, _apiKey);
    }

    /// <summary>過濾輸出只交給共用入口；真實例外供型別與程式位置追查，查詢參數及原文不會進結果。</summary>
    private PlatformQueryResult Report(PlatformApiAction action, Exception exception, CancellationToken cancellationToken)
    {
        _diagnostics.Report(exception, Operation(action), cancellationToken);
        return new(PlatformQueryStatus.Unknown);
    }

    /// <summary>固定診斷操作名以區分 API，不從網址、參數或平台的文字構成。</summary>
    private static string Operation(PlatformApiAction action) => "Invoicing.PlatformApi." + action;
}
