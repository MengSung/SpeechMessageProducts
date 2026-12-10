/*
檔案整體說明
目的與定位：以純離線反射與 loopback request 設定驗證 On-Premises Dataverse 連線候選的期限傳遞及傳輸資源 owner。
主要功能與流程：載入本方案參考的 Dataverse client assembly，建立只含 loopback URL 的 Federation 候選，從實際 WCF binding 所用的 WSTrustTokenParameters（其基底 IssuedSecurityTokenParameters 提供 IssuerBinding）與外層 Organization binding 檢查四種期限及認證設定；Organization 使用 IssuedToken，issuer 使用 TransportWithMessageCredential 與 UserName。測試並直接建立及 Dispose 惰性 ChannelFactory；另以未送出的 HttpWebRequest 檢查 AD client 將同一 Timeout 套用到連線與讀寫期限，並注入無 response 的 WebException 驗證原例外保留。
使用邊界與維護：不執行 D365、STS、SQL 或外部 API 操作。每個測試只建立合成 client／factory 與未送出的 loopback request；不載入使用者秘密、組織資料或共用狀態。測試在 finally 關閉 factory 或 Abort request；反射查找採明確的非空斷言，WCF 結構變更會使測試明確失敗。HttpWebRequest 僅因測試需直接檢查該 API 的 Timeout 與 ReadWriteTimeout 而在單一呼叫位置局部停用 SYSLIB0014。
失敗注入與驗收：重複 Dispose、Dispose 後再次索取 factory、binding 欄位／期限不符、以及沒有 HTTP response 的 timeout WebException。斷言涵蓋 issuer 與外層 binding 的 Open／Close／Send／Receive timeout；外層維持 IssuedToken，issuer 維持 TransportWithMessageCredential、UserName 與停用 security context；並檢查 factory Closed 與原 WebException 物件身分。測試不代表真實認證或遠端服務驗收。
*/
using System;
using System.Net;
using System.Reflection;
using System.ServiceModel;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests;

/// <summary>驗證 federation 與 Active Directory 傳輸候選的期限及確定性 owner 清理，不建立遠端連線。</summary>
public sealed class ConnectionLifecycleTests
{
    private static readonly Assembly ClientAssembly = Assembly.Load("PowerPlatform.Dataverse.Client");

    /// <summary>
    /// 保護單次部署期限由 Organization binding 傳入其 issuer binding 的契約，並確認 Organization 使用 IssuedToken，STS issuer 使用 UserName 與 TransportWithMessageCredential。
    /// 以實際 WCF binding 的 issuer 期限及兩層安全屬性為斷言，結構漂移或 timeout 不一致時明確失敗；所有 URL 使用 loopback 且不開啟通道。
    /// </summary>
    [Fact]
    public void FederationBinding_AppliesTimeoutToIssuerAndOrganizationBindings()
    {
        var timeout = TimeSpan.FromSeconds(37);
        var client = CreateClaimsClient(timeout);
        try
        {
            var binding = GetRequiredMember(client, "_binding");
            AssertBindingTimeouts(binding, timeout);
            var security = GetRequiredMember(binding, "Security");
            var messageSecurity = GetRequiredMember(security, "Message");
            var tokenParameters = GetRequiredMember(binding, "WSTrustTokenParameters");
            var issuerBinding = GetRequiredMember(tokenParameters, "IssuerBinding");
            var issuerSecurity = GetRequiredMember(issuerBinding, "Security");
            var issuerMessageSecurity = GetRequiredMember(issuerSecurity, "Message");

            AssertBindingTimeouts(issuerBinding, timeout);
            Assert.Equal("TransportWithMessageCredential", GetRequiredMember(security, "Mode").ToString());
            Assert.Equal("IssuedToken", GetRequiredMember(messageSecurity, "ClientCredentialType").ToString());
            Assert.Equal("TransportWithMessageCredential", GetRequiredMember(issuerSecurity, "Mode").ToString());
            Assert.Equal("UserName", GetRequiredMember(issuerMessageSecurity, "ClientCredentialType").ToString());
            Assert.False((bool)GetRequiredMember(issuerMessageSecurity, "EstablishSecurityContext"));
        }
        finally
        {
            ((IDisposable)client).Dispose();
        }
    }

    /// <summary>
    /// 以重複 Dispose 與 disposed 後再次索取 factory 注入生命週期邊界，確定 factory 只由 owner 關閉一次且不會重建。
    /// factory 僅於記憶體建立，決定性斷言為 Closed 與 ObjectDisposedException，沒有網路請求。
    /// </summary>
    [Fact]
    public void FederationFactory_DisposeClosesOnceAndRejectsFurtherAccess()
    {
        var client = CreateClaimsClient(TimeSpan.FromSeconds(19));
        try
        {
            var factory = GetRequiredMember(client, "ChannelFactory");
            Assert.Equal(CommunicationState.Created, Assert.IsAssignableFrom<ICommunicationObject>(factory).State);

            ((IDisposable)client).Dispose();
            ((IDisposable)client).Dispose();

            Assert.Equal(CommunicationState.Closed, Assert.IsAssignableFrom<ICommunicationObject>(factory).State);
            var channelFactoryProperty = GetRequiredProperty(client.GetType(), "ChannelFactory");
            var access = Assert.Throws<TargetInvocationException>(() => channelFactoryProperty.GetValue(client));
            Assert.IsType<ObjectDisposedException>(access.InnerException ?? throw new InvalidOperationException("Reflection wrapper had no inner exception."));
        }
        finally
        {
            ((IDisposable)client).Dispose();
        }
    }

    /// <summary>
    /// 確保 AD client 的單一 Timeout 同時限制 HTTP 操作與串流讀寫，避免慢速本文越過連線租約期限。
    /// 使用未送出的 loopback request 注入候選，斷言兩個 timeout 屬性相同並在 finally Abort request。
    /// </summary>
    [Fact]
    public void ActiveDirectoryRequest_UsesTimeoutForConnectAndReadWrite()
    {
        var clientType = GetClientType("PowerPlatform.Dataverse.Client.ADAuthClient");
        var client = CreateClient(clientType,
            binder: null, args: new object[] { "https://127.0.0.1:1/XRMServices/2011/Organization.svc", "TEST\\user", "unused", "user@localhost" }, culture: null);
        var timeout = TimeSpan.FromSeconds(23);
#pragma warning disable SYSLIB0014 // 此處刻意使用 HttpWebRequest，以驗證受測 API 的 Timeout 與 ReadWriteTimeout。
        var request = WebRequest.CreateHttp("https://127.0.0.1:1/");
#pragma warning restore SYSLIB0014
        try
        {
            GetRequiredProperty(clientType, "Timeout").SetValue(client, timeout);
            GetRequiredMethod(clientType, "ConfigureRequestTimeout", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(client, new object[] { request });

            Assert.Equal((int)timeout.TotalMilliseconds, request.Timeout);
            Assert.Equal(request.Timeout, request.ReadWriteTimeout);
        }
        finally
        {
            request.Abort();
        }
    }

    /// <summary>
    /// 注入沒有 HTTP response 的 timeout WebException，保護 DNS／TLS／連線逾時仍保留原例外型別與物件身分的契約。
    /// 直接呼叫 Execute 使用的純解析分支，不建立 request、不登入、不連線；決定性斷言為 inner exception 同一物件。
    /// </summary>
    [Fact]
    public void ActiveDirectoryTransportFailure_WithoutResponsePreservesOriginalException()
    {
        var clientType = GetClientType("PowerPlatform.Dataverse.Client.ADAuthClient");
        var original = new WebException("synthetic timeout", WebExceptionStatus.Timeout);
        var method = GetRequiredMethod(clientType, "ReadWebExceptionResponse", BindingFlags.Static | BindingFlags.NonPublic);

        var actual = Assert.Throws<TargetInvocationException>(() => method.Invoke(null, new object[] { original }));

        var innerException = actual.InnerException;
        Assert.NotNull(innerException);
        Assert.Same(original, innerException);
    }

    /// <summary>使用 loopback 範例 URI 建立 Federation 候選；只建 binding，不開啟遠端通道。</summary>
    /// <param name="timeout">測試要核對的有界傳輸期限。</param>
    /// <returns>由呼叫端負責 Dispose 的 ClaimsBasedAuthClient instance。</returns>
    private static object CreateClaimsClient(TimeSpan timeout)
    {
        var clientType = GetClientType("PowerPlatform.Dataverse.Client.ClaimsBasedAuthClient");
        return CreateClient(clientType,
            binder: null,
            args: new object[]
            {
                "https://127.0.0.1:1/XRMServices/2011/Organization.svc",
                "https://127.0.0.1:2/Trust/13/UserName",
                timeout
            },
            culture: null);
    }

    /// <summary>由測試型別反射讀取指定 property 或 field，缺漏及 null 值以可診斷錯誤失敗。</summary>
    /// <param name="target">要讀取的合成候選物件。</param>
    /// <param name="name">WCF 或 SDK 的公開／私有成員名稱。</param>
    /// <returns>已確認非 null 的成員值。</returns>
    private static object GetRequiredMember(object target, string name)
    {
        var property = target.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        if (property != null)
            return property.GetValue(target) ?? throw new InvalidOperationException($"Member '{name}' returned null.");

        var field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"Member '{name}' was not found on '{target.GetType().FullName}'.");
        return field.GetValue(target) ?? throw new InvalidOperationException($"Member '{name}' returned null.");
    }

    /// <summary>核對一個 binding 的四項期限皆等於呼叫端設定值。</summary>
    /// <param name="binding">已反射取得的 WCF binding。</param>
    /// <param name="timeout">唯一預期期限。</param>
    private static void AssertBindingTimeouts(object binding, TimeSpan timeout)
    {
        Assert.Equal(timeout, (TimeSpan)GetRequiredMember(binding, "OpenTimeout"));
        Assert.Equal(timeout, (TimeSpan)GetRequiredMember(binding, "CloseTimeout"));
        Assert.Equal(timeout, (TimeSpan)GetRequiredMember(binding, "SendTimeout"));
        Assert.Equal(timeout, (TimeSpan)GetRequiredMember(binding, "ReceiveTimeout"));
    }

    /// <summary>尋找指定的 client 內部型別；套件或命名空間漂移時提供明確測試失敗原因。</summary>
    /// <param name="typeName">Dataverse client 完整型別名稱。</param>
    /// <returns>已確認存在的反射型別。</returns>
    private static Type GetClientType(string typeName) =>
        ClientAssembly.GetType(typeName, throwOnError: false)
        ?? throw new InvalidOperationException($"Dataverse client type '{typeName}' was not found.");

    /// <summary>用指定參數建立合成 client，並拒絕 Activator 未回傳 instance 的不完整測試狀態。</summary>
    /// <param name="type">已解析的 client 型別。</param>
    /// <param name="binder">Activator 使用的繫結器，本測試傳 null 採用預設行為。</param>
    /// <param name="args">合成建構參數，不含正式認證或組織資料。</param>
    /// <param name="culture">Activator 使用的文化資訊，本測試傳 null 採用目前文化。</param>
    /// <returns>已確認非 null 的 client instance。</returns>
    private static object CreateClient(Type type, Binder? binder, object[] args, System.Globalization.CultureInfo? culture) =>
        Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, binder, args, culture)
        ?? throw new InvalidOperationException($"Client type '{type.FullName}' returned no instance.");

    /// <summary>尋找指定反射 property，缺失時以成員名稱回報而非產生空參考錯誤。</summary>
    /// <param name="type">預期宣告 property 的型別。</param>
    /// <param name="name">property 名稱。</param>
    /// <returns>已確認存在的反射 property。</returns>
    private static PropertyInfo GetRequiredProperty(Type type, string name) =>
        type.GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException($"Property '{name}' was not found on '{type.FullName}'.");

    /// <summary>尋找指定反射 method，缺失時以成員名稱回報而非產生空參考錯誤。</summary>
    /// <param name="type">預期宣告 method 的型別。</param>
    /// <param name="name">method 名稱。</param>
    /// <param name="flags">指定 instance/static 及可見性查找範圍。</param>
    /// <returns>已確認存在的反射 method。</returns>
    private static MethodInfo GetRequiredMethod(Type type, string name, BindingFlags flags) =>
        type.GetMethod(name, flags)
        ?? throw new InvalidOperationException($"Method '{name}' was not found on '{type.FullName}'.");
}
