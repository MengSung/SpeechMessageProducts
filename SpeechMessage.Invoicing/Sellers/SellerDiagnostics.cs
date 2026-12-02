/*
檔案整體說明
目的與定位：供電子發票診斷以一致規則呈現載具條碼、電子郵件與買受人姓名。
主要功能與流程：每種欄位只輸出核准的最小片段；過短或格式異常的輸入回固定遮罩，避免直接暴露原值或插入額外診斷行。
使用邊界與維護：遮罩是診斷顯示規則，不能當成授權、唯一身分或秘密移除的通用處理。APIKey、密碼、憑證與完整回覆不交給這個類別寫入紀錄。
本檔只處理呼叫端本次的字串，沒有事件、快取、連線、背景工作或跨賣方狀態。用合成輸入捕捉實際日誌，驗證符合核定片段及異常時的固定輸出。
*/
using System.Globalization;

namespace SpeechMessage.Invoicing.Sellers;

/// <summary>為診斷輸出保留各類個人欄位允許顯示的片段。</summary>
public static class SellerDiagnostics
{
    private const string Redacted = "***";

    /// <summary>只在輸入足夠長且尾碼可安全顯示時保留載具末四碼。</summary>
    /// <param name="barcode">單次操作的載具代碼，不保存原值。</param>
    /// <returns>遮罩後的末四碼，或固定遮罩。</returns>
    public static string MaskCarrier(string? barcode)
    {
        if (barcode is not { Length: > 4 })
        {
            return Redacted;
        }

        var suffix = barcode[^4..];
        return suffix.All(character => char.IsAsciiLetterOrDigit(character) || character is '+' or '-' or '.')
            ? Redacted + suffix
            : Redacted;
    }

    /// <summary>只顯示可安全寫入紀錄的 ASCII 網域，不含本地帳號部分。</summary>
    /// <param name="email">業務收到的電子郵件。</param>
    /// <returns>帶遮罩的 ASCII 網域或固定遮罩。</returns>
    public static string MaskEmail(string? email)
    {
        if (email is null || email.Length > 254)
        {
            return Redacted;
        }

        var separator = email.AsSpan().IndexOf('@');
        if (separator <= 0 || separator != email.AsSpan().LastIndexOf('@') || separator == email.Length - 1)
        {
            return Redacted;
        }

        var domain = email[(separator + 1)..];
        return domain.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '.')
            && Uri.CheckHostName(domain) == UriHostNameType.Dns
            ? Redacted + "@" + domain
            : Redacted;
    }

    /// <summary>顯示買方姓名的第一個文字元素。單字姓名全遮罩，以免揭露原值。</summary>
    /// <param name="name">業務收到的買方姓名。</param>
    /// <returns>第一個可安全顯示的字及遮罩，或固定遮罩。</returns>
    public static string MaskBuyerName(string? name)
    {
        if (name is not { Length: > 1 } || !char.IsLetter(name, 0))
        {
            return Redacted;
        }

        var length = StringInfo.GetNextTextElementLength(name);
        return length < name.Length ? name[..length] + Redacted : Redacted;
    }
}
