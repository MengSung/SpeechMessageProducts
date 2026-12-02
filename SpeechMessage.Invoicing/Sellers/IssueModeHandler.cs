/*
檔案整體說明
目的與定位：共用電子發票傳輸前的賣方模式及環境判斷，讓設定與放行理由一致。
主要功能與流程：先以賣方型態判斷財政部尚未核定的租戶代傳，再檢查模式、環境及傳輸開關。
使用邊界與維護：提供保守的前置判定，呼叫端仍須由權威儲存核對賣方範圍、版次與操作授權。
不建立意圖、不回讀資料、不保留賣方設定或持有資源。開立及外部登錄的交易由核心服務負責。
*/
using SpeechMessage.Invoicing.Models;

namespace SpeechMessage.Invoicing.Sellers;

/// <summary>使用可信賣方快照判斷當次是否具備測試環境傳輸資格。</summary>
public static class IssueModeHandler
{
    /// <summary>取得不可傳輸的固定原因，避免將賣方內容或秘密寫進錯誤診斷。</summary>
    /// <param name="profile">持久化賣方設定。外部傳入的身分不可建立此判斷依據。</param>
    /// <returns>可進入後續授權檢查時為空。其他情況回傳只含固定文字的理由。</returns>
    public static string? TransmissionBlockReason(SellerProfile profile)
    {
        if (profile.Scope.Kind == SellerKind.Tenant)
        {
            return "租戶賣方傳輸待財政部答覆。";
        }

        return profile.Scope.Kind == SellerKind.Platform && profile.Environment == InvoicingEnvironment.Test
            && profile.Mode == IssueMode.Managed && profile.TransmissionEnabled
            ? null
            : "賣方尚未啟用測試環境傳輸。";
    }
}
