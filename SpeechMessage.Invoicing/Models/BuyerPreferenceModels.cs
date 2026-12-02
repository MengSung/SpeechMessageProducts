/*
檔案整體說明
目的與定位：定義買受人偏好編輯輸入、已隔離的持久模型及平台驗證狀態，供電子發票共通服務消費。
主要功能與流程：輸入承載伺服器流程提供的 opaque 買方參照與單次載具、統編、信箱值；服務以賣方識別及該參照導出 HMAC BuyerKey，再輸出帶 Pending/Verified 狀態的持久模型。所有文字表示固定為型別名稱，不會序列化個資。
使用邊界與維護：opaque reference 僅供定位，不是授權依據，也不得由 HTTP/API 請求作為身份權威；SellerId 必須來自已驗證伺服器範圍。模型含可識別資料及買受人鍵，呼叫端不得寫入一般日誌或直接回傳。資料僅在一次服務呼叫與 SQL 持久化期間保留，輸出遮罩由 ToString 契約測試驗證。
*/
using System.Collections.Immutable;

namespace SpeechMessage.Invoicing.Models;

/// <summary>尚待平台核對的買受人偏好編輯資料；不代表 caller 或賣方授權。</summary>
/// <param name="Choice">買受人選擇的紙本、載具、捐贈或公司統編方式。</param>
/// <param name="CarrierCode">載具或捐贈碼的完整值，只供本次服務及受控持久化使用。</param>
/// <param name="TaxId">買受人統編；不得出現在記錄或一般 API 回覆。</param>
/// <param name="Email">買受人信箱；不得出現在記錄或一般 API 回覆。</param>
public sealed record BuyerPreferenceDraft(
    CarrierChoice Choice,
    string? CarrierCode,
    string? TaxId,
    string? Email)
{
    /// <summary>不展開完整買受人值或 opaque 定位參照。</summary>
    public override string ToString() => nameof(BuyerPreferenceDraft);
}

/// <summary>買受人平台核驗狀態；只有核驗結論明確存在時才標示 Verified。</summary>
public enum BuyerPreferenceVerificationState : byte
{
    /// <summary>平台不可用或回覆無法確定，送出發票前必須再次驗證。</summary>
    Pending = 0,
    /// <summary>所需平台查詢均回覆明確存在。</summary>
    Verified = 1
}

/// <summary>依賣方及伺服器參照導出 HMAC 鍵的不可變買受人偏好快照。</summary>
/// <param name="SellerId">由已驗證伺服器範圍提供的賣方識別。</param>
/// <param name="BuyerKey">HMAC-SHA256 輸出；用於 SQL 定位，不能逆推出原始參照。</param>
/// <param name="Choice">偏好的電子載具或紙本方式。</param>
/// <param name="CarrierCode">選填的完整載具／捐贈值，僅在 SQL 欄位保留。</param>
/// <param name="TaxId">選填的買受人統編。</param>
/// <param name="Email">選填的買受人信箱。</param>
/// <param name="VerificationState">已驗證或待送出前再驗證的狀態。</param>
/// <param name="UpdatedAtUtc">服務時鐘提供的更新時間。</param>
public sealed record BuyerPreference(
    Guid SellerId,
    ImmutableArray<byte> BuyerKey,
    CarrierChoice Choice,
    string? CarrierCode,
    string? TaxId,
    string? Email,
    BuyerPreferenceVerificationState VerificationState,
    DateTimeOffset UpdatedAtUtc)
{
    /// <summary>避免一般診斷或字串插值洩漏載具、統編、信箱或買受人鍵。</summary>
    public override string ToString() => nameof(BuyerPreference);
}

/// <summary>僅於財政部查詢明確判定資料不存在時由服務拒絕保存的安全業務例外。</summary>
public sealed class BuyerPreferenceRejectedException : InvalidOperationException
{
    /// <summary>使用固定訊息，不攜帶被拒絕的載具、統編、信箱或平台回覆原文。</summary>
    public BuyerPreferenceRejectedException() : base("The buyer preference was explicitly rejected by platform verification.")
    {
    }

    /// <summary>禁止例外字串表示間接帶出平台或買受人資料。</summary>
    public override string ToString() => nameof(BuyerPreferenceRejectedException);
}
