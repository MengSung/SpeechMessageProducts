/*
檔案整體說明
目的與定位：宣告買受人偏好 SQL 持久化邊界及 HMAC 金鑰來源，讓核心服務依賴契約而非資料庫或秘密管理器實作。
主要功能與流程：服務先完成平台查詢，再以已驗證賣方及伺服器導出的 reference 派生固定 32-byte HMAC-SHA256 BuyerKey；Store 僅接收賣方 ID 和已組成的不可變偏好，使用短連線寫入。Key provider 借出具足夠熵的秘密 key，由秘密管理組件唯一管理。
使用邊界與維護：reference 僅定位，API 不得將 caller 提交的 reference 當身份或授權來源；Store 的 SellerId 也必須由可信服務提供。不得用純 hash 或內建預設 key 替代 HMAC key。介面不持有連線、Session 或 key，也不提供其生命週期；實作者需使每次 I/O 有界並在取消/故障時釋放資源。以隔離、金鑰長度及 SQL 排空測試驗證。
*/
using SpeechMessage.Invoicing.Models;

namespace SpeechMessage.Invoicing.Abstractions;

/// <summary>買受人偏好的持久化邊界；實作不得跨賣方重用或發布部分寫入。</summary>
public interface IBuyerPreferenceStore
{
    /// <summary>依服務導出的賣方隔離 HMAC 鍵讀取偏好；缺列時回傳空值。</summary>
    /// <param name="sellerId">來自已驗證賣方範圍的穩定 ID。</param>
    /// <param name="buyerKey">服務以 HMAC-SHA256 派生的 32-byte opaque 定位鍵。</param>
    /// <param name="cancellationToken">取消單次短 SQL 操作並釋放其連線及讀取器。</param>
    Task<BuyerPreference?> FindAsync(Guid sellerId, ReadOnlyMemory<byte> buyerKey,
        CancellationToken cancellationToken);

    /// <summary>以賣方與服務導出的 32-byte HMAC BuyerKey 原子儲存偏好。</summary>
    /// <param name="sellerId">來自已驗證賣方範圍的穩定 ID。</param>
    /// <param name="preference">包含同一賣方、遮罩外的持久欄位及平台核驗狀態。</param>
    /// <param name="cancellationToken">取消單次短 SQL 操作；實作仍須確定性釋放連線與交易。</param>
    Task SaveAsync(Guid sellerId, BuyerPreference preference, CancellationToken cancellationToken);
}

/// <summary>由受控秘密來源提供 HMAC-SHA256 金鑰，不可自行產生或回退至預設值。</summary>
public interface IBuyerPreferenceKeyProvider
{
    /// <summary>借出至少 32 bytes 的 HMAC key；消費者不得記錄或延長其生命週期。</summary>
    /// <returns>由唯一秘密管理 owner 提供的 key memory，缺少設定時必須 fail closed。</returns>
    ReadOnlyMemory<byte> GetKey();
}
