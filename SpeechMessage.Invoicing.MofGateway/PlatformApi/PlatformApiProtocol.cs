/*
 * 檔案整體說明
 * 目的與定位：以純資料操作重現電子發票營業人應用 API 1.8 的簽名與回覆關聯規則。
 * 主要功能與流程：格式化十進位時間欄位；以原始值組合 ASCII 排序的簽名材料；
 * 解析各 action 的版本、關聯與回覆碼，僅在回覆完整且關聯相符時採用平台結論。
 * 使用邊界與維護：外部 JSON 永遠視為不可信。輸出僅含封閉分類與已知公開代碼，
 * 不保留原文、查詢值、密鑰或單次運算結果。呼叫端先限制回覆長度並擁有輸入緩衝；
 * 此檔釋放解析文件、清除短生命金鑰位元組，無連線、計時器、快取或背景工作。
 */
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SpeechMessage.Invoicing.MofGateway.PlatformApi;

/// <summary>對應規格 1.8 貳之一、二、十三、十四的四種固定請求。</summary>
internal enum PlatformApiAction
{
    /// <summary>查詢買受人以共通性載具索取發票時提供的手機條碼。</summary>
    MobileBarcode,
    /// <summary>確認指定捐贈對象的捐贈碼是否存在。</summary>
    Donation,
    /// <summary>由統編查詢登記身分是否為營業人。</summary>
    BusinessType,
    /// <summary>查詢指定統編是否已設定電子發票接收方式。</summary>
    ReceiveRoute,
}

/// <summary>查詢結論；呼叫端僅可把 Negative 解釋為已確認否定。</summary>
public enum PlatformQueryStatus
{
    /// <summary>無法確認回覆完整性、關聯或結論；不能據此拒絕買受人。</summary>
    Unknown,
    /// <summary>平台以已關聯且完整的回覆確認存在或已設定。</summary>
    Positive,
    /// <summary>平台以已關聯且完整的回覆確認不存在或未設定。</summary>
    Negative,
    /// <summary>輸入不符本地必要條件，或平台以已知代碼拒絕該查詢值。</summary>
    InvalidInput,
    /// <summary>平台回報測試應用身分缺漏或不符，需要檢查部署設定。</summary>
    ConfigurationError,
}

/// <summary>可跨服務傳遞的最小結果，保留可公開的固定規格碼，不承載查詢輸入或回覆原文。</summary>
/// <param name="Status">該查詢動作的結論；對接收方式表示已設定或未設定。</param>
/// <param name="KnownCode">通過關聯驗證的規格 1.8 已知碼；解析或關聯失敗為空值。</param>
internal readonly record struct PlatformQueryResult(PlatformQueryStatus Status, string? KnownCode = null);

/// <summary>集中處理無 I/O 的協定規則，輸入僅在當次同步運算有效。</summary>
internal static class PlatformApiProtocol
{
    internal const string Version = "1.0";
    internal const int DefaultTimestampOffset = 60;

    /// <summary>依規格壹之七將目前時刻轉成 Unix 秒並加上 10 至 180 秒，不受伺服器文化或時區影響。</summary>
    internal static string Timestamp(DateTimeOffset now, int offset)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(offset, 10);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(offset, 180);
        return (now.ToUnixTimeSeconds() + offset).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>依規格壹之九，僅對指定欄位名按 ordinal 排序；先用原始值算 HMAC，之後才能套用表單編碼。</summary>
    internal static string Sign(IEnumerable<KeyValuePair<string, string>> fields, string apiKey)
    {
        var canonical = string.Join('&', fields.OrderBy(field => field.Key, StringComparer.Ordinal)
            .Select(field => $"{field.Key}={field.Value}"));
        Span<byte> digest = stackalloc byte[32];
        ComputeMac(apiKey, canonical, digest);
        return Convert.ToBase64String(digest);
    }

    /// <summary>驗證關聯與完整形狀後才採用已知回覆碼；解析故障交由借用的共用通知入口處理。</summary>
    /// <param name="json">由呼叫端限制大小的單次 UTF-8 回覆。</param>
    /// <param name="action">決定版本、驗證及結論欄位所採用的精確名稱。</param>
    /// <param name="correlation">本次送出的 TxID，或先持久化取出的序號。</param>
    /// <param name="apiKey">本次配置的簽名金鑰；不會進入輸出或解析紀錄。</param>
    /// <returns>有效結論或未知；只有已知且關聯相符的規格碼才會保留。</returns>
    internal static PlatformQueryResult Parse(
        ReadOnlyMemory<byte> json, PlatformApiAction action, string correlation, string apiKey)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions
        {
            MaxDepth = 8,
            AllowDuplicateProperties = false,
        });

        var root = document.RootElement;
        var signed = action is PlatformApiAction.BusinessType or PlatformApiAction.ReceiveRoute;
        if (root.ValueKind != JsonValueKind.Object ||
            ReadString(root, signed ? "version" : "v") != Version ||
            string.IsNullOrWhiteSpace(ReadString(root, "msg")) ||
            !(signed
                ? MatchesSerialHash(ReadString(root, "hashSerial"), correlation, apiKey)
                : string.Equals(ReadString(root, "TxID"), correlation, StringComparison.Ordinal)))
        {
            return new(PlatformQueryStatus.Unknown);
        }

        return ReadString(root, "code") switch
        {
            "200" => ParseSuccessfulReply(root, action),
            "611" => new(PlatformQueryStatus.InvalidInput, "611"),
            "903" => new(PlatformQueryStatus.InvalidInput, "903"),
            "997" => new(PlatformQueryStatus.ConfigurationError, "997"),
            "998" => new(PlatformQueryStatus.ConfigurationError, "998"),
            "500" => new(PlatformQueryStatus.Unknown, "500"),
            "900" => new(PlatformQueryStatus.Unknown, "900"),
            "951" => new(PlatformQueryStatus.Unknown, "951"),
            "999" => new(PlatformQueryStatus.Unknown, "999"),
            _ => new(PlatformQueryStatus.Unknown),
        };
    }

    /// <summary>各成功回覆欄位只接受大寫 Y 或 N；缺漏或其它字元不產生有效否定。</summary>
    private static PlatformQueryResult ParseSuccessfulReply(JsonElement root, PlatformApiAction action)
    {
        var fieldName = action switch
        {
            PlatformApiAction.BusinessType => "banUnitTpStatus",
            PlatformApiAction.ReceiveRoute => "recvRoutStatus",
            _ => "isExist",
        };

        return ReadString(root, fieldName) switch
        {
            "Y" => new(PlatformQueryStatus.Positive, "200"),
            "N" => new(PlatformQueryStatus.Negative, "200"),
            _ => new(PlatformQueryStatus.Unknown),
        };
    }

    /// <summary>精確比對欄位名稱及字串型別，禁止將數字或其他 JSON 型態自動轉成平台代碼。</summary>
    private static string? ReadString(JsonElement root, string key) =>
        root.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>只接受完整 SHA-256 摘要；固定時間比對防止回覆關聯檢查暴露差異位置。</summary>
    private static bool MatchesSerialHash(string? encoded, string serial, string apiKey)
    {
        Span<byte> actual = stackalloc byte[32];
        if (encoded?.Length != 44 || !Convert.TryFromBase64String(encoded, actual, out var count) ||
            count != actual.Length)
        {
            return false;
        }

        Span<byte> expected = stackalloc byte[32];
        ComputeMac(apiKey, serial, expected);
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    /// <summary>只在當次運算建立 UTF-8 金鑰位元組，完成或例外都清除；呼叫端仍擁有原始秘密。</summary>
    private static void ComputeMac(string apiKey, string text, Span<byte> destination)
    {
        var key = Encoding.UTF8.GetBytes(apiKey);
        try
        {
            HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(text), destination);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }
}
