/*
 * 檔案整體說明
 *
 * 目的與定位：從 User Secrets 為單一命令建立白名單組織的獨占地端連線。連線直接建立具明確期限的 OnPremiseClient，不經共用池；credential
 * 只在 Connect 的呼叫框架內短暫存在， 回傳租約是唯一 owner，命令結束必定 Dispose 並解除服務參考。
 *
 * 主要功能與流程：
 * 本檔宣告 UserSecretsOrganizationConnector。
 * - 保留 provider 供單次連線讀取，不複製或快取任何解析後的帳密。
 * - 建立可測的地端 client 邊界。正式入口建立獨占 OnPremiseClient；測試注入記憶體服務， 不建立網路連線且不保存組織以外的狀態。
 * - 驗證組織白名單、端點與必要 secrets 後建立獨占地端服務租約，連線探索僅對未取得回應的傳輸故障有限重試。
 * - 探索失敗時只回報有限的階段判讀、例外型別與標準傳輸狀態，不讀取秘密、例外訊息或 SDK 原始資料。
 * - 只接受清單核定組織的 HTTPS Organization.svc 主機與固定路徑。
 * 主要操作入口包含 Connect、IsAllowedEndpoint。
 *
 * 使用邊界與維護：
 * 本檔的前置條件、錯誤及資源責任以各型別／成員契約為準；此導讀不把呼叫參數視為授權，也不擴張被借入依賴的所有權。
 * 變更介面、資料格式、取消或清理順序時，須一併核對下列合作檔案及對應測試，不能只改目前檔案。
 */
using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Authentication;
using System.ServiceModel;
using System.ServiceModel.Security;
using System.Threading;
using Microsoft.Extensions.Configuration;
using Microsoft.Xrm.Sdk;
using PowerPlatform.Dataverse.Client;
using ToolUtilityNameSpace.ConnectionOperations;

namespace SpeechMessage.Dynamics.Deployment;

/// <summary>
/// 單次白名單連線建立失敗的安全摘要。階段欄位只依原始 SDK 例外作保守判讀，
/// 不宣稱曾獨立探測 DNS、TCP 或 TLS，也不包含端點 URL、帳密或原始錯誤本文。
/// </summary>
/// <param name="Organization">已核定組織的固定別名。</param>
/// <param name="AttemptCount">本次連線建立嘗試次數，範圍為一至三次。</param>
/// <param name="DnsStage">由例外形狀得出的名稱解析階段摘要。</param>
/// <param name="TcpStage">由例外形狀得出的 TCP 階段摘要。</param>
/// <param name="TlsStage">由例外形狀得出的 TLS 階段摘要。</param>
/// <param name="AuthenticationStage">由例外形狀得出的驗證／服務回應摘要。</param>
/// <param name="FailureType">有限例外鏈中出現的型別名稱。</param>
/// <param name="TransportStatus">可選的標準 WebException 狀態或 HTTP 狀態碼。</param>
internal sealed record ConnectionFailureDiagnostic(
    string Organization,
    int AttemptCount,
    string DnsStage,
    string TcpStage,
    string TlsStage,
    string AuthenticationStage,
    string FailureType,
    string TransportStatus);

/// <summary>
/// 從 User Secrets 為單一命令建立 白名單組織的獨占地端連線。連線直接使用 ToolUtility
/// 的 CreateOnPremiseClient，不經共用池；credential 只在 Connect 的呼叫框架內短暫存在，
/// 回傳租約是唯一 owner，命令結束必定 Dispose 並解除服務參考。
/// </summary>
internal sealed class UserSecretsOrganizationConnector : IOrganizationConnector
{
    private readonly OrganizationCatalog catalog;
    private const string AllowedPath = "/XRMServices/2011/Organization.svc";
    private readonly IConfiguration configuration;
    private static readonly TimeSpan DefaultConnectionTimeout = TimeSpan.FromMinutes(10);
    private readonly Func<string, string, string, TimeSpan, IOrganizationService> createClient;
    private readonly Action<ConnectionFailureDiagnostic>? reportConnectionFailure;

    /// <summary>保留 provider 供單次連線讀取，不複製或快取任何解析後的帳密。</summary>
    /// <param name="configuration">只含部署工具 User Secrets 的設定根。</param>
    public UserSecretsOrganizationConnector(IConfiguration configuration)
        : this(
            configuration,
            static (organizationUrl, username, password, timeout) =>
                new OnPremiseClient(organizationUrl, username, password, timeout),
            OrganizationCatalog.LoadDefault())
    {
    }

    /// <summary>建立正式組織目錄的命令連線來源，並將不含秘密的連線階段摘要交給程序組合根輸出。</summary>
    /// <param name="configuration">只含部署工具 User Secrets 的設定根。</param>
    /// <param name="reportConnectionFailure">接收固定欄位安全診斷的借入回呼；不得保存連線或秘密。</param>
    internal UserSecretsOrganizationConnector(IConfiguration configuration,
        Action<ConnectionFailureDiagnostic> reportConnectionFailure)
        : this(configuration,
            static (organizationUrl, username, password, timeout) =>
                new OnPremiseClient(organizationUrl, username, password, timeout),
            OrganizationCatalog.LoadDefault(), reportConnectionFailure)
    {
    }

    /// <summary>
    /// 建立可測的地端 client 邊界。正式入口建立獨占 OnPremiseClient；測試注入記憶體服務，
    /// 不建立網路連線且不保存組織以外的狀態。
    /// </summary>
    /// <param name="configuration">只含部署工具 User Secrets 的設定根。</param>
    /// <param name="createClient">只在端點與必要設定通過驗證後呼叫的 client 工廠。</param>
    public UserSecretsOrganizationConnector(
        IConfiguration configuration,
        Func<string, string, string, IOrganizationService> createClient)
        : this(configuration, (organizationUrl, username, password, _) =>
            (createClient ?? throw new ArgumentNullException(nameof(createClient)))(organizationUrl, username, password),
            OrganizationCatalog.LoadDefault()) { }

    /// <summary>以合成組織目錄建立舊三參數 client 工廠的離線測試接縫。</summary>
    /// <param name="configuration">僅含合成 User Secrets 的記憶體組態。</param>
    /// <param name="createClient">每次呼叫建立單一合成 SDK，禁止連線外部服務。</param>
    /// <param name="catalog">測試用精確組織白名單。</param>
    internal UserSecretsOrganizationConnector(IConfiguration configuration,
        Func<string, string, string, IOrganizationService> createClient, OrganizationCatalog catalog)
        : this(configuration, (organizationUrl, username, password, _) =>
            (createClient ?? throw new ArgumentNullException(nameof(createClient)))(organizationUrl, username, password),
            catalog) { }

    /// <summary>命令區域catalog與工廠借入；只保存provider，所有帳密逐次Connect讀取，舊AllowedOrganizations不能擴權。</summary>
    internal UserSecretsOrganizationConnector(IConfiguration configuration,
        Func<string, string, string, TimeSpan, IOrganizationService> createClient, OrganizationCatalog catalog,
        Action<ConnectionFailureDiagnostic>? reportConnectionFailure = null)
    {
        this.configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        this.createClient = createClient ?? throw new ArgumentNullException(nameof(createClient));
        this.catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        this.reportConnectionFailure = reportConnectionFailure;
        foreach (var child in configuration.GetSection("Deployment:AllowedOrganizations").GetChildren())
        {
            if (string.IsNullOrWhiteSpace(child.Value)) continue;
            try { _ = catalog.Get(child.Value); }
            catch (InvalidDataException) { throw new InvalidOperationException("Configured organization is not allowlisted."); }
        }
    }

    /// <summary>驗證組織白名單、端點與必要 secrets 後建立獨占地端服務租約。</summary>
    /// <param name="organization">命令列提供且已通過 P0 白名單的組織別名。</param>
    /// <returns>由呼叫端在此命令結束時 Dispose 的服務租約。</returns>
    /// <exception cref="InvalidOperationException">組織、服務網址或 User Secrets 設定不符合 P0 限制。</exception>
    public OrganizationLease Connect(string organization)
    {
        OrganizationDefinition target;
        try { target = catalog.Get(organization); }
        catch (InvalidDataException) { throw new InvalidOperationException("Target organization is not allowlisted."); }
        if (target.Kind == "test" && string.IsNullOrEmpty(target.Host))
        {
            // 空 host 是尚未核定端點，不是可連線的萬用值。先拒絕，避免讀取
            // User Secrets、建立 HttpClient 或讓錯誤設定影響其他組織。
            throw new InvalidOperationException("Organization endpoint is pending approval.");
        }
        var prefix = "Deployment:Organizations:" + target.Name + ":";
        var organizationUrl = configuration[prefix + "OrganizationUrl"];
        var username = configuration[prefix + "Username"];
        var password = configuration[prefix + "Password"];
        if (!IsAllowedEndpoint(organizationUrl, target.Host))
        {
            throw new InvalidOperationException("OrganizationUrl does not match the allowlisted endpoint.");
        }

        if (string.IsNullOrWhiteSpace(username))
        {
            throw new InvalidOperationException("部署 User Secrets 缺少必要的 Username。");
        }

        if (string.IsNullOrWhiteSpace(password))
        {
            throw new InvalidOperationException("部署 User Secrets 缺少必要的 Password。");
        }

        var timeout = ReadConnectionTimeout();
        IOrganizationService client = CreateClientWithRetry(target.Name, organizationUrl!, username, password, timeout);
        if (client is not IDisposable disposable)
        {
            (client as IDisposable)?.Dispose();
            throw new InvalidOperationException("地端 Dataverse client 未提供可釋放的連線生命週期。");
        }

        return new OrganizationLease(client, disposable.Dispose);
    }

    /// <summary>
    /// 只對唯讀端點探索中的傳輸暫時故障建立新 client，最多三次並採 1、2 秒退避。
    /// 每次 client 都是獨立物件；建立成功後不重試任何驗證、SDK 讀寫或結果未知的操作。
    /// </summary>
    private IOrganizationService CreateClientWithRetry(string organization, string organizationUrl, string username, string password, TimeSpan timeout)
    {
        Exception? lastFailure = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                return createClient(organizationUrl, username, password, timeout);
            }
            catch (Exception failure) when (IsTransientConnectionFailure(failure))
            {
                lastFailure = failure;
                ReportConnectionFailureSafely(organization, attempt + 1, failure);
                if (attempt < 2)
                {
                    Thread.Sleep(TimeSpan.FromSeconds(1 << attempt));
                }
                else
                {
                    break;
                }
            }
            catch (Exception failure)
            {
                if (IsTransientConnectionFailure(failure))
                {
                    lastFailure = failure;
                    break;
                }

                ReportConnectionFailureSafely(organization, attempt + 1, failure);
                throw;
            }
        }

        throw new InvalidOperationException("Dataverse endpoint discovery failed after three bounded attempts.", lastFailure);
    }

    /// <summary>
    /// 從最多十六層例外鏈擷取固定型別與標準狀態，保守標記 DNS、TCP、TLS、驗證階段；
    /// reporter 失敗不得遮蔽連線原故障。此摘要不是網路探測結果，未知階段明確標示未判定。
    /// </summary>
    private void ReportConnectionFailureSafely(string organization, int attemptCount, Exception failure)
    {
        if (reportConnectionFailure is null)
        {
            return;
        }

        try
        {
            var chain = GetBoundedExceptionChain(failure);
            var dnsFailed = chain.Exists(static item => item is SocketException socket &&
                socket.SocketErrorCode is SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain) ||
                chain.Exists(static item => item is WebException web && web.Status is WebExceptionStatus.NameResolutionFailure or WebExceptionStatus.ProxyNameResolutionFailure);
            var tcpFailed = chain.Exists(static item => item is SocketException socket &&
                socket.SocketErrorCode is SocketError.ConnectionRefused or SocketError.NetworkUnreachable or SocketError.HostUnreachable) ||
                chain.Exists(static item => item is WebException web && web.Status == WebExceptionStatus.ConnectFailure);
            var tlsFailed = chain.Exists(static item => item is AuthenticationException) ||
                chain.Exists(static item => item is WebException web && web.Status is WebExceptionStatus.TrustFailure or WebExceptionStatus.SecureChannelFailure) ||
                chain.Exists(static item => item is HttpRequestException http && http.HttpRequestError == HttpRequestError.SecureConnectionError);
            var authFailed = chain.Exists(static item => item is MessageSecurityException or SecurityAccessDeniedException or UnauthorizedAccessException) ||
                chain.Exists(static item => item is HttpRequestException http && http.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);
            var serviceResponded = chain.Exists(static item => item is FaultException);
            var networkReachedTls = tlsFailed || authFailed || serviceResponded;
            var networkReachedTcp = networkReachedTls || chain.Exists(static item => item is WebException web && web.Status is
                WebExceptionStatus.ReceiveFailure or WebExceptionStatus.SendFailure or WebExceptionStatus.ConnectionClosed or WebExceptionStatus.ProtocolError);
            var dnsResolved = tcpFailed || networkReachedTcp;
            var diagnostic = new ConnectionFailureDiagnostic(
                organization,
                Math.Clamp(attemptCount, 1, 3),
                dnsFailed ? "失敗（名稱解析）" : dnsResolved ? "名稱解析後到達 TCP 或後續階段" : "未能由 SDK 例外判定",
                tcpFailed ? "失敗（TCP 連線）" : networkReachedTcp ? "已通過至後續傳輸階段" : "未能由 SDK 例外判定",
                tlsFailed ? "失敗（TLS／憑證）" : authFailed || serviceResponded ? "已通過至服務驗證階段" : "未能由 SDK 例外判定",
                authFailed ? "拒絕（驗證／授權）" : serviceResponded ? "服務已回應，授權結果未分類" : "未能由 SDK 例外判定",
                string.Join(",", chain.ConvertAll(static item => item.GetType().Name)),
                GetSafeTransportStatus(chain));
            reportConnectionFailure(diagnostic);
        }
        catch
        {
            // 安全診斷是附加資訊，輸出故障不得改變連線失敗或成功路徑。
        }
    }

    /// <summary>取得有界且不重複的例外鏈，避免惡意循環 InnerException 造成診斷無界遍歷。</summary>
    private static List<Exception> GetBoundedExceptionChain(Exception failure)
    {
        var chain = new List<Exception>(8);
        var visited = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
        for (Exception? current = failure; current is not null && chain.Count < 16 && visited.Add(current); current = current.InnerException)
        {
            chain.Add(current);
        }
        return chain;
    }

    /// <summary>只輸出標準 WebException 狀態或 HTTP 數字碼，絕不讀取 response body 或錯誤本文。</summary>
    private static string GetSafeTransportStatus(List<Exception> chain)
    {
        foreach (var failure in chain)
        {
            if (failure is WebException web)
            {
                return web.Status.ToString();
            }
            if (failure is HttpRequestException { StatusCode: { } statusCode })
            {
                return ((int)statusCode).ToString(CultureInfo.InvariantCulture);
            }
        }
        return "未提供標準狀態";
    }

    /// <summary>
    /// 逐層核對固定傳輸狀態。HTTP、TLS、認證、SOAP fault 與資料格式拒絕優先於內層逾時，
    /// 避免已回應的拒絕或錯誤 metadata 被重新認證；只重試 client 建構，不重播任何 SDK 操作。
    /// </summary>
    private static bool IsTransientConnectionFailure(Exception failure)
    {
        var transient = false;
        for (Exception? current = failure; current is not null; current = current.InnerException)
        {
            if (current is AuthenticationException or UnauthorizedAccessException or
                MessageSecurityException or SecurityAccessDeniedException or FaultException or InvalidDataException)
                return false;
            if (current is HttpRequestException httpFailure)
            {
                if (httpFailure.StatusCode.HasValue || httpFailure.HttpRequestError is not
                    (HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError))
                    return false;
                transient = true;
            }
            if (current is WebException webFailure)
            {
                if (webFailure.Status is not (WebExceptionStatus.Timeout or WebExceptionStatus.ConnectFailure or
                    WebExceptionStatus.ReceiveFailure or WebExceptionStatus.SendFailure or WebExceptionStatus.ConnectionClosed or
                    WebExceptionStatus.NameResolutionFailure or WebExceptionStatus.ProxyNameResolutionFailure or
                    WebExceptionStatus.KeepAliveFailure))
                    return false;
                transient = true;
            }
            transient |= current is TimeoutException or SocketException or EndpointNotFoundException;
        }
        return transient;
    }

    /// <summary>
    /// 每次命令讀取有界整數秒數，缺省十分鐘；錯誤值在建立 client 前拒絕，訊息不包含組態內容。
    /// 組態只保留於 provider，期限純值僅活到本次連線，不改動全域 SDK 或其他組織的狀態。
    /// </summary>
    private TimeSpan ReadConnectionTimeout()
    {
        var value = configuration["Deployment:ConnectionTimeoutSeconds"];
        if (value is null) return DefaultConnectionTimeout;
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) || seconds is < 1 or > 600)
            throw new InvalidOperationException("Deployment connection timeout must be an integer between 1 and 600 seconds.");
        return TimeSpan.FromSeconds(seconds);
    }

    /// <summary>只接受清單核定組織的 HTTPS Organization.svc 主機與固定路徑。</summary>
    /// <param name="value">User Secrets 中的服務 URL，不寫入錯誤訊息。</param>
    /// <param name="host">catalog核定的純主機名稱，不來自User Secrets或命令列覆寫。</param>
    /// <returns>URL 完全符合核定端點時為 true。</returns>
    private static bool IsAllowedEndpoint(string? value, string host)
    {
        var expectedHost = Uri.TryCreate(host, UriKind.Absolute, out var expected)
            ? expected.IdnHost
            : host;
        return Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
            string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(uri.IdnHost, expectedHost, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(uri.AbsolutePath, AllowedPath, StringComparison.OrdinalIgnoreCase) &&
            uri.IsDefaultPort &&
            string.IsNullOrEmpty(uri.UserInfo) &&
            string.IsNullOrEmpty(uri.Query) &&
            string.IsNullOrEmpty(uri.Fragment);
    }
}
