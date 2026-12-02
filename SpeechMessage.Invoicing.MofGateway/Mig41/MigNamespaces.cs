/*
 * 檔案整體說明
 * 目的與定位：保存已核准的 MIG 4.1 各訊息命名空間，供產生器、驗證器與回訊讀取器共同使用。
 * 主要功能與流程：依封閉的訊息代號向部署設定取得 XML namespace，驗證必要代號，只以不可變快照
 * 交給適配層；單次讀取以已知訊息代號找命名空間與根元素。沒有任何官方值的推定或預設。
 * 使用邊界與維護：設定源自可信組合根，絕不能用回訊、呼叫端或買賣方欄位作為設定來源。
 * 命名空間 URI 只當作 XML 名稱，不觸發網路讀取。缺值、未知訊息或無效 URI 使通道無法建立。
 * 快照純資料且只含有限的公開協定識別；沒有串流、連線、計時器或使用者資料。
 */
using System.Collections.Frozen;
using System.Xml.Linq;
using Microsoft.Extensions.Configuration;

namespace SpeechMessage.Invoicing.MofGateway.Mig41;

/// <summary>依工作包範圍持有固定訊息的命名空間快照，啟動前排除缺漏與未知的配置。</summary>
internal sealed class MigNamespaces
{
    private readonly FrozenDictionary<string, XNamespace> _values;

    /// <summary>只從固定訊息代號清單讀取快照，不保留可變的 IConfiguration 或外部回覆。</summary>
    internal MigNamespaces(IConfiguration settings, IEnumerable<string> requiredMessages)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var values = new Dictionary<string, XNamespace>(StringComparer.Ordinal);
        foreach (var message in requiredMessages)
        {
            _ = RootName(message);
            var configured = settings["Invoicing:Mig:Namespaces:" + message];
            if (string.IsNullOrWhiteSpace(configured) || configured.Any(char.IsWhiteSpace) ||
                !Uri.IsWellFormedUriString(configured, UriKind.Absolute) ||
                configured is "http://www.w3.org/XML/1998/namespace" or "http://www.w3.org/2000/xmlns/")
            {
                throw new InvalidOperationException("MIG 命名空間缺少經核對的設定：" + message);
            }

            values.Add(message, XNamespace.Get(configured));
        }

        _values = values.ToFrozenDictionary(StringComparer.Ordinal);
    }

    /// <summary>命名空間只由核對後的快照取得；缺少任何查詢代號均拒絕。</summary>
    internal XNamespace For(string message) => _values.TryGetValue(message, out var value)
        ? value
        : throw new InvalidOperationException("MIG 訊息缺少命名空間設定。");

    /// <summary>根元素與訊息代號的對照來自章節的訊息樹狀圖，部署不得以自訂根覆蓋。</summary>
    internal static string RootName(string message) => message switch
    {
        "F0401" => "Invoice",
        "F0501" => "CancelInvoice",
        "F0701" => "VoidInvoice",
        "G0401" => "Allowance",
        "G0501" => "CancelAllowance",
        "E0402" => "BranchTrackBlank",
        "E0501" => "InvoiceAssignNo",
        "E0504" => "Award",
        "ProcessResult" => "ProcessResult",
        "SummaryResult" => "SummaryResult",
        _ => throw new InvalidOperationException("此適配層沒有支援指定的 MIG 訊息代號。"),
    };
}
