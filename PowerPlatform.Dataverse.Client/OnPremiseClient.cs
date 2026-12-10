/*
檔案整體說明
目的與定位：提供 Dataverse On-Premises SOAP 組織服務。依受信任端點的 WSDL 選擇 WS-Trust／IFD 或 Active Directory，將 SDK 操作轉送至對應傳輸。
主要功能與流程：建構時讀取 Organization.svc 與 STS WSDL，依驗證政策建立 Federation 或 AD 傳輸；一般呼叫以 OperationContextScope 寫入 SDK 與 caller 資訊。部署 client 可指定最多十分鐘的 WSDL、WS-Trust 與 SDK 傳輸期限。
使用邊界與維護：端點及認證由呼叫端已驗證的部署組態提供，client 不跨租約快取；同一租約不得重疊操作。取消型 IFD 呼叫只有在 SDK 實際排空後才返回。Dispose 先關閉或 Abort 組織通道，再關閉唯一擁有的 Federation factory；AD 請求逐次釋放傳輸資源。
驗證方式：保留同步既有呼叫、池的故障淘汰及 Close 生命週期測試；F3 加驗合成 IFD 取消排空、成功歸還及實機路徑。合成通道不代表 D365 認證或傳輸驗收。
*/
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.ServiceModel;
using System.ServiceModel.Channels;
using System.ServiceModel.Description;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

namespace PowerPlatform.Dataverse.Client
{
    /// <summary>
    /// 以 WS-Trust 使用者名稱與密碼實作 SOAP <see cref="IOrganizationService"/>，並負責釋放
    /// 其持有的底層傳輸資源。此 client 由連線池獨佔租借，最長只活到池的歸還或銷毀路徑；
    /// Dispose 對故障 WCF 通道使用 Abort，對可正常關閉的通道採有限逾時 Close，避免通道、socket
    /// 或跨 request 的可變驗證狀態殘留。
    /// </summary>
    /// <remarks>
    /// Claims-based authentication, IFD and Active Directory authentication are all supported.
    /// </remarks>
    public class OnPremiseClient : IOrganizationService, IDisposable
    {
        /// <summary>
        /// Adds headers into the SOAP requests
        /// </summary>
        class OrgServiceScope : IDisposable
        {
            private readonly OperationContextScope _scope;

            public OrgServiceScope(IOrganizationService svc, Guid callerId)
            {
                if (svc is IContextChannel channel)
                {
                    _scope = new OperationContextScope((IContextChannel)svc);

                    OperationContext.Current.OutgoingMessageHeaders.Add(MessageHeader.CreateHeader("SdkClientVersion", Wsdl.Namespaces.tns, _sdkVersion));
                    OperationContext.Current.OutgoingMessageHeaders.Add(MessageHeader.CreateHeader("UserType", Wsdl.Namespaces.tns, "CrmUser"));

                    if (callerId != Guid.Empty)
                        OperationContext.Current.OutgoingMessageHeaders.Add(MessageHeader.CreateHeader("CallerId", Wsdl.Namespaces.tns, callerId));
                }
                else
                {
                    ((ADAuthClient)svc).SdkClientVersion = _sdkVersion;
                    ((ADAuthClient)svc).CallerId = callerId;
                }
            }

            public void Dispose()
            {
                _scope?.Dispose();
            }
        }

        private readonly IOrganizationService _service;
        private ClaimsBasedAuthClient _federatedClient;
        private int _disposed;

        private static readonly string _sdkVersion;
        private static readonly int _sdkMajorVersion;

        static OnPremiseClient()
        {
            // Get the version number of the SDK we're using
            var assembly = typeof(IOrganizationService).Assembly;

            if (!String.IsNullOrEmpty(assembly.Location) && File.Exists(assembly.Location))
            {
                var ver = FileVersionInfo.GetVersionInfo(assembly.Location);
                _sdkVersion = ver.FileVersion;
                _sdkMajorVersion = ver.FileMajorPart;
            }
            else
            {
                _sdkVersion = "9.1.2.3";
                _sdkMajorVersion = 9;
            }
        }

        /// <summary>
        /// Creates a new <see cref="OnPremiseClient"/> using default credentials
        /// </summary>
        /// <param name="url">The URL of the organization service to connect to</param>
        /// <remarks>
        /// The <paramref name="url"/> must include the full path to the organization service, e.g. https://org.crm.contoso.com/XRMServices/2011/Organization.svc
        /// </remarks>
        public OnPremiseClient(string url)
            : this(url, new ClientCredentials(), TimeSpan.FromMinutes(2))
        {
        }

        /// <summary>
        /// Creates a new <see cref="OnPremiseClient"/>
        /// </summary>
        /// <param name="url">The URL of the organization service to connect to</param>
        /// <param name="username">The username to authenticate as</param>
        /// <param name="password">The password to authenticate with</param>
        /// <remarks>
        /// The <paramref name="url"/> must include the full path to the organization service, e.g. https://org.crm.contoso.com/XRMServices/2011/Organization.svc
        /// </remarks>
        public OnPremiseClient(string url, string username, string password) : this(url,
            new ClientCredentials { UserName = { UserName = username, Password = password } }, TimeSpan.FromMinutes(2))
        {
        }

        /// <summary>以呼叫端指定的單次傳輸期限建立 On-Premises SDK client。</summary>
        /// <param name="url">部署目錄白名單中的 Organization.svc URL。</param>
        /// <param name="username">本次連線借用的部署身分。</param>
        /// <param name="password">本次連線借用的秘密，不由 client factory 快取。</param>
        /// <param name="timeout">WSDL 探索、驗證請求與後續 SDK 傳輸的單次有界期限。</param>
        public OnPremiseClient(string url, string username, string password, TimeSpan timeout) : this(url,
            new ClientCredentials { UserName = { UserName = username, Password = password } }, timeout)
        {
        }

        /// <summary>
        /// Creates a new <see cref="OnPremiseClient"/>
        /// </summary>
        /// <param name="url">The URL of the organization service to connect to</param>
        /// <param name="credentials">The credentials to use to authenticate with</param>
        /// <remarks>
        /// The <paramref name="url"/> must include the full path to the organization service, e.g. https://org.crm.contoso.com/XRMServices/2011/Organization.svc
        /// </remarks>
        public OnPremiseClient(string url, ClientCredentials credentials) : this(url, credentials, TimeSpan.FromMinutes(2))
        {
        }

        /// <summary>完成單一 client 的協定探索與傳輸設定；所有底層服務由此 client Dispose。</summary>
        /// <param name="url">部署目錄白名單中的 HTTPS Organization.svc URL。</param>
        /// <param name="credentials">本次連線的借用認證。</param>
        /// <param name="timeout">每個網路階段的上限，必須大於零且不超過十分鐘。</param>
        public OnPremiseClient(string url, ClientCredentials credentials, TimeSpan timeout)
        {
            if (!new Uri(url).Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
                throw new NotSupportedException("Only https connections are supported");
            if (timeout <= TimeSpan.Zero || timeout > TimeSpan.FromMinutes(10))
                throw new ArgumentOutOfRangeException(nameof(timeout), "SDK timeout must be between zero and ten minutes.");

            // Get the WSDL of the target to find the authentication type and the URL of the STS for Federated auth
            var wsdl = Wsdl.WsdlLoader.Load(url + "?wsdl&sdkversion=" + _sdkMajorVersion, timeout).ToList();

            var policies = wsdl
                .Where(w => w.Policies != null)
                .SelectMany(w => w.Policies)
                .ToList();

            var authenticationPolicy = policies
                .Select(p => p.FindPolicyItem<Wsdl.AuthenticationPolicy>())
                .Where(t => t != null)
                .FirstOrDefault();

            if (authenticationPolicy == null)
                throw new InvalidOperationException("Unable to find authentication policy");

            switch (authenticationPolicy.Authentication)
            {
                case Wsdl.AuthenticationType.ActiveDirectory:
                    var identity = wsdl
                        .Where(w => w.Services != null)
                        .SelectMany(w => w.Services)
                        .Single()
                        .Ports
                        .Where(port => new Uri(port.Address.Location).Scheme.Equals(new Uri(url).Scheme, StringComparison.OrdinalIgnoreCase))
                        .Single()
                        .EndpointReference
                        .Identity;

                    _service = ConnectAD(url, credentials, identity?.Upn ?? identity?.Spn);
                    break;

                case Wsdl.AuthenticationType.Federation:
                    _service = ConnectFederated(url, credentials, policies, timeout);
                    break;

                default:
                    throw new NotSupportedException("Unknown authentication policy " + authenticationPolicy.Authentication);
            }

            try
            {
                Timeout = timeout;
            }
            catch
            {
                try { Dispose(); }
                catch { }
                throw;
            }
        }

        private IOrganizationService ConnectFederated(string url, ClientCredentials credentials,
            List<Wsdl.Policy> policies, TimeSpan timeout)
        {
            var tokenEndpoint = policies
                .Select(p => p.FindPolicyItem<Wsdl.EndorsingSupportingTokens>())
                .Where(t => t != null)
                .FirstOrDefault();

            var issuer = tokenEndpoint.Policy.FindPolicyItem<Wsdl.IssuedToken>();
            var issuerMetadataEndpoint = issuer.Issuer.Metadata.Metadata.MetadataSection.MetadataReference.Address;

            // Now get the WSDL of the STS to get the username and password endpoint
            var issuerWsdls = Wsdl.WsdlLoader.Load(issuerMetadataEndpoint, timeout).ToList();
            var issuerPolicies = issuerWsdls
                .Where(wsdl => wsdl.Policies != null)
                .SelectMany(wsdl => wsdl.Policies)
                .ToList();

            var usernameWsTrust13Policy = issuerPolicies
                .Where(p => p.FindPolicyItem<Wsdl.SignedEncryptedSupportingTokens>()?.Policy.FindPolicyItem<Wsdl.UsernameToken>() != null && p.FindPolicyItem<Wsdl.Trust13>() != null)
                .FirstOrDefault();

            var issuerBindings = issuerWsdls
                .Where(wsdl => wsdl.Bindings != null)
                .SelectMany(wsdl => wsdl.Bindings)
                .ToList();

            var usernameWsTrust13Binding = issuerBindings
                .Where(b => b.PolicyReference.Uri == "#" + usernameWsTrust13Policy.Id)
                .FirstOrDefault();

            var issuerPorts = issuerWsdls
                .Where(wsdl => wsdl.Services != null)
                .SelectMany(wsdl => wsdl.Services)
                .SelectMany(svc => svc.Ports)
                .ToList();

            var usernameWsTrust13Port = issuerPorts
                .Where(p => p.Binding == "tns:" + usernameWsTrust13Binding.Name)
                .FirstOrDefault();

            try
            {
                // Create the SOAP client to authenticate against the STS
                var client = new ClaimsBasedAuthClient(url, usernameWsTrust13Port.Address.Location, timeout);
                IOrganizationService channel = null;
                try
                {
                    // 認證只設定於本次租約獨佔的 factory，不與其他 client 共用。
                    if (client.ChannelFactory?.Credentials == null)
                        throw new InvalidOperationException("Channel factory credentials are not available");

                    client.ChannelFactory.Credentials.UserName.UserName = credentials.UserName.UserName;
                    client.ChannelFactory.Credentials.UserName.Password = credentials.UserName.Password;

                    channel = client.ChannelFactory.CreateChannel();
                    if (channel == null)
                        throw new InvalidOperationException("Failed to create communication channel");

                    _federatedClient = client;
                    return channel;
                }
                catch
                {
                    if (channel is ICommunicationObject communicationObject)
                    {
                        try { communicationObject.Abort(); }
                        catch { }
                    }
                    try { client.Dispose(); }
                    catch { }
                    throw;
                }
            }
            catch (ExecutionEngineException ex)
            {
                // ExecutionEngineException is a critical error that usually indicates
                // serious runtime issues or corrupted state
                throw new InvalidOperationException(
                    "Critical error occurred while establishing federated authentication connection. " +
                    "This may be caused by WS-Trust binding configuration issues, assembly version conflicts, " +
                    "or runtime corruption. Consider restarting the application.", ex);
            }
            catch (InvalidOperationException)
            {
                // Re-throw our own InvalidOperationExceptions
                throw;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    $"Failed to establish federated authentication connection to '{url}' " +
                    $"using issuer endpoint '{usernameWsTrust13Port.Address.Location}'. " +
                    "Verify that the credentials are correct and the endpoints are accessible.", ex);
            }
        }

        private IOrganizationService ConnectAD(string url, ClientCredentials credentials, string identity)
        {
            var client = new ADAuthClient(url, credentials.UserName.UserName, credentials.UserName.Password, identity);
            return client;
        }

        /// <summary>
        /// Returns or sets the ID of the user that should be impersonated
        /// </summary>
        /// <remarks>
        /// Use <see cref="Guid.Empty"/> to disable impersonation
        /// </remarks>
        public Guid CallerId { get; set; }

        /// <summary>
        /// Sets the timeout for each operation
        /// </summary>
        public TimeSpan Timeout
        {
            get
            {
                if (_service is IContextChannel channel)
                    return channel.OperationTimeout;
                else
                    return ((ADAuthClient)_service).Timeout;
            }
            set
            {
                if (_service is IContextChannel channel)
                    channel.OperationTimeout = value;
                else
                    ((ADAuthClient)_service).Timeout = value;
            }
        }

        /// <summary>
        /// 供獨占租約執行單一可中斷的同步 IFD 操作。WCF context 只存在於同一專用執行緒；
        /// 取消只請求 Abort，Task 仍等 SDK 返回及註冊清理，才允許租約所有者淘汰或歸還。
        /// </summary>
        /// <typeparam name="T">本次 SDK 操作的回應型別，不得跨操作共享可變回應。</typeparam>
        /// <param name="operation">僅執行一次同步 SDK 操作，不得保留傳入 client 或解除其租約。</param>
        /// <param name="cancellationToken">操作期限或 caller 取消。呼叫端須淘汰已取消或狀態不確定的 client。</param>
        /// <returns>代表實際 SDK 操作與確定性排空的 Task；AD 傳輸沒有局部 Abort 能力，直接拒絕。</returns>
        public Task<T> RunInterruptibleFederatedAsync<T>(Func<IOrganizationService, T> operation,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(operation);
            cancellationToken.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            if (_service is not IContextChannel channel)
                throw new InvalidOperationException("Dataverse client has no interruptible federation channel.");

            // 此工作僅在既有池的獨占租約內入場。使用專用執行緒，避免同步 Webhook 驗簽等待者與 SOAP 相互阻塞。
            return Task.Factory.StartNew(() => RunFederatedOperation(channel, operation, cancellationToken),
                CancellationToken.None, TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);
        }

        /// <summary>
        /// 在單一執行緒完成整個 SDK 呼叫。取消註冊僅 Abort 當次獨占通道，且先解除註冊、等待 callback
        /// 完成，才讀取其結果或還原 timeout；因此舊 token 不可能在租約歸還後中斷下一位使用者。
        /// </summary>
        private T RunFederatedOperation<T>(IContextChannel channel, Func<IOrganizationService, T> operation,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var timeout = channel.OperationTimeout;
            var maximum = TimeSpan.FromSeconds(10);
            if (timeout == System.Threading.Timeout.InfiniteTimeSpan || timeout > maximum)
                channel.OperationTimeout = maximum;

            Exception abortFailure = null;
            Exception failure = null;
            var abortRequested = false;
            T result = default;
            using (cancellationToken.UnsafeRegister(_ =>
            {
                abortRequested = true;
                try { channel.Abort(); }
                catch (Exception exception) { abortFailure = exception; }
            }, null))
            {
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    result = operation(this);
                }
                catch (Exception exception) { failure = exception; }
            }

            if (abortFailure != null)
                throw failure == null ? abortFailure : new AggregateException(failure, abortFailure);

            if (!abortRequested)
            {
                try { channel.OperationTimeout = timeout; }
                catch (Exception cleanup)
                {
                    if (failure != null) throw new AggregateException(failure, cleanup);
                    throw;
                }
            }

            if (abortRequested && failure is CommunicationObjectAbortedException)
                throw new OperationCanceledException("The Dataverse federation operation was interrupted.", failure, cancellationToken);
            if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }

        private IDisposable StartScope()
        {
            return new OrgServiceScope(_service, CallerId);
        }

        /// <inheritdoc/>
        public virtual void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities)
        {
            using (StartScope())
            {
                _service.Associate(entityName, entityId, relationship, relatedEntities);
            }
        }

        /// <inheritdoc/>
        public virtual Guid Create(Entity entity)
        {
            using (StartScope())
            {
                return _service.Create(entity);
            }
        }

        /// <inheritdoc/>
        public virtual void Delete(string entityName, Guid id)
        {
            using (StartScope())
            {
                _service.Delete(entityName, id);
            }
        }

        /// <inheritdoc/>
        public virtual void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities)
        {
            using (StartScope())
            {
                _service.Disassociate(entityName, entityId, relationship, relatedEntities);
            }
        }

        /// <inheritdoc/>
        public virtual OrganizationResponse Execute(OrganizationRequest request)
        {
            using (StartScope())
            {
                return _service.Execute(request);
            }
        }

        /// <inheritdoc/>
        public virtual Entity Retrieve(string entityName, Guid id, ColumnSet columnSet)
        {
            using (StartScope())
            {
                return _service.Retrieve(entityName, id, columnSet);
            }
        }

        /// <inheritdoc/>
        public virtual EntityCollection RetrieveMultiple(QueryBase query)
        {
            using (StartScope())
            {
                return _service.RetrieveMultiple(query);
            }
        }

        /// <inheritdoc/>
        public virtual void Update(Entity entity)
        {
            using (StartScope())
            {
                _service.Update(entity);
            }
        }

        /// <summary>
        /// 釋放底層 Dataverse 傳輸資源。本方法為冪等，確保連線池、應用程式停止與例外清理
        /// 競爭時只會執行一次收尾。
        /// </summary>
        /// <remarks>
        /// 兩條建立路徑的釋放語意不同，必須分開處理：
        /// Federated 路徑（<c>ConnectFederated</c>）取得的是 WCF <see cref="ICommunicationObject"/>，
        /// 故障時只能 Abort，其餘狀態在有限逾時內 Close，Close 失敗仍需 Abort，避免半開通道殘留；
        /// 專屬 <see cref="ClaimsBasedAuthClient"/> 仍持有建立通道的 ChannelFactory，故通道處理完後
        /// 必須在 finally 關閉該 factory；ConnectFederated 失敗則立即 Abort 尚未交接的通道與 factory。
        /// ActiveDirectory 路徑（<c>ConnectAD</c>）取得的是 <c>ADAuthClient</c>，其網路資源皆由每次
        /// 操作內部的 using 範圍擁有並立即釋放，沒有長壽通道可關閉，因此不虛構關閉步驟。
        ///
        /// 資源最大生命週期：等同呼叫端（連線池）對本物件的所有權期間。本方法回傳後傳輸層資源
        /// 已確定性釋放，不依賴 GC 或終結程序。
        ///
        /// 重要歷史，請勿重蹈：本方法曾一度被改成「不關閉任何東西」，因為當時只要確實關閉通道，
        /// 登入就會失敗。真正的原因不在本方法，而在呼叫端的生命週期錯誤 —— per-request 的
        /// <c>BaseChurchController</c> 以及 operation 範圍的 <c>LineUtilityClass</c>、
        /// <c>RecurringDonationPaymentProcessor</c> 會去 Dispose 程序級單例 <c>ToolUtilityClass</c>，
        /// 連帶關閉該單例持有的連線；<c>DownloadListManager</c> 另外會把 request 範圍的連線寫進
        /// 該單例。在本型別尚未實作 <see cref="IDisposable"/> 之前，那些 Dispose 全是空操作，
        /// 錯誤因而被長期遮蔽。上述四處已修正，本方法才恢復確定性關閉。
        ///
        /// 若日後再出現 <see cref="ObjectDisposedException"/>（ServiceChannel 已關閉），
        /// 應先檢查是否又有短命物件釋放了長命單例，而不是把本方法改回空實作。
        /// </remarks>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            try
            {
                if (_service is ICommunicationObject communicationObject)
                    CloseCommunicationObject(communicationObject);
                else if (_service is not ADAuthClient && _service is IDisposable disposable)
                    disposable.Dispose();
            }
            finally
            {
                // 組織通道必須先完成關閉，之後才可關閉其 factory。
                _federatedClient?.Dispose();
                _federatedClient = null;
            }
        }

        private static void CloseCommunicationObject(ICommunicationObject communicationObject)
        {
            if (communicationObject.State == CommunicationState.Faulted)
            {
                communicationObject.Abort();
                return;
            }

            try
            {
                communicationObject.Close(TimeSpan.FromSeconds(10));
            }
            catch (CommunicationException)
            {
                communicationObject.Abort();
            }
            catch (TimeoutException)
            {
                communicationObject.Abort();
            }
            catch
            {
                communicationObject.Abort();
            }
        }
    }
}
