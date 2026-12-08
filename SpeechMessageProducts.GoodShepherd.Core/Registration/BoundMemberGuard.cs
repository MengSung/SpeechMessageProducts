/*
檔案整體說明
目的與定位：G1-7 會友邀請自動綁定前的純 Core 判斷，防止已綁定 Contact 被另一 LINE 主體靜默改綁。
主要功能與流程：呼叫端先以權威資料確認 Contact、教會及已驗 LINE 主體，再傳入目前儲存的 LINE userId。
本類僅在同一教會、當前主體格式有效且 Contact 未綁定時允許首次綁定；相同主體表示冪等既有綁定，
不同或格式異常的既有主體一律要求 F9 人工審核，範圍不符或輸入無效則拒絕。
使用邊界與維護：本類不讀取客戶端資料、不持有 SDK、個資快取、token 或背景資源，也不自行完成寫入。
回傳值不是授權憑證；D365 交易 owner 仍須在提交同時重驗邀請、Contact、教會、Channel 與版本。
離線測試驗證新綁、原主體重送、改綁、異教會及格式錯誤，正式資料變更由資料 owner 負責排空與對帳。
*/
using System;
using SpeechMessageProducts.GoodShepherd.Core.Invites;

namespace SpeechMessageProducts.GoodShepherd.Core.Registration;

/// <summary>一次性邀請對目前 Contact 綁定狀態的保守判定。</summary>
public enum BoundMemberDisposition
{
    /// <summary>目前主體可由已驗邀請首次綁定，實際寫入仍須同交易重驗。</summary>
    Bind,
    /// <summary>Contact 已綁定相同主體，表示同一綁定的冪等重送。</summary>
    AlreadyBound,
    /// <summary>Contact 已綁定不同或不可解析主體，必須交原 F9 審核。</summary>
    ManualReview,
    /// <summary>教會、Contact 或本次已驗主體不符，拒絕此邀請用途。</summary>
    Rejected
}

/// <summary>只決定邀請是否可能進入首次綁定，永不替代權威寫入或人工審核。</summary>
public static class BoundMemberGuard
{
    /// <summary>
    /// 比對已驗教會與 Contact 當前綁定。不同既有 LINE 主體走人工審核，不會被邀請碼直接覆寫。
    /// 空值代表尚未綁定；格式異常的舊值視為需人工釐清，不視為可自動綁定。
    /// </summary>
    /// <param name="scope">伺服器確認的邀請教會及原 Channel。</param>
    /// <param name="contactChurchId">同次權威讀回的 Contact 所屬 Account。</param>
    /// <param name="storedLineUserId">同次權威讀回的既有 LINE 主體，未綁定時為空。</param>
    /// <param name="verifiedLineUserId">本次已驗簽或已驗 LIFF 的 LINE 主體。</param>
    /// <returns>供交易 owner 選擇拒絕、冪等回覆、首次 CAS 或 F9 的純值結果。</returns>
    public static BoundMemberDisposition Evaluate(InviteScope scope, Guid contactChurchId,
        string? storedLineUserId, string? verifiedLineUserId)
    {
        if (scope.ChurchId == Guid.Empty || scope.ChannelId == Guid.Empty || contactChurchId != scope.ChurchId ||
            !IsLineUser(verifiedLineUserId))
            return BoundMemberDisposition.Rejected;

        if (string.IsNullOrEmpty(storedLineUserId))
            return BoundMemberDisposition.Bind;
        if (!IsLineUser(storedLineUserId))
            return BoundMemberDisposition.ManualReview;
        return string.Equals(storedLineUserId, verifiedLineUserId, StringComparison.Ordinal)
            ? BoundMemberDisposition.AlreadyBound
            : BoundMemberDisposition.ManualReview;
    }

    /// <summary>只接受 LINE userId 的 canonical 字元形狀，不將格式驗證當作身分核驗。</summary>
    private static bool IsLineUser(string? value)
    {
        if (value is not { Length: 33 } || value[0] != 'U')
            return false;
        for (var index = 1; index < value.Length; index++)
            if (value[index] is not (>= '0' and <= '9' or >= 'a' and <= 'f'))
                return false;
        return true;
    }
}
