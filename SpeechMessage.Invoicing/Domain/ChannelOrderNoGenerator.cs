/*
檔案整體說明
目的與定位：依伺服器已驗證的產品代碼與發票主鍵，產生電子發票的穩定通道訂單編號。
主要功能與流程：確認代碼屬已核定的 GS、GB、GG，及發票主鍵非空，再將 GUID 以不含分隔符格式接在代碼後。結果長度固定，重試由資料庫原意圖取回。
使用邊界與維護：產品代碼與 ID 只能由伺服器授權流程提供，使用者名稱或外部票號不得代入。這個純函式無資料存取、保存或資源；唯一約束與跨賣方原資料回讀由 SQL 另行保證。
*/
namespace SpeechMessage.Invoicing.Domain;

/// <summary>將伺服器建立的發票 ID 折成通道穩定且符合字元限制的識別。</summary>
public static class ChannelOrderNoGenerator
{
    /// <summary>使用既有核定產品代碼與不可變發票 ID 產生唯一訂單識別。</summary>
    /// <param name="product">由已驗證賣方提供的 GS、GB 或 GG。</param>
    /// <param name="invoiceId">在尚未建立業務來源意圖時由伺服器產生，已持久化後永不更換。</param>
    /// <returns>長度固定為 34 的英數字識別。</returns>
    public static string Create(string product, Guid invoiceId)
    {
        if (product is not ("GS" or "GB" or "GG"))
        {
            throw new ArgumentException("The invoicing product code is not supported.", nameof(product));
        }

        if (invoiceId == Guid.Empty)
        {
            throw new ArgumentException("A stable invoice identity is required.", nameof(invoiceId));
        }

        return product + invoiceId.ToString("N");
    }
}
