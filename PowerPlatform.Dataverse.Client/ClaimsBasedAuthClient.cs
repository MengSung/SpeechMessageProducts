/*
檔案整體說明
目的與定位：實作 Dataverse On-Premises IFD 的 WS-Federation SOAP 傳輸建立器，負責依 STS 與組織端點設定安全 binding、建立 ChannelFactory，並將其生命週期交給 OnPremiseClient。
主要流程：建構時驗證兩個端點及期限，建立 Federation binding；首次取得 ChannelFactory 時延遲建立並由呼叫端設定借用認證，之後建立組織服務通道。issuer binding 與外層 Organization binding 共用同一明確期限，並保留 TransportWithMessageCredential、使用者名稱認證及停用 security context 的既有安全設定。
邊界與資源：本型別不快取認證或跨組織共用 factory。每個 OnPremiseClient 獨佔一個 ClaimsBasedAuthClient 與其 factory；組織通道先關閉或 Abort，factory 隨後以有限期限關閉，失敗時 Abort。建立失敗會立即 Abort 已建立的 factory。所有傳輸資源最長存活至該 client Dispose。
失敗與驗證：無效端點、期限或 binding 以例外拒絕；WCF 建立失敗保留內層例外並清理部分 factory。離線生命週期測試檢查 binding 期限、factory 建立及重複 Dispose，不代表實機 IFD 驗證。
*/
using System;
using System.ServiceModel;
using System.ServiceModel.Channels;
using System.ServiceModel.Federation;
using System.ServiceModel.Security;
using Microsoft.Xrm.Sdk;

namespace PowerPlatform.Dataverse.Client
{
    /// <summary>
    /// 負責建立單一 IFD Organization.svc 的 Federation binding 與其專用 ChannelFactory。Factory
    /// 只屬於建立它的 OnPremiseClient，credentials 與通道不可跨租約共用。
    /// </summary>
    class ClaimsBasedAuthClient : IDisposable
    {
        /// <summary>
        /// A binding for WS-Trust that uses server entropy
        /// </summary>
        class ServerEntropyWS2007HttpBinding : WS2007HttpBinding
        {
            public ServerEntropyWS2007HttpBinding(SecurityMode securityMode) : base(securityMode)
            {
            }

            protected override SecurityBindingElement CreateMessageSecurity()
            {
                // Use server entropy to match SDK
                var o = base.CreateMessageSecurity();
                o.KeyEntropyMode = SecurityKeyEntropyMode.ServerEntropy;
                return o;
            }
        }

        private ChannelFactory<IOrganizationService> _channelFactory;
        private readonly object _lifecycleLock = new object();
        private int _disposed;
        private readonly string _url;
        private readonly string _issuerEndpoint;
        private readonly Binding _binding;
        private readonly EndpointAddress _endpointAddress;

        /// <summary>
        /// Gets the ChannelFactory for this client
        /// </summary>
        public ChannelFactory<IOrganizationService> ChannelFactory
        {
            get
            {
                lock (_lifecycleLock)
                {
                    ObjectDisposedException.ThrowIf(_disposed != 0, this);
                    if (_channelFactory == null)
                    {
                        _channelFactory = CreateChannelFactory();
                    }
                    return _channelFactory;
                }
            }
        }

        /// <summary>
        /// Creates a new <see cref="ClaimsBasedAuthClient"/>
        /// </summary>
        /// <param name="url">The URL of the organization service</param>
        /// <param name="issuerEndpoint">The URL of the STS endpoint</param>
        public ClaimsBasedAuthClient(string url, string issuerEndpoint)
            : this(url, issuerEndpoint, TimeSpan.FromMinutes(2))
        {
        }

        /// <summary>為單次 On-Premises client 建立具明確傳輸期限的 Federation binding。</summary>
        /// <param name="url">已核准的 Organization.svc URL。</param>
        /// <param name="issuerEndpoint">由受信任 WSDL 中繼資料取得的 STS metadata endpoint。</param>
        /// <param name="timeout">所有建立、傳送、接收與關閉階段的上限。</param>
        public ClaimsBasedAuthClient(string url, string issuerEndpoint, TimeSpan timeout)
        {
            if (string.IsNullOrWhiteSpace(url))
                throw new ArgumentNullException(nameof(url));

            if (string.IsNullOrWhiteSpace(issuerEndpoint))
                throw new ArgumentNullException(nameof(issuerEndpoint));
            if (timeout <= TimeSpan.Zero || timeout > TimeSpan.FromMinutes(10))
                throw new ArgumentOutOfRangeException(nameof(timeout), "Federation timeout must be between zero and ten minutes.");

            _url = url;
            _issuerEndpoint = issuerEndpoint;

            try
            {
                // Create the binding first
                _binding = CreateFederatedBinding(issuerEndpoint, timeout);

                if (_binding == null)
                    throw new InvalidOperationException("Failed to create binding");

                // Create the endpoint address
                _endpointAddress = CreateEndpointAddress(url);

                if (_endpointAddress == null)
                    throw new InvalidOperationException("Failed to create endpoint address");

                // Don't create ChannelFactory in constructor - defer until first access
                // This avoids ExecutionEngineException during object construction
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    $"Failed to initialize ClaimsBasedAuthClient for URL '{url}' with issuer '{issuerEndpoint}'. " +
                    "This may be caused by invalid binding configuration or WS-Trust setup issues.", ex);
            }
        }

        private ChannelFactory<IOrganizationService> CreateChannelFactory()
        {
            ChannelFactory<IOrganizationService> factory = null;

            try
            {
                // Create the ChannelFactory with pre-validated binding and endpoint
                factory = new ChannelFactory<IOrganizationService>(_binding, _endpointAddress);

                if (factory == null)
                    throw new InvalidOperationException("ChannelFactory creation returned null");

                if (factory.Endpoint == null)
                    throw new InvalidOperationException("ChannelFactory endpoint is null");

                // Don't open the factory yet - let the caller configure credentials first
                return factory;
            }
            catch (Exception ex)
            {
                // Clean up on failure
                if (factory != null)
                {
                    try
                    {
                        factory.Abort();
                    }
                    catch
                    {
                        // Ignore cleanup errors
                    }
                }

                throw new InvalidOperationException(
                    $"Failed to create ChannelFactory for URL '{_url}' with issuer '{_issuerEndpoint}'. " +
                    "This may indicate a WS-Trust or WCF configuration problem.", ex);
            }
        }

        private static EndpointAddress CreateEndpointAddress(string url)
        {
            try
            {
                return new EndpointAddress(url);
            }
            catch (Exception ex)
            {
                throw new ArgumentException($"Invalid endpoint URL: {url}", nameof(url), ex);
            }
        }

        private static Binding CreateFederatedBinding(string issuerEndpoint, TimeSpan timeout)
        {
            try
            {
                // Ref: https://devblogs.microsoft.com/dotnet/wsfederationhttpbinding-in-net-standard-wcf/

                // First, create the inner binding for communicating with the token issuer.
                // The security settings will be specific to the STS and should mirror what
                // would have been in an app.config in a .NET Framework scenario.
                var issuerBinding = new ServerEntropyWS2007HttpBinding(SecurityMode.TransportWithMessageCredential);
                issuerBinding.Security.Message.ClientCredentialType = MessageCredentialType.UserName;
                issuerBinding.Security.Message.EstablishSecurityContext = false;
                issuerBinding.OpenTimeout = timeout;
                issuerBinding.CloseTimeout = timeout;
                issuerBinding.SendTimeout = timeout;
                issuerBinding.ReceiveTimeout = timeout;

                // Next, create the token issuer's endpoint address
                var endpointAddress = new EndpointAddress(issuerEndpoint);

                // Finally, create the WSTrustTokenParameters
                var tokenParameters = WSTrustTokenParameters.CreateWS2007FederationTokenParameters(issuerBinding, endpointAddress);

                // Create the WSFederationHttpBinding
                var binding = new WSFederationHttpBinding(tokenParameters);

                binding.OpenTimeout = timeout;
                binding.CloseTimeout = timeout;
                binding.SendTimeout = timeout;
                binding.ReceiveTimeout = timeout;

                // Turn off security context - MSCRM doesn't understand it
                binding.Security.Message.EstablishSecurityContext = false;

                // Increase maximum allowed sizes to allow receiving large messages
                binding.MaxReceivedMessageSize = Int32.MaxValue;
                binding.MaxBufferPoolSize = Int32.MaxValue;
                binding.ReaderQuotas.MaxStringContentLength = Int32.MaxValue;
                binding.ReaderQuotas.MaxArrayLength = Int32.MaxValue;
                binding.ReaderQuotas.MaxBytesPerRead = Int32.MaxValue;
                binding.ReaderQuotas.MaxNameTableCharCount = Int32.MaxValue;

                return binding;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    $"Failed to create federated binding for issuer endpoint '{issuerEndpoint}'. " +
                    "Verify that the endpoint URL is valid and the WS-Trust configuration is correct.", ex);
            }
        }

        /// <summary>
        /// 釋放本型別延遲建立且唯一擁有的通道工廠。以鎖定序列化惰性建立與 Dispose，避免
        /// factory 在清理完成後才被另一執行緒建立。正常關閉使用 binding 的有限期限，關閉失敗
        /// 或逾時時 Abort；重複呼叫安全且不等待 GC。
        /// </summary>
        public void Dispose()
        {
            ChannelFactory<IOrganizationService> factory;
            lock (_lifecycleLock)
            {
                if (_disposed != 0)
                    return;

                _disposed = 1;
                factory = _channelFactory;
                _channelFactory = null;
            }

            if (factory == null)
                return;

            try
            {
                if (factory.State == CommunicationState.Faulted)
                    factory.Abort();
                else
                    factory.Close(factory.Endpoint.Binding.CloseTimeout);
            }
            catch
            {
                try { factory.Abort(); }
                catch { }
            }
        }
    }
}
