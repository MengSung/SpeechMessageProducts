/*
 * 檔案整體說明
 *
 * 目的與定位：從 User Secrets 為單一命令建立 白名單組織的獨占地端連線。連線直接使用 ToolUtility 的 CreateOnPremiseClient，不經共用池；credential
 * 只在 Connect 的呼叫框架內短暫存在， 回傳租約是唯一 owner，命令結束必定 Dispose 並解除服務參考。
 *
 * 主要功能與流程：
 * 本檔宣告 UserSecretsOrganizationConnector。
 * - 保留 provider 供單次連線讀取，不複製或快取任何解析後的帳密。
 * - 建立可測的地端 client 邊界。正式入口仍委派至 ToolUtility；測試注入記憶體服務， 不建立網路連線且不保存組織以外的狀態。
 * - 驗證組織白名單、端點與必要 secrets 後建立獨占地端服務租約。
 * - 只接受清單核定組織的 HTTPS Organization.svc 主機與固定路徑。
 * 主要操作入口包含 Connect、IsAllowedEndpoint。
 *
 * 使用邊界與維護：
 * 本檔的前置條件、錯誤及資源責任以各型別／成員契約為準；此導讀不把呼叫參數視為授權，也不擴張被借入依賴的所有權。
 * 變更介面、資料格式、取消或清理順序時，須一併核對下列合作檔案及對應測試，不能只改目前檔案。
 */
using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.ServiceModel;
using System.Threading;
using Microsoft.Extensions.Configuration;
using Microsoft.Xrm.Sdk;
using PowerPlatform.Dataverse.Client;
using ToolUtilityNameSpace.ConnectionOperations;

namespace SpeechMessage.Dynamics.Deployment;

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
    private static readonly TimeSpan ConnectionTimeout = TimeSpan.FromMinutes(10);
    private readonly Func<string, string, string, TimeSpan, IOrganizationService> createClient;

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

    /// <summary>
    /// 建立可測的地端 client 邊界。正式入口仍委派至 ToolUtility；測試注入記憶體服務，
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
        Func<string, string, string, TimeSpan, IOrganizationService> createClient, OrganizationCatalog catalog)
    {
        this.configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        this.createClient = createClient ?? throw new ArgumentNullException(nameof(createClient));
        this.catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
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

        IOrganizationService client = CreateClientWithRetry(organizationUrl!, username, password);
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
    private IOrganizationService CreateClientWithRetry(string organizationUrl, string username, string password)
    {
        Exception? lastFailure = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                return createClient(organizationUrl, username, password, ConnectionTimeout);
            }
            catch (Exception failure) when (IsTransientConnectionFailure(failure) && attempt < 2)
            {
                lastFailure = failure;
                Thread.Sleep(TimeSpan.FromSeconds(1 << attempt));
            }
            catch (Exception failure) when (IsTransientConnectionFailure(failure))
            {
                lastFailure = failure;
                break;
            }
        }

        throw new InvalidOperationException("Dataverse endpoint discovery failed after three bounded attempts.", lastFailure);
    }

    /// <summary>只分類底層瞬時傳輸錯誤；認證、白名單、schema 與業務錯誤不重試。</summary>
    private static bool IsTransientConnectionFailure(Exception failure)
    {
        for (Exception? current = failure; current is not null; current = current.InnerException)
        {
            if (current is TimeoutException or WebException or SocketException or IOException or CommunicationException)
                return true;
        }
        return false;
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
            string.IsNullOrEmpty(uri.Query) &&
            string.IsNullOrEmpty(uri.Fragment);
    }
}
