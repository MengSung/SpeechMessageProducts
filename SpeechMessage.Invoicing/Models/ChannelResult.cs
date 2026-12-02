/*
檔案整體說明
目的與定位：界定開立、作廢、折讓等送件及權威查詢的共用通道結果，讓各種平台適配層由同一條分類規則消費。
主要功能與流程：通道回傳待核對的分類、回執關聯、已核驗信任與開立／存證欄位。查詢另外區分「權威確認不存在」及「無法確認」，只有前者允許以原操作身分重送。
使用邊界與維護：欄位只能由通道實作建立，不接受終端使用者指定。返回前由通道剔除秘密與完整個資，核心再依已知代碼及關聯判定。這些類別只承載單次結果，無資源、快取或 I/O；不得把回應封包或信任秘密附在結果上。
*/
namespace SpeechMessage.Invoicing.Models;

/// <summary>通道對單次送件或權威查詢的證據快照，尚待核心依結果契約分類。</summary>
/// <param name="Outcome">依通道證據聲稱的候選方向。</param>
/// <param name="ChannelOrderNo">回執中關聯到原業務意圖的通道訂單編號。</param>
/// <param name="OperationKey">回執中關聯到本次操作的冪等鍵。</param>
/// <param name="Verified">通道已依可信規格驗證完整性與帳戶關聯。</param>
/// <param name="Status">保留原回應狀態，限無秘密的值。</param>
/// <param name="Code">通道公開的機器可讀結果代碼。</param>
/// <param name="SafeMessage">保留可記錄的通道說明，已剔除秘密及完整個資。</param>
/// <param name="InvoiceNumber">有開立證明時的發票號碼。</param>
/// <param name="RandomCode">通道確認的發票隨機碼。</param>
/// <param name="IssuedAtUtc">權威回報的開立時間。</param>
/// <param name="DepositedAtUtc">權威回報的存證時間。</param>
public sealed record ChannelResult(
    OutcomeKind Outcome,
    string? ChannelOrderNo = null,
    string? OperationKey = null,
    bool Verified = false,
    string? Status = null,
    string? Code = null,
    string? SafeMessage = null,
    string? InvoiceNumber = null,
    string? RandomCode = null,
    DateTimeOffset? IssuedAtUtc = null,
    DateTimeOffset? DepositedAtUtc = null)
{
    /// <summary>診斷不會間接展開回執內容或發票識別。</summary>
    public override string ToString() => nameof(ChannelResult);
}

/// <summary>本通道已按官方依據實作的能力，用於決定是否允許查詢與派送特定工作。</summary>
/// <param name="CanQueryByOrderNumber">是否具備使用原通道訂單編號做權威查詢的能力。</param>
/// <param name="SupportsAllowance">是否支援折讓及作廢折讓。</param>
/// <param name="SupportsCancelReissue">是否支援註銷後保留原號與開立日期重傳。</param>
public sealed record ChannelCapabilities(bool CanQueryByOrderNumber, bool SupportsAllowance, bool SupportsCancelReissue);

/// <summary>權威查詢的證據類型。連線失敗、未受理及回應不可驗證均屬無法確認。</summary>
public enum LookupKind
{
    /// <summary>尚未查清楚，不能重送。</summary>
    Unknown = 0,
    /// <summary>找到原操作，另外返回它的可驗證結果。</summary>
    Found = 1,
    /// <summary>通道能權威證明原操作不存在，仍要核對原關聯。</summary>
    NotFound = 2
}

/// <summary>原通道訂單的查詢快照。不存在須有已核驗且關聯相符的回應證據。</summary>
/// <param name="Kind">本次查詢的權威性分類。</param>
/// <param name="Evidence">通道提供的待核對證據。</param>
public sealed record ChannelLookup(LookupKind Kind, ChannelResult Evidence);

/// <summary>以原始訂單搭配持久化操作身分封裝當次送件，跨重試由儲存層保護其識別。</summary>
/// <param name="OperationId">原始操作的資料庫識別。</param>
/// <param name="OperationKey">經伺服器計算且一經寫入不得變更的操作冪等鍵。</param>
/// <param name="Kind">原操作的種類。</param>
/// <param name="Invoice">由此次驗證賣方範圍內讀取的發票。</param>
/// <param name="AllowanceId">折讓工作所對應的同賣方折讓單識別。</param>
public sealed record ChannelOperation(
    Guid OperationId,
    string OperationKey,
    OperationKind Kind,
    InvoiceSnapshot Invoice,
    Guid? AllowanceId = null)
{
    /// <summary>避免自動記錄操作冪等鍵及發票內容。</summary>
    public override string ToString() => nameof(ChannelOperation);
}
