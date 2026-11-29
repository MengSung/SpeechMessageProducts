/*
 * 檔案整體說明
 * 目的與定位：F9 唯一的 postback 語法邊界，產生當次不可變候選，不解析 URL、不進行身分或資料存取。
 * 主要功能與流程：固定順序 ap、t、d 及可選 r；正式 GUID 與三十二位元組 token 須為小寫十六進位，退回原因只允許單一 ASCII 數字。任何歧義都回 false 與空候選。
 * 使用邊界與維護：輸入有固定上限，拒絕重複鍵、編碼、額外欄位、空白與未知決定；不保存原字串或記錄秘密，所有值由當次呼叫擁有，沒有可釋放資源。通過語法不等於授權或有效憑證，服務仍須重新驗證。
 */
using System.Diagnostics.CodeAnalysis;

namespace SpeechMessage.Approvals;

/// <summary>精確且有界的固定語法解析器；不接受一般 query string 的寬鬆解碼規則。</summary>
public static class ApprovalPostbackParser
{
    /// <summary>將 canonical postback 轉成候選；拒絕時不保留任何部分輸入，避免半成品流入服務。</summary>
    public static bool TryParse(string? data, [NotNullWhen(true)] out ApprovalDecisionInput? input)
    {
        input = null;
        if (data is null || data.Length is < 111 or > 115 || !data.StartsWith("ap=", StringComparison.Ordinal)) return false;
        ReadOnlySpan<char> span = data.AsSpan();
        if (!LowerHex(span.Slice(3, 32)) || !span.Slice(35, 3).SequenceEqual("&t=") ||
            !LowerHex(span.Slice(38, 64)) || !span.Slice(102, 3).SequenceEqual("&d=") ||
            !Guid.TryParseExact(span.Slice(3, 32), "N", out Guid id) || id == Guid.Empty) return false;
        ReadOnlySpan<char> action = span[105..];
        ApprovalDecision decision;
        int? reason = null;
        if (action.SequenceEqual("approve")) decision = ApprovalDecision.Approve;
        else if (action.SequenceEqual("reject")) decision = ApprovalDecision.Reject;
        else if (action.Length == 10 && action[..9].SequenceEqual("reject&r=") && action[9] is >= '0' and <= '9')
        {
            decision = ApprovalDecision.Reject;
            reason = action[9] - '0';
        }
        else return false;
        input = new ApprovalDecisionInput(id, data.Substring(38, 64), decision, reason);
        return true;
    }

    /// <summary>只接受 ASCII 小寫十六進位，排除大小寫混用、URL 編碼及 Unicode 同形字的歧義。</summary>
    private static bool LowerHex(ReadOnlySpan<char> value)
    {
        foreach (char c in value)
            if (c is not (>= '0' and <= '9') and not (>= 'a' and <= 'f')) return false;
        return true;
    }
}
