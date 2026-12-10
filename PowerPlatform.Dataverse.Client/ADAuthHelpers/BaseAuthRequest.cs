/*
檔案整體說明
目的與定位：此檔屬 Dataverse On-Premises 的 Active Directory WS-Trust 管線，將衍生訊息本文送至同一 client 已解析的驗證端點。
主要功能與流程：先把本文加入借用 Authenticator 的驗證摘要，再建立 SOAP 1.2 訊息，依呼叫端期限送出一次 HTTP request；成功回應依固定 WS-Trust 元素反序列化，HTTP SOAP Fault 轉成既有協定例外。
使用邊界與維護：認證摘要由呼叫端擁有，本檔不保存使用者、秘密或跨組織狀態。每次 Execute 唯一擁有 request、Message、response、串流與 XML reader，離開時依內至外 Dispose，最後 Abort request，避免故障與畸形回應保留連線。舊 overload 保留兩分鐘期限。
失敗處理與驗證：無 HTTP response 的 WebException 原樣向上傳遞，XML／SOAP 拒絕維持協定故障，只有呼叫端判定可重試的傳輸錯誤才可重新探索。離線 loopback 測試注入 TCP RST 與 HTTP 500 畸形 XML，確認錯誤分類與清理，實機認證須另以核定組織讀回驗證。
*/
using System;
using System.Collections.Generic;
using System.Net;
using System.Security.Cryptography;
using System.ServiceModel;
using System.ServiceModel.Channels;
using System.Text;
using System.Xml;

namespace PowerPlatform.Dataverse.Client.ADAuthHelpers
{
    /// <summary>借用單一驗證摘要送出一次 WS-Trust 訊息，確定性釋放所有本次傳輸資源。</summary>
    abstract class BaseAuthRequest : BodyWriter
    {
        /// <summary>建立可緩衝的 SOAP 本文，由 Execute 管理訊息及傳輸生命週期。</summary>
        protected BaseAuthRequest() : base(isBuffered: true)
        {
        }

        /// <summary>由衍生型別提供固定 WS-Trust action，不採用外部輸入。</summary>
        protected abstract string Action { get; }

        /// <summary>沿用既有兩分鐘傳輸期限，以借用驗證摘要送出一次訊息並釋放本次資源。</summary>
        /// <param name="url">目前 client 已解析的端點。</param>
        /// <param name="auth">由驗證流程擁有且不得跨身分共用的摘要。</param>
        /// <returns>通過 WS-Trust 解析的回應。</returns>
        public object Execute(string url, Authenticator auth)
        {
            return Execute(url, auth, TimeSpan.FromMinutes(2));
        }

        /// <summary>以同一 client 的期限送出一次 WS-Trust SOAP 訊息，不讓驗證階段繞過 SDK 傳輸上限。</summary>
        /// <param name="url">同一核准 On-Premises client 的服務 URL。</param>
        /// <param name="auth">僅由目前驗證流程持有的簽章狀態。</param>
        /// <param name="timeout">本次要求的正數期限，最大十分鐘。</param>
        /// <returns>反序列化的 WS-Trust 回應。</returns>
        public object Execute(string url, Authenticator auth, TimeSpan timeout)
        {
            if (timeout <= TimeSpan.Zero || timeout > TimeSpan.FromMinutes(10))
                throw new ArgumentOutOfRangeException(nameof(timeout), "WS-Trust timeout must be between zero and ten minutes.");
            // Add the request to the hash for later authentication
            var doc = new XmlDocument();
            using (var writer = doc.CreateNavigator().AppendChild())
            {
                using var bodyWriter = XmlDictionaryWriter.CreateDictionaryWriter(writer);
                WriteBodyContents(bodyWriter);
            }
            auth.AddToDigest(doc);

            // Create the SOAP message to send the request
            using var message = Message.CreateMessage(MessageVersion.Soap12WSAddressing10, Action, this);
            message.Headers.MessageId = new UniqueId(Guid.NewGuid());
            message.Headers.ReplyTo = new EndpointAddress("http://www.w3.org/2005/08/addressing/anonymous");
            message.Headers.To = new Uri(url);

            var req = WebRequest.CreateHttp(url);
            req.Method = "POST";
            req.ContentType = "application/soap+xml; charset=utf-8";
            req.Timeout = (int)Math.Clamp(timeout.TotalMilliseconds, 1, int.MaxValue);
            req.ReadWriteTimeout = req.Timeout;

            try
            {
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

                using (var resp = req.GetResponse())
                using (var respStream = resp.GetResponseStream())
                using (var reader = XmlReader.Create(respStream, new XmlReaderSettings()))
                using (var responseMessage = Message.CreateMessage(reader, 0x10000, MessageVersion.Soap12WSAddressing10))
                using (var bodyReader = responseMessage.GetReaderAtBodyContents())
                {
                    if (bodyReader.LocalName == "RequestSecurityTokenResponse")
                        return RequestSecurityTokenResponse.Read(bodyReader, auth, false);
                    if (bodyReader.LocalName == "RequestSecurityTokenResponseCollection")
                        return RequestSecurityTokenResponseCollection.Read(bodyReader, auth);
                    throw new NotSupportedException("Unexpected response element " + bodyReader.LocalName);
                }
            }
            catch (WebException ex)
            {
                // DNS、連線中斷與逾時沒有 HTTP response，保留原始傳輸故障及堆疊供上層分類。
                if (ex.Response == null)
                    throw;

                using (var response = ex.Response)
                using (var errorStream = response.GetResponseStream())
                using (var reader = XmlReader.Create(errorStream, new XmlReaderSettings()))
                using (var responseMessage = Message.CreateMessage(reader, 0x10000, MessageVersion.Soap12WSAddressing10))
                using (var bodyReader = responseMessage.GetReaderAtBodyContents())
                {
                    throw FaultReader.ReadFault(bodyReader, responseMessage.Headers.Action);
                }
            }
            finally
            {
                req.Abort();
            }
        }
    }
}
