/*
檔案整體說明
目的與定位：G5-4 限制 /health/ready 只能由部署設定列出的直接連線位址呼叫，保護就緒四探針的有界工作槽。
主要功能與流程：啟動載入少量正式 IPv4 或 IPv6 位址，統一 IPv4 映射格式，只比對伺服器取得的 RemoteIpAddress。
承接不尋常、未設定或外部轉送要求時不根據 HTTP client header 重新判定。/health/live 不使用本政策。
使用邊界與維護：主機擁有一次啟動快照，沒有用戶識別、請求快取、計時器、連線或額外工作。外部監控新增位址
必須按核定站台設定明確配置，不能用通配、DNS 或來源網段放大。未核定的來源沒有可取得的探針細節。
對本地部署工具保留核定 loopback 位址。合成測試驗失效清單、轉送標頭與各類位址行為；實際監控仍需受權取證。
*/
using System.Net;
using System.Net.Sockets;

namespace SpeechMessageProducts.GoodShepherd2.Web.LaneB;

/// <summary>Host 啟動後的有界位址集合，只辨識當次直接 TCP peer。</summary>
internal sealed class ReadySourcePolicy
{
    private const int MaximumSources = 16;
    private readonly HashSet<IPAddress> sources;

    /// <summary>讀取固定部署欄位，拒絕空白、網段、未指定及重複配置，不接受 hostname 或任意格式的 IPv4。</summary>
    internal ReadySourcePolicy(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        sources = new HashSet<IPAddress>();
        foreach (var entry in configuration.GetSection("ReadyMonitoring:AllowedSources").GetChildren())
        {
            var value = entry.Value;
            if (value is not { Length: > 0 and <= 45 } || value.Contains('%', StringComparison.Ordinal) ||
                value.AsSpan().Trim().Length != value.Length || !IPAddress.TryParse(value, out var parsed) ||
                parsed.AddressFamily == AddressFamily.InterNetwork && parsed.ToString() != value ||
                parsed.Equals(IPAddress.IPv6Any) || Normalize(parsed).Equals(IPAddress.Any) ||
                sources.Count == MaximumSources || !sources.Add(Normalize(parsed)))
                throw new InvalidOperationException("就緒監控來源設定無效。");
        }
    }

    /// <summary>只接受連線地址，可辨識 IIS 與 Kestrel 的 IPv4 mapped 表示；空位址拒絕。</summary>
    internal bool Allows(IPAddress? address) => address is not null && sources.Contains(Normalize(address));

    /// <summary>將同一直接 IPv4 連線的兩種 AddressFamily 表示統一成單一來源。</summary>
    private static IPAddress Normalize(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
}
