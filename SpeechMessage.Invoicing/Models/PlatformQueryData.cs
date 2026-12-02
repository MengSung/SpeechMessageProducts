/*
檔案整體說明
目的與定位：電子發票核心與查詢、對帳及中獎來源之間的中立資料契約；通道適配層負責官方格式映射。
主要功能與流程：查詢結果表達明確存在、不存在、輸入錯誤與待確認。中獎來源依期別產出每筆匹配鍵；對帳來源只供已驗證賣方的業務日及彙總核對。
使用邊界與維護：這些不可變資料不執行查詢，不保有 I/O 資源、秘密、載具或買方資料。個別發票識別仍屬賣方業務資料，不支援直接診斷輸出；服務在使用後依服務契約釋放來源並發布安全投影。資料映射與隔離取樣由離線測試驗證。
*/
namespace SpeechMessage.Invoicing.Models;

/// <summary>平台檢核輸入後能安全提供給核心的結論。</summary>
public enum PlatformVerification
{
    /// <summary>暫時無法確認，重試前保存為待確認。</summary>
    Unknown = 0,
    /// <summary>官方回覆明確存在。</summary>
    Exists = 1,
    /// <summary>官方回覆明確不存在。</summary>
    DoesNotExist = 2,
    /// <summary>平台回覆格式或輸入不符。</summary>
    InvalidInput = 3
}

/// <summary>平台查詢已完成驗證及去敏後的狀態。</summary>
/// <param name="Verification">根據已驗證回應判定的結果。</param>
/// <param name="Code">可在診斷記錄的公開結果代碼。</param>
/// <param name="Value">選填的條件或路由分類，應由適配層轉成無個資的代號。</param>
public sealed record PlatformQueryResult(PlatformVerification Verification, string? Code = null, string? Value = null);

/// <summary>供已驗證賣方比對用的一筆平台中獎清單資料。</summary>
/// <param name="YearMonth">官方用民國年及偶數月表示的期別。</param>
/// <param name="InvoiceNumber">比對本賣方發票的完整號碼。</param>
/// <param name="ListType">財政部 E0504 的 A、Y、Z 或 X 類型。</param>
public sealed record AwardListEntry(string YearMonth, string InvoiceNumber, char ListType)
{
    /// <summary>避免在離開賣方操作的診斷輸出發票號碼。</summary>
    public override string ToString() => nameof(AwardListEntry);
}

/// <summary>產品端收費來源帳冊輸出的最小對帳資料。</summary>
/// <param name="SourceKind">開立請求使用的伺服器持久來源類別。</param>
/// <param name="SourceId">未變更的業務事件識別。</param>
/// <param name="TotalAmount">該筆收費的應開立金額，為新臺幣整數元。</param>
public sealed record InvoiceSourceEntry(string SourceKind, string SourceId, decimal TotalAmount)
{
    /// <summary>不在通用字串化時透露可能具身份關聯的業務來源值。</summary>
    public override string ToString() => nameof(InvoiceSourceEntry);
}
