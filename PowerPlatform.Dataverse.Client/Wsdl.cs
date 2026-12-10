/*
檔案整體說明
目的與定位：此檔屬 Dataverse On-Premises 連線探索層，定義 Organization.svc／STS WSDL 的純值模型與載入器，供 OnPremiseClient 決定驗證協定及端點。
主要功能與流程：舊 Load overload 保留相容呼叫；具期限 overload 對整條匯入鏈共用 Stopwatch、32 文件上限及去循環集合。每份文件建立獨立 HttpClient，以剩餘總期限限制 headers 與完整本文，緩衝上限 16 MiB；完成本文反序列化後關閉 response 與串流，再逐一列舉匯入。
使用邊界與維護：端點由 client 已核定連線組態及該端點 WSDL 提供。每次載入只保留自己的 URL 集合與純值定義，不保存認證或跨組織共用快取。CancellationTokenSource、HttpClient 與 handler 由單份 request 範圍唯一持有，取消後等待 GetAsync 完成才釋放，交出定義前關閉傳輸及期限資源，避免跨文件保留連線。
失敗處理與驗證：總期限涵蓋慢速 response 本文，逾時轉成 TimeoutException，其他 HTTP／TLS／XML 故障保留分類；超過文件上限立即拒絕。離線 loopback 測試驗滴流、成功、舊 overload 與超量匯入，不能取代核定測試組織的實際 metadata 讀回。
*/
using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Diagnostics;
using System.Threading;
using System.Text;
using System.Xml.Serialization;

namespace PowerPlatform.Dataverse.Client.Wsdl
{
    /// <summary>
    /// Classes for parsing WSDL documents.
    /// System.ServiceModel.Description.ServiceEndpoint is not currently available in .NET Core - hopefully this will
    /// be added in the future - https://github.com/dotnet/wcf/issues/4464 - so this implements the specific parts
    /// we require.
    /// </summary>
    class Namespaces
    {
        public const string wsdl = "http://schemas.xmlsoap.org/wsdl/";
        public const string wsam = "http://www.w3.org/2007/05/addressing/metadata";
        public const string wsx = "http://schemas.xmlsoap.org/ws/2004/09/mex";
        public const string wsap = "http://schemas.xmlsoap.org/ws/2004/08/addressing/policy";
        public const string msc = "http://schemas.microsoft.com/ws/2005/12/wsdl/contract";
        public const string msxrm = "http://schemas.microsoft.com/xrm/2011/Contracts/Services";
        public const string wsp = "http://schemas.xmlsoap.org/ws/2004/09/policy";
        public const string xsd = "http://www.w3.org/2001/XMLSchema";
        public const string soap = "http://schemas.xmlsoap.org/wsdl/soap/";
        public const string wsu = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd";
        public const string soap12 = "http://schemas.xmlsoap.org/wsdl/soap12/";
        public const string soapenc = "http://schemas.xmlsoap.org/soap/encoding/";
        public const string tns = "http://schemas.microsoft.com/xrm/2011/Contracts";
        public const string wsa10 = "http://www.w3.org/2005/08/addressing";
        public const string wsaw = "http://www.w3.org/2006/05/addressing/wsdl";
        public const string wsa = "http://schemas.xmlsoap.org/ws/2004/08/addressing";
        public const string sp = "http://docs.oasis-open.org/ws-sx/ws-securitypolicy/200702";
        public const string o = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd";
    }

    public static class WsdlLoader
    {
        public static IEnumerable<Definitions> Load(string url)
        {
            var loaded = new HashSet<string>();
            return Load(loaded, url);
        }

        /// <summary>
        /// 以單一總期限載入組織服務及其 WSDL 匯入，避免連線建立在 DNS、TLS 或匯入文件上無限等待。
        /// 每次 HTTP 請求使用剩餘期限，遞迴匯入沿用同一計時器；同一 URL 只載入一次，最多接受 32 份文件。
        /// 呼叫者持有並列舉回傳序列，列舉完成即釋放所有 HTTP response 與 stream。
        /// </summary>
        /// <param name="url">由已核准連線組態提供的單一 WSDL URL。</param>
        /// <param name="timeout">整個 WSDL 探索的總期限，必須大於零且不超過十分鐘。</param>
        /// <returns>完整列舉後的 WSDL 定義；期限、匯入循環以外的重複、文件超量或網路錯誤會直接失敗。</returns>
        public static IEnumerable<Definitions> Load(string url, TimeSpan timeout)
        {
            if (string.IsNullOrWhiteSpace(url)) throw new ArgumentException("WSDL URL is required.", nameof(url));
            if (timeout <= TimeSpan.Zero || timeout > TimeSpan.FromMinutes(10))
                throw new ArgumentOutOfRangeException(nameof(timeout), "WSDL timeout must be between zero and ten minutes.");

            var loaded = new HashSet<string>(StringComparer.Ordinal);
            var stopwatch = Stopwatch.StartNew();
            return Load(loaded, url, timeout, stopwatch);
        }

        private static IEnumerable<Definitions> Load(HashSet<string> loaded, string url, TimeSpan timeout,
            Stopwatch stopwatch)
        {
            if (!loaded.Add(url)) yield break;
            if (loaded.Count > 32) throw new InvalidDataException("WSDL import limit exceeded.");

            var remaining = timeout - stopwatch.Elapsed;
            if (remaining <= TimeSpan.Zero) throw new TimeoutException("WSDL discovery deadline exceeded.");

            Definitions wsdl;
            // HttpWebRequest.Abort 在 response 已交出後不能可靠中斷 .NET 的同步本文讀取。
            // 使用有界緩衝的 HttpClient response content，讓同一 token 涵蓋 headers 與整個本文。
            using (var deadline = new CancellationTokenSource(remaining))
            using (var client = new HttpClient
            {
                Timeout = System.Threading.Timeout.InfiniteTimeSpan,
                MaxResponseContentBufferSize = 16 * 1024 * 1024
            })
            {
                try
                {
                    using var response = client.GetAsync(url, HttpCompletionOption.ResponseContentRead,
                        deadline.Token).GetAwaiter().GetResult();
                    response.EnsureSuccessStatusCode();
                    using var stream = response.Content.ReadAsStream();
                    var serializer = new XmlSerializer(typeof(Definitions));
                    wsdl = (Definitions)serializer.Deserialize(stream);
                    if (deadline.IsCancellationRequested || stopwatch.Elapsed >= timeout)
                        throw new TimeoutException("WSDL discovery deadline exceeded.");
                }
                catch (OperationCanceledException failure) when (deadline.IsCancellationRequested)
                {
                    throw new TimeoutException("WSDL discovery deadline exceeded.", failure);
                }
            }

            yield return wsdl;

            if (wsdl.Imports != null)
            {
                foreach (var import in wsdl.Imports)
                {
                    foreach (var child in Load(loaded, import.Location, timeout, stopwatch))
                        yield return child;
                }
            }
        }

        private static IEnumerable<Definitions> Load(HashSet<string> loaded, string url)
        {
            if (!loaded.Add(url))
                yield break;

            var req = WebRequest.CreateHttp(url);
            using (var resp = req.GetResponse())
            using (var stream = resp.GetResponseStream())
            {
                var serializer = new XmlSerializer(typeof(Definitions));
                var wsdl = (Definitions)serializer.Deserialize(stream);

                yield return wsdl;

                if (wsdl.Imports != null)
                {
                    foreach (var import in wsdl.Imports)
                    {
                        foreach (var child in Load(loaded, import.Location))
                            yield return child;
                    }
                }
            }
        }
    }

    [XmlRoot("definitions", Namespace = Namespaces.wsdl)]
    public class Definitions
    {
        [XmlElement("import", Namespace = Namespaces.wsdl)]
        public Import[] Imports { get; set; }

        [XmlElement("Policy", Namespace = Namespaces.wsp)]
        public Policy[] Policies { get; set; }

        [XmlElement("binding", Namespace = Namespaces.wsdl)]
        public Binding[] Bindings { get; set; }

        [XmlElement("service", Namespace = Namespaces.wsdl)]
        public Service[] Services { get; set; }
    }

    public class Import
    {
        [XmlAttribute("location")]
        public string Location { get; set; }
    }

    public class PolicyItem
    {
    }

    public class MultiPolicy : PolicyItem
    {
        [XmlElement("ExactlyOne", Namespace = Namespaces.wsp, Type = typeof(ExactlyOne))]
        [XmlElement("All", Namespace = Namespaces.wsp, Type = typeof(All))]
        [XmlElement("EndorsingSupportingTokens", Namespace = Namespaces.sp, Type = typeof(EndorsingSupportingTokens))]
        [XmlElement("IssuedToken", Namespace = Namespaces.sp, Type = typeof(IssuedToken))]
        [XmlElement("SignedEncryptedSupportingTokens", Namespace = Namespaces.sp, Type = typeof(SignedEncryptedSupportingTokens))]
        [XmlElement("UsernameToken", Namespace = Namespaces.sp, Type = typeof(UsernameToken))]
        [XmlElement("Trust13", Namespace = Namespaces.sp, Type = typeof(Trust13))]
        [XmlElement("AuthenticationPolicy", Namespace = Namespaces.msxrm, Type = typeof(AuthenticationPolicy))]
        public PolicyItem[] PolicyItems { get; set; }

        public T FindPolicyItem<T>() where T : PolicyItem
        {
            if (PolicyItems == null)
                return null;

            var match = PolicyItems.OfType<T>().FirstOrDefault();

            if (match != null)
                return match;

            return PolicyItems
                .OfType<MultiPolicy>()
                .Select(child => child.FindPolicyItem<T>())
                .Where(m => m != null)
                .FirstOrDefault();
        }
    }

    public class Policy : MultiPolicy
    {
        [XmlAttribute("Id", Namespace = Namespaces.wsu)]
        public string Id { get; set; }
    }

    public class ExactlyOne : MultiPolicy
    {
    }

    public class All : MultiPolicy
    {
    }

    public class EndorsingSupportingTokens : PolicyItem
    {
        [XmlElement("Policy", Namespace = Namespaces.wsp)]
        public Policy Policy { get; set; }
    }

    public class IssuedToken : PolicyItem
    {
        public Issuer Issuer { get; set; }
    }

    public class Issuer
    {
        [XmlElement("Metadata", Namespace = Namespaces.wsa10)]
        public AddressMetadata Metadata { get; set; }
    }

    public class AddressMetadata
    {
        [XmlElement("Metadata", Namespace = Namespaces.wsx)]
        public SoapMetadata Metadata { get; set; }
    }

    public class SoapMetadata
    {
        [XmlElement("MetadataSection", Namespace = Namespaces.wsx)]
        public MetadataSection MetadataSection { get; set; }
    }

    public class MetadataSection
    {
        [XmlElement("MetadataReference", Namespace = Namespaces.wsx)]
        public MetadataReference MetadataReference { get; set; }
    }

    public class MetadataReference
    {
        [XmlElement("Address", Namespace = Namespaces.wsa10)]
        public string Address { get; set; }
    }

    public class SignedEncryptedSupportingTokens : PolicyItem
    {
        [XmlElement("Policy", Namespace = Namespaces.wsp)]
        public Policy Policy { get; set; }
    }

    public class UsernameToken : PolicyItem
    {
    }

    public class Trust13 : PolicyItem
    {
    }

    public class AuthenticationPolicy : PolicyItem
    {
        [XmlElement("Authentication", Namespace = Namespaces.msxrm)]
        public AuthenticationType Authentication { get; set; }
    }

    public enum AuthenticationType
    {
        ActiveDirectory,
        Federation
    }

    public class Binding
    {
        [XmlAttribute("name")]
        public string Name { get; set; }

        [XmlElement("PolicyReference", Namespace = Namespaces.wsp)]
        public PolicyReference PolicyReference { get; set; }
    }

    public class PolicyReference
    {
        [XmlAttribute("URI")]
        public string Uri { get; set; }
    }

    public class Service
    {
        [XmlElement("port", Namespace = Namespaces.wsdl)]
        public Port[] Ports { get; set; }
    }

    public class Port
    {
        [XmlAttribute("binding")]
        public string Binding { get; set; }

        [XmlElement("address", Namespace = Namespaces.soap12)]
        public SoapAddress Address { get; set; }

        [XmlElement("EndpointReference", Namespace = Namespaces.wsa10)]
        public EndpointReference EndpointReference { get; set; }
    }

    public class SoapAddress
    {
        [XmlAttribute("location")]
        public string Location { get; set; }
    }

    public class EndpointReference
    {
        [XmlElement(Namespace = "http://schemas.xmlsoap.org/ws/2006/02/addressingidentity")]
        public Identity Identity { get; set; }
    }

    public class Identity
    {
        public string Upn { get; set; }

        public string Spn { get; set; }
    }
}
