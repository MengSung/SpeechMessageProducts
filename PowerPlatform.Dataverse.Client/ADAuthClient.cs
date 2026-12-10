/*
檔案整體說明
目的與定位：以 WS-Trust、Negotiate/SSPI 與 SOAP 實作 Dataverse On-Premises Active Directory 組織服務，對外實作 IOrganizationService。
主要流程：Authenticate 逐次交換安全權杖並僅在本 client 保存有效期內的 proof token；Execute 將 SDK 請求序列化為 SOAP、送至設定的 Organization.svc，並將成功回應或 SOAP Fault 還原為 SDK 型別。CallerId 與 SDK 版本只附加於本次訊息。
信任與資源邊界：端點、帳密及 UPN 由已驗證的部署連線設定提供，client 由單一 OnPremiseClient 租約持有，不得跨使用者或租戶重用。每個請求的期限同時限制讀寫；請求／回應、WCF Message、XML reader、HTTP response 與可 Dispose 的 NegotiateAuthentication context 均在該操作內確定性清理，權杖只保留於 client 的租約期間。
失敗與驗證：網路逾時、空 WebException.Response 與非 SOAP 傳輸錯誤保留原始例外；可讀 SOAP Fault 轉成 SDK fault。離線回歸只建立未送出的 loopback request，檢查連線與讀寫期限設定；程式碼的 response／XML／Message using 範圍提供確定性清理，不代表實機認證驗收。
*/
using PowerPlatform.Dataverse.Client.ADAuthHelpers;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using NSspi.Contexts;
#if NET7_0_OR_GREATER
using System.Buffers;
using System.Net.Security;
#else
#endif
using System;
using System.Net;
using System.Runtime.ExceptionServices;
using System.Runtime.Serialization;
using System.ServiceModel.Channels;
using System.Text;
using System.Xml;

namespace PowerPlatform.Dataverse.Client
{
    /// <summary>
    /// 以 WS-Trust 與 Windows Negotiate 認證呼叫單一 Dataverse 組織端點的內部 client。認證權杖
    /// 限於此 instance 的租約，所有 HTTP 與 SOAP 暫存資源由每次呼叫擁有並於返回或例外時釋放。
    /// </summary>
    class ADAuthClient : IOrganizationService
    {
        private readonly string _url;
        private readonly string _domain;
        private readonly string _username;
        private readonly string _password;
        private readonly string _upn;
        private DateTime _tokenExpires;
        private byte[] _proofToken;
        private SecurityContextToken _securityContextToken;

        /// <summary>
        /// Creates a new <see cref="ADAuthClient"/>
        /// </summary>
        /// <param name="url">The URL of the organization service</param>
        /// <param name="username">The username to authenticate as</param>
        /// <param name="password">The password to authenticate as</param>
        /// <param name="upn">The UPN the server process is running under</param>
        public ADAuthClient(string url, string username, string password, string upn)
        {
#if !NET7_0_OR_GREATER
            if (Environment.OSVersion.Platform == System.PlatformID.Unix)
                throw new PlatformNotSupportedException("Windows authentication is only available on Windows clients or when using .NET 7");
#endif

            _url = url;
            _upn = upn;
            Timeout = TimeSpan.FromSeconds(30);

            if (!String.IsNullOrEmpty(username))
            {
                // Split username into domain + username
                var domain = "";
                var parts = username.Split('\\');

                if (parts.Length == 2)
                {
                    domain = parts[0];
                    username = parts[1];
                }
                else if (parts.Length == 1)
                {
                    parts = username.Split('@');

                    if (parts.Length == 2)
                    {
                        domain = parts[1];
                        username = parts[0];
                    }
                }

                _domain = domain;
                _username = username;
                _password = password;
            }
        }

        /// <summary>
        /// Returns or sets the timeout for executing requests
        /// </summary>
        /// <remarks>此期限套用至 HTTP 連線及每次請求／回應本文讀寫；既有 30 秒預設維持不變。</remarks>
        public TimeSpan Timeout { get; set; }

        /// <summary>
        /// Returns or sets the SDK version that will be reported to the server
        /// </summary>
        public string SdkClientVersion { get; set; }

        /// <summary>
        /// Returns or sets the impersonated user ID
        /// </summary>
        public Guid CallerId { get; set; }

        /// <summary>
        /// 取得或更新此 client 專用的安全內容與 proof token。網路請求期限取自 Timeout，
        /// NegotiateAuthentication 由本次認證範圍擁有並在成功或失敗時釋放。
        /// </summary>
        private void Authenticate()
        {
            if (_tokenExpires > DateTime.UtcNow.AddSeconds(10))
                return;

#if NET7_0_OR_GREATER
            NetworkCredential cred;

            if (String.IsNullOrEmpty(_username))
                cred = CredentialCache.DefaultNetworkCredentials;
            else
                cred = new NetworkCredential(_username, _password, _domain);

            using var context = new NegotiateAuthentication(new NegotiateAuthenticationClientOptions
            {
                AllowedImpersonationLevel = System.Security.Principal.TokenImpersonationLevel.Identification,
                Credential = cred,
                RequiredProtectionLevel = ProtectionLevel.EncryptAndSign,
                TargetName = _upn
            });
            var token = context.GetOutgoingBlob(Array.Empty<byte>(), out var state);

            if (state != NegotiateAuthenticationStatusCode.ContinueNeeded)
            {
                if (state == NegotiateAuthenticationStatusCode.Unsupported && Environment.OSVersion.Platform == PlatformID.Unix)
                    throw new ApplicationException("Error authenticating with the server: " + state + ". Ensure you have the gss-ntlmssp package installed.");
                else
                    throw new ApplicationException("Error authenticating with the server: " + state);
            }
#else
            // Set up the SSPI context
            NSspi.Credentials.Credential cred;

            if (String.IsNullOrEmpty(_username))
                cred = new NSspi.Credentials.CurrentCredential(NSspi.PackageNames.Negotiate, NSspi.Credentials.CredentialUse.Outbound);
            else
                cred = new NSspi.Credentials.PasswordCredential(_domain, _username, _password, NSspi.PackageNames.Negotiate, NSspi.Credentials.CredentialUse.Outbound);

            var context = new ClientContext(cred, _upn, ContextAttrib.ReplayDetect | ContextAttrib.SequenceDetect | ContextAttrib.Confidentiality | ContextAttrib.InitIdentify);
            var state = context.Init(null, out var token);

            if (state != NSspi.SecurityStatus.ContinueNeeded)
                throw new ApplicationException("Error authenticating with the server: " + state);
#endif

            // Keep a hash of all the RSTs and RSTRs that have been sent so we can validate the authenticator
            // at the end.
            var auth = new Authenticator();

            var rst = new RequestSecurityToken(token);
            var resp = rst.Execute(_url, auth, Timeout);

            var finalResponse = resp as RequestSecurityTokenResponseCollection;

            // Keep exchanging tokens until we get a full RSTR
            while (finalResponse == null)
            {
                if (resp is RequestSecurityTokenResponse r)
                {
#if NET7_0_OR_GREATER
                    token = context.GetOutgoingBlob(r.BinaryExchange.Token, out state);

                    if (state != NegotiateAuthenticationStatusCode.Completed && state != NegotiateAuthenticationStatusCode.ContinueNeeded)
                        throw new ApplicationException("Error authenticating with the server: " + state);
#else
                    state = context.Init(r.BinaryExchange.Token, out token);

                    if (state != NSspi.SecurityStatus.OK && state != NSspi.SecurityStatus.ContinueNeeded)
                        throw new ApplicationException("Error authenticating with the server: " + state);
#endif

                    resp = new RequestSecurityTokenResponse(r.Context, token).Execute(_url, auth, Timeout);
                    finalResponse = resp as RequestSecurityTokenResponseCollection;
                }
            }

            var wrappedToken = finalResponse.Responses[0].RequestedProofToken.CipherValue;
            _tokenExpires = finalResponse.Responses[0].Lifetime.Expires;
            _securityContextToken = finalResponse.Responses[0].RequestedSecurityToken;

#if NET7_0_OR_GREATER
            if (state != NegotiateAuthenticationStatusCode.Completed)
                token = context.GetOutgoingBlob(finalResponse.Responses[0].BinaryExchange.Token, out state);

            if (state != NegotiateAuthenticationStatusCode.Completed)
                throw new ApplicationException("Error authenticating with the server: " + state);

            var unwrappedTokenWriter = new ArrayBufferWriter<byte>(wrappedToken.Length);
            state = context.Unwrap(wrappedToken, unwrappedTokenWriter, out _);

            if (state != NegotiateAuthenticationStatusCode.Completed)
                throw new ApplicationException("Error authenticating with the server: " + state);

            _proofToken = unwrappedTokenWriter.WrittenSpan.ToArray();
#else
            if (state != NSspi.SecurityStatus.OK)
                state = context.Init(finalResponse.Responses[0].BinaryExchange.Token, out _);

            if (state != NSspi.SecurityStatus.OK)
                throw new ApplicationException("Error authenticating with the server: " + state);

            _proofToken = context.Decrypt(wrappedToken, true);
#endif

            // Check the authenticator is valid
            auth.Validate(_proofToken, finalResponse.Responses[1].Authenticator.Token);
        }

        /// <inheritdoc/>
        public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities)
        {
            Execute(new AssociateRequest
            {
                Target = new EntityReference(entityName, entityId),
                Relationship = relationship,
                RelatedEntities = relatedEntities
            });
        }

        /// <inheritdoc/>
        public Guid Create(Entity entity)
        {
            var resp = (CreateResponse) Execute(new CreateRequest { Target = entity });
            return resp.id;
        }

        /// <inheritdoc/>
        public void Delete(string entityName, Guid id)
        {
            Execute(new DeleteRequest { Target = new EntityReference(entityName, id) });
        }

        /// <inheritdoc/>
        public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities)
        {
            Execute(new DisassociateRequest
            {
                Target = new EntityReference(entityName, entityId),
                Relationship = relationship,
                RelatedEntities = relatedEntities
            });
        }

        /// <summary>將一個 SDK 組織請求序列化為 SOAP，使用本 client 的驗證狀態送出，並解析回應或服務 Fault。</summary>
        /// <param name="request">本次呼叫提供的 SDK 請求，不會被本 client 保留供其他租約使用。</param>
        /// <returns>由 SOAP ExecuteResult 反序列化的 SDK 回應。</returns>
        /// <exception cref="WebException">HTTP 傳輸錯誤或期限到期時保留原始傳輸例外；回應為可讀 SOAP Fault 時轉換為 SDK fault。</exception>
        public OrganizationResponse Execute(OrganizationRequest request)
        {
            Authenticate();

            using var message = Message.CreateMessage(MessageVersion.Soap12WSAddressing10, "http://schemas.microsoft.com/xrm/2011/Contracts/Services/IOrganizationService/Execute", new ExecuteRequestWriter(request));
            message.Headers.MessageId = new UniqueId(Guid.NewGuid());
            message.Headers.ReplyTo = new System.ServiceModel.EndpointAddress("http://www.w3.org/2005/08/addressing/anonymous");
            message.Headers.To = new Uri(_url);
            message.Headers.Add(MessageHeader.CreateHeader("SdkClientVersion", Namespaces.Xrm2011Contracts, SdkClientVersion));
            message.Headers.Add(MessageHeader.CreateHeader("UserType", Namespaces.Xrm2011Contracts, "CrmUser"));
            message.Headers.Add(new SecurityHeader(_securityContextToken, _proofToken));

            if (CallerId != Guid.Empty)
                message.Headers.Add(MessageHeader.CreateHeader("CallerId", Namespaces.Xrm2011Contracts, CallerId));

            var req = WebRequest.CreateHttp(_url);
            req.Method = "POST";
            req.ContentType = "application/soap+xml; charset=utf-8";
            ConfigureRequestTimeout(req);

            using (var reqStream = req.GetRequestStream())
            using (var xmlTextWriter = XmlWriter.Create(reqStream, new XmlWriterSettings
            {
                OmitXmlDeclaration = true,
                Indent = false,
                Encoding = new UTF8Encoding(false),
                CloseOutput = true
            }))
            using (var xmlWriter = XmlDictionaryWriter.CreateDictionaryWriter(xmlTextWriter))
            {
                message.WriteMessage(xmlWriter);
                xmlWriter.WriteEndDocument();
                xmlWriter.Flush();
            }

            try
            {
                using (var resp = req.GetResponse())
                using (var respStream = resp.GetResponseStream())
                using (var reader = XmlReader.Create(respStream, new XmlReaderSettings()))
                using (var responseMessage = Message.CreateMessage(reader, 0x10000, MessageVersion.Soap12WSAddressing10))
                {
                    var action = responseMessage.Headers.Action;

                    using (var bodyReader = responseMessage.GetReaderAtBodyContents())
                    {
                        bodyReader.ReadStartElement("ExecuteResponse", Namespaces.Xrm2011Services);

                        var serializer = new DataContractSerializer(typeof(OrganizationResponse), "ExecuteResult", Namespaces.Xrm2011Services);
                        var response = (OrganizationResponse) serializer.ReadObject(bodyReader, true, new KnownTypesResolver());

                        bodyReader.ReadEndElement(); // ExecuteRepsonse

                        return response;
                    }
                }
            }
            catch (WebException ex)
            {
                return ReadWebExceptionResponse(ex);
            }
        }

        /// <summary>
        /// 僅在 HTTP 例外含有 SOAP response 時解析服務 Fault。DNS、TLS、連線中斷或逾時通常沒有
        /// response，此時以 ExceptionDispatchInfo 重拋原例外，避免把傳輸失敗改寫成解析錯誤。
        /// 此方法唯一擁有 WebResponse、串流、XML reader 與 WCF Message，離開時逐層釋放。
        /// </summary>
        /// <param name="exception">HTTP 請求產生的原始例外。</param>
        /// <returns>不會回傳一般成功回應；可辨識的 SOAP Fault 會轉成 SDK fault 並拋出。</returns>
        private static OrganizationResponse ReadWebExceptionResponse(WebException exception)
        {
            var response = exception.Response;
            if (response == null)
            {
                ExceptionDispatchInfo.Capture(exception).Throw();
                return null;
            }

            using (response)
            using (var errorStream = response.GetResponseStream())
            using (var reader = XmlReader.Create(errorStream, new XmlReaderSettings()))
            using (var responseMessage = Message.CreateMessage(reader, 0x10000, MessageVersion.Soap12WSAddressing10))
            {
                var responseAction = responseMessage.Headers.Action;

                using (var bodyReader = responseMessage.GetReaderAtBodyContents())
                {
                    if (bodyReader.LocalName == "Fault" && bodyReader.NamespaceURI == Namespaces.Soap)
                        throw FaultReader.ReadFault(bodyReader, responseAction);

                    ExceptionDispatchInfo.Capture(exception).Throw();
                    return null;
                }
            }
        }

        /// <summary>
        /// 將同一個 client 操作期限套用至 HTTP 連線及本文讀寫。HttpWebRequest.Timeout 不涵蓋
        /// 已連線後的串流讀寫，因此 ReadWriteTimeout 必須同步設定，避免慢速回應無界延長租約。
        /// </summary>
        /// <param name="request">僅供目前 Execute 呼叫使用的 HTTP request。</param>
        private void ConfigureRequestTimeout(HttpWebRequest request)
        {
            var timeoutMilliseconds = (int)Timeout.TotalMilliseconds;
            request.Timeout = timeoutMilliseconds;
            request.ReadWriteTimeout = timeoutMilliseconds;
        }

        /// <inheritdoc/>
        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet)
        {
            var resp = (RetrieveResponse) Execute(new RetrieveRequest { Target = new EntityReference(entityName, id), ColumnSet = columnSet });
            return resp.Entity;
        }

        /// <inheritdoc/>
        public EntityCollection RetrieveMultiple(QueryBase query)
        {
            var resp = (RetrieveMultipleResponse)Execute(new RetrieveMultipleRequest { Query = query });
            return resp.EntityCollection;
        }

        /// <inheritdoc/>
        public void Update(Entity entity)
        {
            Execute(new UpdateRequest { Target = entity });
        }

        private class ExecuteRequestWriter : BodyWriter
        {
            private readonly OrganizationRequest _request;

            public ExecuteRequestWriter(OrganizationRequest request) : base(isBuffered: true)
            {
                _request = request;
            }

            protected override void OnWriteBodyContents(XmlDictionaryWriter writer)
            {
                writer.WriteStartElement("Execute", Namespaces.Xrm2011Services);

                var serializer = new DataContractSerializer(typeof(OrganizationRequest), "request", Namespaces.Xrm2011Services);
                serializer.WriteObject(writer, _request, new KnownTypesResolver());

                writer.WriteEndElement(); // Execute
            }
        }
    }
}
